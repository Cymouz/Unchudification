using System.IO;
using System.Text;

namespace Unchudification.Services;

/// <summary>
/// Appends unexpected errors to a local text file (%LOCALAPPDATA%\Unchudification\Logs\errors.log)
/// so problems can be diagnosed after the fact. Never uploaded; the file is trimmed to ~1 MB.
/// </summary>
public static class CrashLog
{
    private const long MaximumBytes = 1024 * 1024;
    private static readonly object Gate = new();

    public static string DefaultPath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Unchudification", "Logs", "errors.log");

    /// <summary>Records an error; returns false if the log could not be written (never throws).</summary>
    public static bool Write(string source, Exception exception, string? path = null)
    {
        path ??= DefaultPath;
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                if (File.Exists(path) && new FileInfo(path).Length > MaximumBytes)
                {
                    // Keep the newest half so the log never grows without bound.
                    var text = File.ReadAllText(path);
                    File.WriteAllText(path, "[older entries trimmed]" + Environment.NewLine + text[(text.Length / 2)..]);
                }

                var entry = new StringBuilder()
                    .Append('[').Append(DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss zzz")).Append("] ")
                    .Append(source).Append(" (version ")
                    .Append(typeof(CrashLog).Assembly.GetName().Version).AppendLine(")")
                    .AppendLine(exception.ToString())
                    .AppendLine();
                File.AppendAllText(path, entry.ToString());
                return true;
            }
        }
        catch (Exception)
        {
            return false;
        }
    }
}
