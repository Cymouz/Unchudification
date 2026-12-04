using System;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using Windows.Graphics.Imaging;
using Windows.Media.Capture;
using Windows.Media.Capture.Frames;
using Windows.Media.MediaProperties;

namespace Unchudification.ExerciseSystem;

/// <summary>A BGRA camera frame. The pixel buffer is owned by the receiver.</summary>
public sealed record CameraFrame(int Width, int Height, byte[] BgraPixels, DateTimeOffset Timestamp);

public sealed class CameraUnavailableException : Exception
{
    public CameraUnavailableException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}

public interface ICameraSource : IAsyncDisposable
{
    /// <summary>Raised on a background thread. Frames may be dropped when the consumer is busy.</summary>
    event EventHandler<CameraFrame>? FrameArrived;

    Task StartAsync(CancellationToken cancellationToken);
    Task StopAsync();
}

/// <summary>
/// On-demand webcam capture through Windows.Media.Capture. Nothing is opened until
/// <see cref="StartAsync"/>; <see cref="StopAsync"/> releases the device. Frames are
/// delivered in memory only and are never written to disk or sent anywhere.
/// </summary>
public sealed class WindowsCameraSource : ICameraSource
{
    private const int PreferredWidth = 640;
    private const int MaximumWidth = 1280;
    private const int CameraInUseHResult = unchecked((int)0xC00D3704);
    private static readonly TimeSpan MinimumFrameInterval = TimeSpan.FromMilliseconds(66);

    private readonly SemaphoreSlim _lifecycle = new(1, 1);
    private MediaCapture? _capture;
    private MediaFrameReader? _reader;
    private long _lastFrameTicks;
    private int _disposed;

    public event EventHandler<CameraFrame>? FrameArrived;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await _lifecycle.WaitAsync(cancellationToken);
        try
        {
            if (_capture is not null)
            {
                return;
            }

            var groups = await MediaFrameSourceGroup.FindAllAsync();
            var selection = groups
                .Select(group => (Group: group, Info: group.SourceInfos.FirstOrDefault(info =>
                    info.SourceKind == MediaFrameSourceKind.Color &&
                    info.MediaStreamType is MediaStreamType.VideoPreview or MediaStreamType.VideoRecord)))
                .FirstOrDefault(candidate => candidate.Info is not null);
            if (selection.Info is null)
            {
                throw new CameraUnavailableException("No webcam was found.");
            }

            cancellationToken.ThrowIfCancellationRequested();
            var (capture, exclusive) = await InitializeAsync(selection.Group);
            _capture = capture;
            try
            {
                var source = capture.FrameSources[selection.Info.Id];
                if (exclusive)
                {
                    await TrySelectSmallFormatAsync(source);
                }

                _reader = await capture.CreateFrameReaderAsync(source, MediaEncodingSubtypes.Bgra8);
                _reader.AcquisitionMode = MediaFrameReaderAcquisitionMode.Realtime;
                _reader.FrameArrived += HandleFrameArrived;
                var status = await _reader.StartAsync();
                if (status != MediaFrameReaderStartStatus.Success)
                {
                    throw new CameraUnavailableException($"The webcam could not start ({status}).");
                }

                cancellationToken.ThrowIfCancellationRequested();
            }
            catch
            {
                await StopCoreAsync();
                throw;
            }
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    public async Task StopAsync()
    {
        await _lifecycle.WaitAsync();
        try
        {
            await StopCoreAsync();
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await StopAsync();
        _lifecycle.Dispose();
    }

    private static async Task<(MediaCapture Capture, bool Exclusive)> InitializeAsync(MediaFrameSourceGroup group)
    {
        foreach (var sharingMode in new[] { MediaCaptureSharingMode.ExclusiveControl, MediaCaptureSharingMode.SharedReadOnly })
        {
            var capture = new MediaCapture();
            try
            {
                await capture.InitializeAsync(new MediaCaptureInitializationSettings
                {
                    SourceGroup = group,
                    SharingMode = sharingMode,
                    MemoryPreference = MediaCaptureMemoryPreference.Cpu,
                    StreamingCaptureMode = StreamingCaptureMode.Video
                });
                return (capture, sharingMode == MediaCaptureSharingMode.ExclusiveControl);
            }
            catch (UnauthorizedAccessException exception)
            {
                capture.Dispose();
                throw new CameraUnavailableException(
                    "Camera access is blocked. Turn on \"Let desktop apps access your camera\" in " +
                    "Windows Settings > Privacy & security > Camera.",
                    exception);
            }
            catch (Exception exception) when (
                exception.HResult == CameraInUseHResult &&
                sharingMode == MediaCaptureSharingMode.ExclusiveControl)
            {
                // Another app holds the camera; try read-only sharing instead.
                capture.Dispose();
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                capture.Dispose();
                throw new CameraUnavailableException($"The webcam could not be opened: {exception.Message}", exception);
            }
        }

        throw new CameraUnavailableException("The webcam is in use by another application.");
    }

    private static async Task TrySelectSmallFormatAsync(MediaFrameSource source)
    {
        // Pose estimation runs at 192x192, so a small camera format saves CPU and USB bandwidth.
        var format = source.SupportedFormats
            .Where(item => item.VideoFormat.Width is > 0 and <= MaximumWidth &&
                           item.FrameRate.Denominator != 0 &&
                           (double)item.FrameRate.Numerator / item.FrameRate.Denominator >= 14)
            .OrderBy(item => Math.Abs((int)item.VideoFormat.Width - PreferredWidth))
            .FirstOrDefault();
        if (format is null)
        {
            return;
        }

        try
        {
            await source.SetFormatAsync(format);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // Keep the camera's default format.
        }
    }

    private async Task StopCoreAsync()
    {
        var reader = _reader;
        var capture = _capture;
        _reader = null;
        _capture = null;

        if (reader is not null)
        {
            reader.FrameArrived -= HandleFrameArrived;
            try
            {
                await reader.StopAsync();
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                // The device may already be gone; disposal below still releases it.
            }

            reader.Dispose();
        }

        capture?.Dispose();
    }

    private void HandleFrameArrived(MediaFrameReader sender, MediaFrameArrivedEventArgs args)
    {
        using var reference = sender.TryAcquireLatestFrame();
        var bitmap = reference?.VideoMediaFrame?.SoftwareBitmap;
        if (bitmap is null)
        {
            return;
        }

        var now = DateTimeOffset.UtcNow;
        var last = Interlocked.Read(ref _lastFrameTicks);
        if (now.UtcTicks - last < MinimumFrameInterval.Ticks)
        {
            return;
        }

        Interlocked.Exchange(ref _lastFrameTicks, now.UtcTicks);
        SoftwareBitmap? converted = null;
        try
        {
            var source = bitmap;
            if (bitmap.BitmapPixelFormat != BitmapPixelFormat.Bgra8)
            {
                converted = SoftwareBitmap.Convert(bitmap, BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore);
                source = converted;
            }

            var pixels = new byte[checked(source.PixelWidth * source.PixelHeight * 4)];
            source.CopyToBuffer(pixels.AsBuffer());
            FrameArrived?.Invoke(this, new CameraFrame(source.PixelWidth, source.PixelHeight, pixels, now));
        }
        finally
        {
            converted?.Dispose();
        }
    }
}
