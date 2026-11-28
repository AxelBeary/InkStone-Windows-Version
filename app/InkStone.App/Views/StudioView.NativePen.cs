using InkStone.App.Controls.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace InkStone.App.Views;

public sealed partial class StudioView
{
    private NativeUiPenSurface? _nativeUiPen;
    private NativeUiPenBindings? _nativeUiPenBindings;
    internal event Action<string>? NativeUiPenFailed;

    internal async Task SetPenCompatibilityAsync(bool enabled, Window owner, MenuBar menuBar)
    {
        if (!enabled) StopNativeUiPen();
        await Canvas.SetPenCompatibilityAsync(enabled, owner, BottomToolBar);
        if (!enabled || !Canvas.PenCompatibilityEnabled || _nativeUiPen != null) return;

        try
        {
            var bindings = new NativeUiPenBindings();
            bindings.RegisterDrag(InspectorSplitter, BeginNativeWidthDrag, _ => ResetInspectorWidth());
            bindings.RegisterDrag(InnerRowSplitter, BeginNativeRowDrag);
            _colorPanel?.BindNativePen(bindings);
            _brushStudioPanel?.BindNativePen(bindings);
            _gradientPanel?.BindNativePen(bindings);
            _layersPanel?.SetNativePenBindings(bindings);
            _nativeUiPenBindings = bindings;

            _nativeUiPen = new NativeUiPenSurface(owner, (FrameworkElement)owner.Content, bindings,
                ReportNativeUiPenFailure, visibilityGate: this, menuBar: menuBar,
                passThrough: Canvas, passThroughHole: BottomToolBar);
            foreach (var floating in _floatingWindows.Values)
                floating.SetNativeUiPen(bindings, ReportNativeUiPenFailure);
        }
        catch
        {
            StopNativeUiPen();
            await Canvas.SetPenCompatibilityAsync(false, owner, BottomToolBar);
            throw;
        }
    }

    internal void ClosePenInput()
    {
        StopNativeUiPen();
        Canvas.ClosePenInput();
    }

    private void StopNativeUiPen()
    {
        _nativeUiPen?.Dispose();
        _nativeUiPen = null;
        foreach (var floating in _floatingWindows.Values) floating.StopNativeUiPen();
        _nativeUiPenBindings = null;
        _layersPanel?.SetNativePenBindings(null);
    }

    private void AttachNativePenToFloatingPanel(FloatingPanelWindow floating)
    {
        if (_nativeUiPenBindings is not { } bindings) return;
        try { floating.SetNativeUiPen(bindings, ReportNativeUiPenFailure); }
        catch (Exception ex) { ReportNativeUiPenFailure(ex.Message); }
    }

    private void ReportNativeUiPenFailure(string message) => NativeUiPenFailed?.Invoke(message);

    private NativeUiPenActions.Gesture BeginNativeWidthDrag(Point start)
    {
        double startWidth = InspectorContainer.ActualWidth;
        void Move(Point point) => ResizeInspector(startWidth + start.X - point.X);
        return new NativeUiPenActions.Gesture(Move, _ => { });
    }

    private NativeUiPenActions.Gesture BeginNativeRowDrag(Point start)
    {
        double startHeight = UpperInspectorRow.ActualHeight;
        void Move(Point point) => ResizeInspectorRows(startHeight + point.Y - start.Y);
        return new NativeUiPenActions.Gesture(Move, _ => { });
    }
}
