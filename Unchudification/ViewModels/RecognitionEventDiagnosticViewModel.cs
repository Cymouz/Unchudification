using Unchudification.Models;

namespace Unchudification.ViewModels;

public sealed class RecognitionEventDiagnosticViewModel
{
    public RecognitionEventDiagnosticViewModel(GameRecognitionResult result)
    {
        EventName = result.EventName;
        Status = result.EventDetected
            ? "Detected"
            : result.IsConfirmed
                ? "Confirmed (cooldown)"
                : result.IsPositive
                    ? "Awaiting confirmation"
                    : "No match";
        Confidence = result.Confidence.ToString("P1");
        Cooldown = result.CooldownRemaining > TimeSpan.Zero
            ? result.CooldownRemaining.ToString(@"mm\:ss")
            : "Ready";
    }

    public string EventName { get; }
    public string Status { get; }
    public string Confidence { get; }
    public string Cooldown { get; }
}
