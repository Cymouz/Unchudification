using System;

namespace Unchudification.Services;

public sealed class GameProcessMonitorErrorEventArgs : EventArgs
{
    public GameProcessMonitorErrorEventArgs(string message)
    {
        Message = message;
    }

    public string Message { get; }
}
