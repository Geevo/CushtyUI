using CushtyUI.Platform;

namespace CushtyUI.Graphics.Gles;

/// <summary>
/// A texture, and a framebuffer for each of its layers when it is drawn into. Kept and made again in place, so a
/// window being resized allocates nothing.
/// </summary>
internal sealed unsafe class GlesTexture
{
    public uint Name;
    public uint[] Framebuffers = [];
    public uint Width, Height;

    public void Release()
    {
        if (Framebuffers.Length > 0 && Framebuffers[0] != 0)
        {
            fixed (uint* framebuffers = Framebuffers)
            {
                Gl.DeleteFramebuffers(Framebuffers.Length, framebuffers);
            }

            Array.Clear(Framebuffers);
        }

        if (Name != 0)
        {
            uint name = Name;
            Gl.DeleteTextures(1, &name);
            Name = 0;
        }
    }
}

/// <summary>
/// What a structured buffer of the other renderers is here: a shader storage buffer where OpenGL ES 3.1 has them,
/// else an RGBA32F texture <see cref="GlesRenderer.DataWidth"/> texels a row, each element's float4 fields one texel
/// each, read in the shaders with texelFetch.
/// </summary>
internal struct ShaderData
{
    public uint Name;
    public uint Capacity; // elements
    public int TexelsPerItem;
    public bool IsBuffer;

    public unsafe void Release()
    {
        if (Name != 0)
        {
            uint name = Name;
            if (IsBuffer)
            {
                Gl.DeleteBuffers(1, &name);
            }
            else
            {
                Gl.DeleteTextures(1, &name);
            }

            Name = 0;
        }

        Capacity = 0;
    }
}

/// <summary>
/// The process's EGL displays, one for each kind of window and one with no window for drawing off screen, each
/// initialised once and kept: a display is the driver's connection, and an app's windows share it.
/// </summary>
internal static unsafe class EglDisplays
{
    private static readonly Lock Gate = new();
    private static nint s_surfaceless, s_wayland, s_xcb;
    private static nint s_waylandSource, s_xcbSource;

    public static nint For(NativeSurfaceKind kind, nint native)
    {
        lock (Gate)
        {
            Egl.Load();
            switch (kind)
            {
                case NativeSurfaceKind.Wayland:
                    return Open(ref s_wayland, ref s_waylandSource, Egl.PlatformWayland, native, null);
                case NativeSurfaceKind.Xcb:
                    int* screen = stackalloc int[] { Egl.PlatformXcbScreen, ScreenNumber(), Egl.None };
                    return Open(ref s_xcb, ref s_xcbSource, Egl.PlatformXcb, native, screen);
                case NativeSurfaceKind.Unknown:
                    nint none = 0;
                    return Open(ref s_surfaceless, ref none, Egl.PlatformSurfaceless, 0, null);
                default:
                    throw new InvalidOperationException($"OpenGL ES can't draw to a {kind} window here.");
            }
        }
    }

    private static nint Open(ref nint display, ref nint source, int platform, nint native, int* attributes)
    {
        if (display != 0 && source == native)
        {
            return display;
        }

        nint made = Egl.GetPlatformDisplay != null ? Egl.GetPlatformDisplay(platform, native, attributes) : 0;
        if (made == 0 && platform == Egl.PlatformSurfaceless)
        {
            made = Egl.GetDisplay(0);
        }

        if (made == 0)
        {
            throw new InvalidOperationException($"EGL has no display for platform 0x{platform:X4}.");
        }

        int major, minor;
        if (Egl.Initialize(made, &major, &minor) == 0)
        {
            throw Egl.Failed("eglInitialize");
        }

        display = made;
        source = native;
        return made;
    }

    // DISPLAY's screen, the ".n" after its display number: 0 where it names none.
    private static int ScreenNumber()
    {
        string? name = Environment.GetEnvironmentVariable("DISPLAY");
        int colon = name?.LastIndexOf(':') ?? -1;
        int dot = colon >= 0 ? name!.IndexOf('.', colon) : -1;
        return dot >= 0 && int.TryParse(name.AsSpan(dot + 1), out int screen) ? screen : 0;
    }
}
