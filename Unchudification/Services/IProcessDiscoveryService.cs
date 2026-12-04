using System.Collections.Generic;
using Unchudification.Models;

namespace Unchudification.Services;

public interface IProcessDiscoveryService
{
    IReadOnlyList<RunningProcessInfo> GetRunningProcesses();
}
