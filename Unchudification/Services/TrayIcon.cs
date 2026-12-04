using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace Unchudification.Services;

/// <summary>One entry in the tray icon's right-click menu. A null Text is a separator.</summary>
public sealed record TrayMenuItem(string? Text, Action? OnClick = null, bool IsChecked = false)
{
    public static TrayMenuItem Separator { get; } = new(Text: null);
}

/// <summary>
/// A notification-area ("tray") icon built directly on Shell_NotifyIcon.
/// </summary>
/// <remarks>
/// WPF has no tray control. The usual answer is WinForms' NotifyIcon, but turning on
/// UseWindowsForms brings a second UI framework and many clashing type names
/// (Application, MessageBox, Button...). The Win32 API is small, so this class talks to it
/// directly:
/// <list type="bullet">
/// <item>An invisible window (an <see cref="HwndSource"/>) receives the icon's mouse messages.</item>
/// <item>The right-click menu is a native popup menu (TrackPopupMenuEx), which closes
/// correctly when the user clicks elsewhere; a WPF ContextMenu does not without hacks.</item>
/// <item>When Explorer restarts it broadcasts "TaskbarCreated" and the icon is re-added.</item>
/// </list>
/// Must be created and used on the UI thread.
/// </remarks>
public sealed class TrayIcon : IDisposable
{
    private const int CallbackMessage = 0x8000 + 1; // WM_APP + 1
    private const uint IconId = 1;

    private readonly HwndSource _window;
    private readonly uint _taskbarCreatedMessage;
    private readonly IntPtr _icon;
    private readonly bool _ownsIcon;
    private string _toolTip;
    private bool _added;
    private bool _disposed;

    public TrayIcon(string toolTip, string? iconPath)
    {
        _toolTip = toolTip;
        // A real (never shown) top-level window, not a message-only window: the menu needs
        // a window that can become foreground, or it will not close on an outside click.
        _window = new HwndSource(new HwndSourceParameters("UnchudificationTray")
        {
            Width = 0,
            Height = 0,
            WindowStyle = unchecked((int)0x80000000), // WS_POPUP, not visible
        });
        _window.AddHook(WindowProc);
        _taskbarCreatedMessage = RegisterWindowMessage("TaskbarCreated");

        (_icon, _ownsIcon) = LoadIcon(iconPath);
        Add();
    }

    /// <summary>Left click or double-click on the icon.</summary>
    public event EventHandler? Activated;

    /// <summary>Builds the right-click menu each time it opens, so check marks are current.</summary>
    public Func<IReadOnlyList<TrayMenuItem>>? MenuFactory { get; set; }

    public bool IsVisible => _added;

    public string ToolTip
    {
        get => _toolTip;
        set
        {
            _toolTip = value;
            if (_added)
            {
                var data = CreateData(NotifyFlags.Tip);
                Shell_NotifyIcon(NotifyMessage.Modify, ref data);
            }
        }
    }

    /// <summary>Shows a Windows notification next to the icon (respects Focus Assist).</summary>
    public void ShowNotification(string title, string text)
    {
        if (!_added)
        {
            return;
        }

        var data = CreateData(NotifyFlags.Info);
        data.szInfoTitle = Truncate(title, 63);
        data.szInfo = Truncate(text, 255);
        data.dwInfoFlags = 0x4 | 0x20; // NIIF_USER (our icon) | NIIF_LARGE_ICON
        data.hBalloonIcon = _icon;
        Shell_NotifyIcon(NotifyMessage.Modify, ref data);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_added)
        {
            var data = CreateData(0);
            Shell_NotifyIcon(NotifyMessage.Delete, ref data);
            _added = false;
        }

        _window.RemoveHook(WindowProc);
        _window.Dispose();
        if (_ownsIcon && _icon != IntPtr.Zero)
        {
            DestroyIcon(_icon);
        }
    }

    private void Add()
    {
        var data = CreateData(NotifyFlags.Message | NotifyFlags.Icon | NotifyFlags.Tip);
        _added = Shell_NotifyIcon(NotifyMessage.Add, ref data);
        if (_added)
        {
            // Version 4 sends the clicked message in the low word of lParam and enables
            // modern notifications.
            data.uTimeoutOrVersion = 4;
            Shell_NotifyIcon(NotifyMessage.SetVersion, ref data);
        }
    }

    private IntPtr WindowProc(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == CallbackMessage)
        {
            var mouseMessage = (int)((long)lParam & 0xFFFF);
            switch (mouseMessage)
            {
                // Version 4 turns raw clicks into these two messages (and also sends the raw
                // WM_LBUTTONUP/WM_RBUTTONUP, which are ignored so nothing fires twice).
                case 0x0400: // NIN_SELECT: left click
                case 0x0401: // NIN_KEYSELECT: Enter or Space on the focused icon
                    Activated?.Invoke(this, EventArgs.Empty);
                    break;
                case 0x007B: // WM_CONTEXTMENU: right click or the menu key
                    ShowMenu();
                    break;
            }

            handled = true;
        }
        else if (message == _taskbarCreatedMessage && _taskbarCreatedMessage != 0)
        {
            // Explorer restarted and forgot every icon.
            _added = false;
            Add();
        }

        return IntPtr.Zero;
    }

    private void ShowMenu()
    {
        var items = MenuFactory?.Invoke();
        if (items is null || items.Count == 0)
        {
            return;
        }

        var menu = CreatePopupMenu();
        if (menu == IntPtr.Zero)
        {
            return;
        }

        try
        {
            for (var index = 0; index < items.Count; index++)
            {
                var item = items[index];
                if (item.Text is null)
                {
                    AppendMenu(menu, 0x800, UIntPtr.Zero, null); // MF_SEPARATOR
                    continue;
                }

                var flags = 0u; // MF_STRING
                if (item.IsChecked)
                {
                    flags |= 0x8; // MF_CHECKED
                }

                if (item.OnClick is null)
                {
                    flags |= 0x1; // MF_GRAYED
                }

                AppendMenu(menu, flags, (UIntPtr)(uint)(index + 1), item.Text);
            }

            GetCursorPos(out var cursor);
            SetForegroundWindow(_window.Handle);
            // TPM_RETURNCMD returns the chosen id instead of posting WM_COMMAND.
            var chosen = TrackPopupMenuEx(menu, 0x0100 | 0x0002, cursor.X, cursor.Y, _window.Handle, IntPtr.Zero);
            // Documented workaround so the menu closes correctly next time.
            PostMessage(_window.Handle, 0, IntPtr.Zero, IntPtr.Zero);
            if (chosen > 0 && chosen <= items.Count)
            {
                items[chosen - 1].OnClick?.Invoke();
            }
        }
        finally
        {
            DestroyMenu(menu);
        }
    }

    private NotifyIconData CreateData(NotifyFlags flags) => new()
    {
        cbSize = (uint)Marshal.SizeOf<NotifyIconData>(),
        hWnd = _window.Handle,
        uID = IconId,
        uFlags = flags | (flags.HasFlag(NotifyFlags.Tip) ? NotifyFlags.ShowTip : 0),
        uCallbackMessage = CallbackMessage,
        hIcon = _icon,
        szTip = Truncate(_toolTip, 127),
        szInfo = string.Empty,
        szInfoTitle = string.Empty,
    };

    private static (IntPtr Handle, bool Owned) LoadIcon(string? iconPath)
    {
        if (iconPath is not null && File.Exists(iconPath))
        {
            // Small-icon size follows the display scale (16 px at 100 %, 24 px at 150 %...).
            var size = GetSystemMetrics(49); // SM_CXSMICON
            var handle = LoadImage(IntPtr.Zero, iconPath, 1 /* IMAGE_ICON */, size, size, 0x10 /* LR_LOADFROMFILE */);
            if (handle != IntPtr.Zero)
            {
                return (handle, true);
            }
        }

        // Shared system icon: must not be destroyed.
        return (LoadIconW(IntPtr.Zero, (IntPtr)32512 /* IDI_APPLICATION */), false);
    }

    private static string Truncate(string value, int maximum) =>
        value.Length <= maximum ? value : value[..(maximum - 1)] + "…";

    [Flags]
    private enum NotifyFlags : uint
    {
        Message = 0x1,
        Icon = 0x2,
        Tip = 0x4,
        Info = 0x10,
        ShowTip = 0x80,
    }

    private enum NotifyMessage : uint
    {
        Add = 0,
        Modify = 1,
        Delete = 2,
        SetVersion = 4,
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public NotifyFlags uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szInfo;
        public uint uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X;
        public int Y;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Shell_NotifyIcon(NotifyMessage message, ref NotifyIconData data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessage(string name);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadImage(IntPtr instance, string name, uint type, int width, int height, uint flags);

    [DllImport("user32.dll", EntryPoint = "LoadIconW")]
    private static extern IntPtr LoadIconW(IntPtr instance, IntPtr name);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr icon);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll")]
    private static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AppendMenu(IntPtr menu, uint flags, UIntPtr id, string? text);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyMenu(IntPtr menu);

    [DllImport("user32.dll")]
    private static extern int TrackPopupMenuEx(IntPtr menu, uint flags, int x, int y, IntPtr window, IntPtr parameters);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out Point point);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
}
