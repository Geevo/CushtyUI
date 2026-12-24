using System.Runtime.InteropServices;

namespace CushtyUI.Platform.Cocoa;

/// <summary>
/// A window's web views on macOS: WKWebView, from the WebKit the system has, opened as the first web view asks for
/// it (never linked), so an app that shows none loads none of it.
/// <para>Each page is an NSView in the window's view, between the Metal layer the app draws into and a second one
/// the app draws what comes after the page into (<see cref="NativeViewPresentation.Layered"/>, <see
/// cref="CocoaLayers"/>), placed at its element's rectangle and clipped to what of the element is shown. The app's
/// popups, a dialog's scrim and shadows show over it, and take the clicks where they lie. AppKit gives the page the
/// mouse, the trackpad, keys, the input method, the cursor and drags itself; Tab goes into it and out of it through
/// the window's key view loop.</para>
/// <para>What a Mac's WebKit can't do: mute a page or say whether it plays sound (no public call), ask the app for
/// the location, notifications or reading the clipboard (location and notifications are refused, the clipboard is the
/// engine's own paste prompt), or say which of the matches Find shows (its count is the page's text, read by a
/// script). The page's rounded corners, fade and move on a spring follow its rectangle only.</para>
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("macos")]
internal sealed class CocoaWebViews(CocoaWindow window) : IWebViewHost
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<CocoaWindow, CocoaWebViews> Made = [];
    private static nint s_webKit;
    private static string? s_failure;

    /// <summary>The window's, made the first time a page asks for them.</summary>
    internal static CocoaWebViews Of(CocoaWindow window) => Made.GetValue(window, static made => new(made));

    /// <summary>WebKit, opened once; 0 where it can't be.</summary>
    internal static nint WebKit => s_webKit;

    public IWebView? CreateWebView(IWebViewEvents events, WebViewSettings settings, out string? unavailable)
    {
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(settings);
        if (!Open(out unavailable))
        {
            return null;
        }

        return new CocoaWebView(window, events, settings);
    }

    private static bool Open(out string? unavailable)
    {
        if (s_webKit == 0 && s_failure == null)
        {
            if (!OperatingSystem.IsMacOSVersionAtLeast(12))
            {
                s_failure = "Web pages need macOS 12 or later.";
            }
            else if (!NativeLibrary.TryLoad("/System/Library/Frameworks/WebKit.framework/WebKit", out s_webKit)
                || Objc.Class("WKWebView") == 0)
            {
                s_webKit = 0;
                s_failure = "Web pages couldn't start: the system's WebKit wasn't found.";
            }
        }

        unavailable = s_failure;
        return s_webKit != 0;
    }
}
