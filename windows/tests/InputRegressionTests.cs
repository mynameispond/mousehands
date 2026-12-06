using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using MouseHands;

internal static class InputRegressionTests
{
    private const int Move = 0x0200;
    private const int ButtonDown = 0x020B;
    private const int ButtonUp = 0x020C;

    internal static void FreshPressRecoversWithoutPreviousRelease()
    {
        var input = new InputHarness();
        input.Send(ButtonDown, 200, 100);
        input.Send(Move, 260, 200);
        // The first press loses its release. A new physical down must start a new gesture.
        input.Send(ButtonDown, 260, 600);
        input.Send(ButtonUp, 260, 650);
        input.Expect("copy");
    }

    internal static void HotPlugUpdatesDesktopBounds()
    {
        var input = new InputHarness();
        input.Send(ButtonDown, 1200, 100);
        input.Send(ButtonUp, 1200, 150);
        input.Expect("copy");
        input.Desktop = new Rectangle(0, 0, 3840, 1080);
        input.Send(ButtonDown, 2200, 200);
        input.Send(ButtonUp, 2200, 250);
        input.Expect("copy");
    }

    internal static void StaggeredDisplaysSuppressTapsOnlyAtExposedEdges()
    {
        var input = new InputHarness
        {
            Desktop = new Rectangle(0, 0, 3840, 1680),
            Displays = new[] { new Rectangle(0, 0, 1920, 1080), new Rectangle(1920, 600, 1920, 1080) }
        };
        input.Send(ButtonDown, 1919, 100, y: 200);
        input.Send(ButtonUp, 1919, 150, y: 200);
        input.Expect("");

        input.Send(ButtonDown, 1919, 200, y: 800);
        input.Send(ButtonUp, 1919, 250, y: 800);
        input.Expect("copy");

        input.Send(ButtonDown, 1918, 300, y: 200);
        input.Send(Move, 1919, 320, y: 200);
        input.Send(ButtonUp, 1919, 350, y: 200);
        input.Expect("");
    }

    internal static void MouseRemovalDisarmsGesture()
    {
        var input = new InputHarness();
        using var notifications = new MouseDeviceNotifications(input.Cancel);
        input.Send(ButtonDown, 200, 100);
        input.Send(Move, 260, 200);
        SendMessage(notifications.Handle, 0x00FE, new IntPtr(2), IntPtr.Zero);
        if (!input.Send(ButtonUp, 260, 250))
        {
            throw new InvalidOperationException("A release for a cancelled press must be consumed.");
        }
        input.Expect("");
        input.Send(ButtonDown, 260, 300);
        input.Send(ButtonUp, 260, 350);
        input.Expect("copy");
    }

    internal static void OverlappingDirectActionsRunOnTheirOwnRelease()
    {
        var input = new InputHarness();
        input.Settings.ButtonFour.Mode = ButtonMode.Action;
        input.Settings.ButtonFour.Action = new MouseAction("copy");
        input.Settings.ButtonFive.Mode = ButtonMode.Action;
        input.Settings.ButtonFive.Action = new MouseAction("paste");

        input.Send(ButtonDown, 200, 100);
        input.Send(ButtonDown, 200, 120, button: 2);
        input.Expect("");
        input.Send(ButtonUp, 200, 140);
        input.Expect("copy");
        input.Send(ButtonUp, 200, 200, button: 2);
        input.Expect("paste");
    }

    internal static void OverlappingGestureTapsRunOnTheirOwnRelease()
    {
        var input = new InputHarness();
        input.Settings.ButtonFive.ShortPressAction = new MouseAction("paste");
        input.Send(ButtonDown, 200, 100);
        input.Send(ButtonDown, 202, 120, button: 2);
        input.Send(ButtonUp, 202, 140, button: 2);
        input.Expect("paste");
        input.Send(ButtonUp, 202, 160);
        input.Expect("copy");
    }

    internal static void SwipeAndOverlappingTapUseTheirOwnStartPositions()
    {
        var input = new InputHarness();
        input.Settings.ButtonFive.ShortPressAction = new MouseAction("volume.mute");
        input.Send(ButtonDown, 200, 100);
        input.Send(Move, 260, 150);
        input.Send(ButtonDown, 260, 170, button: 2);
        input.Send(ButtonUp, 265, 190, button: 2);
        input.Expect("volume.mute");
        input.Send(ButtonUp, 265, 200);
        input.Expect("paste");
    }

    internal static void SettingsThatRequireReloadLeaveBothButtonsAlone()
    {
        var input = new InputHarness();
        input.Settings.RequiresReload = true;
        if (input.Send(ButtonDown, 200, 100) || input.Send(ButtonUp, 200, 150) ||
            input.Send(ButtonDown, 200, 200, button: 2) || input.Send(ButtonUp, 200, 250, button: 2))
        {
            throw new InvalidOperationException("Buttons should pass through until settings can be loaded.");
        }
        input.Expect("");
        input.Settings.RequiresReload = false;
        input.Send(ButtonDown, 200, 300);
        input.Send(ButtonUp, 200, 350);
        input.Expect("copy");
    }

    internal static void DamagedSettingsLeaveBothButtonsAloneUntilSaved()
    {
        CheckRepair(AppSettingsStore.FileName, "{");
        CheckRepair("shortcuts.txt", "invalid shortcut");

        static void CheckRepair(string fileName, string content)
        {
            DirectoryInfo directory = Directory.CreateTempSubdirectory("MouseHands-damaged-input-");
            try
            {
                File.WriteAllText(Path.Combine(directory.FullName, fileName), content);
                var settings = AppSettingsStore.Load(directory.FullName, out string warning).Copy();
                if (warning == null)
                {
                    throw new InvalidOperationException("An invalid settings file should be reported.");
                }
                var input = new InputHarness(settings);
                if (input.Send(ButtonDown, 200, 100) || input.Send(ButtonUp, 200, 150) ||
                    input.Send(ButtonDown, 200, 200, button: 2) || input.Send(ButtonUp, 200, 250, button: 2))
                {
                    throw new InvalidOperationException($"Buttons should pass through while {fileName} needs repair.");
                }
                input.Expect("");

                settings.ButtonFour.ShortPressAction = new MouseAction("copy");
                AppSettingsStore.Save(directory.FullName, settings);
                input.Send(ButtonDown, 200, 300);
                input.Send(ButtonUp, 200, 350);
                input.Expect("copy");
            }
            finally
            {
                foreach (FileInfo file in directory.EnumerateFiles())
                {
                    file.Delete();
                }
                directory.Delete();
            }
        }
    }

    internal static void FreshPressRecoversAfterPause()
    {
        var input = new InputHarness();
        input.Send(ButtonDown, 200, 100);
        input.Send(Move, 260, 150);
        input.Pause(true);
        input.Pause(false);
        input.Send(ButtonDown, 260, 200);
        input.Send(ButtonUp, 260, 250);
        input.Expect("copy");
    }

    internal static void PauseCancelsPendingDirectAction()
    {
        var input = new InputHarness();
        input.Settings.ButtonFive.Mode = ButtonMode.Action;
        input.Settings.ButtonFive.Action = new MouseAction("paste");
        input.Send(ButtonDown, 200, 100, button: 2);
        input.Pause(true);
        input.Pause(false);
        if (!input.Send(ButtonUp, 200, 150, button: 2))
        {
            throw new InvalidOperationException("The release of a captured direct action must be consumed.");
        }
        input.Expect("");
        input.Send(ButtonDown, 200, 200, button: 2);
        input.Send(ButtonUp, 200, 250, button: 2);
        input.Expect("paste");
    }

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern IntPtr SendMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam);

    private sealed class InputHarness
    {
        private const BindingFlags Hidden = BindingFlags.NonPublic | BindingFlags.Instance;
        private static readonly Type HookType = typeof(MouseHook);
        private static readonly Type EventType = HookType.GetNestedType("MouseEvent", BindingFlags.NonPublic);
        private static readonly MethodInfo Dispatch = HookType.GetMethod("HandlePhysicalMouse", Hidden);
        private readonly MouseHook hook = (MouseHook)RuntimeHelpers.GetUninitializedObject(HookType);
        private readonly List<string> actions = new();

        public AppSettings Settings { get; }
        public Rectangle Desktop { get; set; } = new Rectangle(0, 0, 1920, 1080);
        public Rectangle[] Displays { get; set; }

        public InputHarness(AppSettings settings = null)
        {
            Settings = settings ?? new AppSettings();
            if (settings == null)
            {
                Settings.ButtonFour.ShortPressAction = new MouseAction("copy");
                Settings.SetSwipe(3, SwipeDirection.Right, new MouseAction("paste"));
            }

            // Exercise the callback without installing a global Windows hook on the test machine.
            Set("desktop", Desktop);
            Type pressType = HookType.GetNestedType("GesturePress", BindingFlags.NonPublic);
            Array gestures = Array.CreateInstance(pressType, 3);
            gestures.SetValue(Activator.CreateInstance(pressType, nonPublic: true), 1);
            gestures.SetValue(Activator.CreateInstance(pressType, nonPublic: true), 2);
            Set("gestures", gestures);
            Set("directActions", new MouseAction[3]);
            Set("capturedButtons", Array.CreateInstance(HookType.GetNestedType("Capture", BindingFlags.NonPublic), 3));
            Set("getSettings", (Func<AppSettings>)(() => Settings));
            Set("runAction", (Action<MouseAction>)(action => actions.Add(action.Id)));
            Set("reportFailure", (Action<Exception>)(error => throw error));
            Set("getDisplayBounds", (Func<Rectangle[]>)(() => Displays ?? new[] { Desktop }));
        }

        public void Cancel() => hook.CancelGesture();

        public void Pause(bool value) => hook.SetPaused(value);

        public bool Send(int kind, int x, uint time, uint button = 1, int y = 500)
        {
            var input = Activator.CreateInstance(EventType);
            EventType.GetField("Position").SetValue(input, new Point(x, y));
            EventType.GetField("Data").SetValue(input, button << 16);
            EventType.GetField("Time").SetValue(input, time);
            return (bool)Dispatch.Invoke(hook, new[] { (object)kind, input });
        }

        public void Expect(string expected)
        {
            string sent = string.Join(",", actions);
            if (sent != expected)
            {
                throw new InvalidOperationException($"Expected '{expected}' but received '{sent}'.");
            }
            actions.Clear();
        }

        private void Set(string name, object value) => HookType.GetField(name, Hidden).SetValue(hook, value);
    }
}
