namespace Unchudification.Models;

public sealed record GameWindowLookupResult(
    bool Found,
    int? ProcessId,
    IntPtr WindowHandle,
    string Status);
