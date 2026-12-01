using System.Text.Json;
using InkStone.App.Native;

namespace InkStone.App.Models;

public sealed partial class StudioViewModel
{
    internal Func<bool, Task<bool>>? EnsureGalleryVaultAsync { get; set; }
    internal Func<string, Task<bool>>? VerifyGalleryVaultAsync { get; set; }
    internal Func<bool, Task>? ConfigureGalleryVaultAsync { get; set; }
    internal bool GalleryOperationPending { get; private set; }

    private static string LibraryDirectory => Path.Combine(GalleryVault.DefaultDataRoot, "Library");
    private static bool SamePath(string a, string b) =>
        string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);
    internal static bool IsManagedLibraryPath(string path) => Path.GetFullPath(path)
        .StartsWith(LibraryDirectory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    private List<GalleryProjectModel>? ReadProjectCatalog()
    {
        var json = Session.ListLibraryJson(null, false, Guid.Empty);
        if (json == null) return null;
        using var doc = JsonDocument.Parse(json);
        var projects = new List<GalleryProjectModel>();
        foreach (var item in doc.RootElement.EnumerateArray())
        {
            if (item.TryGetProperty("projects", out var children))
            {
                foreach (var child in children.EnumerateArray())
                    if (ParseProject(child, false) is { } project) projects.Add(project);
            }
            else if (item.TryGetProperty("project", out var entry) && ParseProject(entry, false) is { } project)
            {
                projects.Add(project);
            }
        }
        return projects;
    }

    private GalleryProjectModel? FindProject(Guid id) => ReadProjectCatalog()?.Find(p => p.Id == id);

    // Re-read under the native-session transaction after an asynchronous prompt. Another
    // window may have locked, renamed or removed the selected project in the meantime.
    private async Task<bool> WithProjectAsync(Guid id, string reason, Func<GalleryProjectModel, bool> action,
        bool ensureVault = false)
    {
        if (GalleryOperationPending) return false;
        GalleryOperationPending = true;
        try
        {
            var catalog = ReadProjectCatalog();
            var project = catalog?.Find(p => p.Id == id);
            if (project == null) return false;
            if (ensureVault && (EnsureGalleryVaultAsync == null ||
                !await EnsureGalleryVaultAsync(catalog!.Any(p => p.IsLocked)))) return false;
            if (project.IsLocked && (VerifyGalleryVaultAsync == null ||
                !await VerifyGalleryVaultAsync(reason))) return false;
            bool success = Session.WithGalleryIndex(() =>
                FindProject(id) is { } current && (project.IsLocked || !current.IsLocked) && action(current), false);
            if (!success) RaiseNotification("作品状态已变更，或图库操作未完成。请重试。");
            return success;
        }
        finally { GalleryOperationPending = false; }
    }

    public async Task<bool> OpenGalleryProjectAsync(Guid id)
    {
        if (!await SaveDocumentSilentAsync()) return false;
        return await WithProjectAsync(id, "打开这幅上锁的作品", OpenGalleryProject);
    }

    public Task<bool> DuplicateGalleryProjectAsync(Guid id) =>
        WithProjectAsync(id, "复制这幅上锁的作品", _ => RefreshAfter(Session.DuplicateLibraryProject(id) != Guid.Empty));

    public Task<bool> SetGalleryProjectLockedAsync(Guid id, bool locked) =>
        WithProjectAsync(id, "解除这幅作品的锁定", project => project.IsLocked == locked ||
            RefreshAfter(Session.SetLibraryProjectLocked(id, locked) == InkStatus.Ok), ensureVault: locked);

    public Task<bool> RenameGalleryProjectAsync(Guid id, string title) =>
        WithProjectAsync(id, "重命名这幅上锁的作品", _ =>
        {
            string clean = title.Trim();
            if (clean.Length == 0 || Session.RenameLibraryProject(id, clean) != InkStatus.Ok) return false;
            if (ActiveProjectId == id) DocumentTitle = clean;
            return RefreshAfter(true);
        });

    public Task<bool> DeleteGalleryProjectAsync(Guid id) =>
        WithProjectAsync(id, "删除这幅上锁的作品", _ =>
        {
            if (Session.DeleteLibraryProject(id) != InkStatus.Ok) return false;
            if (ActiveProjectId == id)
            {
                // Keep the old ID until the engine has actually discarded the deleted canvas.
                // If allocation fails, Back will continue to deny access to that missing ID.
                if (Session.NewDocument(3000, 4000, 300, InkColorSpace.DisplayP3, true) == InkStatus.Ok)
                {
                    Session.MarkDocumentSaved();
                    ActiveProjectId = null;
                    ActiveFilePath = null;
                    DocumentTitle = "未命名作品";
                    SyncFromEngine();
                    ResetOrientationRequested?.Invoke();
                    FitToWindowRequested?.Invoke();
                }
            }
            return RefreshAfter(true);
        });

    private bool RefreshAfter(bool changed)
    {
        if (changed) RefreshGallery();
        return changed;
    }

    public async Task ManageGalleryVaultAsync()
    {
        if (GalleryOperationPending || ConfigureGalleryVaultAsync == null) return;
        GalleryOperationPending = true;
        try
        {
            if (ReadProjectCatalog() is { } projects)
                await ConfigureGalleryVaultAsync(projects.Any(p => p.IsLocked));
        }
        finally { GalleryOperationPending = false; }
    }

    // null means canceled. The bool remembers whether a locked project was actually
    // verified, so a newly locked project cannot be exported using an earlier picker.
    internal async Task<bool?> GetOutputPermissionAsync(string reason)
    {
        if (GalleryOperationPending || IsGalleryVisible) return null;
        if (ActiveProjectId is not Guid id) return false;
        bool verified = false;
        return await WithProjectAsync(id, reason, p => { verified = p.IsLocked; return true; }) ? verified : null;
    }

    internal async Task WithOutputPermissionAsync(string reason, Func<bool, Task> output)
    {
        if (await GetOutputPermissionAsync(reason) is not bool verified) return;
        // Pin the current document while the picker is open and the background writer runs.
        GalleryOperationPending = true;
        try { await output(verified); }
        finally { GalleryOperationPending = false; }
    }

    internal bool WriteOutput(Guid? projectId, string? originalPath, bool verified, string destination, Func<bool> write)
    {
        if (IsManagedLibraryPath(destination))
        {
            return false;
        }
        if (IsGalleryVisible || ActiveProjectId != projectId || ActiveFilePath != originalPath) return false;
        if (projectId is not Guid id) return write();
        return Session.WithGalleryIndex(() => FindProject(id) is { } project && (verified || !project.IsLocked) && write(), false);
    }
}
