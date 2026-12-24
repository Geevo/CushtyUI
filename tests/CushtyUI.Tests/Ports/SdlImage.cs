using System.Runtime.InteropServices;
using CushtyUI.Imaging;
using CushtyUI.Platform.Sdl3;

namespace CushtyUI.Tests.Ports;

/// <summary>
/// Image decoding through SDL3_image (C, with libpng, stb_image, libwebp and nanosvg), the oracle the C# decoders
/// are compared with. No product assembly calls it: CushtyUI decodes every format itself. It is found as the other
/// oracles are (<see cref="Oracle"/>): in CushtyUI's own native build, or linked into a NativeAOT test build by
/// <c>CushtyImageOracle</c>. Thread-safe: each call decodes into its own surface, and SDL keeps its error string
/// per thread. Needs no <c>SDL_Init</c>, so it works headless.
/// </summary>
internal sealed unsafe partial class SdlImage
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

    /// <summary>The oracle, or null when SDL3_image isn't there to call.</summary>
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

    /// <summary>
    /// SDL_image's answer, whatever the format: what the tests compare the C# decoders with.
    /// <paramref name="tga"/> asks for its TGA loader, which it uses only when told the file is one.
    /// </summary>
    public bool TryDecodeWithSdl(
        ReadOnlySpan<byte> data, out int width, out int height, out byte[] rgba, out string? error,
        bool tga = false)
    {
        (width, height, rgba, error) = (0, 0, [], null);
        bool sized = ImageHeader.TryReadSize(data, out long statedWidth, out long statedHeight);
        if (sized && ImageHeader.TooLarge(statedWidth, statedHeight, out error))
        {
            return false;
        }

        // An SVG is drawn into the size its header states, so nanosvg can't be asked for more whatever it reads.
        bool svg = ImageHeader.IsSvg(data);
        int svgWidth = sized ? (int)statedWidth : SvgDefaultWidth;
        int svgHeight = sized ? (int)statedHeight : SvgDefaultHeight;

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
            else if (tga)
            {
                fixed (byte* type = "TGA\0"u8)
                {
                    decoded = IMG_LoadTyped_IO(stream, 1, type);
                }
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
    private static partial SdlSurface* IMG_LoadTyped_IO(nint src, byte closeio, byte* type);

    [LibraryImport(Lib)]
    private static partial SdlSurface* IMG_LoadSizedSVG_IO(nint src, int width, int height);
}
