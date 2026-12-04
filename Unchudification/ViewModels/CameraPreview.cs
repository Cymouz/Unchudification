using System;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Unchudification.ExerciseSystem;

namespace Unchudification.ViewModels;

/// <summary>
/// Shows processed camera frames with detected keypoints. Frames arrive on the pose
/// worker thread; at most one UI update is queued at a time, so a slow UI drops
/// preview frames instead of building a backlog.
/// </summary>
public sealed class CameraPreview
{
    private const float KeypointScore = 0.3f;

    private readonly Dispatcher _dispatcher;
    private readonly Action<WriteableBitmap?> _imageChanged;
    private WriteableBitmap? _image;
    private int _pending;

    public CameraPreview(Dispatcher dispatcher, Action<WriteableBitmap?> imageChanged)
    {
        _dispatcher = dispatcher;
        _imageChanged = imageChanged;
    }

    /// <summary>
    /// Called on the worker thread. <paramref name="onUiThread"/> runs on the UI thread after
    /// the frame is drawn, unless <paramref name="isCurrent"/> reports the source went stale.
    /// </summary>
    public void Present(PoseFrameResult result, Func<bool> isCurrent, Action? onUiThread = null)
    {
        if (Interlocked.Exchange(ref _pending, 1) != 0)
        {
            return;
        }

        DrawKeypoints(result);
        _dispatcher.BeginInvoke(new Action(() =>
        {
            try
            {
                if (!isCurrent())
                {
                    return;
                }

                var frame = result.Frame;
                if (_image is null || _image.PixelWidth != frame.Width || _image.PixelHeight != frame.Height)
                {
                    _image = new WriteableBitmap(frame.Width, frame.Height, 96, 96, PixelFormats.Bgr32, null);
                    _imageChanged(_image);
                }

                _image.WritePixels(new Int32Rect(0, 0, frame.Width, frame.Height), frame.BgraPixels, frame.Width * 4, 0);
                onUiThread?.Invoke();
            }
            finally
            {
                Volatile.Write(ref _pending, 0);
            }
        }), DispatcherPriority.Render);
    }

    public void Clear()
    {
        _image = null;
        _imageChanged(null);
    }

    private static void DrawKeypoints(PoseFrameResult result)
    {
        if (result.Pose is null)
        {
            return;
        }

        var frame = result.Frame;
        var radius = Math.Max(3, frame.Width / 120);
        foreach (var keypoint in result.Pose.Keypoints)
        {
            if (keypoint.Score < KeypointScore)
            {
                continue;
            }

            var centerX = (int)keypoint.X;
            var centerY = (int)keypoint.Y;
            for (var y = Math.Max(0, centerY - radius); y < Math.Min(frame.Height, centerY + radius); y++)
            {
                for (var x = Math.Max(0, centerX - radius); x < Math.Min(frame.Width, centerX + radius); x++)
                {
                    var offset = ((y * frame.Width) + x) * 4;
                    frame.BgraPixels[offset] = 0x91;
                    frame.BgraPixels[offset + 1] = 0xC9;
                    frame.BgraPixels[offset + 2] = 0x73;
                }
            }
        }
    }
}
