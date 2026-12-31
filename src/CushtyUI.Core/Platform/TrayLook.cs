using CushtyUI.Imaging;
using CushtyUI.Imaging.Codecs;
using CushtyUI.Text;

namespace CushtyUI.Platform;

/// <summary>What an icon in the system's tray looks like: its picture, its name and whether a click does something.
/// </summary>
/// <param name="Name">What the pointer over it and a screen reader say; empty with none.</param>
/// <param name="Shape">The icon as a vector shape, its layers in the theme's colours; null for a picture.</param>
/// <param name="Picture">The icon as a picture; null for a shape.</param>
/// <param name="Clicks">Whether a click runs a command: it opens the menu otherwise.</param>
internal sealed record TrayLook(string Name, VectorPath? Shape, ImageSource? Picture, bool Clicks)
{
    /// <summary>
    /// Whether the icon is a shape in one colour, which the tray it is in chooses, rather than in colours of its own.
    /// </summary>
    public bool IsOneColor => Shape is { Layers.Length: 0 };

    /// <summary>
    /// The icon as the system takes it: <paramref name="size"/> pixels a side, straight-alpha RGBA, rows top to bottom,
    /// one in one colour in <paramref name="ink"/>. All clear while a picture hasn't loaded.
    /// </summary>
    public byte[] Draw(int size, ColorF ink)
    {
        byte[] pixels = new byte[size * size * 4];
        if (Shape is { } shape)
        {
            DrawShape(shape, size, ink, pixels);
        }
        else if (Picture?.ToRgba() is { } picture)
        {
            DrawPicture(ImageSource.BuildLevels(picture.Width, picture.Height, picture.Pixels), size, pixels);
        }

        DecodedImage.Unpremultiply(pixels);
        return pixels;
    }

    // As a window draws an icon: its view box scaled to fit and centred, from the atlas a window's own would be in.
    private static void DrawShape(VectorPath shape, int size, ColorF ink, byte[] pixels)
    {
        RectF box = shape.ViewBox;
        float side = Math.Max(box.Width, box.Height);
        var cache = new GlyphCache(NoGlyphs.Instance, initialSize: 128, colorInitialSize: 128);
        GlyphEntry drawn = cache.GetPath(shape.Id, size / side, side);
        if (drawn.Width == 0)
        {
            return;
        }

        bool colored = shape.Layers.Length > 0;
        AtlasPage page = colored ? cache.Color! : cache.Gray;
        float scale = size / side;
        int left = drawn.Left + (int)MathF.Round((size - (box.Width * scale)) / 2);
        int top = -drawn.Top + (int)MathF.Round((size - (box.Height * scale)) / 2);
        for (int row = Math.Max(0, -top); row < Math.Min(drawn.Height, size - top); row++)
        {
            for (int column = Math.Max(0, -left); column < Math.Min(drawn.Width, size - left); column++)
            {
                int from = ((drawn.Y + row) * page.Size) + drawn.X + column;
                Span<byte> to = pixels.AsSpan((((top + row) * size) + left + column) * 4, 4);
                if (colored)
                {
                    Span<byte> texel = page.Pixels.AsSpan(from * 4, 4); // blue, green, red and alpha
                    (to[0], to[1], to[2], to[3]) = (texel[2], texel[1], texel[0], texel[3]);
                }
                else
                {
                    float alpha = ink.A * page.Pixels[from];
                    to[0] = (byte)MathF.Round(ink.R * alpha);
                    to[1] = (byte)MathF.Round(ink.G * alpha);
                    to[2] = (byte)MathF.Round(ink.B * alpha);
                    to[3] = (byte)MathF.Round(alpha);
                }
            }
        }
    }

    // From the smallest halving still as large as asked for, each pixel mixed from the four around its place there.
    private static void DrawPicture(ImageLevel[] levels, int size, byte[] pixels)
    {
        ImageLevel level = levels[0];
        foreach (ImageLevel smaller in levels)
        {
            if (Math.Max(smaller.Width, smaller.Height) >= size)
            {
                level = smaller;
            }
        }

        float scale = Math.Max(level.Width, level.Height) / (float)size;
        float left = (level.Width - (size * scale)) / 2, top = (level.Height - (size * scale)) / 2;
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                Mix(level, ((x + 0.5f) * scale) + left - 0.5f, ((y + 0.5f) * scale) + top - 0.5f,
                    pixels.AsSpan(((y * size) + x) * 4, 4));
            }
        }
    }

    private static void Mix(ImageLevel level, float x, float y, Span<byte> into)
    {
        int column = (int)MathF.Floor(x), row = (int)MathF.Floor(y);
        float right = x - column, down = y - row;
        for (int part = 0; part < 4; part++)
        {
            float above = Lerp(At(level, column, row, part), At(level, column + 1, row, part), right);
            float below = Lerp(At(level, column, row + 1, part), At(level, column + 1, row + 1, part), right);
            into[part] = (byte)MathF.Round(Lerp(above, below, down));
        }
    }

    private static float Lerp(float from, float to, float along) => from + ((to - from) * along);

    // The edge pixel goes on for half a pixel past the edge; past that, beside a picture that isn't square, is clear.
    private static float At(ImageLevel level, int x, int y, int part)
    {
        bool outside = x < -1 || y < -1 || x > level.Width || y > level.Height;
        if (outside)
        {
            return 0;
        }

        int column = Math.Clamp(x, 0, level.Width - 1), row = Math.Clamp(y, 0, level.Height - 1);
        return level.Pixels[(((row * level.Width) + column) * 4) + part];
    }
}
