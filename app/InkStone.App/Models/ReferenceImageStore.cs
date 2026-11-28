using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;

namespace InkStone.App.Models;

internal static class ReferenceImageStore
{
    private const uint MaxEdge = 4096;
    private const string TitleProperty = "System.Title";
    private static readonly string SavedPath = Path.Combine(GalleryVault.DefaultDataRoot, "reference-image.tiff");
    private static readonly string PendingPath = SavedPath + ".pending";
    private static readonly SemaphoreSlim Writer = new(1, 1);

    public static async Task<(BitmapImage Image, string? Name)?> LoadAsync()
    {
        FileStream file;
        try
        {
            file = File.Open(SavedPath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        }
        catch (IOException ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }

        using (file)
        using (var stream = file.AsRandomAccessStream())
        {
            var decoder = await BitmapDecoder.CreateAsync(stream);
            if (Math.Max(decoder.PixelWidth, decoder.PixelHeight) > MaxEdge)
                throw new InvalidDataException("参考图快照超过尺寸限制。");
            var properties = await decoder.BitmapProperties.GetPropertiesAsync([TitleProperty]);
            string? name = properties.TryGetValue(TitleProperty, out var title) ? title.Value as string : null;
            return (await ReadImageAsync(stream), name);
        }
    }

    public static async Task<BitmapImage?> ReplaceAsync(StorageFile source, Func<bool> isCurrent)
    {
        await Writer.WaitAsync();
        try
        {
            if (!isCurrent()) return null;
            Directory.CreateDirectory(GalleryVault.DefaultDataRoot);
            // The fixed staging path also bounds disk usage after an interrupted save.
            using var file = File.Open(PendingPath, FileMode.Create, FileAccess.ReadWrite, FileShare.Delete);
            using var stream = file.AsRandomAccessStream();
            bool committed = false;
            try
            {
                await WriteSnapshotAsync(source, stream);
                if (!isCurrent()) return null;
                var image = await ReadImageAsync(stream);
                if (!isCurrent()) return null;
                // Publish only after WinUI can display the replacement. Keep the staging handle
                // open across the rename so another instance cannot write to it before commit.
                File.Move(PendingPath, SavedPath, overwrite: true);
                committed = true;
                return image;
            }
            finally
            {
                if (!committed) File.Delete(PendingPath);
            }
        }
        finally
        {
            Writer.Release();
        }
    }

    public static void Clear()
    {
        try { File.Delete(SavedPath); }
        catch (DirectoryNotFoundException) { }
    }

    private static async Task WriteSnapshotAsync(StorageFile source, IRandomAccessStream output)
    {
        using var input = await source.OpenReadAsync();
        var decoder = await BitmapDecoder.CreateAsync(input);
        var transform = new BitmapTransform();
        uint longest = Math.Max(decoder.PixelWidth, decoder.PixelHeight);
        if (longest > MaxEdge)
        {
            // Scaling precedes EXIF rotation, so these dimensions use the source axes.
            double scale = (double)MaxEdge / longest;
            transform.ScaledWidth = (uint)Math.Max(1, Math.Round(decoder.PixelWidth * scale));
            transform.ScaledHeight = (uint)Math.Max(1, Math.Round(decoder.PixelHeight * scale));
            transform.InterpolationMode = BitmapInterpolationMode.Fant;
        }
        using var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight,
            transform, ExifOrientationMode.RespectExifOrientation, ColorManagementMode.ColorManageToSRgb);
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.TiffEncoderId, output);
        encoder.SetSoftwareBitmap(bitmap);
        await encoder.BitmapProperties.SetPropertiesAsync(new BitmapPropertySet
        {
            [TitleProperty] = new BitmapTypedValue(source.Name, PropertyType.String)
        });
        await encoder.FlushAsync();
    }

    private static async Task<BitmapImage> ReadImageAsync(IRandomAccessStream stream)
    {
        stream.Seek(0);
        var image = new BitmapImage();
        await image.SetSourceAsync(stream);
        return image;
    }
}
