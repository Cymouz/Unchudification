using System.Diagnostics;
using Unchudification.Services.Audio;

/// <summary>
/// End-to-end check of process loopback capture plus cue matching on this PC.
/// Starts a hidden PowerShell that plays the WAV (or listens to an existing process id),
/// captures only that process's audio, and reports levels and the best match score.
/// </summary>
static class AudioProbe
{
    public static async Task<int> RunAsync(string wavPath, int existingProcessId)
    {
        var reference = WavFile.ReadMono16k(wavPath);
        var matcher = new AudioCueMatcher(reference);
        Process? player = null;
        var processId = existingProcessId;
        if (processId == 0)
        {
            // Plays the sound twice with a pause, so capture is surely running for one of them.
            // UNCHUD_PROBE_PLAY plays a different file, to check that other sounds do not match.
            var played = Environment.GetEnvironmentVariable("UNCHUD_PROBE_PLAY") ?? wavPath;
            var script = $"$p = New-Object Media.SoundPlayer '{played.Replace("'", "''")}'; Start-Sleep -Milliseconds 1500; $p.PlaySync(); Start-Sleep -Milliseconds 700; $p.PlaySync(); Start-Sleep -Milliseconds 500";
            player = Process.Start(new ProcessStartInfo("powershell.exe", $"-NoProfile -WindowStyle Hidden -Command \"{script}\"") { CreateNoWindow = true, UseShellExecute = false })!;
            processId = player.Id;
        }

        var total = 0;
        var peak = 0f;
        var sync = new object();
        var watch = Stopwatch.StartNew();
        using (var capture = await ProcessAudioCapture.StartAsync(processId))
        {
            Console.WriteLine($"Capturing process {processId} after {watch.ElapsedMilliseconds} ms (cue {matcher.CueLength.TotalSeconds:0.00} s).");
            capture.SamplesAvailable += samples =>
            {
                lock (sync)
                {
                    total += samples.Length;
                    foreach (var sample in samples)
                    {
                        peak = Math.Max(peak, Math.Abs(sample));
                    }

                    matcher.Process(samples);
                }
            };
            if (player is not null)
            {
                await player.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30));
            }
            else
            {
                await Task.Delay(TimeSpan.FromSeconds(10));
            }
        }

        lock (sync)
        {
            Console.WriteLine($"Received {total / (double)AudioCueMatcher.SampleRate:0.0} s of audio, peak {peak:0.000}, best cue score {matcher.BestScore:0.00} at {matcher.BestScoreAt.TotalSeconds:0.00} s.");
        }

        return 0;
    }
}
