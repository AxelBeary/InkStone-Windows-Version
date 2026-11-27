using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace InkStone.App.Native;

/// <summary>
/// Win32 / WinRT clipboard image helpers with PNG + InkStone pixel-origin metadata parity.
/// </summary>
public static partial class ClipboardHelper
{
    private const string OriginFormatName = "InkStone.PixelOrigin";
    private const string PngFormatName = "PNG";

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool OpenClipboard(nint hWndNewOwner);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseClipboard();

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EmptyClipboard();

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial nint SetClipboardData(uint uFormat, nint hMem);

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial nint GetClipboardData(uint uFormat);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsClipboardFormatAvailable(uint format);

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial uint RegisterClipboardFormatW(string lpszFormat);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint GlobalAlloc(uint uFlags, nuint dwBytes);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint GlobalLock(nint hMem);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GlobalUnlock(nint hMem);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nuint GlobalSize(nint hMem);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint GlobalFree(nint hMem);

    private const uint GmemMoveable = 0x0002;
    private static readonly uint PngFormat = RegisterClipboardFormatW(PngFormatName);
    private static readonly uint OriginFormat = RegisterClipboardFormatW(OriginFormatName);

    public sealed record ClipboardImagePayload(
        byte[]? EncodedBytes,
        byte[]? RgbaPixels,
        uint Width,
        uint Height,
        bool HasOrigin,
        int OriginX,
        int OriginY,
        uint SrcDocWidth,
        uint SrcDocHeight);

    public static bool WritePngToClipboard(byte[] pngBytes, int originX, int originY, uint docWidth, uint docHeight)
    {
        if (pngBytes.Length == 0)
        {
            return false;
        }

        byte[] originBytes = Encoding.UTF8.GetBytes($"{originX},{originY},{docWidth},{docHeight}");

        if (!OpenClipboard(0))
        {
            return false;
        }

        try
        {
            EmptyClipboard();
            bool pngOk = SetGlobalFormat(PngFormat, pngBytes);
            SetGlobalFormat(OriginFormat, originBytes);
            return pngOk;
        }
        finally
        {
            CloseClipboard();
        }
    }

    public static async Task<ClipboardImagePayload?> ReadImageFromClipboardAsync()
    {
        // Fast path: check native PNG + optional InkStone origin metadata directly from Win32 clipboard.
        byte[]? rawPng = null;
        bool hasOrigin = false;
        int originX = 0, originY = 0;
        uint docW = 0, docH = 0;

        if (OpenClipboard(0))
        {
            try
            {
                if (IsClipboardFormatAvailable(PngFormat))
                {
                    rawPng = ReadGlobalFormat(PngFormat);
                }

                if (IsClipboardFormatAvailable(OriginFormat))
                {
                    byte[]? originRaw = ReadGlobalFormat(OriginFormat);
                    if (originRaw is { Length: > 0 })
                    {
                        string[] parts = Encoding.UTF8.GetString(originRaw).Split(',');
                        if (parts.Length == 4 &&
                            int.TryParse(parts[0], out originX) &&
                            int.TryParse(parts[1], out originY) &&
                            uint.TryParse(parts[2], out docW) &&
                            uint.TryParse(parts[3], out docH))
                        {
                            hasOrigin = true;
                        }
                    }
                }
            }
            finally
            {
                CloseClipboard();
            }
        }

        if (rawPng is { Length: > 0 })
        {
            return new ClipboardImagePayload(rawPng, null, 0, 0, hasOrigin, originX, originY, docW, docH);
        }

        // Fallback: WinRT DataPackageView bitmap (screenshots, Paint, browsers, etc.)
        try
        {
            DataPackageView content = Clipboard.GetContent();
            if (!content.Contains(StandardDataFormats.Bitmap))
            {
                return null;
            }

            RandomAccessStreamReference streamRef = await content.GetBitmapAsync();
            using IRandomAccessStreamWithContentType stream = await streamRef.OpenReadAsync();
            BitmapDecoder decoder = await BitmapDecoder.CreateAsync(stream);
            PixelDataProvider pixelData = await decoder.GetPixelDataAsync(
                BitmapPixelFormat.Rgba8,
                BitmapAlphaMode.Premultiplied,
                new BitmapTransform(),
                ExifOrientationMode.RespectExifOrientation,
                ColorManagementMode.ColorManageToSRgb);

            byte[] rgba = pixelData.DetachPixelData();
            return new ClipboardImagePayload(
                null,
                rgba,
                decoder.PixelWidth,
                decoder.PixelHeight,
                hasOrigin,
                originX,
                originY,
                docW,
                docH);
        }
        catch
        {
            return null;
        }
    }

    private static bool SetGlobalFormat(uint format, byte[] data)
    {
        if (format == 0 || data.Length == 0)
        {
            return false;
        }

        nint hMem = GlobalAlloc(GmemMoveable, (nuint)data.Length);
        if (hMem == 0)
        {
            return false;
        }

        nint locked = GlobalLock(hMem);
        if (locked == 0)
        {
            GlobalFree(hMem);
            return false;
        }

        try
        {
            Marshal.Copy(data, 0, locked, data.Length);
        }
        finally
        {
            GlobalUnlock(hMem);
        }

        if (SetClipboardData(format, hMem) == 0)
        {
            GlobalFree(hMem);
            return false;
        }

        return true;
    }

    private static byte[]? ReadGlobalFormat(uint format)
    {
        nint hMem = GetClipboardData(format);
        if (hMem == 0)
        {
            return null;
        }

        nuint size = GlobalSize(hMem);
        if (size == 0 || size > 128u * 1024u * 1024u)
        {
            return null;
        }

        nint locked = GlobalLock(hMem);
        if (locked == 0)
        {
            return null;
        }

        try
        {
            byte[] buffer = new byte[(int)size];
            Marshal.Copy(locked, buffer, 0, buffer.Length);
            return buffer;
        }
        finally
        {
            GlobalUnlock(hMem);
        }
    }
}
