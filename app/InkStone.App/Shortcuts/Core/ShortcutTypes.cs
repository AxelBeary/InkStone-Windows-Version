using System;
using System.Collections.Generic;
using System.Numerics;
using System.Text.Json.Serialization;

namespace InkStone.App.Shortcuts;

/// <summary>
/// Windows modifier bitmask. Strict display order is always Ctrl+Alt+Shift+Key.
/// Win flag is tracked solely so Validate() rejects Win+* system shortcuts.
/// </summary>
[Flags]
public enum WinModifiers : byte
{
    None = 0,
    Control = 1 << 0,
    Alt = 1 << 1,
    Shift = 1 << 2,
    Win = 1 << 3,
}

public enum GestureMouseButton
{
    Left = 0,
    Right = 1,
    Middle = 2,
}

public static class WinModifiersExtensions
{
    public static WinModifiers StandardOnly(this WinModifiers mods) =>
        mods & (WinModifiers.Control | WinModifiers.Alt | WinModifiers.Shift);

    public static int Count(this WinModifiers mods) =>
        BitOperations.PopCount((uint)mods.StandardOnly());

    public static bool HasWin(this WinModifiers mods) =>
        (mods & WinModifiers.Win) != 0;

    /// <summary>
    /// Strict Windows modifier display order: Ctrl -> Alt -> Shift.
    /// </summary>
    public static string[] ToDisplayTokens(this WinModifiers mods)
    {
        var list = new List<string>(3);
        if ((mods & WinModifiers.Control) != 0) list.Add("Ctrl");
        if ((mods & WinModifiers.Alt) != 0) list.Add("Alt");
        if ((mods & WinModifiers.Shift) != 0) list.Add("Shift");
        return list.ToArray();
    }

    /// <summary>
    /// Formats modifiers joined by "+", e.g. "Ctrl+Alt+Shift" or "".
    /// </summary>
    public static string ToDisplayString(this WinModifiers mods) =>
        string.Join("+", mods.ToDisplayTokens());

    public static string FormatChord(this WinModifiers mods, string keyName)
    {
        string prefix = mods.ToDisplayString();
        return string.IsNullOrEmpty(prefix) ? keyName : $"{prefix}+{keyName}";
    }
}

/// <summary>
/// A Windows keyboard shortcut binding identified by hardware scan code + modifiers.
/// Equality ignores KeyLabel so bindings remain layout- and serialization-stable.
/// </summary>
public readonly struct WinKeyStroke : IEquatable<WinKeyStroke>
{
    public ushort ScanCode { get; }
    public bool Extended { get; }
    public WinModifiers Modifiers { get; }
    public string KeyLabel { get; }

    [JsonIgnore]
    public WinScanKey Key => new(ScanCode, Extended);

    public WinKeyStroke(WinScanKey key, WinModifiers modifiers = WinModifiers.None, string? keyLabel = null)
    {
        ScanCode = key.ScanCode;
        Extended = key.Extended;
        Modifiers = modifiers;
        KeyLabel = string.IsNullOrWhiteSpace(keyLabel) ? WinScanCodeMap.GetCanonicalDisplayName(key) : keyLabel;
    }

    [JsonConstructor]
    public WinKeyStroke(ushort scanCode, bool extended, WinModifiers modifiers, string? keyLabel = null)
        : this(new WinScanKey(scanCode, extended), modifiers, keyLabel)
    {
    }

    /// <summary>
    /// True ONLY when Ctrl, Alt, or a Function key F1-F20 is present.
    /// Bare single keys and Shift-only combinations NEVER register as menu accelerators,
    /// protecting TextBox typing (layer rename, Hex #CCCCCC, canvas size, search).
    /// </summary>
    [JsonIgnore]
    public bool IsMenuAccelerator =>
        (Modifiers & (WinModifiers.Control | WinModifiers.Alt)) != 0 ||
        WinScanCodeMap.IsFunctionKey(Key);

    [JsonIgnore]
    public string KeyDisplayName => WinScanCodeMap.GetDisplayName(Key, KeyLabel);

    [JsonIgnore]
    public string DisplayString => Modifiers.FormatChord(KeyDisplayName);

    [JsonIgnore]
    public string[] DisplayTokens
    {
        get
        {
            var modTokens = Modifiers.ToDisplayTokens();
            var result = new string[modTokens.Length + 1];
            modTokens.CopyTo(result, 0);
            result[^1] = KeyDisplayName;
            return result;
        }
    }

    [JsonIgnore]
    public string AccessibilityDescription => DisplayString;

    public bool Matches(WinScanKey key, WinModifiers modifiers) =>
        Key == key && Modifiers == modifiers;

    public bool Equals(WinKeyStroke other) =>
        ScanCode == other.ScanCode && Extended == other.Extended && Modifiers == other.Modifiers;

    public override bool Equals(object? obj) => obj is WinKeyStroke other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(ScanCode, Extended, Modifiers);

    public static bool operator ==(WinKeyStroke left, WinKeyStroke right) => left.Equals(right);
    public static bool operator !=(WinKeyStroke left, WinKeyStroke right) => !left.Equals(right);

    public override string ToString() => DisplayString;
}

/// <summary>
/// Canvas hold+drag/click gesture trigger with specificity ranking and Windows mouse-button support.
/// </summary>
public readonly struct CanvasGestureTrigger : IEquatable<CanvasGestureTrigger>
{
    public ushort? ScanCode { get; }
    public bool Extended { get; }
    public WinModifiers Modifiers { get; }
    public GestureMouseButton MouseButton { get; }

    [JsonIgnore]
    public WinScanKey? Key => ScanCode.HasValue ? new WinScanKey(ScanCode.Value, Extended) : null;

    public CanvasGestureTrigger(
        WinScanKey? key = null,
        WinModifiers modifiers = WinModifiers.None,
        GestureMouseButton mouseButton = GestureMouseButton.Left)
    {
        ScanCode = key?.ScanCode;
        Extended = key?.Extended ?? false;
        Modifiers = modifiers;
        MouseButton = mouseButton;
    }

    [JsonConstructor]
    public CanvasGestureTrigger(
        ushort? scanCode,
        bool extended = false,
        WinModifiers modifiers = WinModifiers.None,
        GestureMouseButton mouseButton = GestureMouseButton.Left)
    {
        ScanCode = scanCode;
        Extended = scanCode.HasValue && extended;
        Modifiers = modifiers;
        MouseButton = mouseButton;
    }

    [JsonIgnore]
    public bool IsValid => ScanCode.HasValue || Modifiers.StandardOnly() != WinModifiers.None;

    /// <summary>
    /// Specificity formula: 100 * hasKey + 10 * modCount.
    /// Ensures Alt+Space (110) > Space (100) > Ctrl+Alt (20) > Alt (10), order-independently.
    /// </summary>
    [JsonIgnore]
    public int Specificity => (ScanCode.HasValue ? 100 : 0) + Modifiers.Count() * 10;

    public string FormatVerb(string baseVerb = "拖动") => MouseButton switch
    {
        GestureMouseButton.Right => baseVerb.Contains("点击", StringComparison.Ordinal) ? "右键点击/拖动" : "右键拖动",
        GestureMouseButton.Middle => baseVerb.Contains("点击", StringComparison.Ordinal) ? "中键点击/拖动" : "中键拖动",
        _ => baseVerb,
    };

    public string GetDisplayString(string verb = "拖动")
    {
        var parts = new List<string>(3);
        string mods = Modifiers.ToDisplayString();
        if (!string.IsNullOrEmpty(mods)) parts.Add(mods);
        if (Key is { } k) parts.Add(WinScanCodeMap.GetDisplayName(k));
        parts.Add(FormatVerb(verb));
        return string.Join(" + ", parts);
    }

    public string[] GetDisplayTokens(string verb = "拖动")
    {
        var tokens = new List<string>(5);
        tokens.AddRange(Modifiers.ToDisplayTokens());
        if (Key is { } k) tokens.Add(WinScanCodeMap.GetDisplayName(k));
        tokens.Add(FormatVerb(verb));
        return tokens.ToArray();
    }

    [JsonIgnore]
    public string DisplayString => GetDisplayString("拖动");

    [JsonIgnore]
    public string CompactTriggerString
    {
        get
        {
            var parts = new List<string>(2);
            string mods = Modifiers.ToDisplayString();
            if (!string.IsNullOrEmpty(mods)) parts.Add(mods);
            if (Key is { } k) parts.Add(WinScanCodeMap.GetDisplayName(k));
            return string.Join(" + ", parts);
        }
    }

    public string GetAccessibilityDescription(string verb = "拖动") => GetDisplayString(verb);

    public bool Matches(
        IReadOnlySet<WinScanKey> heldKeys,
        WinModifiers currentModifiers,
        GestureMouseButton mouseButton = GestureMouseButton.Left)
    {
        if (!IsValid || MouseButton != mouseButton) return false;
        var stdCurrent = currentModifiers.StandardOnly();
        var stdRequired = Modifiers.StandardOnly();
        if (Key is { } key)
        {
            // Keyed gestures allow extra modifiers (e.g. Shift snap while holding R to rotate).
            return heldKeys.Contains(key) && (stdCurrent & stdRequired) == stdRequired;
        }
        // Modifier-only gestures require exact match so Ctrl+Alt never misfires single Alt eyedropper.
        return stdCurrent == stdRequired;
    }

    public bool Equals(CanvasGestureTrigger other) =>
        ScanCode == other.ScanCode &&
        Extended == other.Extended &&
        Modifiers == other.Modifiers &&
        MouseButton == other.MouseButton;

    public override bool Equals(object? obj) => obj is CanvasGestureTrigger other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(ScanCode, Extended, Modifiers, MouseButton);

    public static bool operator ==(CanvasGestureTrigger left, CanvasGestureTrigger right) => left.Equals(right);
    public static bool operator !=(CanvasGestureTrigger left, CanvasGestureTrigger right) => !left.Equals(right);

    public override string ToString() => DisplayString;
}

/// <summary>
/// Union binding representing either a keyboard shortcut or a canvas hold+drag gesture.
/// </summary>
public sealed class ShortcutBinding : IEquatable<ShortcutBinding>
{
    public string Type { get; }
    public WinKeyStroke? Key { get; }
    public CanvasGestureTrigger? Gesture { get; }

    [JsonIgnore]
    public bool IsKey => Type == "key" && Key.HasValue;

    [JsonIgnore]
    public bool IsGesture => Type == "gesture" && Gesture.HasValue;

    [JsonConstructor]
    public ShortcutBinding(string type, WinKeyStroke? key = null, CanvasGestureTrigger? gesture = null)
    {
        Type = type;
        Key = key;
        Gesture = gesture;
    }

    public static ShortcutBinding FromKey(WinKeyStroke key) => new("key", key: key);

    public static ShortcutBinding FromKey(WinScanKey key, WinModifiers modifiers = WinModifiers.None) =>
        new("key", key: new WinKeyStroke(key, modifiers));

    public static ShortcutBinding FromGesture(CanvasGestureTrigger gesture) => new("gesture", gesture: gesture);

    public static ShortcutBinding FromGesture(
        WinScanKey? key = null,
        WinModifiers modifiers = WinModifiers.None,
        GestureMouseButton mouseButton = GestureMouseButton.Left) =>
        new("gesture", gesture: new CanvasGestureTrigger(key, modifiers, mouseButton));

    public string GetDisplayString(ShortcutAction? action = null) =>
        IsKey ? Key!.Value.DisplayString :
        IsGesture ? Gesture!.Value.GetDisplayString(action?.GestureVerb() ?? "拖动") :
        string.Empty;

    public string[] GetDisplayTokens(ShortcutAction? action = null) =>
        IsKey ? Key!.Value.DisplayTokens :
        IsGesture ? Gesture!.Value.GetDisplayTokens(action?.GestureVerb() ?? "拖动") :
        [];

    public string GetAccessibilityDescription(ShortcutAction? action = null) =>
        GetDisplayString(action);

    public bool Equals(ShortcutBinding? other)
    {
        if (other is null) return false;
        if (ReferenceEquals(this, other)) return true;
        return Type == other.Type && Nullable.Equals(Key, other.Key) && Nullable.Equals(Gesture, other.Gesture);
    }

    public override bool Equals(object? obj) => obj is ShortcutBinding other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(Type, Key, Gesture);

    public static bool operator ==(ShortcutBinding? left, ShortcutBinding? right) => Equals(left, right);
    public static bool operator !=(ShortcutBinding? left, ShortcutBinding? right) => !Equals(left, right);

    public override string ToString() => GetDisplayString();
}

/// <summary>
/// Sparse override entry stored only when an action deviates from its active preset.
/// </summary>
public sealed class BindingOverride : IEquatable<BindingOverride>
{
    public string State { get; }
    public ShortcutBinding? Binding { get; }

    [JsonIgnore]
    public bool IsBound => State == "bound" && Binding is not null;

    [JsonIgnore]
    public bool IsUnbound => State == "unbound";

    [JsonConstructor]
    public BindingOverride(string state, ShortcutBinding? binding = null)
    {
        State = state;
        Binding = binding;
    }

    public static BindingOverride Bound(ShortcutBinding binding) => new("bound", binding);
    public static BindingOverride Unbound() => new("unbound", null);

    public bool Equals(BindingOverride? other)
    {
        if (other is null) return false;
        if (ReferenceEquals(this, other)) return true;
        return State == other.State && Equals(Binding, other.Binding);
    }

    public override bool Equals(object? obj) => obj is BindingOverride other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(State, Binding);
}

public sealed record ShortcutConflict(
    ShortcutAction Action,
    ShortcutAction ConflictingAction,
    ShortcutBinding Binding);

public enum ShortcutAssignOutcome
{
    Assigned = 0,
    Rejected = 1,
    Conflict = 2,
}

public sealed record ShortcutAssignResult(
    ShortcutAssignOutcome Outcome,
    string? RejectionReason = null,
    IReadOnlyList<ShortcutAction>? ConflictingActions = null)
{
    public static readonly ShortcutAssignResult AssignedResult = new(ShortcutAssignOutcome.Assigned);

    public static ShortcutAssignResult RejectedResult(string reason) =>
        new(ShortcutAssignOutcome.Rejected, RejectionReason: reason);

    public static ShortcutAssignResult ConflictResult(IReadOnlyList<ShortcutAction> partners) =>
        new(ShortcutAssignOutcome.Conflict, ConflictingActions: partners);
}
