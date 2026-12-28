namespace CushtyUI.Platform;

/// <summary>Which system's handles a <see cref="NativeSurface"/> holds.</summary>
public enum NativeSurfaceKind : byte
{
    /// <summary>None: the window isn't open, or has no handles to give.</summary>
    Unknown,
    /// <summary>A Windows window.</summary>
    Win32,
    /// <summary>A Wayland surface.</summary>
    Wayland,
    /// <summary>An X11 window, through Xlib.</summary>
    Xlib,
    /// <summary>An X11 window, through XCB.</summary>
    Xcb,
    /// <summary>A Mac window's Metal layer.</summary>
    MetalLayer,
    /// <summary>An Android activity's window.</summary>
    Android,
}

/// <summary>
/// Raw OS handles a graphics backend needs to create a presentation surface.
/// Win32: Display = HINSTANCE, Window = HWND. Wayland: wl_display / wl_surface.
/// Xlib: Display* / Window id. Xcb: xcb_connection_t* / window id. MetalLayer: Window = CAMetalLayer*.
/// Android: Window = ANativeWindow*.
/// </summary>
public readonly record struct NativeSurface(NativeSurfaceKind Kind, nint Display, nint Window)
{
    /// <summary>SDL's own SDL_Window*, which SDL_GPU draws into, in the tests' build alone.</summary>
    internal nint SdlWindow { get; init; }

    /// <summary>
    /// A window of Windows made to be seen through where its frames are clear, which it has to be from the start.
    /// </summary>
    internal bool SeeThrough { get; init; }
}
