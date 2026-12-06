using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using MouseHands;
using Microsoft.Win32;
using Shortcut = MouseHands.Shortcut;

internal static class GestureTests
{
    private static void Equal<T>(T expected, T actual)
    {
        if (!object.Equals(expected, actual))
        {
            throw new Exception("Expected " + expected + ", got " + actual);
        }
    }

    private static int Main()
    {
        Action[] cases = { SmallJitterIsATap, ExactBoundaryIsATap,
            LongPressDoesNothing, DiagonalStartsSwipe, AllDirectionsArePreserved,
            ReturningToOriginDoesNotTap, LongHoldCanStillStartSwipe,
            ConsecutiveGesturesReset, TimeWrapKeepsShortTap, LongDiagonalsKeepBothAxes,
            ClippedMotionDoesNotTap, CancelDisarmsGesture, ClippedMotionCanStillDrag,
            EightDirections, ShortcutFiresOnceOnRelease, UnassignedDirectionKeepsNativeSwipe,
            CancelledShortcutDoesNotFire, ShortcutSettingsRoundTrip, InvalidBindingsAreRejected,
            ShortcutKeepsHeldModifiers, DefaultSwipeStartsAt45, ShortDragDoesNotTapAfterReturning,
            ShortDragDoesNotRunShortcut, CustomSwipeDistanceStartsAt150,
            MinimumDistanceKeepsTapBoundary, SwipeDistanceRoundTrip, InvalidSwipeDistanceIsRejected,
            ActionSequenceParsesSeveralChords, InvalidActionDataIsRejected, ActionCatalogBuiltinsAreValid,
            ExistingPreferencesMigrateWithoutChangingFiles, NewSettingsKeepDirectAndSwipeActions,
            DirectButtonDoesNotUseGestureDistance, RepairKeepsOriginalSettings, TemporaryReadFailureCannotOverwriteSettings,
            PartialSequenceReleasesOnlyOutstandingKeys,
            ShortPressRunsOnceAtOneSecond, ShortPressIsIndependentOfSwipe, ShortPressCanBeDisabled,
            SettingsKeepDistinctShortPressActions, ExistingSettingsDefaultToWindowsTaps,
            InputRegressionTests.FreshPressRecoversWithoutPreviousRelease, InputRegressionTests.HotPlugUpdatesDesktopBounds,
            InputRegressionTests.MouseRemovalDisarmsGesture,
            InputRegressionTests.OverlappingDirectActionsRunOnTheirOwnRelease,
            InputRegressionTests.FreshPressRecoversAfterPause,
            InputRegressionTests.PauseCancelsPendingDirectAction, ConfirmedMissingStartupCanBeReplaced,
            InputRegressionTests.OverlappingGestureTapsRunOnTheirOwnRelease,
            InputRegressionTests.SwipeAndOverlappingTapUseTheirOwnStartPositions,
            InputRegressionTests.SettingsThatRequireReloadLeaveBothButtonsAlone,
            InputRegressionTests.DamagedSettingsLeaveBothButtonsAloneUntilSaved,
            SettingsSaveRejectsChangedFile, FirstSaveRejectsChangedLegacySettings,
            InputRegressionTests.StaggeredDisplaysSuppressTapsOnlyAtExposedEdges };
        int failures = 0;
        foreach (Action test in cases)
        {
            try
            {
                test();
                Console.WriteLine("PASS " + test.Method.Name);
            }
            catch (Exception error)
            {
                Console.WriteLine("FAIL " + test.Method.Name + " - " + error.Message);
                failures++;
            }
        }
        return failures == 0 ? 0 : 1;
    }

    private static void FirstSaveRejectsChangedLegacySettings()
    {
        DirectoryInfo dir = Directory.CreateTempSubdirectory("MouseHands-legacy-conflict-");
        string path = Path.Combine(dir.FullName, AppSettingsStore.FileName);
        string distance = Path.Combine(dir.FullName, "swipe-distance.txt");
        string shortcuts = Path.Combine(dir.FullName, "shortcuts.txt");
        try
        {
            SwipeDistance.Save(distance, 55);
            var draft = AppSettingsStore.Load(dir.FullName, out _).Copy();
            SwipeDistance.Save(distance, 95);
            ExpectRejected(draft);

            draft = AppSettingsStore.Load(dir.FullName, out _).Copy();
            var bindings = new ShortcutSettings();
            bindings.Set(3, SwipeDirection.Left, new Shortcut(ShortcutModifiers.Control, Keys.T));
            bindings.Save(shortcuts);
            ExpectRejected(draft);

            draft = AppSettingsStore.Load(dir.FullName, out _).Copy();
            draft.ButtonFour.ShortPressAction = new MouseAction("copy");
            AppSettingsStore.Save(dir.FullName, draft);
            var imported = AppSettingsStore.Load(dir.FullName, out _);
            Equal(95, imported.SwipeDistance);
            Equal("keys", imported.GetSwipe(3, SwipeDirection.Left).Id);

            File.Delete(shortcuts);
            imported.SwipeDistance = 85;
            AppSettingsStore.Save(dir.FullName, imported);
            Equal(85, AppSettingsStore.Load(dir.FullName, out _).SwipeDistance);
        }
        finally
        {
            File.Delete(distance);
            File.Delete(shortcuts);
            File.Delete(path);
            dir.Delete();
        }

        void ExpectRejected(AppSettings stale)
        {
            try { AppSettingsStore.Save(dir.FullName, stale); }
            catch (InvalidOperationException)
            {
                Equal(false, File.Exists(path));
                return;
            }
            throw new Exception("A draft from outdated legacy settings was saved.");
        }
    }

    private static void SettingsSaveRejectsChangedFile()
    {
        DirectoryInfo directory = Directory.CreateTempSubdirectory("MouseHands-save-conflict-");
        string path = Path.Combine(directory.FullName, AppSettingsStore.FileName);
        try
        {
            var draft = AppSettingsStore.Load(directory.FullName, out _);
            var external = new AppSettings();
            external.ButtonFive.ShortPressAction = new MouseAction("paste");
            AppSettingsStore.Save(directory.FullName, external);
            RejectStaleSave(draft);

            draft = AppSettingsStore.Load(directory.FullName, out _).Copy();
            draft.SwipeDistance = 70;
            AppSettingsStore.Save(directory.FullName, draft);
            draft.SwipeDistance = 80;
            AppSettingsStore.Save(directory.FullName, draft);

            external = AppSettingsStore.Load(directory.FullName, out _);
            external.SwipeDistance = 90;
            AppSettingsStore.Save(directory.FullName, external);
            RejectStaleSave(draft.Copy());

            var reloaded = AppSettingsStore.Load(directory.FullName, out _);
            Equal(90, reloaded.SwipeDistance);
            Equal("paste", reloaded.ButtonFive.ShortPressAction.Id);
            File.Delete(path);
            RejectStaleSave(reloaded);
            Equal(false, File.Exists(path));
        }
        finally
        {
            File.Delete(path);
            directory.Delete();
        }

        void RejectStaleSave(AppSettings stale)
        {
            try { AppSettingsStore.Save(directory.FullName, stale); }
            catch (InvalidOperationException) { return; }
            throw new Exception("A draft with an outdated source file was saved.");
        }
    }

    private static void ConfirmedMissingStartupCanBeReplaced()
    {
        const string runPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        string key = @"Software\MouseHands-Test-" + Guid.NewGuid().ToString("N");
        DirectoryInfo directory = Directory.CreateTempSubdirectory("MouseHands-startup-");
        string oldFolder = Directory.CreateDirectory(Path.Combine(directory.FullName, "portable")).FullName;
        string older = Path.Combine(oldFolder, "MouseHands.exe");
        string current = Path.Combine(directory.FullName, "MouseHands.exe");
        try
        {
            using var root = Registry.CurrentUser.CreateSubKey(key);
            WindowsStartup.SetEnabled(root, older, true);
            Equal(true, WindowsStartup.IsEnabled(root, older));
            string entry = WindowsStartup.GetMissingEntry(root, current);
            Equal($"\"{older}\" --background", entry);

            ExpectRejected(() => WindowsStartup.SetEnabled(root, current, true));
            File.WriteAllText(older, "Existing executable path");
            Equal<string>(null, WindowsStartup.GetMissingEntry(root, current));
            ExpectRejected(() => WindowsStartup.SetEnabled(root, current, true, entry));
            File.Delete(older);

            using var run = root.OpenSubKey(runPath, writable: true);
            const string unrelated = "\"C:\\Other\\OtherApp.exe\" --background";
            run.SetValue("MouseHands", unrelated);
            Equal<string>(null, WindowsStartup.GetMissingEntry(root, current));
            ExpectRejected(() => WindowsStartup.SetEnabled(root, current, true, entry));
            Equal(unrelated, run.GetValue("MouseHands") as string);

            run.SetValue("MouseHands", entry);
            WindowsStartup.SetEnabled(root, current, true, entry);
            Equal(true, WindowsStartup.IsEnabled(root, current));
            Equal($"\"{current}\" --background", run.GetValue("MouseHands") as string);
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(key, throwOnMissingSubKey: false);
            File.Delete(older);
            Directory.Delete(oldFolder);
            directory.Delete();
        }

        static void ExpectRejected(Action attempt)
        {
            try { attempt(); }
            catch (InvalidOperationException) { return; }
            throw new Exception("The startup entry should have been preserved.");
        }
    }

    private static void SmallJitterIsATap()
    {
        var state = new GestureState();
        Point offset;
        state.Press(new Point(100, 100), 100);
        Equal(GestureEvent.None, state.Move(new Point(102, 99), out offset));
        Equal(GestureEvent.Tap, state.Release(150));
    }

    private static void ExactBoundaryIsATap()
    {
        var state = new GestureState();
        Point offset;
        state.Press(Point.Empty, 0);
        Equal(GestureEvent.None, state.Move(new Point(9, 12), out offset));
        Equal(GestureEvent.Tap, state.Release(1000));
    }

    private static void LongPressDoesNothing()
    {
        var state = new GestureState();
        state.Press(Point.Empty, 5);
        Equal(GestureEvent.None, state.Release(1006));
    }

    private static void DiagonalStartsSwipe()
    {
        var state = new GestureState();
        Point offset;
        state.Press(new Point(50, 50), 0);
        Equal(GestureEvent.StartSwipe, state.Move(new Point(23, 86), out offset));
        Equal(new Point(-27, 36), offset);
    }

    private static void AllDirectionsArePreserved()
    {
        Point[] directions = { new Point(45, 0), new Point(0, 45),
            new Point(-45, 0), new Point(0, -45), new Point(32, 32),
            new Point(-32, 32), new Point(-32, -32), new Point(32, -32) };
        foreach (Point direction in directions)
        {
            var state = new GestureState();
            Point offset;
            state.Press(Point.Empty, 0);
            Equal(GestureEvent.StartSwipe, state.Move(direction, out offset));
            Equal(direction, offset);
            Equal(GestureEvent.EndSwipe, state.Release(50));
        }
    }

    private static void ReturningToOriginDoesNotTap()
    {
        var state = new GestureState();
        Point offset;
        state.Press(Point.Empty, 0);
        Equal(GestureEvent.StartSwipe, state.Move(new Point(45, 0), out offset));
        Equal(GestureEvent.MoveSwipe, state.Move(Point.Empty, out offset));
        Equal(Point.Empty, offset);
        Equal(GestureEvent.EndSwipe, state.Release(70));
    }

    private static void LongHoldCanStillStartSwipe()
    {
        var state = new GestureState();
        Point offset;
        state.Press(Point.Empty, 0);
        Equal(GestureEvent.StartSwipe, state.Move(new Point(0, 45), out offset));
        Equal(GestureEvent.EndSwipe, state.Release(1600));
    }

    private static void ConsecutiveGesturesReset()
    {
        var state = new GestureState();
        Point offset;
        Equal(GestureEvent.None, state.Release(0));
        state.Press(Point.Empty, 10);
        Equal(GestureEvent.StartSwipe, state.Move(new Point(45, 0), out offset));
        Equal(GestureEvent.EndSwipe, state.Release(100));
        Equal(GestureEvent.None, state.Release(101));
        state.Press(new Point(20, 20), 200);
        Equal(GestureEvent.Tap, state.Release(240));
    }

    private static void TimeWrapKeepsShortTap()
    {
        var state = new GestureState();
        state.Press(Point.Empty, uint.MaxValue - 25);
        Equal(GestureEvent.Tap, state.Release(50));
    }

    private static void LongDiagonalsKeepBothAxes()
    {
        Size surface = SyntheticTouchpad.SurfaceSize(new Size(5120, 1440));
        Point first = SyntheticTouchpad.ContactCenter(new Point(80, 120), surface);
        Point second = SyntheticTouchpad.ContactCenter(new Point(120, 180), surface);
        Equal(new Point(1200, 1800), new Point(second.X - first.X, second.Y - first.Y));
        Point center = SyntheticTouchpad.ContactCenter(Point.Empty, surface);
        Point farCorner = SyntheticTouchpad.ContactCenter(new Point(-5119, -1439), surface);
        Equal(new Point(-153570, -43170), new Point(farCorner.X - center.X, farCorner.Y - center.Y));
    }

    private static void ClippedMotionDoesNotTap()
    {
        var state = new GestureState();
        Point offset;
        state.Press(Point.Empty, 0);
        Equal(GestureEvent.None, state.Move(new Point(10, 0), out offset));
        state.SuppressTap();
        Equal(GestureEvent.None, state.Release(150));
    }

    private static void CancelDisarmsGesture()
    {
        var state = new GestureState();
        Point offset;
        state.Press(Point.Empty, 0);
        state.Cancel();
        Equal(GestureEvent.None, state.Move(new Point(30, 0), out offset));
        Equal(GestureEvent.None, state.Release(50));
    }

    private static void ClippedMotionCanStillDrag()
    {
        var state = new GestureState();
        Point offset;
        state.Press(Point.Empty, 0);
        state.SuppressTap();
        Equal(GestureEvent.StartSwipe, state.Move(new Point(0, 45), out offset));
        Equal(GestureEvent.EndSwipe, state.Release(50));
    }

    private static void EightDirections()
    {
        var vectors = new[] { new Point(0, -22), new Point(20, -18), new Point(22, 3),
            new Point(18, 20), new Point(1, 22), new Point(-19, 20),
            new Point(-22, 3), new Point(-19, -20) };
        var directions = new[] { SwipeDirection.Up, SwipeDirection.UpRight, SwipeDirection.Right,
            SwipeDirection.DownRight, SwipeDirection.Down, SwipeDirection.DownLeft,
            SwipeDirection.Left, SwipeDirection.UpLeft };
        for (int index = 0; index < vectors.Length; index++)
        {
            Equal(directions[index], SwipeDirections.FromOffset(vectors[index]));
        }
    }

    private static void ShortcutFiresOnceOnRelease()
    {
        var binding = new MouseAction("keys", "Ctrl+T");
        var state = new GestureState();
        Point offset;
        state.Press(Point.Empty, 0, direction => direction == SwipeDirection.Right ? binding : new MouseAction("native"));
        Equal(GestureEvent.None, state.Move(new Point(45, 0), out offset));
        Equal(GestureEvent.None, state.Move(new Point(-60, 0), out offset));
        Equal(GestureEvent.RunShortcut, state.Release(160));
        Equal(binding, state.SelectedAction);
        Equal(GestureEvent.None, state.Release(161));
    }

    private static void UnassignedDirectionKeepsNativeSwipe()
    {
        var state = new GestureState();
        Point offset;
        state.Press(Point.Empty, 0, direction => new MouseAction("native"));
        Equal(GestureEvent.StartSwipe, state.Move(new Point(-45, 0), out offset));
        Equal(GestureEvent.MoveSwipe, state.Move(new Point(-60, 0), out offset));
        Equal(GestureEvent.EndSwipe, state.Release(160));
    }

    private static void CancelledShortcutDoesNotFire()
    {
        var state = new GestureState();
        Point offset;
        state.Press(Point.Empty, 0, direction => new MouseAction("keys", "Alt+Left"));
        Equal(GestureEvent.None, state.Move(new Point(-45, 0), out offset));
        state.Cancel();
        Equal(GestureEvent.None, state.Release(80));
        state.Press(Point.Empty, 100, direction => new MouseAction("keys", "Alt+Left"));
        Equal(GestureEvent.Tap, state.Release(150));
    }

    private static void ShortcutSettingsRoundTrip()
    {
        string path = Path.Combine(Path.GetTempPath(), "MouseHands-test-" + Guid.NewGuid() + ".txt");
        try
        {
            var settings = ShortcutSettings.Load(path);
            var previous = new Shortcut(ShortcutModifiers.Alt, Keys.Left);
            var tab = new Shortcut(ShortcutModifiers.Control | ShortcutModifiers.Shift, Keys.T);
            Equal(default(Shortcut), settings.Get(3, SwipeDirection.Left));
            settings.Set(3, SwipeDirection.Left, previous);
            settings.Set(4, SwipeDirection.Left, tab);
            settings.Save(path);

            var loaded = ShortcutSettings.Load(path);
            Equal(previous, loaded.Get(3, SwipeDirection.Left));
            Equal(tab, loaded.Get(4, SwipeDirection.Left));
            Equal(default(Shortcut), loaded.Get(4, SwipeDirection.Right));
            loaded.Set(3, SwipeDirection.Left, default(Shortcut));
            loaded.Save(path);
            Equal(default(Shortcut), ShortcutSettings.Load(path).Get(3, SwipeDirection.Left));
            Equal(tab, ShortcutSettings.Load(path).Get(4, SwipeDirection.Left));
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static void InvalidBindingsAreRejected()
    {
        string path = Path.Combine(Path.GetTempPath(), "MouseHands-test-" + Guid.NewGuid() + ".txt");
        try
        {
            File.WriteAllLines(path, new[] { "3,0,1,65", "4,0,16,65" });
            try
            {
                ShortcutSettings.Load(path);
            }
            catch (InvalidDataException)
            {
                return;
            }
            throw new Exception("Invalid modifier flags were accepted.");
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static void ShortcutKeepsHeldModifiers()
    {
        var shortcut = new Shortcut(ShortcutModifiers.Control | ShortcutModifiers.Alt, Keys.Left);
        var input = ShortcutKeyboard.BuildInput(shortcut, ShortcutModifiers.Control);
        Equal(4, input.Length);
        Equal(Keys.Menu, (Keys)input[0].VirtualKey);
        Equal(Keys.Left, (Keys)input[1].VirtualKey);
        Equal(1u, input[1].Flags);
        Equal(3u, input[2].Flags);
        Equal(Keys.Menu, (Keys)input[3].VirtualKey);
        Equal(2u, input[3].Flags);
    }

    private static void DefaultSwipeStartsAt45()
    {
        var state = new GestureState();
        Point offset;
        state.Press(Point.Empty, 100);
        Equal(GestureEvent.None, state.Move(new Point(44, 0), out offset));
        Equal(GestureEvent.StartSwipe, state.Move(new Point(45, 0), out offset));
        Equal(GestureEvent.EndSwipe, state.Release(200));
    }

    private static void ShortDragDoesNotTapAfterReturning()
    {
        var state = new GestureState();
        Point offset;
        state.Press(Point.Empty, 100);
        Equal(GestureEvent.None, state.Move(new Point(16, 0), out offset));
        Equal(GestureEvent.None, state.Move(Point.Empty, out offset));
        Equal(GestureEvent.None, state.Release(200));
    }

    private static void ShortDragDoesNotRunShortcut()
    {
        var state = new GestureState();
        Point offset;
        state.Press(Point.Empty, 100, direction => new MouseAction("keys", "Ctrl+T"));
        Equal(GestureEvent.None, state.Move(new Point(31, 31), out offset));
        Equal(GestureEvent.None, state.Release(200));
    }

    private static void CustomSwipeDistanceStartsAt150()
    {
        var state = new GestureState();
        Point offset;
        state.Press(Point.Empty, 100, swipeDistance: 150);
        Equal(GestureEvent.None, state.Move(new Point(0, -149), out offset));
        Equal(GestureEvent.StartSwipe, state.Move(new Point(0, -150), out offset));
    }

    private static void MinimumDistanceKeepsTapBoundary()
    {
        var state = new GestureState();
        Point offset;
        state.Press(Point.Empty, 100, swipeDistance: 15);
        Equal(GestureEvent.None, state.Move(new Point(9, 12), out offset));
        Equal(GestureEvent.Tap, state.Release(200));
        state.Press(Point.Empty, 300, swipeDistance: 15);
        Equal(GestureEvent.StartSwipe, state.Move(new Point(16, 0), out offset));
    }

    private static void SwipeDistanceRoundTrip()
    {
        string path = Path.Combine(Path.GetTempPath(), "MouseHands-distance-" + Guid.NewGuid() + ".txt");
        try
        {
            Equal(45, SwipeDistance.Load(path));
            SwipeDistance.Save(path, 80);
            Equal(80, SwipeDistance.Load(path));
            SwipeDistance.Save(path, 15);
            Equal(15, SwipeDistance.Load(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static void InvalidSwipeDistanceIsRejected()
    {
        string path = Path.Combine(Path.GetTempPath(), "MouseHands-distance-" + Guid.NewGuid() + ".txt");
        try
        {
            foreach (string value in new[] { "", "14", "151", "abc" })
            {
                File.WriteAllText(path, value);
                try
                {
                    SwipeDistance.Load(path);
                }
                catch (InvalidDataException)
                {
                    continue;
                }
                throw new Exception("Invalid swipe distance was accepted: " + value);
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static void ActionSequenceParsesSeveralChords()
    {
        var sequence = ActionCatalog.ParseKeys("Ctrl+K, Ctrl+Shift+C, Win+Left, Alt+1");
        Equal(4, sequence.Length);
        Equal(new Shortcut(ShortcutModifiers.Control, Keys.K), sequence[0]);
        Equal(new Shortcut(ShortcutModifiers.Control | ShortcutModifiers.Shift, Keys.C), sequence[1]);
        Equal(new Shortcut(ShortcutModifiers.Windows, Keys.Left), sequence[2]);
        Equal(new Shortcut(ShortcutModifiers.Alt, Keys.D1), sequence[3]);
    }

    private static void InvalidActionDataIsRejected()
    {
        foreach (var action in new[] { new MouseAction("keys", "Ctrl+Ctrl+K"), new MouseAction("keys", "Ctl+Q"),
            new MouseAction("keys", "Ctrl+K,"), new MouseAction("open.url", "file:///C:/Windows/notepad.exe"),
            new MouseAction("open.file", "notepad.exe"), new MouseAction("volume.mute", "unexpected"),
            new MouseAction("unknown") })
        {
            Equal(false, ActionCatalog.TryValidate(action, true, out _));
        }
        Equal(false, ActionCatalog.TryValidate(new MouseAction("native"), false, out _));
        Equal(true, ActionCatalog.TryValidate(new MouseAction("open.url", "https://example.org/"), true, out _));
    }

    private static void ActionCatalogBuiltinsAreValid()
    {
        foreach (var option in ActionCatalog.Options)
        {
            if (option.Prompt.Length == 0)
            {
                Equal(true, ActionCatalog.TryValidate(new MouseAction(option.Id), true, out _));
            }
        }
    }

    private static void ExistingPreferencesMigrateWithoutChangingFiles()
    {
        string directory = Path.Combine(Path.GetTempPath(), "MouseHands-migration-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string shortcutPath = Path.Combine(directory, "shortcuts.txt");
            string distancePath = Path.Combine(directory, "swipe-distance.txt");
            File.WriteAllText(shortcutPath, "3,6,2,37");
            File.WriteAllText(distancePath, "82");
            var settings = AppSettingsStore.Load(directory, out string warning);
            Equal<string>(null, warning);
            Equal(82, settings.SwipeDistance);
            Equal(new MouseAction("keys", "Alt + Left"), settings.GetSwipe(3, SwipeDirection.Left));
            Equal(new MouseAction("native"), settings.GetSwipe(4, SwipeDirection.Left));
            Equal("3,6,2,37", File.ReadAllText(shortcutPath));
            Equal("82", File.ReadAllText(distancePath));
        }
        finally
        {
            File.Delete(Path.Combine(directory, "shortcuts.txt"));
            File.Delete(Path.Combine(directory, "swipe-distance.txt"));
            Directory.Delete(directory);
        }
    }

    private static void NewSettingsKeepDirectAndSwipeActions()
    {
        string directory = Path.Combine(Path.GetTempPath(), "MouseHands-settings-" + Guid.NewGuid().ToString("N"));
        try
        {
            var settings = new AppSettings { SwipeDistance = 91 };
            var draft = settings.Copy();
            draft.ButtonFour = new ButtonBinding { Mode = ButtonMode.Action, Action = new MouseAction("volume.mute") };
            draft.ButtonFive.Mode = ButtonMode.PassThrough;
            draft.SetSwipe(4, SwipeDirection.UpLeft, new MouseAction("keys", "Ctrl+K, Ctrl+C"));
            Equal(ButtonMode.ThreeFingers, settings.ButtonFour.Mode);
            Equal(new MouseAction("native"), settings.GetSwipe(4, SwipeDirection.UpLeft));
            AppSettingsStore.Save(directory, draft);

            var reopened = AppSettingsStore.Load(directory, out string warning);
            Equal<string>(null, warning);
            Equal(91, reopened.SwipeDistance);
            Equal(ButtonMode.Action, reopened.ButtonFour.Mode);
            Equal(new MouseAction("volume.mute"), reopened.ButtonFour.Action);
            Equal(ButtonMode.PassThrough, reopened.ButtonFive.Mode);
            Equal(new MouseAction("keys", "Ctrl+K, Ctrl+C"), reopened.GetSwipe(4, SwipeDirection.UpLeft));
        }
        finally
        {
            File.Delete(Path.Combine(directory, "settings-v1.json"));
            Directory.Delete(directory);
        }
    }

    private static void DirectButtonDoesNotUseGestureDistance()
    {
        var gesture = new GestureState();
        var direct = new MouseAction("volume.mute");
        gesture.Press(Point.Empty, 100, directAction: direct);
        Equal(GestureEvent.None, gesture.Move(new Point(200, 0), out _));
        Equal(GestureEvent.RunShortcut, gesture.Release(200));
        Equal(direct, gesture.SelectedAction);
        Equal(GestureEvent.None, gesture.Release(201));
    }

    private static void ShortPressRunsOnceAtOneSecond()
    {
        var state = new GestureState();
        var tap = new MouseAction("keys", "Ctrl+T");
        state.Press(Point.Empty, 100, shortPressAction: tap);
        Equal(GestureEvent.None, state.Move(new Point(9, 12), out _));
        Equal(GestureEvent.RunShortcut, state.Release(1100));
        Equal(tap, state.SelectedAction);
        Equal(GestureEvent.None, state.Release(1101));
        state.Press(Point.Empty, 2000, shortPressAction: tap);
        Equal(GestureEvent.None, state.Release(3001));
    }

    private static void ShortPressIsIndependentOfSwipe()
    {
        var state = new GestureState();
        var tap = new MouseAction("copy");
        var swipe = new MouseAction("paste");
        state.Press(Point.Empty, 100, direction => swipe, shortPressAction: tap);
        Equal(GestureEvent.None, state.Move(new Point(45, 0), out _));
        Equal(GestureEvent.RunShortcut, state.Release(200));
        Equal(swipe, state.SelectedAction);
        state.Press(Point.Empty, 300, shortPressAction: tap);
        Equal(GestureEvent.None, state.Move(new Point(16, 0), out _));
        Equal(GestureEvent.None, state.Move(Point.Empty, out _));
        Equal(GestureEvent.None, state.Release(400));
        state.Press(Point.Empty, 500, shortPressAction: tap);
        state.SuppressTap();
        Equal(GestureEvent.None, state.Release(600));
    }

    private static void ShortPressCanBeDisabled()
    {
        var state = new GestureState();
        state.Press(Point.Empty, 100, shortPressAction: new MouseAction("none"));
        Equal(GestureEvent.None, state.Release(150));
    }

    private static void SettingsKeepDistinctShortPressActions()
    {
        string directory = Path.Combine(Path.GetTempPath(), "MouseHands-tap-" + Guid.NewGuid().ToString("N"));
        try
        {
            var settings = new AppSettings();
            var draft = settings.Copy();
            draft.ButtonFour.ShortPressAction = new MouseAction("keys", "Ctrl+T");
            draft.ButtonFive.ShortPressAction = new MouseAction("volume.mute");
            Equal(new MouseAction("native"), settings.ButtonFour.ShortPressAction);
            AppSettingsStore.Save(directory, draft);
            var saved = AppSettingsStore.Load(directory, out string warning);
            Equal<string>(null, warning);
            Equal(new MouseAction("keys", "Ctrl+T"), saved.ButtonFour.ShortPressAction);
            Equal(new MouseAction("volume.mute"), saved.ButtonFive.ShortPressAction);
        }
        finally
        {
            File.Delete(Path.Combine(directory, AppSettingsStore.FileName));
            Directory.Delete(directory);
        }
    }

    private static void ExistingSettingsDefaultToWindowsTaps()
    {
        string directory = Path.Combine(Path.GetTempPath(), "MouseHands-old-tap-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, AppSettingsStore.FileName);
        try
        {
            File.WriteAllText(path, "{\"ButtonFour\":{\"Mode\":\"ThreeFingers\"},\"ButtonFive\":{\"Mode\":\"FourFingers\"}}");
            var saved = AppSettingsStore.Load(directory, out string warning);
            Equal<string>(null, warning);
            Equal(new MouseAction("native"), saved.ButtonFour.ShortPressAction);
            Equal(new MouseAction("native"), saved.ButtonFive.ShortPressAction);
        }
        finally
        {
            File.Delete(path);
            Directory.Delete(directory);
        }
    }

    private static void RepairKeepsOriginalSettings()
    {
        string directory = Path.Combine(Path.GetTempPath(), "MouseHands-repair-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, AppSettingsStore.FileName);
        const string original = "{\"SchemaVersion\":10,\"SwipeDistance\":91}";
        try
        {
            File.WriteAllText(path, original);
            var settings = AppSettingsStore.Load(directory, out string warning);
            Equal(false, string.IsNullOrEmpty(warning));
            settings.SwipeDistance = 65;
            AppSettingsStore.Save(directory, settings);
            Equal(65, AppSettingsStore.Load(directory, out _).SwipeDistance);
            string[] backups = Directory.GetFiles(directory, "settings-v1.json.backup-*");
            Equal(1, backups.Length);
            Equal(original, File.ReadAllText(backups[0]));
        }
        finally
        {
            foreach (string file in Directory.GetFiles(directory)) { File.Delete(file); }
            Directory.Delete(directory);
        }
    }

    private static void PartialSequenceReleasesOnlyOutstandingKeys()
    {
        var first = ShortcutKeyboard.BuildInput(new Shortcut(ShortcutModifiers.Control, Keys.K), ShortcutModifiers.None);
        var second = ShortcutKeyboard.BuildInput(new Shortcut(ShortcutModifiers.Alt, Keys.Left), ShortcutModifiers.None);
        var combined = new ShortcutKeyboard.KeyboardInput[first.Length + second.Length];
        Array.Copy(first, combined, first.Length);
        Array.Copy(second, 0, combined, first.Length, second.Length);
        var outstanding = ShortcutKeyboard.RemainingReleases(combined, 6);
        Equal(2, outstanding.Length);
        Equal(Keys.Left, (Keys)outstanding[0].VirtualKey);
        Equal(3u, outstanding[0].Flags);
        Equal(Keys.Menu, (Keys)outstanding[1].VirtualKey);
        Equal(2u, outstanding[1].Flags);
        Equal(0, ShortcutKeyboard.RemainingReleases(combined, first.Length).Length);
    }

    private static void TemporaryReadFailureCannotOverwriteSettings()
    {
        string directory = Path.Combine(Path.GetTempPath(), "MouseHands-read-lock-" + Guid.NewGuid().ToString("N"));
        string path = Path.Combine(directory, AppSettingsStore.FileName);
        try
        {
            var original = new AppSettings { SwipeDistance = 91 };
            original.ButtonFour.ShortPressAction = new MouseAction("volume.mute");
            AppSettingsStore.Save(directory, original);
            string saved = File.ReadAllText(path);

            AppSettings draft;
            using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                draft = AppSettingsStore.Load(directory, out string warning).Copy();
                Equal(false, string.IsNullOrWhiteSpace(warning));
            }

            draft.SwipeDistance = 70;
            bool rejected = false;
            try { AppSettingsStore.Save(directory, draft); }
            catch (InvalidOperationException) { rejected = true; }
            Equal(true, rejected);
            Equal(saved, File.ReadAllText(path));

            var reloaded = AppSettingsStore.Load(directory, out string reloadedWarning);
            Equal<string>(null, reloadedWarning);
            reloaded.SwipeDistance = 70;
            AppSettingsStore.Save(directory, reloaded);
            var reopened = AppSettingsStore.Load(directory, out _);
            Equal(70, reopened.SwipeDistance);
            Equal(new MouseAction("volume.mute"), reopened.ButtonFour.ShortPressAction);
        }
        finally
        {
            File.Delete(path);
            Directory.Delete(directory);
        }
    }
}
