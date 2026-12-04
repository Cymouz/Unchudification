using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Unchudification.Services;

public interface IProcessWindowResolver
{
    /// <summary>
    /// Returns the window to capture for a process, or <see cref="IntPtr.Zero"/> when none is suitable.
    /// When <paramref name="foregroundOnly"/> is set, only a foreground window owned by the process qualifies.
    /// </summary>
    IntPtr Resolve(int processId, bool foregroundOnly);
}

/// <summary>
/// Resolves game windows with cheap Win32 calls. The foreground check runs first, so an
/// unfocused game costs two API calls per tick and never allocates a Process object.
/// </summary>
public sealed class Win32ProcessWindowResolver : IProcessWindowResolver
{
    public IntPtr Resolve(int processId, bool foregroundOnly)
    {
        var foreground = GetForegroundWindow();
        if (foreground != IntPtr.Zero)
        {
            GetWindowThreadProcessId(foreground, out var foregroundProcessId);
            if (foregroundProcessId == (uint)processId)
            {
                return foreground;
            }
        }

        if (foregroundOnly)
        {
            return IntPtr.Zero;
        }

        try
        {
            using var process = Process.GetProcessById(processId);
            return process.MainWindowHandle;
        }
        catch (ArgumentException)
        {
            return IntPtr.Zero;
        }
        catch (InvalidOperationException)
        {
            return IntPtr.Zero;
        }
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetWindowThreadProcessId(IntPtr windowHandle, out uint processId);
}
