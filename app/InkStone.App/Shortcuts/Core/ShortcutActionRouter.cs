using System;
using System.Collections.Generic;
using InkStone.App.Native;

namespace InkStone.App.Shortcuts;

/// <summary>
/// Execution target for all 83 non-gesture ShortcutActions.
/// Implemented by MainWindow (production) and test doubles (ShortcutCoreTests 83/83 route verification).
/// </summary>
public interface IShortcutActionTarget
{
    InkTool ActiveFillTool { get; }

    // Tools (17)
    void SelectTool(InkTool tool);
    void ToggleWillowMode();
    void ToggleEyedropperSampleSource();

    // Brush & Color (14)
    void AdjustBrushSizeBySteps(int steps);
    void AdjustHardnessByDelta(float delta);
    void ToggleTransparentForeground();
    void ToggleBackgroundTransparent();
    void SwapColors();
    void ResetColors();
    void SyncEraserToCurrentBrush();
    void TogglePigmentMixing();
    void TogglePressureSize();
    void TogglePressureOpacity();
    void TogglePressureFlow();
    void ToggleSmudgeAxisLock();

    // View & Canvas (10)
    void FitToWindow();
    void ActualPixels();
    void ZoomIn();
    void ZoomOut();
    void FlipViewHorizontal();
    void FlipViewVertical();
    void RotateViewLeft15();
    void RotateViewRight15();
    void ResetViewOrientation();
    void ToggleFullScreen();

    // Layers & Masks (17)
    void AddPaintLayer();
    void AddGroupLayer();
    void GroupActiveLayer();
    void ToggleActiveLayerVisible();
    void DuplicateActiveLayer();
    void RenameActiveLayer();
    void ShiftActiveLayer(int delta);
    void ToggleActiveClip();
    void ToggleActiveAlphaLock();
    void SelectActiveLayerAlpha();
    void MergeDown();
    void MergeGroup();
    void MergeVisible();
    void RemoveActiveLayer();
    void ToggleMaskSoloPreview();
    void ToggleActiveLayerMaskEnabled();

    // Selection & Transform (9)
    void ClearSelection();
    void InvertSelection();
    void RequestRefineSelectionDialog();
    void FillForeground();
    void FillBackground();
    void ClearPixels();
    void TransformFlipHorizontal();
    void TransformFlipVertical();
    void TransformRotate90CW();

    // File & Edit (11)
    void Undo();
    void Redo();
    void RequestFocusSearch();
    void RequestNewCanvasDialog();
    void RequestOpenFileDialog();
    void RequestPlaceImageDialog();
    void RequestCanvasPropertiesDialog();
    void ToggleGallery();
    void SaveDocument();
    void RequestSaveAsDialog();
    void RequestExportDialog();

    // Workspace & Panels (5)
    void ToggleInspector();
    void RequestShowBrushLibrary();
    void RequestShowBrushParameters();
    void ToggleReferenceImage();
    void RequestShowGradientPanel();
}

/// <summary>
/// Single unified 83/83 non-gesture action router (Audit #33-2 + FIX-5a).
/// Guarantees every single non-gesture ShortcutAction — including previously missed
/// ToolCycleFill, BrushSizeDecrease/Increase, BrushHardnessDecrease/Increase — routes cleanly
/// whether triggered via bare key, Shift+key, or rebound Ctrl/Alt/Function chord.
/// </summary>
public static class ShortcutActionRouter
{
    private static readonly Dictionary<ShortcutAction, Action<IShortcutActionTarget, ShortcutStore>> Routes = new()
    {
        // Tools (17)
        [ShortcutAction.ToolBrush] = (t, _) => t.SelectTool(InkTool.Brush),
        [ShortcutAction.ToolSmudge] = (t, _) => t.SelectTool(InkTool.Smudge),
        [ShortcutAction.ToolEraser] = (t, _) => t.SelectTool(InkTool.Eraser),
        [ShortcutAction.ToolWillow] = (t, _) => t.SelectTool(InkTool.Willow),
        [ShortcutAction.ToolWillowMode] = (t, _) => t.ToggleWillowMode(),
        [ShortcutAction.ToolBucket] = (t, s) => t.SelectTool(s.ResolveToolBucketTarget(t.ActiveFillTool)),
        [ShortcutAction.ToolGradient] = (t, _) => t.SelectTool(InkTool.Gradient),
        [ShortcutAction.ToolCycleFill] = (t, _) => t.SelectTool(t.ActiveFillTool == InkTool.Bucket ? InkTool.Gradient : InkTool.Bucket),
        [ShortcutAction.ToolPicker] = (t, _) => t.SelectTool(InkTool.Picker),
        [ShortcutAction.EyedropperToggleSampleSource] = (t, _) => t.ToggleEyedropperSampleSource(),
        [ShortcutAction.ToolLasso] = (t, _) => t.SelectTool(InkTool.Lasso),
        [ShortcutAction.ToolWand] = (t, _) => t.SelectTool(InkTool.Wand),
        [ShortcutAction.ToolMove] = (t, _) => t.SelectTool(InkTool.Move),
        [ShortcutAction.ToolLiquify] = (t, _) => t.SelectTool(InkTool.Liquify),
        [ShortcutAction.ToolTransform] = (t, _) => t.SelectTool(InkTool.Transform),
        [ShortcutAction.ToolHand] = (t, _) => t.SelectTool(InkTool.Hand),
        [ShortcutAction.ToolZoom] = (t, _) => t.SelectTool(InkTool.Zoom),

        // Brush & Color (14)
        [ShortcutAction.BrushSizeDecrease] = (t, _) => t.AdjustBrushSizeBySteps(-1),
        [ShortcutAction.BrushSizeIncrease] = (t, _) => t.AdjustBrushSizeBySteps(1),
        [ShortcutAction.BrushHardnessDecrease] = (t, _) => t.AdjustHardnessByDelta(-0.05f),
        [ShortcutAction.BrushHardnessIncrease] = (t, _) => t.AdjustHardnessByDelta(0.05f),
        [ShortcutAction.ColorToggleTransparent] = (t, _) => t.ToggleTransparentForeground(),
        [ShortcutAction.ColorToggleBackgroundTransparent] = (t, _) => t.ToggleBackgroundTransparent(),
        [ShortcutAction.ColorSwap] = (t, _) => t.SwapColors(),
        [ShortcutAction.ColorResetDefault] = (t, _) => t.ResetColors(),
        [ShortcutAction.EraserSyncToCurrentBrush] = (t, _) => t.SyncEraserToCurrentBrush(),
        [ShortcutAction.BrushTogglePigment] = (t, _) => t.TogglePigmentMixing(),
        [ShortcutAction.BrushTogglePressureSize] = (t, _) => t.TogglePressureSize(),
        [ShortcutAction.BrushTogglePressureOpacity] = (t, _) => t.TogglePressureOpacity(),
        [ShortcutAction.BrushTogglePressureFlow] = (t, _) => t.TogglePressureFlow(),
        [ShortcutAction.SmudgeToggleAxisLock] = (t, _) => t.ToggleSmudgeAxisLock(),

        // View & Canvas (10)
        [ShortcutAction.ViewFit] = (t, _) => t.FitToWindow(),
        [ShortcutAction.ViewActualPixels] = (t, _) => t.ActualPixels(),
        [ShortcutAction.ViewZoomIn] = (t, _) => t.ZoomIn(),
        [ShortcutAction.ViewZoomOut] = (t, _) => t.ZoomOut(),
        [ShortcutAction.ViewFlipHorizontal] = (t, _) => t.FlipViewHorizontal(),
        [ShortcutAction.ViewFlipVertical] = (t, _) => t.FlipViewVertical(),
        [ShortcutAction.ViewRotateLeft] = (t, _) => t.RotateViewLeft15(),
        [ShortcutAction.ViewRotateRight] = (t, _) => t.RotateViewRight15(),
        [ShortcutAction.ViewResetOrientation] = (t, _) => t.ResetViewOrientation(),
        [ShortcutAction.ViewToggleFullScreen] = (t, _) => t.ToggleFullScreen(),

        // Layers & Masks (17)
        [ShortcutAction.LayerNew] = (t, _) => t.AddPaintLayer(),
        [ShortcutAction.LayerNewGroup] = (t, _) => t.AddGroupLayer(),
        [ShortcutAction.LayerGroupActive] = (t, _) => t.GroupActiveLayer(),
        [ShortcutAction.LayerToggleVisible] = (t, _) => t.ToggleActiveLayerVisible(),
        [ShortcutAction.LayerDuplicate] = (t, _) => t.DuplicateActiveLayer(),
        [ShortcutAction.LayerRename] = (t, _) => t.RenameActiveLayer(),
        [ShortcutAction.LayerMoveUp] = (t, _) => t.ShiftActiveLayer(1),
        [ShortcutAction.LayerMoveDown] = (t, _) => t.ShiftActiveLayer(-1),
        [ShortcutAction.LayerToggleClipping] = (t, _) => t.ToggleActiveClip(),
        [ShortcutAction.LayerToggleAlphaLock] = (t, _) => t.ToggleActiveAlphaLock(),
        [ShortcutAction.LayerLoadAlpha] = (t, _) => t.SelectActiveLayerAlpha(),
        [ShortcutAction.LayerMergeDown] = (t, _) => t.MergeDown(),
        [ShortcutAction.LayerMergeGroup] = (t, _) => t.MergeGroup(),
        [ShortcutAction.LayerMergeVisible] = (t, _) => t.MergeVisible(),
        [ShortcutAction.LayerDelete] = (t, _) => t.RemoveActiveLayer(),
        [ShortcutAction.LayerMaskToggleSolo] = (t, _) => t.ToggleMaskSoloPreview(),
        [ShortcutAction.LayerMaskToggleEnabled] = (t, _) => t.ToggleActiveLayerMaskEnabled(),

        // Selection & Transform (9)
        [ShortcutAction.SelectionDeselect] = (t, _) => t.ClearSelection(),
        [ShortcutAction.SelectionInvert] = (t, _) => t.InvertSelection(),
        [ShortcutAction.SelectionRefine] = (t, _) => t.RequestRefineSelectionDialog(),
        [ShortcutAction.EditFillForeground] = (t, _) => t.FillForeground(),
        [ShortcutAction.EditFillBackground] = (t, _) => t.FillBackground(),
        [ShortcutAction.EditClearPixels] = (t, _) => t.ClearPixels(),
        [ShortcutAction.TransformFlipH] = (t, _) => t.TransformFlipHorizontal(),
        [ShortcutAction.TransformFlipV] = (t, _) => t.TransformFlipVertical(),
        [ShortcutAction.TransformRotate90] = (t, _) => t.TransformRotate90CW(),

        // File & Edit (11)
        [ShortcutAction.EditUndo] = (t, _) => t.Undo(),
        [ShortcutAction.EditRedo] = (t, _) => t.Redo(),
        [ShortcutAction.EditSearch] = (t, _) => t.RequestFocusSearch(),
        [ShortcutAction.FileNew] = (t, _) => t.RequestNewCanvasDialog(),
        [ShortcutAction.FileOpen] = (t, _) => t.RequestOpenFileDialog(),
        [ShortcutAction.FilePlaceImage] = (t, _) => t.RequestPlaceImageDialog(),
        [ShortcutAction.FileCanvasProperties] = (t, _) => t.RequestCanvasPropertiesDialog(),
        [ShortcutAction.FileReturnGallery] = (t, _) => t.ToggleGallery(),
        [ShortcutAction.FileSave] = (t, _) => t.SaveDocument(),
        [ShortcutAction.FileSaveAs] = (t, _) => t.RequestSaveAsDialog(),
        [ShortcutAction.FileExport] = (t, _) => t.RequestExportDialog(),

        // Workspace & Panels (5)
        [ShortcutAction.PanelToggleInspector] = (t, _) => t.ToggleInspector(),
        [ShortcutAction.PanelBrushLibrary] = (t, _) => t.RequestShowBrushLibrary(),
        [ShortcutAction.PanelBrushParams] = (t, _) => t.RequestShowBrushParameters(),
        [ShortcutAction.PanelReference] = (t, _) => t.ToggleReferenceImage(),
        [ShortcutAction.PanelGradientMap] = (t, _) => t.RequestShowGradientPanel(),
    };

    public static IReadOnlyCollection<ShortcutAction> RoutedActions => Routes.Keys;

    public static bool CanRoute(ShortcutAction action) => Routes.ContainsKey(action);

    public static bool Execute(ShortcutAction action, IShortcutActionTarget target, ShortcutStore store)
    {
        if (Routes.TryGetValue(action, out var handler))
        {
            handler(target, store);
            return true;
        }
        return false;
    }

    public static bool IsAllowedInGallery(ShortcutAction action) => action is
        ShortcutAction.EditSearch or
        ShortcutAction.FileNew or
        ShortcutAction.FileOpen or
        ShortcutAction.FileReturnGallery or
        ShortcutAction.ViewToggleFullScreen;
}
