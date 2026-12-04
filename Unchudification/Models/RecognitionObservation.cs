namespace Unchudification.Models;

public sealed record RecognitionObservation(
    bool IsPositive,
    double Confidence,
    string Details);
