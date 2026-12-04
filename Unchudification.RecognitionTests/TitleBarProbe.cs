using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Unchudification.Services;

/// <summary>
/// Visual check of the real title bar (drawn by Windows, so off-screen renders cannot show it):
/// shows a window briefly, copies its title bar from the screen to a PNG, and checks that the
/// window still has an icon for the taskbar and Alt+Tab.
/// </summary>
static class TitleBarProbe
{
    public static int Run(string pngPath)
    {
        var result = 1;
        var thread = new Thread(() =>
        {
            var window = new Window
            {
                Title = "Unchudification",
                Width = 520,
                Height = 160,
                Left = 80,
                Top = 80,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Topmost = true,
                Background = System.Windows.Media.Brushes.Black,
                Icon = BitmapFrame.Create(new Uri(Path.GetFullPath(@"Unchudification\Assets\Icons\app.ico"))),
            };
            DarkTitleBar.Apply(window);
            window.Show();
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Thread.Sleep(700);

            var handle = new WindowInteropHelper(window).Handle;
            var hasTaskbarIcon = SendMessage(handle, 0x7F /* WM_GETICON */, 1 /* ICON_BIG */, 0) != 0;
            GetWindowRect(handle, out var bounds);
            const int captionHeight = 48;
            SaveScreen(bounds.Left, bounds.Top, bounds.Right - bounds.Left, captionHeight, pngPath);
            window.Close();
            Console.WriteLine($"Taskbar icon set: {hasTaskbarIcon}. Title bar saved to {pngPath}.");
            result = hasTaskbarIcon ? 0 : 1;
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return result;
    }

    private static void SaveScreen(int x, int y, int width, int height, string path)
    {
        var screen = GetDC(0);
        var memory = CreateCompatibleDC(screen);
        var bitmap = CreateCompatibleBitmap(screen, width, height);
        var old = SelectObject(memory, bitmap);
        BitBlt(memory, 0, 0, width, height, screen, x, y, 0x00CC0020 /* SRCCOPY */);
        SelectObject(memory, old);
        var source = Imaging.CreateBitmapSourceFromHBitmap(bitmap, 0, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(source));
        using (var stream = File.Create(path))
        {
            encoder.Save(stream);
        }

        DeleteObject(bitmap);
        DeleteDC(memory);
        ReleaseDC(0, screen);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll")] private static extern nint SendMessage(nint window, int message, nint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint window, out Rect rect);
    [DllImport("user32.dll")] private static extern nint GetDC(nint window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint window, nint dc);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleBitmap(nint dc, int width, int height);
    [DllImport("gdi32.dll")] private static extern nint SelectObject(nint dc, nint item);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(nint dest, int x, int y, int width, int height, nint source, int sourceX, int sourceY, int operation);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint item);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint dc);
}
