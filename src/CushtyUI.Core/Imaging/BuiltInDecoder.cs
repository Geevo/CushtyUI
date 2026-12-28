using CushtyUI.Imaging.Codecs;

namespace CushtyUI.Imaging;

/// <summary>
/// CushtyUI's own image decoder, in C# with no native library: PNG, JPEG, WebP, GIF (the first frame), BMP, QOI,
/// TGA and DDS through <see cref="ImageCodec"/>, unless the app's project keeps only some
/// (<c>&lt;CushtyImageFormats&gt;png;jpeg&lt;/CushtyImageFormats&gt;</c>), and SVG drawn by
/// <see cref="SvgDecoder"/>. Each file is bounds
/// checked as it is read, and a size past <see cref="ImageHeader.MaxPixels"/> is refused before anything is
/// allocated for it. Thread-safe: a decode keeps nothing between calls.
/// </summary>
public sealed class BuiltInDecoder : IImageDecoder
{
    private BuiltInDecoder()
    {
    }

    /// <summary>The one decoder; it holds no state.</summary>
    public static BuiltInDecoder Instance { get; } = new();

    /// <inheritdoc/>
    public string Name => Describe();

    // The formats as the app was built with them: "CushtyUI (PNG, JPEG, SVG)".
    private static string Describe()
    {
        (ImageFormat Format, string Name)[] formats =
        [
            (ImageFormat.Png, "PNG"), (ImageFormat.Jpeg, "JPEG"), (ImageFormat.WebP, "WebP"),
            (ImageFormat.Gif, "GIF"), (ImageFormat.Bmp, "BMP"), (ImageFormat.Qoi, "QOI"), (ImageFormat.Tga, "TGA"),
            (ImageFormat.Dds, "DDS"),
        ];
        var names = new List<string>();
        foreach ((ImageFormat format, string name) in formats)
        {
            if (ImageCodec.Decodes(format))
            {
                names.Add(name);
            }
        }

        names.Add("SVG");
        return $"CushtyUI ({string.Join(", ", names)})";
    }

    /// <inheritdoc/>
    public bool TryDecode(ReadOnlySpan<byte> data, out int width, out int height, out byte[] rgba, out string? error)
    {
        return TryDecode(data, drawnWidth: 0, drawnHeight: 0, out width, out height, out rgba, out error);
    }

    /// <summary>
    /// Decodes <paramref name="data"/> as the other overload does, but an SVG is drawn <paramref name="drawnWidth"/>
    /// × <paramref name="drawnHeight"/> px rather than at the size it states, as a window's icon is; other images
    /// come at their own size. 0 for the stated size.
    /// </summary>
    public bool TryDecode(ReadOnlySpan<byte> data, int drawnWidth, int drawnHeight, out int width, out int height,
        out byte[] rgba, out string? error)
    {
        (width, height, rgba) = (0, 0, []);
        bool sized = ImageHeader.TryReadSize(data, out long statedWidth, out long statedHeight);
        if (sized && ImageHeader.TooLarge(statedWidth, statedHeight, out error))
        {
            return false;
        }

        if (ImageHeader.IsSvg(data))
        {
            if (drawnWidth > 0 && drawnHeight > 0 && ImageHeader.TooLarge(drawnWidth, drawnHeight, out error))
            {
                return false;
            }

            return SvgDecoder.TryDecode(
                data, ImageHeader.MaxPixels, drawnWidth, drawnHeight, out width, out height, out rgba, out error);
        }

        if (!ImageCodec.TryDecode(data, ImageHeader.MaxPixels, out DecodedImage image, out error))
        {
            ImageFormat format = ImageCodec.Identify(data);
            if (format != ImageFormat.Unknown && !ImageCodec.Decodes(format))
            {
                string name = format.ToString().ToLowerInvariant();
                error = $"{format} images aren't decoded in this app: add {name} to its project's formats, "
                    + $"<CushtyImageFormats>png;{name}</CushtyImageFormats>, or all.";
            }

            return false;
        }

        (width, height, rgba) = (image.Width, image.Height, image.Rgba);
        return true;
    }
}
