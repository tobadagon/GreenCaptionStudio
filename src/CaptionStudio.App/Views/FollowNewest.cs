using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace CaptionStudio.App.Views;

/// <summary>
/// Attached behavior that keeps a scrolling list pinned to its newest
/// content.
///
/// <see cref="IsEnabledProperty"/> turns the behavior on for an element:
/// the Loaded/Unloaded handlers are attached while it is true and everything
/// is detached when it becomes false. While the element is enabled,
/// <see cref="IsFollowingProperty"/> decides whether the list follows: while
/// it is true the list scrolls to the end whenever new content makes the
/// extent or viewport grow. Setting the flag to true scrolls to the end.
///
/// With virtualization the extent changes while items are re-measured and
/// the list can move a little by itself, so a scroll event alone does not
/// prove the user moved. The element instead records when the user asks to
/// scroll up (mouse wheel up, Up/PageUp/Home, or a vertical scroll bar moved
/// to a smaller offset), and <c>OnScrollChanged</c> then decides, in this
/// order:
///
/// 1. moved up with the viewport unchanged, away from the end, and the user
///    had asked to scroll up (or the extent did not change, so it is a plain
///    scroll): stop following and consume the request;
/// 2. any other scroll movement consumes a pending request;
/// 3. the extent or the viewport changed: while following, scroll to the new
///    end; while not following, a scroll down to the end resumes following;
/// 4. only the position moved: scrolling down to the end (within a few
///    pixels) resumes following; scrolling down never stops following.
///
/// Turning the flag on also consumes a pending request. The ScrollViewer is
/// found after the list is Loaded; each element keeps its own state
/// (element, ScrollViewer, handlers and the request) in a private attached
/// property, so one list unloading can never detach another.
/// </summary>
public static class FollowNewest
{
    /// <summary>How close to the end (in pixels) still counts as "at the end".</summary>
    private const double AtEndTolerance = 4;

    /// <summary>
    /// The per-element state: the element, the ScrollViewer found in it, the
    /// handler subscribed to that ScrollViewer's ScrollChanged event, the
    /// handlers that record the user asking to scroll up, and the request
    /// itself.
    /// </summary>
    private sealed class State
    {
        public State(
            FrameworkElement element,
            ScrollViewer viewer,
            ScrollChangedEventHandler handler,
            MouseWheelEventHandler mouseWheelHandler,
            KeyEventHandler keyHandler,
            ScrollEventHandler scrollHandler)
        {
            Element = element;
            Viewer = viewer;
            Handler = handler;
            MouseWheelHandler = mouseWheelHandler;
            KeyHandler = keyHandler;
            ScrollHandler = scrollHandler;
        }

        public FrameworkElement Element { get; }
        public ScrollViewer Viewer { get; }
        public ScrollChangedEventHandler Handler { get; }
        public MouseWheelEventHandler MouseWheelHandler { get; }
        public KeyEventHandler KeyHandler { get; }
        public ScrollEventHandler ScrollHandler { get; }

        /// <summary>
        /// True while the user has asked to scroll up (wheel up, Up, PageUp,
        /// Home, or a vertical scroll bar moved below the viewer's current
        /// offset) and no scroll event has consumed the request yet.
        /// </summary>
        public bool UserScrolledUp { get; set; }
    }

    public static readonly DependencyProperty IsFollowingProperty =
        DependencyProperty.RegisterAttached(
            "IsFollowing",
            typeof(bool),
            typeof(FollowNewest),
            new FrameworkPropertyMetadata(
                false,
                FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
                OnIsFollowingChanged));

    public static bool GetIsFollowing(DependencyObject element) =>
        (bool)element.GetValue(IsFollowingProperty);

    public static void SetIsFollowing(DependencyObject element, bool value) =>
        element.SetValue(IsFollowingProperty, value);

    private static void OnIsFollowingChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        // This no longer attaches anything; IsEnabled owns the lifecycle.
        // Turning following on jumps to the end, like the "Jump to newest"
        // button does, and consumes any pending "the user wants to scroll up"
        // request.
        if ((bool)e.NewValue && d is FrameworkElement element && GetState(element) is { } state)
        {
            state.UserScrolledUp = false;
            ScrollToEndLater(state);
        }
    }

    public static readonly DependencyProperty IsEnabledProperty =
        DependencyProperty.RegisterAttached(
            "IsEnabled",
            typeof(bool),
            typeof(FollowNewest),
            new FrameworkPropertyMetadata(false, OnIsEnabledChanged));

    public static bool GetIsEnabled(DependencyObject element) =>
        (bool)element.GetValue(IsEnabledProperty);

    public static void SetIsEnabled(DependencyObject element, bool value) =>
        element.SetValue(IsEnabledProperty, value);

    private static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement element)
        {
            return;
        }

        if ((bool)e.NewValue)
        {
            element.Loaded -= OnLoaded;
            element.Loaded += OnLoaded;
            element.Unloaded -= OnUnloaded;
            element.Unloaded += OnUnloaded;

            // Already loaded (for example a page opened with the flag set in
            // XAML): hook up at once instead of waiting for a Loaded that
            // will not come again.
            if (element.IsLoaded)
            {
                Attach(element);
            }
        }
        else
        {
            element.Loaded -= OnLoaded;
            element.Unloaded -= OnUnloaded;
            Detach(element);
        }
    }

    private static readonly DependencyProperty StateProperty =
        DependencyProperty.RegisterAttached(
            "State",
            typeof(State),
            typeof(FollowNewest),
            new PropertyMetadata(null));

    private static State? GetState(DependencyObject element) =>
        (State?)element.GetValue(StateProperty);

    private static void SetState(DependencyObject element, State? state) =>
        element.SetValue(StateProperty, state);

    private static void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement element)
        {
            Attach(element);
        }
    }

    private static void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement element)
        {
            Detach(element);
        }
    }

    /// <summary>
    /// Finds the element's ScrollViewer and subscribes its ScrollChanged
    /// handler, plus the handlers that record the user asking to scroll up.
    /// The state is kept per element, so unloading one list never detaches
    /// another.
    /// </summary>
    private static void Attach(FrameworkElement element)
    {
        if (GetState(element) is not null)
        {
            return;
        }

        ScrollViewer? viewer = FindScrollViewer(element);
        if (viewer is null)
        {
            return;
        }

        State state = new State(
            element,
            viewer,
            (_, e) => OnScrollChanged(element, e),
            (_, e) => OnPreviewMouseWheel(element, e),
            (_, e) => OnPreviewKeyDown(element, e),
            (_, e) => OnScrollBarScroll(element, e));

        viewer.ScrollChanged += state.Handler;
        element.PreviewMouseWheel += state.MouseWheelHandler;
        element.PreviewKeyDown += state.KeyHandler;

        // The ScrollBar lives inside the ScrollViewer's template, so it is
        // reached by a routed event handler rather than a direct subscription.
        element.AddHandler(ScrollBar.ScrollEvent, state.ScrollHandler);

        SetState(element, state);

        if (GetIsFollowing(element))
        {
            ScrollToEndLater(state);
        }
    }

    private static void Detach(FrameworkElement element)
    {
        if (GetState(element) is not { } state)
        {
            return;
        }

        state.Viewer.ScrollChanged -= state.Handler;
        element.PreviewMouseWheel -= state.MouseWheelHandler;
        element.PreviewKeyDown -= state.KeyHandler;
        element.RemoveHandler(ScrollBar.ScrollEvent, state.ScrollHandler);
        SetState(element, null);
    }

    private static void OnScrollChanged(FrameworkElement element, ScrollChangedEventArgs e)
    {
        if (GetState(element) is not { } state)
        {
            return;
        }

        // "At the end" needs the tolerance: the last line's height is
        // estimated, so the exact end is a few pixels away.
        bool atEnd = e.ExtentHeight - e.ViewportHeight - e.VerticalOffset <= AtEndTolerance;

        // 1. Moved up with the viewport unchanged and away from the end, and
        // the user had asked to scroll up: a real scroll up, so stop
        // following and consume the request. Virtualization re-measuring on
        // top of the user's request (extent changed in the same event) is
        // not a reason to resume. Without a request an upward move with an
        // unchanged viewport is still the user's, so it stops following too,
        // unless the extent changed: then the list itself moved (virtualization
        // settled the estimates) and following must not be stopped.
        if (e.VerticalChange < 0 && e.ViewportHeightChange == 0 && !atEnd &&
            (state.UserScrolledUp || e.ExtentHeightChange == 0))
        {
            state.UserScrolledUp = false;
            element.SetCurrentValue(IsFollowingProperty, false);
            return;
        }

        // 2. The list moved and this was not a scroll-up request, so any
        // pending request has been satisfied (or the list caught up to it);
        // consume it.
        if (e.VerticalChange != 0)
        {
            state.UserScrolledUp = false;
        }

        // 3. The extent or the viewport changed: with virtualization this
        // also happens while the user scrolls, because heights are
        // estimated. While following, go to the new end; while not
        // following, a scroll down to the end (within the tolerance) means
        // the user caught up, so resume following.
        if (e.ExtentHeightChange != 0 || e.ViewportHeightChange != 0)
        {
            if (GetIsFollowing(element))
            {
                ScrollToEndLater(state);
            }
            else if (e.VerticalChange > 0 && atEnd)
            {
                element.SetCurrentValue(IsFollowingProperty, true);
            }

            return;
        }

        // 4. Only the position moved (the extent and the viewport are
        // unchanged, so the content did not change): the user (or a command)
        // scrolled. Being near the end means following again; scrolling down
        // never stops following.
        if (e.VerticalChange > 0 && atEnd)
        {
            element.SetCurrentValue(IsFollowingProperty, true);
        }
    }

    /// <summary>
    /// The user scrolls with the mouse wheel: wheel up is a request to scroll
    /// up. Handled at preview level so the request is recorded even when a
    /// child (a TextBlock, a virtualizing panel) handles the event first; the
    /// event is left unhandled so the ScrollViewer still scrolls.
    /// </summary>
    private static void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is FrameworkElement element && GetState(element) is { } state && e.Delta > 0)
        {
            state.UserScrolledUp = true;
        }
    }

    /// <summary>
    /// The user scrolls with the keyboard: Up, PageUp and Home are requests
    /// to scroll up. Down, PageDown and End move down, so they are not.
    /// </summary>
    private static void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is FrameworkElement element && GetState(element) is { } state &&
            (e.Key == Key.Up || e.Key == Key.PageUp || e.Key == Key.Home))
        {
            state.UserScrolledUp = true;
        }
    }

    /// <summary>
    /// The user drags a scroll bar: a vertical scroll bar moving to a smaller
    /// offset is a request to scroll up. The viewer's own ScrollChanged event
    /// arrives after this one, so the flag is set before
    /// <see cref="OnScrollChanged"/> runs and the request is judged there.
    /// </summary>
    private static void OnScrollBarScroll(object sender, ScrollEventArgs e)
    {
        if (sender is FrameworkElement element && GetState(element) is { } state &&
            e.OriginalSource is ScrollBar { Orientation: Orientation.Vertical } &&
            e.NewValue < state.Viewer.VerticalOffset)
        {
            state.UserScrolledUp = true;
        }
    }

    /// <summary>
    /// Scrolls to the end on the next dispatcher cycle, so the scroll runs
    /// after the layout that the new content triggered has completed.
    /// </summary>
    private static void ScrollToEndLater(State state)
    {
        ScrollViewer viewer = state.Viewer;

        viewer.Dispatcher.BeginInvoke(
            DispatcherPriority.Background,
            new Action(() =>
            {
                if (ReferenceEquals(GetState(state.Element), state))
                {
                    viewer.ScrollToEnd();
                }
            }));
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject root)
    {
        if (root is ScrollViewer direct)
        {
            return direct;
        }

        int childCount = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < childCount; i++)
        {
            ScrollViewer? found = FindScrollViewer(VisualTreeHelper.GetChild(root, i));
            if (found is not null)
            {
                return found;
            }
        }

        return null;
    }

}