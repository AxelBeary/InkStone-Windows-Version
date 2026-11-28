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
internal sealed class NativeUiPenActions(
    FrameworkElement root,
    NativeUiPenBindings bindings,
    MenuBar? menuBar,
    FrameworkElement? passThrough = null)
{
    internal sealed record Gesture(Action<Point>? Move, Action<Point?> End);
    private object? _lastTap;
    private Point _lastTapPoint;
    private long _lastTapTime;
    private Rect _passThroughBounds = Rect.Empty;
    private Rect _passThroughHoleBounds = Rect.Empty;

    internal void SetPassThroughBounds(Rect area, Rect hole)
    {
        _passThroughBounds = area;
        _passThroughHoleBounds = hole;
    }

    internal FrameworkElement? Find(Point point)
    {
        var hit = FindContentHit(point, out var outsidePopup);
        if (outsidePopup == null) return FindAction(hit);

        if (menuBar != null && FindOpenTopMenu() != null)
        {
            // Keep dismissal on the native receiver. Only another menu header may
            // use that contact; an outside tap must not start drawing or click through.
            foreach (var header in menuBar.Items)
            {
                if (header.IsLoaded && header.IsEnabled && header.IsHitTestVisible &&
                    header.Visibility == Visibility.Visible && ContainsPoint(header, point)) return header;
            }
        }
        return outsidePopup;
    }

    private DependencyObject? FindContentHit(Point point, out Popup? outsidePopup)
    {
        outsidePopup = null;
        if (root.XamlRoot is not { } xamlRoot) return null;
        var popups = VisualTreeHelper.GetOpenPopupsForXamlRoot(xamlRoot);
        // A ContentDialog can have a separate full-window smoke layer popup.
        // Resolve the dialog before that layer or any underlying menu.
        for (int i = popups.Count - 1; i >= 0; i--)
        {
            if (popups[i] is { IsOpen: true, Child: ContentDialog dialog })
                return FindDialogHit(dialog, point);
        }
        Popup? outsideMenu = null;
        for (int i = popups.Count - 1; i >= 0; i--)
        {
            var popup = popups[i];
            if (popup.Child is not { } child || child is ToolTip || !popup.IsOpen) continue;
            // WinUI hit testing may return its full-window light-dismiss canvas.
            // Test visible menu/flyout presenter bounds before resolving items.
            if (child is MenuFlyoutPresenter menuPresenter)
            {
                if (ContainsPoint(menuPresenter, point))
                {
                    var hit = Hit(point, child);
                    if (hit != null) return hit;
                }
                if (popup.IsLightDismissEnabled) outsideMenu ??= popup;
                // Keep scanning lower MenuFlyoutPresenter popups so tapping a parent
                // menu item while a cascading submenu is open still hits that item.
                continue;
            }
            if (outsideMenu != null)
            {
                outsidePopup = outsideMenu;
                return null;
            }
            if (child is FlyoutPresenter flyoutPresenter)
            {
                if (ContainsPoint(flyoutPresenter, point))
                {
                    var hit = Hit(point, child);
                    if (hit != null) return hit;
                }
                if (popup.IsLightDismissEnabled)
                {
                    outsidePopup = popup;
                    return null;
                }
                continue;
            }
            var popupHit = Hit(point, child);
            if (popupHit != null) return popupHit;
            if (popup.IsLightDismissEnabled)
            {
                outsidePopup = popup;
                return null;
            }
        }
        if (outsideMenu != null)
        {
            outsidePopup = outsideMenu;
            return null;
        }
        if (!_passThroughBounds.IsEmpty && _passThroughBounds.Contains(point) &&
            (_passThroughHoleBounds.IsEmpty || !_passThroughHoleBounds.Contains(point)))
            return null;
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
            if (ReferenceEquals(node, passThrough) ||
                node is TextBox or RichEditBox or PasswordBox or ScrollBar)
                return null;
            if (node is Control { IsEnabled: false }) return null;
            if (node is FrameworkElement framework &&
                (bindings.Taps.TryGetValue(framework, out _) || bindings.Drags.TryGetValue(framework, out _))) return framework;
            if (node is Slider or SelectorBarItem or MenuBarItem or MenuFlyoutItemBase or ToggleSwitch or ComboBox or ComboBoxItem)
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
        if (target is Popup or MenuBarItem)
        {
            if (FindOpenTopMenu() is { } open)
            {
                open.Pattern.Collapse();
                if (target is MenuBarItem header && header != open.Item) Activate(header, start);
                return null;
            }
            if (target is Popup popup)
            {
                DismissLightDismissPopups(popup);
                return null;
            }
        }

        if (secondary)
        {
            var contextTarget = FindAncestor<FrameworkElement>(target, element => element.ContextFlyout != null);
            return contextTarget?.ContextFlyout is { } menu
                ? TapGesture(target, start, () =>
                {
                    if (TryToLocal(contextTarget, start, out var local))
                        menu.ShowAt(contextTarget, new FlyoutShowOptions { Position = local });
                }, allowPan)
                : null;
        }

        if (bindings.Drags.TryGetValue(target, out var drag))
        {
            var gesture = drag.Begin(start);
            if (gesture == null) return TapGesture(target, start, null, allowPan);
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

    private void DismissLightDismissPopups(Popup fallback)
    {
        if (root.XamlRoot is { } xamlRoot)
        {
            var popups = VisualTreeHelper.GetOpenPopupsForXamlRoot(xamlRoot);
            for (int i = popups.Count - 1; i >= 0; i--)
            {
                var popup = popups[i];
                if (popup.IsOpen && popup.IsLightDismissEnabled && popup.Child is not ToolTip and not ContentDialog)
                    popup.IsOpen = false;
            }
        }
        else if (fallback.IsOpen)
        {
            fallback.IsOpen = false;
        }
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
            if (IsDoubleTap(tap.TapKey, point)) tap.DoubleTap();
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
        else if (peer?.GetPattern(PatternInterface.ExpandCollapse) is IExpandCollapseProvider expand)
        {
            if (expand.ExpandCollapseState == ExpandCollapseState.Expanded) expand.Collapse();
            else expand.Expand();
        }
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
            if (!slider.IsEnabled || !TryToLocal(slider, point, out var local)) return;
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

    internal static bool TryToLocal(FrameworkElement element, Point point, out Point local)
    {
        if (element.IsLoaded && element.TransformToVisual(null).Inverse is { } inverse)
        {
            local = inverse.TransformPoint(point);
            return true;
        }
        local = default;
        return false;
    }

    private static bool ContainsPoint(FrameworkElement element, Point point) =>
        element.ActualWidth > 0 && element.ActualHeight > 0 &&
        TryToLocal(element, point, out var local) &&
        new Rect(0, 0, element.ActualWidth, element.ActualHeight).Contains(local);

    private static T? FindAncestor<T>(DependencyObject? start, Func<T, bool>? match = null) where T : DependencyObject
    {
        for (var node = start; node != null; node = VisualTreeHelper.GetParent(node))
            if (node is T result && (match == null || match(result))) return result;
        return null;
    }
}
