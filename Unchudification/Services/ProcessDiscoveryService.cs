using System;
using System.Collections.Generic;
using System.Diagnostics;
using Unchudification.Models;

namespace Unchudification.Services;

public sealed class ProcessDiscoveryService : IProcessDiscoveryService
{
    public IReadOnlyList<RunningProcessInfo> GetRunningProcesses()
    {
        var processes = new List<RunningProcessInfo>();

        foreach (var process in Process.GetProcesses())
        {
            try
            {
                var executablePath = ProcessPath.Get(process.Id);
                if (!string.IsNullOrWhiteSpace(executablePath))
                {
                    processes.Add(new RunningProcessInfo
                    {
                        ProcessId = process.Id,
                        Name = process.ProcessName,
                        ExecutablePath = executablePath
                    });
                }
            }
            catch
            {
                // Some protected processes do not expose executable details.
            }
            finally
            {
                process.Dispose();
            }
        }

        processes.Sort((left, right) =>
            StringComparer.OrdinalIgnoreCase.Compare(left.Name, right.Name));

        return processes;
    }
}
