using System;
using System.Collections.Generic;
using Unchudification.Models;

namespace Unchudification.Services;

public interface IConfiguredGameMonitor : IDisposable
{
    event EventHandler<GameProcessChangedEventArgs>? GameProcessChanged;
    event EventHandler<GameProcessMonitorErrorEventArgs>? MonitoringError;

    void SetProfiles(IEnumerable<GameProfile> profiles);
}
