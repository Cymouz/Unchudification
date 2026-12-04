using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Unchudification.Services;
using Unchudification.ViewModels;

/// <summary>Checks for automatic updates, against a fake GitHub (no network).</summary>
static class UpdateTests
{
    private const string Api = "https://api.github.com/repos/Cymouz/Unchudification/releases/latest";
    private const string Download = "https://github.com/Cymouz/Unchudification/releases/download/v0.2.0/Unchudification-Setup-0.2.0.exe";

    public static void Run()
    {
        ParsesReleases();
        DownloadIsVerified().GetAwaiter().GetResult();
        InstallsOnlyWhenIdle().GetAwaiter().GetResult();
        Console.WriteLine("Update check, verified download, and install-when-idle checks passed.");
    }

    private static void ParsesReleases()
    {
        var current = new Version(0, 1, 1);
        var newer = UpdateService.ParseRelease(Release("v0.2.0", Download, "sha256:" + new string('a', 64)), current);
        Check(newer is { InstallerUrl: not null, InstallerSha256: not null } && newer.Version == new Version(0, 2, 0),
            "A newer release with a Setup.exe should be offered.");
        Check(UpdateService.ParseRelease(Release("v0.1.1", Download, null), new Version(0, 1, 1, 0)) is null,
            "The same version (0.1.1 vs 0.1.1.0) is not an update.");
        Check(UpdateService.ParseRelease(Release("v0.1.0", Download, null), current) is null,
            "An older release is not an update.");
        Check(UpdateService.ParseRelease(Release("v0.2.0", Download, null, prerelease: true), current) is null,
            "Pre-releases are not offered.");
        Check(UpdateService.ParseRelease(Release("nonsense", Download, null), current) is null,
            "A tag that isn't a version is ignored.");

        var elsewhere = UpdateService.ParseRelease(
            Release("v0.2.0", "https://example.com/Unchudification-Setup-0.2.0.exe", "sha256:" + new string('a', 64)), current);
        Check(elsewhere is { InstallerUrl: null }, "An installer hosted anywhere but this repository's releases is never used.");
        var unhashed = UpdateService.ParseRelease(Release("v0.2.0", Download, null), current);
        Check(unhashed is { InstallerSha256: null }, "Without a checksum the installer can't be verified.");
    }

    private static async Task DownloadIsVerified()
    {
        var payload = Encoding.ASCII.GetBytes("pretend installer");
        var directory = TempDirectory();
        try
        {
            var good = new AvailableUpdate(new Version(0, 2, 0), new Uri("https://github.com/Cymouz/Unchudification/releases/tag/v0.2.0"),
                new Uri(Download), payload.Length, Sha256(payload));
            var service = new UpdateService(new FakeGitHub(_ => payload), directory, new Version(0, 1, 1));
            var path = await service.DownloadAsync(good);
            Check(File.Exists(path) && File.ReadAllBytes(path).SequenceEqual(payload), "A verified download should be kept.");

            var tampered = good with { InstallerSha256 = new string('0', 64) };
            var rejected = false;
            try
            {
                await service.DownloadAsync(tampered);
            }
            catch (InvalidDataException)
            {
                rejected = true;
            }

            Check(rejected && Directory.GetFiles(directory).Length == 0,
                "A download that doesn't match the checksum must be rejected and deleted.");

            var unverifiable = good with { InstallerSha256 = null };
            var refused = false;
            try
            {
                await service.DownloadAsync(unverifiable);
            }
            catch (InvalidOperationException)
            {
                refused = true;
            }

            Check(refused, "An installer without a checksum must not be downloaded.");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static async Task InstallsOnlyWhenIdle()
    {
        var payload = Encoding.ASCII.GetBytes("pretend installer 2");
        var release = Release("v0.2.0", Download, "sha256:" + Sha256(payload), size: payload.Length).GetRawText();
        var directory = TempDirectory();
        try
        {
            var requests = 0;
            var github = new FakeGitHub(uri =>
            {
                requests++;
                return uri.AbsoluteUri == Api ? Encoding.UTF8.GetBytes(release) : payload;
            });
            var store = new AppSettingsStore(Path.Combine(directory, "settings.json"));
            var settings = new AppSettings();
            var now = new DateTimeOffset(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);
            var idle = false;
            var updates = new UpdatesViewModel(
                new UpdateService(github, Path.Combine(directory, "Updates"), new Version(0, 1, 1)),
                settings, store, () => idle, canInstall: true, () => now, startTimer: false);
            var windowVisible = true;
            updates.IsWindowVisible = () => windowVisible;
            UpdateInstallRequest? requested = null;
            updates.InstallRequested += (_, request) => requested = request;

            await updates.TickAsync();
            Check(updates.IsUpdateReady && requests == 2 && settings.LastUpdateCheck == now,
                $"A due check should find and download the update ({updates.Status}).");
            Check(requested is null, "It must not install while a game is running.");

            idle = true;
            await updates.TickAsync();
            Check(requested is null, "It must not install while the window is open.");
            Check(requests == 2, "A downloaded update should not be checked or downloaded again.");

            windowVisible = false;
            await updates.TickAsync();
            Check(requested is { Minimized: true } && File.Exists(requested.InstallerPath),
                "With no game running and the window closed it should install and come back in the tray.");

            // Turned off: no checks at all.
            var quiet = new UpdatesViewModel(
                new UpdateService(github, Path.Combine(directory, "Quiet"), new Version(0, 1, 1)),
                new AppSettings { AutomaticUpdates = false }, store, () => true, canInstall: true, () => now, startTimer: false);
            var before = requests;
            await quiet.TickAsync();
            Check(requests == before, "With automatic updates off nothing should be contacted.");

            // A portable copy is told, not updated.
            var portable = new UpdatesViewModel(
                new UpdateService(github, Path.Combine(directory, "Portable"), new Version(0, 1, 1)),
                new AppSettings(), store, () => true, canInstall: false, () => now, startTimer: false);
            await portable.CheckAsync(manual: true);
            Check(!portable.IsUpdateReady && portable.ShowReleasePageLink && portable.Status.Contains("0.2.0"),
                "A portable copy should only show that a new version exists.");

            // Offline: a calm message, nothing thrown.
            var offline = new UpdatesViewModel(
                new UpdateService(new FakeGitHub(_ => throw new HttpRequestException("offline")), Path.Combine(directory, "Offline"), new Version(0, 1, 1)),
                new AppSettings(), store, () => true, canInstall: true, () => now, startTimer: false);
            await offline.CheckAsync(manual: true);
            Check(offline.Status.Contains("Couldn't reach GitHub") && !offline.IsUpdateReady,
                "Being offline should only show a short message.");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static JsonElement Release(string tag, string url, string? digest, bool prerelease = false, long size = 100)
    {
        var asset = new Dictionary<string, object?>
        {
            ["name"] = Path.GetFileName(new Uri(url).AbsolutePath),
            ["browser_download_url"] = url,
            ["size"] = size,
            ["digest"] = digest
        };
        var portable = new Dictionary<string, object?>
        {
            ["name"] = "Unchudification-0.2.0-portable.zip",
            ["browser_download_url"] = "https://github.com/Cymouz/Unchudification/releases/download/v0.2.0/Unchudification-0.2.0-portable.zip",
            ["size"] = 5
        };
        var json = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["tag_name"] = tag,
            ["html_url"] = "https://github.com/Cymouz/Unchudification/releases/tag/" + tag,
            ["draft"] = false,
            ["prerelease"] = prerelease,
            ["assets"] = new[] { portable, asset }
        });
        return JsonDocument.Parse(json).RootElement.Clone();
    }

    private static string Sha256(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));

    private static string TempDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), "unchud-update-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }

    private sealed class FakeGitHub(Func<Uri, byte[]> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Check(request.Headers.UserAgent.Count > 0, "GitHub requires a User-Agent.");
            var body = respond(request.RequestUri!);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) });
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
