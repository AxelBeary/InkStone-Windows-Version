using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Composition.Interactions;
using Windows.Foundation;

namespace InkStone.App.Native;

/// <summary>Receives continuous Precision Touchpad pan and pinch from the canvas's compositor visual.</summary>
internal sealed partial class CompositionTouchpad : IInteractionTrackerOwner, IDisposable
{
    private readonly InteractionTracker _tracker;
    private readonly VisualInteractionSource _source;
    private readonly Action<Point, Point, double, double> _apply;
    private Vector3 _position;
    private float _scale = 1;
    private bool _disposed;
    private bool _inertia;

    internal CompositionTouchpad(Visual canvas, Action<Point, Point, double, double> apply)
    {
        _apply = apply;
        _tracker = InteractionTracker.CreateWithOwner(canvas.Compositor, this);
        _tracker.MinPosition = new Vector3(-1e8f);
        _tracker.MaxPosition = new Vector3(1e8f);
        _tracker.MinScale = 0.0001f;
        _tracker.MaxScale = 10000f;
        _source = VisualInteractionSource.Create(canvas);
        _source.ManipulationRedirectionMode = VisualInteractionSourceRedirectionMode.CapableTouchpadOnly;
        _source.PositionXSourceMode = _source.PositionYSourceMode = InteractionSourceMode.EnabledWithInertia;
        _source.ScaleSourceMode = InteractionSourceMode.EnabledWithoutInertia;
        _source.IsPositionXRailsEnabled = _source.IsPositionYRailsEnabled = false;
        _tracker.InteractionSources.Add(_source);
    }

    public void ValuesChanged(InteractionTracker sender, InteractionTrackerValuesChangedArgs args)
    {
        double ratio = args.Scale / _scale;
        if (!_disposed && args.RequestId == 0)
        {
            // Tracker position is the viewport's origin in scaled content coordinates. This
            // difference includes the compositor's cursor-centered pinch and two-axis motion.
            _apply(default, new Point(_position.X * ratio - args.Position.X,
                _position.Y * ratio - args.Position.Y), ratio, 0);
        }
        _position = args.Position;
        _scale = args.Scale;
    }

    public void IdleStateEntered(InteractionTracker sender, InteractionTrackerIdleStateEnteredArgs args)
    {
        _inertia = false;
        if (_disposed || args.RequestId != 0) return;
        if (_scale != 1) sender.TryUpdateScale(1, Vector3.Zero);
        if (_position != Vector3.Zero) sender.TryUpdatePosition(Vector3.Zero);
    }

    public void InteractingStateEntered(InteractionTracker sender, InteractionTrackerInteractingStateEnteredArgs args) => _inertia = false;
    public void InertiaStateEntered(InteractionTracker sender, InteractionTrackerInertiaStateEnteredArgs args) => _inertia = true;
    internal void StopInertia()
    {
        if (_inertia && !_disposed) _tracker.TryUpdatePosition(_tracker.Position);
    }
    public void CustomAnimationStateEntered(InteractionTracker sender, InteractionTrackerCustomAnimationStateEnteredArgs args) { }
    public void RequestIgnored(InteractionTracker sender, InteractionTrackerRequestIgnoredArgs args) { }

    public void Dispose()
    {
        _disposed = true;
        _tracker.InteractionSources.Remove(_source);
        _source.Dispose();
        _tracker.Dispose();
    }
}
