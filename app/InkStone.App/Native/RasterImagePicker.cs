using Microsoft.UI.Xaml;
using Windows.Storage;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace InkStone.App.Native;

internal static class RasterImagePicker
{
    private static readonly string[] Extensions = [".png", ".jpg", ".jpeg", ".tif", ".tiff", ".bmp", ".webp"];

    public static bool Supports(StorageFile file) =>
        Extensions.Contains(file.FileType, StringComparer.OrdinalIgnoreCase);

    public static void AddFileTypes(FileOpenPicker picker)
    {
        foreach (var extension in Extensions) picker.FileTypeFilter.Add(extension);
    }

    public static async Task<StorageFile?> PickAsync(Window owner)
    {
        var picker = new FileOpenPicker();
        InitializeWithWindow.Initialize(picker, SwapChainPanelInterop.GetWindowHandle(owner));
        AddFileTypes(picker);
        return await picker.PickSingleFileAsync();
    }
}
