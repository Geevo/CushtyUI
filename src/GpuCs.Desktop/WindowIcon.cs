using GpuCs.Imaging;
using GpuCs.Platform.Sdl3;

namespace GpuCs.Desktop;

/// <summary>A window's icon as SDL takes it: straight-alpha RGBA, rows top to bottom.</summary>
internal sealed record WindowIcon(int Width, int Height, byte[] Rgba)
{
    /// <summary>
    /// Decodes <paramref name="encoded"/> with <paramref name="decoder"/>, an SVG drawn <paramref name="size"/> px
    /// square where it's SDL3_image; null, with <paramref name="error"/> saying why, when it can't be read.
    /// </summary>
    public static WindowIcon? Decode(byte[] encoded, int size, IImageDecoder decoder, out string? error)
    {
        bool decoded = decoder is SdlImage drawn
            ? drawn.TryDecode(encoded, size, size, out int width, out int height, out byte[] rgba, out error)
            : decoder.TryDecode(encoded, out width, out height, out rgba, out error);
        return decoded ? new WindowIcon(width, height, rgba) : null;
    }
}
