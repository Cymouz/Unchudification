using Unchudification.Models;

namespace Unchudification.Services;

/// <summary>
/// Captures with PrintWindow (cheap, no border) and switches a window to Windows Graphics
/// Capture when PrintWindow only returns blank images but Graphics Capture shows content.
/// The choice is remembered per window handle for as long as the window exists.
/// </summary>
public sealed class FallbackCaptureService : IScreenCaptureService, IDisposable
{
    /// <summary>After Graphics Capture also returns nothing useful, wait this long before trying it again.</summary>
    public static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(30);

    private readonly IScreenCaptureService _primary;
    private readonly IScreenCaptureService? _fallback;
    private readonly Func<DateTimeOffset> _clock;
    private readonly object _gate = new();
    private readonly HashSet<IntPtr> _useFallback = new();
    private readonly Dictionary<IntPtr, DateTimeOffset> _retryAfter = new();

    public FallbackCaptureService()
        : this(new PrintWindowCaptureService(),
               WindowsGraphicsCaptureService.IsSupported ? new WindowsGraphicsCaptureService() : null,
               () => DateTimeOffset.UtcNow)
    {
    }

    public FallbackCaptureService(IScreenCaptureService primary, IScreenCaptureService? fallback, Func<DateTimeOffset> clock)
    {
        _primary = primary;
        _fallback = fallback;
        _clock = clock;
    }

    /// <summary>"PrintWindow" or "Windows Graphics Capture": the method used for the last capture.</summary>
    public string LastMethod { get; private set; } = "PrintWindow";

    public CapturedFrame CaptureWindow(IntPtr windowHandle)
    {
        lock (_gate)
        {
            if (_fallback is not null && _useFallback.Contains(windowHandle))
            {
                try
                {
                    var frame = _fallback.CaptureWindow(windowHandle);
                    LastMethod = "Windows Graphics Capture";
                    return frame;
                }
                catch (Exception)
                {
                    // The window may have changed (recreated swap chain, closed); start over with PrintWindow.
                    _useFallback.Remove(windowHandle);
                }
            }

            var printed = _primary.CaptureWindow(windowHandle);
            LastMethod = "PrintWindow";
            if (_fallback is null || !printed.IsBlank() ||
                (_retryAfter.TryGetValue(windowHandle, out var retryAt) && _clock() < retryAt))
            {
                return printed;
            }

            try
            {
                var captured = _fallback.CaptureWindow(windowHandle);
                if (!captured.IsBlank())
                {
                    _useFallback.Add(windowHandle);
                    _retryAfter.Remove(windowHandle);
                    LastMethod = "Windows Graphics Capture";
                    return captured;
                }
            }
            catch (Exception)
            {
                // Graphics Capture unsupported for this window; PrintWindow's frame is all there is.
            }

            // Both blank: probably a genuinely dark screen. Do not keep a capture session open.
            (_fallback as WindowsGraphicsCaptureService)?.Release();
            _retryAfter[windowHandle] = _clock() + RetryDelay;
            return printed;
        }
    }

    public void Dispose() => (_fallback as IDisposable)?.Dispose();
}
