using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Unchudification.Services;

/// <summary>
/// Reads a process's executable path with only PROCESS_QUERY_LIMITED_INFORMATION access.
/// Unlike <see cref="Process.MainModule"/>, this never opens the process for memory reading,
/// so it works for elevated and anti-cheat-protected games and does not touch their memory.
/// </summary>
public static class ProcessPath
{
    private const uint QueryLimitedInformation = 0x1000;

    /// <summary>The full executable path, or null if the process exited.</summary>
    /// <exception cref="Win32Exception">Access was denied (rare with limited access).</exception>
    public static string? Get(Process process) => Get(process.Id);

    public static string? Get(int processId)
    {
        var handle = OpenProcess(QueryLimitedInformation, false, processId);
        if (handle == IntPtr.Zero)
        {
            var error = Marshal.GetLastWin32Error();
            // ERROR_INVALID_PARAMETER: the process no longer exists.
            return error == 87 ? null : throw new Win32Exception(error);
        }

        try
        {
            var buffer = new StringBuilder(1024);
            var size = buffer.Capacity;
            if (!QueryFullProcessImageName(handle, 0, buffer, ref size))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error());
            }

            return buffer.ToString(0, size);
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inheritHandle, int processId);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "QueryFullProcessImageNameW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageName(IntPtr process, uint flags, StringBuilder name, ref int size);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);
}
