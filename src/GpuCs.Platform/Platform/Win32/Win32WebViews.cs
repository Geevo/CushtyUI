namespace GpuCs.Platform.Win32;

/// <summary>
/// A window's web views on Windows, drawn by the WebView2 runtime the system has. An app that never shows a web view
/// keeps none of this but the object: what makes one is reached only through <see cref="CreateWebView"/>.
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public sealed class Win32WebViews(Win32Window window) : IWebViewHost, IDisposable
{
    private readonly List<IWebView> _made = [];

    public IWebView? CreateWebView(IWebViewEvents events, WebViewSettings settings, out string? unavailable)
    {
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(settings);
        if (WebView2Runtime.Find(out unavailable) is not { } library)
        {
            return null;
        }

        var view = new WebView2View(window, events, settings, library);
        _made.Add(view);
        return view;
    }

    /// <summary>Closes the web views made over the window, as it closes.</summary>
    public void Dispose()
    {
        foreach (IWebView view in _made)
        {
            view.Dispose();
        }

        _made.Clear();
    }
}
