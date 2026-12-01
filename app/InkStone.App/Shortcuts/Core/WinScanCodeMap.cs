using System;
using System.Collections.Generic;

namespace InkStone.App.Shortcuts;

/// <summary>
/// Hardware-level IBM PS/2 Set 1 scan code + E0 extended flag extracted from
/// Win32 WM_KEYDOWN / WM_SYSKEYDOWN lParam:
///   scanCode = (lParam >> 16) & 0xFF
///   extended = ((lParam >> 24) & 0x1) != 0
/// Immune to CJK IME VK_PROCESSKEY (0xE5) and full-width punctuation drift.
/// </summary>
public readonly record struct WinScanKey(ushort ScanCode, bool Extended = false)
{
    public override string ToString() =>
        Extended ? $"0x{ScanCode:X2}:E0" : $"0x{ScanCode:X2}";
}

/// <summary>
/// Complete Windows hardware scan-code table, CJK full-width fallback normalization,
/// and layout-aware display label formatting (zero macOS CGKeyCode or symbols).
/// </summary>
public static class WinScanCodeMap
{
    // Letters (US ANSI physical scan codes)
    public static readonly WinScanKey A = new(0x1E);
    public static readonly WinScanKey B = new(0x30);
    public static readonly WinScanKey C = new(0x2E);
    public static readonly WinScanKey D = new(0x20);
    public static readonly WinScanKey E = new(0x12);
    public static readonly WinScanKey F = new(0x21);
    public static readonly WinScanKey G = new(0x22);
    public static readonly WinScanKey H = new(0x23);
    public static readonly WinScanKey I = new(0x17);
    public static readonly WinScanKey J = new(0x24);
    public static readonly WinScanKey K = new(0x25);
    public static readonly WinScanKey L = new(0x26);
    public static readonly WinScanKey M = new(0x32);
    public static readonly WinScanKey N = new(0x31);
    public static readonly WinScanKey O = new(0x18);
    public static readonly WinScanKey P = new(0x19);
    public static readonly WinScanKey Q = new(0x10);
    public static readonly WinScanKey R = new(0x13);
    public static readonly WinScanKey S = new(0x1F);
    public static readonly WinScanKey T = new(0x14);
    public static readonly WinScanKey U = new(0x16);
    public static readonly WinScanKey V = new(0x2F);
    public static readonly WinScanKey W = new(0x11);
    public static readonly WinScanKey X = new(0x2D);
    public static readonly WinScanKey Y = new(0x15);
    public static readonly WinScanKey Z = new(0x2C);

    // Top-row digits
    public static readonly WinScanKey Digit1 = new(0x02);
    public static readonly WinScanKey Digit2 = new(0x03);
    public static readonly WinScanKey Digit3 = new(0x04);
    public static readonly WinScanKey Digit4 = new(0x05);
    public static readonly WinScanKey Digit5 = new(0x06);
    public static readonly WinScanKey Digit6 = new(0x07);
    public static readonly WinScanKey Digit7 = new(0x08);
    public static readonly WinScanKey Digit8 = new(0x09);
    public static readonly WinScanKey Digit9 = new(0x0A);
    public static readonly WinScanKey Digit0 = new(0x0B);

    // Punctuation
    public static readonly WinScanKey Minus = new(0x0C);
    public static readonly WinScanKey Equal = new(0x0D);
    public static readonly WinScanKey LeftBracket = new(0x1A);
    public static readonly WinScanKey RightBracket = new(0x1B);
    public static readonly WinScanKey Semicolon = new(0x27);
    public static readonly WinScanKey Quote = new(0x28);
    public static readonly WinScanKey Grave = new(0x29);
    public static readonly WinScanKey Backslash = new(0x2B);
    public static readonly WinScanKey Comma = new(0x33);
    public static readonly WinScanKey Period = new(0x34);
    public static readonly WinScanKey Slash = new(0x35);
    public static readonly WinScanKey Oem102 = new(0x56); // ISO extra key between Left Shift and Z

    // Control & navigation
    public static readonly WinScanKey Escape = new(0x01);
    public static readonly WinScanKey Backspace = new(0x0E);
    public static readonly WinScanKey Tab = new(0x0F);
    public static readonly WinScanKey Enter = new(0x1C, false);
    public static readonly WinScanKey NumEnter = new(0x1C, true);
    public static readonly WinScanKey Space = new(0x39);
    public static readonly WinScanKey PrintScreen = new(0x37, true);
    public static readonly WinScanKey Home = new(0x47, true);
    public static readonly WinScanKey Up = new(0x48, true);
    public static readonly WinScanKey PageUp = new(0x49, true);
    public static readonly WinScanKey Left = new(0x4B, true);
    public static readonly WinScanKey Right = new(0x4D, true);
    public static readonly WinScanKey End = new(0x4F, true);
    public static readonly WinScanKey Down = new(0x50, true);
    public static readonly WinScanKey PageDown = new(0x51, true);
    public static readonly WinScanKey Insert = new(0x52, true);
    public static readonly WinScanKey Delete = new(0x53, true);

    // Function keys
    public static readonly WinScanKey F1 = new(0x3B);
    public static readonly WinScanKey F2 = new(0x3C);
    public static readonly WinScanKey F3 = new(0x3D);
    public static readonly WinScanKey F4 = new(0x3E);
    public static readonly WinScanKey F5 = new(0x3F);
    public static readonly WinScanKey F6 = new(0x40);
    public static readonly WinScanKey F7 = new(0x41);
    public static readonly WinScanKey F8 = new(0x42);
    public static readonly WinScanKey F9 = new(0x43);
    public static readonly WinScanKey F10 = new(0x44);
    public static readonly WinScanKey F11 = new(0x57);
    public static readonly WinScanKey F12 = new(0x58);
    public static readonly WinScanKey F13 = new(0x64);
    public static readonly WinScanKey F14 = new(0x65);
    public static readonly WinScanKey F15 = new(0x66);
    public static readonly WinScanKey F16 = new(0x67);
    public static readonly WinScanKey F17 = new(0x68);
    public static readonly WinScanKey F18 = new(0x69);
    public static readonly WinScanKey F19 = new(0x6A);
    public static readonly WinScanKey F20 = new(0x6B);

    // Numpad
    public static readonly WinScanKey Num0 = new(0x52, false);
    public static readonly WinScanKey Num1 = new(0x4F, false);
    public static readonly WinScanKey Num2 = new(0x50, false);
    public static readonly WinScanKey Num3 = new(0x51, false);
    public static readonly WinScanKey Num4 = new(0x4B, false);
    public static readonly WinScanKey Num5 = new(0x4C, false);
    public static readonly WinScanKey Num6 = new(0x4D, false);
    public static readonly WinScanKey Num7 = new(0x47, false);
    public static readonly WinScanKey Num8 = new(0x48, false);
    public static readonly WinScanKey Num9 = new(0x49, false);
    public static readonly WinScanKey NumDot = new(0x53, false);
    public static readonly WinScanKey NumStar = new(0x37, false);
    public static readonly WinScanKey NumMinus = new(0x4A, false);
    public static readonly WinScanKey NumPlus = new(0x4E, false);
    public static readonly WinScanKey NumSlash = new(0x35, true);

    // Physical modifiers (not valid primary binding keys, used by AltGrFilter & recorder)
    public static readonly WinScanKey LeftCtrl = new(0x1D, false);
    public static readonly WinScanKey RightCtrl = new(0x1D, true);
    public static readonly WinScanKey LeftShift = new(0x2A, false);
    public static readonly WinScanKey RightShift = new(0x36, false);
    public static readonly WinScanKey LeftAlt = new(0x38, false);
    public static readonly WinScanKey RightAlt = new(0x38, true);
    public static readonly WinScanKey LeftWin = new(0x5B, true);
    public static readonly WinScanKey RightWin = new(0x5C, true);

    private static readonly Dictionary<WinScanKey, (string Label, int VirtualKey, bool LayoutDependent)> Entries = new()
    {
        [A] = ("A", 0x41, true), [B] = ("B", 0x42, true), [C] = ("C", 0x43, true), [D] = ("D", 0x44, true),
        [E] = ("E", 0x45, true), [F] = ("F", 0x46, true), [G] = ("G", 0x47, true), [H] = ("H", 0x48, true),
        [I] = ("I", 0x49, true), [J] = ("J", 0x4A, true), [K] = ("K", 0x4B, true), [L] = ("L", 0x4C, true),
        [M] = ("M", 0x4D, true), [N] = ("N", 0x4E, true), [O] = ("O", 0x4F, true), [P] = ("P", 0x50, true),
        [Q] = ("Q", 0x51, true), [R] = ("R", 0x52, true), [S] = ("S", 0x53, true), [T] = ("T", 0x54, true),
        [U] = ("U", 0x55, true), [V] = ("V", 0x56, true), [W] = ("W", 0x57, true), [X] = ("X", 0x58, true),
        [Y] = ("Y", 0x59, true), [Z] = ("Z", 0x5A, true),

        [Digit0] = ("0", 0x30, false), [Digit1] = ("1", 0x31, false), [Digit2] = ("2", 0x32, false),
        [Digit3] = ("3", 0x33, false), [Digit4] = ("4", 0x34, false), [Digit5] = ("5", 0x35, false),
        [Digit6] = ("6", 0x36, false), [Digit7] = ("7", 0x37, false), [Digit8] = ("8", 0x38, false),
        [Digit9] = ("9", 0x39, false),

        [Minus] = ("-", 0xBD, true), [Equal] = ("=", 0xBB, true),
        [LeftBracket] = ("[", 0xDB, true), [RightBracket] = ("]", 0xDD, true),
        [Semicolon] = (";", 0xBA, true), [Quote] = ("'", 0xDE, true),
        [Grave] = ("`", 0xC0, true), [Backslash] = ("\\", 0xDC, true),
        [Comma] = (",", 0xBC, true), [Period] = (".", 0xBE, true),
        [Slash] = ("/", 0xBF, true), [Oem102] = ("<", 0xE2, true),

        [Escape] = ("Esc", 0x1B, false),
        [Backspace] = ("Backspace", 0x08, false),
        [Tab] = ("Tab", 0x09, false),
        [Enter] = ("Enter", 0x0D, false),
        [NumEnter] = ("NumEnter", 0x0D, false),
        [Space] = ("空格", 0x20, false),
        [PrintScreen] = ("PrintScreen", 0x2C, false),
        [Home] = ("Home", 0x24, false),
        [End] = ("End", 0x23, false),
        [PageUp] = ("PageUp", 0x21, false),
        [PageDown] = ("PageDown", 0x22, false),
        [Insert] = ("Insert", 0x2D, false),
        [Delete] = ("Delete", 0x2E, false),
        [Left] = ("←", 0x25, false),
        [Up] = ("↑", 0x26, false),
        [Right] = ("→", 0x27, false),
        [Down] = ("↓", 0x28, false),

        [F1] = ("F1", 0x70, false), [F2] = ("F2", 0x71, false), [F3] = ("F3", 0x72, false),
        [F4] = ("F4", 0x73, false), [F5] = ("F5", 0x74, false), [F6] = ("F6", 0x75, false),
        [F7] = ("F7", 0x76, false), [F8] = ("F8", 0x77, false), [F9] = ("F9", 0x78, false),
        [F10] = ("F10", 0x79, false), [F11] = ("F11", 0x7A, false), [F12] = ("F12", 0x7B, false),
        [F13] = ("F13", 0x7C, false), [F14] = ("F14", 0x7D, false), [F15] = ("F15", 0x7E, false),
        [F16] = ("F16", 0x7F, false), [F17] = ("F17", 0x80, false), [F18] = ("F18", 0x81, false),
        [F19] = ("F19", 0x82, false), [F20] = ("F20", 0x83, false),

        [Num0] = ("Num0", 0x60, false), [Num1] = ("Num1", 0x61, false), [Num2] = ("Num2", 0x62, false),
        [Num3] = ("Num3", 0x63, false), [Num4] = ("Num4", 0x64, false), [Num5] = ("Num5", 0x65, false),
        [Num6] = ("Num6", 0x66, false), [Num7] = ("Num7", 0x67, false), [Num8] = ("Num8", 0x68, false),
        [Num9] = ("Num9", 0x69, false), [NumDot] = ("Num.", 0x6E, false), [NumStar] = ("Num*", 0x6A, false),
        [NumMinus] = ("Num-", 0x6D, false), [NumPlus] = ("Num+", 0x6B, false), [NumSlash] = ("Num/", 0x6F, false),
    };

    private static readonly Dictionary<int, WinScanKey> VirtualKeyFallback = BuildVirtualKeyFallback();

    private static readonly Dictionary<string, WinScanKey> CharacterFallback = new(StringComparer.OrdinalIgnoreCase)
    {
        ["["] = LeftBracket, ["【"] = LeftBracket, ["［"] = LeftBracket, ["{"] = LeftBracket, ["「"] = LeftBracket,
        ["]"] = RightBracket, ["】"] = RightBracket, ["］"] = RightBracket, ["}"] = RightBracket, ["」"] = RightBracket,
        ["\\"] = Backslash, ["、"] = Backslash, ["|"] = Backslash,
        [","] = Comma, ["，"] = Comma, ["<"] = Comma,
        ["."] = Period, ["。"] = Period, [">"] = Period,
        ["/"] = Slash, ["／"] = Slash, ["?"] = Slash, ["？"] = Slash,
        [";"] = Semicolon, ["；"] = Semicolon, [":"] = Semicolon, ["："] = Semicolon,
        ["'"] = Quote, ["‘"] = Quote, ["’"] = Quote, ["\""] = Quote, ["“"] = Quote, ["”"] = Quote,
        ["-"] = Minus, ["_"] = Minus, ["—"] = Minus,
        ["="] = Equal, ["+"] = Equal,
        ["`"] = Grave, ["~"] = Grave, ["·"] = Grave,
        [" "] = Space, ["\u00A0"] = Space,
        ["a"] = A, ["b"] = B, ["c"] = C, ["d"] = D, ["e"] = E, ["f"] = F, ["g"] = G, ["h"] = H,
        ["i"] = I, ["j"] = J, ["k"] = K, ["l"] = L, ["m"] = M, ["n"] = N, ["o"] = O, ["p"] = P,
        ["q"] = Q, ["r"] = R, ["s"] = S, ["t"] = T, ["u"] = U, ["v"] = V, ["w"] = W, ["x"] = X,
        ["y"] = Y, ["z"] = Z,
        ["0"] = Digit0, ["1"] = Digit1, ["2"] = Digit2, ["3"] = Digit3, ["4"] = Digit4,
        ["5"] = Digit5, ["6"] = Digit6, ["7"] = Digit7, ["8"] = Digit8, ["9"] = Digit9,
    };

    private static Dictionary<int, WinScanKey> BuildVirtualKeyFallback()
    {
        var map = new Dictionary<int, WinScanKey>();
        foreach (var (key, entry) in Entries)
        {
            if (key == NumEnter) continue; // Keep primary Enter for VK_RETURN
            map.TryAdd(entry.VirtualKey, key);
        }
        return map;
    }

    /// <summary>
    /// Optional Win32 layout label hook (MapVirtualKeyExW + GetKeyNameTextW) installed by
    /// Shortcuts/Win32 at app startup for QWERTZ / AZERTY display accuracy.
    /// Null in headless tests so keycap names stay deterministic.
    /// </summary>
    public static Func<WinScanKey, string?>? ActiveLayoutLabelResolver { get; set; }

    public static bool IsSupported(WinScanKey key) => Entries.ContainsKey(key);

    public static bool IsModifierKey(WinScanKey key) =>
        key == LeftCtrl || key == RightCtrl ||
        key == LeftShift || key == RightShift ||
        key == LeftAlt || key == RightAlt ||
        key == LeftWin || key == RightWin;

    public static bool IsWinKey(WinScanKey key) => key == LeftWin || key == RightWin;

    public static bool IsFunctionKey(WinScanKey key) =>
        !key.Extended && ((key.ScanCode >= 0x3B && key.ScanCode <= 0x44) ||
                          key.ScanCode is 0x57 or 0x58 ||
                          (key.ScanCode >= 0x64 && key.ScanCode <= 0x6B));

    public static bool IsArrowKey(WinScanKey key) =>
        key == Left || key == Right || key == Up || key == Down;

    public static bool TryGetDigit(WinScanKey key, out int digit)
    {
        if (!key.Extended && key.ScanCode >= 0x02 && key.ScanCode <= 0x0B)
        {
            digit = key.ScanCode == 0x0B ? 0 : key.ScanCode - 0x01;
            return true;
        }
        digit = -1;
        return false;
    }

    public static bool TryGetVirtualKey(WinScanKey key, out int virtualKey)
    {
        if (Entries.TryGetValue(key, out var entry))
        {
            virtualKey = entry.VirtualKey;
            return true;
        }
        virtualKey = 0;
        return false;
    }

    /// <summary>
    /// Extracts (ScanCode, Extended) from raw Win32 WM_KEYDOWN / WM_SYSKEYDOWN lParam.
    /// </summary>
    public static WinScanKey FromWin32LParam(nint lParam)
    {
        long bits = lParam.ToInt64();
        ushort scan = (ushort)((bits >> 16) & 0xFF);
        bool extended = ((bits >> 24) & 0x1) != 0;
        return NormalizeScanKey(scan, extended);
    }

    /// <summary>
    /// Normalizes known Win32 quirks (e.g., Pause/NumLock or right-shift extended bit).
    /// </summary>
    public static WinScanKey NormalizeScanKey(ushort scanCode, bool extended)
    {
        // Right Shift (0x36) is never extended in IBM Set 1; some drivers set extended=true.
        if (scanCode == 0x36) return RightShift;
        // PrintScreen arrives with scanCode 0x37 + extended=true (or 0x54 with Alt).
        if (scanCode == 0x54) return PrintScreen;
        return new WinScanKey(scanCode, extended);
    }

    /// <summary>
    /// Resolves a physical WinScanKey from hardware scanCode + extended first (100% immune
    /// to VK_PROCESSKEY 0xE5 and CJK full-width punctuation), with VirtualKey and character fallbacks.
    /// </summary>
    public static WinScanKey? ResolveKey(ushort scanCode, bool extended, int virtualKey = 0, string? fallbackChar = null)
    {
        if (scanCode != 0)
        {
            var physical = NormalizeScanKey(scanCode, extended);
            if (IsSupported(physical))
                return physical;
        }

        // Ignore VK_PROCESSKEY (0xE5) in VK fallback; fall through to character fallback if provided.
        if (virtualKey != 0 && virtualKey != 0xE5 && VirtualKeyFallback.TryGetValue(virtualKey, out var byVk))
            return byVk;

        if (!string.IsNullOrEmpty(fallbackChar) && CharacterFallback.TryGetValue(fallbackChar, out var byChar))
            return byChar;

        return null;
    }

    public static bool TryFromCharacter(string? ch, out WinScanKey key)
    {
        if (!string.IsNullOrEmpty(ch) && CharacterFallback.TryGetValue(ch, out key))
            return true;
        key = default;
        return false;
    }

    /// <summary>
    /// Returns the display label for a scan key (uses live keyboard layout resolver when
    /// available for layout-dependent keys like QWERTZ/AZERTY, with canonical Windows names).
    /// </summary>
    public static string GetDisplayName(WinScanKey key, string? fallback = null)
    {
        if (Entries.TryGetValue(key, out var entry))
        {
            if (entry.LayoutDependent && ActiveLayoutLabelResolver is { } resolver)
            {
                string? localized = resolver(key);
                if (!string.IsNullOrWhiteSpace(localized))
                    return localized;
            }
            return entry.Label;
        }
        if (!string.IsNullOrWhiteSpace(fallback))
            return fallback.ToUpperInvariant();
        return $"#{key.ScanCode:X2}";
    }

    /// <summary>
    /// Returns the deterministic canonical label (US ANSI + Windows standard names) without consulting live HKL.
    /// </summary>
    public static string GetCanonicalDisplayName(WinScanKey key, string? fallback = null)
    {
        if (Entries.TryGetValue(key, out var entry))
            return entry.Label;
        if (!string.IsNullOrWhiteSpace(fallback))
            return fallback.ToUpperInvariant();
        return $"#{key.ScanCode:X2}";
    }
}
