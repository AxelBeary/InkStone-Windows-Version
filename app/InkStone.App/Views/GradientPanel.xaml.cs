using System;
using System.Globalization;
using InkStone.App.Controls;
using InkStone.App.Models;
using InkStone.App.Native;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;
using Windows.UI;

namespace InkStone.App.Views;

public sealed partial class GradientPanel : UserControl
{
    private StudioViewModel? _viewModel;
    private readonly WindowThemeChangeListener _themeListener = new();
    private bool _syncing;

    public GradientPanel()
    {
        InitializeComponent();
        ActualThemeChanged += (_, _) => SyncFromViewModel();
        RampEditor.SelectedStopChanged += idx =>
        {
            if (_viewModel == null) return;
            _viewModel.SelectedGradientStopIndex = idx;
            SyncFromViewModel();
        };
        RampEditor.StopPositionChanged += (idx, pos) =>
        {
            _viewModel?.UpdateGradientStop(idx, position: pos);
        };
        RampEditor.StopInsertRequested += _ =>
        {
            _viewModel?.AddGradientStop();
        };
        StopColorWheel.ColorChanged += (color, _) =>
        {
            if (_syncing || _viewModel == null) return;
            _viewModel.UpdateGradientStop(_viewModel.SelectedGradientStopIndex, color: color);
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
            if (_viewModel != null)
            {
                _viewModel.StateSynced += OnViewModelStateSynced;
                SyncFromViewModel();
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
        _themeListener.Attach(this, () => DispatcherQueue.TryEnqueue(SyncFromViewModel));
        SyncFromViewModel();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_viewModel != null)
        {
            _viewModel.StateSynced -= OnViewModelStateSynced;
        }
        _themeListener.Detach();
    }

    private void OnViewModelStateSynced() => DispatcherQueue.TryEnqueue(SyncFromViewModel);

    private void SyncFromViewModel()
    {
        if (_viewModel == null || _viewModel.GradientStops.Count == 0) return;
        _syncing = true;

        LinearModeToggle.IsChecked = _viewModel.GradientShape == InkGradientOp.Linear;
        RadialModeToggle.IsChecked = _viewModel.GradientShape == InkGradientOp.Radial;
        ReverseToggle.IsChecked = _viewModel.GradientReversed;

        int opPct = (int)MathF.Round(_viewModel.GradientOpacity * 100f);
        GradientOpacitySlider.Value = opPct;
        GradientOpacityText.Text = $"{opPct}%";

        int stopIdx = Math.Clamp(_viewModel.SelectedGradientStopIndex, 0, _viewModel.GradientStops.Count - 1);
        _viewModel.SelectedGradientStopIndex = stopIdx;

        RampEditor.UpdateRamp(_viewModel.GradientStops, _viewModel.GradientReversed, stopIdx);

        StopPickerCombo.Items.Clear();
        for (int i = 0; i < _viewModel.GradientStops.Count; i++)
        {
            var s = _viewModel.GradientStops[i];
            StopPickerCombo.Items.Add($"#{i + 1} · {(int)MathF.Round(s.Position * 100f)}%");
        }
        StopPickerCombo.SelectedIndex = stopIdx;

        var stop = _viewModel.GradientStops[stopIdx];
        bool interior = stopIdx > 0 && stopIdx < _viewModel.GradientStops.Count - 1;
        StopPositionSlider.IsEnabled = interior;
        RemoveStopButton.IsEnabled = interior;
        AddStopButton.IsEnabled = _viewModel.GradientStops.Count < 8;

        int posPct = (int)MathF.Round(stop.Position * 100f);
        StopPositionSlider.Value = posPct;
        StopPositionText.Text = $"{posPct}%";

        StopColorPreview.Background = new SolidColorBrush(stop.Color.ToWinUIColor());
        var hsv = ColorMathHelper.RgbToHsv(stop.Color);
        StopColorWheel.SetHsv(hsv.H, hsv.S, hsv.V);
        if (StopHexBox.FocusState == FocusState.Unfocused)
        {
            StopHexBox.Text = stop.Color.Hex;
        }
        int stopOp = (int)MathF.Round(stop.Opacity * 100f);
        StopOpacitySlider.Value = stopOp;
        StopOpacityValueText.Text = $"{stopOp}%";

        _syncing = false;
        RebuildPresetsGrid();
    }

    private void RebuildPresetsGrid()
    {
        if (_viewModel == null) return;
        PresetsGrid.Children.Clear();
        PresetsGrid.ColumnDefinitions.Clear();
        PresetsGrid.RowDefinitions.Clear();

        PresetsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        PresetsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        int rows = (_viewModel.GradientPresets.Count + 1) / 2;
        for (int r = 0; r < rows; r++)
        {
            PresetsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }

        for (int i = 0; i < _viewModel.GradientPresets.Count; i++)
        {
            var preset = _viewModel.GradientPresets[i];
            var stops = preset.BuildStops(
                _viewModel.ForegroundColor,
                _viewModel.BackgroundColor,
                _viewModel.IsTransparentForeground,
                _viewModel.IsTransparentBackground);

            var gradBrush = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0, 0.5),
                EndPoint = new Windows.Foundation.Point(1, 0.5),
            };
            bool hasTransparency = false;
            foreach (var st in stops)
            {
                if (st.Opacity < 0.999f) hasTransparency = true;
                var c = st.Color with { A = st.Opacity };
                gradBrush.GradientStops.Add(new GradientStop { Offset = st.Position, Color = c.ToWinUIColor() });
            }

            var barHost = new Grid { Height = 12 };
            if (hasTransparency)
            {
                barHost.Children.Add(new Border
                {
                    CornerRadius = new CornerRadius(3),
                    Background = CheckerboardBrushFactory.CreateBrush(this, 96, 12, cellDip: 4.0),
                });
            }
            barHost.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(3),
                Background = gradBrush,
                BorderBrush = PanelThemeHelper.GetBrush(this, "ControlStrokeColorDefaultBrush"),
                BorderThickness = new Thickness(1),
            });

            var content = new StackPanel
            {
                Spacing = 4,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Children =
                {
                    barHost,
                    new TextBlock
                    {
                        Text = preset.Title,
                        FontSize = 11.5,
                        HorizontalAlignment = HorizontalAlignment.Center,
                    },
                },
            };

            var btn = new ToggleButton
            {
                IsChecked = _viewModel.SelectedGradientPresetId == preset.Id,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(6, 6, 6, 5),
                Content = content,
            };
            AutomationProperties.SetName(btn, preset.Title + "渐变");
            string presetId = preset.Id;
            btn.Click += (_, _) => _viewModel.SelectGradientPreset(presetId);

            Grid.SetRow(btn, i / 2);
            Grid.SetColumn(btn, i % 2);
            PresetsGrid.Children.Add(btn);
        }
    }

    private void OnShapeClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel == null || sender is not ToggleButton btn || !int.TryParse(btn.Tag?.ToString(), out int idx)) return;
        _viewModel.GradientShape = (InkGradientOp)idx;
        SyncFromViewModel();
    }

    private void OnReverseClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel == null) return;
        _viewModel.GradientReversed = !_viewModel.GradientReversed;
        SyncFromViewModel();
    }

    private void OnGradientOpacityChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_syncing || _viewModel == null) return;
        _viewModel.GradientOpacity = (float)(e.NewValue / 100.0);
        GradientOpacityText.Text = $"{(int)Math.Round(e.NewValue)}%";
    }

    private void OnStopPickerChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || _viewModel == null || StopPickerCombo.SelectedIndex < 0) return;
        _viewModel.SelectedGradientStopIndex = StopPickerCombo.SelectedIndex;
        SyncFromViewModel();
    }

    private void OnStopPositionSliderChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_syncing || _viewModel == null) return;
        _viewModel.UpdateGradientStop(_viewModel.SelectedGradientStopIndex, position: (float)(e.NewValue / 100.0));
    }

    private void OnStopOpacityChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_syncing || _viewModel == null) return;
        StopOpacityValueText.Text = $"{(int)Math.Round(e.NewValue)}%";
        _viewModel.UpdateGradientStop(_viewModel.SelectedGradientStopIndex, opacity: (float)(e.NewValue / 100.0));
    }

    private void OnStopHexKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter) { CommitStopHex(); e.Handled = true; }
    }

    private void OnStopHexLostFocus(object sender, RoutedEventArgs e) => CommitStopHex();

    private void CommitStopHex()
    {
        if (_viewModel == null) return;
        if (RgbColor.TryParseHex(StopHexBox.Text, out var parsed))
        {
            _viewModel.UpdateGradientStop(_viewModel.SelectedGradientStopIndex, color: parsed);
        }
    }

    private void OnAddStopClick(object sender, RoutedEventArgs e) => _viewModel?.AddGradientStop();

    private void OnRemoveStopClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel != null)
        {
            _viewModel.RemoveGradientStop(_viewModel.SelectedGradientStopIndex);
        }
    }

    private void OnApplyMapClick(object sender, RoutedEventArgs e) => _viewModel?.ApplyGradientMap();
}
