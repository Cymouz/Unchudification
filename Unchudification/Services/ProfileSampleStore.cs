using System;
using System.IO;
using System.Linq;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Unchudification.Models;

namespace Unchudification.Services;

/// <summary>
/// Keeps the death screen each recognition profile was made from, so the Detection page can
/// show what every area looks at, also after a restart. One lossless PNG per game in
/// %LOCALAPPDATA%\Unchudification\Samples; stays on this PC and is deleted with the profile.
/// </summary>
public sealed class ProfileSampleStore
{
    private readonly string _directory;

    public ProfileSampleStore(string? directory = null)
    {
        _directory = directory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Unchudification",
            "Samples");
    }

    public string PathFor(GameProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var key = string.IsNullOrWhiteSpace(profile.ExecutableName) ? profile.Name : profile.ExecutableName;
        var safe = new string((key ?? "game").Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.' ? c : '_').ToArray());
        return Path.Combine(_directory, (string.IsNullOrWhiteSpace(safe) ? "game" : safe.ToLowerInvariant()) + "-death.png");
    }

    public bool Has(GameProfile profile) => File.Exists(PathFor(profile));

    /// <summary>Saves the sample; returns false if it couldn't be written (never throws).</summary>
    public bool Save(GameProfile profile, CapturedFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        var path = PathFor(profile);
        try
        {
            Directory.CreateDirectory(_directory);
            var bitmap = BitmapSource.Create(
                frame.Width, frame.Height, 96, 96, PixelFormats.Bgra32, null,
                frame.BgraPixels.ToArray(), checked(frame.Width * 4));
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            var temporary = path + ".tmp";
            using (var stream = File.Create(temporary))
            {
                encoder.Save(stream);
            }

            File.Move(temporary, path, overwrite: true);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return false;
        }
    }

    /// <summary>Loads the saved sample, or null if there is none or it can't be read.</summary>
    public CapturedFrame? TryLoad(GameProfile profile)
    {
        var path = PathFor(profile);
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            using var stream = File.OpenRead(path);
            var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            var source = new FormatConvertedBitmap(decoder.Frames[0], PixelFormats.Bgra32, null, 0);
            var width = source.PixelWidth;
            var height = source.PixelHeight;
            var pixels = new byte[checked(width * height * 4)];
            source.CopyPixels(pixels, width * 4, 0);
            return new CapturedFrame(width, height, pixels);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
                                              NotSupportedException or FileFormatException or
                                              ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    public void Delete(GameProfile profile)
    {
        try
        {
            File.Delete(PathFor(profile));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }
}
