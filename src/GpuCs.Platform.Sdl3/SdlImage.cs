using System.Runtime.InteropServices;
using GpuCs.Imaging;

namespace GpuCs.Platform.Sdl3;

/// <summary>
/// Image decoding through SDL3_image (C): PNG, JPEG, WebP, GIF (first frame), AVIF, JPEG XL, BMP, TGA, QOI and
/// SVG, whichever formats the installed build was compiled with. Thread-safe: each call decodes into its own
/// surface, and SDL keeps its error string per thread. Needs no <c>SDL_Init</c>, so it works headless.
/// </summary>
public sealed unsafe partial class SdlImage : IImageDecoder
{
    internal const string Lib = "SDL3_image";
    // 64 million pixels, 256 MB of RGBA, a 8192 px square: past this an image is refused, w * h * 4 being past an
    // int's reach long before a picture anyone shows.
    internal const long MaxPixels = 1L << 26;
    private const uint PixelFormatRgba32 = 0x16762004; // SDL_PIXELFORMAT_ABGR8888: bytes R, G, B, A on little-endian

    private SdlImage(int version) => Name = $"SDL3_image {version / 1000000}.{version / 1000 % 1000}.{version % 1000}";

    public string Name { get; }

    /// <summary>The decoder, or null when SDL3_image isn't installed (the built-in PNG reader stays in use).</summary>
    public static SdlImage? TryCreate()
    {
        Sdl.EnsureResolver();
        try { return new SdlImage(IMG_Version()); }
        catch (DllNotFoundException) { return null; }
        catch (EntryPointNotFoundException) { return null; }
    }

    public bool TryDecode(ReadOnlySpan<byte> data, out int width, out int height, out byte[] rgba, out string? error)
    {
        (width, height, rgba, error) = (0, 0, [], null);
        if (SvgViewBox.Add(data) is { } boxed) data = boxed;
        SdlSurface* decoded;
        fixed (byte* p = data)
        {
            nint io = Sdl.SDL_IOFromConstMem(p, (nuint)data.Length);
            if (io == 0) { error = Sdl.GetError(); return false; }
            decoded = IMG_Load_IO(io, 1); // closes the stream
        }
        if (decoded == null) { error = Sdl.GetError(); return false; }
        SdlSurface* surface = decoded->Format == PixelFormatRgba32 ? decoded : Sdl.SDL_ConvertSurface(decoded, PixelFormatRgba32);
        try
        {
            if (surface == null) { error = Sdl.GetError(); return false; }
            int w = surface->W, h = surface->H, pitch = surface->Pitch;
            if (w <= 0 || h <= 0) { error = "empty image"; return false; }
            if ((long)w * h > MaxPixels) { error = $"{w}x{h} is larger than an image is let be"; return false; }
            var pixels = new byte[w * h * 4];
            for (int y = 0; y < h; y++)
                new ReadOnlySpan<byte>(surface->Pixels + (long)y * pitch, w * 4).CopyTo(pixels.AsSpan(y * w * 4, w * 4));
            (width, height, rgba) = (w, h, pixels);
            return true;
        }
        finally
        {
            if (surface != null && surface != decoded) Sdl.SDL_DestroySurface(surface);
            Sdl.SDL_DestroySurface(decoded);
        }
    }

    [LibraryImport(Lib)] private static partial int IMG_Version();
    [LibraryImport(Lib)] private static partial SdlSurface* IMG_Load_IO(nint src, byte closeio);
}
