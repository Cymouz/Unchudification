using System.Diagnostics;
using Unchudification.Services.Audio;

/// <summary>Sound-cue matching on synthetic audio: finds the cue under noise and music, ignores look-alikes.</summary>
static class AudioCueTests
{
    private const int Rate = AudioCueMatcher.SampleRate;

    public static void Run()
    {
        var random = new Random(7);
        var cue = DeathJingle();
        var music = Music(random, seconds: 12);
        var cueStart = 6.0;

        // 1. Clean cue inside quiet background.
        var clean = Mix(Noise(random, 12, 0.01f), (cue, cueStart, 0.8f));
        var (score, at) = Scan(cue, clean);
        Check(score > 0.95, $"A clean cue should match almost perfectly (score {score:0.00}).");
        Check(Math.Abs(at.TotalSeconds - (cueStart + Seconds(cue))) < 0.1, $"The match should end where the cue ends (at {at.TotalSeconds:0.00}s).");

        // 2. Cue at half volume, quieter than the music and noise around it.
        var busy = Mix(Mix(music, (Noise(random, 12, 0.05f), 0, 1f)), (cue, cueStart, 0.5f));
        var (busyScore, busyAt) = Scan(cue, busy);
        Check(busyScore > 0.5, $"A quiet cue over music should still match (score {busyScore:0.00}).");
        Check(Math.Abs(busyAt.TotalSeconds - (cueStart + Seconds(cue))) < 0.15, "The busy match should be at the cue.");

        // 3. Same music and noise with no cue, and a different jingle: should stay low.
        var (musicOnly, _) = Scan(cue, Mix(music, (Noise(random, 12, 0.05f), 0, 1f)));
        Check(musicOnly < 0.35, $"Music alone should not match the cue (score {musicOnly:0.00}).");
        var other = Mix(Noise(random, 12, 0.01f), (OtherJingle(), cueStart, 0.8f));
        var (otherScore, _) = Scan(cue, other);
        Check(otherScore < 0.35, $"A different jingle should not match (score {otherScore:0.00}).");
        Check(Scan(OtherJingle(), other).Score > 0.95, "The other jingle should match itself (so its low score is not a silence cut-off).");
        var (silence, _) = Scan(cue, new float[Rate * 3]);
        Check(silence == 0, "Silence should never match.");

        // 4. Real-world rates: 48 kHz stereo is converted to 16 kHz mono first.
        var stereo48 = Upsample48kStereo(clean);
        var converted = AudioCueMatcher.ToMono16k(stereo48, 2, 48_000);
        var (convertedScore, _) = Scan(cue, converted);
        Check(convertedScore > 0.9, $"Converted 48 kHz stereo should still match (score {convertedScore:0.00}).");

        // 5. Cost: streaming 12 s of audio in 20 ms chunks.
        var matcher = new AudioCueMatcher(cue);
        var watch = Stopwatch.StartNew();
        for (var offset = 0; offset < busy.Length; offset += Rate / 50)
        {
            matcher.Process(busy.AsSpan(offset, Math.Min(Rate / 50, busy.Length - offset)));
        }

        watch.Stop();
        var percentOfRealTime = watch.Elapsed.TotalSeconds / 12 * 100;
        Console.WriteLine($"  Sound cue: clean {score:0.00}, under music {busyScore:0.00}, music only {musicOnly:0.00}, other jingle {otherScore:0.00}; " +
                          $"processing takes {percentOfRealTime:0.00}% of real time.");
        Check(percentOfRealTime < 5, "Matching should cost a tiny fraction of real time.");
    }

    private static (double Score, TimeSpan At) Scan(float[] cue, float[] audio)
    {
        var matcher = new AudioCueMatcher(cue);
        for (var offset = 0; offset < audio.Length; offset += 333)
        {
            matcher.Process(audio.AsSpan(offset, Math.Min(333, audio.Length - offset)));
        }

        return (matcher.BestScore, matcher.BestScoreAt);
    }

    private static double Seconds(float[] samples) => (double)samples.Length / Rate;

    /// <summary>A falling three-note motif with a low thud, like many "you died" stingers.</summary>
    private static float[] DeathJingle()
    {
        var notes = new (double Frequency, double Start, double Length)[] { (880, 0, 0.35), (659, 0.35, 0.35), (440, 0.7, 0.8) };
        var output = new float[(int)(1.6 * Rate)];
        foreach (var (frequency, start, length) in notes)
        {
            AddTone(output, frequency, start, length, 0.5, harmonics: 3);
        }

        AddTone(output, 70, 0.7, 0.5, 0.6, harmonics: 1);
        return output;
    }

    /// <summary>Same instrument and length, different notes (a rising level-up sound).</summary>
    private static float[] OtherJingle()
    {
        var output = new float[(int)(1.6 * Rate)];
        foreach (var (frequency, start, length) in new[] { (523.0, 0.0, 0.35), (784.0, 0.35, 0.35), (1046.0, 0.7, 0.8) })
        {
            AddTone(output, frequency, start, length, 0.5, harmonics: 3);
        }

        return output;
    }

    private static float[] Music(Random random, double seconds)
    {
        var output = new float[(int)(seconds * Rate)];
        var scale = new[] { 262.0, 294, 330, 349, 392, 440, 494, 523 };
        for (var time = 0.0; time < seconds; time += 0.25)
        {
            AddTone(output, scale[random.Next(scale.Length)], time, 0.3, 0.25, harmonics: 2);
            if (random.NextDouble() < 0.5)
            {
                AddTone(output, scale[random.Next(scale.Length)] / 2, time, 0.5, 0.2, harmonics: 1);
            }
        }

        return output;
    }

    private static void AddTone(float[] output, double frequency, double start, double length, double amplitude, int harmonics)
    {
        var first = (int)(start * Rate);
        var count = (int)(length * Rate);
        for (var index = 0; index < count && first + index < output.Length; index++)
        {
            var t = (double)index / Rate;
            var envelope = Math.Min(1, t / 0.01) * Math.Exp(-2.5 * t / length);
            var value = 0.0;
            for (var harmonic = 1; harmonic <= harmonics; harmonic++)
            {
                value += Math.Sin(2 * Math.PI * frequency * harmonic * t) / harmonic;
            }

            output[first + index] += (float)(amplitude * envelope * value);
        }
    }

    private static float[] Noise(Random random, double seconds, float level) =>
        Enumerable.Range(0, (int)(seconds * Rate)).Select(_ => (float)((random.NextDouble() * 2) - 1) * level).ToArray();

    private static float[] Mix(float[] background, params (float[] Sound, double Start, float Gain)[] sounds)
    {
        var output = (float[])background.Clone();
        foreach (var (sound, start, gain) in sounds)
        {
            var first = (int)(start * Rate);
            for (var index = 0; index < sound.Length && first + index < output.Length; index++)
            {
                output[first + index] += sound[index] * gain;
            }
        }

        return output;
    }

    private static float[] Upsample48kStereo(float[] mono16k)
    {
        var output = new float[mono16k.Length * 3 * 2];
        for (var index = 0; index < mono16k.Length * 3; index++)
        {
            var position = index / 3.0;
            var left = (int)position;
            var right = Math.Min(left + 1, mono16k.Length - 1);
            var value = (float)(mono16k[left] + ((mono16k[right] - mono16k[left]) * (position - left)));
            output[index * 2] = value;
            output[(index * 2) + 1] = value;
        }

        return output;
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
