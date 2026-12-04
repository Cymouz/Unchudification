using System;

namespace Unchudification.Services;

public sealed class GameProcessChangedEventArgs : EventArgs
{
    public GameProcessChangedEventArgs(
        string gameName,
        int processId,
        bool isRunning,
        string? executablePath = null)
    {
        GameName = gameName;
        ProcessId = processId;
        IsRunning = isRunning;
        ExecutablePath = executablePath;
    }

    public string GameName { get; }
    public int ProcessId { get; }
    public bool IsRunning { get; }
    public string? ExecutablePath { get; }
}
