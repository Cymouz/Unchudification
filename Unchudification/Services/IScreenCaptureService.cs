using System;
using Unchudification.Models;

namespace Unchudification.Services;

public interface IScreenCaptureService
{
    CapturedFrame CaptureWindow(IntPtr windowHandle);
}
