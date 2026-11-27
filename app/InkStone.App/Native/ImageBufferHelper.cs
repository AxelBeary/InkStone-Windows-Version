using System;
using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml.Media.Imaging;

namespace InkStone.App.Native;

/// <summary>
/// Converts native premultiplied RGBA8 InkImageBuffer payloads to WinUI 3 WriteableBitmap (BGRA8).
/// </summary>
public static unsafe class ImageBufferHelper
{
    public static byte[] CopyRgbaToBgra(in InkImageBuffer buffer)
    {
        if (buffer.Pixels == null || buffer.Width == 0 || buffer.Height == 0)
        {
            return Array.Empty<byte>();
        }

        int width = (int)buffer.Width;
        int height = (int)buffer.Height;
        int srcStride = (int)buffer.Stride;
        int dstStride = width * 4;
        byte[] bgra = new byte[dstStride * height];

        fixed (byte* dstBase = bgra)
        {
            for (int y = 0; y < height; y++)
            {
                byte* srcRow = buffer.Pixels + y * srcStride;
                byte* dstRow = dstBase + y * dstStride;
                for (int x = 0; x < width; x++)
                {
                    int off = x * 4;
                    dstRow[off + 0] = srcRow[off + 2]; // B
                    dstRow[off + 1] = srcRow[off + 1]; // G
                    dstRow[off + 2] = srcRow[off + 0]; // R
                    dstRow[off + 3] = srcRow[off + 3]; // A
                }
            }
        }

        return bgra;
    }

    /// <summary>
    /// Converts premultiplied RGBA8 alpha mask/preview into a theme-tinted BGRA8 buffer (matching macOS tinted brush previews).
    /// </summary>
    public static byte[] CopyRgbaToTintedBgra(in InkImageBuffer buffer, byte tintR, byte tintG, byte tintB)
    {
        if (buffer.Pixels == null || buffer.Width == 0 || buffer.Height == 0)
        {
            return Array.Empty<byte>();
        }

        int width = (int)buffer.Width;
        int height = (int)buffer.Height;
        int srcStride = (int)buffer.Stride;
        int dstStride = width * 4;
        byte[] bgra = new byte[dstStride * height];

        fixed (byte* dstBase = bgra)
        {
            for (int y = 0; y < height; y++)
            {
                byte* srcRow = buffer.Pixels + y * srcStride;
                byte* dstRow = dstBase + y * dstStride;
                for (int x = 0; x < width; x++)
                {
                    int off = x * 4;
                    byte a = srcRow[off + 3];
                    dstRow[off + 0] = (byte)((tintB * a + 127) / 255);
                    dstRow[off + 1] = (byte)((tintG * a + 127) / 255);
                    dstRow[off + 2] = (byte)((tintR * a + 127) / 255);
                    dstRow[off + 3] = a;
                }
            }
        }

        return bgra;
    }

    public static WriteableBitmap CreateWriteableBitmapFromBgra(byte[] bgra, int width, int height)
    {
        var bmp = new WriteableBitmap(Math.Max(1, width), Math.Max(1, height));
        if (bgra.Length > 0)
        {
            using Stream stream = bmp.PixelBuffer.AsStream();
            stream.Write(bgra, 0, Math.Min(bgra.Length, width * height * 4));
        }
        bmp.Invalidate();
        return bmp;
    }
}
