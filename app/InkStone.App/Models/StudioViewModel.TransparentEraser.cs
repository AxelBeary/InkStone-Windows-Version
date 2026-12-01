using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using CommunityToolkit.Mvvm.Input;
using InkStone.App.Native;
using InkStone.App.Shortcuts;

namespace InkStone.App.Models;

public sealed partial class StudioViewModel
{
    private readonly TransparentColorState _colorState = new();
    private readonly Dictionary<string, BrushRecipeModel> _brushEdits = new(StringComparer.Ordinal);
    private readonly Dictionary<string, BrushRecipeModel> _eraserEdits = new(StringComparer.Ordinal);
    private readonly Dictionary<Guid, bool> _rawLayerVisibleById = [];
    private readonly Dictionary<Guid, Guid> _rawLayerParentById = [];
    private readonly Dictionary<Guid, bool> _rawLayerAlphaLockById = [];
    private readonly Dictionary<Guid, InkLayerKind> _rawLayerKindById = [];

    private IShortcutDisplayProvider? _shortcutDisplayProvider;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _workspaceSaveTimer;
    private bool _pendingWorkspaceSave;

    public bool SuppressWorkspaceSave { get; set; }
    public bool HasPendingWorkspaceSave => _pendingWorkspaceSave;

    public event Action? InteractiveTipResized;
    public event Action? CursorOverlayInvalidated;
    public event Action? ShortcutsDisplayChanged;
    public event Action? FocusCanvasRequested;

    public void RequestFocusCanvas() => FocusCanvasRequested?.Invoke();

    // ── Shortcut Display Provider (Trap #4 / #33-8) ──────────────────────────
    public IShortcutDisplayProvider? ShortcutDisplayProvider
    {
        get => _shortcutDisplayProvider;
        set
        {
            if (ReferenceEquals(_shortcutDisplayProvider, value)) return;
            if (_shortcutDisplayProvider != null)
            {
                _shortcutDisplayProvider.Changed -= OnShortcutsDisplayChanged;
            }
            _shortcutDisplayProvider = value;
            if (_shortcutDisplayProvider != null)
            {
                _shortcutDisplayProvider.Changed += OnShortcutsDisplayChanged;
            }
            OnShortcutsDisplayChanged();
        }
    }

    private void OnShortcutsDisplayChanged()
    {
        RefreshHistoryTooltips();
        ShortcutsDisplayChanged?.Invoke();
    }

    public string? GetShortcutDisplay(ShortcutAction action) =>
        _shortcutDisplayProvider?.GetDisplayString(action);

    public string FormatShortcutTooltip(string baseText, ShortcutAction action, string? extra = null) =>
        _shortcutDisplayProvider != null
            ? _shortcutDisplayProvider.FormatTooltip(baseText, action, extra)
            : string.IsNullOrEmpty(extra) ? baseText : $"{baseText} · {extra}";

    public string FormatShortcutTooltipWithParens(string baseText, ShortcutAction action) =>
        _shortcutDisplayProvider != null
            ? _shortcutDisplayProvider.FormatTooltipWithParens(baseText, action)
            : baseText;

    private void RefreshHistoryTooltips()
    {
        var (undoLabel, redoLabel) = Session.GetHistoryLabels();
        string undoBase = string.IsNullOrEmpty(undoLabel) ? "撤销" : $"撤销 {undoLabel}";
        string redoBase = string.IsNullOrEmpty(redoLabel) ? "重做" : $"重做 {redoLabel}";
        UndoTooltip = FormatShortcutTooltipWithParens(undoBase, ShortcutAction.EditUndo);
        RedoTooltip = FormatShortcutTooltipWithParens(redoBase, ShortcutAction.EditRedo);
    }

    // ── Transparent Color Derived State ──────────────────────────────────────
    public InkTransparentSlot TransparentSlot => _colorState.TransparentSlot;
    public bool SwappedFromTransparentBG => _colorState.SwappedFromTransparentBG;
    public bool IsTransparentForeground => _colorState.IsTransparentForeground;
    public bool IsTransparentBackground => _colorState.IsTransparentBackground;
    public string HexDisplay => _colorState.HexDisplay;
    public bool IsWheelDimmedForTransparent => _colorState.WheelDimmed;
    public bool CanAddCustomSwatch => _colorState.AddSwatchEnabled;
    public bool IsBrushBottomEraseChecked => _colorState.BrushBottomEraseChecked;
    public bool IsBrushBottomPigmentEnabled => _colorState.BrushBottomPigmentEnabled;
    public bool IsBrushBottomPigmentChecked => _colorState.IsBrushBottomPigmentChecked(PigmentMixing);
    public bool IsCursorDashedForActiveTool => _colorState.IsBrushCursorDashed(ActiveTool);
    public ColorContext4 PersistedPaintingColors => _colorState.PersistedPaintingColors;

    public bool IsCursorDashed(InkTool effectiveTool, bool penTailEraser = false) =>
        _colorState.IsBrushCursorDashed(effectiveTool, penTailEraser);

    // ── Dual-Slot Brush & Eraser Properties ──────────────────────────────────
    public string SelectedBrushPresetId { get; private set; } = BrushDefaults.DefaultBrushPresetId;
    public string SelectedEraserPresetId { get; private set; } = BrushDefaults.DefaultEraserPresetId;

    public BrushPresetModel SelectedBrushPreset =>
        _presetById.GetValueOrDefault(SelectedBrushPresetId)
        ?? _presetById.GetValueOrDefault(BrushDefaults.DefaultBrushPresetId)
        ?? BrushPresets.First();

    public BrushPresetModel SelectedEraserPreset =>
        _presetById.GetValueOrDefault(SelectedEraserPresetId)
        ?? _presetById.GetValueOrDefault(BrushDefaults.DefaultEraserPresetId)
        ?? BrushPresets.First();

    public string SelectedBrushPresetTitle => SelectedBrushPreset.Title;
    public string SelectedEraserPresetTitle => SelectedEraserPreset.Title;

    public string ActivePresetId => ActiveTool == InkTool.Eraser ? SelectedEraserPresetId : SelectedBrushPresetId;
    public BrushPresetModel ActivePreset => ActiveTool == InkTool.Eraser ? SelectedEraserPreset : SelectedBrushPreset;
    public string ActivePresetTitle => ActivePreset.Title;
    public string StrokeOptimizationHeaderTitle =>
        ActiveTool == InkTool.Eraser ? $"橡皮 · {ActivePresetTitle}" : ActivePresetTitle;

    public static BrushRecipeModel DefaultEraserRecipe(BrushPresetModel preset) =>
        BrushDefaults.DefaultEraserRecipeFor(preset.Id, preset.ToRecipe());

    public BrushRecipeModel StoredBrushRecipe
    {
        get
        {
            var preset = SelectedBrushPreset;
            return _brushEdits.TryGetValue(preset.Id, out var edit) ? edit : preset.ToRecipe();
        }
    }

    public BrushRecipeModel StoredEraserRecipe
    {
        get
        {
            var preset = SelectedEraserPreset;
            return _eraserEdits.TryGetValue(preset.Id, out var edit) ? edit : DefaultEraserRecipe(preset);
        }
    }

    public BrushRecipeModel CurrentBrushRecipe =>
        ActiveTool == InkTool.Brush ? CaptureActiveRecipe() : StoredBrushRecipe;

    public BrushRecipeModel CurrentEraserRecipe =>
        ActiveTool == InkTool.Eraser ? CaptureActiveRecipe() : StoredEraserRecipe;

    public BrushRecipeModel ActiveBrushRecipe =>
        ActiveTool == InkTool.Eraser ? CurrentEraserRecipe : CurrentBrushRecipe;

    private BrushRecipeModel CaptureActiveRecipe() => new()
    {
        Family = BrushFamily,
        Size = BrushSize,
        Opacity = BrushOpacity,
        Pigment = PigmentMixing,
        Profile = BrushProfile,
    };

    private void ApplyRecipeToActiveFields(BrushRecipeModel recipe)
    {
        BrushFamily = recipe.Family;
        BrushSize = Math.Clamp(recipe.Size, 1f, 512f);
        BrushOpacity = Math.Clamp(recipe.Opacity, 0.01f, 1f);
        PigmentMixing = recipe.Pigment;
        BrushProfile = recipe.Profile;
        SyncActivePresetLabels();
        NotifyCompatEraserProperties();
    }

    private void SyncActivePresetLabels()
    {
        var active = ActivePreset;
        SelectedPresetId = active.Id;
        SelectedPresetTitle = active.Title;
        OnPropertyChanged(nameof(SelectedPreset));
        OnPropertyChanged(nameof(ActivePresetId));
        OnPropertyChanged(nameof(ActivePreset));
        OnPropertyChanged(nameof(ActivePresetTitle));
        OnPropertyChanged(nameof(SelectedBrushPresetTitle));
        OnPropertyChanged(nameof(SelectedEraserPresetTitle));
        OnPropertyChanged(nameof(StrokeOptimizationHeaderTitle));
    }

    private void NotifyCompatEraserProperties()
    {
        var er = CurrentEraserRecipe;
        EraserSize = er.Size;
        EraserOpacity = er.Opacity;
        EraserHardness = er.Profile.Hardness;
        EraserPressureSize = er.Profile.IsPressureSizeEnabled;
        EraserPressureOpacity = er.Profile.IsPressureOpacityEnabled;
    }

    public void StashActiveBrush()
    {
        if (ActiveTool == InkTool.Brush)
        {
            var preset = SelectedBrushPreset;
            var current = CaptureActiveRecipe();
            var baseline = preset.ToRecipe();
            if (current != baseline)
            {
                _brushEdits[preset.Id] = current;
            }
            else
            {
                _brushEdits.Remove(preset.Id);
            }
        }
        else if (ActiveTool == InkTool.Eraser)
        {
            var preset = SelectedEraserPreset;
            var current = CaptureActiveRecipe();
            var baseline = DefaultEraserRecipe(preset);
            if (current != baseline)
            {
                _eraserEdits[preset.Id] = current;
            }
            else
            {
                _eraserEdits.Remove(preset.Id);
            }
            NotifyCompatEraserProperties();
        }
        else if (ActiveTool == InkTool.Smudge)
        {
            _smudgeSize = BrushSize;
        }
    }

    [RelayCommand]
    public void SyncEraserToCurrentBrush()
    {
        if (ActiveTool == InkTool.Brush)
        {
            StashActiveBrush();
        }

        var brushPreset = SelectedBrushPreset;
        var brushRecipe = CurrentBrushRecipe;
        SelectedEraserPresetId = brushPreset.Id;

        var baseline = DefaultEraserRecipe(brushPreset);
        if (brushRecipe == baseline)
        {
            _eraserEdits.Remove(brushPreset.Id);
        }
        else
        {
            _eraserEdits[brushPreset.Id] = brushRecipe;
        }

        if (ActiveTool == InkTool.Eraser)
        {
            ApplyRecipeToActiveFields(brushRecipe);
            ApplyActiveBrushToEngine();
            BrushPreviewInvalidated?.Invoke();
            CursorOverlayInvalidated?.Invoke();
            StateSynced?.Invoke();
        }
        else
        {
            SelectTool(InkTool.Eraser);
        }

        ScheduleWorkspaceSave();
        RaiseNotification($"橡皮擦已同步为：{brushPreset.Title}");
    }

    public InkBrushSettings BuildNativeBrushSettingsForTool(InkTool targetTool)
    {
        if (targetTool == InkTool.Eraser && ActiveTool != InkTool.Eraser)
        {
            return StoredEraserRecipe.ToNativeSettings(
                ForegroundColor,
                SmudgeStrength,
                SmudgeDrag,
                SmudgeAxisLock,
                SmudgeDither);
        }
        return BuildNativeBrushSettings();
    }

    public InkBrushFamily GetEffectiveBrushFamily(InkTool targetTool) =>
        targetTool == InkTool.Eraser && ActiveTool != InkTool.Eraser
            ? StoredEraserRecipe.Family
            : BrushFamily;

    public InkBrushProfile GetEffectiveBrushProfile(InkTool targetTool) =>
        targetTool == InkTool.Eraser && ActiveTool != InkTool.Eraser
            ? StoredEraserRecipe.Profile
            : BrushProfile;

    public float GetEffectiveBrushSize(InkTool targetTool) => targetTool switch
    {
        InkTool.Liquify => LiquifyDiameter,
        InkTool.Eraser when ActiveTool != InkTool.Eraser => StoredEraserRecipe.Size,
        _ => BrushSize,
    };

    // ── Wave 2B Interactive Hold-Drag Brush Resize Hooks ─────────────────────
    public float ActiveTipSize => ActiveTool == InkTool.Liquify ? LiquifyDiameter : BrushSize;

    /// <summary>
    /// Hardness in [0, 1] for Brush and Eraser; null for Smudge and Liquify (per reference verification).
    /// </summary>
    public float? ActiveTipHardness => ActiveTool.IsBrushStroke() ? BrushProfile.Hardness : null;

    public void ApplyInteractiveTipResize(float size, float? hardness)
    {
        SuppressWorkspaceSave = true;
        if (ActiveTool == InkTool.Liquify)
        {
            if (double.IsFinite(size))
            {
                LiquifyDiameter = (int)Math.Round(Math.Clamp(size, MinLiquifyDiameter, MaxLiquifyDiameter));
                OnPropertyChanged(nameof(LiquifyDiameter));
                OnPropertyChanged(nameof(ActiveTipSize));
            }
        }
        else
        {
            float clampedSize = Math.Clamp(size, 1f, 512f);
            BrushSize = clampedSize;
            if (ActiveTool == InkTool.Smudge)
            {
                _smudgeSize = clampedSize;
            }
            if (ActiveTool.IsBrushStroke() && hardness.HasValue)
            {
                var p = BrushProfile;
                p.Hardness = Math.Clamp(hardness.Value, 0f, 1f);
                BrushProfile = p;
            }
            ApplyActiveBrushToEngine();
            if (ActiveTool == InkTool.Eraser) NotifyCompatEraserProperties();
            OnPropertyChanged(nameof(ActiveTipSize));
            OnPropertyChanged(nameof(ActiveTipHardness));
        }

        InteractiveTipResized?.Invoke();
    }

    public void CommitInteractiveTipResize()
    {
        SuppressWorkspaceSave = false;
        StashActiveBrush();
        ApplyActiveBrushToEngine();
        ScheduleWorkspaceSave();
        BrushPreviewInvalidated?.Invoke();
        CursorOverlayInvalidated?.Invoke();
        StateSynced?.Invoke();
    }

    // ── Transparent Color Commands ───────────────────────────────────────────
    [RelayCommand]
    public void ToggleTransparentInk()
    {
        var result = _colorState.ToggleTransparentInk();
        ApplyColorStateChange(result, pushNative: true, scheduleSave: true);
    }

    /// <summary>Alias matching shortcut command router contract (#10/#13).</summary>
    public void ToggleTransparentForeground() => ToggleTransparentInk();

    [RelayCommand]
    public void ToggleBackgroundTransparent()
    {
        string? swapKey = _shortcutDisplayProvider?.GetDisplayString(ShortcutAction.ColorSwap);
        var result = _colorState.ToggleBackgroundTransparent(swapKey);
        ApplyColorStateChange(result, pushNative: true, scheduleSave: true);
    }

    public void SetBackgroundTransparent(bool enabled)
    {
        string? swapKey = _shortcutDisplayProvider?.GetDisplayString(ShortcutAction.ColorSwap);
        var result = _colorState.SetBackgroundTransparent(enabled, swapKey);
        ApplyColorStateChange(result, pushNative: true, scheduleSave: true);
    }

    public void SetWillowMode(InkWillowMode mode)
    {
        WillowMode = mode;
        var result = _colorState.OnSetWillowMode(mode);
        if (result.Changed)
        {
            ApplyColorStateChange(result, pushNative: false, scheduleSave: true);
        }
        else
        {
            OnPropertyChanged(nameof(IsBrushBottomPigmentEnabled));
            OnPropertyChanged(nameof(IsBrushBottomPigmentChecked));
            StateSynced?.Invoke();
        }
    }

    private void SyncObservableRecentColors()
    {
        RecentColors.Clear();
        foreach (var c in _colorState.RecentColors)
        {
            RecentColors.Add(c);
        }
    }

    private void SyncColorPropertiesFromState()
    {
        ForegroundColor = _colorState.Foreground;
        BackgroundColor = _colorState.Background;
        OnPropertyChanged(nameof(TransparentSlot));
        OnPropertyChanged(nameof(SwappedFromTransparentBG));
        OnPropertyChanged(nameof(IsTransparentForeground));
        OnPropertyChanged(nameof(IsTransparentBackground));
        OnPropertyChanged(nameof(HexDisplay));
        OnPropertyChanged(nameof(IsWheelDimmedForTransparent));
        OnPropertyChanged(nameof(CanAddCustomSwatch));
        OnPropertyChanged(nameof(IsBrushBottomEraseChecked));
        OnPropertyChanged(nameof(IsBrushBottomPigmentEnabled));
        OnPropertyChanged(nameof(IsBrushBottomPigmentChecked));
        OnPropertyChanged(nameof(IsCursorDashedForActiveTool));
    }

    private void ApplyColorStateChange(ColorTransitionResult result, bool pushNative, bool scheduleSave)
    {
        SyncColorPropertiesFromState();
        if (result.RecordedHistoryColor.HasValue)
        {
            SyncObservableRecentColors();
        }
        if (pushNative)
        {
            Session.SetForegroundColor(ForegroundColor);
            Session.SetBackgroundColor(BackgroundColor);
        }
        RefreshDynamicGradientStopsIfPreset();
        if (!string.IsNullOrEmpty(result.Toast))
        {
            RaiseNotification(result.Toast);
        }
        if (scheduleSave)
        {
            ScheduleWorkspaceSave();
        }
        CursorOverlayInvalidated?.Invoke();
        StateSynced?.Invoke();
    }

    // ── Eyedropper Sampling Mode & Recursive Layer Visibility ────────────────
    public InkEyedropperSampleSource EyedropperSampleSource
    {
        get;
        private set;
    } = InkEyedropperSampleSource.AllLayers;

    public void SetEyedropperSampleSource(InkEyedropperSampleSource source)
    {
        if (EyedropperSampleSource == source) return;
        EyedropperSampleSource = source;
        OnPropertyChanged(nameof(EyedropperSampleSource));
        ScheduleWorkspaceSave();
        StateSynced?.Invoke();
    }

    [RelayCommand]
    public void ToggleEyedropperSampleSource()
    {
        var next = EyedropperSampleSource == InkEyedropperSampleSource.AllLayers
            ? InkEyedropperSampleSource.CurrentLayer
            : InkEyedropperSampleSource.AllLayers;
        SetEyedropperSampleSource(next);
        RaiseNotification($"吸管取样：{next.Title()}");
    }

    public bool IsActiveLayerEffectivelyVisible
    {
        get
        {
            if (ActiveLayerId == Guid.Empty) return false;
            if (_rawLayerVisibleById.Count > 0)
            {
                Guid cur = ActiveLayerId;
                int guard = 0;
                while (cur != Guid.Empty && guard++ < 64)
                {
                    if (!_rawLayerVisibleById.TryGetValue(cur, out bool visible) || !visible)
                    {
                        return false;
                    }
                    cur = _rawLayerParentById.TryGetValue(cur, out Guid parent) ? parent : Guid.Empty;
                }
                return true;
            }
            return Session.IsLayerVisible(ActiveLayerId);
        }
    }

    public bool IsActiveLayerAlphaLocked =>
        ActiveLayerId != Guid.Empty && _rawLayerAlphaLockById.TryGetValue(ActiveLayerId, out bool locked) && locked;

    // ── Alpha Lock Guard & v1.2.0 Action Toggles (#10/#13) ───────────────────
    public bool CheckAlphaLockForTool(InkTool targetTool, bool isPenTail = false)
    {
        bool alphaLock = IsActiveLayerAlphaLocked;
        bool editingMask = IsEditingMask;

        AlphaLockDecision decision = targetTool switch
        {
            InkTool.Brush or InkTool.Eraser => AlphaLockPolicy.EvaluateBrushOrEraser(
                isPenTail ? InkTool.Eraser : targetTool,
                IsTransparentForeground,
                alphaLock,
                editingMask,
                PigmentMixing),
            InkTool.Willow => AlphaLockPolicy.EvaluateWillow(
                AlphaLockPolicy.EffectiveWillowMode(WillowMode, IsTransparentForeground, isPenTail),
                alphaLock,
                editingMask),
            InkTool.Bucket => AlphaLockPolicy.EvaluateBucket(
                IsTransparentForeground,
                alphaLock,
                editingMask),
            _ => new AlphaLockDecision(Allowed: true),
        };

        if (!decision.Allowed && !string.IsNullOrEmpty(decision.Toast))
        {
            RaiseNotification(decision.Toast);
        }
        return decision.Allowed;
    }

    public bool CanApplyCurrentGradient => GradientStopRules.CanApplyGradient(GradientStops, GradientOpacity);

    public void TogglePigmentMixing()
    {
        if (ActiveTool == InkTool.Brush && IsTransparentForeground) return;
        PigmentMixing = !PigmentMixing;
        StashActiveBrush();
        ApplyActiveBrushToEngine();
        ScheduleWorkspaceSave();
        StateSynced?.Invoke();
    }

    public void TogglePressureSize()
    {
        if (!ActiveTool.IsBrushStroke()) return;
        UpdateBrushProfile(p => { p.IsPressureSizeEnabled = !p.IsPressureSizeEnabled; return p; });
    }

    public void TogglePressureOpacity()
    {
        if (!ActiveTool.IsBrushStroke()) return;
        UpdateBrushProfile(p => { p.IsPressureOpacityEnabled = !p.IsPressureOpacityEnabled; return p; });
    }

    public void TogglePressureFlow()
    {
        if (!ActiveTool.IsBrushStroke()) return;
        UpdateBrushProfile(p => { p.IsPressureFlowEnabled = !p.IsPressureFlowEnabled; return p; });
    }

    public void ToggleSmudgeAxisLock()
    {
        SmudgeAxisLock = !SmudgeAxisLock;
        ApplyActiveBrushToEngine();
        StateSynced?.Invoke();
    }

    public void ToggleActiveLayerVisible()
    {
        if (ActiveLayerId == Guid.Empty) return;
        bool current = _rawLayerVisibleById.TryGetValue(ActiveLayerId, out bool vis) ? vis : (ActiveLayer?.IsVisible ?? true);
        SetLayerVisible(ActiveLayerId, !current);
    }

    // ── Debounced Workspace Persistence (Trap #7 + zero-I/O resize) ──────────
    private void InitializeWorkspaceSaveTimer(Microsoft.UI.Dispatching.DispatcherQueue? uiQueue)
    {
        if (uiQueue == null) return;
        _workspaceSaveTimer = uiQueue.CreateTimer();
        _workspaceSaveTimer.Interval = TimeSpan.FromMilliseconds(180);
        _workspaceSaveTimer.IsRepeating = false;
        _workspaceSaveTimer.Tick += (_, _) => FlushWorkspaceState();
    }

    public void ScheduleWorkspaceSave()
    {
        if (SuppressWorkspaceSave) return;
        _pendingWorkspaceSave = true;
        if (_workspaceSaveTimer != null)
        {
            _workspaceSaveTimer.Stop();
            _workspaceSaveTimer.Start();
        }
    }

    public void FlushWorkspaceState()
    {
        _workspaceSaveTimer?.Stop();
        _pendingWorkspaceSave = false;
        SaveWorkspaceState();
    }
}
