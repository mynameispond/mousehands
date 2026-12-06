using System;
using System.ComponentModel;
using System.Drawing;
using System.Runtime.InteropServices;

namespace MouseHands
{
    internal sealed class SyntheticTouchpad : IDisposable
    {
        private const uint Touchpad = 5;
        private const uint Confidence = 0x4000;
        private const uint Contact = Confidence | 0x2 | 0x4;
        private const int FingerSpacing = 750;
        private const int MotionScale = 30;
        private const int SurfaceMargin = 1300;

        private readonly PointerTypeInfo[] contacts = new PointerTypeInfo[4];
        private readonly Size surface;
        private IntPtr device;
        private int fingers;
        private Point lastOffset;

        public SyntheticTouchpad(Size desktop)
        {
            surface = SurfaceSize(desktop);
            CreateDevice();
        }

        private void CreateDevice()
        {
            var options = new DeviceParameters
            {
                Type = Touchpad,
                MaxCount = 4,
                FeedbackMode = 3,
                Width = (uint)surface.Width,
                Height = (uint)surface.Height,
                Options = 3 // SDCO_PHYSICAL_SIZE | SDCO_TOUCHPAD_GESTURE_ONLY
            };
            device = CreateSyntheticPointerDevice2(ref options);
            if (device == IntPtr.Zero)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not create the Windows synthetic touchpad.");
            }
        }

        public void Tap(int count)
        {
            if (device == IntPtr.Zero)
            {
                CreateDevice();
            }
            const uint ThreeFingerTap = 0;
            const uint FourFingerTap = 3;
            if (!InjectTouchpadAction(device, count == 3 ? ThreeFingerTap : FourFingerTap))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Windows rejected the touchpad tap.");
            }
        }

        public void BeginSwipe(int count)
        {
            if (device == IntPtr.Zero)
            {
                CreateDevice();
            }
            fingers = count;
            SendFrame(Point.Empty, Contact);
        }

        public void MoveSwipe(Point offset)
        {
            SendFrame(offset, Contact);
        }

        public void EndSwipe()
        {
            if (fingers > 0)
            {
                SendFrame(lastOffset, Confidence);
                fingers = 0;
            }
        }

        private void SendFrame(Point offset, uint flags)
        {
            int spread = (fingers - 1) * FingerSpacing / 2;
            Point center = ContactCenter(offset, surface);
            for (int index = 0; index < fingers; index++)
            {
                contacts[index].Type = Touchpad;
                contacts[index].Touch.Pointer.Id = (uint)index;
                contacts[index].Touch.Pointer.Flags = flags;
                contacts[index].Touch.Pointer.HimetricLocation = new Point(center.X - spread + index * FingerSpacing, center.Y);
            }

            if (!InjectSyntheticPointerInput(device, contacts, (uint)fingers))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Windows rejected the touchpad swipe.");
            }
            lastOffset = offset;
        }

        internal static Size SurfaceSize(Size desktop)
        {
            // Start in the center with room to move across the desktop in either direction.
            return new Size(
                Math.Max(10000, 2 * (SurfaceMargin + desktop.Width * MotionScale)),
                Math.Max(6000, 2 * (SurfaceMargin + desktop.Height * MotionScale)));
        }

        internal static Point ContactCenter(Point offset, Size surface)
        {
            return new Point(
                (int)Math.Max(SurfaceMargin, Math.Min(surface.Width - SurfaceMargin, surface.Width / 2L + (long)offset.X * MotionScale)),
                (int)Math.Max(SurfaceMargin, Math.Min(surface.Height - SurfaceMargin, surface.Height / 2L + (long)offset.Y * MotionScale)));
        }

        public void CancelSwipe()
        {
            if (fingers != 0)
            {
                Dispose();
                fingers = 0;
            }
        }

        public void Dispose()
        {
            if (device != IntPtr.Zero)
            {
                DestroySyntheticPointerDevice(device);
                device = IntPtr.Zero;
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DeviceParameters
        {
            public uint Type, MaxCount, FeedbackMode;
            public IntPtr Monitor;
            public uint Width, Height, Options;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PointerInfo
        {
            public uint PointerType, Id, FrameId, Flags;
            public IntPtr SourceDevice, Target;
            public Point PixelLocation, HimetricLocation, PixelLocationRaw, HimetricLocationRaw;
            public uint Time, HistoryCount;
            public int InputData;
            public uint KeyStates;
            public ulong PerformanceCount;
            public uint ButtonChangeType;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PointerTouchInfo
        {
            public PointerInfo Pointer;
            public uint Flags, Mask;
            public Rectangle Contact, ContactRaw;
            public uint Orientation, Pressure;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PointerTypeInfo
        {
            public uint Type;
            public PointerTouchInfo Touch;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr CreateSyntheticPointerDevice2(ref DeviceParameters parameters);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool InjectSyntheticPointerInput(IntPtr device, [In] PointerTypeInfo[] frames, uint count);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool InjectTouchpadAction(IntPtr device, uint action);

        [DllImport("user32.dll")]
        private static extern void DestroySyntheticPointerDevice(IntPtr device);
    }
}
