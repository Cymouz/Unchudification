using System.Runtime.InteropServices;
using Unchudification.Models;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;

namespace Unchudification.Services;

/// <summary>
/// Captures a window with Windows Graphics Capture (the API behind the Snipping Tool and Game Bar).
/// It works for many windows that PrintWindow returns as black, such as games using flip-model
/// presentation. One capture session is kept per window while it is being sampled, so the
/// yellow capture border (shown on Windows 10, removed on Windows 11) does not flash per sample.
/// Sessions are closed when the window closes, when another window is captured, or after
/// <see cref="IdleTimeout"/> without samples.
/// </summary>
public sealed unsafe class WindowsGraphicsCaptureService : IScreenCaptureService, IDisposable
{
    public static readonly TimeSpan IdleTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan FirstFrameTimeout = TimeSpan.FromMilliseconds(1000);

    private readonly object _gate = new();
    private readonly Timer _idleTimer;
    private CaptureSession? _session;
    private bool _disposed;

    public WindowsGraphicsCaptureService()
    {
        _idleTimer = new Timer(_ => CloseIfIdle(), null, IdleTimeout, IdleTimeout);
    }

    public static bool IsSupported
    {
        get
        {
            try
            {
                return GraphicsCaptureSession.IsSupported();
            }
            catch (Exception)
            {
                return false;
            }
        }
    }

    public CapturedFrame CaptureWindow(IntPtr windowHandle)
    {
        if (windowHandle == IntPtr.Zero)
        {
            throw new ArgumentException("A valid window handle is required.", nameof(windowHandle));
        }

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_session is not null && (_session.WindowHandle != windowHandle || _session.IsClosed))
            {
                _session.Dispose();
                _session = null;
            }

            _session ??= new CaptureSession(windowHandle);
            return _session.Read(FirstFrameTimeout);
        }
    }

    /// <summary>Closes the capture session (and its border) right away.</summary>
    public void Release()
    {
        lock (_gate)
        {
            _session?.Dispose();
            _session = null;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _session?.Dispose();
            _session = null;
        }

        _idleTimer.Dispose();
    }

    private void CloseIfIdle()
    {
        lock (_gate)
        {
            if (_session is not null && DateTime.UtcNow - _session.LastUsed > IdleTimeout)
            {
                _session.Dispose();
                _session = null;
            }
        }
    }

    /// <summary>One window's capture: D3D device, frame pool, session and a CPU-readable copy.</summary>
    private sealed class CaptureSession : IDisposable
    {
        private readonly IntPtr _device;
        private readonly IntPtr _context;
        private readonly IDirect3DDevice _winrtDevice;
        private readonly GraphicsCaptureItem _item;
        private readonly Direct3D11CaptureFramePool _framePool;
        private readonly GraphicsCaptureSession _session;
        private readonly ManualResetEventSlim _frameArrived = new(false);
        private IntPtr _staging;
        private int _stagingWidth;
        private int _stagingHeight;
        private CapturedFrame? _lastFrame;
        private bool _disposed;

        public CaptureSession(IntPtr windowHandle)
        {
            WindowHandle = windowHandle;
            LastUsed = DateTime.UtcNow;
            var hr = D3D11CreateDevice(IntPtr.Zero, DriverTypeHardware, IntPtr.Zero, CreateBgraSupport,
                IntPtr.Zero, 0, SdkVersion, out _device, out _, out _context);
            Marshal.ThrowExceptionForHR(hr);
            try
            {
                _winrtDevice = CreateWinRtDevice(_device);
                _item = CreateItemForWindow(windowHandle);
                _framePool = Direct3D11CaptureFramePool.CreateFreeThreaded(
                    _winrtDevice, DirectXPixelFormat.B8G8R8A8UIntNormalized, 1, _item.Size);
                _framePool.FrameArrived += (_, _) => _frameArrived.Set();
                _item.Closed += (_, _) => IsClosed = true;
                _session = _framePool.CreateCaptureSession(_item);
                TryDisableExtras(_session);
                _session.StartCapture();
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public IntPtr WindowHandle { get; }
        public DateTime LastUsed { get; private set; }
        public bool IsClosed { get; private set; }

        public CapturedFrame Read(TimeSpan firstFrameTimeout)
        {
            LastUsed = DateTime.UtcNow;
            if (_lastFrame is null && !_frameArrived.Wait(firstFrameTimeout))
            {
                throw new InvalidOperationException("Windows Graphics Capture delivered no frame for this window.");
            }

            // Frames only arrive when the window changes; if none is new, the last copy is current.
            _frameArrived.Reset();
            using var frame = _framePool.TryGetNextFrame();
            if (frame is null)
            {
                return _lastFrame ?? throw new InvalidOperationException("No captured frame is available yet.");
            }

            var size = frame.ContentSize;
            if (size.Width != _item.Size.Width || size.Height != _item.Size.Height)
            {
                // Window resized: the pool must match the new size for the next frames.
                _framePool.Recreate(_winrtDevice, DirectXPixelFormat.B8G8R8A8UIntNormalized, 1, size);
            }

            _lastFrame = CopyToCpu(frame.Surface, size.Width, size.Height);
            return _lastFrame;
        }

        private CapturedFrame CopyToCpu(IDirect3DSurface surface, int contentWidth, int contentHeight)
        {
            var texture = GetTexture(surface);
            try
            {
                TextureDescription description;
                ((delegate* unmanaged[Stdcall]<IntPtr, TextureDescription*, void>)VTable(texture, 10))(texture, &description);
                if (_staging == IntPtr.Zero || _stagingWidth != description.Width || _stagingHeight != description.Height)
                {
                    ReleaseCom(ref _staging);
                    var stagingDescription = description;
                    stagingDescription.MipLevels = 1;
                    stagingDescription.ArraySize = 1;
                    stagingDescription.SampleCount = 1;
                    stagingDescription.SampleQuality = 0;
                    stagingDescription.Usage = UsageStaging;
                    stagingDescription.BindFlags = 0;
                    stagingDescription.CpuAccessFlags = CpuAccessRead;
                    stagingDescription.MiscFlags = 0;
                    IntPtr staging;
                    var created = ((delegate* unmanaged[Stdcall]<IntPtr, TextureDescription*, IntPtr, IntPtr*, int>)VTable(_device, 5))(
                        _device, &stagingDescription, IntPtr.Zero, &staging);
                    Marshal.ThrowExceptionForHR(created);
                    _staging = staging;
                    _stagingWidth = (int)description.Width;
                    _stagingHeight = (int)description.Height;
                }

                ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, void>)VTable(_context, 47))(_context, _staging, texture);
                MappedSubresource mapped;
                var mapResult = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, int, uint, MappedSubresource*, int>)VTable(_context, 14))(
                    _context, _staging, 0, MapRead, 0, &mapped);
                Marshal.ThrowExceptionForHR(mapResult);
                try
                {
                    // Graphics Capture includes the title bar and borders; keep only the client area,
                    // matching PrintWindow, so profile regions line up with either method.
                    var available = new ClientArea(0, 0, Math.Min(contentWidth, _stagingWidth), Math.Min(contentHeight, _stagingHeight));
                    var client = ClientArea.Find(WindowHandle, available);
                    var width = client.Width;
                    var height = client.Height;
                    var pixels = new byte[width * height * 4];
                    for (var y = 0; y < height; y++)
                    {
                        new ReadOnlySpan<byte>((byte*)mapped.Data + ((long)(y + client.Y) * mapped.RowPitch) + (client.X * 4), width * 4)
                            .CopyTo(pixels.AsSpan(y * width * 4, width * 4));
                    }

                    return new CapturedFrame(width, height, pixels);
                }
                finally
                {
                    ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, void>)VTable(_context, 15))(_context, _staging, 0);
                }
            }
            finally
            {
                Marshal.Release(texture);
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            try { _session?.Dispose(); } catch (Exception) { }
            try { _framePool?.Dispose(); } catch (Exception) { }
            try { _winrtDevice?.Dispose(); } catch (Exception) { }
            ReleaseCom(ref _staging);
            var context = _context;
            ReleaseCom(ref context);
            var device = _device;
            ReleaseCom(ref device);
            _frameArrived.Dispose();
            IsClosed = true;
        }

        private static void TryDisableExtras(GraphicsCaptureSession session)
        {
            try
            {
                session.IsCursorCaptureEnabled = false;
            }
            catch (Exception)
            {
            }

            // IGraphicsCaptureSession3.IsBorderRequired (Windows 11). Not in the 19041 projection,
            // so it is set through the COM interface; older Windows simply keeps the border.
            var abi = ((WinRT.IWinRTObject)session).NativeObject.ThisPtr;
            var iid = new Guid("f2cdd966-22ae-5ea1-9596-3a289344c3be");
            if (Marshal.QueryInterface(abi, in iid, out var session3) == 0)
            {
                try
                {
                    ((delegate* unmanaged[Stdcall]<IntPtr, byte, int>)VTable(session3, 7))(session3, 0);
                }
                finally
                {
                    Marshal.Release(session3);
                }
            }
        }
    }

    /// <summary>Client area of a window inside its captured image (which spans the visible frame bounds).</summary>
    private readonly record struct ClientArea(int X, int Y, int Width, int Height)
    {
        public static ClientArea Find(IntPtr windowHandle, ClientArea captured)
        {
            var origin = new NativePoint();
            if (DwmGetWindowAttribute(windowHandle, ExtendedFrameBounds, out var frame, sizeof(NativeRect)) != 0 ||
                !GetClientRect(windowHandle, out var clientRect) ||
                !ClientToScreen(windowHandle, ref origin))
            {
                return captured;
            }

            var x = Math.Clamp(origin.X - frame.Left, 0, captured.Width - 1);
            var y = Math.Clamp(origin.Y - frame.Top, 0, captured.Height - 1);
            var width = Math.Clamp(clientRect.Right - clientRect.Left, 1, captured.Width - x);
            var height = Math.Clamp(clientRect.Bottom - clientRect.Top, 1, captured.Height - y);
            return new ClientArea(x, y, width, height);
        }
    }

    private const int ExtendedFrameBounds = 9;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr windowHandle, int attribute, out NativeRect value, int size);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(IntPtr windowHandle, out NativeRect rect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ClientToScreen(IntPtr windowHandle, ref NativePoint point);

    private static IDirect3DDevice CreateWinRtDevice(IntPtr d3dDevice)
    {
        var dxgiIid = new Guid("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
        Marshal.ThrowExceptionForHR(Marshal.QueryInterface(d3dDevice, in dxgiIid, out var dxgiDevice));
        try
        {
            Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgiDevice, out var inspectable));
            try
            {
                return WinRT.MarshalInterface<IDirect3DDevice>.FromAbi(inspectable);
            }
            finally
            {
                Marshal.Release(inspectable);
            }
        }
        finally
        {
            Marshal.Release(dxgiDevice);
        }
    }

    private static GraphicsCaptureItem CreateItemForWindow(IntPtr windowHandle)
    {
        var factory = WinRT.ActivationFactory.Get("Windows.Graphics.Capture.GraphicsCaptureItem");
        var interopIid = new Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356");
        Marshal.ThrowExceptionForHR(Marshal.QueryInterface(factory.ThisPtr, in interopIid, out var interop));
        try
        {
            var itemIid = new Guid("79C3F95B-31F7-4EC2-A464-632EF5D30760");
            IntPtr item;
            var hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, Guid*, IntPtr*, int>)VTable(interop, 3))(
                interop, windowHandle, &itemIid, &item);
            Marshal.ThrowExceptionForHR(hr);
            try
            {
                return GraphicsCaptureItem.FromAbi(item);
            }
            finally
            {
                Marshal.Release(item);
            }
        }
        finally
        {
            Marshal.Release(interop);
        }
    }

    private static IntPtr GetTexture(IDirect3DSurface surface)
    {
        var abi = ((WinRT.IWinRTObject)surface).NativeObject.ThisPtr;
        var accessIid = new Guid("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1");
        Marshal.ThrowExceptionForHR(Marshal.QueryInterface(abi, in accessIid, out var access));
        try
        {
            var textureIid = new Guid("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
            IntPtr texture;
            var hr = ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)VTable(access, 3))(access, &textureIid, &texture);
            Marshal.ThrowExceptionForHR(hr);
            return texture;
        }
        finally
        {
            Marshal.Release(access);
        }
    }

    private static void* VTable(IntPtr comObject, int slot) => (*(void***)comObject)[slot];

    private static void ReleaseCom(ref IntPtr pointer)
    {
        if (pointer != IntPtr.Zero)
        {
            Marshal.Release(pointer);
            pointer = IntPtr.Zero;
        }
    }

    private const int DriverTypeHardware = 1;
    private const uint CreateBgraSupport = 0x20;
    private const uint SdkVersion = 7;
    private const uint UsageStaging = 3;
    private const uint CpuAccessRead = 0x20000;
    private const int MapRead = 1;

    [StructLayout(LayoutKind.Sequential)]
    private struct TextureDescription
    {
        public uint Width;
        public uint Height;
        public uint MipLevels;
        public uint ArraySize;
        public uint Format;
        public uint SampleCount;
        public uint SampleQuality;
        public uint Usage;
        public uint BindFlags;
        public uint CpuAccessFlags;
        public uint MiscFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MappedSubresource
    {
        public IntPtr Data;
        public uint RowPitch;
        public uint DepthPitch;
    }

    [DllImport("d3d11.dll")]
    private static extern int D3D11CreateDevice(
        IntPtr adapter, int driverType, IntPtr software, uint flags, IntPtr featureLevels,
        uint featureLevelCount, uint sdkVersion, out IntPtr device, out int featureLevel, out IntPtr immediateContext);

    [DllImport("d3d11.dll")]
    private static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgiDevice, out IntPtr graphicsDevice);
}
