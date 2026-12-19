namespace GpuCs.Platform;

/// <summary>
/// Web views on macOS: not shown yet, so each reports it and the app goes on.
/// <para>The design. WKWebView, from WebKit.framework the system has, gives no frames to draw, so it's composed in
/// Core Animation layers (<see cref="NativeViewPresentation.Layered"/>): the window's Metal layer under it, the
/// WKWebView's layer, and a second Metal layer over it that the renderer draws what comes after the element into,
/// as Windows does with DirectComposition. The page's layer is masked to the element's rounded clip, its opacity and
/// transform set from the scene each frame inside one CATransaction with the Metal layers' present.</para>
/// <para>WKWebView is an NSView, so AppKit gives it the mouse, keys, the input method, the cursor and drags itself
/// once it's in the window's view tree (under the over layer's view, which passes hits through where the app draws
/// nothing); its accessibility elements join the window's as the element's children. Calls run on the main thread,
/// where AppKit wants them; its delegates' callbacks come back queued to the app's thread.</para>
/// </summary>
public sealed class MacWebViews : IWebViewHost
{
    /// <inheritdoc/>
    public IWebView? CreateWebView(IWebViewEvents events, WebViewSettings settings, out string? unavailable)
    {
        unavailable = "Web pages can't be shown on macOS yet.";
        return null;
    }
}
