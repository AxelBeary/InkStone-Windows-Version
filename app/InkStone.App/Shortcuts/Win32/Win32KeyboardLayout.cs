using System;
using System.Runtime.InteropServices;

namespace InkStone.App.Shortcuts.Win32;

/// <summary>
/// Win32 keyboard layout utilities:
///   - Live HKL-aware keycap naming via MapVirtualKeyExW + GetKeyNameTextW (QWERTZ/AZERTY accurate)
///   - AltGr layout capability detection via VkKeyScanExW (cached per HKL)
///   - Left/Right physical modifier key state queries via GetKeyState
/// </summary>
public static partial class Win32KeyboardLayout
{
    private const uint MapvkVscToVkEx = 3;
    private const int VkLShift = 0xA0;
    private const int VkRShift = 0xA1;
    private const int VkLControl = 0xA2;
    private const int VkRControl = 0xA3;
    private const int VkLMenu = 0xA4;
    private const int VkRMenu = 0xA5;
    private const int VkLWin = 0x5B;
    private const int VkRWin = 0x5C;

    private static nint _cachedAltGrHkl;
    private static bool _cachedAltGrValue;
    private static bool _hasCachedAltGr;

    public static void InstallLayoutLabelResolver()
    {
        WinScanCodeMap.ActiveLayoutLabelResolver = ResolveLocalizedKeyLabel;
    }

    public static void InvalidateCache()
    {
        _hasCachedAltGr = false;
        _cachedAltGrHkl = 0;
    }

    /// <summary>
    /// Detects whether the current thread's keyboard layout defines AltGr (Ctrl+Alt level-3 shift).
    /// True on German (QWERTZ), French (AZERTY), Spanish, Italian, Nordic, UK-Extended,
    /// US-International, Polish, etc.; false on standard US ANSI and CJK US-base layouts.
    /// </summary>
    public static bool CurrentLayoutHasAltGr()
    {
        nint hkl = GetKeyboardLayout(0);
        if (_hasCachedAltGr && hkl == _cachedAltGrHkl)
            return _cachedAltGrValue;

        bool hasAltGr = ProbeLayoutHasAltGr(hkl);
        _cachedAltGrHkl = hkl;
        _cachedAltGrValue = hasAltGr;
        _hasCachedAltGr = true;
        return hasAltGr;
    }

    private static bool ProbeLayoutHasAltGr(nint hkl)
    {
        ReadOnlySpan<char> probes = "@€[]{}\\|~^";
        foreach (char ch in probes)
        {
            short res = VkKeyScanExW((ushort)ch, hkl);
            if (res == -1) continue;
            int shiftState = (res >> 8) & 0xFF;
            // Bit 1 (0x02) = Ctrl, Bit 2 (0x04) = Alt. Together (0x06) indicates AltGr on Windows.
            if ((shiftState & 0x06) == 0x06)
                return true;
        }
        return false;
    }

    /// <summary>
    /// Queries Windows for the localized keycap text of a layout-dependent hardware scan code.
    /// </summary>
    public static unsafe string? ResolveLocalizedKeyLabel(WinScanKey key)
    {
        nint hkl = GetKeyboardLayout(0);
        uint vk = MapVirtualKeyExW(key.ScanCode, MapvkVscToVkEx, hkl);
        if (vk is >= 0x41 and <= 0x5A)
        {
            return ((char)vk).ToString();
        }

        int lParam = (key.ScanCode << 16) | (key.Extended ? (1 << 24) : 0);
        ushort* buffer = stackalloc ushort[64];
        int len = GetKeyNameTextW(lParam, buffer, 64);
        if (len > 0 && len < 64)
        {
            string raw = new string((char*)buffer, 0, len).Trim();
            if (raw.Length == 1)
                return raw.ToUpperInvariant();
        }
        return null;
    }

    public static (bool LeftCtrl, bool RightCtrl, bool LeftAlt, bool RightAlt, bool LeftShift, bool RightShift, bool LeftWin, bool RightWin)
        ReadPhysicalModifierSnapshot()
    {
        bool leftCtrl = (GetKeyState(VkLControl) & 0x8000) != 0;
        bool rightCtrl = (GetKeyState(VkRControl) & 0x8000) != 0;
        bool leftAlt = (GetKeyState(VkLMenu) & 0x8000) != 0;
        bool rightAlt = (GetKeyState(VkRMenu) & 0x8000) != 0;
        bool leftShift = (GetKeyState(VkLShift) & 0x8000) != 0;
        bool rightShift = (GetKeyState(VkRShift) & 0x8000) != 0;
        bool leftWin = (GetKeyState(VkLWin) & 0x8000) != 0;
        bool rightWin = (GetKeyState(VkRWin) & 0x8000) != 0;
        return (leftCtrl, rightCtrl, leftAlt, rightAlt, leftShift, rightShift, leftWin, rightWin);
    }

    public static uint GetCurrentMessageTimeMs() => unchecked((uint)GetMessageTime());

    [LibraryImport("user32.dll")]
    private static partial nint GetKeyboardLayout(uint idThread);

    [LibraryImport("user32.dll")]
    private static partial uint MapVirtualKeyExW(uint uCode, uint uMapType, nint dwhkl);

    [LibraryImport("user32.dll")]
    private static partial short VkKeyScanExW(ushort ch, nint dwhkl);

    [LibraryImport("user32.dll")]
    private static unsafe partial int GetKeyNameTextW(int lParam, ushort* lpString, int cchSize);

    [LibraryImport("user32.dll")]
    private static partial short GetKeyState(int nVirtKey);

    [LibraryImport("user32.dll")]
    private static partial int GetMessageTime();
}
