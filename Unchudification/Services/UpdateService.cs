using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Unchudification.Services;

/// <summary>A newer release found on GitHub.</summary>
public sealed record AvailableUpdate(
    Version Version,
    Uri ReleasePage,
    Uri? InstallerUrl,
    long InstallerSize,
    string? InstallerSha256);

/// <summary>
/// Looks for new versions in the project's GitHub releases and downloads the installer.
/// Only the GitHub API and the release's own download link are contacted; nothing about the
/// user is sent beyond the request itself. A download is used only if its size and SHA-256
/// match what GitHub lists for that file.
/// </summary>
public sealed class UpdateService
{
    public const string Repository = "Cymouz/Unchudification";
    public static readonly Uri LatestReleaseApi = new($"https://api.github.com/repos/{Repository}/releases/latest");
    private const string DownloadPrefix = $"https://github.com/{Repository}/releases/download/";
    private const string ReleasePagePrefix = $"https://github.com/{Repository}/releases/";

    private readonly HttpClient _http;
    private readonly string _downloadDirectory;

    public UpdateService(HttpMessageHandler? handler = null, string? downloadDirectory = null, Version? currentVersion = null)
    {
        _http = handler is null ? new HttpClient() : new HttpClient(handler);
        _http.Timeout = TimeSpan.FromMinutes(10);
        _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Unchudification-Updater", "1"));
        _downloadDirectory = downloadDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Unchudification",
            "Updates");
        CurrentVersion = currentVersion ?? ReadCurrentVersion();
    }

    public Version CurrentVersion { get; }

    /// <summary>
    /// True for a copy installed by Setup.exe. Portable and development copies are only told
    /// about new versions; replacing their files is left to the user.
    /// </summary>
    public static bool IsInstalledCopy
    {
        get
        {
            var installFolder = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Programs",
                "Unchudification");
            return string.Equals(
                       Path.TrimEndingDirectorySeparator(Path.GetFullPath(AppContext.BaseDirectory)),
                       Path.GetFullPath(installFolder),
                       StringComparison.OrdinalIgnoreCase) &&
                   File.Exists(Path.Combine(installFolder, "unins000.exe"));
        }
    }

    /// <summary>Returns the latest release if it is newer than this copy, otherwise null.</summary>
    public async Task<AvailableUpdate?> CheckAsync(CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, LatestReleaseApi);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        using var response = await _http.SendAsync(request, cancellationToken);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return null; // No releases yet.
        }

        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        return ParseRelease(document.RootElement, CurrentVersion);
    }

    /// <summary>Picks the version and the Setup.exe asset out of a GitHub release.</summary>
    public static AvailableUpdate? ParseRelease(JsonElement release, Version currentVersion)
    {
        if (release.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True ||
            release.TryGetProperty("prerelease", out var pre) && pre.ValueKind == JsonValueKind.True)
        {
            return null;
        }

        var tag = release.TryGetProperty("tag_name", out var tagValue) ? tagValue.GetString() : null;
        if (!TryParseVersion(tag, out var version) || Normalize(version) <= Normalize(currentVersion))
        {
            return null;
        }

        var page = release.TryGetProperty("html_url", out var pageValue) &&
                   Uri.TryCreate(pageValue.GetString(), UriKind.Absolute, out var pageUri) &&
                   pageUri.AbsoluteUri.StartsWith(ReleasePagePrefix, StringComparison.OrdinalIgnoreCase)
            ? pageUri
            : new Uri(ReleasePagePrefix + "latest");

        if (release.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
        {
            foreach (var asset in assets.EnumerateArray())
            {
                var name = asset.TryGetProperty("name", out var nameValue) ? nameValue.GetString() : null;
                var url = asset.TryGetProperty("browser_download_url", out var urlValue) ? urlValue.GetString() : null;
                if (name is null || url is null ||
                    !name.StartsWith("Unchudification-Setup-", StringComparison.OrdinalIgnoreCase) ||
                    !name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
                    !url.StartsWith(DownloadPrefix, StringComparison.OrdinalIgnoreCase) ||
                    !Uri.TryCreate(url, UriKind.Absolute, out var downloadUri))
                {
                    continue;
                }

                var size = asset.TryGetProperty("size", out var sizeValue) && sizeValue.TryGetInt64(out var bytes) ? bytes : 0;
                var digest = asset.TryGetProperty("digest", out var digestValue) ? digestValue.GetString() : null;
                var sha256 = digest is not null && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) &&
                             digest.Length == 7 + 64
                    ? digest[7..].ToLowerInvariant()
                    : null;
                return new AvailableUpdate(version, page, downloadUri, size, sha256);
            }
        }

        return new AvailableUpdate(version, page, null, 0, null);
    }

    /// <summary>
    /// Downloads the installer and checks it against GitHub's size and SHA-256. Returns the
    /// file path, or throws if the file can't be verified (it is then deleted).
    /// </summary>
    public async Task<string> DownloadAsync(AvailableUpdate update, CancellationToken cancellationToken = default)
    {
        if (update.InstallerUrl is null || update.InstallerSha256 is null || update.InstallerSize <= 0)
        {
            throw new InvalidOperationException("This release has no verifiable installer.");
        }

        Directory.CreateDirectory(_downloadDirectory);
        // Old installers are no longer needed.
        foreach (var old in Directory.EnumerateFiles(_downloadDirectory))
        {
            TryDelete(old);
        }

        var target = Path.Combine(_downloadDirectory, $"Unchudification-Setup-{update.Version}.exe");
        var partial = target + ".partial";
        try
        {
            using (var response = await _http.GetAsync(update.InstallerUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken))
            {
                response.EnsureSuccessStatusCode();
                await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
                await using var file = new FileStream(partial, FileMode.Create, FileAccess.Write, FileShare.None);
                var buffer = new byte[81920];
                long total = 0;
                int read;
                while ((read = await source.ReadAsync(buffer, cancellationToken)) > 0)
                {
                    total += read;
                    if (total > update.InstallerSize)
                    {
                        throw new InvalidDataException("The download is larger than GitHub said it would be.");
                    }

                    await file.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                }
            }

            if (new FileInfo(partial).Length != update.InstallerSize)
            {
                throw new InvalidDataException("The download is incomplete.");
            }

            string hash;
            await using (var check = File.OpenRead(partial))
            {
                hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(check, cancellationToken));
            }

            if (!string.Equals(hash, update.InstallerSha256, StringComparison.Ordinal))
            {
                throw new InvalidDataException("The download doesn't match GitHub's checksum.");
            }

            File.Move(partial, target, overwrite: true);
            return target;
        }
        catch
        {
            TryDelete(partial);
            throw;
        }
    }

    /// <summary>
    /// Starts the downloaded installer in update mode. It waits for this app to exit, installs
    /// without questions, and starts the app again (in the tray when <paramref name="minimized"/>).
    /// The caller must exit right after this returns.
    /// </summary>
    public static void StartInstaller(string installerPath, bool minimized)
    {
        var arguments = "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /UPDATE=1" + (minimized ? " /MINIMIZED=1" : string.Empty);
        Process.Start(new ProcessStartInfo(installerPath, arguments) { UseShellExecute = false })?.Dispose();
    }

    public static bool TryParseVersion(string? tag, out Version version)
    {
        version = new Version(0, 0);
        var text = tag?.Trim().TrimStart('v', 'V');
        if (string.IsNullOrEmpty(text) || !Version.TryParse(text, out var parsed))
        {
            return false;
        }

        version = parsed;
        return true;
    }

    // 0.1.1 and 0.1.1.0 are the same version.
    private static Version Normalize(Version version) =>
        new(version.Major, version.Minor, Math.Max(0, version.Build), Math.Max(0, version.Revision));

    private static Version ReadCurrentVersion()
    {
        return typeof(UpdateService).Assembly.GetName().Version ?? new Version(0, 0);
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }
}
