using System;
using System.Collections.Generic;
using System.Linq;
using InkStone.App.Controls;
using InkStone.App.Models;
using InkStone.App.Native;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace InkStone.App.Views;

public sealed partial class BrushLibraryPanel : UserControl
{
    private static readonly InkBrushPresetGroup[] GroupOrder =
    [
        InkBrushPresetGroup.Painting,
        InkBrushPresetGroup.Sketching,
        InkBrushPresetGroup.Texture,
        InkBrushPresetGroup.Custom,
    ];

    private sealed record PresetRow(Button Button, TextBlock Title, FontIcon SelectionIcon);

    private readonly List<(BrushPresetModel Preset, string Title)> _catalog = [];
    private readonly Dictionary<string, PresetRow> _visibleRows = new(StringComparer.Ordinal);
    private StudioViewModel? _viewModel;
    private string? _selectedPresetId;
    private bool _syncQueued;
    private bool _searchExpanded;

    public BrushLibraryPanel()
    {
        InitializeComponent();
        ActualThemeChanged += (_, _) =>
        {
            if (IsLoaded) RebuildList();
        };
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
            }
            _viewModel = value;
            if (IsLoaded)
            {
                if (_viewModel != null) _viewModel.StateSynced += OnViewModelStateSynced;
                RebuildList();
            }
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_viewModel != null)
        {
            _viewModel.StateSynced -= OnViewModelStateSynced;
            _viewModel.StateSynced += OnViewModelStateSynced;
        }
        RebuildList();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_viewModel != null)
        {
            _viewModel.StateSynced -= OnViewModelStateSynced;
        }
    }

    private void OnViewModelStateSynced()
    {
        if (_syncQueued || !IsLoaded) return;
        _syncQueued = DispatcherQueue.TryEnqueue(() =>
        {
            _syncQueued = false;
            if (!IsLoaded || _viewModel == null) return;

            var presets = _viewModel.BrushPresets;
            if (_catalog.Count != presets.Count || _catalog.Where((item, index) =>
                !ReferenceEquals(item.Preset, presets[index]) || item.Title != presets[index].Title).Any())
            {
                RebuildList();
            }
            else if (_selectedPresetId != _viewModel.SelectedPresetId)
            {
                UpdateSelection();
            }
        });
    }

    private void UpdateSelection()
    {
        if (_viewModel == null) return;
        if (_selectedPresetId is { } previous && _visibleRows.TryGetValue(previous, out var oldRow))
        {
            SetRowSelected(oldRow, false);
        }
        _selectedPresetId = _viewModel.SelectedPresetId;
        if (_visibleRows.TryGetValue(_selectedPresetId, out var newRow))
        {
            SetRowSelected(newRow, true);
        }

        Visibility manageCustom = _viewModel.SelectedPreset is { IsFactory: false } ? Visibility.Visible : Visibility.Collapsed;
        MenuCustomSep.Visibility = manageCustom;
        MenuRenameItem.Visibility = manageCustom;
        MenuDeleteItem.Visibility = manageCustom;
    }

    private void SetRowSelected(PresetRow row, bool selected)
    {
        row.Button.Background = PanelThemeHelper.GetBrush(this, selected ? "LayerSelectedBrush" : "SubtleFillColorTransparentBrush");
        row.Title.FontWeight = selected ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
        row.SelectionIcon.Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
    }

    public void FocusSearch()
    {
        if (!_searchExpanded)
        {
            _searchExpanded = true;
            SearchOpenButton.Visibility = Visibility.Collapsed;
            SearchBox.Visibility = Visibility.Visible;
            SavePresetLabel.Visibility = Visibility.Collapsed;
        }
        SearchBox.Focus(FocusState.Programmatic);
        SearchBox.SelectAll();
    }

    private void DismissSearch(bool clear)
    {
        if (!_searchExpanded) return;
        _searchExpanded = false;
        SearchBox.Visibility = Visibility.Collapsed;
        SearchOpenButton.Visibility = Visibility.Visible;
        SavePresetLabel.Visibility = Visibility.Visible;
        if (clear && !string.IsNullOrEmpty(SearchBox.Text))
        {
            SearchBox.Text = string.Empty;
        }
    }

    private void RebuildList()
    {
        FoldersHost.Children.Clear();
        _catalog.Clear();
        _visibleRows.Clear();
        _selectedPresetId = null;
        if (_viewModel == null) return;

        string query = SearchBox.Text.Trim();
        bool filtering = !string.IsNullOrEmpty(query);
        var presets = _viewModel.BrushPresets;

        foreach (var preset in presets) _catalog.Add((preset, preset.Title));
        UpdateSelection();

        if (filtering)
        {
            var matches = presets
                .Where(p => p.Title.Contains(query, StringComparison.OrdinalIgnoreCase))
                .ToList();
            EmptySearchText.Visibility = matches.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            foreach (var preset in matches)
            {
                FoldersHost.Children.Add(CreatePresetRow(preset));
            }
            return;
        }

        EmptySearchText.Visibility = Visibility.Collapsed;

        foreach (var group in GroupOrder)
        {
            bool expanded = _viewModel.ExpandedBrushGroups.Contains(group);
            var groupPresets = presets.Where(p => p.Group == group).ToList();

            var folderBtn = new Button
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(6, 5, 6, 5),
                Style = (Style)Application.Current.Resources["SubtleButtonStyle"],
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 8,
                    Children =
                    {
                        new FontIcon
                        {
                            Glyph = expanded ? "\uE70D" : "\uE76C",
                            FontFamily = (FontFamily)Application.Current.Resources["SymbolThemeFontFamily"],
                            FontSize = 10,
                            Foreground = PanelThemeHelper.GetBrush(this, "InspectorSecondaryTextBrush"),
                        },
                        new FontIcon
                        {
                            Glyph = "\uE8B7",
                            FontFamily = (FontFamily)Application.Current.Resources["SymbolThemeFontFamily"],
                            FontSize = 13,
                            Foreground = PanelThemeHelper.GetBrush(this, "InspectorSecondaryTextBrush"),
                        },
                        new TextBlock
                        {
                            Text = group.Title(),
                            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                            FontSize = 12,
                        },
                    },
                },
            };
            AutomationProperties.SetName(folderBtn, $"{group.Title()}分组");
            var capturedGroup = group;
            folderBtn.Click += (_, _) =>
            {
                if (!_viewModel.ExpandedBrushGroups.Add(capturedGroup))
                {
                    _viewModel.ExpandedBrushGroups.Remove(capturedGroup);
                }
                RebuildList();
            };
            FoldersHost.Children.Add(folderBtn);

            if (expanded)
            {
                if (groupPresets.Count == 0)
                {
                    FoldersHost.Children.Add(new TextBlock
                    {
                        Text = "尚未保存笔刷",
                        Margin = new Thickness(28, 4, 8, 6),
                        FontSize = 12,
                        Foreground = PanelThemeHelper.GetBrush(this, "InspectorSecondaryTextBrush"),
                    });
                }
                else
                {
                    foreach (var preset in groupPresets)
                    {
                        FoldersHost.Children.Add(CreatePresetRow(preset));
                    }
                }
            }
        }
    }

    private Button CreatePresetRow(BrushPresetModel preset)
    {
        bool isSelected = _viewModel?.SelectedPresetId == preset.Id;

        var rowGrid = new Grid { ColumnSpacing = 6, Height = 32 };
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(122) });
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });

        var titleText = new TextBlock
        {
            Text = preset.Title,
            FontSize = 12,
            FontWeight = isSelected ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        Grid.SetColumn(titleText, 0);
        rowGrid.Children.Add(titleText);

        var preview = new BrushPreviewControl
        {
            ViewModel = _viewModel,
            Preset = preset,
            RenderWidth = 244,
            RenderHeight = 52,
            Height = 26,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(preview, 1);
        rowGrid.Children.Add(preview);

        var check = new FontIcon
        {
            Glyph = "\uE73E",
            FontFamily = (FontFamily)Application.Current.Resources["SymbolThemeFontFamily"],
            FontSize = 11,
            Foreground = PanelThemeHelper.GetBrush(this, "AccentTextFillColorPrimaryBrush"),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
            Visibility = isSelected ? Visibility.Visible : Visibility.Collapsed,
        };
        Grid.SetColumn(check, 2);
        rowGrid.Children.Add(check);

        var btn = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(12, 3, 8, 3),
            CornerRadius = new CornerRadius(7),
            BorderThickness = new Thickness(0),
            Background = isSelected
                ? PanelThemeHelper.GetBrush(this, "LayerSelectedBrush")
                : PanelThemeHelper.GetBrush(this, "SubtleFillColorTransparentBrush"),
            Content = rowGrid,
        };
        ToolTipService.SetToolTip(btn, $"{preset.Title} · {(int)MathF.Round(preset.Size)} px");
        AutomationProperties.SetName(btn, preset.Title);
        if (preset.IsFactory)
        {
            AutomationProperties.SetAutomationId(btn, $"BrushPreset_{preset.Id}");
        }

        btn.Click += (_, _) =>
        {
            _viewModel?.SelectBrushPreset(preset.Id);
            DismissSearch(clear: true);
        };

        if (!preset.IsFactory)
        {
            var menu = new MenuFlyout();
            var renameItem = new MenuFlyoutItem { Text = "重命名…" };
            renameItem.Click += (_, _) => PromptRenameBrush(preset);
            var delItem = new MenuFlyoutItem { Text = "删除笔刷…" };
            delItem.Click += (_, _) => PromptDeleteBrush(preset);
            menu.Items.Add(renameItem);
            menu.Items.Add(delItem);
            btn.ContextFlyout = menu;
        }

        _visibleRows[preset.Id] = new PresetRow(btn, titleText, check);
        return btn;
    }

    private async void OnSaveNewBrushClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel == null || XamlRoot == null) return;
        string defaultName = $"{_viewModel.SelectedPresetTitle} 副本";
        var box = new TextBox
        {
            Text = defaultName,
            SelectionStart = 0,
            SelectionLength = defaultName.Length,
        };
        AutomationProperties.SetName(box, "笔刷名称");

        var dlg = new ContentDialog
        {
            Title = "存为新笔刷",
            Content = box,
            PrimaryButtonText = "保存",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot,
        };
        if (await dlg.ShowAsync() == ContentDialogResult.Primary && !string.IsNullOrWhiteSpace(box.Text))
        {
            _viewModel.ExpandedBrushGroups.Add(InkBrushPresetGroup.Custom);
            string? id = _viewModel.SaveCurrentBrushAsCustom(box.Text);
            if (!string.IsNullOrEmpty(id))
            {
                _viewModel.SelectBrushPreset(id);
            }
            DismissSearch(clear: true);
        }
    }

    private async void PromptRenameBrush(BrushPresetModel preset)
    {
        if (_viewModel == null || XamlRoot == null) return;
        var box = new TextBox
        {
            Text = preset.Title,
            SelectionStart = 0,
            SelectionLength = preset.Title.Length,
        };
        AutomationProperties.SetName(box, "笔刷名称");

        var dlg = new ContentDialog
        {
            Title = "重命名笔刷",
            Content = box,
            PrimaryButtonText = "保存",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot,
        };
        if (await dlg.ShowAsync() == ContentDialogResult.Primary && !string.IsNullOrWhiteSpace(box.Text))
        {
            _viewModel.RenameCustomBrush(preset.Id, box.Text);
        }
    }

    private async void PromptDeleteBrush(BrushPresetModel preset)
    {
        if (_viewModel == null || XamlRoot == null) return;
        var dlg = new ContentDialog
        {
            Title = $"删除“{preset.Title}”？",
            Content = "此自定义笔刷将被永久移除。",
            PrimaryButtonText = "删除",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot,
        };
        if (await dlg.ShowAsync() == ContentDialogResult.Primary)
        {
            _viewModel.DeleteCustomBrush(preset.Id);
        }
    }

    private void OnResetPresetClick(object sender, RoutedEventArgs e) => _viewModel?.ResetCurrentBrushPreset();

    private void OnRenameCustomClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel?.SelectedPreset is { IsFactory: false } p) PromptRenameBrush(p);
    }

    private void OnDeleteCustomClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel?.SelectedPreset is { IsFactory: false } p) PromptDeleteBrush(p);
    }

    private void OnSearchOpenClick(object sender, RoutedEventArgs e) => FocusSearch();

    private void OnSearchTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_viewModel != null)
        {
            _viewModel.BrushSearchQuery = SearchBox.Text;
        }
        if (IsLoaded) RebuildList();
    }

    private void OnSearchBoxKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape)
        {
            DismissSearch(clear: true);
            SearchOpenButton.Focus(FocusState.Keyboard);
            e.Handled = true;
        }
    }

    private void OnSearchBoxLostFocus(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(SearchBox.Text))
        {
            DismissSearch(clear: true);
        }
    }
}
