using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace InkStone.App.Controls.Input;

// Translate a native contact into a control action on the UI thread. XAML supplies
// geometry, focus and control state. It does not recognize the pen gesture.
internal sealed class NativeUiPenActions(FrameworkElement root, NativeUiPenBindings bindings, MenuBar? menuBar)
{
    internal sealed record Gesture(Action<Point>? Move, Action<Point?> End);
    private object? _lastTap;
    private Point _lastTapPoint;
    private long _lastTapTime;

    internal FrameworkElement? Find(Point point)
    {
        var hit = FindContentHit(point, out var outsideMenu);
        if (outsideMenu == null || menuBar == null || FindOpenTopMenu() == null) return FindAction(hit);

        // Keep dismissal on the native receiver. Only another menu header may
        // use that contact; an outside tap must not start drawing or click through.
        foreach (var header in menuBar.Items)
        {
            if (header.IsLoaded && header.IsEnabled && header.IsHitTestVisible &&
                header.Visibility == Visibility.Visible && ContainsPoint(header, point)) return header;
        }
        return outsideMenu;
    }

    private DependencyObject? FindContentHit(Point point, out Popup? outsideMenu)
    {
        outsideMenu = null;
        if (root.XamlRoot is not { } xamlRoot) return null;
        var popups = VisualTreeHelper.GetOpenPopupsForXamlRoot(xamlRoot);
        // A ContentDialog can have a separate full-window smoke layer popup.
        // Resolve the dialog before that layer or any underlying menu.
        for (int i = popups.Count - 1; i >= 0; i--)
        {
            if (popups[i] is { IsOpen: true, Child: ContentDialog dialog })
                return FindDialogHit(dialog, point);
        }
        for (int i = popups.Count - 1; i >= 0; i--)
        {
            var popup = popups[i];
            if (popup.Child is not { } child || child is ToolTip || (child is MenuFlyoutPresenter && !popup.IsOpen)) continue;
            // WinUI hit testing may return its full-window light-dismiss canvas.
            // Test the visible presenter bounds before resolving a menu item.
            if (child is not MenuFlyoutPresenter presenter || ContainsPoint(presenter, point))
            {
                var hit = Hit(point, child);
                if (hit != null) return hit;
            }
            if (popup.IsLightDismissEnabled)
            {
                if (child is MenuFlyoutPresenter) outsideMenu = popup;
                return null;
            }
        }
        return Hit(point, root);
    }

    private DependencyObject? FindDialogHit(ContentDialog dialog, Point point)
    {
        var hit = VisualTreeHelper.FindElementsInHostCoordinates(point, dialog)
            .FirstOrDefault(element => FindAncestor<ContentDialog>(element) == dialog);
        return FindAction(hit) ?? FindDialogButton(dialog, point);
    }

    private static ButtonBase? FindDialogButton(DependencyObject parent, Point point)
    {
        if (parent is UIElement { Visibility: Visibility.Collapsed } or UIElement { IsHitTestVisible: false }) return null;
        if (parent is ButtonBase { IsEnabled: true, IsLoaded: true } button && ContainsPoint(button, point)) return button;

        for (int i = VisualTreeHelper.GetChildrenCount(parent) - 1; i >= 0; i--)
        {
            var hit = FindDialogButton(VisualTreeHelper.GetChild(parent, i), point);
            if (hit != null) return hit;
        }
        return null;
    }

    internal bool Scroll(Point point, int delta, bool horizontal)
    {
        var scroll = FindAncestor<ScrollViewer>(FindContentHit(point, out _),
            element => horizontal ? element.ScrollableWidth > 0 : element.ScrollableHeight > 0);
        if (scroll == null) return false;
        double distance = delta / 120.0 * 48;
        return horizontal
            ? scroll.ChangeView(Math.Clamp(scroll.HorizontalOffset + distance, 0, scroll.ScrollableWidth), null, null)
            : scroll.ChangeView(null, Math.Clamp(scroll.VerticalOffset - distance, 0, scroll.ScrollableHeight), null);
    }

    private static DependencyObject? Hit(Point point, UIElement scope) =>
        VisualTreeHelper.FindElementsInHostCoordinates(point, scope).FirstOrDefault();

    private FrameworkElement? FindAction(DependencyObject? element)
    {
        for (var node = element; node != null; node = VisualTreeHelper.GetParent(node))
        {
            if (node is CanvasControl or TextBox or RichEditBox or PasswordBox or ScrollBar)
                return null;
            if (node is Control { IsEnabled: false }) return null;
            if (node is FrameworkElement framework &&
                (bindings.Taps.TryGetValue(framework, out _) || bindings.Drags.TryGetValue(framework, out _))) return framework;
            if (node is ColorWheelControl or Slider or SelectorBarItem or MenuBarItem or MenuFlyoutItemBase or ToggleSwitch or ComboBox or ComboBoxItem)
                return (FrameworkElement)node;
            // Menus, sliders and scroll bars can hit an internal button first.
            // The owning control exposes the action for that part of its template.
            if (node is ButtonBase button && FindAncestor<Control>(VisualTreeHelper.GetParent(button),
                    control => control is MenuBarItem or Slider or ScrollBar or ComboBox) == null) return button;
            if (node is ScrollViewer scroll && scroll.ScrollableHeight > 0) return scroll;
        }
        return null;
    }

    internal Gesture? Begin(FrameworkElement target, Point start, bool secondary, bool allowPan)
    {
        if ((target is Popup or MenuBarItem) && FindOpenTopMenu() is { } open)
        {
            open.Pattern.Collapse();
            if (target is MenuBarItem header && header != open.Item) Activate(header, start);
            return null;
        }

        if (secondary)
        {
            var contextTarget = FindAncestor<FrameworkElement>(target, element => element.ContextFlyout != null);
            return contextTarget?.ContextFlyout is { } menu
                ? TapGesture(target, start, () => menu.ShowAt(contextTarget, new FlyoutShowOptions { Position = ToLocal(contextTarget, start) }), allowPan)
                : null;
        }

        if (target is ColorWheelControl wheel)
        {
            if (wheel.BeginNativePenDrag(start)) return new Gesture(wheel.MoveNativePenDrag, wheel.EndNativePenDrag);
            return TapGesture(target, start, null, allowPan);
        }
        if (bindings.Drags.TryGetValue(target, out var drag))
        {
            var gesture = drag.Begin(start);
            if (drag.DoubleTap == null) return gesture;
            bool moved = false;
            return new Gesture(point =>
            {
                moved |= OutsideTapDistance(start, point);
                gesture.Move?.Invoke(point);
            }, end =>
            {
                gesture.End(end);
                if (end is { } point && !moved && !OutsideTapDistance(start, point) && IsDoubleTap(target, point))
                    drag.DoubleTap(point);
            });
        }
        if (target is Slider slider) return BeginSlider(slider, start);
        bindings.Taps.TryGetValue(target, out var tap);
        return TapGesture(target, start, target is ScrollViewer ? null : () => Activate(target, start), allowPan, tap?.Drop);
    }

    private (MenuBarItem Item, IExpandCollapseProvider Pattern)? FindOpenTopMenu()
    {
        if (menuBar == null) return null;
        foreach (var item in menuBar.Items)
        {
            var peer = FrameworkElementAutomationPeer.FromElement(item) ?? FrameworkElementAutomationPeer.CreatePeerForElement(item);
            if (peer?.GetPattern(PatternInterface.ExpandCollapse) is IExpandCollapseProvider pattern &&
                pattern.ExpandCollapseState == ExpandCollapseState.Expanded) return (item, pattern);
        }
        return null;
    }

    private Gesture TapGesture(FrameworkElement target, Point start, Action? action, bool allowPan, Action<Point>? drop = null)
    {
        var scroll = allowPan && drop == null ? FindAncestor<ScrollViewer>(target, element => element.ScrollableHeight > 0) : null;
        double offset = scroll?.VerticalOffset ?? 0;
        bool moved = false;
        void Move(Point point)
        {
            moved |= OutsideTapDistance(start, point);
            if (moved && scroll is { IsLoaded: true })
                scroll.ChangeView(null, Math.Clamp(offset + start.Y - point.Y, 0, scroll.ScrollableHeight), null, true);
        }
        return new Gesture(Move, end =>
        {
            if (end is not { } point) return;
            Move(point);
            if (moved)
            {
                _lastTap = null;
                drop?.Invoke(point);
            }
            else if (action != null && target.IsLoaded && Find(point) == target) action();
        });
    }

    private void Activate(FrameworkElement target, Point point)
    {
        if (bindings.Taps.TryGetValue(target, out var tap))
        {
            if (IsDoubleTap(tap.LayerId, point)) tap.DoubleTap();
            else tap.Invoke();
            return;
        }

        _lastTap = null;
        if (target is Control control) control.Focus(FocusState.Pointer);
        if (target is SelectorBarItem item && FindAncestor<SelectorBar>(item) is { } selector)
        {
            selector.SelectedItem = item;
            return;
        }
        if (target is Button { Flyout: { } flyout } button)
        {
            flyout.ShowAt(button);
            return;
        }

        var peer = FrameworkElementAutomationPeer.FromElement(target) ?? FrameworkElementAutomationPeer.CreatePeerForElement(target);
        if (peer?.GetPattern(PatternInterface.Invoke) is IInvokeProvider invoke) invoke.Invoke();
        else if (peer?.GetPattern(PatternInterface.Toggle) is IToggleProvider toggle) toggle.Toggle();
        else if (peer?.GetPattern(PatternInterface.ExpandCollapse) is IExpandCollapseProvider expand) expand.Expand();
        else if (peer?.GetPattern(PatternInterface.SelectionItem) is ISelectionItemProvider select) select.Select();
    }

    private bool IsDoubleTap(object target, Point point)
    {
        long now = Environment.TickCount64;
        bool doubleTap = Equals(_lastTap, target) && now - _lastTapTime <= 500 && !OutsideTapDistance(_lastTapPoint, point);
        _lastTap = doubleTap ? null : target;
        _lastTapPoint = point;
        _lastTapTime = now;
        return doubleTap;
    }

    private static bool OutsideTapDistance(Point first, Point second)
    {
        double dx = second.X - first.X, dy = second.Y - first.Y;
        return dx * dx + dy * dy > 36;
    }

    private Gesture BeginSlider(Slider slider, Point start)
    {
        bindings.Sliders.TryGetValue(slider, out var callbacks);
        slider.Focus(FocusState.Pointer);
        callbacks?.Begin?.Invoke();
        void Move(Point point)
        {
            if (!slider.IsLoaded || !slider.IsEnabled) return;
            Point local = ToLocal(slider, point);
            bool vertical = slider.Orientation == Orientation.Vertical;
            double fraction = vertical ? 1 - local.Y / Math.Max(1, slider.ActualHeight) : local.X / Math.Max(1, slider.ActualWidth);
            if (slider.IsDirectionReversed ^ (!vertical && slider.FlowDirection == FlowDirection.RightToLeft)) fraction = 1 - fraction;
            double value = slider.Minimum + Math.Clamp(fraction, 0, 1) * (slider.Maximum - slider.Minimum);
            double step = slider.SnapsTo == SliderSnapsTo.Ticks ? slider.TickFrequency : slider.StepFrequency;
            if (step > 0) value = slider.Minimum + Math.Round((value - slider.Minimum) / step) * step;
            slider.Value = Math.Clamp(value, slider.Minimum, slider.Maximum);
        }
        Move(start);
        return new Gesture(Move, point =>
        {
            if (point.HasValue) Move(point.Value);
            callbacks?.End();
        });
    }

    internal static Point ToLocal(FrameworkElement element, Point point) =>
        element.TransformToVisual(null).Inverse.TransformPoint(point);

    private static bool ContainsPoint(FrameworkElement element, Point point) =>
        new Rect(0, 0, element.ActualWidth, element.ActualHeight).Contains(ToLocal(element, point));

    private static T? FindAncestor<T>(DependencyObject? start, Func<T, bool>? match = null) where T : DependencyObject
    {
        for (var node = start; node != null; node = VisualTreeHelper.GetParent(node))
            if (node is T result && (match == null || match(result))) return result;
        return null;
    }
}
