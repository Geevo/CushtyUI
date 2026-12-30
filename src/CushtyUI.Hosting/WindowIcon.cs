using CushtyUI.Imaging;

namespace CushtyUI.Hosting;

/// <summary>A window's icon as the platforms take it: straight-alpha RGBA, rows top to bottom.</summary>
internal sealed record WindowIcon(int Width, int Height, byte[] Rgba)
{
    /// <summary>
    /// Decodes an icon's bytes at a size, with the reason when it can't. Set by the options an app gives an icon in,
    /// so that one with no icon doesn't bring the image decoders into its executable.
    /// </summary>
    public static Func<byte[], int, (WindowIcon? Icon, string? Error)>? Reader { get; private set; }

    /// <summary>Has <see cref="Reader"/> read icons with the app's image decoder.</summary>
    public static void UseDecoder() => Reader ??= static (encoded, size) =>
        (Decode(encoded, size, ImageSource.Decoder, out string? error), error);

    /// <summary>
    /// Decodes <paramref name="encoded"/> with <paramref name="decoder"/>, an SVG drawn <paramref name="size"/> px
    /// square where it's CushtyUI's own; null, with <paramref name="error"/> saying why, when it can't be read.
    /// </summary>
    public static WindowIcon? Decode(byte[] encoded, int size, IImageDecoder decoder, out string? error)
    {
        bool decoded = decoder is BuiltInDecoder drawn
            ? drawn.TryDecode(encoded, size, size, out int width, out int height, out byte[] rgba, out error)
            : decoder.TryDecode(encoded, out width, out height, out rgba, out error);
        return decoded ? new WindowIcon(width, height, rgba) : null;
    }
}
