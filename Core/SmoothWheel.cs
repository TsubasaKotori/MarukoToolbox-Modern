using System;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace MarukoToolbox.Core;

/// <summary>
/// Replaces the ScrollViewer's per-notch wheel animation with one eased glide that keeps a scrolling target.
/// Rapid wheel turns accumulate into the same target, so consecutive notches feel like one continuous motion
/// instead of restarting a short animation per notch.
/// The handler is attached to the content root, which a bubbling wheel event reaches before the ScrollViewer's
/// own class handler; marking the event handled there suppresses the built-in animation. The content root must
/// be hit-testable across its whole area (a transparent Background), otherwise a wheel event raised over a gap
/// between cards is sourced on the ScrollViewer itself and never reaches this handler. Controls that handle the
/// wheel themselves (a scrolling TextBox, a list view with room to scroll, an open combo box ...) mark the
/// event handled below the content root, so it never reaches this handler and they keep their own behavior.
/// </summary>
public static class SmoothWheel
{
    private const int FrameIntervalMs = 15;

    /// <summary>Attaches smooth wheel scrolling to <paramref name="scroller"/> (call once, after Content is set).</summary>
    public static void Attach(ScrollViewer scroller)
    {
        if (scroller.Content is not FrameworkElement content) return;
        var state = new WheelState(scroller);
        content.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler(state.OnWheel), false);
        content.Unloaded += state.OnUnloaded;
    }

    private sealed class WheelState
    {
        private readonly ScrollViewer _scroller;
        private readonly DispatcherQueueTimer _timer;
        private double _target;
        private double _position;
        private double _expected;
        private bool _running;

        public WheelState(ScrollViewer scroller)
        {
            _scroller = scroller;
            _timer = scroller.DispatcherQueue.CreateTimer();
            _timer.Interval = TimeSpan.FromMilliseconds(FrameIntervalMs);
            _timer.IsRepeating = true;
            _timer.Tick += OnTick;
            _scroller.ViewChanged += OnViewChanged;
        }

        public void OnUnloaded(object sender, RoutedEventArgs e)
        {
            Stop();
            _scroller.ViewChanged -= OnViewChanged;
        }

        private void Stop()
        {
            _running = false;
            if (_timer.IsRunning) _timer.Stop();
        }

        public void OnWheel(object sender, PointerRoutedEventArgs e)
        {
            if (_scroller.VerticalScrollMode == ScrollMode.Disabled) return;
            var props = e.GetCurrentPoint(_scroller).Properties;
            if (props.IsHorizontalMouseWheel) return;
            int delta = props.MouseWheelDelta;
            if (delta == 0) return;
            double max = _scroller.ScrollableHeight;
            if (max <= 0) return;

            if (!_running)
            {
                _position = _scroller.VerticalOffset;
                _target = _position;
                _expected = _position;
            }
            _target = Math.Clamp(_target + SmoothWheelMath.OffsetDeltaForWheel(delta), 0, max);
            e.Handled = true;
            if (_running) return;
            _running = true;
            _timer.Start();
        }

        private void OnTick(DispatcherQueueTimer timer, object args)
        {
            double max = _scroller.ScrollableHeight;
            _target = Math.Clamp(_target, 0, max);
            double next = SmoothWheelMath.Advance(_position, _target, max);
            _position = next;
            _expected = next;
            _scroller.ChangeView(null, next, null, disableAnimation: true);
            if (next == _target) Stop();
        }

        /// <summary>
        /// The ScrollViewer can also move for other reasons (scrollbar drag, keyboard, layout change). Adopt
        /// such a position and stop the glide instead of pulling the view back to a stale target.
        /// </summary>
        private void OnViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
        {
            if (!_running) return;
            double off = _scroller.VerticalOffset;
            if (Math.Abs(off - _expected) <= 2.5) return;
            _position = off;
            _target = off;
            _expected = off;
            Stop();
        }
    }
}
