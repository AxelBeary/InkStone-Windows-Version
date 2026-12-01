using System.ComponentModel;
using InkStone.App.Models;
using InkStone.App.Native;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace InkStone.App.Views;

public sealed partial class StrokeOptimizationPanel : UserControl
{
    private readonly StudioViewModel _viewModel;
    private bool _syncing;

    public StrokeOptimizationPanel(StudioViewModel viewModel)
    {
        _viewModel = viewModel;
        InitializeComponent();
        DataContext = viewModel;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _viewModel.PropertyChanged -= OnProfileChanged;
        _viewModel.PropertyChanged += OnProfileChanged;
        SyncFromProfile();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e) =>
        _viewModel.PropertyChanged -= OnProfileChanged;

    private void OnProfileChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(StudioViewModel.BrushProfile)
            or nameof(StudioViewModel.ActiveTool)
            or nameof(StudioViewModel.StrokeOptimizationHeaderTitle))
        {
            SyncFromProfile();
        }
    }

    private void SyncFromProfile()
    {
        _syncing = true;
        HeaderTitleText.Text = _viewModel.StrokeOptimizationHeaderTitle;
        var p = _viewModel.BrushProfile;
        SmoothingCheck.IsChecked = SmoothingSlider.IsEnabled = p.Smoothing > 0;
        if (SmoothingSlider.IsEnabled) SmoothingSlider.Value = p.Smoothing * 100.0;
        SmoothingValueText.Text = SmoothingSlider.IsEnabled ? $"{SmoothingSlider.Value:F0}%" : "关";

        PredictionCheck.IsChecked = PredictionSlider.IsEnabled = p.PredictionMs > 0;
        if (PredictionSlider.IsEnabled) PredictionSlider.Value = p.PredictionMs;
        PredictionValueText.Text = PredictionSlider.IsEnabled ? $"{p.PredictionMs} ms" : "关";

        _syncing = false;
    }

    private void MutateProfile(Func<InkBrushProfile, InkBrushProfile> edit)
    {
        if (IsLoaded && !_syncing) _viewModel.EditBrushProfile(edit);
    }

    private void OnSmoothingToggled(object sender, RoutedEventArgs e) =>
        MutateProfile(p => { p.Smoothing = SmoothingCheck.IsChecked == true ? (float)(SmoothingSlider.Value / 100.0) : 0f; return p; });

    private void OnPredictionToggled(object sender, RoutedEventArgs e) =>
        MutateProfile(p => { p.PredictionMs = PredictionCheck.IsChecked == true ? (byte)PredictionSlider.Value : (byte)0; return p; });

    private void OnPredictionChanged(object sender, RangeBaseValueChangedEventArgs e) =>
        MutateProfile(p => { p.PredictionMs = (byte)Math.Clamp(e.NewValue, 1, 24); return p; });

    private void OnSmoothingChanged(object sender, RangeBaseValueChangedEventArgs e) =>
        MutateProfile(p => { p.Smoothing = Math.Clamp((float)(e.NewValue / 100.0), 0f, 1f); return p; });
}
