namespace Unchudification.Services.Audio;

/// <summary>
/// Recognizes a short reference sound (for example a game's death jingle) inside a live
/// audio stream.
/// </summary>
/// <remarks>
/// How it works, in plain terms:
/// <list type="number">
/// <item>Audio is cut into 32 ms frames every 16 ms. Each frame's spectrum is summarised as
/// the energy in <see cref="BandCount"/> frequency bands spaced like hearing (log scale),
/// stored as magnitude (square root of energy). That is a small "picture" of the sound:
/// bands × time.</item>
/// <item>The reference clip becomes one such picture (the fingerprint).</item>
/// <item>For every new live frame, the most recent stretch of the live picture with the same
/// length is compared with the fingerprint using normalized cross-correlation, the same
/// idea as the image template matching. 1 means identical shape; loudness does not matter,
/// because each picture is shifted to mean 0 and scaled to unit spread first.</item>
/// </list>
/// Background music or effects mixed on top lower the score instead of hiding the cue. On
/// synthetic tests a cue as loud as the music scores ~0.86 and at half volume ~0.6, while
/// music alone stays near 0.2, so about 0.5 is a sensible threshold. Each frame costs about
/// (bands × fingerprint frames) multiplications: ~4,000 for a 2 s cue, negligible.
/// Nothing is stored: only the last few seconds of band energies are kept in memory.
/// </remarks>
public sealed class AudioCueMatcher
{
    public const int SampleRate = 16_000;
    public const int FrameSize = 512;  // 32 ms
    public const int HopSize = 256;    // 16 ms
    public const int BandCount = 32;
    private const double LowestFrequency = 100;
    private const double HighestFrequency = 7_000;

    private readonly double[] _window = CreateHannWindow(FrameSize);
    private readonly int[] _bandEdges = CreateBandEdges();
    private readonly float[] _pending = new float[FrameSize];
    private int _pendingCount;
    private readonly List<double[]> _history = new();
    private readonly double[] _fingerprint;
    private readonly int _fingerprintFrames;
    private readonly double _silenceLevel;
    private long _framesSeen;

    /// <param name="reference">The cue, mono, 16 kHz, -1..1.</param>
    public AudioCueMatcher(ReadOnlySpan<float> reference)
    {
        var frames = ExtractFeatures(reference);
        if (frames.Count < 4)
        {
            throw new ArgumentException("The reference sound must be at least about 0.1 s long.", nameof(reference));
        }

        _fingerprintFrames = frames.Count;
        _fingerprint = Normalize(Flatten(frames), out var spread);
        if (spread < 1e-6)
        {
            throw new ArgumentException("The reference sound is silent.", nameof(reference));
        }

        // Live windows much quieter than the cue are ignored (prevents matching on hiss).
        _silenceLevel = frames.SelectMany(frame => frame).Average() * 0.15;
    }

    public TimeSpan CueLength => TimeSpan.FromSeconds((double)_fingerprintFrames * HopSize / SampleRate);

    /// <summary>Best score seen since the last call to <see cref="TakeBestScore"/>.</summary>
    public double BestScore { get; private set; }

    /// <summary>Time (from the first sample fed) of the best-scoring window's end.</summary>
    public TimeSpan BestScoreAt { get; private set; }

    /// <summary>Feeds live audio (mono, 16 kHz). Returns the highest score found in it.</summary>
    public double Process(ReadOnlySpan<float> samples)
    {
        var best = 0.0;
        var index = 0;
        while (index < samples.Length)
        {
            var take = Math.Min(FrameSize - _pendingCount, samples.Length - index);
            samples.Slice(index, take).CopyTo(_pending.AsSpan(_pendingCount));
            _pendingCount += take;
            index += take;
            if (_pendingCount < FrameSize)
            {
                break;
            }

            _history.Add(BandEnergies(_pending));
            _framesSeen++;
            // Keep the second half: frames overlap by HopSize.
            Array.Copy(_pending, HopSize, _pending, 0, FrameSize - HopSize);
            _pendingCount = FrameSize - HopSize;

            if (_history.Count > _fingerprintFrames)
            {
                _history.RemoveAt(0);
            }

            if (_history.Count == _fingerprintFrames)
            {
                var score = ScoreCurrentWindow();
                if (score > best)
                {
                    best = score;
                }

                if (score > BestScore)
                {
                    BestScore = score;
                    BestScoreAt = TimeSpan.FromSeconds((double)((_framesSeen - 1) * HopSize + FrameSize) / SampleRate);
                }
            }
        }

        return best;
    }

    public double TakeBestScore()
    {
        var best = BestScore;
        BestScore = 0;
        return best;
    }

    /// <summary>Converts interleaved float audio at any rate to mono 16 kHz.</summary>
    public static float[] ToMono16k(ReadOnlySpan<float> interleaved, int channels, int sampleRate)
    {
        if (channels < 1 || sampleRate < 8_000)
        {
            throw new ArgumentOutOfRangeException(nameof(channels));
        }

        var frames = interleaved.Length / channels;
        var mono = new float[frames];
        for (var frame = 0; frame < frames; frame++)
        {
            var sum = 0f;
            for (var channel = 0; channel < channels; channel++)
            {
                sum += interleaved[(frame * channels) + channel];
            }

            mono[frame] = sum / channels;
        }

        if (sampleRate == SampleRate)
        {
            return mono;
        }

        // Box-filter averaging then linear interpolation: crude, but the bands stop at 7 kHz
        // and the matcher compares shapes, so this is accurate enough and very cheap.
        var ratio = (double)sampleRate / SampleRate;
        var output = new float[(int)(frames / ratio)];
        var half = Math.Max(0, (int)Math.Floor(ratio / 2));
        for (var index = 0; index < output.Length; index++)
        {
            var center = (int)(index * ratio);
            var start = Math.Max(0, center - half);
            var end = Math.Min(frames - 1, center + half);
            var sum = 0f;
            for (var source = start; source <= end; source++)
            {
                sum += mono[source];
            }

            output[index] = sum / (end - start + 1);
        }

        return output;
    }

    private double ScoreCurrentWindow()
    {
        var length = _fingerprint.Length;
        var mean = 0.0;
        foreach (var frame in _history)
        {
            foreach (var value in frame)
            {
                mean += value;
            }
        }

        mean /= length;
        if (mean < _silenceLevel)
        {
            return 0;
        }

        var dot = 0.0;
        var squares = 0.0;
        var position = 0;
        foreach (var frame in _history)
        {
            foreach (var value in frame)
            {
                var centered = value - mean;
                dot += centered * _fingerprint[position++];
                squares += centered * centered;
            }
        }

        return squares <= 1e-12 ? 0 : dot / Math.Sqrt(squares * length);
    }

    private List<double[]> ExtractFeatures(ReadOnlySpan<float> samples)
    {
        var frames = new List<double[]>();
        var buffer = new float[FrameSize];
        for (var start = 0; start + FrameSize <= samples.Length; start += HopSize)
        {
            samples.Slice(start, FrameSize).CopyTo(buffer);
            frames.Add(BandEnergies(buffer));
        }

        return frames;
    }

    private double[] BandEnergies(float[] frame)
    {
        var real = new double[FrameSize];
        var imaginary = new double[FrameSize];
        for (var index = 0; index < FrameSize; index++)
        {
            real[index] = frame[index] * _window[index];
        }

        Fft(real, imaginary);
        var bands = new double[BandCount];
        for (var band = 0; band < BandCount; band++)
        {
            var energy = 0.0;
            for (var bin = _bandEdges[band]; bin < _bandEdges[band + 1]; bin++)
            {
                energy += (real[bin] * real[bin]) + (imaginary[bin] * imaginary[bin]);
            }

            // Magnitude (square root of energy). Measured on synthetic mixes: log(1 + energy)
            // lets quiet background fill the cue's silent bands (0.62 at equal loudness with
            // music), energy^0.25 scored 0.73, magnitude 0.86; music alone stayed ~0.22.
            bands[band] = Math.Sqrt(energy);
        }

        return bands;
    }

    private static double[] Flatten(List<double[]> frames) => frames.SelectMany(frame => frame).ToArray();

    /// <summary>Zero mean, scaled so that the dot product with itself equals its length.</summary>
    private static double[] Normalize(double[] values, out double spread)
    {
        var mean = values.Average();
        var variance = values.Sum(value => (value - mean) * (value - mean)) / values.Length;
        spread = Math.Sqrt(variance);
        var scale = spread < 1e-12 ? 0 : 1 / spread;
        return values.Select(value => (value - mean) * scale).ToArray();
    }

    private static double[] CreateHannWindow(int size) =>
        Enumerable.Range(0, size).Select(index => 0.5 - (0.5 * Math.Cos(2 * Math.PI * index / (size - 1)))).ToArray();

    private static int[] CreateBandEdges()
    {
        var edges = new int[BandCount + 1];
        var binWidth = (double)SampleRate / FrameSize;
        for (var band = 0; band <= BandCount; band++)
        {
            var frequency = LowestFrequency * Math.Pow(HighestFrequency / LowestFrequency, (double)band / BandCount);
            edges[band] = (int)Math.Round(frequency / binWidth);
        }

        // Low bands are narrower than one FFT bin; give each band at least one bin.
        for (var band = 1; band <= BandCount; band++)
        {
            edges[band] = Math.Max(edges[band], edges[band - 1] + 1);
        }

        return edges;
    }

    /// <summary>In-place iterative radix-2 FFT (length must be a power of two).</summary>
    private static void Fft(double[] real, double[] imaginary)
    {
        var length = real.Length;
        for (int index = 1, reversed = 0; index < length; index++)
        {
            var bit = length >> 1;
            for (; (reversed & bit) != 0; bit >>= 1)
            {
                reversed ^= bit;
            }

            reversed ^= bit;
            if (index < reversed)
            {
                (real[index], real[reversed]) = (real[reversed], real[index]);
                (imaginary[index], imaginary[reversed]) = (imaginary[reversed], imaginary[index]);
            }
        }

        for (var size = 2; size <= length; size <<= 1)
        {
            var angle = -2 * Math.PI / size;
            var stepReal = Math.Cos(angle);
            var stepImaginary = Math.Sin(angle);
            for (var start = 0; start < length; start += size)
            {
                var twiddleReal = 1.0;
                var twiddleImaginary = 0.0;
                for (var offset = 0; offset < size / 2; offset++)
                {
                    var even = start + offset;
                    var odd = even + (size / 2);
                    var oddReal = (real[odd] * twiddleReal) - (imaginary[odd] * twiddleImaginary);
                    var oddImaginary = (real[odd] * twiddleImaginary) + (imaginary[odd] * twiddleReal);
                    real[odd] = real[even] - oddReal;
                    imaginary[odd] = imaginary[even] - oddImaginary;
                    real[even] += oddReal;
                    imaginary[even] += oddImaginary;
                    var nextReal = (twiddleReal * stepReal) - (twiddleImaginary * stepImaginary);
                    twiddleImaginary = (twiddleReal * stepImaginary) + (twiddleImaginary * stepReal);
                    twiddleReal = nextReal;
                }
            }
        }
    }
}
