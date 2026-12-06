using System;
using System.ComponentModel;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace MouseHands
{
    internal sealed class MouseHook : IDisposable
    {
        private const int LowLevelMouse = 14;
        private const int MouseMove = 0x0200;
        private const int XButtonDown = 0x020B;
        private const int XButtonUp = 0x020C;
        private const uint Injected = 1;

        private readonly HookProcedure callback;
        private readonly GesturePress[] gestures = { null, new GesturePress(), new GesturePress() };
        private enum Capture { None, Owned, Interrupted }
        private readonly Capture[] capturedButtons = new Capture[3];
        private readonly MouseAction[] directActions = new MouseAction[3];
        private readonly Func<AppSettings> getSettings;
        private readonly Action<Exception> reportFailure;
        private readonly Action<MouseAction> runAction;
        private readonly Func<Rectangle[]> getDisplayBounds = () => Array.ConvertAll(Screen.AllScreens, screen => screen.Bounds);
        private readonly MouseDeviceNotifications deviceNotifications;
        private SyntheticTouchpad touchpad;
        private IntPtr hook;
        private int swipeButton;
        private Rectangle desktop;
        private Rectangle[] displays;
        private bool paused;

        private bool HasActiveGestures => gestures[1].Fingers != 0 || gestures[2].Fingers != 0;

        public MouseHook(Func<AppSettings> getSettings, Action<Exception> reportFailure, Action<MouseAction> runAction)
        {
            this.getSettings = getSettings;
            this.reportFailure = reportFailure;
            this.runAction = runAction;
            callback = HandleMouse;
            hook = SetWindowsHookEx(LowLevelMouse, callback, GetModuleHandle(null), 0);
            if (hook == IntPtr.Zero)
            {
                int error = Marshal.GetLastWin32Error();
                throw new Win32Exception(error, "Could not listen for the mouse side buttons.");
            }

            try
            {
                deviceNotifications = new MouseDeviceNotifications(CancelGesture);
            }
            catch (Win32Exception error)
            {
                System.Diagnostics.Trace.WriteLine(error);
            }
        }

        private IntPtr HandleMouse(int code, IntPtr message, IntPtr data)
        {
            if (code >= 0)
            {
                int kind = message.ToInt32();
                if (kind == XButtonDown || kind == XButtonUp || (kind == MouseMove && HasActiveGestures))
                {
                    var input = (MouseEvent)Marshal.PtrToStructure(data, typeof(MouseEvent));
                    if ((input.Flags & Injected) == 0 && HandlePhysicalMouse(kind, input))
                    {
                        return new IntPtr(1);
                    }
                }
            }
            return CallNextHookEx(hook, code, message, data);
        }

        private bool HandlePhysicalMouse(int kind, MouseEvent input)
        {
            if (kind == MouseMove)
            {
                for (int movingButton = 1; movingButton < gestures.Length; movingButton++)
                {
                    if (gestures[movingButton].Fingers != 0)
                    {
                        TrySend(movingButton, () => MoveIfNeeded(movingButton, input.Position));
                    }
                }
                return false;
            }

            int button = (int)(input.Data >> 16);
            if (button != 1 && button != 2)
            {
                return false;
            }

            if (kind == XButtonDown)
            {
                if (paused && capturedButtons[button] == Capture.Owned)
                {
                    return true;
                }
                // A fresh physical down replaces a gesture that missed its release.
                ResetGesture(button);
                capturedButtons[button] = Capture.None;
                directActions[button] = null;
                AppSettings settings = getSettings();
                ButtonBinding binding = button == 1 ? settings.ButtonFour : settings.ButtonFive;
                if (paused || settings.RequiresReload || settings.RequiresRepair || binding.Mode == ButtonMode.PassThrough)
                {
                    return false;
                }

                capturedButtons[button] = Capture.Owned;
                if (binding.Mode == ButtonMode.Action)
                {
                    directActions[button] = binding.Action;
                    return true;
                }
                if (swipeButton == 0)
                {
                    RefreshDesktopBounds();
                }

                GesturePress press = gestures[button];
                int fingers = binding.Mode == ButtonMode.ThreeFingers ? 3 : 4;
                press.Fingers = fingers;
                press.Position = input.Position;
                press.State.Press(input.Position, input.Time, direction => settings.GetSwipe(fingers, direction), settings.SwipeDistance,
                    shortPressAction: binding.ShortPressAction);
                if (IsDesktopEdge(input.Position))
                {
                    press.State.SuppressTap();
                }
                return true;
            }

            bool captured = capturedButtons[button] != Capture.None;
            capturedButtons[button] = Capture.None;
            MouseAction directAction = directActions[button];
            directActions[button] = null;
            if (directAction != null)
            {
                runAction(directAction);
            }
            else if (gestures[button].Fingers != 0)
            {
                TrySend(button, () =>
                {
                    GesturePress press = gestures[button];
                    MoveIfNeeded(button, input.Position);
                    GestureEvent result = press.State.Release(input.Time);
                    if (result == GestureEvent.Tap && swipeButton == 0)
                    {
                        GetTouchpad().Tap(press.Fingers);
                    }
                    else if (result == GestureEvent.EndSwipe && swipeButton == button)
                    {
                        touchpad.EndSwipe();
                    }
                    else if (result == GestureEvent.RunShortcut)
                    {
                        runAction(press.State.SelectedAction);
                    }
                });
                ResetGesture(button);
            }
            return captured;
        }

        private void MoveIfNeeded(int button, Point position)
        {
            GesturePress press = gestures[button];
            if (position == press.Position)
            {
                return;
            }
            press.Position = position;
            if (IsDesktopEdge(position))
            {
                press.State.SuppressTap();
            }
            GestureEvent result = press.State.Move(position, out Point offset);
            if (result == GestureEvent.StartSwipe && swipeButton == 0)
            {
                swipeButton = button;
                GetTouchpad().BeginSwipe(press.Fingers);
            }
            if (swipeButton == button && result is GestureEvent.StartSwipe or GestureEvent.MoveSwipe)
            {
                touchpad.MoveSwipe(offset);
            }
        }

        private void RefreshDesktopBounds()
        {
            displays = getDisplayBounds();
            if (displays.Length == 0)
            {
                displays = new[] { SystemInformation.VirtualScreen };
            }
            Rectangle current = displays[0];
            for (int index = 1; index < displays.Length; index++)
            {
                current = Rectangle.Union(current, displays[index]);
            }
            if (desktop != current)
            {
                touchpad?.Dispose();
                touchpad = null;
                desktop = current;
            }
        }

        private SyntheticTouchpad GetTouchpad()
        {
            return touchpad ??= new SyntheticTouchpad(desktop.Size);
        }

        private bool IsDesktopEdge(Point position)
        {
            return !ContainsDisplayPixel(position.X, position.Y)
                || !ContainsDisplayPixel(position.X - 1, position.Y)
                || !ContainsDisplayPixel(position.X + 1, position.Y)
                || !ContainsDisplayPixel(position.X, position.Y - 1)
                || !ContainsDisplayPixel(position.X, position.Y + 1);
        }

        private bool ContainsDisplayPixel(int x, int y)
        {
            foreach (Rectangle display in displays)
            {
                if (display.Contains(x, y))
                {
                    return true;
                }
            }
            return false;
        }

        public void CancelGesture()
        {
            for (int button = 1; button < capturedButtons.Length; button++)
            {
                if (capturedButtons[button] == Capture.Owned)
                {
                    // The release may happen on the lock screen; a fresh down can take ownership again.
                    capturedButtons[button] = Capture.Interrupted;
                }
                ResetGesture(button);
            }
            Array.Clear(directActions);
        }

        public bool HasCapturedPress => capturedButtons[1] == Capture.Owned || capturedButtons[2] == Capture.Owned;

        private void ResetGesture(int button)
        {
            GesturePress press = gestures[button];
            press.Fingers = 0;
            press.State.Cancel();
            if (swipeButton == button)
            {
                swipeButton = 0;
                touchpad?.CancelSwipe();
            }
        }

        public void SetPaused(bool value)
        {
            paused = value;
            if (paused)
            {
                // Keep ownership of the pending releases while clearing their actions.
                Array.Clear(directActions);
                ResetGesture(1);
                ResetGesture(2);
            }
        }

        private void TrySend(int button, Action send)
        {
            try
            {
                send();
            }
            catch (Exception error) when (error is Win32Exception or EntryPointNotFoundException)
            {
                ResetGesture(button);
                if (swipeButton == 0)
                {
                    touchpad?.Dispose();
                    touchpad = null;
                }
                reportFailure(error);
            }
        }

        public void Dispose()
        {
            deviceNotifications?.Dispose();
            if (hook != IntPtr.Zero)
            {
                UnhookWindowsHookEx(hook);
                hook = IntPtr.Zero;
            }
            if (touchpad != null)
            {
                touchpad.Dispose();
                touchpad = null;
            }
        }

        private sealed class GesturePress
        {
            public readonly GestureState State = new GestureState();
            public int Fingers;
            public Point Position;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MouseEvent
        {
            public Point Position;
            public uint Data, Flags, Time;
            public UIntPtr ExtraInfo;
        }

        private delegate IntPtr HookProcedure(int code, IntPtr message, IntPtr data);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int type, HookProcedure callback, IntPtr module, uint thread);

        [DllImport("user32.dll")]
        private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr data);

        [DllImport("user32.dll")]
        private static extern bool UnhookWindowsHookEx(IntPtr hook);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr GetModuleHandle(string name);
    }

    internal sealed class MouseDeviceNotifications : System.Windows.Forms.NativeWindow, IDisposable
    {
        private const int InputDeviceChange = 0x00FE;
        private const int DeviceRemoved = 2;
        private static readonly IntPtr MessageOnlyWindow = new IntPtr(-3);
        private const uint Notify = 0x2000;
        private const uint Remove = 0x0001;
        private static readonly uint DeviceSize = (uint)Marshal.SizeOf<RawInputDevice>();
        private readonly Action onRemoved;

        public MouseDeviceNotifications(Action onRemoved)
        {
            this.onRemoved = onRemoved;
            CreateHandle(new CreateParams { Parent = MessageOnlyWindow });
            var mouse = new RawInputDevice { UsagePage = 1, Usage = 2, Flags = Notify, Target = Handle };
            if (!RegisterRawInputDevices(ref mouse, 1, DeviceSize))
            {
                int error = Marshal.GetLastWin32Error();
                DestroyHandle();
                throw new Win32Exception(error, "Could not listen for mouse disconnection.");
            }
        }

        protected override void WndProc(ref Message message)
        {
            if (message.Msg == InputDeviceChange && message.WParam == new IntPtr(DeviceRemoved))
            {
                onRemoved();
                message.Result = IntPtr.Zero;
                return;
            }
            base.WndProc(ref message);
        }

        public void Dispose()
        {
            if (Handle != IntPtr.Zero)
            {
                var mouse = new RawInputDevice { UsagePage = 1, Usage = 2, Flags = Remove };
                RegisterRawInputDevices(ref mouse, 1, DeviceSize);
                DestroyHandle();
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RawInputDevice
        {
            public ushort UsagePage;
            public ushort Usage;
            public uint Flags;
            public IntPtr Target;
        }

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool RegisterRawInputDevices(ref RawInputDevice devices, uint count, uint size);
    }
}
