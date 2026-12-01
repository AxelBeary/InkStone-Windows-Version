using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using InkStone.App.Models;
using InkStone.App.Native;
using InkStone.App.Shortcuts;
using InkStone.App.Shortcuts.Win32;
using InkStone.App.Views;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace InkStone.App;

public sealed partial class MainWindow : IShortcutActionTarget
{
    private sealed record MenuShortcutEntry(MenuFlyoutItem Item, ShortcutAction Action, bool DisplayOnly = false);

    private readonly Win32ImeGuard _imeGuard = new();
    internal readonly AltGrFilter _altGrFilter = new();
    internal readonly CanvasKeyboardDispatcher _keyDispatcher = new(ShortcutStore.Shared);

    private ShortcutManagerWindow? _shortcutManagerWindow;
    private Win32WindowKeyboardHook? _keyboardHook;
    private InputKeyboardSource? _islandKeyboard;
    private MenuShortcutEntry[] _menuShortcuts = [];
    private nint _mainHwnd;
    private bool _isWindowActive = true;
    private bool _shortcutsInitialized;
    private bool _shortcutsDisposed;

    internal void InitializeShortcuts()
    {
        if (_shortcutsInitialized || _windowClosed) return;
        _shortcutsInitialized = true;

        Win32KeyboardLayout.InstallLayoutLabelResolver();
        ViewModel.ShortcutDisplayProvider = ShortcutStore.Shared;
        Studio.CanvasControl.AttachKeyboardCoordinator(_keyDispatcher, _altGrFilter);

        _menuShortcuts =
        [
            // 文件
            new(MenuFileNew, ShortcutAction.FileNew),
            new(MenuFileOpen, ShortcutAction.FileOpen),
            new(MenuFilePlaceImage, ShortcutAction.FilePlaceImage),
            new(MenuFileCanvasProperties, ShortcutAction.FileCanvasProperties),
            new(MenuFileReturnGallery, ShortcutAction.FileReturnGallery),
            new(MenuFileSave, ShortcutAction.FileSave),
            new(MenuFileSaveAs, ShortcutAction.FileSaveAs),
            new(MenuFileExport, ShortcutAction.FileExport),

            // 编辑
            new(MenuEditUndo, ShortcutAction.EditUndo),
            new(MenuEditRedo, ShortcutAction.EditRedo),
            new(MenuEditSearch, ShortcutAction.EditSearch),
            new(MenuEditFillFg, ShortcutAction.EditFillForeground),
            new(MenuEditFillBg, ShortcutAction.EditFillBackground),
            new(MenuEditClearPixels, ShortcutAction.EditClearPixels),
            new(MenuEditTransform, ShortcutAction.ToolTransform, DisplayOnly: false),
            new(MenuEditTransformFlipH, ShortcutAction.TransformFlipH),
            new(MenuEditTransformFlipV, ShortcutAction.TransformFlipV),
            new(MenuEditTransformRot90, ShortcutAction.TransformRotate90),

            // 图层
            new(MenuLayerNew, ShortcutAction.LayerNew),
            new(MenuLayerNewGroup, ShortcutAction.LayerNewGroup),
            new(MenuLayerGroupActive, ShortcutAction.LayerGroupActive),
            new(MenuLayerToggleVisible, ShortcutAction.LayerToggleVisible),
            new(MenuLayerDuplicate, ShortcutAction.LayerDuplicate),
            new(MenuLayerRename, ShortcutAction.LayerRename),
            new(MenuLayerMoveUp, ShortcutAction.LayerMoveUp),
            new(MenuLayerMoveDown, ShortcutAction.LayerMoveDown),
            new(MenuLayerMaskSolo, ShortcutAction.LayerMaskToggleSolo),
            new(MenuLayerMaskToggle, ShortcutAction.LayerMaskToggleEnabled),
            new(MenuLayerToggleClip, ShortcutAction.LayerToggleClipping),
            new(MenuLayerToggleAlphaLock, ShortcutAction.LayerToggleAlphaLock),
            new(MenuLayerGradientMap, ShortcutAction.PanelGradientMap),
            new(MenuLayerMergeDown, ShortcutAction.LayerMergeDown),
            new(MenuLayerMergeGroup, ShortcutAction.LayerMergeGroup),
            new(MenuLayerMergeVisible, ShortcutAction.LayerMergeVisible),
            new(MenuLayerDelete, ShortcutAction.LayerDelete),

            // 工具 (Audit #33-2 / B4.1: MenuToolTransform is DisplayOnly duplicate of MenuEditTransform)
            new(MenuToolBrush, ShortcutAction.ToolBrush),
            new(MenuToolSmudge, ShortcutAction.ToolSmudge),
            new(MenuToolEraser, ShortcutAction.ToolEraser),
            new(MenuToolWillow, ShortcutAction.ToolWillow),
            new(MenuToolBucket, ShortcutAction.ToolBucket),
            new(MenuToolGradient, ShortcutAction.ToolGradient),
            new(MenuToolPicker, ShortcutAction.ToolPicker),
            new(MenuToolLasso, ShortcutAction.ToolLasso),
            new(MenuToolWand, ShortcutAction.ToolWand),
            new(MenuToolMove, ShortcutAction.ToolMove),
            new(MenuToolLiquify, ShortcutAction.ToolLiquify),
            new(MenuToolTransform, ShortcutAction.ToolTransform, DisplayOnly: true),
            new(MenuToolHand, ShortcutAction.ToolHand),
            new(MenuToolZoom, ShortcutAction.ToolZoom),
            new(MenuBrushLibrary, ShortcutAction.PanelBrushLibrary),
            new(MenuBrushParams, ShortcutAction.PanelBrushParams),
            new(MenuSyncEraser, ShortcutAction.EraserSyncToCurrentBrush),
            new(MenuEyedropperCurrentLayer, ShortcutAction.EyedropperToggleSampleSource),
            new(MenuToggleTransparentFg, ShortcutAction.ColorToggleTransparent),
            new(MenuToggleTransparentBg, ShortcutAction.ColorToggleBackgroundTransparent),
            new(MenuSwapColors, ShortcutAction.ColorSwap),
            new(MenuResetColors, ShortcutAction.ColorResetDefault),

            // 选择
            new(MenuSelectionDeselect, ShortcutAction.SelectionDeselect),
            new(MenuSelectionInvert, ShortcutAction.SelectionInvert),
            new(MenuSelectionLoadAlpha, ShortcutAction.LayerLoadAlpha),
            new(MenuSelectionRefine, ShortcutAction.SelectionRefine),

            // 视图
            new(MenuViewFit, ShortcutAction.ViewFit),
            new(MenuViewActual, ShortcutAction.ViewActualPixels),
            new(MenuViewZoomIn, ShortcutAction.ViewZoomIn),
            new(MenuViewZoomOut, ShortcutAction.ViewZoomOut),
            new(MenuViewFlipH, ShortcutAction.ViewFlipHorizontal),
            new(MenuViewFlipV, ShortcutAction.ViewFlipVertical),
            new(MenuViewRotateLeft, ShortcutAction.ViewRotateLeft),
            new(MenuViewRotateRight, ShortcutAction.ViewRotateRight),
            new(MenuViewResetOrientation, ShortcutAction.ViewResetOrientation),
            new(MenuViewInspector, ShortcutAction.PanelToggleInspector),
            new(MenuReferenceImage, ShortcutAction.PanelReference),
            new(MenuViewFullscreen, ShortcutAction.ViewToggleFullScreen),
        ];

        ShortcutStore.Shared.Changed += OnShortcutStoreChanged;
        WindowRootGrid.Loaded += OnShortcutsRootLoaded;
        SyncShortcutLabelsAndMenus();
        SyncMenuToggleStates();
    }

    internal void ShowShortcutManager()
    {
        if (_windowClosed || _shortcutsDisposed) return;

        if (_shortcutManagerWindow is null)
        {
            _shortcutManagerWindow = new ShortcutManagerWindow(this, WindowRootGrid.RequestedTheme, ShortcutStore.Shared);
            _shortcutManagerWindow.Closed += OnShortcutManagerClosed;
        }
        _shortcutManagerWindow.Activate();
    }

    internal void UpdateShortcutManagerTheme(ElementTheme theme)
    {
        _shortcutManagerWindow?.UpdateTheme(theme);
    }

    internal void OnWindowActivatedShortcuts(bool active)
    {
        _isWindowActive = active;
        if (active)
        {
            var snap = Win32KeyboardLayout.ReadPhysicalModifierSnapshot();
            _altGrFilter.SyncModifierSnapshot(
                snap.LeftCtrl, snap.RightCtrl,
                snap.LeftAlt, snap.RightAlt,
                snap.LeftShift, snap.RightShift,
                snap.LeftWin, snap.RightWin,
                Win32KeyboardLayout.CurrentLayoutHasAltGr());
            UpdateImeSuppression();
        }
        else
        {
            ResetKeyboardInputState();
            _imeGuard.RestoreAll();
        }
    }

    internal void DisposeShortcuts()
    {
        if (_shortcutsDisposed) return;
        _shortcutsDisposed = true;

        ShortcutStore.Shared.Changed -= OnShortcutStoreChanged;
        WindowRootGrid.Loaded -= OnShortcutsRootLoaded;
        FocusManager.GotFocus -= OnGlobalFocusChanged;
        FocusManager.LostFocus -= OnGlobalFocusChanged;

        if (_islandKeyboard is not null)
        {
            var kb = _islandKeyboard;
            _islandKeyboard = null;
            try
            {
                kb.KeyDown -= OnIslandKeyDown;
                kb.KeyUp -= OnIslandKeyUp;
                kb.SystemKeyDown -= OnIslandKeyDown;
                kb.SystemKeyUp -= OnIslandKeyUp;
            }
            catch { }
        }

        _keyboardHook?.Dispose();
        _keyboardHook = null;
        _imeGuard.Dispose();

        if (_shortcutManagerWindow is not null)
        {
            var win = _shortcutManagerWindow;
            _shortcutManagerWindow = null;
            win.Closed -= OnShortcutManagerClosed;
            try { win.Close(); } catch { }
        }
    }

    private void OnShortcutManagerClosed(object sender, WindowEventArgs args)
    {
        if (_shortcutManagerWindow is not null)
        {
            _shortcutManagerWindow.Closed -= OnShortcutManagerClosed;
            _shortcutManagerWindow = null;
        }
    }

    private void OnShortcutsRootLoaded(object sender, RoutedEventArgs e)
    {
        WindowRootGrid.Loaded -= OnShortcutsRootLoaded;
        if (_windowClosed || _shortcutsDisposed) return;

        _mainHwnd = SwapChainPanelInterop.GetWindowHandle(this);

        // Install Win32 subclass for C5 (SC_KEYMENU Alt+Space ONLY when canvas focused & bound),
        // C6 (bare Alt / F10 menu-bar focus hijack suppression), C3 (IME composition cancel),
        // and WM_INPUTLANGCHANGE live keycap refresh.
        _keyboardHook = new Win32WindowKeyboardHook(
            _mainHwnd,
            shouldSuppressAltSpace: () => IsCanvasKeyboardTargetActive() && ShortcutStore.Shared.UsesAltSpaceBinding(),
            shouldSuppressBareAltMenu: IsCanvasKeyboardTargetActive,
            shouldSuppressIme: ShouldSuppressCanvasIme,
            onFocusLost: () => { if (!_windowClosed && !_shortcutsDisposed) DispatcherQueue.TryEnqueue(ResetKeyboardInputState); },
            onInputLanguageChanged: () => { if (!_windowClosed && !_shortcutsDisposed) DispatcherQueue.TryEnqueue(SyncShortcutLabelsAndMenus); },
            imeGuard: _imeGuard);

        var island = WindowRootGrid.XamlRoot?.ContentIsland;
        if (island is not null)
        {
            _islandKeyboard = InputKeyboardSource.GetForIsland(island);
            _islandKeyboard.KeyDown += OnIslandKeyDown;
            _islandKeyboard.KeyUp += OnIslandKeyUp;
            _islandKeyboard.SystemKeyDown += OnIslandKeyDown;
            _islandKeyboard.SystemKeyUp += OnIslandKeyUp;
        }

        FocusManager.GotFocus += OnGlobalFocusChanged;
        FocusManager.LostFocus += OnGlobalFocusChanged;

        UpdateImeSuppression();
        SyncShortcutLabelsAndMenus();
        SyncMenuToggleStates();
    }

    private void OnShortcutStoreChanged()
    {
        if (_windowClosed || _shortcutsDisposed) return;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!_windowClosed && !_shortcutsDisposed)
                SyncShortcutLabelsAndMenus();
        });
    }

    private void OnGlobalFocusChanged(object? sender, FocusManagerGotFocusEventArgs e) => UpdateImeSuppression();
    private void OnGlobalFocusChanged(object? sender, FocusManagerLostFocusEventArgs e) => UpdateImeSuppression();

    internal void UpdateImeSuppression()
    {
        if (_windowClosed || _shortcutsDisposed || _mainHwnd == 0) return;

        bool suppress = ShouldSuppressCanvasIme();
        if (suppress)
        {
            _imeGuard.SetSuppressed(_mainHwnd, true);
        }
        else
        {
            _imeGuard.SetSuppressed(_mainHwnd, false);
        }
    }

    private bool ShouldSuppressCanvasIme() =>
        !_windowClosed &&
        !_shortcutsDisposed &&
        _isWindowActive &&
        !ViewModel.IsGalleryVisible &&
        !IsTextInputFocused() &&
        !HasBlockingPopupOpen();

    private bool IsCanvasKeyboardTargetActive() =>
        ShouldSuppressCanvasIme() && !ViewModel.GalleryOperationPending;

    private bool HasBlockingPopupOpen()
    {
        var xamlRoot = WindowRootGrid.XamlRoot;
        if (xamlRoot is null) return false;
        foreach (var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(xamlRoot))
        {
            if (popup.Child is ContentDialog or MenuFlyoutPresenter or FlyoutPresenter)
                return true;
        }
        return false;
    }

    private bool IsTextInputFocused()
    {
        var xamlRoot = WindowRootGrid.XamlRoot;
        if (xamlRoot is null) return false;
        object? focused = FocusManager.GetFocusedElement(xamlRoot);
        if (focused is TextBox or PasswordBox or RichEditBox or AutoSuggestBox or NumberBox)
            return true;
        if (focused is ComboBox { IsEditable: true })
            return true;

        if (focused is DependencyObject dep)
        {
            DependencyObject? current = dep;
            for (int i = 0; i < 4 && current is not null; i++)
            {
                current = VisualTreeHelper.GetParent(current);
                if (current is TextBox or PasswordBox or RichEditBox or AutoSuggestBox or NumberBox)
                    return true;
                if (current is ComboBox { IsEditable: true })
                    return true;
            }
        }
        return false;
    }

    private void ResetKeyboardInputState()
    {
        if (_windowClosed || _shortcutsDisposed) return;
        _altGrFilter.Reset();
        _keyDispatcher.ClearHeldKeys();
        Studio.CanvasControl.OnModifierKeyUp(VirtualKey.Space);
        Studio.CanvasControl.OnModifierKeyUp(VirtualKey.R);
        Studio.CanvasControl.OnModifierKeyUp(VirtualKey.Menu);
        Studio.CanvasControl.OnShortcutKeyboardStateChanged();
    }

    // ── Dynamic Menu & Tooltip Sync (B4.1 / B4.6 / Trap #4) ──────────────────

    internal void SyncShortcutLabelsAndMenus()
    {
        if (_windowClosed || _shortcutsDisposed) return;

        var store = ShortcutStore.Shared;

        // CommandBar & TitleBar tooltips (zero hardcoded shortcut literals).
        ToolTipService.SetToolTip(GalleryToggleButton, store.FormatTooltipWithParens("作品库", ShortcutAction.FileReturnGallery));
        ToolTipService.SetToolTip(SaveButton, store.FormatTooltipWithParens("保存画稿", ShortcutAction.FileSave));
        ToolTipService.SetToolTip(ExportButton, store.FormatTooltipWithParens("导出 PNG / JPEG / 画稿", ShortcutAction.FileExport));
        ToolTipService.SetToolTip(InspectorToggleButton, store.FormatTooltipWithParens("显示或隐藏检查器", ShortcutAction.PanelToggleInspector));
        ToolTipService.SetToolTip(UndoButton, ViewModel.UndoTooltip);
        ToolTipService.SetToolTip(RedoButton, ViewModel.RedoTooltip);

        // Static reserved shortcut for Shortcut Manager entry.
        MenuShortcuts.KeyboardAcceleratorTextOverride = IShortcutDisplayProvider.OpenShortcutManagerDisplay;

        // Dynamic MenuBar entries (primary items carry disabled KeyboardAccelerator metadata;
        // DisplayOnly duplicate items like 工具 -> 自由变换 carry 0 KeyboardAccelerators + synced text).
        foreach (var entry in _menuShortcuts)
        {
            string display = store.GetDisplayString(entry.Action) ?? string.Empty;
            entry.Item.KeyboardAcceleratorTextOverride = display;
            entry.Item.KeyboardAccelerators.Clear();

            if (!entry.DisplayOnly &&
                store.GetKeyStroke(entry.Action) is { IsMenuAccelerator: true } ks &&
                WinScanCodeMap.TryGetVirtualKey(ks.Key, out int vkInt) &&
                vkInt > 0)
            {
                entry.Item.KeyboardAccelerators.Add(new KeyboardAccelerator
                {
                    Key = (VirtualKey)vkInt,
                    Modifiers = ToVirtualKeyModifiers(ks.Modifiers),
                    IsEnabled = false,
                });
            }
        }
    }

    internal void SyncMenuToggleStates()
    {
        if (_windowClosed || _shortcutsDisposed) return;
        MenuEyedropperCurrentLayer.IsChecked = ViewModel.EyedropperSampleSource == InkEyedropperSampleSource.CurrentLayer;
        MenuToggleTransparentFg.IsChecked = ViewModel.IsTransparentForeground;
        MenuToggleTransparentBg.IsChecked = ViewModel.IsTransparentBackground;
    }

    // ── Hardware Scan-Code + AltGr + IME-Safe Keyboard Pipeline ──────────────

    private void OnIslandKeyDown(InputKeyboardSource sender, KeyEventArgs args)
    {
        if (_windowClosed || _shortcutsDisposed) return;

        var status = args.KeyStatus;
        var scanKey = ResolveInputScanKey((ushort)status.ScanCode, status.IsExtendedKey, args.VirtualKey);
        bool isRepeat = status.WasKeyDown;
        uint msgTime = Win32KeyboardLayout.GetCurrentMessageTimeMs();
        bool hasAltGr = Win32KeyboardLayout.CurrentLayoutHasAltGr();
        bool nextRightAlt = scanKey == WinScanCodeMap.LeftCtrl &&
                            Win32WindowKeyboardHook.PeekNextRightAltAtSameTime(msgTime);

        var mods = _altGrFilter.ProcessKey(scanKey, isDown: true, msgTime, hasAltGr, nextRightAlt);

        if (ViewModel.GalleryOperationPending || HasBlockingPopupOpen())
            return;

        // While an active canvas gesture is in progress (e.g. Alt + RightDrag brush resize),
        // Esc without Ctrl MUST cancel and roll back the gesture even while Alt is still held
        // (prevents Windows Alt+Esc from backgrounding the window instead of rolling back!).
        if (!ViewModel.IsGalleryVisible &&
            scanKey == WinScanCodeMap.Escape &&
            !mods.HasFlag(WinModifiers.Control) &&
            Studio.CanvasControl.HasActiveCanvasGesture)
        {
            if (!isRepeat) Studio.CanvasControl.HandleEscapeKey();
            args.Handled = true;
            return;
        }

        // Never intercept Windows reserved system chords (Alt+F4, Alt+Tab, Alt+Esc, Win+*, Ctrl+Alt+Del, Ctrl+Shift+Esc).
        if (IsOsReservedChord(scanKey, mods))
            return;

        // Modifier-only keys update canvas live gesture/cursor state (ignoring synthetic AltGr!).
        if (WinScanCodeMap.IsModifierKey(scanKey))
        {
            if (!ViewModel.IsGalleryVisible && !IsTextInputFocused())
            {
                if (mods.HasFlag(WinModifiers.Alt))
                    Studio.CanvasControl.OnModifierKeyDown(VirtualKey.Menu);
                else
                    Studio.CanvasControl.OnModifierKeyUp(VirtualKey.Menu);
                Studio.CanvasControl.OnShortcutKeyboardStateChanged();
            }
            return;
        }

        // Fixed app-level shortcut Ctrl+, -> open Shortcut Manager (never steals TextBox typing).
        if (mods == WinModifiers.Control && scanKey == WinScanCodeMap.Comma)
        {
            if (!isRepeat) ShowShortcutManager();
            args.Handled = true;
            return;
        }

        bool editingText = IsTextInputFocused();

        // Gallery mode subset (respecting TextBox search typing!).
        if (ViewModel.IsGalleryVisible)
        {
            if (!editingText && mods == WinModifiers.None && scanKey == WinScanCodeMap.Escape)
            {
                if (!isRepeat) _ = ViewModel.ToggleGalleryAsync();
                args.Handled = true;
                return;
            }

            if (ShortcutStore.Shared.FindActionForKeyDown(scanKey, mods, canvasOnly: false) is { } galleryAction &&
                ShortcutActionRouter.IsAllowedInGallery(galleryAction))
            {
                if (editingText && !mods.HasFlag(WinModifiers.Control) && !mods.HasFlag(WinModifiers.Alt) &&
                    !WinScanCodeMap.IsFunctionKey(scanKey))
                {
                    return;
                }

                if (!isRepeat || galleryAction.IsRepeatable())
                    ShortcutActionRouter.Execute(galleryAction, this, ShortcutStore.Shared);
                args.Handled = true;
            }
            return;
        }

        // C3 TextBox isolation: NEVER hijack single-key, Shift+key, AltGr, Enter/Esc/Backspace/Delete,
        // or standard text-editing Ctrl+C/X/V/A/Z/Y/Shift+Z inside any editable input control.
        if (editingText)
        {
            if (IsNativeTextEditingChord(scanKey, mods))
                return;

            if (mods.HasFlag(WinModifiers.Control) || WinScanCodeMap.IsFunctionKey(scanKey))
            {
                if (ShortcutStore.Shared.FindActionForKeyDown(scanKey, mods, canvasOnly: false) is { } textModeAction)
                {
                    if (!isRepeat || textModeAction.IsRepeatable())
                        ShortcutActionRouter.Execute(textModeAction, this, ShortcutStore.Shared);
                    args.Handled = true;
                }
            }
            return;
        }

        // Standard reserved clipboard / select-all chords on canvas (not rebindable in ShortcutStore).
        if (mods == WinModifiers.Control)
        {
            if (scanKey == WinScanCodeMap.X) { if (!isRepeat) ViewModel.CutToClipboard(); args.Handled = true; return; }
            if (scanKey == WinScanCodeMap.C) { if (!isRepeat) ViewModel.CopyToClipboard(); args.Handled = true; return; }
            if (scanKey == WinScanCodeMap.V) { if (!isRepeat) _ = ViewModel.PasteFromClipboardAsync(); args.Handled = true; return; }
            if (scanKey == WinScanCodeMap.A) { if (!isRepeat) ViewModel.SelectAll(); args.Handled = true; return; }
        }

        // Suppress bare F10 MenuBar activation on canvas (C6).
        if (mods == WinModifiers.None && scanKey == WinScanCodeMap.F10)
        {
            args.Handled = true;
            return;
        }

        // Unified Studio canvas dispatch (Esc -> Enter -> SpringZoom -> ShouldCaptureGestureKey
        // -> 83/83 ShortcutStore actions -> Digit opacity -> Arrow nudge).
        var dispatch = _keyDispatcher.HandleKeyDown(
            scanKey,
            mods,
            isRepeat,
            ViewModel.ActiveTool,
            ViewModel.HasFloatingTransform,
            canvasOnly: false);

        switch (dispatch.Kind)
        {
            case CanvasKeyDispatchKind.SuppressedRepeat:
                args.Handled = true;
                break;

            case CanvasKeyDispatchKind.Escape:
                if (Studio.CanvasControl.HandleEscapeKey())
                    args.Handled = true;
                break;

            case CanvasKeyDispatchKind.ConfirmTransform:
                ViewModel.ApplyTransform();
                args.Handled = true;
                break;

            case CanvasKeyDispatchKind.CapturedSpringZoomKey:
            case CanvasKeyDispatchKind.CapturedGestureKey:
                ForwardGestureKeyDownToCanvas(scanKey);
                args.Handled = true;
                break;

            case CanvasKeyDispatchKind.Action when dispatch.Action is { } action:
                if (ShortcutActionRouter.Execute(action, this, ShortcutStore.Shared))
                    args.Handled = true;
                break;

            case CanvasKeyDispatchKind.DigitOpacity when dispatch.OpacityValue is { } opacity:
                ViewModel.SetActiveToolOpacity(opacity);
                args.Handled = true;
                break;

            case CanvasKeyDispatchKind.ArrowNudge when dispatch.ArrowKey is { } arrow:
                if (TryMapArrowKey(arrow, out var arrowVk) &&
                    Studio.CanvasControl.HandleArrowNudge(arrowVk, dispatch.ShiftHeld))
                {
                    args.Handled = true;
                }
                break;
        }
    }

    private void OnIslandKeyUp(InputKeyboardSource sender, KeyEventArgs args)
    {
        if (_windowClosed || _shortcutsDisposed) return;

        var status = args.KeyStatus;
        var scanKey = ResolveInputScanKey((ushort)status.ScanCode, status.IsExtendedKey, args.VirtualKey);
        uint msgTime = Win32KeyboardLayout.GetCurrentMessageTimeMs();
        bool hasAltGr = Win32KeyboardLayout.CurrentLayoutHasAltGr();
        var mods = _altGrFilter.ProcessKey(scanKey, isDown: false, msgTime, hasAltGr);

        if (WinScanCodeMap.IsModifierKey(scanKey))
        {
            if (!mods.HasFlag(WinModifiers.Alt))
                Studio.CanvasControl.OnModifierKeyUp(VirtualKey.Menu);
            Studio.CanvasControl.OnShortcutKeyboardStateChanged();

            // C6: Prevent bare Alt release from activating MenuBar / AccessKeyMode while painting.
            if ((scanKey == WinScanCodeMap.LeftAlt || scanKey == WinScanCodeMap.RightAlt) &&
                !mods.HasFlag(WinModifiers.Control) &&
                IsCanvasKeyboardTargetActive())
            {
                args.Handled = true;
            }
            return;
        }

        var (keyReleased, switchToZoomTool) = _keyDispatcher.HandleKeyUp(scanKey);
        if (keyReleased)
        {
            ForwardGestureKeyUpToCanvas(scanKey);
            Studio.CanvasControl.OnShortcutKeyboardStateChanged();
        }

        if (switchToZoomTool && IsCanvasKeyboardTargetActive())
            ViewModel.SelectTool(InkTool.Zoom);
    }

    private static WinScanKey ResolveInputScanKey(ushort scanCode, bool extended, VirtualKey vk)
    {
        if (scanCode != 0)
        {
            var raw = WinScanCodeMap.NormalizeScanKey(scanCode, extended);
            if (WinScanCodeMap.IsModifierKey(raw))
                return raw;
            return WinScanCodeMap.ResolveKey(scanCode, extended, (int)vk) ?? raw;
        }

        // Fallback for synthetic VirtualKey-only events (e.g., SendInput / on-screen keyboards with scanCode == 0).
        return vk switch
        {
            VirtualKey.Control or VirtualKey.LeftControl => WinScanCodeMap.LeftCtrl,
            VirtualKey.RightControl => WinScanCodeMap.RightCtrl,
            VirtualKey.Menu or VirtualKey.LeftMenu => WinScanCodeMap.LeftAlt,
            VirtualKey.RightMenu => WinScanCodeMap.RightAlt,
            VirtualKey.Shift or VirtualKey.LeftShift => WinScanCodeMap.LeftShift,
            VirtualKey.RightShift => WinScanCodeMap.RightShift,
            VirtualKey.LeftWindows => WinScanCodeMap.LeftWin,
            VirtualKey.RightWindows => WinScanCodeMap.RightWin,
            _ => WinScanCodeMap.ResolveKey(0, extended, (int)vk) ?? default,
        };
    }

    private void ForwardGestureKeyDownToCanvas(WinScanKey scanKey)
    {
        if (scanKey == WinScanCodeMap.Space) Studio.CanvasControl.OnModifierKeyDown(VirtualKey.Space);
        else if (scanKey == WinScanCodeMap.R) Studio.CanvasControl.OnModifierKeyDown(VirtualKey.R);
        Studio.CanvasControl.OnShortcutKeyboardStateChanged();
    }

    private void ForwardGestureKeyUpToCanvas(WinScanKey scanKey)
    {
        if (scanKey == WinScanCodeMap.Space) Studio.CanvasControl.OnModifierKeyUp(VirtualKey.Space);
        else if (scanKey == WinScanCodeMap.R) Studio.CanvasControl.OnModifierKeyUp(VirtualKey.R);
    }

    private static bool IsOsReservedChord(WinScanKey key, WinModifiers mods)
    {
        if (mods.HasWin() || WinScanCodeMap.IsWinKey(key)) return true;
        var std = mods.StandardOnly();
        return (std == WinModifiers.Alt && (key == WinScanCodeMap.F4 || key == WinScanCodeMap.Tab || key == WinScanCodeMap.Escape)) ||
               (std == (WinModifiers.Alt | WinModifiers.Shift) && (key == WinScanCodeMap.Tab || key == WinScanCodeMap.Escape)) ||
               (std == (WinModifiers.Control | WinModifiers.Alt) && key == WinScanCodeMap.Delete) ||
               (std == (WinModifiers.Control | WinModifiers.Shift) && key == WinScanCodeMap.Escape);
    }

    private static bool IsNativeTextEditingChord(WinScanKey key, WinModifiers mods)
    {
        var std = mods.StandardOnly();
        if (std == WinModifiers.Control)
        {
            return key == WinScanCodeMap.C ||
                   key == WinScanCodeMap.X ||
                   key == WinScanCodeMap.V ||
                   key == WinScanCodeMap.A ||
                   key == WinScanCodeMap.Z ||
                   key == WinScanCodeMap.Y ||
                   key == WinScanCodeMap.Backspace ||
                   key == WinScanCodeMap.Delete ||
                   key == WinScanCodeMap.Home ||
                   key == WinScanCodeMap.End ||
                   WinScanCodeMap.IsArrowKey(key);
        }
        if (std == (WinModifiers.Control | WinModifiers.Shift))
        {
            return key == WinScanCodeMap.Z ||
                   key == WinScanCodeMap.Home ||
                   key == WinScanCodeMap.End ||
                   WinScanCodeMap.IsArrowKey(key);
        }
        return false;
    }

    private static bool TryMapArrowKey(WinScanKey key, out VirtualKey vk)
    {
        if (key == WinScanCodeMap.Left) { vk = VirtualKey.Left; return true; }
        if (key == WinScanCodeMap.Right) { vk = VirtualKey.Right; return true; }
        if (key == WinScanCodeMap.Up) { vk = VirtualKey.Up; return true; }
        if (key == WinScanCodeMap.Down) { vk = VirtualKey.Down; return true; }
        vk = VirtualKey.None;
        return false;
    }

    private static VirtualKeyModifiers ToVirtualKeyModifiers(WinModifiers mods)
    {
        var result = VirtualKeyModifiers.None;
        if (mods.HasFlag(WinModifiers.Control)) result |= VirtualKeyModifiers.Control;
        if (mods.HasFlag(WinModifiers.Alt)) result |= VirtualKeyModifiers.Menu;
        if (mods.HasFlag(WinModifiers.Shift)) result |= VirtualKeyModifiers.Shift;
        return result;
    }

    // ── New v1.2.0 Menu Handlers ─────────────────────────────────────────────

    private void MenuSyncEraser_Click(object sender, RoutedEventArgs e) => ViewModel.SyncEraserToCurrentBrush();

    private void MenuEyedropperCurrentLayer_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.ToggleEyedropperSampleSource();
        SyncMenuToggleStates();
    }

    private void MenuToggleTransparentFg_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.ToggleTransparentForeground();
        SyncMenuToggleStates();
    }

    private void MenuToggleTransparentBg_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.ToggleBackgroundTransparent();
        SyncMenuToggleStates();
    }

    private void MenuLayerToggleVisible_Click(object sender, RoutedEventArgs e) => ViewModel.ToggleActiveLayerVisible();
    private void MenuLayerRename_Click(object sender, RoutedEventArgs e) => _ = ShowRenameActiveLayerDialogAsync();

    private async Task ShowRenameActiveLayerDialogAsync()
    {
        var layer = ViewModel.ActiveLayer;
        if (layer is null || layer.IsPaper || WindowRootGrid.XamlRoot is null) return;

        var box = new TextBox
        {
            Text = layer.Name,
            SelectionStart = 0,
            SelectionLength = layer.Name.Length,
            PlaceholderText = "输入图层名称",
        };
        var dialog = new ContentDialog
        {
            XamlRoot = WindowRootGrid.XamlRoot,
            Title = "重命名图层",
            PrimaryButtonText = "确定",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
            Content = box,
        };
        box.KeyDown += (_, args) =>
        {
            if (args.Key == VirtualKey.Enter)
            {
                args.Handled = true;
                dialog.Hide();
                if (!string.IsNullOrWhiteSpace(box.Text))
                    ViewModel.RenameLayer(layer.Id, box.Text);
            }
        };

        _imeGuard.SetSuppressed(_mainHwnd, false);
        try
        {
            if (await dialog.ShowAsync() == ContentDialogResult.Primary && !string.IsNullOrWhiteSpace(box.Text))
                ViewModel.RenameLayer(layer.Id, box.Text);
        }
        finally
        {
            UpdateImeSuppression();
        }
    }

    private async Task ShowPlaceImagePickerAsync()
    {
        try
        {
            var file = await RasterImagePicker.PickAsync(this);
            if (file != null) ViewModel.PlaceImage(file.Path);
        }
        catch (Exception ex)
        {
            ViewModel.RaiseNotification($"无法添加图片：{ex.Message}");
        }
    }

    // ── IShortcutActionTarget (Complete 83/83 Non-Gesture Action Routing) ────

    InkTool IShortcutActionTarget.ActiveFillTool => ViewModel.ActiveFillTool;

    void IShortcutActionTarget.SelectTool(InkTool tool) => ViewModel.SelectTool(tool);
    void IShortcutActionTarget.ToggleWillowMode() => ViewModel.ToggleWillowMode();
    void IShortcutActionTarget.ToggleEyedropperSampleSource() { ViewModel.ToggleEyedropperSampleSource(); SyncMenuToggleStates(); }

    void IShortcutActionTarget.AdjustBrushSizeBySteps(int steps) => ViewModel.AdjustBrushSizeBySteps(steps);
    void IShortcutActionTarget.AdjustHardnessByDelta(float delta) => ViewModel.AdjustHardnessByDelta(delta);
    void IShortcutActionTarget.ToggleTransparentForeground() { ViewModel.ToggleTransparentForeground(); SyncMenuToggleStates(); }
    void IShortcutActionTarget.ToggleBackgroundTransparent() { ViewModel.ToggleBackgroundTransparent(); SyncMenuToggleStates(); }
    void IShortcutActionTarget.SwapColors() { ViewModel.SwapColors(); SyncMenuToggleStates(); }
    void IShortcutActionTarget.ResetColors() { ViewModel.ResetColors(); SyncMenuToggleStates(); }
    void IShortcutActionTarget.SyncEraserToCurrentBrush() => ViewModel.SyncEraserToCurrentBrush();
    void IShortcutActionTarget.TogglePigmentMixing() => ViewModel.TogglePigmentMixing();
    void IShortcutActionTarget.TogglePressureSize() => ViewModel.TogglePressureSize();
    void IShortcutActionTarget.TogglePressureOpacity() => ViewModel.TogglePressureOpacity();
    void IShortcutActionTarget.TogglePressureFlow() => ViewModel.TogglePressureFlow();
    void IShortcutActionTarget.ToggleSmudgeAxisLock() => ViewModel.ToggleSmudgeAxisLock();

    void IShortcutActionTarget.FitToWindow() => ViewModel.FitToWindow();
    void IShortcutActionTarget.ActualPixels() => ViewModel.ActualPixels();
    void IShortcutActionTarget.ZoomIn() => ViewModel.ZoomIn();
    void IShortcutActionTarget.ZoomOut() => ViewModel.ZoomOut();
    void IShortcutActionTarget.FlipViewHorizontal() => ViewModel.FlipViewHorizontal();
    void IShortcutActionTarget.FlipViewVertical() => ViewModel.FlipViewVertical();
    void IShortcutActionTarget.RotateViewLeft15() => ViewModel.RotateViewLeft15();
    void IShortcutActionTarget.RotateViewRight15() => ViewModel.RotateViewRight15();
    void IShortcutActionTarget.ResetViewOrientation() => ViewModel.ResetViewOrientation();
    void IShortcutActionTarget.ToggleFullScreen() => ToggleFullscreen();

    void IShortcutActionTarget.AddPaintLayer() => ViewModel.AddPaintLayer();
    void IShortcutActionTarget.AddGroupLayer() => ViewModel.AddGroupLayer();
    void IShortcutActionTarget.GroupActiveLayer() => ViewModel.GroupActiveLayer();
    void IShortcutActionTarget.ToggleActiveLayerVisible() => ViewModel.ToggleActiveLayerVisible();
    void IShortcutActionTarget.DuplicateActiveLayer() => ViewModel.DuplicateActiveLayer();
    void IShortcutActionTarget.RenameActiveLayer() => _ = ShowRenameActiveLayerDialogAsync();
    void IShortcutActionTarget.ShiftActiveLayer(int delta) => ViewModel.ShiftActiveLayer(delta);
    void IShortcutActionTarget.ToggleActiveClip() => ViewModel.ToggleActiveClip();
    void IShortcutActionTarget.ToggleActiveAlphaLock() => ViewModel.ToggleActiveAlphaLock();
    void IShortcutActionTarget.SelectActiveLayerAlpha() { if (ViewModel.ActiveLayerId != Guid.Empty) ViewModel.SelectLayerAlpha(ViewModel.ActiveLayerId); }
    void IShortcutActionTarget.MergeDown() => ViewModel.MergeDown();
    void IShortcutActionTarget.MergeGroup() => ViewModel.MergeGroup();
    void IShortcutActionTarget.MergeVisible() => ViewModel.MergeVisible();
    void IShortcutActionTarget.RemoveActiveLayer() => ViewModel.RemoveActiveLayer();
    void IShortcutActionTarget.ToggleMaskSoloPreview() => ViewModel.ToggleMaskSoloPreview();
    void IShortcutActionTarget.ToggleActiveLayerMaskEnabled() { if (ViewModel.ActiveLayerId != Guid.Empty) ViewModel.ToggleLayerMaskEnabled(ViewModel.ActiveLayerId); }

    void IShortcutActionTarget.ClearSelection() => ViewModel.ClearSelection();
    void IShortcutActionTarget.InvertSelection() => ViewModel.InvertSelection();
    void IShortcutActionTarget.RequestRefineSelectionDialog() => ViewModel.RequestRefineSelectionDialog();
    void IShortcutActionTarget.FillForeground() => ViewModel.FillForeground();
    void IShortcutActionTarget.FillBackground() => ViewModel.FillBackground();
    void IShortcutActionTarget.ClearPixels() => ViewModel.ClearPixels();
    void IShortcutActionTarget.TransformFlipHorizontal() => ViewModel.TransformFlipHorizontal();
    void IShortcutActionTarget.TransformFlipVertical() => ViewModel.TransformFlipVertical();
    void IShortcutActionTarget.TransformRotate90CW() => ViewModel.TransformRotate90CW();

    void IShortcutActionTarget.Undo() => ViewModel.Undo();
    void IShortcutActionTarget.Redo() => ViewModel.Redo();
    void IShortcutActionTarget.RequestFocusSearch() => ViewModel.RequestFocusSearch();
    void IShortcutActionTarget.RequestNewCanvasDialog() => ViewModel.RequestNewCanvasDialog();
    void IShortcutActionTarget.RequestOpenFileDialog() => ViewModel.RequestOpenFileDialog();
    void IShortcutActionTarget.RequestPlaceImageDialog() => _ = ShowPlaceImagePickerAsync();
    void IShortcutActionTarget.RequestCanvasPropertiesDialog() => ViewModel.RequestCanvasPropertiesDialog();
    void IShortcutActionTarget.ToggleGallery() => _ = ViewModel.ToggleGalleryAsync();
    void IShortcutActionTarget.SaveDocument() => ViewModel.SaveDocument();
    void IShortcutActionTarget.RequestSaveAsDialog() => ViewModel.RequestSaveAsDialog();
    void IShortcutActionTarget.RequestExportDialog() => ViewModel.RequestExportDialog();

    void IShortcutActionTarget.ToggleInspector() => ViewModel.ToggleInspector();
    void IShortcutActionTarget.RequestShowBrushLibrary() => ViewModel.RequestShowBrushLibrary();
    void IShortcutActionTarget.RequestShowBrushParameters() => ViewModel.RequestShowBrushParameters();
    void IShortcutActionTarget.ToggleReferenceImage()
    {
        if (_referenceImage is not null)
        {
            _referenceImage.Close();
        }
        else
        {
            ShowReferenceImage();
        }
    }
    void IShortcutActionTarget.RequestShowGradientPanel() => ViewModel.RequestShowGradientPanel();
}
