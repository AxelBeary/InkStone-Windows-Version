using InkStone.App.Controls.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace InkStone.App.Views;

public sealed partial class LayersPanel
{
    private NativeUiPenBindings? _nativePenBindings;

    internal void SetNativePenBindings(NativeUiPenBindings? bindings)
    {
        _nativePenBindings = bindings;
        if (bindings == null) return;
        bindings.RegisterSlider(LayerOpacitySlider, BeginOpacityDrag, FinishOpacityDrag);
        foreach (var row in _rows.Values) BindNativePenRow(row);
    }

    partial void BindNativePenRow(LayerRow row)
    {
        if (_nativePenBindings is not { } bindings) return;
        var layer = row.Layer;
        void Rename() => PromptRenameLayer(layer);
        void Drop(Point point) => DropNativeLayer(layer.Id, point);

        bindings.RegisterTap(row.Element, () => _viewModel?.SetActiveLayer(layer.Id, editMask: false), Rename, layer.Id, Drop);
        if (row.PaintImage != null)
            bindings.RegisterTap(row.PaintThumbnail, () => SelectLayerThumbnail(layer.Id), Rename, layer.Id, Drop);
        if (row.MaskThumbnail is { } mask)
            bindings.RegisterTap(mask, () => SelectMaskThumbnail(layer.Id), Rename, layer.Id);
    }

    private void DropNativeLayer(Guid fromId, Point point)
    {
        if (!IsLoaded || !LayersHost.IsLoaded || !_rows.ContainsKey(fromId)) return;
        var hit = VisualTreeHelper.FindElementsInHostCoordinates(point, LayersHost).FirstOrDefault();
        while (hit != null && VisualTreeHelper.GetParent(hit) is { } parent)
        {
            if (parent == LayersHost)
            {
                var target = _rows.Values.FirstOrDefault(row => row.Element == hit);
                if (target != null && NativeUiPenActions.TryToLocal(target.Element, point, out var local))
                    DropLayer(fromId, target.Layer, local.Y, target.Element.ActualHeight);
                return;
            }
            hit = parent as UIElement;
        }
    }
}
