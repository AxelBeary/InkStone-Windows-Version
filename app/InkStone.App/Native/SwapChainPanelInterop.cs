using System;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WinRT;

namespace InkStone.App.Native;

/// <summary>
/// WinUI 3 ISwapChainPanelNative COM interop and Win32 windowing helpers.
/// </summary>
public static partial class SwapChainPanelInterop
{
    /// <summary>IID of Microsoft.UI.Xaml.Controls.ISwapChainPanelNative (WinUI 3).</summary>
    public static readonly Guid IidSwapChainPanelNative = new("63aad0b8-7c24-40ff-85a8-640d944cc325");

    [LibraryImport("user32.dll")]
    public static partial uint GetDpiForWindow(nint hwnd);

    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial nint SetWindowLongPtrW(nint hwnd, int nIndex, nint dwNewLong);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetCursorPos(out PointInt32Native lpPoint);

    [LibraryImport("user32.dll")]
    public static partial short GetAsyncKeyState(int vKey);

    private const int GwlHwndParent = -8;

    [StructLayout(LayoutKind.Sequential)]
    public struct PointInt32Native
    {
        public int X;
        public int Y;
    }

    /// <summary>
    /// Acquires a raw COM IUnknown* pointer (with +1 refcount) for a WinUI 3 SwapChainPanel.
    /// Caller MUST call Marshal.Release(ptr) after passing it to inkstone_present_attach_panel.
    /// </summary>
    public static nint GetSwapChainPanelUnknown(SwapChainPanel panel)
    {
        ArgumentNullException.ThrowIfNull(panel);
        return MarshalInspectable<SwapChainPanel>.FromManaged(panel);
    }

    public static double GetWindowDpiScale(Window window)
    {
        nint hwnd = Win32Interop.GetWindowFromWindowId(window.AppWindow.Id);
        uint dpi = GetDpiForWindow(hwnd);
        return dpi > 0 ? dpi / 96.0 : 1.0;
    }

    public static nint GetWindowHandle(Window window) =>
        Win32Interop.GetWindowFromWindowId(window.AppWindow.Id);

    public static void SetOwnerWindow(Window child, Window owner)
    {
        nint childHwnd = GetWindowHandle(child);
        nint ownerHwnd = GetWindowHandle(owner);
        if (childHwnd != 0 && ownerHwnd != 0)
        {
            SetWindowLongPtrW(childHwnd, GwlHwndParent, ownerHwnd);
        }
    }

    public static void ApplyAppIcon(AppWindow appWindow)
    {
        string iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "InkStone.ico");
        if (File.Exists(iconPath))
        {
            appWindow.SetIcon(iconPath);
        }
    }

    public static (uint WidthPx, uint HeightPx) GetPrimaryDisplayPixels(Window window)
    {
        try
        {
            var displayArea = DisplayArea.GetFromWindowId(window.AppWindow.Id, DisplayAreaFallback.Primary);
            return ((uint)Math.Max(1, displayArea.OuterBounds.Width), (uint)Math.Max(1, displayArea.OuterBounds.Height));
        }
        catch
        {
            return (2560, 1440);
        }
    }
}
