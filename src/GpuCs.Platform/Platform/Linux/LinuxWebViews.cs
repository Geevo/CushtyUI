using System.Runtime.InteropServices;

namespace GpuCs.Platform.Linux;

/// <summary>
/// Web views on Linux: WebKitGTK, found at run time (never linked), is the engine they would use. Until the engine is
/// put in a window of gpu-cs's own, each says what it found and the app goes on.
/// <para>The design, for X11: a GTK thread of its own runs gtk_main; each view is a GtkWindow (popup, undecorated)
/// holding a WebKitWebView, its X window reparented into the app's window and moved, cut (XShape) and shown as the
/// Windows child window is; calls go to it by g_idle_add and its signals come back queued, waking the app's thread.
/// Under Wayland a surface of another process's connection can't be put in the app's window, so there it's
/// unavailable unless the app runs on X11 (XWayland).</para>
/// </summary>
public sealed class LinuxWebViews : IWebViewHost
{
    // WebKitGTK for GTK 3 (libsoup 3, then 2) and GTK 4, as distributions name them.
    private static readonly string[] Engines =
    [
        "libwebkit2gtk-4.1.so.0",
        "libwebkit2gtk-4.0.so.37",
        "libwebkitgtk-6.0.so.4",
    ];

    public IWebView? CreateWebView(IWebViewEvents events, WebViewSettings settings, out string? unavailable)
    {
        unavailable = Find() is { } engine
            ? $"WebKitGTK ({engine}) is installed, but showing it in a window isn't done on Linux yet."
            : "Web pages need WebKitGTK (libwebkit2gtk-4.1), which isn't installed.";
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
