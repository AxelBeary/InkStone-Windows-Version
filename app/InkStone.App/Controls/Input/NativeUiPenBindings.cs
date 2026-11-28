using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace InkStone.App.Controls.Input;

// Owned by one compatibility session and shared by the editor's docked and detached panels.
internal sealed class NativeUiPenBindings
{
    internal sealed record Tap(Action Invoke, Action DoubleTap, Guid LayerId, Action<Point>? Drop);
    internal sealed record SliderDrag(Action? Begin, Action End);
    internal sealed record Drag(Func<Point, NativeUiPenActions.Gesture> Begin, Action<Point>? DoubleTap);

    internal ConditionalWeakTable<FrameworkElement, Tap> Taps { get; } = new();
    internal ConditionalWeakTable<Slider, SliderDrag> Sliders { get; } = new();
    internal ConditionalWeakTable<FrameworkElement, Drag> Drags { get; } = new();

    internal void RegisterTap(FrameworkElement element, Action invoke, Action doubleTap, Guid layerId, Action<Point>? drop = null) =>
        Taps.Add(element, new Tap(invoke, doubleTap, layerId, drop));

    internal void RegisterSlider(Slider slider, Action? begin, Action end) =>
        Sliders.Add(slider, new SliderDrag(begin, end));

    internal void RegisterDrag(FrameworkElement element, Func<Point, NativeUiPenActions.Gesture> begin, Action<Point>? doubleTap = null) =>
        Drags.Add(element, new Drag(begin, doubleTap));
}
