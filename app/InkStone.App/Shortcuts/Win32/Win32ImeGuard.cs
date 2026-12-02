using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace InkStone.App.Shortcuts.Win32;

/// <summary>
/// Focus-gated Win32 IMM32 guard that suppresses CJK IME composition popups
/// (Microsoft Pinyin / Sogou / Rime / WeChat IME) while the painting canvas or a
/// shortcut recorder capsule is active, and immediately restores the default IME
/// context when focus enters any editable text control (layer rename, Hex box,
/// canvas dimensions, shortcut search) without mutating the user's Chinese mode bit.
/// </summary>
public sealed partial class Win32ImeGuard : IDisposable
{
    private const uint IaceDefault = 0x0010;
    private const uint NiCompositionStr = 0x0015;
    private const uint CpsCancel = 0x0004;

    private readonly HashSet<nint> _suppressedHwnds = [];
    private bool _disposed;

    /// <summary>
    /// Enables or disables IME composition on the top-level HWND and its currently
    /// focused WinUI input child HWND.
    /// </summary>
    public void SetSuppressed(nint topHwnd, bool suppress)
    {
        if (_disposed || topHwnd == 0) return;

        nint focusHwnd = GetFocus();
        bool focusBelongsToWindow = focusHwnd != 0 &&
            (focusHwnd == topHwnd || IsChild(topHwnd, focusHwnd));

        if (suppress)
        {
            SuppressHwnd(topHwnd);
            if (focusBelongsToWindow && focusHwnd != topHwnd)
                SuppressHwnd(focusHwnd);
        }
        else
        {
            RestoreAll();
            if (focusBelongsToWindow)
                ImmAssociateContextEx(focusHwnd, 0, IaceDefault);
            ImmAssociateContextEx(topHwnd, 0, IaceDefault);
        }
    }

    public void CancelActiveComposition(nint hwnd)
    {
        if (hwnd == 0) return;
        nint himc = ImmGetContext(hwnd);
        if (himc == 0) return;
        try
        {
            ImmNotifyIME(himc, NiCompositionStr, CpsCancel, 0);
        }
        finally
        {
            ImmReleaseContext(hwnd, himc);
        }
    }

    private void SuppressHwnd(nint hwnd)
    {
        if (hwnd == 0) return;
        CancelActiveComposition(hwnd);
        _suppressedHwnds.Add(hwnd);
        // Always re-apply ImmAssociateContextEx(hwnd, 0, 0) in case Alt+Tab or TSF re-associated the shared child HWND.
        ImmAssociateContextEx(hwnd, 0, 0);
    }

    public void RestoreAll()
    {
        if (_suppressedHwnds.Count == 0) return;
        foreach (nint hwnd in _suppressedHwnds)
        {
            if (hwnd != 0 && IsWindow(hwnd))
                ImmAssociateContextEx(hwnd, 0, IaceDefault);
        }
        _suppressedHwnds.Clear();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        RestoreAll();
    }

    [LibraryImport("imm32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ImmAssociateContextEx(nint hwnd, nint himc, uint flags);

    [LibraryImport("imm32.dll")]
    private static partial nint ImmGetContext(nint hwnd);

    [LibraryImport("imm32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ImmReleaseContext(nint hwnd, nint himc);

    [LibraryImport("imm32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ImmNotifyIME(nint himc, uint dwAction, uint dwIndex, uint dwValue);

    [LibraryImport("user32.dll")]
    private static partial nint GetFocus();

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsChild(nint hWndParent, nint hWnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsWindow(nint hWnd);
}
