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
    // The size a browser gives an SVG that states none: nanosvg would size it by its drawing, unbounded.
    private const int SvgDefaultWidth = 300, SvgDefaultHeight = 150;
    private const uint PixelFormatRgba32 = 0x16762004; // SDL_PIXELFORMAT_ABGR8888: bytes R, G, B, A on little-endian

    private SdlImage(int version)
    {
        Name = $"SDL3_image {version / 1000000}.{version / 1000 % 1000}.{version % 1000}";
    }

    public string Name { get; }

    /// <summary>The decoder, or null when SDL3_image isn't installed (the built-in PNG reader stays in use).</summary>
    public static SdlImage? TryCreate()
    {
        Sdl.EnsureResolver();
        try
        {
            return new SdlImage(IMG_Version());
        }
        catch (DllNotFoundException)
        {
            return null;
        }
        catch (EntryPointNotFoundException)
        {
            return null;
        }
    }

    public bool TryDecode(ReadOnlySpan<byte> data, out int width, out int height, out byte[] rgba, out string? error) =>
        TryDecode(data, drawnWidth: 0, drawnHeight: 0, out width, out height, out rgba, out error);

    /// <summary>
    /// Decodes <paramref name="data"/> as <see cref="TryDecode(ReadOnlySpan{byte}, out int, out int, out byte[], out
    /// string?)"/> does, but an SVG is drawn <paramref name="drawnWidth"/> × <paramref name="drawnHeight"/> px rather
    /// than at the size it states, as a window's icon is; other images come at their own size. 0 for the stated size.
    /// </summary>
    public bool TryDecode(ReadOnlySpan<byte> data, int drawnWidth, int drawnHeight, out int width, out int height,
        out byte[] rgba, out string? error)
    {
        (width, height, rgba, error) = (0, 0, [], null);
        bool sized = ImageHeader.TryReadSize(data, out long statedWidth, out long statedHeight);
        if (sized && ImageHeader.TooLarge(statedWidth, statedHeight, out error))
        {
            return false;
        }

        if (drawnWidth > 0 && drawnHeight > 0 && ImageHeader.TooLarge(drawnWidth, drawnHeight, out error))
        {
            return false;
        }

        // An SVG is drawn into the size its header states, or the size asked for, so nanosvg can't be asked for more
        // whatever it reads.
        bool svg = ImageHeader.IsSvg(data);
        int svgWidth = sized ? (int)statedWidth : SvgDefaultWidth;
        int svgHeight = sized ? (int)statedHeight : SvgDefaultHeight;
        if (drawnWidth > 0 && drawnHeight > 0)
        {
            (svgWidth, svgHeight) = (drawnWidth, drawnHeight);
        }

        if (svg && SvgViewBox.Add(data) is { } boxed)
        {
            data = boxed;
        }

        SdlSurface* decoded;
        fixed (byte* bytes = data)
        {
            nint stream = Sdl.SDL_IOFromConstMem(bytes, (nuint)data.Length);
            if (stream == 0)
            {
                error = Sdl.GetError();
                return false;
            }

            if (svg)
            {
                decoded = IMG_LoadSizedSVG_IO(stream, svgWidth, svgHeight);
                Sdl.SDL_CloseIO(stream);
            }
            else
            {
                decoded = IMG_Load_IO(stream, 1); // closes the stream
            }
        }

        if (decoded == null)
        {
            error = Sdl.GetError();
            return false;
        }

        SdlSurface* surface = decoded->Format == PixelFormatRgba32
            ? decoded
            : Sdl.SDL_ConvertSurface(decoded, PixelFormatRgba32);
        try
        {
            if (surface == null)
            {
                error = Sdl.GetError();
                return false;
            }

            int imageWidth = surface->Width;
            int imageHeight = surface->Height;
            int pitch = surface->Pitch;
            if (imageWidth <= 0 || imageHeight <= 0)
            {
                error = "empty image";
                return false;
            }

            if (ImageHeader.TooLarge(imageWidth, imageHeight, out error))
            {
                return false;
            }

            byte[] pixels = new byte[imageWidth * imageHeight * 4];
            for (int y = 0; y < imageHeight; y++)
            {
                int rowBytes = imageWidth * 4;
                var row = new ReadOnlySpan<byte>(surface->Pixels + ((long)y * pitch), rowBytes);
                row.CopyTo(pixels.AsSpan(y * rowBytes, rowBytes));
            }

            (width, height, rgba) = (imageWidth, imageHeight, pixels);
            return true;
        }
        finally
        {
            if (surface != null && surface != decoded)
            {
                Sdl.SDL_DestroySurface(surface);
            }

            Sdl.SDL_DestroySurface(decoded);
        }
    }

    [LibraryImport(Lib)]
    private static partial int IMG_Version();

    [LibraryImport(Lib)]
    private static partial SdlSurface* IMG_Load_IO(nint src, byte closeio);

    [LibraryImport(Lib)]
    private static partial SdlSurface* IMG_LoadSizedSVG_IO(nint src, int width, int height);
}
