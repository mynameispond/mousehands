using System;
using System.Drawing;

namespace MouseHands
{
    internal enum GestureEvent { None, Tap, StartSwipe, MoveSwipe, EndSwipe, RunShortcut }

    internal sealed class GestureState
    {
        private const int DeadzonePixels = 15;
        private const uint TapLimitMilliseconds = 1000;

        private Point origin;
        private uint pressedAt;
        private bool pressed;
        private bool dragged;
        private bool tapSuppressed;
        private int swipeDistanceSquared;
        private Func<SwipeDirection, MouseAction> findAction;
        private MouseAction direct;
        private MouseAction shortPress;

        public MouseAction SelectedAction { get; private set; }

        public void Press(Point position, uint time, Func<SwipeDirection, MouseAction> actionForDirection = null,
            int swipeDistance = SwipeDistance.Default, MouseAction directAction = null, MouseAction shortPressAction = null)
        {
            origin = position;
            pressedAt = time;
            pressed = true;
            dragged = false;
            tapSuppressed = false;
            swipeDistanceSquared = swipeDistance * swipeDistance;
            findAction = actionForDirection;
            direct = directAction;
            shortPress = shortPressAction;
            SelectedAction = null;
        }

        public GestureEvent Move(Point position, out Point offset)
        {
            offset = Point.Empty;
            if (!pressed || direct != null)
            {
                return GestureEvent.None;
            }

            offset = new Point(position.X - origin.X, position.Y - origin.Y);
            if (dragged)
            {
                return SelectedAction == null ? GestureEvent.MoveSwipe : GestureEvent.None;
            }

            double distanceSquared = (double)offset.X * offset.X + (double)offset.Y * offset.Y;
            if (distanceSquared <= DeadzonePixels * DeadzonePixels)
            {
                return GestureEvent.None;
            }

            tapSuppressed = true;
            if (distanceSquared < swipeDistanceSquared)
            {
                return GestureEvent.None;
            }

            dragged = true;
            MouseAction action = findAction?.Invoke(SwipeDirections.FromOffset(offset));
            if (action != null && !action.UsesWindowsGesture)
            {
                SelectedAction = action;
            }
            return SelectedAction == null ? GestureEvent.StartSwipe : GestureEvent.None;
        }

        public GestureEvent Release(uint time)
        {
            if (!pressed)
            {
                return GestureEvent.None;
            }

            pressed = false;
            if (direct != null)
            {
                SelectedAction = direct;
                return GestureEvent.RunShortcut;
            }
            if (dragged)
            {
                return SelectedAction == null ? GestureEvent.EndSwipe : GestureEvent.RunShortcut;
            }

            uint elapsed = unchecked(time - pressedAt);
            if (tapSuppressed || elapsed > TapLimitMilliseconds || shortPress?.Id == "none")
            {
                return GestureEvent.None;
            }
            if (shortPress == null || shortPress.UsesWindowsGesture)
            {
                return GestureEvent.Tap;
            }

            SelectedAction = shortPress;
            return GestureEvent.RunShortcut;
        }

        public void SuppressTap()
        {
            tapSuppressed = true;
        }

        public void Cancel()
        {
            pressed = false;
            SelectedAction = null;
        }
    }
}
