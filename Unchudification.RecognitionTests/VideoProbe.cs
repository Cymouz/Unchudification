using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using Unchudification.ExerciseSystem;
using Windows.Graphics.Imaging;
using Windows.Media.Editing;
using Windows.Storage;

/// <summary>
/// Developer tool: runs the real pose model and push-up detector over a local video file
/// (decoded by Windows; nothing is uploaded) and prints the elbow-angle trace and events.
/// Usage: --video-probe file [fps] [frameDumpFolder]
/// </summary>
static class VideoProbe
{
    public static int Run(string path, double fps, string? dumpFolder)
    {
        var file = StorageFile.GetFileFromPathAsync(Path.GetFullPath(path)).AsTask().GetAwaiter().GetResult();
        var clip = MediaClip.CreateFromFileAsync(file).AsTask().GetAwaiter().GetResult();
        var composition = new MediaComposition();
        composition.Clips.Add(clip);
        var duration = clip.OriginalDuration;
        var properties = clip.GetVideoEncodingProperties();
        int width = (int)properties.Width, height = (int)properties.Height;
        Console.WriteLine($"{Path.GetFileName(path)}: {width}x{height}, {duration.TotalSeconds:F1} s, sampling {fps} fps.");

        using var estimator = new MoveNetPoseEstimator(MoveNetPoseEstimator.DefaultModelPath);
        var detector = new PushUpDetector();
        var counted = 0;
        var declined = 0;
        var trace = new System.Text.StringBuilder();
        var times = new List<TimeSpan>();
        for (var t = TimeSpan.Zero; t < duration; t += TimeSpan.FromSeconds(1 / fps))
        {
            times.Add(t);
        }

        const int batch = 40;
        for (var start = 0; start < times.Count; start += batch)
        {
            var slice = times.Skip(start).Take(batch).ToList();
            var thumbnails = composition.GetThumbnailsAsync(slice, width, height, VideoFramePrecision.NearestFrame)
                .AsTask().GetAwaiter().GetResult();
            for (var i = 0; i < thumbnails.Count; i++)
            {
                using var stream = thumbnails[i];
                var decoder = BitmapDecoder.CreateAsync(stream).AsTask().GetAwaiter().GetResult();
                using var bitmap = decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied).AsTask().GetAwaiter().GetResult();
                var pixels = new byte[bitmap.PixelWidth * bitmap.PixelHeight * 4];
                bitmap.CopyToBuffer(pixels.AsBuffer());
                var frame = new CameraFrame(bitmap.PixelWidth, bitmap.PixelHeight, pixels, DateTimeOffset.UtcNow);
                var pose = estimator.Estimate(frame);
                var update = detector.Process(pose);
                var time = slice[i];
                if (update.Event == PushUpEvent.Counted)
                {
                    counted++;
                }
                else if (update.Event == PushUpEvent.Declined)
                {
                    declined++;
                }

                var angle = update.ElbowAngle is { } a ? $"{a,5:F0}" : "    -";
                trace.AppendLine($"{time.TotalSeconds,6:F1}s angle {angle} {update.Phase,-8} {(update.Event == PushUpEvent.None ? string.Empty : update.Event.ToString())}");
                var range = Environment.GetEnvironmentVariable("UNCHUD_DUMP_RANGE")?.Split('-');
                var inRange = range is { Length: 2 } &&
                              time.TotalSeconds >= double.Parse(range[0], System.Globalization.CultureInfo.InvariantCulture) &&
                              time.TotalSeconds <= double.Parse(range[1], System.Globalization.CultureInfo.InvariantCulture);
                if (dumpFolder is not null && (update.Event != PushUpEvent.None || inRange))
                {
                    Directory.CreateDirectory(dumpFolder);
                    SaveJpeg(pixels, bitmap.PixelWidth, bitmap.PixelHeight,
                        Path.Combine(dumpFolder, $"{Path.GetFileNameWithoutExtension(path)}-{time.TotalSeconds:000.0}-{update.Event}.png"));
                }
            }
        }

        Console.Write(trace);
        Console.WriteLine($"Counted {counted} push-ups, declined {declined} half reps.");
        return 0;
    }

    private static void SaveJpeg(byte[] pixels, int width, int height, string path)
    {
        var thread = new Thread(() =>
        {
            var source = System.Windows.Media.Imaging.BitmapSource.Create(width, height, 96, 96,
                System.Windows.Media.PixelFormats.Bgra32, null, pixels, width * 4);
            var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(source));
            using var output = File.Create(path);
            encoder.Save(output);
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
    }
}
