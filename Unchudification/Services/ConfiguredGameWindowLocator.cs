using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Unchudification.Models;

namespace Unchudification.Services;

public sealed class ConfiguredGameWindowLocator : IGameWindowLocator
{
    public GameWindowLookupResult FindWindow(GameProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (string.IsNullOrWhiteSpace(profile.ExecutablePath))
        {
            return Missing("The selected game has no executable path configured.");
        }

        var executablePath = Path.GetFullPath(profile.ExecutablePath);
        var processName = Path.GetFileNameWithoutExtension(executablePath);
        var foundProcessWithoutWindow = false;
        var accessFailureCount = 0;

        foreach (var process in Process.GetProcessesByName(processName))
        {
            using (process)
            {
                try
                {
                    if (!string.Equals(
                            ProcessPath.Get(process.Id),
                            executablePath,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (process.MainWindowHandle == IntPtr.Zero)
                    {
                        foundProcessWithoutWindow = true;
                        continue;
                    }

                    return new GameWindowLookupResult(
                        Found: true,
                        ProcessId: process.Id,
                        WindowHandle: process.MainWindowHandle,
                        Status: $"Found {profile.Name} window (PID {process.Id}).");
                }
                catch (InvalidOperationException)
                {
                    continue;
                }
                catch (Win32Exception)
                {
                    accessFailureCount++;
                }
            }
        }

        if (foundProcessWithoutWindow)
        {
            return Missing("The configured game is running, but Windows reports no main window for it.");
        }

        if (accessFailureCount > 0)
        {
            return Missing(
                $"Could not inspect {accessFailureCount} matching process(es). Try running both applications at the same privilege level.");
        }

        return Missing("The configured game is not currently running.");
    }

    private static GameWindowLookupResult Missing(string status) =>
        new(Found: false, ProcessId: null, WindowHandle: IntPtr.Zero, Status: status);
}
