using System;

namespace InkStone.App.Shortcuts;

/// <summary>
/// Read-only dynamic shortcut display contract consumed by Studio UI panels, Tooltips,
/// Menus, Toasts, and the v1.2.0 What's New guide (zero hardcoded keys, zero macOS symbols).
/// </summary>
public interface IShortcutDisplayProvider
{
    /// <summary>Fixed reserved Windows shortcut for opening the Shortcut Manager window.</summary>
    public const string OpenShortcutManagerDisplay = "Ctrl+,";

    /// <summary>Keycap tokens for opening the Shortcut Manager window.</summary>
    public static readonly string[] OpenShortcutManagerTokens = ["Ctrl", ","];

    /// <summary>Raised whenever preset, overrides, or behavior flags change.</summary>
    event Action? Changed;

    /// <summary>
    /// Formatted Windows display string in strict Ctrl+Alt+Shift+Key order, or null if unbound.
    /// </summary>
    string? GetDisplayString(ShortcutAction action);

    /// <summary>
    /// Individual Windows keycap tokens (e.g. ["Ctrl", "Shift", "Z"] or ["Alt", "右键拖动"]),
    /// or an empty array when unbound.
    /// </summary>
    string[] GetDisplayTokens(ShortcutAction action);

    /// <summary>
    /// Formats a tooltip like "画笔 B" (omitting key if unbound, appending optional extra note).
    /// </summary>
    string FormatTooltip(string baseText, ShortcutAction action, string? extra = null);

    /// <summary>
    /// Formats a tooltip like "交换前景与背景色 (X)" (omitting "()" when unbound).
    /// </summary>
    string FormatTooltipWithParens(string baseText, ShortcutAction action);

    /// <summary>
    /// Formats a Toast hint like "背景色已设为透明（按 X 切换擦除）", gracefully omitting the
    /// parenthetical key clause when the action is unbound.
    /// </summary>
    string FormatToastWithKey(string prefix, ShortcutAction action, string keyClausePrefix, string keyClauseSuffix);

    /// <summary>
    /// Shorthand for FormatToastWithKey(prefix, action, "（按 ", " " + suffix + "）").
    /// </summary>
    string FormatToastWithKey(string prefix, ShortcutAction action, string suffix) =>
        FormatToastWithKey(prefix, action, "（按 ", $" {suffix}）");

    /// <summary>
    /// Convenience alias returning GetDisplayString(action) ?? string.Empty.
    /// </summary>
    string FormatShortcut(ShortcutAction action);
}
