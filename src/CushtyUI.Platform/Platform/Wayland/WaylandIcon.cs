using CushtyUI.Platform.Linux;

namespace CushtyUI.Platform.Wayland;

/// <summary>
/// A window icon as xdg-toplevel-icon takes one: a square of premultiplied ARGB8888 pixels (B, G, R, A in memory) in
/// shared memory the compositor maps.
/// </summary>
internal static unsafe class WaylandIcon
{
    /// <summary>
    /// The RGBA image centred in a transparent square as wide as its longer side, in premultiplied B, G, R, A order.
    /// </summary>
    public static byte[] Square(ReadOnlySpan<byte> rgba, int width, int height)
    {
        int side = Math.Max(width, height);
        int left = (side - width) / 2, top = (side - height) / 2;
        byte[] pixels = new byte[side * side * 4];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int from = ((y * width) + x) * 4;
                int to = (((top + y) * side) + left + x) * 4;
                int alpha = rgba[from + 3];
                pixels[to] = Premultiply(rgba[from + 2], alpha);
                pixels[to + 1] = Premultiply(rgba[from + 1], alpha);
                pixels[to + 2] = Premultiply(rgba[from], alpha);
                pixels[to + 3] = (byte)alpha;
            }
        }

        return pixels;
    }

    private static byte Premultiply(int channel, int alpha) => (byte)(((channel * alpha) + 127) / 255);

    /// <summary>A wl_buffer holding the square's pixels; 0 when shared memory can't be had.</summary>
    public static nint Buffer(byte[] pixels, int side)
    {
        const uint CloseOnExec = 1;
        const int ReadWrite = 3, Shared = 1;
        const uint CreatePool = 0, CreateBuffer = 0, DestroyPool = 1;
        const uint Argb8888 = 0;
        int fd = Libc.memfd_create("cushtyui-icon", CloseOnExec);
        if (fd < 0)
        {
            return 0;
        }

        if (Libc.ftruncate(fd, pixels.Length) != 0)
        {
            Libc.close(fd);
            return 0;
        }

        nint map = Libc.mmap(0, (nuint)pixels.Length, ReadWrite, Shared, fd, 0);
        if (map == -1)
        {
            Libc.close(fd);
            return 0;
        }

        pixels.CopyTo(new Span<byte>((void*)map, pixels.Length));
        Libc.munmap(map, (nuint)pixels.Length);
        nint pool = Wl.Create(
            WaylandConnection.Shm, CreatePool, WaylandProtocols.ShmPool,
            [default, WlArgument.Of(fd), WlArgument.Of(pixels.Length)]);
        Libc.close(fd); // the pool holds its own copy of the descriptor
        nint buffer = Wl.Create(
            pool, CreateBuffer, WaylandProtocols.Buffer,
            [
                default, WlArgument.Of(0), WlArgument.Of(side), WlArgument.Of(side), WlArgument.Of(side * 4),
                WlArgument.Of(Argb8888),
            ]);
        Wl.Destroy(pool, DestroyPool);
        return buffer;
    }
}
