namespace GpuCs.Platform;

public enum NativeSurfaceKind : byte { Unknown, Win32, Wayland, Xlib, Xcb, MetalLayer }

/// <summary>
/// Raw OS handles a graphics backend needs to create a presentation surface.
/// Win32: Display = HINSTANCE, Window = HWND. Wayland: wl_display / wl_surface.
/// Xlib: Display* / Window id. Xcb: xcb_connection_t* / window id. MetalLayer: Window = CAMetalLayer*.
/// SdlWindow: SDL_Window* when created by SDL3 (used by SDL_GPU).
/// </summary>
public readonly record struct NativeSurface(NativeSurfaceKind Kind, nint Display, nint Window, nint SdlWindow = 0);
