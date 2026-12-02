using System;
using System.Collections.Generic;
using System.Linq;
using InkStone.App.Controls;
using InkStone.App.Models;
using InkStone.App.Native;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;
using Windows.UI;

namespace InkStone.App.Views;

public sealed partial class LayersPanel : UserControl
{
    private const string LayerDragFormatKey = "InkStoneLayerId";

    private sealed record LayerRow(LayerItemViewModel Layer, Grid Element, Image? PaintImage, Image? MaskImage,
        Border PaintThumbnail, Border? MaskThumbnail);

    partial void BindNativePenRow(LayerRow row);

    private sealed class Thumbnail(Guid version, WriteableBitmap? bitmap)
    {
        public Guid Version { get; } = version;
        public WriteableBitmap? Bitmap { get; set; } = bitmap;
        public bool Pending { get; set; } = true;
        public bool Failed { get; set; }
    }

    private readonly Dictionary<Guid, LayerRow> _rows = [];
    private readonly Dictionary<(Guid Id, bool IsMask), Thumbnail> _thumbnails = [];
    private StudioViewModel? _viewModel;
    private (Guid? ProjectId, string? FilePath, uint Width, uint Height) _thumbnailDocument;
    private LayerItemViewModel? _lastActiveLayer;
    private bool _syncQueued;
    private bool _layersDirty;
    private bool _rowThemeChanged;
    private bool _renderingThumbnails;
    private bool _syncing;
    private bool _draggingOpacity;
    private Guid? _blendPreviewLayerId;

    public LayersPanel()
    {
        InitializeComponent();
        // WinUI 3 Slider marks pointer events handled internally; subscribe with handledEventsToo: true
        // so dragging opacity collapses into a single undo entry while keyboard nudges still record undo.
        LayerOpacitySlider.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(OnOpacitySliderPointerPressed), handledEventsToo: true);
        LayerOpacitySlider.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(OnOpacitySliderPointerReleased), handledEventsToo: true);
        LayerOpacitySlider.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler(OnOpacitySliderCaptureLost), handledEventsToo: true);
        ActualThemeChanged += (_, _) =>
        {
            _rowThemeChanged = true;
            QueueSync();
        };
        EffectiveViewportChanged += (_, _) => RenderPendingThumbnails();
        PopulateBlendCombo();
    }

    public StudioViewModel? ViewModel
    {
        get => _viewModel;
        set
        {
            if (ReferenceEquals(_viewModel, value)) return;
            if (_viewModel != null)
            {
                _viewModel.StateSynced -= OnViewModelStateSynced;
                _viewModel.LayerThumbnailsInvalidated -= OnLayerThumbnailsInvalidated;
            }
            _viewModel = value;
            _lastActiveLayer = null;
            _rows.Clear();
            _thumbnails.Clear();
            LayersHost.Children.Clear();
            if (_viewModel != null && IsLoaded)
            {
                _viewModel.StateSynced += OnViewModelStateSynced;
                _viewModel.LayerThumbnailsInvalidated += OnLayerThumbnailsInvalidated;
                _layersDirty = true;
                SyncFromViewModel();
            }
        }
    }

    private void PopulateBlendCombo()
    {
        BlendCombo.Items.Clear();
        for (int i = 0; i <= (int)InkBlendMode.Add; i++)
        {
            var mode = (InkBlendMode)i;
            var item = new ComboBoxItem
            {
                Content = mode.Title(),
                Tag = i,
            };
            int captured = i;
            item.PointerEntered += (_, _) =>
            {
                if (_viewModel != null && _blendPreviewLayerId is { } id)
                {
                    _viewModel.PreviewLayerBlend(id, captured);
                }
            };
            item.PointerExited += (_, _) =>
            {
                if (_viewModel != null && _blendPreviewLayerId is { } id)
                {
                    _viewModel.PreviewLayerBlend(id, -1);
                }
            };
            BlendCombo.Items.Add(item);
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_viewModel != null)
        {
            _viewModel.StateSynced -= OnViewModelStateSynced;
            _viewModel.StateSynced += OnViewModelStateSynced;
            _viewModel.LayerThumbnailsInvalidated -= OnLayerThumbnailsInvalidated;
            _viewModel.LayerThumbnailsInvalidated += OnLayerThumbnailsInvalidated;
        }
        _layersDirty = true;
        SyncFromViewModel();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        FinishOpacityDrag();
        if (_viewModel != null)
        {
            _viewModel.StateSynced -= OnViewModelStateSynced;
            _viewModel.LayerThumbnailsInvalidated -= OnLayerThumbnailsInvalidated;
        }
    }

    private void OnViewModelStateSynced() => QueueSync();

    private void OnLayerThumbnailsInvalidated()
    {
        _layersDirty = true;
        QueueSync();
    }

    private void QueueSync()
    {
        if (_syncQueued || !IsLoaded) return;
        _syncQueued = DispatcherQueue.TryEnqueue(() =>
        {
            _syncQueued = false;
            if (IsLoaded) SyncFromViewModel();
        });
    }

    private void SyncFromViewModel()
    {
        if (_viewModel == null) return;
        var active = _viewModel.ActiveLayer;
        if (active != null && !ReferenceEquals(active, _lastActiveLayer))
        {
            _syncing = true;
            BlendCombo.SelectedIndex = Math.Clamp((int)active.Blend, 0, BlendCombo.Items.Count - 1);
            int pct = (int)MathF.Round(active.Opacity * 100f);
            if (!_draggingOpacity)
            {
                LayerOpacitySlider.Value = pct;
            }
            OpacityPercentText.Text = $"{pct}%";

            ClipToggleButton.IsChecked = active.IsClipped;
            AlphaLockToggleButton.IsChecked = active.IsAlphaLocked;
            MaskToggleButton.IsChecked = active.IsEditingMask;
            MaskToggleButton.IsEnabled = !active.IsPaper;
            ClipToggleButton.IsEnabled = !active.IsPaper;
            AlphaLockToggleButton.IsEnabled = active.IsPaint;
            _syncing = false;
        }
        _lastActiveLayer = active;

        if (_layersDirty || _rowThemeChanged)
        {
            SyncLayerRows(_viewModel, _layersDirty);
            _layersDirty = false;
            _rowThemeChanged = false;
            RenderPendingThumbnails();
        }
    }

    private void SyncLayerRows(StudioViewModel viewModel, bool layersChanged)
    {
        var document = (viewModel.ActiveProjectId, viewModel.ActiveFilePath, viewModel.DocumentWidth, viewModel.DocumentHeight);
        if (_thumbnailDocument != document)
        {
            _thumbnailDocument = document;
            _thumbnails.Clear();
        }

        var visibleIds = viewModel.Layers.Select(layer => layer.Id).ToHashSet();
        foreach (Guid id in _rows.Keys.Where(id => !visibleIds.Contains(id)).ToArray())
        {
            LayersHost.Children.Remove(_rows[id].Element);
            _rows.Remove(id);
            _thumbnails.Remove((id, false));
            _thumbnails.Remove((id, true));
        }

        for (int index = 0; index < viewModel.Layers.Count; index++)
        {
            var layer = viewModel.Layers[index];
            _rows.TryGetValue(layer.Id, out LayerRow? row);
            if (row == null || _rowThemeChanged || !MatchesRow(row.Layer, layer))
            {
                if (row != null) LayersHost.Children.Remove(row.Element);
                row = CreateLayerRow(layer);
                _rows[layer.Id] = row;
            }
            if (index == LayersHost.Children.Count || !ReferenceEquals(LayersHost.Children[index], row.Element))
            {
                LayersHost.Children.Remove(row.Element);
                LayersHost.Children.Insert(index, row.Element);
            }

            SyncThumbnail(layer, false, row.PaintImage, layersChanged);
            SyncThumbnail(layer, true, row.MaskImage, layersChanged);
        }
    }

    private static bool MatchesRow(LayerItemViewModel current, LayerItemViewModel next) =>
        current.ParentId == next.ParentId && current.Kind == next.Kind && current.Depth == next.Depth &&
        current.Name == next.Name && current.Blend == next.Blend && current.Opacity == next.Opacity &&
        current.IsVisible == next.IsVisible && current.IsAlphaLocked == next.IsAlphaLocked &&
        current.IsClipped == next.IsClipped && current.HasMask == next.HasMask &&
        current.IsMaskEnabled == next.IsMaskEnabled && current.MaskBackground == next.MaskBackground &&
        current.IsActive == next.IsActive && current.IsEditingMask == next.IsEditingMask && current.IsFolded == next.IsFolded;

    private LayerRow CreateLayerRow(LayerItemViewModel layer)
    {
        Image? paintImage = null;
        Image? maskImage = null;
        Border? maskBorder = null;
        var rowGrid = new Grid
        {
            Height = 40,
            Padding = new Thickness(4 + layer.IndentWidth, 2, 6, 2),
            CornerRadius = new CornerRadius(7),
            Background = layer.IsActive
                ? PanelThemeHelper.GetBrush(this, "LayerSelectedBrush")
                : PanelThemeHelper.GetBrush(this, "SubtleFillColorTransparentBrush"),
            BorderThickness = new Thickness(layer.IsActive ? 1 : 0),
            BorderBrush = layer.IsActive
                ? PanelThemeHelper.GetBrush(this, "AccentFillColorDefaultBrush")
                : null,
            ColumnSpacing = 6,
            CanDrag = true,
            AllowDrop = true,
        };

        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(26) }); // Eye
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });    // Fold chevron
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) }); // Layer thumb / folder
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });    // Optional mask thumb
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); // Text
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });    // Badges

        // Visibility Toggle
        var eyeBtn = new Button
        {
            Width = 24,
            Height = 24,
            Padding = new Thickness(0),
            Style = (Style)Application.Current.Resources["SubtleButtonStyle"],
            Content = new FontIcon
            {
                Glyph = layer.IsVisible ? "\uE7B3" : "\uED1A",
                FontFamily = (FontFamily)Application.Current.Resources["SymbolThemeFontFamily"],
                FontSize = 12,
                Opacity = layer.IsVisible ? 0.9 : 0.4,
            },
        };
        AutomationProperties.SetName(eyeBtn, $"{layer.Name} 可见性");
        ToolTipService.SetToolTip(eyeBtn, layer.IsVisible ? "隐藏图层" : "显示图层");
        eyeBtn.Click += (_, _) => _viewModel?.SetLayerVisible(layer.Id, !layer.IsVisible);
        Grid.SetColumn(eyeBtn, 0);
        rowGrid.Children.Add(eyeBtn);

        // Group Fold Chevron
        if (layer.IsGroup)
        {
            var foldBtn = new Button
            {
                Width = 20,
                Height = 24,
                Padding = new Thickness(0),
                Style = (Style)Application.Current.Resources["SubtleButtonStyle"],
                Content = new FontIcon
                {
                    Glyph = layer.IsFolded ? "\uE76C" : "\uE70D",
                    FontFamily = (FontFamily)Application.Current.Resources["SymbolThemeFontFamily"],
                    FontSize = 10,
                },
            };
            AutomationProperties.SetName(foldBtn, layer.IsFolded ? $"展开 {layer.Name}" : $"折叠 {layer.Name}");
            foldBtn.Click += (_, _) => _viewModel?.ToggleFoldGroup(layer.Id);
            Grid.SetColumn(foldBtn, 1);
            rowGrid.Children.Add(foldBtn);
        }

        // Layer Thumbnail or Group Folder Icon
        Border thumbHost = new()
        {
            Width = 34,
            Height = 30,
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(layer.IsActive && !layer.IsEditingMask ? 2 : 1),
            BorderBrush = layer.IsActive && !layer.IsEditingMask
                ? PanelThemeHelper.GetBrush(this, "AccentFillColorDefaultBrush")
                : PanelThemeHelper.GetBrush(this, "ControlStrokeColorDefaultBrush"),
            Background = layer.IsGroup
                ? PanelThemeHelper.GetBrush(this, "CardBackgroundFillColorSecondaryBrush")
                : PanelThemeHelper.GetBrush(this, "CardSurfaceBrush"),
        };

        if (layer.IsGroup)
        {
            thumbHost.Child = new FontIcon
            {
                Glyph = "\uE8B7",
                FontFamily = (FontFamily)Application.Current.Resources["SymbolThemeFontFamily"],
                FontSize = 15,
                Foreground = PanelThemeHelper.GetBrush(this, "AccentTextFillColorPrimaryBrush"),
            };
        }
        else
        {
            paintImage = new Image
            {
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            thumbHost.Child = paintImage;

            thumbHost.PointerPressed += (_, args) =>
            {
                if (SelectLayerThumbnail(layer.Id)) args.Handled = true;
            };
        }
        Grid.SetColumn(thumbHost, 2);
        rowGrid.Children.Add(thumbHost);

        // Optional Layer Mask Thumbnail
        if (layer.HasMask)
        {
            var maskGrid = new Grid();
            maskImage = new Image { Stretch = Stretch.Uniform };
            maskGrid.Children.Add(maskImage);

            if (!layer.IsMaskEnabled)
            {
                maskGrid.Children.Add(new Line
                {
                    X1 = 0, Y1 = 28, X2 = 32, Y2 = 0,
                    Stroke = new SolidColorBrush(Color.FromArgb(255, 220, 50, 50)),
                    StrokeThickness = 2,
                });
            }

            maskBorder = new Border
            {
                Width = 34,
                Height = 30,
                CornerRadius = new CornerRadius(4),
                BorderThickness = new Thickness(layer.IsActive && layer.IsEditingMask ? 2 : 1),
                BorderBrush = layer.IsActive && layer.IsEditingMask
                    ? PanelThemeHelper.GetBrush(this, "AccentFillColorDefaultBrush")
                    : PanelThemeHelper.GetBrush(this, "ControlStrokeColorDefaultBrush"),
                Background = new SolidColorBrush(Color.FromArgb(255, layer.MaskBackground, layer.MaskBackground, layer.MaskBackground)),
                Child = maskGrid,
            };
            ToolTipService.SetToolTip(maskBorder, "点击编辑蒙版 · Alt+点击单独预览 · Shift+点击停用 · Ctrl+点击载入选区");
            AutomationProperties.SetName(maskBorder, $"{layer.Name} 图层蒙版缩略图");

            maskBorder.PointerPressed += (_, args) =>
            {
                if (_viewModel == null) return;
                SelectMaskThumbnail(layer.Id);
                args.Handled = true;
            };

            maskBorder.ContextFlyout = BuildMaskContextMenu(layer);
            Grid.SetColumn(maskBorder, 3);
            rowGrid.Children.Add(maskBorder);
        }

        // Layer Name + Subtitle
        var textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        textStack.Children.Add(new TextBlock
        {
            Text = layer.Name,
            FontSize = 12,
            FontWeight = layer.IsActive ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
            Opacity = layer.IsVisible ? 1.0 : 0.52,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        if (!string.IsNullOrEmpty(layer.Subtitle))
        {
            textStack.Children.Add(new TextBlock
            {
                Text = layer.Subtitle,
                FontSize = 10.5,
                Foreground = PanelThemeHelper.GetBrush(this, "InspectorSecondaryTextBrush"),
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
        }
        Grid.SetColumn(textStack, 4);
        rowGrid.Children.Add(textStack);

        // Status Badges (Clipped / AlphaLock / Paper)
        var badges = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        if (layer.IsClipped)
        {
            badges.Children.Add(new FontIcon
            {
                Glyph = "\uE751",
                FontFamily = (FontFamily)Application.Current.Resources["SymbolThemeFontFamily"],
                FontSize = 11,
                Foreground = PanelThemeHelper.GetBrush(this, "AccentTextFillColorPrimaryBrush"),
            });
        }
        if (layer.IsAlphaLocked || layer.IsPaper)
        {
            badges.Children.Add(new FontIcon
            {
                Glyph = "\uE72E",
                FontFamily = (FontFamily)Application.Current.Resources["SymbolThemeFontFamily"],
                FontSize = 11,
                Foreground = PanelThemeHelper.GetBrush(this, "InspectorSecondaryTextBrush"),
            });
        }
        Grid.SetColumn(badges, 5);
        rowGrid.Children.Add(badges);

        // Row interaction: select, double-tap rename, context menu, drag reorder
        rowGrid.PointerPressed += (_, args) =>
        {
            if (_viewModel == null) return;
            var props = args.GetCurrentPoint(rowGrid).Properties;
            if (props.IsRightButtonPressed)
            {
                _viewModel.SetActiveLayer(layer.Id, editMask: false);
            }
            else if (props.IsLeftButtonPressed)
            {
                _viewModel.SetActiveLayer(layer.Id, editMask: false);
            }
        };
        rowGrid.DoubleTapped += (_, _) => PromptRenameLayer(layer);
        rowGrid.ContextFlyout = BuildLayerContextMenu(layer);

        rowGrid.DragStarting += (_, args) =>
        {
            args.Data.SetText(layer.Id.ToString());
            args.Data.Properties[LayerDragFormatKey] = layer.Id;
            args.AllowedOperations = DataPackageOperation.Move;
        };

        rowGrid.DragOver += (_, args) =>
        {
            if (!TryGetDraggedLayerId(args.DataView, out Guid fromId) || fromId == layer.Id || IsDescendant(fromId, layer.Id))
            {
                args.AcceptedOperation = DataPackageOperation.None;
                return;
            }
            args.AcceptedOperation = DataPackageOperation.Move;
        };

        rowGrid.Drop += (_, args) =>
        {
            if (TryGetDraggedLayerId(args.DataView, out Guid fromId))
                DropLayer(fromId, layer, args.GetPosition(rowGrid).Y, rowGrid.ActualHeight);
        };

        AutomationProperties.SetName(rowGrid, layer.HasMask ? $"{layer.Name}，有图层蒙版" : layer.Name);
        var row = new LayerRow(layer, rowGrid, paintImage, maskImage, thumbHost, maskBorder);
        BindNativePenRow(row);
        return row;
    }

    private void DropLayer(Guid fromId, LayerItemViewModel layer, double y, double rowHeight)
    {
        if (_viewModel == null || fromId == layer.Id || IsDescendant(fromId, layer.Id)) return;
        if (layer.IsGroup && y > 8 && y < rowHeight - 8)
        {
            int childCount = _viewModel.Layers.Count(l => l.ParentId == layer.Id);
            if (layer.IsFolded) _viewModel.ToggleFoldGroup(layer.Id);
            _viewModel.MoveLayer(fromId, layer.Id, (uint)childCount);
        }
        else
        {
            var siblings = _viewModel.Layers.Where(l => l.ParentId == layer.ParentId).ToList();
            int uiIdx = siblings.FindIndex(l => l.Id == layer.Id);
            if (uiIdx >= 0)
            {
                int nativeIdx = (siblings.Count - 1) - uiIdx;
                bool dropAbove = y < rowHeight * 0.5;
                int targetNativeIdx = Math.Max(0, nativeIdx + (dropAbove ? 1 : 0));
                _viewModel.MoveLayer(fromId, layer.ParentId, (uint)targetNativeIdx);
            }
        }
    }

    private static bool TryGetDraggedLayerId(DataPackageView data, out Guid id)
    {
        if (data.Properties.TryGetValue(LayerDragFormatKey, out object? raw) && raw is Guid g)
        {
            id = g;
            return true;
        }
        id = Guid.Empty;
        return false;
    }

    private bool IsDescendant(Guid ancestorId, Guid candidateId)
    {
        if (_viewModel == null) return false;
        Guid cur = candidateId;
        int guard = 0;
        while (cur != Guid.Empty && guard++ < 64)
        {
            if (cur == ancestorId) return true;
            var node = _viewModel.Layers.FirstOrDefault(l => l.Id == cur);
            if (node == null) break;
            cur = node.ParentId;
        }
        return false;
    }

    private void SyncThumbnail(LayerItemViewModel layer, bool isMask, Image? image, bool layersChanged)
    {
        var key = (layer.Id, isMask);
        if (image == null)
        {
            _thumbnails.Remove(key);
            return;
        }

        _thumbnails.TryGetValue(key, out var thumbnail);
        if (thumbnail == null || thumbnail.Version != layer.ContentVersion ||
            (layersChanged && (layer.ContentVersion == Guid.Empty || thumbnail.Failed)))
        {
            thumbnail = new Thumbnail(layer.ContentVersion, thumbnail?.Bitmap);
            _thumbnails[key] = thumbnail;
        }
        if (!ReferenceEquals(image.Source, thumbnail.Bitmap)) image.Source = thumbnail.Bitmap;
    }

    private async void RenderPendingThumbnails()
    {
        if (_renderingThumbnails || !IsLoaded) return;
        _renderingThumbnails = true;
        try
        {
            while (IsLoaded && _viewModel is { } viewModel && IsPanelVisible())
            {
                var (key, request) = _thumbnails.FirstOrDefault(entry => entry.Value.Pending);
                if (request == null) break;

                request.Pending = false;
                var rendered = await viewModel.RenderLayerThumbnailAsync(key.Id, key.IsMask, 64);
                if (!ReferenceEquals(_viewModel, viewModel) ||
                    !_thumbnails.TryGetValue(key, out var current) || !ReferenceEquals(current, request))
                {
                    continue;
                }
                if (!IsLoaded || _layersDirty)
                {
                    request.Pending = true;
                    break;
                }
                if (rendered == null)
                {
                    request.Failed = true;
                    continue;
                }

                request.Bitmap = ImageBufferHelper.CreateWriteableBitmapFromBgra(rendered.BgraPixels, rendered.Width, rendered.Height);
                if (_rows.TryGetValue(key.Id, out var row))
                {
                    Image? image = key.IsMask ? row.MaskImage : row.PaintImage;
                    if (image != null) image.Source = request.Bitmap;
                }
            }
        }
        finally
        {
            _renderingThumbnails = false;
        }
    }

    private bool IsPanelVisible()
    {
        for (DependencyObject? element = this; element != null; element = VisualTreeHelper.GetParent(element))
        {
            if (element is UIElement { Visibility: Visibility.Collapsed }) return false;
        }
        return true;
    }

    private MenuFlyout BuildLayerContextMenu(LayerItemViewModel layer)
    {
        var menu = new MenuFlyout();
        var rename = new MenuFlyoutItem { Text = "重命名…" };
        rename.Click += (_, _) => PromptRenameLayer(layer);
        menu.Items.Add(rename);

        var dup = new MenuFlyoutItem { Text = "复制图层" };
        dup.Click += (_, _) => { _viewModel?.SetActiveLayer(layer.Id); _viewModel?.DuplicateActiveLayer(); };
        menu.Items.Add(dup);

        if (layer.IsGroup)
        {
            var mg = new MenuFlyoutItem { Text = "合并图层组" };
            mg.Click += (_, _) => { _viewModel?.SetActiveLayer(layer.Id); _viewModel?.MergeGroup(); };
            menu.Items.Add(mg);
        }
        else if (layer.IsPaint)
        {
            var md = new MenuFlyoutItem { Text = "向下合并" };
            md.Click += (_, _) => { _viewModel?.SetActiveLayer(layer.Id); _viewModel?.MergeDown(); };
            menu.Items.Add(md);
        }

        menu.Items.Add(new MenuFlyoutSeparator());
        var del = new MenuFlyoutItem { Text = "删除图层" };
        del.Click += (_, _) => { _viewModel?.SetActiveLayer(layer.Id); _viewModel?.RemoveActiveLayer(); };
        menu.Items.Add(del);
        return menu;
    }

    private MenuFlyout BuildMaskContextMenu(LayerItemViewModel layer)
    {
        var menu = new MenuFlyout();
        var solo = new MenuFlyoutItem { Text = "单独预览蒙版 (Alt+点击)" };
        solo.Click += (_, _) => { _viewModel?.SetActiveLayer(layer.Id, true); _viewModel?.ToggleMaskSoloPreview(); };
        var toggle = new MenuFlyoutItem { Text = layer.IsMaskEnabled ? "停用蒙版 (Shift+点击)" : "启用蒙版 (Shift+点击)" };
        toggle.Click += (_, _) => _viewModel?.ToggleLayerMaskEnabled(layer.Id);
        var invert = new MenuFlyoutItem { Text = "反相蒙版" };
        invert.Click += (_, _) => { _viewModel?.SetActiveLayer(layer.Id, true); _viewModel?.InvertLayerMask(); };
        var apply = new MenuFlyoutItem { Text = "应用图层蒙版" };
        apply.Click += (_, _) => { _viewModel?.SetActiveLayer(layer.Id, true); _viewModel?.RemoveLayerMask(applyToLayer: true); };
        var remove = new MenuFlyoutItem { Text = "移除图层蒙版" };
        remove.Click += (_, _) => { _viewModel?.SetActiveLayer(layer.Id, true); _viewModel?.RemoveLayerMask(applyToLayer: false); };

        menu.Items.Add(solo);
        menu.Items.Add(toggle);
        menu.Items.Add(invert);
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(apply);
        menu.Items.Add(remove);
        return menu;
    }

    private async void PromptRenameLayer(LayerItemViewModel layer)
    {
        if (_viewModel == null || XamlRoot == null) return;
        var box = new TextBox
        {
            Text = layer.Name,
            SelectionStart = 0,
            SelectionLength = layer.Name.Length,
        };
        AutomationProperties.SetName(box, "图层名称");

        var dlg = new ContentDialog
        {
            Title = "重命名图层",
            Content = box,
            PrimaryButtonText = "确定",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot,
        };
        if (await dlg.ShowAsync() == ContentDialogResult.Primary && !string.IsNullOrWhiteSpace(box.Text))
        {
            _viewModel.RenameLayer(layer.Id, box.Text);
        }
    }

    private static bool IsKeyDown(VirtualKey key) =>
        InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

    private void OnBlendDropDownOpened(object sender, object e)
    {
        _blendPreviewLayerId = _viewModel?.ActiveLayerId;
    }

    private void OnBlendDropDownClosed(object sender, object e)
    {
        if (_viewModel != null && _blendPreviewLayerId is { } id)
        {
            _viewModel.PreviewLayerBlend(id, -1);
        }
        _blendPreviewLayerId = null;
    }

    private void OnBlendSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || _viewModel == null || BlendCombo.SelectedIndex < 0) return;
        Guid id = _blendPreviewLayerId ?? _viewModel.ActiveLayerId;
        if (id == Guid.Empty) return;
        _viewModel.PreviewLayerBlend(id, -1);
        _viewModel.SetLayerBlend(id, (InkBlendMode)BlendCombo.SelectedIndex);
    }

    private bool SelectLayerThumbnail(Guid layerId)
    {
        if (_viewModel == null) return false;
        if (IsKeyDown(VirtualKey.Control))
        {
            _viewModel.SelectLayerAlpha(layerId, IsKeyDown(VirtualKey.Shift) ? InkMaskOp.Add : InkMaskOp.Replace);
            return true;
        }
        _viewModel.SetActiveLayer(layerId, editMask: false);
        return false;
    }

    private void SelectMaskThumbnail(Guid layerId)
    {
        if (_viewModel == null) return;
        bool ctrl = IsKeyDown(VirtualKey.Control);
        bool alt = IsKeyDown(VirtualKey.Menu);
        bool shift = IsKeyDown(VirtualKey.Shift);
        if (ctrl)
        {
            var op = (shift && alt) ? InkMaskOp.Intersect
                : alt ? InkMaskOp.Subtract
                : shift ? InkMaskOp.Add
                : InkMaskOp.Replace;
            _viewModel.SelectLayerMask(layerId, op);
        }
        else
        {
            _viewModel.SetActiveLayer(layerId, editMask: true);
            if (alt) _viewModel.ToggleMaskSoloPreview();
            else if (shift) _viewModel.ToggleLayerMaskEnabled(layerId);
        }
    }

    private void OnOpacitySliderPointerPressed(object sender, PointerRoutedEventArgs e) => BeginOpacityDrag();

    private void BeginOpacityDrag()
    {
        if (_draggingOpacity || _viewModel == null || _viewModel.ActiveLayerId == Guid.Empty) return;
        _draggingOpacity = true;
        _viewModel.BeginLayerOpacityDrag(_viewModel.ActiveLayerId);
    }

    private void OnOpacitySliderChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_syncing || _viewModel == null || _viewModel.ActiveLayerId == Guid.Empty) return;
        OpacityPercentText.Text = $"{(int)Math.Round(e.NewValue)}%";
        float val = (float)(e.NewValue / 100.0);
        if (_draggingOpacity)
        {
            _viewModel.SetLayerOpacity(_viewModel.ActiveLayerId, val, recordUndo: false);
        }
        else
        {
            _viewModel.SetLayerOpacity(_viewModel.ActiveLayerId, val, recordUndo: true);
        }
    }

    private void OnOpacitySliderPointerReleased(object sender, PointerRoutedEventArgs e) => FinishOpacityDrag();
    private void OnOpacitySliderCaptureLost(object sender, PointerRoutedEventArgs e) => FinishOpacityDrag();

    private void FinishOpacityDrag()
    {
        if (!_draggingOpacity) return;
        _draggingOpacity = false;
        _viewModel?.EndLayerOpacityDrag(commit: true);
    }

    private void OnLayerActionsFlyoutOpening(object sender, object e)
    {
        if (_viewModel == null) return;
        var active = _viewModel.ActiveLayer;
        bool hasMask = active?.HasMask == true;
        bool hasSel = _viewModel.HasSelection;

        MenuGroupActiveItem.IsEnabled = active != null && !active.IsPaper;
        MenuMergeGroupItem.IsEnabled = active?.IsGroup == true;
        MenuClipItem.IsEnabled = active != null && !active.IsPaper;
        MenuAlphaLockItem.IsEnabled = active?.IsPaint == true;

        MenuMaskRevealSel.IsEnabled = !hasMask && hasSel;
        MenuMaskHideSel.IsEnabled = !hasMask && hasSel;
        MenuMaskSolo.IsEnabled = hasMask;
        MenuMaskEnable.IsEnabled = hasMask;
        MenuMaskInvert.IsEnabled = hasMask;
        MenuMaskApply.IsEnabled = hasMask;
        MenuMaskRemove.IsEnabled = hasMask;
    }

    private void OnAddPaintClick(object sender, RoutedEventArgs e) => _viewModel?.AddPaintLayer();
    private void OnAddGroupClick(object sender, RoutedEventArgs e) => _viewModel?.AddGroupLayer();
    private void OnGroupActiveClick(object sender, RoutedEventArgs e) => _viewModel?.GroupActiveLayer();
    private void OnDuplicateClick(object sender, RoutedEventArgs e) => _viewModel?.DuplicateActiveLayer();
    private void OnDeleteClick(object sender, RoutedEventArgs e) => _viewModel?.RemoveActiveLayer();
    private void OnClipClick(object sender, RoutedEventArgs e) => _viewModel?.ToggleActiveClip();
    private void OnAlphaLockClick(object sender, RoutedEventArgs e) => _viewModel?.ToggleActiveAlphaLock();
    private void OnMergeDownClick(object sender, RoutedEventArgs e) => _viewModel?.MergeDown();
    private void OnMergeGroupClick(object sender, RoutedEventArgs e) => _viewModel?.MergeGroup();
    private void OnMergeVisibleClick(object sender, RoutedEventArgs e) => _viewModel?.MergeVisible();

    private void OnRenameActiveClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel?.ActiveLayer is { } active) PromptRenameLayer(active);
    }

    private void OnQuickMaskClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel?.ActiveLayer is not { } active || active.IsPaper) return;
        if (active.HasMask)
        {
            _viewModel.SetActiveLayer(active.Id, editMask: !active.IsEditingMask);
        }
        else
        {
            _viewModel.CreateLayerMask(_viewModel.HasSelection ? InkLayerMaskSource.RevealSelection : InkLayerMaskSource.White);
        }
    }

    private void OnCreateMaskWhiteClick(object sender, RoutedEventArgs e) => _viewModel?.CreateLayerMask(InkLayerMaskSource.White);
    private void OnCreateMaskBlackClick(object sender, RoutedEventArgs e) => _viewModel?.CreateLayerMask(InkLayerMaskSource.Black);
    private void OnCreateMaskRevealClick(object sender, RoutedEventArgs e) => _viewModel?.CreateLayerMask(InkLayerMaskSource.RevealSelection);
    private void OnCreateMaskHideClick(object sender, RoutedEventArgs e) => _viewModel?.CreateLayerMask(InkLayerMaskSource.HideSelection);
    private void OnToggleMaskSoloClick(object sender, RoutedEventArgs e) => _viewModel?.ToggleMaskSoloPreview();
    private void OnToggleMaskEnabledClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel != null && _viewModel.ActiveLayerId != Guid.Empty)
            _viewModel.ToggleLayerMaskEnabled(_viewModel.ActiveLayerId);
    }
    private void OnInvertMaskClick(object sender, RoutedEventArgs e) => _viewModel?.InvertLayerMask();
    private void OnApplyMaskClick(object sender, RoutedEventArgs e) => _viewModel?.RemoveLayerMask(applyToLayer: true);
    private void OnRemoveMaskClick(object sender, RoutedEventArgs e) => _viewModel?.RemoveLayerMask(applyToLayer: false);
}
