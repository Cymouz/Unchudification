using System.Runtime.InteropServices;

namespace Unchudification.Services.Audio;

/// <summary>
/// Listens to the audio of one process (and its child processes) only: no microphone, no
/// other apps, no system sounds. Uses Windows' process loopback capture (Windows 10 2004+).
/// </summary>
/// <remarks>
/// <para>Audio is delivered in memory to <see cref="SamplesAvailable"/> as mono 16 kHz floats
/// and never written anywhere. Windows does not show a "recording" indicator for loopback
/// capture because no input device is used.</para>
/// <para>The API is only offered through COM, so this file declares the few interfaces it
/// needs (IAudioClient, IAudioCaptureClient and the activation callback) in the exact vtable
/// order Windows defines them. Activation is asynchronous: Windows calls
/// <see cref="CompletionHandler.ActivateCompleted"/> on a worker thread when ready.</para>
/// </remarks>
public sealed class ProcessAudioCapture : IDisposable
{
    private const string LoopbackDevice = "VAD\\Process_Loopback";
    private const int AudioClientActivationTypeProcessLoopback = 1;
    private const int IncludeTargetProcessTree = 0;
    private const uint StreamFlagsLoopback = 0x00020000;
    private const uint StreamFlagsAutoConvertPcm = 0x80000000;
    private const uint StreamFlagsSourceDefaultQuality = 0x08000000;
    private const uint BufferFlagsSilent = 0x2;
    private static readonly Guid AudioClientId = new("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2");
    private static readonly Guid AudioCaptureClientId = new("C8ADBD64-E71E-48a0-A4DE-185C395CD317");

    private readonly CancellationTokenSource _stop = new();
    private IAudioClient? _client;
    private IAudioCaptureClient? _capture;
    private Task? _worker;
    private int _disposed;

    private ProcessAudioCapture()
    {
    }

    /// <summary>Mono, 16 kHz, -1..1. Raised on a background thread roughly every 20 ms.</summary>
    public event Action<float[]>? SamplesAvailable;

    /// <summary>Process loopback needs Windows 10 version 2004 (build 19041) or later.</summary>
    public static bool IsSupported => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041);

    /// <summary>Starts listening to <paramref name="processId"/>. Throws if Windows refuses.</summary>
    public static async Task<ProcessAudioCapture> StartAsync(int processId, CancellationToken cancellationToken = default)
    {
        if (!IsSupported)
        {
            throw new PlatformNotSupportedException("Game audio capture needs Windows 10 version 2004 or later.");
        }

        var capture = new ProcessAudioCapture();
        try
        {
            capture._client = await ActivateAsync(processId, cancellationToken).ConfigureAwait(false);
            // Ask Windows to convert whatever the game plays into 16 kHz mono 32-bit float.
            var format = new WaveFormatEx
            {
                FormatTag = 3, // WAVE_FORMAT_IEEE_FLOAT
                Channels = 1,
                SamplesPerSec = AudioCueMatcher.SampleRate,
                BitsPerSample = 32,
                BlockAlign = 4,
                AvgBytesPerSec = AudioCueMatcher.SampleRate * 4,
            };
            Marshal.ThrowExceptionForHR(capture._client.Initialize(
                0, // shared mode
                StreamFlagsLoopback | StreamFlagsAutoConvertPcm | StreamFlagsSourceDefaultQuality,
                2_000_000, // 200 ms buffer, in 100 ns units
                0,
                ref format,
                IntPtr.Zero));
            var captureId = AudioCaptureClientId;
            Marshal.ThrowExceptionForHR(capture._client.GetService(ref captureId, out var service));
            capture._capture = (IAudioCaptureClient)service;
            Marshal.ThrowExceptionForHR(capture._client.Start());
            capture._worker = Task.Run(() => capture.Pump(capture._stop.Token));
            return capture;
        }
        catch
        {
            capture.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _stop.Cancel();
        try
        {
            _worker?.Wait(TimeSpan.FromSeconds(1));
        }
        catch (AggregateException)
        {
            // The worker reports its own errors; disposal must not throw.
        }

        _client?.Stop();
        if (_capture is not null)
        {
            Marshal.ReleaseComObject(_capture);
        }

        if (_client is not null)
        {
            Marshal.ReleaseComObject(_client);
        }

        _stop.Dispose();
    }

    private void Pump(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            // 20 ms polling: half the 40 ms+ a game sound needs to register, and cheap.
            Thread.Sleep(20);
            while (!token.IsCancellationRequested &&
                   _capture!.GetNextPacketSize(out var packetFrames) == 0 &&
                   packetFrames > 0)
            {
                if (_capture.GetBuffer(out var data, out var frames, out var flags, out _, out _) != 0)
                {
                    break;
                }

                var samples = new float[frames];
                if ((flags & BufferFlagsSilent) == 0 && frames > 0)
                {
                    Marshal.Copy(data, samples, 0, (int)frames);
                }

                _capture.ReleaseBuffer(frames);
                if (frames > 0)
                {
                    SamplesAvailable?.Invoke(samples);
                }
            }
        }
    }

    private static Task<IAudioClient> ActivateAsync(int processId, CancellationToken cancellationToken)
    {
        // AUDIOCLIENT_ACTIVATION_PARAMS { ActivationType; { TargetProcessId; ProcessLoopbackMode } }
        var parameters = Marshal.AllocHGlobal(12);
        // PROPVARIANT holding a VT_BLOB that points at the parameters.
        var variant = Marshal.AllocHGlobal(24);
        var handler = new CompletionHandler();
        try
        {
            Marshal.WriteInt32(parameters, 0, AudioClientActivationTypeProcessLoopback);
            Marshal.WriteInt32(parameters, 4, processId);
            Marshal.WriteInt32(parameters, 8, IncludeTargetProcessTree);
            for (var offset = 0; offset < 24; offset += 4)
            {
                Marshal.WriteInt32(variant, offset, 0);
            }

            Marshal.WriteInt16(variant, 0, 65); // VT_BLOB
            Marshal.WriteInt32(variant, 8, 12); // blob size
            Marshal.WriteIntPtr(variant, 16, parameters);

            var clientId = AudioClientId;
            Marshal.ThrowExceptionForHR(ActivateAudioInterfaceAsync(LoopbackDevice, ref clientId, variant, handler, out _));
        }
        finally
        {
            // Windows copies the parameters during the call.
            Marshal.FreeHGlobal(variant);
            Marshal.FreeHGlobal(parameters);
        }

        cancellationToken.Register(() => handler.Result.TrySetCanceled(cancellationToken));
        return handler.Result.Task.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);
    }

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    private struct WaveFormatEx
    {
        public ushort FormatTag;
        public ushort Channels;
        public int SamplesPerSec;
        public int AvgBytesPerSec;
        public ushort BlockAlign;
        public ushort BitsPerSample;
        public ushort ExtraSize;
    }

    /// <summary>Receives the activation result. IAgileObject: Windows may call from any thread.</summary>
    [ComVisible(true)]
    private sealed class CompletionHandler : IActivateAudioInterfaceCompletionHandler, IAgileObject
    {
        public TaskCompletionSource<IAudioClient> Result { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void ActivateCompleted(IActivateAudioInterfaceAsyncOperation operation)
        {
            try
            {
                operation.GetActivateResult(out var result, out var activated);
                if (result != 0)
                {
                    Result.TrySetException(Marshal.GetExceptionForHR(result) ?? new COMException("Audio activation failed.", result));
                }
                else
                {
                    Result.TrySetResult((IAudioClient)activated);
                }
            }
            catch (Exception exception)
            {
                Result.TrySetException(exception);
            }
        }
    }

    [DllImport("Mmdevapi.dll", ExactSpelling = true)]
    private static extern int ActivateAudioInterfaceAsync(
        [MarshalAs(UnmanagedType.LPWStr)] string deviceInterfacePath,
        ref Guid interfaceId,
        IntPtr activationParams,
        IActivateAudioInterfaceCompletionHandler completionHandler,
        out IActivateAudioInterfaceAsyncOperation operation);

    [ComImport, Guid("41D949AB-9862-444A-80F6-C261334DA5EB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IActivateAudioInterfaceCompletionHandler
    {
        void ActivateCompleted(IActivateAudioInterfaceAsyncOperation operation);
    }

    [ComImport, Guid("72A22D78-CDE4-431D-B8CC-843A71199B6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IActivateAudioInterfaceAsyncOperation
    {
        void GetActivateResult(out int activateResult, [MarshalAs(UnmanagedType.IUnknown)] out object activatedInterface);
    }

    [ComImport, Guid("94ea2b94-e9cc-49e0-c0ff-ee64ca8f5b90"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAgileObject
    {
    }

    [ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioClient
    {
        [PreserveSig] int Initialize(int shareMode, uint streamFlags, long bufferDuration, long periodicity, ref WaveFormatEx format, IntPtr audioSessionGuid);
        [PreserveSig] int GetBufferSize(out uint frames);
        [PreserveSig] int GetStreamLatency(out long latency);
        [PreserveSig] int GetCurrentPadding(out uint frames);
        [PreserveSig] int IsFormatSupported(int shareMode, IntPtr format, out IntPtr closestMatch);
        [PreserveSig] int GetMixFormat(out IntPtr format);
        [PreserveSig] int GetDevicePeriod(out long defaultPeriod, out long minimumPeriod);
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
        [PreserveSig] int Reset();
        [PreserveSig] int SetEventHandle(IntPtr eventHandle);
        [PreserveSig] int GetService(ref Guid interfaceId, [MarshalAs(UnmanagedType.IUnknown)] out object service);
    }

    [ComImport, Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioCaptureClient
    {
        [PreserveSig] int GetBuffer(out IntPtr data, out uint frames, out uint flags, out ulong devicePosition, out ulong qpcPosition);
        [PreserveSig] int ReleaseBuffer(uint frames);
        [PreserveSig] int GetNextPacketSize(out uint frames);
    }
}
