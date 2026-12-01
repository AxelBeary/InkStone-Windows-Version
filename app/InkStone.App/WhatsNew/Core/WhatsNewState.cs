using System;
using System.IO;

namespace InkStone.App.WhatsNew;

/// <summary>
/// Version-gated What's New presentation state machine with crash-safe persist-before-show semantics.
/// </summary>
public sealed class WhatsNewState
{
    public const string CurrentVersion = "1.2.0";
    public const string DisplayVersion = "1.2";
    public const string VersionBadgeText = "v1.2.0";
    public const string StorageKeyName = "lastSeenWhatsNewVersion";

    private readonly IWhatsNewStateStore _store;
    private string? _markedSeenInSessionVersion;

    public Exception? LastWriteError { get; private set; }

    public WhatsNewState(IWhatsNewStateStore? store = null)
    {
        _store = store ?? new FileWhatsNewStateStore();
    }

    public string? LastSeenVersion
    {
        get
        {
            string? persisted = _store.ReadLastSeenVersion();
            return persisted ?? _markedSeenInSessionVersion;
        }
    }

    public bool ShouldPresent(string currentVersion = CurrentVersion)
    {
        if (string.Equals(_markedSeenInSessionVersion, currentVersion, StringComparison.Ordinal))
        {
            return false;
        }
        return !string.Equals(_store.ReadLastSeenVersion(), currentVersion, StringComparison.Ordinal);
    }

    /// <summary>
    /// Persists <paramref name="version"/> immediately (flushed to disk) so a crash or forced kill
    /// while viewing the window never triggers duplicate prompts on the next launch.
    /// </summary>
    public bool MarkSeen(string version = CurrentVersion)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(version);
        _markedSeenInSessionVersion = version;
        LastWriteError = null;
        try
        {
            _store.WriteLastSeenVersion(version);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LastWriteError = ex;
            return false;
        }
    }

    public void Reset()
    {
        _markedSeenInSessionVersion = null;
        LastWriteError = null;
        _store.Reset();
    }

    /// <summary>
    /// Crash-safe gating entrypoint: writes <c>lastSeenWhatsNewVersion</c> BEFORE invoking
    /// <paramref name="presentWindow"/> so even a failure or process termination during window
    /// creation leaves the version marked seen.
    /// </summary>
    public bool TryPresentIfNeeded(Action presentWindow, string currentVersion = CurrentVersion)
    {
        ArgumentNullException.ThrowIfNull(presentWindow);
        if (!ShouldPresent(currentVersion))
        {
            return false;
        }

        MarkSeen(currentVersion);
        presentWindow();
        return true;
    }
}
