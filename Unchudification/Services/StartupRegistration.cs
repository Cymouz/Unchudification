using System.IO;
using Microsoft.Win32;

namespace Unchudification.Services;

/// <summary>
/// Adds or removes the per-user "run at sign-in" entry. It uses
/// HKCU\Software\Microsoft\Windows\CurrentVersion\Run, which needs no administrator rights
/// and shows up in Task Manager's Startup apps list, where users can also turn it off.
/// </summary>
/// <remarks>
/// The registry is the source of truth (not settings.json), so turning the entry off in
/// Task Manager or deleting it by hand is reflected the next time the app reads it.
/// </remarks>
public sealed class StartupRegistration
{
    public const string DefaultKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public const string ValueName = "Unchudification";
    public const string MinimizedArgument = "--minimized";

    private readonly string _keyPath;
    private readonly string _executablePath;

    public StartupRegistration()
        : this(DefaultKeyPath, Environment.ProcessPath ?? string.Empty)
    {
    }

    /// <summary>Tests pass a scratch key so they never touch the real Run key.</summary>
    public StartupRegistration(string keyPath, string executablePath)
    {
        _keyPath = keyPath;
        _executablePath = executablePath;
    }

    /// <summary>The command line written to the registry: quoted path plus --minimized.</summary>
    public string Command => $"\"{_executablePath}\" {MinimizedArgument}";

    /// <summary>True when the entry exists and points at this copy of the app.</summary>
    public bool IsEnabled
    {
        get
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(_keyPath);
                return key?.GetValue(ValueName) is string value &&
                       PointsAtThisExecutable(value);
            }
            catch (Exception exception) when (exception is System.Security.SecurityException or UnauthorizedAccessException or IOException or ArgumentException or NotSupportedException)
            {
                // ArgumentException/NotSupportedException: a hand-edited value with a bad path.
                return false;
            }
        }
    }

    /// <summary>Writes or deletes the entry. Returns false if the registry refused.</summary>
    public bool TrySetEnabled(bool enabled)
    {
        if (enabled && string.IsNullOrWhiteSpace(_executablePath))
        {
            return false;
        }

        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(_keyPath, writable: true);
            if (enabled)
            {
                key.SetValue(ValueName, Command, RegistryValueKind.String);
            }
            else
            {
                key.DeleteValue(ValueName, throwOnMissingValue: false);
            }

            return true;
        }
        catch (Exception exception) when (exception is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return false;
        }
    }

    private bool PointsAtThisExecutable(string command)
    {
        // The value is "<path>" --minimized; compare only the path so a moved or
        // reinstalled copy shows as off instead of launching a stale executable.
        var trimmed = command.Trim();
        string path;
        if (trimmed.StartsWith('"'))
        {
            var end = trimmed.IndexOf('"', 1);
            path = end > 0 ? trimmed[1..end] : trimmed.Trim('"');
        }
        else
        {
            var space = trimmed.IndexOf(' ');
            path = space > 0 ? trimmed[..space] : trimmed;
        }

        return string.Equals(
            Path.GetFullPath(path),
            Path.GetFullPath(_executablePath),
            StringComparison.OrdinalIgnoreCase);
    }
}
