# NativeSurface

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Platform](GpuCs.Platform.md). Readonly struct: Raw OS handles a graphics backend needs to create a presentation surface. Win32: Display = HINSTANCE, Window = HWND. Wayland: wl_display / wl_surface. Xlib: Display* / Window id. MetalLayer: Window = CAMetalLayer*. SdlWindow: SDL_Window* when created by SDL3 (used by SDL_GPU).

- `NativeSurface(NativeSurfaceKind Kind, nint Display, nint Window, nint SdlWindow = 0)`: Raw OS handles a graphics backend needs to create a presentation surface. Win32: Display = HINSTANCE, Window = HWND. Wayland: wl_display / wl_surface. Xlib: Display* / Window id. MetalLayer: Window = CAMetalLayer*. SdlWindow: SDL_Window* when created by SDL3 (used by SDL_GPU).
- `nint Display { get; init; }`
- `NativeSurfaceKind Kind { get; init; }`
- `nint SdlWindow { get; init; }`
- `nint Window { get; init; }`
- `void Deconstruct(out NativeSurfaceKind Kind, out nint Display, out nint Window, out nint SdlWindow)`
