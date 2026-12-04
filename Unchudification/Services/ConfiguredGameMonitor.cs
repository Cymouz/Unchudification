using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using Unchudification.Models;

namespace Unchudification.Services;

public sealed class ConfiguredGameMonitor : IConfiguredGameMonitor
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2);

    private readonly object _gate = new();
    private readonly Dictionary<int, DetectedProcess> _activeProcesses = new();
    private readonly HashSet<int> _reportedAccessFailures = new();
    private ProfileTarget[] _targets = Array.Empty<ProfileTarget>();
    private Timer? _timer;
    private long _profileVersion;
    private int _isPolling;
    private bool _disposed;

    public event EventHandler<GameProcessChangedEventArgs>? GameProcessChanged;
    public event EventHandler<GameProcessMonitorErrorEventArgs>? MonitoringError;

    public void SetProfiles(IEnumerable<GameProfile> profiles)
    {
        ArgumentNullException.ThrowIfNull(profiles);

        var profileErrors = new List<string>();
        var targets = CreateTargets(profiles, profileErrors);
        GameProcessChangedEventArgs[] stoppedProcesses;

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _profileVersion++;
            _targets = targets;

            if (targets.Length == 0)
            {
                _timer?.Dispose();
                _timer = null;
                stoppedProcesses = _activeProcesses
                    .Select(pair => new GameProcessChangedEventArgs(
                        pair.Value.GameName,
                        pair.Key,
                        isRunning: false,
                        pair.Value.ExecutablePath))
                    .ToArray();
                _activeProcesses.Clear();
                _reportedAccessFailures.Clear();
            }
            else
            {
                stoppedProcesses = Array.Empty<GameProcessChangedEventArgs>();
                _timer ??= new Timer(Poll, null, TimeSpan.Zero, PollInterval);
            }
        }

        foreach (var stoppedProcess in stoppedProcesses)
        {
            GameProcessChanged?.Invoke(this, stoppedProcess);
        }

        foreach (var error in profileErrors)
        {
            MonitoringError?.Invoke(this, new GameProcessMonitorErrorEventArgs(error));
        }
    }

    public void Dispose()
    {
        Timer? timer;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            timer = _timer;
            _timer = null;
            _targets = Array.Empty<ProfileTarget>();
            _activeProcesses.Clear();
            _reportedAccessFailures.Clear();
        }

        if (timer is not null)
        {
            using var callbackCompleted = new ManualResetEvent(initialState: false);
            if (timer.Dispose(callbackCompleted))
            {
                callbackCompleted.WaitOne();
            }
        }
    }

    private static ProfileTarget[] CreateTargets(
        IEnumerable<GameProfile> profiles,
        ICollection<string> errors)
    {
        var targets = new List<ProfileTarget>();

        foreach (var profile in profiles)
        {
            if (!profile.IsEnabled || string.IsNullOrWhiteSpace(profile.ExecutablePath))
            {
                continue;
            }

            try
            {
                var executablePath = Path.GetFullPath(profile.ExecutablePath);
                var executableName = Path.GetFileNameWithoutExtension(executablePath);
                if (!string.IsNullOrWhiteSpace(executableName))
                {
                    targets.Add(new ProfileTarget(profile.Name, executableName, executablePath));
                }
            }
            catch (Exception exception) when (
                exception is ArgumentException or
                NotSupportedException or
                PathTooLongException)
            {
                errors.Add(
                    $"Invalid executable path for game profile '{profile.Name}': {exception.Message}");
            }
        }

        return targets
            .GroupBy(target => target.ExecutablePath, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .ToArray();
    }

    private void Poll(object? state)
    {
        if (Interlocked.Exchange(ref _isPolling, 1) != 0)
        {
            return;
        }

        try
        {
            PollCore();
        }
        finally
        {
            Volatile.Write(ref _isPolling, 0);
        }
    }

    private void PollCore()
    {
        ProfileTarget[] targets;
        long profileVersion;

        lock (_gate)
        {
            if (_disposed || _targets.Length == 0)
            {
                return;
            }

            targets = _targets;
            profileVersion = _profileVersion;
        }

        var detectedProcesses = new Dictionary<int, DetectedProcess>();
        var candidateProcessIds = new HashSet<int>();
        var newAccessErrors = new List<string>();

        try
        {
            foreach (var targetGroup in targets.GroupBy(
                         target => target.ProcessName,
                         StringComparer.OrdinalIgnoreCase))
            {
                foreach (var process in Process.GetProcessesByName(targetGroup.Key))
                {
                    using (process)
                    {
                        int processId;
                        try
                        {
                            processId = process.Id;
                        }
                        catch (InvalidOperationException)
                        {
                            continue;
                        }

                        candidateProcessIds.Add(processId);

                        string? executablePath;
                        try
                        {
                            executablePath = ProcessPath.Get(processId);
                        }
                        catch (InvalidOperationException)
                        {
                            continue;
                        }
                        catch (Win32Exception)
                        {
                            lock (_gate)
                            {
                                if (_reportedAccessFailures.Add(processId))
                                {
                                    newAccessErrors.Add(
                                        $"Unable to verify the executable path for process ID {processId}.");
                                }
                            }

                            continue;
                        }

                        if (string.IsNullOrWhiteSpace(executablePath))
                        {
                            continue;
                        }

                        var matchedTarget = targetGroup.FirstOrDefault(target =>
                            string.Equals(
                                target.ExecutablePath,
                                executablePath,
                                StringComparison.OrdinalIgnoreCase));

                        if (matchedTarget is not null)
                        {
                            detectedProcesses[processId] = new DetectedProcess(
                                matchedTarget.GameName,
                                executablePath);
                        }

                        lock (_gate)
                        {
                            _reportedAccessFailures.Remove(processId);
                        }
                    }
                }
            }
        }
        catch (Win32Exception exception)
        {
            MonitoringError?.Invoke(
                this,
                new GameProcessMonitorErrorEventArgs(
                    $"Unable to scan configured game processes: {exception.Message}"));
            return;
        }

        GameProcessChangedEventArgs[] processChanges;
        lock (_gate)
        {
            if (_disposed || profileVersion != _profileVersion)
            {
                return;
            }

            _reportedAccessFailures.IntersectWith(candidateProcessIds);

            var stoppedProcesses = _activeProcesses
                .Where(pair =>
                    !detectedProcesses.TryGetValue(pair.Key, out var current) ||
                    !string.Equals(
                        pair.Value.GameName,
                        current.GameName,
                        StringComparison.Ordinal))
                .Select(pair => new GameProcessChangedEventArgs(
                    pair.Value.GameName,
                    pair.Key,
                    isRunning: false,
                    pair.Value.ExecutablePath));

            var startedProcesses = detectedProcesses
                .Where(pair =>
                    !_activeProcesses.TryGetValue(pair.Key, out var previous) ||
                    !string.Equals(
                        previous.GameName,
                        pair.Value.GameName,
                        StringComparison.Ordinal))
                .Select(pair => new GameProcessChangedEventArgs(
                    pair.Value.GameName,
                    pair.Key,
                    isRunning: true,
                    pair.Value.ExecutablePath));

            processChanges = stoppedProcesses.Concat(startedProcesses).ToArray();

            _activeProcesses.Clear();
            foreach (var process in detectedProcesses)
            {
                _activeProcesses.Add(process.Key, process.Value);
            }
        }

        foreach (var message in newAccessErrors)
        {
            MonitoringError?.Invoke(this, new GameProcessMonitorErrorEventArgs(message));
        }

        foreach (var processChange in processChanges)
        {
            GameProcessChanged?.Invoke(this, processChange);
        }
    }

    private sealed record ProfileTarget(string GameName, string ProcessName, string ExecutablePath);

    private sealed record DetectedProcess(string GameName, string ExecutablePath);
}
