using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Unchudification.Models;

namespace Unchudification.Services;

public sealed class PrintWindowCaptureService : IScreenCaptureService
{
    private const uint PrintClientOnly = 0x00000001;

    /// <summary>
    /// PW_RENDERFULLCONTENT (Windows 8.1+): asks DWM for the composed window content.
    /// Without it, GPU-rendered windows (DirectX/OpenGL/Vulkan games, browsers) capture as black.
    /// </summary>
    private const uint PrintRenderFullContent = 0x00000002;
    private const uint DibRgbColors = 0;
    private const uint BiRgb = 0;
    private const long MaximumPixelCount = 33_554_432;

    public CapturedFrame CaptureWindow(IntPtr windowHandle)
    {
        if (windowHandle == IntPtr.Zero || !IsWindow(windowHandle))
        {
            throw new ArgumentException("A valid window handle is required.", nameof(windowHandle));
        }

        if (!GetClientRect(windowHandle, out var clientRect))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Unable to read the window client area.");
        }

        var width = clientRect.Right - clientRect.Left;
        var height = clientRect.Bottom - clientRect.Top;
        var pixelCount = (long)width * height;
        if (width <= 0 || height <= 0 || pixelCount > MaximumPixelCount)
        {
            throw new InvalidOperationException("The window client area has an unsupported size.");
        }

        var windowDc = GetDC(windowHandle);
        if (windowDc == IntPtr.Zero)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Unable to acquire the window device context.");
        }

        var memoryDc = IntPtr.Zero;
        var bitmap = IntPtr.Zero;
        var previousObject = IntPtr.Zero;
        try
        {
            memoryDc = CreateCompatibleDC(windowDc);
            if (memoryDc == IntPtr.Zero)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Unable to create a capture device context.");
            }

            bitmap = CreateCompatibleBitmap(windowDc, width, height);
            if (bitmap == IntPtr.Zero)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Unable to create a capture bitmap.");
            }

            previousObject = SelectObject(memoryDc, bitmap);
            if (previousObject == IntPtr.Zero || previousObject == new IntPtr(-1))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Unable to select the capture bitmap.");
            }

            if (!PrintWindow(windowHandle, memoryDc, PrintClientOnly | PrintRenderFullContent))
            {
                throw new InvalidOperationException(
                    "The game window could not be captured. Some games do not support PrintWindow capture.");
            }

            SelectObject(memoryDc, previousObject);
            previousObject = IntPtr.Zero;

            var pixels = new byte[checked((int)(pixelCount * 4))];
            var bitmapInfo = new BitmapInfo
            {
                Header = new BitmapInfoHeader
                {
                    Size = (uint)Marshal.SizeOf<BitmapInfoHeader>(),
                    Width = width,
                    Height = -height,
                    Planes = 1,
                    BitCount = 32,
                    Compression = BiRgb,
                    SizeImage = (uint)pixels.Length
                }
            };

            if (GetDIBits(
                    windowDc,
                    bitmap,
                    0,
                    (uint)height,
                    pixels,
                    ref bitmapInfo,
                    DibRgbColors) != height)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Unable to read captured pixels.");
            }

            return new CapturedFrame(width, height, pixels);
        }
        finally
        {
            if (previousObject != IntPtr.Zero && memoryDc != IntPtr.Zero)
            {
                SelectObject(memoryDc, previousObject);
            }

            if (bitmap != IntPtr.Zero)
            {
                DeleteObject(bitmap);
            }

            if (memoryDc != IntPtr.Zero)
            {
                DeleteDC(memoryDc);
            }

            ReleaseDC(windowHandle, windowDc);
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(IntPtr windowHandle);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(IntPtr windowHandle, out Rect rect);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr GetDC(IntPtr windowHandle);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int ReleaseDC(IntPtr windowHandle, IntPtr deviceContext);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PrintWindow(IntPtr windowHandle, IntPtr deviceContext, uint flags);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr CreateCompatibleDC(IntPtr deviceContext);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr CreateCompatibleBitmap(IntPtr deviceContext, int width, int height);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr SelectObject(IntPtr deviceContext, IntPtr gdiObject);

    [DllImport("gdi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr gdiObject);

    [DllImport("gdi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteDC(IntPtr deviceContext);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern int GetDIBits(
        IntPtr deviceContext,
        IntPtr bitmap,
        uint startScanLine,
        uint scanLineCount,
        [Out] byte[] pixels,
        ref BitmapInfo bitmapInfo,
        uint usage);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public uint Size;
        public int Width;
        public int Height;
        public ushort Planes;
        public ushort BitCount;
        public uint Compression;
        public uint SizeImage;
        public int XPelsPerMeter;
        public int YPelsPerMeter;
        public uint ColorsUsed;
        public uint ColorsImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        public BitmapInfoHeader Header;
        public uint Colors;
    }
}
