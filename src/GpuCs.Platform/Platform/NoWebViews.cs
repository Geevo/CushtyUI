namespace GpuCs.Platform;

/// <summary>
/// Web views where gpu-cs has no engine for the window: each says so, and the app goes on. On macOS the engine would
/// be WKWebView, an NSView added over the window's content view and placed, clipped and given the keyboard as the
/// Windows child window is, once gpu-cs has a window of its own there.
/// </summary>
internal sealed class NoWebViews(string reason) : IWebViewHost
{
    public IWebView? CreateWebView(IWebViewEvents events, WebViewSettings settings, out string? unavailable)
    {
        unavailable = reason;
        return null;
    }
}
