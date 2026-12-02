#!/usr/bin/env pwsh
<#
.SYNOPSIS
    End-to-end live UI verification and screenshot capture harness for InkStone Windows.
.DESCRIPTION
    Launches InkStone.App.exe, drives Gallery, New Canvas, Studio, real painting strokes
    (including Kubelka-Munk pigment mixing), Inspector panels, Floating tool windows,
    keyboard/menu flows, UI Automation accessibility audit, and Light/Dark/Compact states,
    saving lossless full-window PNG screenshots and a structured JSON report.
    Works on both unlocked interactive desktops (SendInput + BitBlt) and locked/headless
    sessions (UIA patterns + PrintWindow PW_RENDERFULLCONTENT + --demo-strokes).
#>
[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',

    [string]$ExePath = '',

    [string]$OutputDir = '',

    [switch]$DemoStrokes,

    [switch]$WhatsNewAssets,

    [switch]$VerifyWhatsNew,

    [switch]$AllowAutoWhatsNew,

    [switch]$KeepOpen
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

# Force UTF-8 across console I/O and redirected streams
[Console]::InputEncoding = [Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)
$OutputEncoding = [System.Text.UTF8Encoding]::new($false)

$RepoRoot = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
if ([string]::IsNullOrWhiteSpace($ExePath)) {
    $ExePath = Join-Path $RepoRoot "app\InkStone.App\bin\x64\$Configuration\net10.0-windows10.0.26100.0\win-x64\InkStone.App.exe"
}
if ([string]::IsNullOrWhiteSpace($OutputDir)) {
    $OutputDir = Join-Path $RepoRoot 'ui-captures'
}

if (-not (Test-Path -LiteralPath $ExePath -PathType Leaf)) {
    throw "InkStone.App.exe not found at: $ExePath. Run scripts\build.ps1 -Configuration $Configuration first."
}

New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null
$OutputDir = (Resolve-Path -LiteralPath $OutputDir).Path

# Load .NET WindowsDesktop UIAutomation assemblies matching current runtime
$desktopSharedRoot = 'C:\Program Files\dotnet\shared\Microsoft.WindowsDesktop.App'
if (-not (Test-Path -LiteralPath $desktopSharedRoot)) {
    throw "Microsoft.WindowsDesktop.App runtime not found at $desktopSharedRoot"
}
$major = [Environment]::Version.Major
$desktopDir = Get-ChildItem -LiteralPath $desktopSharedRoot -Directory |
    Where-Object { $_.Name -like "$major.*" } |
    Sort-Object Name -Descending |
    Select-Object -First 1
if (-not $desktopDir) {
    $desktopDir = Get-ChildItem -LiteralPath $desktopSharedRoot -Directory |
        Sort-Object Name -Descending |
        Select-Object -First 1
}
Add-Type -Path (Join-Path $desktopDir.FullName 'WindowsBase.dll')
Add-Type -Path (Join-Path $desktopDir.FullName 'UIAutomationTypes.dll')
Add-Type -Path (Join-Path $desktopDir.FullName 'UIAutomationClient.dll')

$harnessCode = @'
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Threading;

public sealed class CaptureResult
{
    public int Width { get; set; }
    public int Height { get; set; }
    public byte[] Bgra { get; set; } = Array.Empty<byte>();
    public string Path { get; set; } = string.Empty;
}

public sealed class CanvasPixelStats
{
    public int SampledPixels { get; set; }
    public int WhitePaperPixels { get; set; }
    public int InkStrokePixels { get; set; }
    public int GreenMixPixels { get; set; }
    public int VioletMixPixels { get; set; }
    public int WarmRedPixels { get; set; }
    public int YellowPixels { get; set; }
    public int BluePixels { get; set; }
    public double MatteR { get; set; }
    public double MatteG { get; set; }
    public double MatteB { get; set; }
}

public static class InkStoneUiHarness
{
    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
        public int Width => Right - Left;
        public int Height => Bottom - Top;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFO
    {
        public BITMAPINFOHEADER bmiHeader;
        public uint bmiColors;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public INPUTUNION u;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct INPUTUNION
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    private const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;
    private const int SW_RESTORE = 9;
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_SHOWWINDOW = 0x0040;
    private const uint MONITOR_DEFAULTTONEAREST = 2;
    private const int SRCCOPY = 0x00CC0020;
    private const int CAPTUREBLT = 0x40000000;

    private const uint INPUT_MOUSE = 0;
    private const uint INPUT_KEYBOARD = 1;
    private const uint MOUSEEVENTF_MOVE = 0x0001;
    private const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
    private const uint MOUSEEVENTF_LEFTUP = 0x0004;
    private const uint MOUSEEVENTF_VIRTUALDESK = 0x4000;
    private const uint MOUSEEVENTF_ABSOLUTE = 0x8000;
    private const uint KEYEVENTF_KEYUP = 0x0002;

    private const int SM_XVIRTUALSCREEN = 76;
    private const int SM_YVIRTUALSCREEN = 77;
    private const int SM_CXVIRTUALSCREEN = 78;
    private const int SM_CYVIRTUALSCREEN = 79;

    [DllImport("user32.dll")]
    private static extern bool SetProcessDpiAwarenessContext(IntPtr value);

    [DllImport("user32.dll")]
    public static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out RECT pvAttribute, int cbAttribute);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFO pbmi, uint usage, out IntPtr ppvBits, IntPtr hSection, uint offset);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr hdc, IntPtr hgdiobj);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr hObject);

    [DllImport("gdi32.dll")]
    private static extern bool BitBlt(IntPtr hdcDest, int xDest, int yDest, int w, int h, IntPtr hdcSrc, int xSrc, int ySrc, int rop);

    [DllImport("user32.dll")]
    private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdcBlt, uint nFlags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    public static void EnablePerMonitorDpiAwareness()
    {
        SetProcessDpiAwarenessContext(new IntPtr(-4));
    }

    public static bool IsDesktopInteractive()
    {
        if (GetForegroundWindow() == IntPtr.Zero) return false;
        var inp = new INPUT[1];
        inp[0].type = INPUT_MOUSE;
        inp[0].u.mi.dwFlags = MOUSEEVENTF_MOVE;
        return SendInput(1, inp, Marshal.SizeOf<INPUT>()) == 1;
    }

    public static double GetDpiScale(IntPtr hwnd)
    {
        uint dpi = GetDpiForWindow(hwnd);
        return dpi > 0 ? dpi / 96.0 : 1.0;
    }

    public static void BringToFront(IntPtr hwnd)
    {
        ShowWindow(hwnd, SW_RESTORE);
        SetWindowPos(hwnd, new IntPtr(-1), 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW);
        SetWindowPos(hwnd, new IntPtr(-2), 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW);
        SetForegroundWindow(hwnd);
        Thread.Sleep(200);
    }

    public static RECT GetWindowBounds(IntPtr hwnd)
    {
        if (DwmGetWindowAttribute(hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, out RECT dwmRect, Marshal.SizeOf<RECT>()) == 0 &&
            dwmRect.Width > 0 && dwmRect.Height > 0)
        {
            return dwmRect;
        }
        GetWindowRect(hwnd, out RECT rect);
        return rect;
    }

    public static RECT MoveAndResizeDip(IntPtr hwnd, double widthDip, double heightDip)
    {
        double scale = GetDpiScale(hwnd);
        IntPtr mon = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        GetMonitorInfo(mon, ref mi);

        int maxW = Math.Max(800, mi.rcWork.Width - 20);
        int maxH = Math.Max(600, mi.rcWork.Height - 20);
        int targetW = Math.Min((int)Math.Round(widthDip * scale), maxW);
        int targetH = Math.Min((int)Math.Round(heightDip * scale), maxH);
        int x = mi.rcWork.Left + Math.Max(0, (mi.rcWork.Width - targetW) / 2);
        int y = mi.rcWork.Top + Math.Max(0, (mi.rcWork.Height - targetH) / 2);

        SetWindowPos(hwnd, IntPtr.Zero, x, y, targetW, targetH, SWP_SHOWWINDOW);
        Thread.Sleep(350);
        return GetWindowBounds(hwnd);
    }

    public static CaptureResult CaptureWindowPng(IntPtr hwnd, string outputPath, bool preferPrintWindow)
    {
        BringToFront(hwnd);
        GetWindowRect(hwnd, out RECT rawRect);
        RECT extRect = GetWindowBounds(hwnd);
        bool usePrintWindow = preferPrintWindow || GetForegroundWindow() == IntPtr.Zero;

        int capW = Math.Max(1, usePrintWindow ? rawRect.Width : extRect.Width);
        int capH = Math.Max(1, usePrintWindow ? rawRect.Height : extRect.Height);

        IntPtr screenDc = GetDC(IntPtr.Zero);
        IntPtr memDc = CreateCompatibleDC(screenDc);
        IntPtr hBmp = IntPtr.Zero;
        IntPtr oldObj = IntPtr.Zero;
        byte[] bgra = new byte[capW * capH * 4];

        try
        {
            var bmi = new BITMAPINFO
            {
                bmiHeader = new BITMAPINFOHEADER
                {
                    biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                    biWidth = capW,
                    biHeight = -capH,
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = 0,
                }
            };
            hBmp = CreateDIBSection(memDc, ref bmi, 0, out IntPtr bits, IntPtr.Zero, 0);
            if (hBmp == IntPtr.Zero || bits == IntPtr.Zero)
            {
                throw new InvalidOperationException("CreateDIBSection failed.");
            }
            oldObj = SelectObject(memDc, hBmp);
            bool ok = false;
            if (usePrintWindow)
            {
                ok = PrintWindow(hwnd, memDc, 2u /* PW_RENDERFULLCONTENT */);
                if (!ok) ok = BitBlt(memDc, 0, 0, capW, capH, screenDc, extRect.Left, extRect.Top, SRCCOPY | CAPTUREBLT);
            }
            else
            {
                ok = BitBlt(memDc, 0, 0, capW, capH, screenDc, extRect.Left, extRect.Top, SRCCOPY | CAPTUREBLT);
                if (!ok) ok = PrintWindow(hwnd, memDc, 2u);
            }
            if (!ok)
            {
                throw new InvalidOperationException("Both PrintWindow and BitBlt failed capturing window.");
            }
            Marshal.Copy(bits, bgra, 0, bgra.Length);
        }
        finally
        {
            if (oldObj != IntPtr.Zero) SelectObject(memDc, oldObj);
            if (hBmp != IntPtr.Zero) DeleteObject(hBmp);
            if (memDc != IntPtr.Zero) DeleteDC(memDc);
            if (screenDc != IntPtr.Zero) ReleaseDC(IntPtr.Zero, screenDc);
        }

        // Trim invisible Win11 DWM resize shadow border when captured via PrintWindow
        int cropL = usePrintWindow ? Math.Clamp(extRect.Left - rawRect.Left, 0, capW - 1) : 0;
        int cropT = usePrintWindow ? Math.Clamp(extRect.Top - rawRect.Top, 0, capH - 1) : 0;
        int outW = usePrintWindow ? Math.Clamp(extRect.Width, 1, capW - cropL) : capW;
        int outH = usePrintWindow ? Math.Clamp(extRect.Height, 1, capH - cropT) : capH;
        byte[] cropped = new byte[outW * outH * 4];
        for (int y = 0; y < outH; y++)
        {
            Buffer.BlockCopy(bgra, ((cropT + y) * capW + cropL) * 4, cropped, y * outW * 4, outW * 4);
        }

        WritePngRgbaFromBgra(outputPath, cropped, outW, outH);
        return new CaptureResult { Width = outW, Height = outH, Bgra = cropped, Path = outputPath };
    }

    public static CaptureResult SaveCroppedScaledPng(
        byte[] srcBgra,
        int srcW,
        int srcH,
        int cropX,
        int cropY,
        int cropW,
        int cropH,
        int targetW,
        int targetH,
        string outputPath)
    {
        int cx = Math.Clamp(cropX, 0, Math.Max(0, srcW - 1));
        int cy = Math.Clamp(cropY, 0, Math.Max(0, srcH - 1));
        int cw = Math.Clamp(cropW, 1, Math.Max(1, srcW - cx));
        int ch = Math.Clamp(cropH, 1, Math.Max(1, srcH - cy));
        int tw = Math.Max(1, targetW);
        int th = Math.Max(1, targetH);

        byte[] dst = new byte[tw * th * 4];
        double scaleX = (double)cw / tw;
        double scaleY = (double)ch / th;

        for (int dy = 0; dy < th; dy++)
        {
            double sy0 = cy + dy * scaleY;
            double sy1 = cy + (dy + 1) * scaleY;
            int iy0 = Math.Clamp((int)Math.Floor(sy0), 0, srcH - 1);
            int iy1 = Math.Clamp((int)Math.Ceiling(sy1) - 1, iy0, srcH - 1);

            for (int dx = 0; dx < tw; dx++)
            {
                double sx0 = cx + dx * scaleX;
                double sx1 = cx + (dx + 1) * scaleX;
                int ix0 = Math.Clamp((int)Math.Floor(sx0), 0, srcW - 1);
                int ix1 = Math.Clamp((int)Math.Ceiling(sx1) - 1, ix0, srcW - 1);

                double sumB = 0, sumG = 0, sumR = 0, sumW = 0;
                for (int sy = iy0; sy <= iy1; sy++)
                {
                    double wy = Math.Max(0.0, Math.Min(sy + 1.0, sy1) - Math.Max((double)sy, sy0));
                    if (wy <= 0.0) wy = 1.0;
                    int rowOffset = sy * srcW * 4;
                    for (int sx = ix0; sx <= ix1; sx++)
                    {
                        double wx = Math.Max(0.0, Math.Min(sx + 1.0, sx1) - Math.Max((double)sx, sx0));
                        if (wx <= 0.0) wx = 1.0;
                        double w = wx * wy;
                        int si = rowOffset + sx * 4;
                        sumB += srcBgra[si + 0] * w;
                        sumG += srcBgra[si + 1] * w;
                        sumR += srcBgra[si + 2] * w;
                        sumW += w;
                    }
                }

                int di = (dy * tw + dx) * 4;
                if (sumW > 0.0)
                {
                    dst[di + 0] = (byte)Math.Clamp((int)Math.Round(sumB / sumW), 0, 255);
                    dst[di + 1] = (byte)Math.Clamp((int)Math.Round(sumG / sumW), 0, 255);
                    dst[di + 2] = (byte)Math.Clamp((int)Math.Round(sumR / sumW), 0, 255);
                }
                dst[di + 3] = 255;
            }
        }

        string dir = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        WritePngRgbaFromBgra(outputPath, dst, tw, th);
        return new CaptureResult { Width = tw, Height = th, Bgra = dst, Path = outputPath };
    }

    public static CanvasPixelStats AnalyzeCanvasRegion(byte[] bgra, int imgW, int imgH, int x0, int y0, int regionW, int regionH)
    {
        var stats = new CanvasPixelStats();
        int left = Math.Clamp(x0, 0, imgW - 1);
        int top = Math.Clamp(y0, 0, imgH - 1);
        int right = Math.Clamp(x0 + regionW, left + 1, imgW);
        int bottom = Math.Clamp(y0 + regionH, top + 1, imgH);

        // Sample top-right matte margin inside canvas region (avoids tool rail on left and artboard in center)
        int mx0 = Math.Clamp(right - 44, left, imgW - 1);
        int my0 = Math.Clamp(top + 12, top, imgH - 1);
        int mx1 = Math.Clamp(right - 12, mx0 + 1, imgW);
        int my1 = Math.Clamp(top + 44, my0 + 1, imgH);
        long mr = 0, mg = 0, mb = 0, mc = 0;
        for (int y = my0; y < my1; y++)
        {
            for (int x = mx0; x < mx1; x++)
            {
                int idx = (y * imgW + x) * 4;
                mb += bgra[idx + 0];
                mg += bgra[idx + 1];
                mr += bgra[idx + 2];
                mc++;
            }
        }
        if (mc > 0)
        {
            stats.MatteR = mr / (double)mc;
            stats.MatteG = mg / (double)mc;
            stats.MatteB = mb / (double)mc;
        }

        int sx0 = left + (int)((right - left) * 0.16);
        int sx1 = left + (int)((right - left) * 0.84);
        int sy0 = top + (int)((bottom - top) * 0.08);
        int sy1 = top + (int)((bottom - top) * 0.86);

        for (int y = sy0; y < sy1; y += 2)
        {
            for (int x = sx0; x < sx1; x += 2)
            {
                int idx = (y * imgW + x) * 4;
                int b = bgra[idx + 0];
                int g = bgra[idx + 1];
                int r = bgra[idx + 2];
                stats.SampledPixels++;

                if (r > 235 && g > 235 && b > 235) stats.WhitePaperPixels++;
                else if (r < 120 && g < 120 && b < 120) stats.InkStrokePixels++;

                if (g > r + 12 && g > b + 6 && g > 65) stats.GreenMixPixels++;
                if (r > 55 && b > 70 && g < Math.Min(r, b) - 10) stats.VioletMixPixels++;
                if (r > 180 && g > 140 && b < 125) stats.YellowPixels++;
                if (r > 150 && g < 115 && b < 125) stats.WarmRedPixels++;
                if (b > 130 && b > r + 30 && b > g + 15) stats.BluePixels++;
            }
        }
        return stats;
    }

    private static (int AbsX, int AbsY) ToAbsoluteMouse(int screenX, int screenY)
    {
        int vx = GetSystemMetrics(SM_XVIRTUALSCREEN);
        int vy = GetSystemMetrics(SM_YVIRTUALSCREEN);
        int vw = Math.Max(1, GetSystemMetrics(SM_CXVIRTUALSCREEN));
        int vh = Math.Max(1, GetSystemMetrics(SM_CYVIRTUALSCREEN));
        int ax = (int)Math.Round(((screenX - vx) * 65535.0) / Math.Max(1, vw - 1));
        int ay = (int)Math.Round(((screenY - vy) * 65535.0) / Math.Max(1, vh - 1));
        return (Math.Clamp(ax, 0, 65535), Math.Clamp(ay, 0, 65535));
    }

    private static void SendMouse(int x, int y, uint flags)
    {
        var (ax, ay) = ToAbsoluteMouse(x, y);
        var inp = new INPUT[1];
        inp[0].type = INPUT_MOUSE;
        inp[0].u.mi = new MOUSEINPUT { dx = ax, dy = ay, dwFlags = flags | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK };
        SendInput(1, inp, Marshal.SizeOf<INPUT>());
    }

    public static void DragPath(int[] xs, int[] ys, int stepDelayMs)
    {
        if (xs.Length < 2 || xs.Length != ys.Length) return;
        SendMouse(xs[0], ys[0], MOUSEEVENTF_MOVE);
        Thread.Sleep(25);
        SendMouse(xs[0], ys[0], MOUSEEVENTF_LEFTDOWN);
        Thread.Sleep(25);
        for (int i = 1; i < xs.Length; i++)
        {
            SendMouse(xs[i], ys[i], MOUSEEVENTF_MOVE);
            if (stepDelayMs > 0) Thread.Sleep(stepDelayMs);
        }
        Thread.Sleep(25);
        SendMouse(xs[xs.Length - 1], ys[ys.Length - 1], MOUSEEVENTF_LEFTUP);
        Thread.Sleep(50);
    }

    public static void SendKeyCombo(ushort[] modifiers, ushort vk)
    {
        var list = new List<INPUT>();
        foreach (ushort mod in modifiers)
            list.Add(new INPUT { type = INPUT_KEYBOARD, u = new INPUTUNION { ki = new KEYBDINPUT { wVk = mod } } });
        list.Add(new INPUT { type = INPUT_KEYBOARD, u = new INPUTUNION { ki = new KEYBDINPUT { wVk = vk } } });
        list.Add(new INPUT { type = INPUT_KEYBOARD, u = new INPUTUNION { ki = new KEYBDINPUT { wVk = vk, dwFlags = KEYEVENTF_KEYUP } } });
        for (int i = modifiers.Length - 1; i >= 0; i--)
            list.Add(new INPUT { type = INPUT_KEYBOARD, u = new INPUTUNION { ki = new KEYBDINPUT { wVk = modifiers[i], dwFlags = KEYEVENTF_KEYUP } } });
        var arr = list.ToArray();
        SendInput((uint)arr.Length, arr, Marshal.SizeOf<INPUT>());
        Thread.Sleep(80);
    }

    private static readonly uint[] CrcTable = BuildCrcTable();
    private static uint[] BuildCrcTable()
    {
        var t = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? (0xEDB88320u ^ (c >> 1)) : (c >> 1);
            t[n] = c;
        }
        return t;
    }

    private static uint Crc32(byte[] typeBytes, byte[] data)
    {
        uint c = 0xFFFFFFFFu;
        foreach (byte b in typeBytes) c = CrcTable[(c ^ b) & 0xFF] ^ (c >> 8);
        foreach (byte b in data) c = CrcTable[(c ^ b) & 0xFF] ^ (c >> 8);
        return c ^ 0xFFFFFFFFu;
    }

    private static void WriteBe32(Stream s, uint v)
    {
        s.WriteByte((byte)(v >> 24));
        s.WriteByte((byte)(v >> 16));
        s.WriteByte((byte)(v >> 8));
        s.WriteByte((byte)v);
    }

    private static void WriteChunk(Stream s, string type, byte[] data)
    {
        byte[] typeBytes = System.Text.Encoding.ASCII.GetBytes(type);
        WriteBe32(s, (uint)data.Length);
        s.Write(typeBytes, 0, 4);
        if (data.Length > 0) s.Write(data, 0, data.Length);
        WriteBe32(s, Crc32(typeBytes, data));
    }

    private static void WritePngRgbaFromBgra(string path, byte[] bgra, int width, int height)
    {
        int rowBytes = width * 4;
        byte[] raw = new byte[height * (rowBytes + 1)];
        for (int y = 0; y < height; y++)
        {
            int dstRow = y * (rowBytes + 1);
            raw[dstRow] = 0;
            int srcRow = y * rowBytes;
            for (int x = 0; x < width; x++)
            {
                int si = srcRow + x * 4;
                int di = dstRow + 1 + x * 4;
                raw[di + 0] = bgra[si + 2];
                raw[di + 1] = bgra[si + 1];
                raw[di + 2] = bgra[si + 0];
                raw[di + 3] = 255;
            }
        }
        byte[] compressed;
        using (var ms = new MemoryStream())
        {
            using (var zs = new ZLibStream(ms, CompressionLevel.Fastest, leaveOpen: true))
                zs.Write(raw, 0, raw.Length);
            compressed = ms.ToArray();
        }
        byte[] ihdr = new byte[13];
        ihdr[0] = (byte)(width >> 24); ihdr[1] = (byte)(width >> 16); ihdr[2] = (byte)(width >> 8); ihdr[3] = (byte)width;
        ihdr[4] = (byte)(height >> 24); ihdr[5] = (byte)(height >> 16); ihdr[6] = (byte)(height >> 8); ihdr[7] = (byte)height;
        ihdr[8] = 8; ihdr[9] = 6;

        using var fs = File.Create(path);
        fs.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }, 0, 8);
        WriteChunk(fs, "IHDR", ihdr);
        WriteChunk(fs, "IDAT", compressed);
        WriteChunk(fs, "IEND", Array.Empty<byte>());
    }
}
'@

Add-Type -TypeDefinition $harnessCode -Language CSharp
[InkStoneUiHarness]::EnablePerMonitorDpiAwareness()

$interactiveDesktop = [InkStoneUiHarness]::IsDesktopInteractive()
$useDemoStrokes = $DemoStrokes -or (-not $interactiveDesktop)
Write-Host "Desktop interactive: $interactiveDesktop | Demo strokes mode: $useDemoStrokes" -ForegroundColor DarkGray

$results = [System.Collections.Generic.List[object]]::new()
$screenshots = [System.Collections.Generic.List[object]]::new()

function Record-Step {
    param([string]$Name, [scriptblock]$Action)
    Write-Host ">> $Name" -ForegroundColor Cyan
    try {
        $detail = & $Action
        $results.Add([ordered]@{ name = $Name; status = 'PASS'; detail = if ($detail) { "$detail" } else { 'OK' } })
        Write-Host "   PASS $(if ($detail) { "- $detail" })" -ForegroundColor Green
    }
    catch {
        $msg = $_.Exception.Message
        $results.Add([ordered]@{ name = $Name; status = 'FAIL'; detail = $msg })
        Write-Host "   FAIL - $msg" -ForegroundColor Red
    }
}

function Find-UiaElement {
    param(
        [System.Windows.Automation.AutomationElement]$Root,
        [string]$AutomationId = '',
        [string]$Name = '',
        [int]$TimeoutMs = 4000
    )
    $cond = if ($AutomationId) {
        New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::AutomationIdProperty, $AutomationId)
    }
    else {
        New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, $Name)
    }
    $deadline = [DateTime]::UtcNow.AddMilliseconds($TimeoutMs)
    while ([DateTime]::UtcNow -lt $deadline) {
        try {
            $found = $Root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $cond)
            if ($null -ne $found) { return $found }
        }
        catch { }
        Start-Sleep -Milliseconds 80
    }
    return $null
}

function Find-UiaByProcess {
    param(
        [int]$ProcessId,
        [string]$AutomationId = '',
        [string]$Name = '',
        [string]$NamePrefix = '',
        [System.Windows.Automation.ControlType]$ControlType,
        [int]$TimeoutMs = 3500
    )
    $pidCond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ProcessIdProperty, $ProcessId)
    if ($ControlType) {
        $typeCond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, $ControlType)
        $pidCond = New-Object System.Windows.Automation.AndCondition($pidCond, $typeCond)
    }
    $deadline = [DateTime]::UtcNow.AddMilliseconds($TimeoutMs)
    while ([DateTime]::UtcNow -lt $deadline) {
        try {
            if ($AutomationId) {
                $idCond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::AutomationIdProperty, $AutomationId)
                $found = [System.Windows.Automation.AutomationElement]::RootElement.FindFirst(
                    [System.Windows.Automation.TreeScope]::Descendants,
                    (New-Object System.Windows.Automation.AndCondition($pidCond, $idCond)))
                if ($null -ne $found) { return $found }
            }
            elseif ($Name) {
                $nCond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, $Name)
                $found = [System.Windows.Automation.AutomationElement]::RootElement.FindFirst(
                    [System.Windows.Automation.TreeScope]::Descendants,
                    (New-Object System.Windows.Automation.AndCondition($pidCond, $nCond)))
                if ($null -ne $found) { return $found }
            }
            elseif ($NamePrefix) {
                $all = [System.Windows.Automation.AutomationElement]::RootElement.FindAll([System.Windows.Automation.TreeScope]::Descendants, $pidCond)
                foreach ($el in $all) {
                    try {
                        if ($el.Current.Name -and $el.Current.Name.StartsWith($NamePrefix)) { return $el }
                    }
                    catch { }
                }
            }
        }
        catch { }
        Start-Sleep -Milliseconds 90
    }
    return $null
}

function Invoke-UiaElement {
    param([System.Windows.Automation.AutomationElement]$El)
    if ($null -eq $El) { throw 'Cannot invoke null UIA element.' }
    $pat = $null
    if ($El.TryGetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern, [ref]$pat)) {
        ([System.Windows.Automation.InvokePattern]$pat).Invoke()
        Start-Sleep -Milliseconds 140
        return
    }
    if ($El.TryGetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern, [ref]$pat)) {
        ([System.Windows.Automation.TogglePattern]$pat).Toggle()
        Start-Sleep -Milliseconds 140
        return
    }
    if ($El.TryGetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern, [ref]$pat)) {
        ([System.Windows.Automation.SelectionItemPattern]$pat).Select()
        Start-Sleep -Milliseconds 140
        return
    }
    throw "Element '$($El.Current.Name)' supports neither Invoke, Toggle, nor SelectionItem pattern."
}

function Expand-UiaElement {
    param([System.Windows.Automation.AutomationElement]$El)
    if ($null -eq $El) { throw 'Cannot expand null UIA element.' }
    $pat = $null
    if ($El.TryGetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern, [ref]$pat)) {
        ([System.Windows.Automation.ExpandCollapsePattern]$pat).Expand()
        Start-Sleep -Milliseconds 220
        return
    }
    Invoke-UiaElement $El
}

function Set-UiaValue {
    param([System.Windows.Automation.AutomationElement]$El, [string]$Value)
    if ($null -eq $El) { throw 'Cannot set value on null UIA element.' }
    $pat = $null
    if ($El.TryGetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern, [ref]$pat)) {
        ([System.Windows.Automation.ValuePattern]$pat).SetValue($Value)
        Start-Sleep -Milliseconds 150
        return
    }
    # AutoSuggestBox wraps an inner Edit (TextBox) supporting ValuePattern
    $editCond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Edit)
    $innerEdit = $El.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $editCond)
    if ($null -ne $innerEdit -and $innerEdit.TryGetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern, [ref]$pat)) {
        ([System.Windows.Automation.ValuePattern]$pat).SetValue($Value)
        Start-Sleep -Milliseconds 150
        return
    }
    throw "Element '$($El.Current.Name)' does not support ValuePattern."
}

function Invoke-MenuPath {
    param([System.Windows.Automation.AutomationElement]$WinEl, [int]$AppPid, [string[]]$Path)
    if ($Path.Length -lt 2) { throw 'Menu path requires at least 2 segments.' }
    $top = Find-UiaElement -Root $WinEl -Name $Path[0] -TimeoutMs 3000
    if ($null -eq $top) { throw "MenuBarItem '$($Path[0])' not found." }
    Expand-UiaElement $top

    for ($i = 1; $i -lt $Path.Length - 1; $i++) {
        $sub = Find-UiaByProcess -ProcessId $AppPid -Name $Path[$i] -TimeoutMs 3000
        if ($null -eq $sub) { $sub = Find-UiaByProcess -ProcessId $AppPid -NamePrefix $Path[$i] -TimeoutMs 2000 }
        if ($null -eq $sub) { throw "Submenu '$($Path[$i])' not found under '$($Path[0])'." }
        Expand-UiaElement $sub
    }

    $leafName = $Path[$Path.Length - 1]
    $leaf = Find-UiaByProcess -ProcessId $AppPid -Name $leafName -TimeoutMs 3000
    if ($null -eq $leaf) { $leaf = Find-UiaByProcess -ProcessId $AppPid -NamePrefix $leafName -TimeoutMs 2000 }
    if ($null -eq $leaf) { throw "Menu item '$leafName' not found." }
    Invoke-UiaElement $leaf
    Start-Sleep -Milliseconds 260
}

function Save-Shot {
    param([IntPtr]$Hwnd, [string]$FileName, [string]$Description)
    $fullPath = Join-Path $OutputDir $FileName
    $cap = [InkStoneUiHarness]::CaptureWindowPng($Hwnd, $fullPath, (-not $interactiveDesktop))
    if (-not (Test-Path -LiteralPath $fullPath -PathType Leaf) -or (Get-Item -LiteralPath $fullPath).Length -lt 4096) {
        throw "Screenshot invalid or empty: $fullPath"
    }
    $screenshots.Add([ordered]@{ path = $fullPath; description = $Description; width = $cap.Width; height = $cap.Height })
    Write-Host "   Saved screenshot: $fullPath ($($cap.Width)x$($cap.Height))" -ForegroundColor DarkCyan
    return $cap
}

function Find-WindowByTitle {
    param([int]$ProcessId, [string]$TitleSubstring, [int]$TimeoutMs = 6000)
    $pidCond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ProcessIdProperty, $ProcessId)
    $typeCond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Window)
    $winCond = New-Object System.Windows.Automation.AndCondition($pidCond, $typeCond)
    $deadline = [DateTime]::UtcNow.AddMilliseconds($TimeoutMs)
    while ([DateTime]::UtcNow -lt $deadline) {
        try {
            $windows = [System.Windows.Automation.AutomationElement]::RootElement.FindAll([System.Windows.Automation.TreeScope]::Descendants, $winCond)
            foreach ($w in $windows) {
                try {
                    if ($w.Current.NativeWindowHandle -ne 0 -and $w.Current.Name -and $w.Current.Name.Contains($TitleSubstring)) {
                        return $w
                    }
                }
                catch { }
            }
        }
        catch { }
        Start-Sleep -Milliseconds 100
    }
    return $null
}

$proc = $null
try {
    if ($WhatsNewAssets) {
        Record-Step 'Capture 6 real Windows v1.2.0 @2x What''s New assets (944x592, Dark & Light)' {
            $assetDir = Join-Path $RepoRoot 'app\InkStone.App\Assets\WhatsNew'
            New-Item -ItemType Directory -Force -Path $assetDir | Out-Null
            $tempData = Join-Path ([IO.Path]::GetTempPath()) ("InkStone-wn-assets-" + [Guid]::NewGuid().ToString('N'))
            New-Item -ItemType Directory -Force -Path $tempData | Out-Null
            try {
                $capProc = Start-Process -FilePath $ExePath -WorkingDirectory (Split-Path -Parent $ExePath) `
                    -ArgumentList "--capture-whatsnew-assets=$OutputDir" -Environment @{ LOCALAPPDATA = $tempData } -PassThru
                if (-not $capProc.WaitForExit(60000)) {
                    Stop-Process -Id $capProc.Id -Force -ErrorAction SilentlyContinue
                    throw 'What''s New asset capture timed out after 60s.'
                }
                if ($capProc.ExitCode -ne 0) {
                    throw "What's New asset capture failed with exit code $($capProc.ExitCode)."
                }
                $expected = @(
                    'whatsnew-eraser-dark.png',
                    'whatsnew-eraser-light.png',
                    'whatsnew-eyedropper-dark.png',
                    'whatsnew-eyedropper-light.png',
                    'whatsnew-shortcuts-dark.png',
                    'whatsnew-shortcuts-light.png'
                )
                foreach ($name in $expected) {
                    $src = Join-Path $OutputDir $name
                    if (-not (Test-Path -LiteralPath $src -PathType Leaf) -or (Get-Item -LiteralPath $src).Length -lt 20480) {
                        throw "Captured asset missing or suspiciously small: $src"
                    }
                    $dst = Join-Path $assetDir $name
                    Copy-Item -LiteralPath $src -Destination $dst -Force
                    $screenshots.Add([ordered]@{ path = $dst; description = "Windows v1.2.0 What's New @2x asset ($name)"; width = 944; height = 592 })
                }
                "Captured 6 real Windows v1.2.0 @2x assets (944x592) into $assetDir"
            }
            finally {
                Remove-Item -LiteralPath $tempData -Recurse -Force -ErrorAction SilentlyContinue
            }
        }
    }
    else {
    $launchArgs = [System.Collections.Generic.List[string]]::new()
    if ($useDemoStrokes) { $launchArgs.Add('--demo-strokes') }
    if (-not $AllowAutoWhatsNew -and -not $VerifyWhatsNew) { $launchArgs.Add('--skip-whats-new') }
    Write-Host "Launching InkStone Windows: $ExePath $($launchArgs -join ' ')" -ForegroundColor Green
    $startParams = @{
        FilePath         = $ExePath
        WorkingDirectory = (Split-Path -Parent $ExePath)
        PassThru         = $true
    }
    if ($launchArgs.Count -gt 0) { $startParams['ArgumentList'] = @($launchArgs.ToArray()) }
    $proc = Start-Process @startParams

    # Wait for the real WinUI 3 main window (skip UAC_InputIndicatorOverlayWnd)
    $hwnd = [IntPtr]::Zero
    $winEl = $null
    $pidCond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ProcessIdProperty, $proc.Id)
    $classCond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ClassNameProperty, 'WinUIDesktopWin32WindowClass')
    $winCond = New-Object System.Windows.Automation.AndCondition($pidCond, $classCond)

    $deadline = [DateTime]::UtcNow.AddSeconds(15)
    while ([DateTime]::UtcNow -lt $deadline) {
        if ($proc.HasExited) { throw "InkStone.App.exe exited prematurely with code $($proc.ExitCode)." }
        try {
            $foundWin = [System.Windows.Automation.AutomationElement]::RootElement.FindFirst([System.Windows.Automation.TreeScope]::Children, $winCond)
            if ($null -ne $foundWin -and $foundWin.Current.NativeWindowHandle -ne 0) {
                $winEl = $foundWin
                $hwnd = [IntPtr]$foundWin.Current.NativeWindowHandle
                break
            }
        }
        catch { }
        Start-Sleep -Milliseconds 150
    }
    if ($hwnd -eq [IntPtr]::Zero -or $null -eq $winEl) {
        throw 'Timed out waiting for InkStone WinUI 3 main window.'
    }

    # Wait for D3D12 SwapChainPanel attach + optional --demo-strokes completion
    Start-Sleep -Milliseconds 1600
    [InkStoneUiHarness]::BringToFront($hwnd)
    $winRect = [InkStoneUiHarness]::MoveAndResizeDip($hwnd, 1376, 910)
    $winEl = [System.Windows.Automation.AutomationElement]::FromHandle($hwnd)
    $dpiScale = [InkStoneUiHarness]::GetDpiScale($hwnd)
    Write-Host "Window ready: HWND=0x$($hwnd.ToString('X')) PID=$($proc.Id) Title='$($winEl.Current.Name)' Bounds=$($winRect.Width)x$($winRect.Height) DPI=$($dpiScale * 100)%" -ForegroundColor Green

    if ($VerifyWhatsNew) {
        Record-Step 'Verify What''s New v1.2.0 window via Help menu replay (Dark & Light, 3 chapters, UIA)' {
            foreach ($themeSpec in @(
                @{ Label = '深色'; Suffix = 'dark' },
                @{ Label = '浅色'; Suffix = 'light' }
            )) {
                Invoke-MenuPath -WinEl $winEl -AppPid $proc.Id -Path @('视图', '主题外观', $themeSpec.Label)
                Start-Sleep -Milliseconds 350

                Invoke-MenuPath -WinEl $winEl -AppPid $proc.Id -Path @('帮助', '砚绘新特性')
                $wnWin = Find-WindowByTitle -ProcessId $proc.Id -TitleSubstring '砚绘 1.2 新特性' -TimeoutMs 6000
                if ($null -eq $wnWin) { throw "What's New window did not open in $($themeSpec.Suffix) theme." }
                $wnHwnd = [IntPtr]$wnWin.Current.NativeWindowHandle
                Start-Sleep -Milliseconds 350

                $badge = Find-UiaElement -Root $wnWin -AutomationId 'TxtWhatsNewVersionBadge' -TimeoutMs 2500
                if ($null -eq $badge -or $badge.Current.Name -notmatch '1\.2\.0') {
                    throw "Version badge missing or invalid in $($themeSpec.Suffix) theme."
                }

                # Verify pager dot hit targets >= 28 DIP
                $wnScale = [InkStoneUiHarness]::GetDpiScale($wnHwnd)
                foreach ($dotId in 'BtnWhatsNewDot0', 'BtnWhatsNewDot1', 'BtnWhatsNewDot2') {
                    $dot = Find-UiaElement -Root $wnWin -AutomationId $dotId -TimeoutMs 2000
                    if ($null -eq $dot) { throw "Pager dot $dotId missing." }
                    $dr = $dot.Current.BoundingRectangle
                    if (($dr.Width / $wnScale) -lt 27.5 -or ($dr.Height / $wnScale) -lt 27.5) {
                        throw "Pager dot $dotId hit target smaller than 28x28 DIP: $([Math]::Round($dr.Width / $wnScale, 1))x$([Math]::Round($dr.Height / $wnScale, 1))."
                    }
                }

                foreach ($chIndex in 0, 1, 2) {
                    $chBtn = Find-UiaElement -Root $wnWin -AutomationId "BtnWhatsNewChapter$chIndex" -TimeoutMs 2500
                    if ($null -eq $chBtn) { throw "Chapter button $chIndex missing." }
                    Invoke-UiaElement $chBtn
                    Start-Sleep -Milliseconds 260

                    $cta = Find-UiaElement -Root $wnWin -AutomationId 'BtnWhatsNewOpenShortcuts' -TimeoutMs 400
                    $ctaVisible = ($null -ne $cta) -and (-not $cta.Current.IsOffscreen)
                    if ($chIndex -lt 2 -and $ctaVisible) { throw "Ch $($chIndex + 1) should hide Open Shortcuts CTA." }
                    if ($chIndex -eq 2 -and -not $ctaVisible) { throw 'Ch 3 must show Open Shortcuts CTA.' }

                    if ($interactiveDesktop) {
                        Save-Shot -Hwnd $wnHwnd -FileName "whatsnew-window-ch$($chIndex + 1)-$($themeSpec.Suffix).png" `
                            -Description "What's New v1.2.0 window chapter $($chIndex + 1) ($($themeSpec.Suffix))" | Out-Null
                    }
                }

                # Replay while open must reset to Ch 1 without creating a second window
                Invoke-MenuPath -WinEl $winEl -AppPid $proc.Id -Path @('帮助', '砚绘新特性')
                Start-Sleep -Milliseconds 300
                $headlineAfterReplay = Find-UiaElement -Root $wnWin -AutomationId 'TxtWhatsNewHeadline' -TimeoutMs 2000
                if ($null -eq $headlineAfterReplay -or $headlineAfterReplay.Current.Name -notmatch '画笔即橡皮') {
                    throw "Replay did not reset to Chapter 1 (got '$($headlineAfterReplay.Current.Name)')."
                }

                $startBtn = Find-UiaElement -Root $wnWin -AutomationId 'BtnWhatsNewStart' -TimeoutMs 2000
                if ($null -eq $startBtn) { throw 'Primary CTA BtnWhatsNewStart missing.' }
                Invoke-UiaElement $startBtn
                Start-Sleep -Milliseconds 250
            }

            if (-not $interactiveDesktop) {
                # Capture crisp live RenderTargetBitmap shots of WhatsNewWindow across all 3 chapters x Dark/Light
                $tempData = Join-Path ([IO.Path]::GetTempPath()) ("InkStone-wn-verify-" + [Guid]::NewGuid().ToString('N'))
                New-Item -ItemType Directory -Force -Path $tempData | Out-Null
                try {
                    $vProc = Start-Process -FilePath $ExePath -WorkingDirectory (Split-Path -Parent $ExePath) `
                        -ArgumentList "--capture-whatsnew-verify=$OutputDir" -Environment @{ LOCALAPPDATA = $tempData } -PassThru
                    if (-not $vProc.WaitForExit(60000)) {
                        Stop-Process -Id $vProc.Id -Force -ErrorAction SilentlyContinue
                        throw 'What''s New visual verification capture timed out.'
                    }
                    if ($vProc.ExitCode -ne 0) {
                        throw "What's New visual verification capture exited with code $($vProc.ExitCode)."
                    }
                    foreach ($suffix in 'dark', 'light') {
                        foreach ($ch in 1, 2, 3) {
                            $shot = Join-Path $OutputDir "whatsnew-window-ch$ch-$suffix.png"
                            if (-not (Test-Path -LiteralPath $shot -PathType Leaf) -or (Get-Item -LiteralPath $shot).Length -lt 20480) {
                                throw "Verification screenshot missing or empty: $shot"
                            }
                            $screenshots.Add([ordered]@{ path = $shot; description = "What's New v1.2.0 window chapter $ch ($suffix)"; width = 0; height = 0 })
                        }
                    }
                }
                finally {
                    Remove-Item -LiteralPath $tempData -Recurse -Force -ErrorAction SilentlyContinue
                }
            }
            'Verified What''s New v1.2.0 window (3 chapters x Dark/Light, >=28 DIP hit targets, Ch3 CTA, singleton Ch1 replay)'
        }
    }
    else {

    # 1. Studio UIA Accessibility Audit
    Record-Step 'Studio UIA accessibility audit' {
        $canvasEl = Find-UiaElement -Root $winEl -AutomationId 'CanvasSurface' -TimeoutMs 5000
        if ($null -eq $canvasEl) { throw 'CanvasSurface not found in UIA tree.' }
        $all = $winEl.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)
        $interactive = 0; $named = 0; $withId = 0
        $missingNames = [System.Collections.Generic.List[string]]::new()
        foreach ($el in $all) {
            try {
                $ct = $el.Current.ControlType
                if ($ct -in @(
                    [System.Windows.Automation.ControlType]::Button,
                    [System.Windows.Automation.ControlType]::Edit,
                    [System.Windows.Automation.ControlType]::ComboBox,
                    [System.Windows.Automation.ControlType]::CheckBox,
                    [System.Windows.Automation.ControlType]::Slider
                )) {
                    $name = $el.Current.Name
                    $aid = $el.Current.AutomationId
                    if ($name -match '^(Minimize|Maximize|Restore|Close|最小化|最大化|还原|关闭)$') { continue }
                    $interactive++
                    if (-not [string]::IsNullOrWhiteSpace($name)) { $named++ }
                    else { $missingNames.Add("$($ct.ProgrammaticName) (id='$aid')") }
                    if (-not [string]::IsNullOrWhiteSpace($aid)) { $withId++ }
                }
            }
            catch { }
        }
        if ($interactive -lt 15) { throw "Too few interactive Studio controls audited ($interactive)." }
        if ($missingNames.Count -gt 0) { throw "Unnamed interactive controls: $($missingNames -join ', ')" }
        "Audited $interactive interactive controls: $named/$interactive named, $withId with AutomationId"
    }

    Record-Step 'Document title and second-row studio commands' {
        $titleButton = Find-UiaElement -Root $winEl -AutomationId 'BtnDocumentTitle' -TimeoutMs 2500
        if ($null -eq $titleButton) { throw 'Document title is missing.' }
        $titleBounds = $titleButton.Current.BoundingRectangle
        $commandTop = $null
        foreach ($id in 'BtnTitleUndo', 'BtnTitleRedo', 'BtnTitleSave', 'BtnTitleExport', 'BtnTitleInspector') {
            $button = Find-UiaElement -Root $winEl -AutomationId $id -TimeoutMs 2500
            if ($null -eq $button -or $button.Current.IsOffscreen) { throw "Missing studio command $id." }
            $top = $button.Current.BoundingRectangle.Top
            if ($top -lt $titleBounds.Bottom -or ($null -ne $commandTop -and [Math]::Abs($top - $commandTop) -gt 2)) {
                throw "Studio command $id is outside the second row."
            }
            $commandTop = $top
        }
        Invoke-UiaElement $titleButton
        $titleBox = Find-UiaByProcess -ProcessId $proc.Id -AutomationId 'TxtRenameDocument' -TimeoutMs 2500
        $confirm = Find-UiaByProcess -ProcessId $proc.Id -AutomationId 'BtnConfirmRename' -TimeoutMs 2500
        if ($null -eq $titleBox -or $null -eq $confirm) { throw 'Document rename flyout did not open.' }
        Invoke-UiaElement $confirm
        'All five commands share a row below the document title, and the title opens its rename flyout'
    }

    # 2. Switch Studio to Dark mode & fit canvas
    Record-Step 'Switch Studio to Dark mode' {
        Invoke-MenuPath -WinEl $winEl -AppPid $proc.Id -Path @('视图', '主题外观', '深色')
        Invoke-MenuPath -WinEl $winEl -AppPid $proc.Id -Path @('视图', '适合窗口')
        Start-Sleep -Milliseconds 500
        'Dark theme active and canvas fitted'
    }

    # 3. Verify live D3D12 painting strokes, Kubelka-Munk pigment mixing, and Undo/Redo
    Record-Step 'Verify real painting strokes, pigment mixing, and Undo/Redo on D3D12 canvas' {
        $canvasEl = Find-UiaElement -Root $winEl -AutomationId 'CanvasSurface' -TimeoutMs 4000
        $cr = $canvasEl.Current.BoundingRectangle

        if (-not $useDemoStrokes) {
            # Interactive desktop: inject live mouse strokes directly onto CanvasSurface
            $artLeft = $cr.Left + $cr.Width * 0.28
            $artRight = $cr.Left + $cr.Width * 0.76
            $artY = $cr.Top + $cr.Height * 0.35
            $xs = [int[]]@(for ($i = 0; $i -lt 20; $i++) { [int]($artLeft + ($artRight - $artLeft) * $i / 19.0) })
            $ys = [int[]]@(for ($i = 0; $i -lt 20; $i++) { [int]($artY - [Math]::Sin($i / 19.0 * [Math]::PI * 2.0) * 40.0) })
            [InkStoneUiHarness]::DragPath($xs, $ys, 10)
            Start-Sleep -Milliseconds 300
        }

        # Verify Undo & Redo buttons respond to real stroke history
        $undoBtn = Find-UiaElement -Root $winEl -AutomationId 'BtnTitleUndo' -TimeoutMs 3000
        if ($null -eq $undoBtn -or -not $undoBtn.Current.IsEnabled) {
            throw 'Undo button is disabled — painting strokes did not commit to engine history.'
        }
        Invoke-UiaElement $undoBtn
        Start-Sleep -Milliseconds 250
        $redoBtn = Find-UiaElement -Root $winEl -AutomationId 'BtnTitleRedo' -TimeoutMs 3000
        if ($null -eq $redoBtn -or -not $redoBtn.Current.IsEnabled) {
            throw 'Redo button did not enable after invoking Undo.'
        }
        Invoke-UiaElement $redoBtn
        Start-Sleep -Milliseconds 400

        $winBounds = [InkStoneUiHarness]::GetWindowBounds($hwnd)
        $darkCap = Save-Shot -Hwnd $hwnd -FileName '01-studio-dark.png' -Description 'Dark mode Studio with multi-brush and Kubelka-Munk pigment mixing'

        $relX = [int]([Math]::Max(0, $cr.Left - $winBounds.Left))
        $relY = [int]([Math]::Max(0, $cr.Top - $winBounds.Top))
        $stats = [InkStoneUiHarness]::AnalyzeCanvasRegion($darkCap.Bgra, $darkCap.Width, $darkCap.Height, $relX, $relY, [int]$cr.Width, [int]$cr.Height)
        if ($stats.WhitePaperPixels -lt 500) {
            throw "D3D12 SwapChainPanel paper missing (WhitePaperPixels=$($stats.WhitePaperPixels))."
        }
        if ($stats.MatteR -gt 65 -or $stats.MatteG -gt 65 -or $stats.MatteB -gt 65) {
            throw "Dark matte color out of range: RGB=($([int]$stats.MatteR),$([int]$stats.MatteG),$([int]$stats.MatteB))."
        }
        if ($useDemoStrokes -and ($stats.GreenMixPixels -lt 10 -or $stats.VioletMixPixels -lt 10)) {
            throw "Expected Kubelka-Munk pigment-mixed pixels missing: green=$($stats.GreenMixPixels), violet=$($stats.VioletMixPixels), yellow=$($stats.YellowPixels), blue=$($stats.BluePixels)"
        }
        "Dark matte RGB=($([int]$stats.MatteR),$([int]$stats.MatteG),$([int]$stats.MatteB)), paper=$($stats.WhitePaperPixels), ink=$($stats.InkStrokePixels), greenMix=$($stats.GreenMixPixels), violetMix=$($stats.VioletMixPixels)"
    }

    # 4. Inspector Brush Studio + Brush Library GPU Previews + Inline Search
    Record-Step 'Inspector Brush Studio and Brush Library panels' {
        Invoke-MenuPath -WinEl $winEl -AppPid $proc.Id -Path @('工具', '显示笔刷参数')
        Invoke-MenuPath -WinEl $winEl -AppPid $proc.Id -Path @('工具', '打开笔刷库')
        Start-Sleep -Milliseconds 800

        $dial = Find-UiaElement -Root $winEl -AutomationId 'BrushTipAngleDial' -TimeoutMs 3000
        if ($null -eq $dial) { throw 'BrushStudioPanel Angle Dial did not open.' }
        $searchBtn = Find-UiaElement -Root $winEl -AutomationId 'BrushSearchOpenButton' -TimeoutMs 3000
        if ($null -eq $searchBtn) { throw 'BrushLibraryPanel search button not visible.' }

        Save-Shot -Hwnd $hwnd -FileName '02-studio-brush-inspector.png' -Description 'Dark Studio with Brush Studio and Brush Library GPU previews' | Out-Null

        # Exercise inline brush search via UIA ValuePattern
        Invoke-UiaElement $searchBtn
        $searchBox = Find-UiaElement -Root $winEl -AutomationId 'BrushInlineSearchBox' -TimeoutMs 2500
        if ($null -eq $searchBox) { throw 'BrushInlineSearchBox did not appear.' }
        Set-UiaValue -El $searchBox -Value '6B'
        Start-Sleep -Milliseconds 250
        Set-UiaValue -El $searchBox -Value ''
        Start-Sleep -Milliseconds 200
        'Brush Studio, GPU Brush Library previews, and inline search verified'
    }

    # 5. Gradient Panel, Layers Thumbnails, Color Modes, Floating Panel, and Inspector Collapse
    Record-Step 'Inspector Gradient panel, Layers thumbnails, collapse, and floating panel' {
        Invoke-MenuPath -WinEl $winEl -AppPid $proc.Id -Path @('工具', '渐变')
        Start-Sleep -Milliseconds 350

        $layersTab = Find-UiaElement -Root $winEl -Name '图层' -TimeoutMs 3000
        if ($null -ne $layersTab) { Invoke-UiaElement $layersTab }
        Start-Sleep -Milliseconds 500

        $applyMap = Find-UiaElement -Root $winEl -AutomationId 'GradientApplyMapButton' -TimeoutMs 3000
        if ($null -eq $applyMap) { throw 'GradientPanel did not open.' }
        Save-Shot -Hwnd $hwnd -FileName '03-studio-gradient-layers.png' -Description 'Dark Studio with Gradient editor and Layers panel thumbnails' | Out-Null

        # Return to the Color tab and verify the numeric pickers and the direct-manipulation wheel.
        Invoke-MenuPath -WinEl $winEl -AppPid $proc.Id -Path @('工具', '画笔')
        $colorTab = Find-UiaElement -Root $winEl -Name '颜色' -TimeoutMs 3000
        if ($null -ne $colorTab) { Invoke-UiaElement $colorTab }
        Start-Sleep -Milliseconds 250
        foreach ($modeId in @('ColorModeHsb', 'ColorModeRgb', 'ColorModeHsl', 'ColorModeLab', 'ColorModeWheel')) {
            $mBtn = Find-UiaElement -Root $winEl -AutomationId $modeId -TimeoutMs 2500
            if ($null -eq $mBtn) { throw "Color mode button $modeId missing." }
            Invoke-UiaElement $mBtn
            Start-Sleep -Milliseconds 120
            if ($modeId -eq 'ColorModeHsb') {
                foreach ($name in 'HSB 色相', 'HSB 饱和度', 'HSB 明度') {
                    $channel = Find-UiaElement -Root $winEl -Name $name -TimeoutMs 1000
                    if ($null -eq $channel -or $channel.Current.IsOffscreen) { throw "HSB channel missing: $name" }
                }
            }
        }
        $numericHue = Find-UiaElement -Root $winEl -Name 'HSB 色相' -TimeoutMs 150
        if ($null -ne $numericHue -and -not $numericHue.Current.IsOffscreen) { throw 'HSB sliders are visible in wheel mode.' }

        $windowType = [System.Windows.Automation.ControlType]::Window
        foreach ($recallFromSidebar in $false, $true) {
            $detachBtn = Find-UiaElement -Root $winEl -AutomationId 'BtnDetachUpperPanel' -TimeoutMs 2500
            if ($null -eq $detachBtn -or -not $detachBtn.Current.IsEnabled) { throw 'BtnDetachUpperPanel unavailable.' }
            Invoke-UiaElement $detachBtn

            $floatingWindow = Find-UiaByProcess -ProcessId $proc.Id -Name '颜色' -ControlType $windowType
            if ($null -eq $floatingWindow) { throw 'Floating Color window did not open.' }
            $floatingWheel = Find-UiaElement -Root $floatingWindow -AutomationId 'ColorModeWheel' -TimeoutMs 2500
            if ($null -eq $floatingWheel -or $floatingWheel.Current.IsOffscreen) { throw 'Color wheel mode missing in floating window.' }

            if ($recallFromSidebar) {
                $recallBtn = Find-UiaElement -Root $winEl -Name '收回侧边栏' -TimeoutMs 2500
                if ($null -eq $recallBtn) { throw 'Sidebar recall button did not appear.' }
                Invoke-UiaElement $recallBtn
            }
            else {
                if ($interactiveDesktop) {
                    $floatingHwnd = [IntPtr]$floatingWindow.Current.NativeWindowHandle
                    $before = [InkStoneUiHarness]::GetWindowBounds($floatingHwnd)
                    $scale = [InkStoneUiHarness]::GetDpiScale($floatingHwnd)
                    $x = [int]($before.Left + $before.Width / 2)
                    $y = [int]($before.Top + 16 * $scale)
                    [InkStoneUiHarness]::DragPath([int[]]@($x, ($x - 16), ($x - 40), ($x - 60)), [int[]]@($y, $y, $y, $y), 30)
                    $after = [InkStoneUiHarness]::GetWindowBounds($floatingHwnd)
                    if ($after.Left -ge ($before.Left - 20)) { throw 'Dragging the floating title bar did not move its window.' }
                }

                $closeBtn = Find-UiaElement -Root $floatingWindow -Name '关闭' -TimeoutMs 250
                if ($null -eq $closeBtn) { $closeBtn = Find-UiaElement -Root $floatingWindow -Name 'Close' -TimeoutMs 250 }
                if ($null -ne $closeBtn) {
                    Invoke-UiaElement $closeBtn
                }
                else {
                    $windowPattern = $null
                    if (-not $floatingWindow.TryGetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern, [ref]$windowPattern)) {
                        throw 'Floating Color window does not expose a native close action.'
                    }
                    ([System.Windows.Automation.WindowPattern]$windowPattern).Close()
                }
            }

            $dockedWheel = Find-UiaElement -Root $winEl -AutomationId 'ColorModeWheel' -TimeoutMs 2500
            if ($null -eq $dockedWheel -or $dockedWheel.Current.IsOffscreen) { throw 'Color wheel mode did not return to the sidebar.' }
            $remainingWindow = Find-UiaByProcess -ProcessId $proc.Id -Name '颜色' -ControlType $windowType -TimeoutMs 400
            if ($null -ne $remainingWindow) { throw 'Floating Color window remained open after docking.' }
        }

        # Test Inspector collapse & restore via BtnTitleInspector
        $inspBtn = Find-UiaElement -Root $winEl -AutomationId 'BtnTitleInspector' -TimeoutMs 2500
        if ($null -eq $inspBtn) { throw 'BtnTitleInspector not found.' }
        Invoke-UiaElement $inspBtn
        Start-Sleep -Milliseconds 350
        $tabsGone = Find-UiaElement -Root $winEl -AutomationId 'InspectorUpperTabs' -TimeoutMs 400
        if ($null -ne $tabsGone -and -not $tabsGone.Current.IsOffscreen) {
            throw 'Inspector did not collapse when toggling BtnTitleInspector.'
        }
        Invoke-UiaElement $inspBtn
        Start-Sleep -Milliseconds 400
        $tabsBack = Find-UiaElement -Root $winEl -AutomationId 'InspectorUpperTabs' -TimeoutMs 2500
        if ($null -eq $tabsBack) { throw 'Inspector did not restore on second toggle.' }

        'Gradient panel, Color modes, repeated detach and dock via native close and sidebar recall, and Inspector collapse verified'
    }

    # 6. Light Mode Studio
    Record-Step 'Switch Studio to Light mode and verify theme matte' {
        Invoke-MenuPath -WinEl $winEl -AppPid $proc.Id -Path @('视图', '主题外观', '浅色')
        Invoke-MenuPath -WinEl $winEl -AppPid $proc.Id -Path @('视图', '适合窗口')
        Start-Sleep -Milliseconds 650

        $winBounds = [InkStoneUiHarness]::GetWindowBounds($hwnd)
        $lightCap = Save-Shot -Hwnd $hwnd -FileName '04-studio-light.png' -Description 'Light mode Studio with strokes, Color Wheel, and Layers'

        $canvasEl = Find-UiaElement -Root $winEl -AutomationId 'CanvasSurface' -TimeoutMs 2500
        $cr = $canvasEl.Current.BoundingRectangle
        $relX = [int]([Math]::Max(0, $cr.Left - $winBounds.Left))
        $relY = [int]([Math]::Max(0, $cr.Top - $winBounds.Top))
        $stats = [InkStoneUiHarness]::AnalyzeCanvasRegion($lightCap.Bgra, $lightCap.Width, $lightCap.Height, $relX, $relY, [int]$cr.Width, [int]$cr.Height)
        if ($stats.MatteR -lt 180 -or $stats.MatteG -lt 180 -or $stats.MatteB -lt 180) {
            throw "Light mode matte did not switch to light neutral (#E5E6E8); measured RGB=($([int]$stats.MatteR),$([int]$stats.MatteG),$([int]$stats.MatteB))."
        }
        "Light matte RGB=($([int]$stats.MatteR),$([int]$stats.MatteG),$([int]$stats.MatteB)), paper=$($stats.WhitePaperPixels)"
    }

    # 7. Compact Window (850 x 650 DIPs)
    Record-Step 'Compact 850x650 Studio layout verification' {
        [InkStoneUiHarness]::MoveAndResizeDip($hwnd, 850, 650) | Out-Null
        $smudgeBtn = Find-UiaElement -Root $winEl -AutomationId 'BtnTool_Smudge' -TimeoutMs 2500
        if ($null -ne $smudgeBtn) { Invoke-UiaElement $smudgeBtn }
        Start-Sleep -Milliseconds 250
        $axisLock = Find-UiaElement -Root $winEl -AutomationId 'ToggleAxisLock' -TimeoutMs 2500
        if ($null -ne $axisLock) { Invoke-UiaElement $axisLock }
        if ($interactiveDesktop) {
            [InkStoneUiHarness]::BringToFront($hwnd)
            [InkStoneUiHarness]::SendKeyCombo([ushort[]]@(0x11), 0x30) # Ctrl+0
        }
        else {
            Invoke-MenuPath -WinEl $winEl -AppPid $proc.Id -Path @('视图', '适合窗口')
        }
        Start-Sleep -Milliseconds 500

        Save-Shot -Hwnd $hwnd -FileName '05-studio-compact.png' -Description 'Compact 850x650 Light Studio with Smudge dual-axis unlocked' | Out-Null

        # Restore 1376x910 + Brush + Dark mode
        [InkStoneUiHarness]::MoveAndResizeDip($hwnd, 1376, 910) | Out-Null
        $brushBtn = Find-UiaElement -Root $winEl -AutomationId 'BtnTool_Brush' -TimeoutMs 2500
        if ($null -ne $brushBtn) { Invoke-UiaElement $brushBtn }
        Invoke-MenuPath -WinEl $winEl -AppPid $proc.Id -Path @('视图', '主题外观', '深色')
        Start-Sleep -Milliseconds 450
        'Compact 850x650 layout verified and restored to 1376x910'
    }

    # 8. New Canvas Dialog
    Record-Step 'New Canvas dialog verification' {
        Invoke-MenuPath -WinEl $winEl -AppPid $proc.Id -Path @('文件', '新建画布')
        Start-Sleep -Milliseconds 500

        $dlg = Find-UiaElement -Root $winEl -AutomationId 'NewCanvasDialog' -TimeoutMs 3500
        if ($null -eq $dlg) { $dlg = Find-UiaByProcess -ProcessId $proc.Id -AutomationId 'NewCanvasDialog' -TimeoutMs 2000 }
        if ($null -eq $dlg) { throw 'NewCanvasDialog did not open.' }
        $wBox = Find-UiaElement -Root $dlg -AutomationId 'NewCanvasWidthBox' -TimeoutMs 2500
        if ($null -eq $wBox) { throw 'NewCanvasWidthBox missing inside NewCanvasDialog.' }

        Save-Shot -Hwnd $hwnd -FileName '06-new-canvas-dialog.png' -Description 'New Canvas dialog with artboard presets and color spaces' | Out-Null

        $cancelBtn = Find-UiaElement -Root $dlg -Name '取消' -TimeoutMs 2500
        if ($null -eq $cancelBtn) { throw 'Cancel button not found in NewCanvasDialog.' }
        Invoke-UiaElement $cancelBtn
        Start-Sleep -Milliseconds 350
        'NewCanvasDialog verified and closed cleanly'
    }

    # 9. Gallery & Templates Studio (Native WinUI 3 NavigationView + AutoSuggestBox + Top-Left Back)
    Record-Step 'Gallery NavigationView, AutoSuggestBox search, and Templates studio' {
        $saveBtn = Find-UiaElement -Root $winEl -AutomationId 'BtnTitleSave' -TimeoutMs 2500
        if ($null -ne $saveBtn) {
            Invoke-UiaElement $saveBtn
            Start-Sleep -Milliseconds 900
        }
        $undoAfterSave = Find-UiaElement -Root $winEl -AutomationId 'BtnTitleUndo' -TimeoutMs 2500
        if ($null -eq $undoAfterSave -or -not $undoAfterSave.Current.IsEnabled) {
            throw 'Saving the current painting cleared its undo history.'
        }

        $galleryToggle = Find-UiaElement -Root $winEl -AutomationId 'BtnTitleBarGallery' -TimeoutMs 3000
        if ($null -eq $galleryToggle) { throw 'BtnTitleBarGallery not found.' }
        Invoke-UiaElement $galleryToggle
        Start-Sleep -Milliseconds 750

        # Verify native top-left Back button appeared and redundant Studio Gallery button is hidden
        $backBtn = Find-UiaElement -Root $winEl -AutomationId 'BtnTitleBarBack' -TimeoutMs 3000
        if ($null -eq $backBtn) { throw 'Top-left BtnTitleBarBack not visible in Gallery mode.' }

        $grid = Find-UiaElement -Root $winEl -AutomationId 'GalleryArtworkGrid' -TimeoutMs 3500
        if ($null -eq $grid) { throw 'GalleryArtworkGrid not visible after entering Gallery.' }
        Save-Shot -Hwnd $hwnd -FileName '07-gallery-dark.png' -Description 'Native WinUI 3 Gallery NavigationView with saved cover thumbnail' | Out-Null

        # Switch to Templates studio + exercise always-visible AutoSuggestBox
        $tplNav = Find-UiaElement -Root $winEl -AutomationId 'GalleryNavTemplates' -TimeoutMs 3000
        if ($null -eq $tplNav) { throw 'GalleryNavTemplates not found.' }
        Invoke-UiaElement $tplNav
        Start-Sleep -Milliseconds 500

        $searchBox = Find-UiaElement -Root $winEl -AutomationId 'GalleryInlineSearchBox' -TimeoutMs 2500
        if ($null -eq $searchBox) { throw 'GalleryInlineSearchBox (AutoSuggestBox) not found.' }
        Set-UiaValue -El $searchBox -Value '4000'
        Start-Sleep -Milliseconds 250
        Set-UiaValue -El $searchBox -Value ''
        Start-Sleep -Milliseconds 250

        $createBtn = Find-UiaElement -Root $winEl -AutomationId 'TemplateCreateButton' -TimeoutMs 2500
        if ($null -eq $createBtn) { throw 'TemplateCreateButton missing in Templates studio.' }
        Save-Shot -Hwnd $hwnd -FileName '08-gallery-templates.png' -Description 'Native WinUI 3 Gallery Templates studio with canvas properties' | Out-Null

        # Verify top-left Back button returns cleanly to Studio
        Invoke-UiaElement $backBtn
        Start-Sleep -Milliseconds 400
        $canvasBack = Find-UiaElement -Root $winEl -AutomationId 'CanvasSurface' -TimeoutMs 3000
        if ($null -eq $canvasBack) { throw 'BtnTitleBarBack did not return to Studio.' }

        'Gallery NavigationView, AutoSuggestBox search, Templates studio, and top-left Back verified'
    }
    }
    }
}
finally {
    if ($null -ne $proc -and -not $proc.HasExited -and -not $KeepOpen) {
        try { $proc.CloseMainWindow() | Out-Null } catch { }
        if (-not $proc.WaitForExit(3000)) {
            try { Stop-Process -Id $proc.Id -Force -ErrorAction SilentlyContinue } catch { }
        }
    }
}

$failed = @($results | Where-Object { $_.status -eq 'FAIL' }).Count
$report = [ordered]@{
    executable         = $ExePath
    outputDir          = $OutputDir
    interactiveDesktop = $interactiveDesktop
    demoStrokesMode    = $useDemoStrokes
    passed             = $results.Count - $failed
    failed             = $failed
    results            = @($results.ToArray())
    screenshots        = @($screenshots.ToArray())
}

$reportPath = Join-Path $OutputDir 'ui-audit-results.json'
$report | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $reportPath -Encoding utf8
Write-Host "`nUI Verification Summary: Passed=$($report.passed) | Failed=$failed | Report=$reportPath" -ForegroundColor $(if ($failed -eq 0) { 'Green' } else { 'Red' })
if ($failed -gt 0) { exit 1 }
exit 0
