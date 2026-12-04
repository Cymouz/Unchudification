namespace Unchudification.Models;

public sealed class RunningProcessInfo
{
    public int ProcessId { get; init; }
    public string Name { get; init; } = string.Empty;
    public string ExecutablePath { get; init; } = string.Empty;
}
