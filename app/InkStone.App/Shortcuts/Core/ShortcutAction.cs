using System;
using System.Collections.Generic;
using InkStone.App.Native;

namespace InkStone.App.Shortcuts;

/// <summary>
/// Fixed 8-category taxonomy for InkStone v1.2.0 shortcuts (17/14/5/10/17/9/11/5 = 88 actions).
/// </summary>
public enum ShortcutCategory
{
    Tools = 0,
    BrushAndColor = 1,
    CanvasGestures = 2,
    View = 3,
    Layers = 4,
    Selection = 5,
    FileAndEdit = 6,
    Workspace = 7,
}

/// <summary>
/// Behavioral classification of a shortcut action.
/// </summary>
public enum ShortcutKind
{
    Command = 0,
    Tool = 1,
    SpringTool = 2,
    CanvasGesture = 3,
}

/// <summary>
/// Built-in Windows shortcut presets (0 internal conflicts, 0 Alt+Space defaults, F11 fullscreen).
/// </summary>
public enum ShortcutPresetId
{
    InkstoneDefault = 0,
    LeftHanded = 1,
    CspFriendly = 2,
    PhotoshopFriendly = 3,
}

/// <summary>
/// Complete 88-action catalog matching fixtures/shortcut-actions-and-presets-reference.json.
/// </summary>
public enum ShortcutAction
{
    // Tools (17)
    ToolBrush,
    ToolSmudge,
    ToolEraser,
    ToolWillow,
    ToolWillowMode,
    ToolBucket,
    ToolGradient,
    ToolCycleFill,
    ToolPicker,
    EyedropperToggleSampleSource,
    ToolLasso,
    ToolWand,
    ToolMove,
    ToolLiquify,
    ToolTransform,
    ToolHand,
    ToolZoom,

    // Brush & Color (14)
    BrushSizeDecrease,
    BrushSizeIncrease,
    BrushHardnessDecrease,
    BrushHardnessIncrease,
    ColorToggleTransparent,
    ColorToggleBackgroundTransparent,
    ColorSwap,
    ColorResetDefault,
    EraserSyncToCurrentBrush,
    BrushTogglePigment,
    BrushTogglePressureSize,
    BrushTogglePressureOpacity,
    BrushTogglePressureFlow,
    SmudgeToggleAxisLock,

    // Canvas Gestures (5)
    GesturePan,
    GestureRotate,
    GestureRotateAlt,
    GestureResizeBrush,
    GestureEyedropper,

    // View & Canvas (10)
    ViewFit,
    ViewActualPixels,
    ViewZoomIn,
    ViewZoomOut,
    ViewFlipHorizontal,
    ViewFlipVertical,
    ViewRotateLeft,
    ViewRotateRight,
    ViewResetOrientation,
    ViewToggleFullScreen,

    // Layers & Masks (17)
    LayerNew,
    LayerNewGroup,
    LayerGroupActive,
    LayerToggleVisible,
    LayerDuplicate,
    LayerRename,
    LayerMoveUp,
    LayerMoveDown,
    LayerToggleClipping,
    LayerToggleAlphaLock,
    LayerLoadAlpha,
    LayerMergeDown,
    LayerMergeGroup,
    LayerMergeVisible,
    LayerDelete,
    LayerMaskToggleSolo,
    LayerMaskToggleEnabled,

    // Selection & Transform (9)
    SelectionDeselect,
    SelectionInvert,
    SelectionRefine,
    EditFillForeground,
    EditFillBackground,
    EditClearPixels,
    TransformFlipH,
    TransformFlipV,
    TransformRotate90,

    // File & Edit (11)
    EditUndo,
    EditRedo,
    EditSearch,
    FileNew,
    FileOpen,
    FilePlaceImage,
    FileCanvasProperties,
    FileReturnGallery,
    FileSave,
    FileSaveAs,
    FileExport,

    // Workspace & Panels (5)
    PanelToggleInspector,
    PanelBrushLibrary,
    PanelBrushParams,
    PanelReference,
    PanelGradientMap,
}

/// <summary>
/// Metadata and lookup helpers for all 88 ShortcutAction values, 8 categories, and 4 presets.
/// </summary>
public static class ShortcutActionMetadata
{
    public static readonly ShortcutAction[] AllActions = Enum.GetValues<ShortcutAction>();
    public static readonly ShortcutCategory[] AllCategories = Enum.GetValues<ShortcutCategory>();
    public static readonly ShortcutPresetId[] AllPresets = Enum.GetValues<ShortcutPresetId>();

    private static readonly Dictionary<string, ShortcutAction> ActionByWireId = BuildActionWireMap();
    private static readonly Dictionary<string, ShortcutCategory> CategoryByWireId = BuildCategoryWireMap();
    private static readonly Dictionary<string, ShortcutPresetId> PresetByWireId = BuildPresetWireMap();

    private static Dictionary<string, ShortcutAction> BuildActionWireMap()
    {
        var map = new Dictionary<string, ShortcutAction>(AllActions.Length, StringComparer.Ordinal);
        foreach (var action in AllActions)
            map[action.WireId()] = action;
        return map;
    }

    private static Dictionary<string, ShortcutCategory> BuildCategoryWireMap()
    {
        var map = new Dictionary<string, ShortcutCategory>(AllCategories.Length, StringComparer.Ordinal);
        foreach (var category in AllCategories)
            map[category.WireId()] = category;
        return map;
    }

    private static Dictionary<string, ShortcutPresetId> BuildPresetWireMap()
    {
        var map = new Dictionary<string, ShortcutPresetId>(AllPresets.Length, StringComparer.Ordinal);
        foreach (var preset in AllPresets)
            map[preset.WireId()] = preset;
        return map;
    }

    public static string WireId(this ShortcutAction action)
    {
        string name = action.ToString();
        return char.ToLowerInvariant(name[0]) + name[1..];
    }

    public static bool TryParseActionWireId(string? id, out ShortcutAction action)
    {
        if (string.IsNullOrEmpty(id))
        {
            action = default;
            return false;
        }
        return ActionByWireId.TryGetValue(id, out action);
    }

    public static string WireId(this ShortcutCategory category)
    {
        string name = category.ToString();
        return char.ToLowerInvariant(name[0]) + name[1..];
    }

    public static bool TryParseCategoryWireId(string? id, out ShortcutCategory category)
    {
        if (string.IsNullOrEmpty(id))
        {
            category = default;
            return false;
        }
        return CategoryByWireId.TryGetValue(id, out category);
    }

    public static string WireId(this ShortcutPresetId preset)
    {
        string name = preset.ToString();
        return char.ToLowerInvariant(name[0]) + name[1..];
    }

    public static bool TryParsePresetWireId(string? id, out ShortcutPresetId preset)
    {
        if (string.IsNullOrEmpty(id))
        {
            preset = default;
            return false;
        }
        return PresetByWireId.TryGetValue(id, out preset);
    }

    public static string Title(this ShortcutCategory category) => category switch
    {
        ShortcutCategory.Tools => "工具",
        ShortcutCategory.BrushAndColor => "笔刷与颜色",
        ShortcutCategory.CanvasGestures => "画布手势",
        ShortcutCategory.View => "视图与画布",
        ShortcutCategory.Layers => "图层与蒙版",
        ShortcutCategory.Selection => "选区与变换",
        ShortcutCategory.FileAndEdit => "文件与编辑",
        ShortcutCategory.Workspace => "窗口与面板",
        _ => string.Empty,
    };

    public static string Subtitle(this ShortcutCategory category) => category switch
    {
        ShortcutCategory.Tools => "画笔、橡皮、选区、填充与吸管等单键工具切换",
        ShortcutCategory.BrushAndColor => "笔尖大小、硬度、透明色橡皮模式与前后景色操作",
        ShortcutCategory.CanvasGestures => "按住修饰键、按键或鼠标右键并在画布拖动触发。点击胶囊后按下修饰键松开即可录入纯修饰键手势",
        ShortcutCategory.View => "缩放、旋转、镜像翻转与全屏画布视图控制",
        ShortcutCategory.Layers => "图层新建、编组、排序、混合、合并与蒙版操作",
        ShortcutCategory.Selection => "选区管理、像素填充清除与自由变换快捷动作",
        ShortcutCategory.FileAndEdit => "撤销重做、搜索、新建、打开、保存与导出",
        ShortcutCategory.Workspace => "检查器、笔刷库、笔刷参数与参考图面板显示",
        _ => string.Empty,
    };

    /// <summary>Segoe Fluent Icons glyph code for Windows Fluent Design 2 UI.</summary>
    public static string Glyph(this ShortcutCategory category) => category switch
    {
        ShortcutCategory.Tools => "\uEE56",
        ShortcutCategory.BrushAndColor => "\uE790",
        ShortcutCategory.CanvasGestures => "\uE7C9",
        ShortcutCategory.View => "\uE71E",
        ShortcutCategory.Layers => "\uE81E",
        ShortcutCategory.Selection => "\uE7A8",
        ShortcutCategory.FileAndEdit => "\uE8A5",
        ShortcutCategory.Workspace => "\uE8A0",
        _ => "\uE765",
    };

    public static string Title(this ShortcutPresetId preset) => preset switch
    {
        ShortcutPresetId.InkstoneDefault => "砚绘默认",
        ShortcutPresetId.LeftHanded => "左手绘图（右手键盘）",
        ShortcutPresetId.CspFriendly => "Clip Studio Paint 习惯",
        ShortcutPresetId.PhotoshopFriendly => "Photoshop 习惯",
        _ => "砚绘默认",
    };

    public static string Summary(this ShortcutPresetId preset) => preset switch
    {
        ShortcutPresetId.InkstoneDefault => "原生砚绘 Windows 布局，Alt+右键拖动调笔尖，Shift+空格+拖动备用旋转，C 切换透明色",
        ShortcutPresetId.LeftHanded => "高频工具、Backspace 撤销与 Alt+右键调笔尖集中在右半键盘，无需 Right Ctrl 即可适配轻薄笔记本",
        ShortcutPresetId.CspFriendly => "对齐 Windows CSP 习惯：P 画笔、C 透明色、Ctrl+Alt+拖动调笔尖、Shift+空格+拖动旋转画布",
        ShortcutPresetId.PhotoshopFriendly => "经典 Windows Photoshop 键位，Alt+右键拖动调笔尖，Ctrl+Shift+X 液化，Ctrl+Alt+G 剪切蒙版",
        _ => string.Empty,
    };

    public static ShortcutCategory Category(this ShortcutAction action) => action switch
    {
        ShortcutAction.ToolBrush or ShortcutAction.ToolSmudge or ShortcutAction.ToolEraser or
        ShortcutAction.ToolWillow or ShortcutAction.ToolWillowMode or ShortcutAction.ToolBucket or
        ShortcutAction.ToolGradient or ShortcutAction.ToolCycleFill or ShortcutAction.ToolPicker or
        ShortcutAction.EyedropperToggleSampleSource or ShortcutAction.ToolLasso or ShortcutAction.ToolWand or
        ShortcutAction.ToolMove or ShortcutAction.ToolLiquify or ShortcutAction.ToolTransform or
        ShortcutAction.ToolHand or ShortcutAction.ToolZoom => ShortcutCategory.Tools,

        ShortcutAction.BrushSizeDecrease or ShortcutAction.BrushSizeIncrease or
        ShortcutAction.BrushHardnessDecrease or ShortcutAction.BrushHardnessIncrease or
        ShortcutAction.ColorToggleTransparent or ShortcutAction.ColorToggleBackgroundTransparent or
        ShortcutAction.ColorSwap or ShortcutAction.ColorResetDefault or
        ShortcutAction.EraserSyncToCurrentBrush or ShortcutAction.BrushTogglePigment or
        ShortcutAction.BrushTogglePressureSize or ShortcutAction.BrushTogglePressureOpacity or
        ShortcutAction.BrushTogglePressureFlow or ShortcutAction.SmudgeToggleAxisLock => ShortcutCategory.BrushAndColor,

        ShortcutAction.GesturePan or ShortcutAction.GestureRotate or ShortcutAction.GestureRotateAlt or
        ShortcutAction.GestureResizeBrush or ShortcutAction.GestureEyedropper => ShortcutCategory.CanvasGestures,

        ShortcutAction.ViewFit or ShortcutAction.ViewActualPixels or ShortcutAction.ViewZoomIn or
        ShortcutAction.ViewZoomOut or ShortcutAction.ViewFlipHorizontal or ShortcutAction.ViewFlipVertical or
        ShortcutAction.ViewRotateLeft or ShortcutAction.ViewRotateRight or
        ShortcutAction.ViewResetOrientation or ShortcutAction.ViewToggleFullScreen => ShortcutCategory.View,

        ShortcutAction.LayerNew or ShortcutAction.LayerNewGroup or ShortcutAction.LayerGroupActive or
        ShortcutAction.LayerToggleVisible or ShortcutAction.LayerDuplicate or ShortcutAction.LayerRename or
        ShortcutAction.LayerMoveUp or ShortcutAction.LayerMoveDown or ShortcutAction.LayerToggleClipping or
        ShortcutAction.LayerToggleAlphaLock or ShortcutAction.LayerLoadAlpha or ShortcutAction.LayerMergeDown or
        ShortcutAction.LayerMergeGroup or ShortcutAction.LayerMergeVisible or ShortcutAction.LayerDelete or
        ShortcutAction.LayerMaskToggleSolo or ShortcutAction.LayerMaskToggleEnabled => ShortcutCategory.Layers,

        ShortcutAction.SelectionDeselect or ShortcutAction.SelectionInvert or ShortcutAction.SelectionRefine or
        ShortcutAction.EditFillForeground or ShortcutAction.EditFillBackground or ShortcutAction.EditClearPixels or
        ShortcutAction.TransformFlipH or ShortcutAction.TransformFlipV or
        ShortcutAction.TransformRotate90 => ShortcutCategory.Selection,

        ShortcutAction.EditUndo or ShortcutAction.EditRedo or ShortcutAction.EditSearch or
        ShortcutAction.FileNew or ShortcutAction.FileOpen or ShortcutAction.FilePlaceImage or
        ShortcutAction.FileCanvasProperties or ShortcutAction.FileReturnGallery or ShortcutAction.FileSave or
        ShortcutAction.FileSaveAs or ShortcutAction.FileExport => ShortcutCategory.FileAndEdit,

        ShortcutAction.PanelToggleInspector or ShortcutAction.PanelBrushLibrary or
        ShortcutAction.PanelBrushParams or ShortcutAction.PanelReference or
        ShortcutAction.PanelGradientMap => ShortcutCategory.Workspace,

        _ => ShortcutCategory.Tools,
    };

    public static ShortcutKind Kind(this ShortcutAction action) => action switch
    {
        ShortcutAction.ToolBrush or ShortcutAction.ToolSmudge or ShortcutAction.ToolEraser or
        ShortcutAction.ToolWillow or ShortcutAction.ToolBucket or ShortcutAction.ToolGradient or
        ShortcutAction.ToolPicker or ShortcutAction.ToolLasso or ShortcutAction.ToolWand or
        ShortcutAction.ToolMove or ShortcutAction.ToolLiquify or ShortcutAction.ToolTransform or
        ShortcutAction.ToolHand => ShortcutKind.Tool,

        ShortcutAction.ToolZoom => ShortcutKind.SpringTool,

        ShortcutAction.GesturePan or ShortcutAction.GestureRotate or ShortcutAction.GestureRotateAlt or
        ShortcutAction.GestureResizeBrush or ShortcutAction.GestureEyedropper => ShortcutKind.CanvasGesture,

        _ => ShortcutKind.Command,
    };

    /// <summary>
    /// Exact 12-action keyboard auto-repeat whitelist. All other 76 actions suppress key repeat.
    /// </summary>
    public static bool IsRepeatable(this ShortcutAction action) => action is
        ShortcutAction.BrushSizeDecrease or
        ShortcutAction.BrushSizeIncrease or
        ShortcutAction.BrushHardnessDecrease or
        ShortcutAction.BrushHardnessIncrease or
        ShortcutAction.ViewRotateLeft or
        ShortcutAction.ViewRotateRight or
        ShortcutAction.ViewZoomIn or
        ShortcutAction.ViewZoomOut or
        ShortcutAction.LayerMoveUp or
        ShortcutAction.LayerMoveDown or
        ShortcutAction.EditUndo or
        ShortcutAction.EditRedo;

    public static string GestureVerb(this ShortcutAction action) =>
        action == ShortcutAction.GestureEyedropper ? "点击/拖动" : "拖动";

    public static string Title(this ShortcutAction action) => action switch
    {
        ShortcutAction.ToolBrush => "画笔",
        ShortcutAction.ToolSmudge => "涂抹",
        ShortcutAction.ToolEraser => "橡皮擦",
        ShortcutAction.ToolWillow => "柳叶笔",
        ShortcutAction.ToolWillowMode => "切换柳叶铺色与擦除",
        ShortcutAction.ToolBucket => "油漆桶",
        ShortcutAction.ToolGradient => "渐变",
        ShortcutAction.ToolCycleFill => "切换油漆桶与渐变",
        ShortcutAction.ToolPicker => "吸管",
        ShortcutAction.EyedropperToggleSampleSource => "切换吸管取样范围",
        ShortcutAction.ToolLasso => "套索",
        ShortcutAction.ToolWand => "魔棒",
        ShortcutAction.ToolMove => "移动",
        ShortcutAction.ToolLiquify => "液化",
        ShortcutAction.ToolTransform => "自由变换",
        ShortcutAction.ToolHand => "抓手",
        ShortcutAction.ToolZoom => "缩放",

        ShortcutAction.BrushSizeDecrease => "减小笔尖大小",
        ShortcutAction.BrushSizeIncrease => "增大笔尖大小",
        ShortcutAction.BrushHardnessDecrease => "降低笔刷硬度",
        ShortcutAction.BrushHardnessIncrease => "提高笔刷硬度",
        ShortcutAction.ColorToggleTransparent => "透明色（画笔橡皮模式）",
        ShortcutAction.ColorToggleBackgroundTransparent => "将背景色设为透明",
        ShortcutAction.ColorSwap => "交换前景与背景色",
        ShortcutAction.ColorResetDefault => "恢复默认黑白色",
        ShortcutAction.EraserSyncToCurrentBrush => "橡皮同步当前画笔",
        ShortcutAction.BrushTogglePigment => "切换颜料混色",
        ShortcutAction.BrushTogglePressureSize => "切换笔压控制大小",
        ShortcutAction.BrushTogglePressureOpacity => "切换笔压控制不透明度",
        ShortcutAction.BrushTogglePressureFlow => "切换笔压控制流量",
        ShortcutAction.SmudgeToggleAxisLock => "切换涂抹双轴锁定",

        ShortcutAction.GesturePan => "临时抓手平移画布",
        ShortcutAction.GestureRotate => "临时旋转画布",
        ShortcutAction.GestureRotateAlt => "临时旋转画布（备用）",
        ShortcutAction.GestureResizeBrush => "拖动调整笔尖大小",
        ShortcutAction.GestureEyedropper => "临时吸管取色",

        ShortcutAction.ViewFit => "适合窗口",
        ShortcutAction.ViewActualPixels => "实际像素 (100%)",
        ShortcutAction.ViewZoomIn => "放大画布",
        ShortcutAction.ViewZoomOut => "缩小画布",
        ShortcutAction.ViewFlipHorizontal => "水平翻转视图",
        ShortcutAction.ViewFlipVertical => "垂直翻转视图",
        ShortcutAction.ViewRotateLeft => "向左旋转 15°",
        ShortcutAction.ViewRotateRight => "向右旋转 15°",
        ShortcutAction.ViewResetOrientation => "重置旋转与翻转",
        ShortcutAction.ViewToggleFullScreen => "进入或退出全屏",

        ShortcutAction.LayerNew => "新建图层",
        ShortcutAction.LayerNewGroup => "新建空组",
        ShortcutAction.LayerGroupActive => "从当前图层建立组",
        ShortcutAction.LayerToggleVisible => "显示或隐藏当前图层",
        ShortcutAction.LayerDuplicate => "复制图层",
        ShortcutAction.LayerRename => "重命名图层…",
        ShortcutAction.LayerMoveUp => "上移一层",
        ShortcutAction.LayerMoveDown => "下移一层",
        ShortcutAction.LayerToggleClipping => "创建或释放剪切蒙版",
        ShortcutAction.LayerToggleAlphaLock => "锁定透明像素",
        ShortcutAction.LayerLoadAlpha => "载入图层像素",
        ShortcutAction.LayerMergeDown => "向下合并",
        ShortcutAction.LayerMergeGroup => "合并当前组",
        ShortcutAction.LayerMergeVisible => "合并可见图层",
        ShortcutAction.LayerDelete => "删除图层",
        ShortcutAction.LayerMaskToggleSolo => "单独查看蒙版",
        ShortcutAction.LayerMaskToggleEnabled => "启用或停用蒙版",

        ShortcutAction.SelectionDeselect => "取消选择",
        ShortcutAction.SelectionInvert => "反向选区",
        ShortcutAction.SelectionRefine => "羽化/扩展选区…",
        ShortcutAction.EditFillForeground => "用前景色填充",
        ShortcutAction.EditFillBackground => "用背景色填充",
        ShortcutAction.EditClearPixels => "清除选中像素",
        ShortcutAction.TransformFlipH => "变换水平翻转",
        ShortcutAction.TransformFlipV => "变换垂直翻转",
        ShortcutAction.TransformRotate90 => "变换顺时针旋转 90°",

        ShortcutAction.EditUndo => "撤销",
        ShortcutAction.EditRedo => "重做",
        ShortcutAction.EditSearch => "搜索…",
        ShortcutAction.FileNew => "新建画布…",
        ShortcutAction.FileOpen => "打开或导入 PSD/图片…",
        ShortcutAction.FilePlaceImage => "添加图片为图层…",
        ShortcutAction.FileCanvasProperties => "画布属性…",
        ShortcutAction.FileReturnGallery => "返回作品库",
        ShortcutAction.FileSave => "保存画稿",
        ShortcutAction.FileSaveAs => "另存为…",
        ShortcutAction.FileExport => "导出 PNG / JPEG…",

        ShortcutAction.PanelToggleInspector => "显示或隐藏检查器",
        ShortcutAction.PanelBrushLibrary => "打开笔刷库",
        ShortcutAction.PanelBrushParams => "显示笔刷参数",
        ShortcutAction.PanelReference => "显示或隐藏参考图",
        ShortcutAction.PanelGradientMap => "渐变映射…",

        _ => string.Empty,
    };

    public static string? Subtitle(this ShortcutAction action) => action switch
    {
        ShortcutAction.ToolZoom => "轻按切换缩放工具，按住拖动临时平滑缩放",
        ShortcutAction.EyedropperToggleSampleSource => "在「当前图层」与「所有可见图层」取样之间切换",
        ShortcutAction.ColorToggleTransparent => "保持当前笔刷材质，一键切换透明擦除模式",
        ShortcutAction.ColorToggleBackgroundTransparent => "设为透明后配合交换前背景色即可当橡皮使用",
        ShortcutAction.EraserSyncToCurrentBrush => "将橡皮擦笔刷同步为当前画笔预设",
        ShortcutAction.GestureResizeBrush => "左右拖动调节笔尖直径，可选上下拖动调节硬度（支持鼠标右键与笔侧键）",
        ShortcutAction.GestureRotateAlt => "备用画布旋转手势；如与自定义调笔尖冲突可替换解绑",
        ShortcutAction.GestureEyedropper => "在画笔、橡皮、涂抹或柳叶笔下按住临时取色",
        _ => null,
    };

    public static string SearchAliases(this ShortcutAction action) => action switch
    {
        ShortcutAction.ToolBrush => "brush pen paint huabi",
        ShortcutAction.ToolSmudge => "smudge blend blur tumo",
        ShortcutAction.ToolEraser => "eraser xiangpi",
        ShortcutAction.ToolWillow => "willow lasso fill liuye",
        ShortcutAction.ToolWillowMode => "willow erase fill mode",
        ShortcutAction.ToolBucket => "bucket paint fill youqitong",
        ShortcutAction.ToolGradient => "gradient jianbian",
        ShortcutAction.ToolCycleFill => "bucket gradient toggle fill",
        ShortcutAction.ToolPicker => "eyedropper color picker sample xiguan",
        ShortcutAction.EyedropperToggleSampleSource => "eyedropper current layer all layers sample source xiguan quse",
        ShortcutAction.ToolLasso => "lasso select taosuo",
        ShortcutAction.ToolWand => "magic wand select mobang",
        ShortcutAction.ToolMove => "move yidong",
        ShortcutAction.ToolLiquify => "liquify warp yehua",
        ShortcutAction.ToolTransform => "free transform scale rotate bianhuan",
        ShortcutAction.ToolHand => "hand pan zhuashou",
        ShortcutAction.ToolZoom => "zoom magnify suofang",
        ShortcutAction.BrushSizeDecrease => "brush size smaller decrease bijian daxiao",
        ShortcutAction.BrushSizeIncrease => "brush size larger increase bijian daxiao",
        ShortcutAction.BrushHardnessDecrease => "brush hardness softer decrease yingdu",
        ShortcutAction.BrushHardnessIncrease => "brush hardness harder increase yingdu",
        ShortcutAction.ColorToggleTransparent => "transparent color eraser csp toumingse xiangpi",
        ShortcutAction.ColorToggleBackgroundTransparent => "background transparent color beijing toumingse",
        ShortcutAction.ColorSwap => "swap foreground background color jiaohuan",
        ShortcutAction.ColorResetDefault => "default black white color heibai",
        ShortcutAction.EraserSyncToCurrentBrush => "eraser sync brush preset tongbu",
        ShortcutAction.BrushTogglePigment => "pigment spectral mix yanliao",
        ShortcutAction.BrushTogglePressureSize => "pressure size biya",
        ShortcutAction.BrushTogglePressureOpacity => "pressure opacity biya",
        ShortcutAction.BrushTogglePressureFlow => "pressure flow biya",
        ShortcutAction.SmudgeToggleAxisLock => "smudge axis lock",
        ShortcutAction.GesturePan => "pan hand space drag pingyi",
        ShortcutAction.GestureRotate => "rotate canvas drag xuanzhuan",
        ShortcutAction.GestureRotateAlt => "rotate canvas shift alt space drag xuanzhuan",
        ShortcutAction.GestureResizeBrush => "resize brush drag size hardness alt right ctrl tiaobi daxiao",
        ShortcutAction.GestureEyedropper => "eyedropper alt pick quse",
        ShortcutAction.ViewFit => "fit window shihe",
        ShortcutAction.ViewActualPixels => "actual pixels 100%",
        ShortcutAction.ViewZoomIn => "zoom in fangda",
        ShortcutAction.ViewZoomOut => "zoom out suoxiao",
        ShortcutAction.ViewFlipHorizontal => "flip horizontal mirror fanzhuan",
        ShortcutAction.ViewFlipVertical => "flip vertical mirror fanzhuan",
        ShortcutAction.ViewRotateLeft => "rotate left ccw",
        ShortcutAction.ViewRotateRight => "rotate right cw",
        ShortcutAction.ViewResetOrientation => "reset view rotation flip",
        ShortcutAction.ViewToggleFullScreen => "fullscreen f11 quanping",
        ShortcutAction.LayerNew => "new layer xinjian tuceng",
        ShortcutAction.LayerNewGroup => "new group folder zu",
        ShortcutAction.LayerGroupActive => "group layer bianzu",
        ShortcutAction.LayerToggleVisible => "hide show layer visibility",
        ShortcutAction.LayerDuplicate => "duplicate layer fuzhi",
        ShortcutAction.LayerRename => "rename layer chongmingming",
        ShortcutAction.LayerMoveUp => "layer up shangyi",
        ShortcutAction.LayerMoveDown => "layer down xiayi",
        ShortcutAction.LayerToggleClipping => "clipping mask jianqie",
        ShortcutAction.LayerToggleAlphaLock => "alpha lock transparent suoding",
        ShortcutAction.LayerLoadAlpha => "load alpha selection",
        ShortcutAction.LayerMergeDown => "merge down hebing",
        ShortcutAction.LayerMergeGroup => "merge group hebing",
        ShortcutAction.LayerMergeVisible => "merge visible hebing",
        ShortcutAction.LayerDelete => "delete layer shanchu",
        ShortcutAction.LayerMaskToggleSolo => "solo mask preview mengban",
        ShortcutAction.LayerMaskToggleEnabled => "toggle mask disable enable mengban",
        ShortcutAction.SelectionDeselect => "deselect clear selection quxiao xuanqu",
        ShortcutAction.SelectionInvert => "invert selection fanxuan",
        ShortcutAction.SelectionRefine => "feather expand selection yuhua",
        ShortcutAction.EditFillForeground => "fill foreground color tianchong",
        ShortcutAction.EditFillBackground => "fill background color tianchong",
        ShortcutAction.EditClearPixels => "clear delete pixels qingchu",
        ShortcutAction.TransformFlipH => "transform flip horizontal",
        ShortcutAction.TransformFlipV => "transform flip vertical",
        ShortcutAction.TransformRotate90 => "transform rotate 90",
        ShortcutAction.EditUndo => "undo chexiao",
        ShortcutAction.EditRedo => "redo chongzuo",
        ShortcutAction.EditSearch => "search find sousuo",
        ShortcutAction.FileNew => "new canvas xinjian",
        ShortcutAction.FileOpen => "open import psd dakai",
        ShortcutAction.FilePlaceImage => "place image layer tupian",
        ShortcutAction.FileCanvasProperties => "canvas properties size dpi",
        ShortcutAction.FileReturnGallery => "gallery return library zuopinku",
        ShortcutAction.FileSave => "save baocun",
        ShortcutAction.FileSaveAs => "save as lingcunwei",
        ShortcutAction.FileExport => "export png jpeg daochu",
        ShortcutAction.PanelToggleInspector => "inspector sidebar jianchaqi",
        ShortcutAction.PanelBrushLibrary => "brush library bishuku",
        ShortcutAction.PanelBrushParams => "brush parameters studio bishu canshu",
        ShortcutAction.PanelReference => "reference image cankaotu",
        ShortcutAction.PanelGradientMap => "gradient map jianbian yingshe",
        _ => string.Empty,
    };

    /// <summary>Segoe Fluent Icons glyph code for action rows in Shortcut Manager.</summary>
    public static string Glyph(this ShortcutAction action) => action switch
    {
        ShortcutAction.ToolBrush => "\uEE56",
        ShortcutAction.ToolSmudge => "\uE7C9",
        ShortcutAction.ToolEraser => "\uE75C",
        ShortcutAction.ToolWillow or ShortcutAction.ToolWillowMode => "\uE70F",
        ShortcutAction.ToolBucket or ShortcutAction.ToolCycleFill => "\uE790",
        ShortcutAction.ToolGradient or ShortcutAction.PanelGradientMap => "\uE793",
        ShortcutAction.ToolPicker or ShortcutAction.EyedropperToggleSampleSource or ShortcutAction.GestureEyedropper => "\uEF3C",
        ShortcutAction.ToolLasso => "\uE762",
        ShortcutAction.ToolWand => "\uE734",
        ShortcutAction.ToolMove => "\uE7C2",
        ShortcutAction.ToolLiquify => "\uEB42",
        ShortcutAction.ToolTransform or ShortcutAction.TransformFlipH or ShortcutAction.TransformFlipV or ShortcutAction.TransformRotate90 => "\uE7A8",
        ShortcutAction.ToolHand or ShortcutAction.GesturePan => "\uE7C9",
        ShortcutAction.ToolZoom or ShortcutAction.ViewZoomIn or ShortcutAction.ViewZoomOut => "\uE71E",

        ShortcutAction.BrushSizeDecrease or ShortcutAction.BrushSizeIncrease or ShortcutAction.GestureResizeBrush => "\uE91F",
        ShortcutAction.BrushHardnessDecrease or ShortcutAction.BrushHardnessIncrease => "\uE793",
        ShortcutAction.ColorToggleTransparent or ShortcutAction.ColorToggleBackgroundTransparent => "\uE80A",
        ShortcutAction.ColorSwap => "\uE8AB",
        ShortcutAction.ColorResetDefault => "\uE777",
        ShortcutAction.EraserSyncToCurrentBrush => "\uE895",
        ShortcutAction.BrushTogglePigment => "\uE790",
        ShortcutAction.BrushTogglePressureSize => "\uE76D",
        ShortcutAction.BrushTogglePressureOpacity => "\uE793",
        ShortcutAction.BrushTogglePressureFlow => "\uEB42",
        ShortcutAction.SmudgeToggleAxisLock => "\uE72E",

        ShortcutAction.GestureRotate or ShortcutAction.GestureRotateAlt or ShortcutAction.ViewRotateLeft or ShortcutAction.ViewRotateRight => "\uE7AD",
        ShortcutAction.ViewFit => "\uE9A6",
        ShortcutAction.ViewActualPixels => "\uE71E",
        ShortcutAction.ViewFlipHorizontal or ShortcutAction.ViewFlipVertical => "\uE8AB",
        ShortcutAction.ViewResetOrientation => "\uE7A7",
        ShortcutAction.ViewToggleFullScreen => "\uE740",

        ShortcutAction.LayerNew => "\uE710",
        ShortcutAction.LayerNewGroup or ShortcutAction.LayerGroupActive => "\uE8F4",
        ShortcutAction.LayerToggleVisible => "\uE7B3",
        ShortcutAction.LayerDuplicate => "\uE8C8",
        ShortcutAction.LayerRename => "\uE8AC",
        ShortcutAction.LayerMoveUp => "\uE74A",
        ShortcutAction.LayerMoveDown => "\uE74B",
        ShortcutAction.LayerToggleClipping => "\uE751",
        ShortcutAction.LayerToggleAlphaLock => "\uE72E",
        ShortcutAction.LayerLoadAlpha => "\uE8B3",
        ShortcutAction.LayerMergeDown or ShortcutAction.LayerMergeGroup or ShortcutAction.LayerMergeVisible => "\uE81E",
        ShortcutAction.LayerDelete or ShortcutAction.EditClearPixels => "\uE74D",
        ShortcutAction.LayerMaskToggleSolo or ShortcutAction.LayerMaskToggleEnabled => "\uE8B0",

        ShortcutAction.SelectionDeselect => "\uE711",
        ShortcutAction.SelectionInvert => "\uE895",
        ShortcutAction.SelectionRefine => "\uE734",
        ShortcutAction.EditFillForeground or ShortcutAction.EditFillBackground => "\uE790",

        ShortcutAction.EditUndo => "\uE7A7",
        ShortcutAction.EditRedo => "\uE7A6",
        ShortcutAction.EditSearch => "\uE721",
        ShortcutAction.FileNew => "\uE8A5",
        ShortcutAction.FileOpen => "\uE8E5",
        ShortcutAction.FilePlaceImage => "\uEB9F",
        ShortcutAction.FileCanvasProperties => "\uE713",
        ShortcutAction.FileReturnGallery => "\uE80A",
        ShortcutAction.FileSave or ShortcutAction.FileSaveAs => "\uE74E",
        ShortcutAction.FileExport => "\uEDE1",

        ShortcutAction.PanelToggleInspector => "\uE8A0",
        ShortcutAction.PanelBrushLibrary => "\uE8F1",
        ShortcutAction.PanelBrushParams => "\uE9E9",
        ShortcutAction.PanelReference => "\uEB9F",

        _ => "\uE765",
    };

    public static InkTool? ToTool(this ShortcutAction action) => action switch
    {
        ShortcutAction.ToolBrush => InkTool.Brush,
        ShortcutAction.ToolSmudge => InkTool.Smudge,
        ShortcutAction.ToolEraser => InkTool.Eraser,
        ShortcutAction.ToolWillow => InkTool.Willow,
        ShortcutAction.ToolBucket => InkTool.Bucket,
        ShortcutAction.ToolGradient => InkTool.Gradient,
        ShortcutAction.ToolPicker => InkTool.Picker,
        ShortcutAction.ToolLasso => InkTool.Lasso,
        ShortcutAction.ToolWand => InkTool.Wand,
        ShortcutAction.ToolMove => InkTool.Move,
        ShortcutAction.ToolLiquify => InkTool.Liquify,
        ShortcutAction.ToolTransform => InkTool.Transform,
        ShortcutAction.ToolHand => InkTool.Hand,
        ShortcutAction.ToolZoom => InkTool.Zoom,
        _ => null,
    };

    public static ShortcutAction ActionForTool(InkTool tool) => tool switch
    {
        InkTool.Brush => ShortcutAction.ToolBrush,
        InkTool.Smudge => ShortcutAction.ToolSmudge,
        InkTool.Eraser => ShortcutAction.ToolEraser,
        InkTool.Willow => ShortcutAction.ToolWillow,
        InkTool.Bucket => ShortcutAction.ToolBucket,
        InkTool.Gradient => ShortcutAction.ToolGradient,
        InkTool.Picker => ShortcutAction.ToolPicker,
        InkTool.Lasso => ShortcutAction.ToolLasso,
        InkTool.Wand => ShortcutAction.ToolWand,
        InkTool.Move => ShortcutAction.ToolMove,
        InkTool.Liquify => ShortcutAction.ToolLiquify,
        InkTool.Transform => ShortcutAction.ToolTransform,
        InkTool.Hand => ShortcutAction.ToolHand,
        InkTool.Zoom => ShortcutAction.ToolZoom,
        _ => ShortcutAction.ToolBrush,
    };
}
