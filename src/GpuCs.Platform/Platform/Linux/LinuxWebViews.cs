using System.Runtime.InteropServices;

namespace GpuCs.Platform.Linux;

/// <summary>
/// Web views on Linux: not shown yet. Each says what engine it found and the app goes on.
/// <para>The design. WPE WebKit (libWPEWebKit, found at run time, never linked) renders off screen and hands each
/// frame over as a dma-buf: imported into the Vulkan renderer as a texture (VK_EXT_external_memory_dma_buf), the page
/// is drawn in the scene as an image is (<see cref="NativeViewPresentation.Frames"/>), clipped, faded and blurred
/// under glass with no seam, on Wayland and X11 alike. Where the import fails (a driver without the extension, a
/// format it can't sample) Wayland falls back to subsurfaces (<see cref="NativeViewPresentation.Layered"/>): the
/// app's surface under, the page's buffer in a subsurface, a second subsurface of the app's over it with the popups;
/// X11 has no such fallback and reports the web view unavailable.</para>
/// <para>Input goes to the engine by hand, as for WebView2's composition controller: pointer, wheel, touch and keys
/// as WPE's input events, the cursor it asks for set by the window, the input method through the window's
/// text-input; its accessibility tree joined to the window's AT-SPI tree as a child of the element. A thread of its
/// own runs the engine's main loop; calls reach it by g_main_context_invoke and its signals come back queued,
/// waking the app's thread.</para>
/// <para>WebKitGTK (libwebkit2gtk-4.1, 4.0 or 6.0), which distributions ship more often, needs a GTK window of its
/// own: a child window (<see cref="NativeViewPresentation.Window"/>) on X11 only, so it's what's reported when WPE
/// isn't there.</para>
/// </summary>
public sealed class LinuxWebViews : IWebViewHost
{
    // WPE WebKit (the 2.0 API, then 1.1), then WebKitGTK for GTK 3 (libsoup 3, then 2) and GTK 4, as distributions
    // name them.
    private static readonly string[] Engines =
    [
        "libWPEWebKit-2.0.so.1",
        "libWPEWebKit-1.1.so.0",
        "libwebkit2gtk-4.1.so.0",
        "libwebkit2gtk-4.0.so.37",
        "libwebkitgtk-6.0.so.4",
    ];

    public IWebView? CreateWebView(IWebViewEvents events, WebViewSettings settings, out string? unavailable)
    {
        unavailable = Find() is { } engine
            ? $"WebKit ({engine}) is installed, but showing it in a window isn't done on Linux yet."
            : "Web pages need WPE WebKit or WebKitGTK (libwebkit2gtk-4.1), and neither is installed.";
        return null;
    }

    private static string? Find()
    {
        foreach (string name in Engines)
        {
            if (NativeLibrary.TryLoad(name, out nint library))
            {
                NativeLibrary.Free(library);
                return name;
            }
        }

        return null;
    }
}
