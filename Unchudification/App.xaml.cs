using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using Unchudification.Services;

namespace Unchudification;

public partial class App : Application
{
    private const string InstanceMutexName = @"Local\Unchudification-SingleInstance";
    private const string ActivateEventName = @"Local\Unchudification-Activate";
    private Mutex? _instanceMutex;
    private EventWaitHandle? _activateEvent;
    private RegisteredWaitHandle? _activateWait;

    protected override void OnStartup(StartupEventArgs e)
    {
        // One copy only: two copies would both watch the same games and both start challenges.
        _instanceMutex = new Mutex(initiallyOwned: true, InstanceMutexName, out var isFirstInstance);
        if (!isFirstInstance)
        {
            ActivateExistingInstance();
            Shutdown();
            return;
        }

        DispatcherUnhandledException += HandleDispatcherException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception exception)
            {
                CrashLog.Write("Unhandled background error", exception);
            }
        };
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            CrashLog.Write("Unobserved task error", args.Exception);
            args.SetObserved();
        };

        base.OnStartup(e);

        // A second launch (Start menu, desktop shortcut) signals this event instead of
        // looking for our window: the window may be hidden in the tray, and hidden windows
        // are invisible to Process.MainWindowHandle.
        _activateEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ActivateEventName);
        _activateWait = ThreadPool.RegisterWaitForSingleObject(
            _activateEvent,
            (_, _) => Dispatcher.BeginInvoke(() => (MainWindow as MainWindow)?.ShowFromTray()),
            null,
            Timeout.Infinite,
            executeOnlyOnce: false);

        var window = new MainWindow();
        MainWindow = window;
        // "--minimized" is what the Start with Windows entry passes: start in the tray.
        var startMinimized = e.Args.Any(argument => string.Equals(
            argument, StartupRegistration.MinimizedArgument, StringComparison.OrdinalIgnoreCase));
        if (!startMinimized)
        {
            window.Show();
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _activateWait?.Unregister(null);
        _activateEvent?.Dispose();
        if (_instanceMutex is not null)
        {
            try
            {
                _instanceMutex.ReleaseMutex();
            }
            catch (ApplicationException)
            {
                // Not owned (second instance); nothing to release.
            }

            _instanceMutex.Dispose();
        }

        base.OnExit(e);
    }

    private static void HandleDispatcherException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        var logged = CrashLog.Write("Unhandled UI error", e.Exception);
        // Keep running: the background monitor and overlay recover on their own, and an
        // unexpected error should never leave the user stuck behind a full-screen window.
        e.Handled = true;
        MessageBox.Show(
            "Something went wrong: " + e.Exception.Message +
            (logged ? "\n\nDetails were saved to:\n" + CrashLog.DefaultPath : string.Empty),
            "Unchudification",
            MessageBoxButton.OK,
            MessageBoxImage.Warning);
    }

    private static void ActivateExistingInstance()
    {
        try
        {
            using var activate = EventWaitHandle.OpenExisting(ActivateEventName);
            // We are the foreground process (the user just launched us), so we may hand
            // the foreground to the running copy; otherwise Windows only flashes its button.
            AllowSetForegroundWindow(AnyProcess);
            activate.Set();
        }
        catch (WaitHandleCannotBeOpenedException)
        {
            // The first copy is still starting or already exiting; nothing to activate.
        }
    }

    private const int AnyProcess = -1;

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(int processId);
}
