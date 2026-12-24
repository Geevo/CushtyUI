namespace CushtyUI.Platform.Win32;

/// <summary>
/// A window's web views on Windows, drawn by the WebView2 runtime the system has: into the window's own layers, where
/// its renderer draws into DirectComposition's (D3D11's does), so the app's popups and dialogs show over the page, and
/// in a child window of their own otherwise (<c>CUSHTY_WEBVIEW=window</c> asks for that). Made by the first web view,
/// so an app that never shows one keeps none of this. Each view closes with the window it's in.
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
internal sealed class Win32WebViews(Win32Window window) : IWebViewHost
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Win32Window, Win32WebViews> Made = [];

    /// <summary>The window's, made the first time a page asks for them.</summary>
    internal static Win32WebViews Of(Win32Window window) => Made.GetValue(window, static made => new(made));

    public IWebView? CreateWebView(IWebViewEvents events, WebViewSettings settings, out string? unavailable)
    {
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(settings);
        if (WebView2Runtime.Find(out unavailable) is not { } library)
        {
            return null;
        }

        CompositionLayers? layers = Composed() ? CompositionLayers.For(window) : null;
        return new WebView2View(window, events, settings, library, layers);
    }

    // Whether the window's renderer draws into the system's layers: D3D11's, the default, does.
    private static bool Composed()
    {
        if (Environment.GetEnvironmentVariable("CUSHTY_WEBVIEW") == "window")
        {
            return false;
        }

        string? renderer = Environment.GetEnvironmentVariable("CUSHTY_RENDERER");
        return string.IsNullOrEmpty(renderer) || renderer.Equals("d3d11", StringComparison.OrdinalIgnoreCase)
            || renderer.Equals("auto", StringComparison.OrdinalIgnoreCase);
    }
}
