using System;
using System.Runtime.InteropServices;

namespace InkStone.App.Shortcuts.Win32;

/// <summary>
/// Win32 top-level window subclass (SetWindowSubclass) providing OS-level guards
/// unavailable at the XAML routed-event layer:
///   - SC_KEYMENU suppression for Alt+Space ONLY when canvas is focused AND Alt+Space is bound
///     (preserving Windows system accessibility menu outside canvas and when unbound).
///   - SC_KEYMENU suppression for bare Alt release (after Alt temporary eyedropper) &amp; F10,
///     preventing MenuBar mnemonic focus hijack and system beep.
///   - WM_SYSCHAR(' ') suppression when Alt+Space is canvas-captured.
///   - WM_IME_STARTCOMPOSITION cancellation when canvas IME guard is active.
///   - WM_INPUTLANGCHANGE cache invalidation for QWERTZ/AZERTY/AltGr detection.
///   - PeekMessage lookahead for AltGr synthetic LControl + RAlt pair detection.
/// </summary>
public sealed class Win32WindowKeyboardHook : IDisposable
{
    private const uint WmKillFocus = 0x0008;
    private const uint WmNcDestroy = 0x0082;
    private const uint WmActivate = 0x0006;
    private const uint WmInputLangChange = 0x0051;
    private const uint WmKeyDown = 0x0100;
    private const uint WmSysKeyDown = 0x0104;
    private const uint WmSysChar = 0x0106;
    private const uint WmImeStartComposition = 0x010D;
    private const uint WmSysCommand = 0x0112;
    private const uint WmKeyFirst = 0x0100;
    private const uint WmKeyLast = 0x0109;
    private const uint PmNoRemove = 0x0000;
    private const nuint ScKeyMenu = 0xF100;
    private const nuint SubclassId = 0x49534B42; // 'ISKB'

    private readonly nint _hwnd;
    private readonly Func<bool> _shouldSuppressAltSpace;
    private readonly Func<bool> _shouldSuppressBareAltMenu;
    private readonly Func<bool> _shouldSuppressIme;
    private readonly Action? _onFocusLost;
    private readonly Action? _onInputLanguageChanged;
    private readonly Win32ImeGuard? _imeGuard;
    private readonly SubclassProc _proc;
    private bool _installed;
    private bool _disposed;

    public Win32WindowKeyboardHook(
        nint hwnd,
        Func<bool> shouldSuppressAltSpace,
        Func<bool> shouldSuppressBareAltMenu,
        Func<bool> shouldSuppressIme,
        Action? onFocusLost = null,
        Action? onInputLanguageChanged = null,
        Win32ImeGuard? imeGuard = null)
    {
        _hwnd = hwnd;
        _shouldSuppressAltSpace = shouldSuppressAltSpace;
        _shouldSuppressBareAltMenu = shouldSuppressBareAltMenu;
        _shouldSuppressIme = shouldSuppressIme;
        _onFocusLost = onFocusLost;
        _onInputLanguageChanged = onInputLanguageChanged;
        _imeGuard = imeGuard;
        _proc = WindowMessage;

        if (_hwnd != 0)
            _installed = SetWindowSubclass(_hwnd, _proc, SubclassId, 0);
    }

    private nint WindowMessage(nint hwnd, uint msg, nuint wParam, nint lParam, nuint subclassId, nuint refData)
    {
        switch (msg)
        {
            case WmSysCommand when (wParam & 0xFFF0) == ScKeyMenu:
            {
                long keyChar = lParam.ToInt64();
                if (keyChar == 0x20 /* Space */)
                {
                    if (_shouldSuppressAltSpace())
                        return 0;
                }
                else if (keyChar == 0 /* Bare Alt release or F10 */)
                {
                    if (_shouldSuppressBareAltMenu())
                        return 0;
                }
                break;
            }

            case WmSysChar when wParam == 0x20 /* Space */:
            {
                if (_shouldSuppressAltSpace())
                    return 0;
                break;
            }

            case WmImeStartComposition:
            {
                if (_shouldSuppressIme())
                {
                    _imeGuard?.CancelActiveComposition(hwnd);
                    return 0;
                }
                break;
            }

            case WmInputLangChange:
            {
                Win32KeyboardLayout.InvalidateCache();
                _onInputLanguageChanged?.Invoke();
                break;
            }

            case WmActivate when (wParam & 0xFFFF) == 0 /* WA_INACTIVE */:
            case WmKillFocus:
            {
                _onFocusLost?.Invoke();
                break;
            }

            case WmNcDestroy:
            {
                Dispose();
                return DefSubclassProc(hwnd, msg, wParam, lParam);
            }
        }

        return DefSubclassProc(hwnd, msg, wParam, lParam);
    }

    /// <summary>
    /// Peeks the Win32 message queue (without removing) to detect whether a Left Ctrl
    /// keydown is immediately followed by an extended Right Alt keydown within
    /// AltGrFilter.SyntheticPairWindowMs (classic Windows ISO AltGr injection).
    /// </summary>
    public static bool PeekNextRightAltAtSameTime(uint currentMessageTimeMs)
    {
        if (!PeekMessageW(out var next, 0, WmKeyFirst, WmKeyLast, PmNoRemove))
            return false;

        if (next.Message is not (WmKeyDown or WmSysKeyDown))
            return false;

        var nextKey = WinScanCodeMap.FromWin32LParam(next.LParam);
        if (nextKey != WinScanCodeMap.RightAlt)
            return false;

        uint delta = unchecked(next.Time - currentMessageTimeMs);
        return delta <= AltGrFilter.SyntheticPairWindowMs;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_installed && _hwnd != 0)
        {
            RemoveWindowSubclass(_hwnd, _proc, SubclassId);
            _installed = false;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeMsg
    {
        public nint Hwnd;
        public uint Message;
        public nuint WParam;
        public nint LParam;
        public uint Time;
        public int PtX;
        public int PtY;
    }

    private delegate nint SubclassProc(nint hwnd, uint msg, nuint wp, nint lp, nuint subclassId, nuint refData);

    [DllImport("comctl32.dll")]
    private static extern bool SetWindowSubclass(nint hwnd, SubclassProc proc, nuint id, nuint data);

    [DllImport("comctl32.dll")]
    private static extern bool RemoveWindowSubclass(nint hwnd, SubclassProc proc, nuint id);

    [DllImport("comctl32.dll")]
    private static extern nint DefSubclassProc(nint hwnd, uint msg, nuint wp, nint lp);

    [DllImport("user32.dll")]
    private static extern bool PeekMessageW(out NativeMsg lpMsg, nint hwnd, uint minFilter, uint maxFilter, uint removeMsg);
}
