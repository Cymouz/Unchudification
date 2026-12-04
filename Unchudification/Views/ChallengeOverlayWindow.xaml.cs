using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using Unchudification.Services;
using Unchudification.ViewModels;

namespace Unchudification.Views;

/// <summary>
/// A borderless, topmost window covering the monitor the game is on. It never blocks
/// the user: Esc, the Skip button, Alt+F4 and the taskbar entry all end the challenge.
/// </summary>
public partial class ChallengeOverlayWindow : Window
{
    private static readonly TimeSpan CompletionDisplayTime = TimeSpan.FromSeconds(1.5);

    private readonly ChallengeOverlayViewModel _viewModel;
    private readonly IntPtr _targetWindow;

    public ChallengeOverlayWindow(ChallengeOverlayViewModel viewModel, IntPtr targetWindow)
    {
        InitializeComponent();
        _viewModel = viewModel;
        _targetWindow = targetWindow;
        DataContext = viewModel;
        viewModel.Finished += HandleFinished;
        SourceInitialized += (_, _) => CoverTargetMonitor();
        Loaded += async (_, _) =>
        {
            Activate();
            Focus();
            await _viewModel.BeginAsync();
        };
        // Release the camera and pose model as soon as the overlay is gone.
        Closed += async (_, _) => await _viewModel.StopVerificationAsync();
    }

    public ChallengeOutcome? Outcome { get; private set; }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            _viewModel.Skip();
            e.Handled = true;
        }
        else if (e.Key is Key.Space or Key.Enter && !e.IsRepeat)
        {
            _viewModel.CountRepetition();
            e.Handled = true;
        }

        base.OnPreviewKeyDown(e);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        // Closing the window any other way (Alt+F4, taskbar) counts as skipping.
        _viewModel.Skip();
        base.OnClosing(e);
    }

    private void HandleFinished(object? sender, ChallengeOutcome outcome)
    {
        Outcome = outcome;
        if (outcome == ChallengeOutcome.Completed)
        {
            var timer = new DispatcherTimer { Interval = CompletionDisplayTime };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                Close();
            };
            timer.Start();
        }
        else if (IsLoaded)
        {
            Dispatcher.BeginInvoke(new Action(Close));
        }
    }

    private void CoverTargetMonitor()
    {
        var handle = new WindowInteropHelper(this).Handle;
        var reference = _targetWindow != IntPtr.Zero && IsWindow(_targetWindow)
            ? _targetWindow
            : Application.Current?.MainWindow is { } mainWindow
                ? new WindowInteropHelper(mainWindow).Handle
                : IntPtr.Zero;

        var monitor = reference != IntPtr.Zero
            ? MonitorFromWindow(reference, MonitorDefaultToNearest)
            : MonitorFromWindow(handle, MonitorDefaultToNearest);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (monitor == IntPtr.Zero || !GetMonitorInfo(monitor, ref info))
        {
            WindowState = WindowState.Maximized;
            return;
        }

        // Physical-pixel placement avoids DPI conversion errors across mixed-DPI monitors.
        SetWindowPos(
            handle,
            HwndTopmost,
            info.Monitor.Left,
            info.Monitor.Top,
            info.Monitor.Right - info.Monitor.Left,
            info.Monitor.Bottom - info.Monitor.Top,
            SwpShowWindow);
    }

    private const uint MonitorDefaultToNearest = 2;
    private const uint SwpShowWindow = 0x0040;
    private static readonly IntPtr HwndTopmost = new(-1);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr windowHandle, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(IntPtr windowHandle);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(
        IntPtr windowHandle, IntPtr insertAfter, int x, int y, int width, int height, uint flags);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect Monitor;
        public NativeRect WorkArea;
        public uint Flags;
    }
}
