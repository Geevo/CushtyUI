using System.Runtime.InteropServices;

namespace CushtyUI.Platform.Sdl3;

/// <summary>
/// Shows each frame on Wayland at the size it was drawn, so a fast resize never stretches one.
/// <para>SDL's Wayland backend gives every window a <c>wp_viewport</c> and, when it acks a configure (at the next
/// frame callback during an interactive resize), sets its destination to the new size. The viewport is double
/// buffered, so the render thread's next commit, a frame drawn at the old size, was scaled by the compositor to
/// the new one: a frame stretched or squashed by the size change, the same artifact <c>DXGI_SCALING_STRETCH</c>
/// gives on Windows. Measured in nested KWin on lavapipe, 3 of 9 commits in a fast drag.</para>
/// <para>The render thread sets the destination to its own frame's logical size just before it presents, so the
/// commit that carries the frame carries the size it was drawn at; the window shows it unscaled and the next
/// frame, at the new size, sets the new one. Requests on a proxy are thread safe in libwayland.</para>
/// </summary>
internal static unsafe class WaylandViewport
{
    private const string Wl = "libwayland-client.so.0";
    private const uint SetDestination = 2; // wp_viewport.set_destination(int width, int height)

    [DllImport(Wl)]
    private static extern uint wl_proxy_get_version(nint proxy);

    [DllImport(Wl)]
    private static extern nint wl_proxy_marshal_array_flags(
        nint proxy, uint opcode, void* iface, uint version, uint flags, int* args);

    /// <summary>The logical size SDL would give a buffer of these pixels at this density (it makes the buffer
    /// <c>round(logical * density)</c>, which this inverts for a density of 1 or more).</summary>
    public static (int Width, int Height) Logical(int pixelWidth, int pixelHeight, float density)
    {
        if (!(density > 0))
        {
            density = 1;
        }

        return ((int)MathF.Round(pixelWidth / density), (int)MathF.Round(pixelHeight / density));
    }

    /// <summary>Sets the destination of <paramref name="viewport"/> for the next commit. Any thread.</summary>
    public static void Set(nint viewport, int width, int height)
    {
        if (viewport == 0 || width <= 0 || height <= 0)
        {
            return;
        }

        // wl_argument is 8 bytes; two ints, each in its own.
        long* args = stackalloc long[2];
        args[0] = width;
        args[1] = height;
        wl_proxy_marshal_array_flags(viewport, SetDestination, null, wl_proxy_get_version(viewport), 0, (int*)args);
    }
}
