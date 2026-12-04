using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Unchudification.Services;

/// <summary>
/// Makes Windows draw a window's title bar dark, matching the app. Without this, Windows
/// draws a white title bar on top of the dark window, which looks unfinished. Also hides the
/// title bar icon.
/// </summary>
public static class DarkTitleBar
{
    private const int UseImmersiveDarkMode = 20;  // Windows 10 20H1+ and Windows 11
    private const int CaptionColor = 35;          // Windows 11 only; ignored elsewhere

    /// <summary>Call from the constructor; applies once the window has a handle.</summary>
    public static void Apply(Window window)
    {
        window.SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(window).Handle;
            var enabled = 1;
            DwmSetWindowAttribute(handle, UseImmersiveDarkMode, ref enabled, sizeof(int));
            // COLORREF is 0x00BBGGRR: #1C1C1C, the window background.
            var color = 0x001C1C1C;
            DwmSetWindowAttribute(handle, CaptionColor, ref color, sizeof(int));

            // No icon in the title bar (the name is right there and the logo is in the
            // sidebar). Only the caption drawing changes: the taskbar and Alt+Tab still show
            // the app icon.
            var options = new WindowThemeNonClientOptions { Flags = NoDrawIcon, Mask = NoDrawIcon };
            SetWindowThemeAttribute(handle, WindowThemeNonClient, ref options, (uint)Marshal.SizeOf<WindowThemeNonClientOptions>());
        };
    }

    private const int WindowThemeNonClient = 1; // WTA_NONCLIENT
    private const uint NoDrawIcon = 0x2;        // WTNCA_NODRAWICON

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowThemeNonClientOptions
    {
        public uint Flags;
        public uint Mask;
    }

    [DllImport("uxtheme.dll")]
    private static extern int SetWindowThemeAttribute(IntPtr window, int attribute, ref WindowThemeNonClientOptions options, uint size);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
}
