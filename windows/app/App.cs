using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Windowing;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.XamlTypeInfo;
using Microsoft.Win32;

namespace MouseHands;

internal static class Program
{
    private const string ExitEvent = @"Local\MouseHandsExit";

    [STAThread]
    private static void Main(string[] args)
    {
        if (Array.Exists(args, argument => argument.Equals("--exit", StringComparison.OrdinalIgnoreCase)))
        {
            if (EventWaitHandle.TryOpenExisting(ExitEvent, out EventWaitHandle running))
            {
                using (running) { running.Set(); }
            }
            return;
        }

        using var activation = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\MouseHandsShowSettings");
        using var shutdown = new EventWaitHandle(false, EventResetMode.AutoReset, ExitEvent);
        using var instance = new Mutex(true, @"Local\MouseHands", out bool firstInstance);
        bool background = Array.Exists(args, argument => argument.Equals("--background", StringComparison.OrdinalIgnoreCase));
        if (!firstInstance)
        {
            if (!background)
            {
                AllowPrimaryToTakeFocus();
                activation.Set();
            }
            return;
        }

        using var activationWindow = new ActivationOwnerWindow();
        WinRT.ComWrappersSupport.InitializeComWrappers();
        Application.Start(_ =>
        {
            var queue = DispatcherQueue.GetForCurrentThread();
            SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(queue));
            new App(queue, activation, shutdown, background);
        });
    }

    private static void AllowPrimaryToTakeFocus()
    {
        IntPtr window = NativeWindow.FindWindow(null, ActivationOwnerWindow.Title);
        if (window == IntPtr.Zero)
        {
            window = NativeWindow.FindWindow(null, SettingsWindow.WindowTitle);
        }
        if (window == IntPtr.Zero) { return; }
        NativeWindow.GetWindowThreadProcessId(window, out uint processId);
        try
        {
            using var process = Process.GetProcessById((int)processId);
            if (process.ProcessName.Equals("MouseHands", StringComparison.OrdinalIgnoreCase))
            {
                NativeWindow.AllowSetForegroundWindow(processId);
            }
        }
        catch (ArgumentException) { }
        catch (InvalidOperationException) { }
    }
}

internal sealed class ActivationOwnerWindow : System.Windows.Forms.NativeWindow, IDisposable
{
    internal const string Title = "MouseHands Activation (71B13D87-38FC-4EC3-8DB9-64D9B4ECE577)";

    internal ActivationOwnerWindow()
    {
        CreateHandle(new System.Windows.Forms.CreateParams { Caption = Title });
    }

    public void Dispose() => DestroyHandle();
}

public sealed class App : Application, IXamlMetadataProvider
{
    private static readonly string SettingsDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MouseHands");

    private readonly DispatcherQueue queue;
    private readonly EventWaitHandle activation;
    private readonly EventWaitHandle shutdown;
    private readonly bool launchInBackground;
    private readonly XamlControlsXamlMetaDataProvider metadata = new();
    private AppSettings settings;
    private MouseHook hook;
    private SettingsWindow window;
    private TrayIcons tray;
    private RegisteredWaitHandle activationWait;
    private RegisteredWaitHandle shutdownWait;
    private bool paused;
    private bool exiting;
    private bool confirmingExit;
    private bool startupEnabled;
    private int actionGeneration;
    private string status;
    private string settingsWarning;

    private string RunningStatus => settings.RequiresReload
        ? "Mouse buttons pass through until MouseHands can load its settings after a restart."
        : settings.RequiresRepair ? AppSettingsStore.RepairMessage : "MouseHands is running.";

    internal App(DispatcherQueue queue, EventWaitHandle activation, EventWaitHandle shutdown, bool launchInBackground)
    {
        this.queue = queue;
        this.activation = activation;
        this.shutdown = shutdown;
        this.launchInBackground = launchInBackground;
    }

    public IXamlType GetXamlType(Type type) => metadata.GetXamlType(type);

    public IXamlType GetXamlType(string fullName) => metadata.GetXamlType(fullName);

    public XmlnsDefinition[] GetXmlnsDefinitions() => metadata.GetXmlnsDefinitions();

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        XamlControlsXamlMetaDataProvider.Initialize();
        Resources.MergedDictionaries.Add(new XamlControlsResources());
        settings = AppSettingsStore.Load(SettingsDirectory, out settingsWarning);
        status = RunningStatus;
        try
        {
            hook = new MouseHook(() => settings,
                error => queue.TryEnqueue(() => Report("Windows could not send the touchpad gesture. " + error.Message, true)),
                QueueAction);
        }
        catch (Win32Exception error)
        {
            status = "MouseHands could not monitor mouse buttons. " + error.Message;
        }

        tray = new TrayIcons(OpenSettings, TogglePause, () => queue.TryEnqueue(QuitFromTray));
        SystemEvents.SessionSwitch += OnSessionSwitch;
        activationWait = ThreadPool.RegisterWaitForSingleObject(activation,
            (_, _) => queue.TryEnqueue(OpenSettings), null, Timeout.Infinite, false);
        shutdownWait = ThreadPool.RegisterWaitForSingleObject(shutdown,
            (_, _) => queue.TryEnqueue(QuitForInstaller), null, Timeout.Infinite, false);
        if (!launchInBackground)
        {
            OpenSettings();
            if (hook == null) { Report(status, error: true); }
        }
        else if (hook == null || settingsWarning != null)
        {
            tray.ShowError(settingsWarning ?? status);
        }
    }

    private void OpenSettings()
    {
        if (exiting) { return; }
        string startupWarning;
        try
        {
            startupEnabled = WindowsStartup.Refresh(Environment.ProcessPath, out startupWarning);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
        {
            startupWarning = "Could not read the Windows startup setting. " + error.Message;
        }
        if (window == null)
        {
            window = new SettingsWindow(settings, startupEnabled, Save, SetStartupAsync, TogglePause);
            SizeSettingsWindow(window);
            window.AppWindow.Closing += (_, eventArgs) =>
            {
                if (!exiting)
                {
                    eventArgs.Cancel = true;
                    window.AppWindow.Hide();
                }
            };
            window.SetPaused(paused);
            window.SetRuntimeStatus(status);
            if (settingsWarning != null) { window.ShowNotice("Settings could not be imported", settingsWarning); }
        }
        window.UpdateStartup(startupEnabled);
        if (startupWarning != null) { window.ShowNotice("Windows startup", startupWarning); }
        if (window.AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter)
        {
            presenter.Restore();
        }
        window.AppWindow.Show();
        window.Activate();
    }

    private static void SizeSettingsWindow(SettingsWindow window)
    {
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(window);
        double scale = Math.Max(96, NativeWindow.GetDpiForWindow(hwnd)) / 96.0;
        var area = DisplayArea.GetFromWindowId(window.AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
        int width = Math.Min((int)(980 * scale), area.Width - 16);
        int height = Math.Min((int)(690 * scale), area.Height - 16);
        window.AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(
            area.X + (area.Width - width) / 2, area.Y + (area.Height - height) / 2, width, height));
    }

    private void Save(AppSettings draft)
    {
        bool wasRepairing = settings.RequiresRepair;
        AppSettingsStore.Save(SettingsDirectory, draft);
        settings = draft.Copy();
        settingsWarning = null;
        if (wasRepairing && !paused && hook != null)
        {
            Report(RunningStatus);
        }
    }

    private async Task<bool> SetStartupAsync(bool enabled, XamlRoot xamlRoot)
    {
        try
        {
            string missingEntry = enabled ? WindowsStartup.GetMissingEntry(Environment.ProcessPath) : null;
            if (missingEntry != null)
            {
                var dialog = new ContentDialog
                {
                    XamlRoot = xamlRoot,
                    Title = "Repair Windows startup?",
                    Content = "The previous MouseHands startup command points to a missing file. Replace it with this copy of MouseHands?\n\n" + missingEntry,
                    PrimaryButtonText = "Replace startup entry",
                    CloseButtonText = "Cancel",
                    DefaultButton = ContentDialogButton.Close
                };
                if (await dialog.ShowAsync() != ContentDialogResult.Primary || exiting)
                {
                    return startupEnabled;
                }
            }

            WindowsStartup.SetEnabled(Environment.ProcessPath, enabled, missingEntry);
            startupEnabled = enabled;
            return startupEnabled;
        }
        catch
        {
            try
            {
                startupEnabled = WindowsStartup.IsEnabled(Environment.ProcessPath);
                window?.UpdateStartup(startupEnabled);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
            {
                // Keep the last known value when the registry cannot be read.
            }

            throw;
        }
    }

    private void TogglePause()
    {
        paused = !paused;
        actionGeneration++;
        hook?.SetPaused(paused);
        tray.SetPaused(paused);
        window?.SetPaused(paused);
        if (hook != null)
        {
            Report(paused ? "MouseHands is paused." : RunningStatus);
        }
    }

    private void QueueAction(MouseAction action)
    {
        if (action.Id == "none") { return; }
        IntPtr target = action.LaunchesShell ? IntPtr.Zero : NativeWindow.GetForegroundWindow();
        int generation = actionGeneration;
        queue.TryEnqueue(() => Execute(action, target, generation));
    }

    private async void Execute(MouseAction action, IntPtr target, int generation)
    {
        if (paused || exiting || generation != actionGeneration)
        {
            return;
        }
        if (!action.LaunchesShell && (target == IntPtr.Zero || target != NativeWindow.GetForegroundWindow()))
        {
            return;
        }

        bool succeeded = action.LaunchesShell
            ? await Task.Run(() => ActionCatalog.Run(action))
            : ActionCatalog.Run(action);
        if (paused || exiting || generation != actionGeneration) { return; }
        if (!succeeded)
        {
            Report("Could not run the action. Check held keys, app permissions, or the configured path.", true);
        }
        else
        {
            Report("MouseHands is running.");
        }
    }

    private void Report(string text, bool error = false)
    {
        if (exiting) { return; }
        if (!paused || !error)
        {
            status = text;
            window?.SetRuntimeStatus(text);
        }

        if (!error) { return; }
        if (window == null || !window.AppWindow.IsVisible ||
            window.AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized })
        {
            tray?.ShowError(text);
        }
        else
        {
            window.ShowNotice("MouseHands runtime error", text);
        }
    }

    private void OnSessionSwitch(object sender, SessionSwitchEventArgs args)
    {
        if (args.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.SessionUnlock)
        {
            queue.TryEnqueue(() => hook?.CancelGesture());
        }
    }

    private async void QuitFromTray()
    {
        if (exiting || confirmingExit || WarnAboutHeldButtons()) { return; }
        if (window?.HasUnsavedChanges == true)
        {
            OpenSettings();
            if (window.Content is not FrameworkElement { XamlRoot: XamlRoot root })
            {
                window.ShowNotice("Unsaved changes", "Save your changes or try exiting again.");
                return;
            }

            var dialog = new ContentDialog
            {
                XamlRoot = root,
                Title = "Discard unsaved changes?",
                Content = "Changes you have saved will still be there when you reopen MouseHands.",
                PrimaryButtonText = "Discard and exit",
                CloseButtonText = "Keep editing",
                DefaultButton = ContentDialogButton.Close
            };
            confirmingExit = true;
            try
            {
                if (await dialog.ShowAsync() != ContentDialogResult.Primary) { return; }
            }
            catch (Exception error) when (error is COMException or InvalidOperationException)
            {
                window.ShowNotice("MouseHands is still running", "Finish editing the current action before exiting.");
                return;
            }
            finally
            {
                confirmingExit = false;
            }
        }

        if (!exiting && !WarnAboutHeldButtons()) { Quit(); }
    }

    private bool WarnAboutHeldButtons()
    {
        if (hook?.HasCapturedPress != true) { return false; }
        OpenSettings();
        window.ShowNotice("MouseHands is still running", "Release the mouse side buttons, then choose Exit again.");
        return true;
    }

    private void Quit()
    {
        if (exiting) { return; }
        exiting = true;
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        activationWait?.Unregister(null);
        shutdownWait?.Unregister(null);
        hook?.Dispose();
        tray.Dispose();
        window?.Close();
        Exit();
    }

    private void QuitForInstaller()
    {
        if (exiting) { return; }
        if (window?.HasUnsavedChanges == true || hook?.HasCapturedPress == true)
        {
            OpenSettings();
            string instruction = window.HasUnsavedChanges
                ? "Save your changes or exit MouseHands before continuing the installation."
                : "Release the mouse side buttons before continuing the installation.";
            window.ShowNotice("MouseHands is still running", instruction);
            return;
        }
        Quit();
    }
}

internal static class NativeWindow
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    internal static extern IntPtr FindWindow(string className, string windowName);

    [DllImport("user32.dll")]
    internal static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    [DllImport("user32.dll")]
    internal static extern bool AllowSetForegroundWindow(uint processId);

    [DllImport("user32.dll")]
    internal static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    internal static extern uint GetDpiForWindow(IntPtr hwnd);
}
