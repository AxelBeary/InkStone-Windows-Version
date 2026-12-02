using System;
using System.ComponentModel;
using InkStone.App.Controls;
using InkStone.App.Shortcuts.Win32;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace InkStone.App.Shortcuts;

/// <summary>
/// Interactive Fluent Design 2 shortcut recorder capsule embedded in each virtualized action row.
/// Enforces Audit #33-1 / C12: detaches row subscriptions on DataContextChanged and Unloaded,
/// and invokes idempotent StopRecording() when unloaded, recycled, or opening context menu.
/// </summary>
public sealed partial class ShortcutRecorderCapsule : UserControl
{
    public static readonly DependencyProperty ViewModelProperty =
        DependencyProperty.Register(
            nameof(ViewModel),
            typeof(ShortcutManagerViewModel),
            typeof(ShortcutRecorderCapsule),
            new PropertyMetadata(null));

    private ShortcutActionRowModel? _boundRow;
    private bool _pointerOver;
    private bool _suppressNextContextMenu;

    public ShortcutManagerViewModel? ViewModel
    {
        get => (ShortcutManagerViewModel?)GetValue(ViewModelProperty);
        set => SetValue(ViewModelProperty, value);
    }

    public ShortcutAction? BoundAction => _boundRow?.Action;

    public ShortcutRecorderCapsule()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Unloaded += OnUnloaded;
        ActualThemeChanged += (_, _) => UpdateVisualState();
        KeyDown += OnCapsuleKeyDown;
    }

    private void OnDataContextChanged(FrameworkElement sender, DataContextChangedEventArgs args)
    {
        var nextRow = args.NewValue as ShortcutActionRowModel;
        if (ReferenceEquals(_boundRow, nextRow))
        {
            UpdateVisualState();
            return;
        }

        // Container recycling: stop recording if this container owned the active recording session.
        if (_boundRow is { IsRecording: true })
            ViewModel?.StopRecording();

        DetachRow();
        _boundRow = nextRow;
        if (_boundRow is not null)
            _boundRow.PropertyChanged += OnRowPropertyChanged;

        UpdateVisualState();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _suppressNextContextMenu = false;
        if (_boundRow is { IsRecording: true })
            ViewModel?.StopRecording();
        DetachRow();
    }

    private void DetachRow()
    {
        if (_boundRow is not null)
        {
            _boundRow.PropertyChanged -= OnRowPropertyChanged;
            _boundRow = null;
        }
    }

    private void OnRowPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        UpdateVisualState();
    }

    private void UpdateVisualState()
    {
        if (_boundRow is null)
        {
            CapsuleLabel.Text = "未设置";
            ClearQuickButton.Visibility = Visibility.Collapsed;
            return;
        }

        CapsuleLabel.Text = _boundRow.CapsuleText;
        ClearQuickButton.Visibility = _pointerOver && _boundRow.HasBinding && !_boundRow.IsRecording
            ? Visibility.Visible
            : Visibility.Collapsed;

        string borderKey;
        string bgKey;
        string fgKey;
        double borderThickness = 1.0;

        if (_boundRow.IsRecording)
        {
            borderKey = "CapsuleRecordingBorder";
            bgKey = "CapsuleRecordingBackground";
            fgKey = "CapsuleRecordingForeground";
            borderThickness = 2.0;
        }
        else if (_boundRow.HasConflict || _boundRow.IsConflictFeedback)
        {
            borderKey = "CapsuleConflictBorder";
            bgKey = "CapsuleConflictBackground";
            fgKey = "CapsuleBoundForeground";
        }
        else
        {
            borderKey = "CapsuleIdleBorder";
            bgKey = _pointerOver ? "CapsuleHoverBackground" : "CapsuleIdleBackground";
            fgKey = _boundRow.HasBinding ? "CapsuleBoundForeground" : "CapsuleUnboundForeground";
        }

        CapsuleBorder.BorderThickness = new Thickness(borderThickness);
        CapsuleBorder.BorderBrush = ResolveBrush(borderKey);
        CapsuleBorder.Background = ResolveBrush(bgKey);
        CapsuleLabel.Foreground = ResolveBrush(fgKey);

        AutomationProperties.SetName(this, $"{_boundRow.Title} 快捷键：{_boundRow.CapsuleText}");
        AutomationProperties.SetHelpText(this, _boundRow.IsGesture
            ? "点击或按回车开始录制画布手势，支持修饰键松开自动提交及右键拖动组合"
            : "点击或按回车开始录制快捷键，按 Esc 取消，按 Backspace 或 Delete 清除");
        AutomationProperties.SetAutomationId(this, $"ShortcutCapsule_{_boundRow.Action.WireId()}");
    }

    private Brush ResolveBrush(string key) => ThemeResourceHelper.GetBrush(this, key);

    private void Capsule_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        _pointerOver = true;
        UpdateVisualState();
    }

    private void Capsule_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        _pointerOver = false;
        UpdateVisualState();
    }

    private void Capsule_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (_boundRow is null || ViewModel is null) return;

        // Clear any stale one-shot suppression if a fresh press starts outside recording.
        if (!_boundRow.IsRecording)
            _suppressNextContextMenu = false;

        var props = e.GetCurrentPoint(this).Properties;
        bool isRight = props.IsRightButtonPressed || props.IsBarrelButtonPressed;
        bool isMiddle = props.IsMiddleButtonPressed;

        // While recording a CanvasGesture action, right-click / stylus barrel / middle-click
        // inside the capsule captures a mouse-button gesture (e.g. Alt + 右键拖动) directly!
        if (_boundRow.IsRecording && _boundRow.IsGesture && (isRight || isMiddle))
        {
            var snap = Win32KeyboardLayout.ReadPhysicalModifierSnapshot();
            var tempFilter = new AltGrFilter();
            var snapshotMods = tempFilter.SyncModifierSnapshot(
                snap.LeftCtrl, snap.RightCtrl, snap.LeftAlt, snap.RightAlt,
                snap.LeftShift, snap.RightShift, snap.LeftWin, snap.RightWin,
                Win32KeyboardLayout.CurrentLayoutHasAltGr());

            // Respect AltGr filter if already tracked by recorder; fallback to filtered snapshot when non-zero.
            var effective = ViewModel.Recorder.CurrentModifiers != WinModifiers.None
                ? ViewModel.Recorder.CurrentModifiers
                : snapshotMods;

            var btn = isRight ? GestureMouseButton.Right : GestureMouseButton.Middle;
            if (ViewModel.Recorder.HandlePointerButtonInCapsule(btn, effective))
            {
                if (isRight)
                    _suppressNextContextMenu = true;
                e.Handled = true;
                return;
            }
        }

        if (props.IsLeftButtonPressed)
        {
            _suppressNextContextMenu = false;
            Focus(FocusState.Pointer);
            if (!_boundRow.IsRecording)
                ViewModel.BeginRecording(_boundRow.Action);
            e.Handled = true;
        }
    }

    private void CapsuleBorder_ContextRequested(UIElement sender, ContextRequestedEventArgs args)
    {
        if (_suppressNextContextMenu)
        {
            _suppressNextContextMenu = false;
            args.Handled = true;
        }
    }

    private void OnCapsuleKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (_boundRow is null || ViewModel is null || _boundRow.IsRecording) return;
        if (e.Key is VirtualKey.Enter or VirtualKey.Space)
        {
            ViewModel.BeginRecording(_boundRow.Action);
            e.Handled = true;
        }
    }

    private void CapsuleMenu_Opening(object? sender, object e)
    {
        // Audit #33-1 / C12: Opening right-click context menu MUST stop any active recording hook.
        ViewModel?.StopRecording();
        if (_boundRow is null) return;
        MenuClearItem.IsEnabled = _boundRow.HasBinding;
        MenuResetItem.Visibility = _boundRow.IsCustomized ? Visibility.Visible : Visibility.Collapsed;
    }

    private void MenuRecord_Click(object sender, RoutedEventArgs e)
    {
        if (_boundRow is not null) ViewModel?.BeginRecording(_boundRow.Action);
    }

    private void MenuClear_Click(object sender, RoutedEventArgs e)
    {
        if (_boundRow is not null) ViewModel?.ClearAction(_boundRow.Action);
    }

    private void MenuReset_Click(object sender, RoutedEventArgs e)
    {
        if (_boundRow is not null) ViewModel?.ResetAction(_boundRow.Action);
    }

    private void ClearQuickButton_Click(object sender, RoutedEventArgs e)
    {
        if (_boundRow is not null) ViewModel?.ClearAction(_boundRow.Action);
    }
}
