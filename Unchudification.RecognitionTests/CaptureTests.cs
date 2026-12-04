using Unchudification.Models;
using Unchudification.Services;

/// <summary>Checks for choosing between PrintWindow and Windows Graphics Capture.</summary>
static class CaptureTests
{
    public static void Run()
    {
        var now = DateTimeOffset.UtcNow;
        var blank = new CapturedFrame(8, 8, new byte[8 * 8 * 4]);
        var content = Content();
        var window = new IntPtr(5);

        // Content from PrintWindow: Graphics Capture is never touched.
        var primary = new ScriptedCapture(content);
        var fallback = new ScriptedCapture(content);
        var service = new FallbackCaptureService(primary, fallback, () => now);
        service.CaptureWindow(window);
        Check(fallback.Calls == 0 && service.LastMethod == "PrintWindow", "Working PrintWindow captures should not use the fallback.");

        // Black PrintWindow, working Graphics Capture: switch and stay switched for that window.
        primary = new ScriptedCapture(blank);
        fallback = new ScriptedCapture(content);
        service = new FallbackCaptureService(primary, fallback, () => now);
        Check(!service.CaptureWindow(window).IsBlank(), "A black PrintWindow capture should fall back to Graphics Capture.");
        service.CaptureWindow(window);
        Check(primary.Calls == 1 && fallback.Calls == 2 && service.LastMethod == "Windows Graphics Capture",
            "Once Graphics Capture works for a window it should be used directly.");
        service.CaptureWindow(new IntPtr(6));
        Check(primary.Calls == 2, "Other windows should still try PrintWindow first.");

        // Both blank (a dark scene): try Graphics Capture once, then wait before trying again.
        primary = new ScriptedCapture(blank);
        fallback = new ScriptedCapture(blank);
        service = new FallbackCaptureService(primary, fallback, () => now);
        service.CaptureWindow(window);
        service.CaptureWindow(window);
        Check(fallback.Calls == 1, "A dark screen should not retry Graphics Capture on every sample.");
        now += FallbackCaptureService.RetryDelay;
        service.CaptureWindow(window);
        Check(fallback.Calls == 2, "Graphics Capture should be retried after the delay.");

        // Graphics Capture failing: PrintWindow's frame is returned, no exception.
        primary = new ScriptedCapture(blank);
        fallback = new ScriptedCapture(null);
        service = new FallbackCaptureService(primary, fallback, () => now);
        Check(service.CaptureWindow(window).IsBlank(), "A failing fallback should return the PrintWindow frame.");

        // Graphics Capture breaking later (window recreated): go back to PrintWindow.
        primary = new ScriptedCapture(blank);
        fallback = new ScriptedCapture(content);
        service = new FallbackCaptureService(primary, fallback, () => now);
        service.CaptureWindow(window);
        fallback.Frame = null;
        service.CaptureWindow(window);
        Check(primary.Calls == 2, "A broken Graphics Capture session should fall back to PrintWindow.");

        // No fallback available (old Windows): plain PrintWindow behaviour.
        var plain = new FallbackCaptureService(new ScriptedCapture(blank), null, () => now);
        Check(plain.CaptureWindow(window).IsBlank(), "Without Graphics Capture, PrintWindow frames pass through.");

        ProcessPathMatchesAndReachesMore();
    }

    /// <summary>Executable paths without opening processes for memory reads.</summary>
    private static void ProcessPathMatchesAndReachesMore()
    {
        using var self = System.Diagnostics.Process.GetCurrentProcess();
        Check(string.Equals(ProcessPath.Get(self), self.MainModule!.FileName, StringComparison.OrdinalIgnoreCase),
            "The limited-access path should match the real executable path.");
        Check(ProcessPath.Get(int.MaxValue - 7) is null, "A process that does not exist should give no path.");

        int limited = 0, mainModule = 0, total = 0;
        foreach (var process in System.Diagnostics.Process.GetProcesses())
        {
            using (process)
            {
                if (process.Id is 0 or 4)
                {
                    continue; // Idle and System have no executable file.
                }

                total++;
                try { if (ProcessPath.Get(process) is not null) limited++; } catch (Exception) { }
                try { if (process.MainModule?.FileName is not null) mainModule++; } catch (Exception) { }
            }
        }

        Check(limited >= mainModule, "Limited-access lookup should reach at least as many processes as MainModule.");
        Console.WriteLine($"Process paths readable: {limited}/{total} with limited access, {mainModule}/{total} with MainModule.");
    }

    private static CapturedFrame Content()
    {
        var pixels = new byte[8 * 8 * 4];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            pixels[i + 1] = (byte)(i * 3);
        }

        return new CapturedFrame(8, 8, pixels);
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private sealed class ScriptedCapture : IScreenCaptureService
    {
        public ScriptedCapture(CapturedFrame? frame) => Frame = frame;

        public CapturedFrame? Frame { get; set; }
        public int Calls { get; private set; }

        public CapturedFrame CaptureWindow(IntPtr windowHandle)
        {
            Calls++;
            return Frame ?? throw new InvalidOperationException("Capture failed.");
        }
    }
}
