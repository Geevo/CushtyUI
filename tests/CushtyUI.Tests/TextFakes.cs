using System.Numerics;
using CushtyUI.Compositing;
using CushtyUI.Diagnostics;
using CushtyUI.Motion;
using CushtyUI.Platform;
using CushtyUI.Scene;
using CushtyUI.Text;
using SceneT = CushtyUI.Scene.Scene;

namespace CushtyUI.Tests;

/// <summary>Monospace shaper: every char is one glyph (its code point) with advance size/2.</summary>
internal sealed class FakeShaper : ITextShaper
{
    public int ShapeCalls;

    public FontMetrics GetMetrics(FontId font, float size) => new(size * 0.8f, size * 0.2f, 0);

    public int Shape(ReadOnlySpan<char> text, FontId font, float size, ref ShapedGlyph[] glyphs)
    {
        ShapeCalls++;
        if (glyphs.Length < text.Length)
        {
            glyphs = new ShapedGlyph[text.Length * 2];
        }

        for (int i = 0; i < text.Length; i++)
        {
            glyphs[i] = new ShapedGlyph { Glyph = text[i], X = i * size * 0.5f, Advance = size * 0.5f, Cluster = i };
        }

        return text.Length;
    }
}

/// <summary>Solid boxes, sized from the pixel size (spaces are empty).</summary>
internal sealed class FakeRasterizer : IGlyphRasterizer
{
    private byte[] _pixels = new byte[64 * 64];
    public int Calls;
    public int Growths { get; private set; }

    /// <summary>
    /// Glyph ids at or above this come back as colour (BGRA) images, like emoji, and so do surrogates
    /// (FakeShaper's glyphs for an emoji).
    /// </summary>
    public const uint FirstColorGlyph = 0x1F000;

    public bool TryRasterize(FontId font, uint glyph, float pixelSize, float subpixelX, out GlyphImage image)
    {
        Calls++;
        int width = glyph == ' ' ? 0 : Math.Max(1, (int)(pixelSize * 0.4f));
        int height = glyph == ' ' ? 0 : (int)(pixelSize * 0.7f);
        bool color = glyph >= FirstColorGlyph || char.IsSurrogate((char)glyph);
        int bpp = color ? 4 : 1;
        if (_pixels.Length < width * height * bpp)
        {
            _pixels = new byte[width * height * bpp];
            Growths++;
        }

        Array.Fill(_pixels, (byte)255);
        image = new GlyphImage(_pixels.AsSpan(0, width * height * bpp), width, height, width * bpp, 0, height, color);
        return true;
    }
}

internal sealed class RecordingSink(GlyphCache? cache = null) : ICompositorSink
{
    public readonly Compositor Compositor = new(cache);
    public int Commands, TextRuns, Glyphs, Scrolls, Reveals;
    public CompositorCommand LastTextColor, LastBorderWidth;
    private readonly int[] _byKind = new int[64];

    /// <summary>Commands of this kind sent so far.</summary>
    public int Count(CommandKind kind) => _byKind[(int)kind];

    public void Send(in CompositorCommand command)
    {
        Compositor.Apply(command);
        Commands++;
        _byKind[(int)command.Kind]++;
        switch (command.Kind)
        {
            case CommandKind.SetText:
                TextRuns++;
                break;
            case CommandKind.TextGlyph:
                Glyphs++;
                break;
            case CommandKind.ScrollBy:
                Scrolls++;
                break;
            case CommandKind.ScrollIntoView:
                Reveals++;
                break;
            case CommandKind.SetProperty when command.Property == VisualProperty.TextColor:
                LastTextColor = command;
                break;
            case CommandKind.SetProperty when command.Property == VisualProperty.BorderWidth:
                LastBorderWidth = command;
                break;
        }
    }

    public void SendGlyphs(int visual, ReadOnlySpan<PlacedGlyph> glyphs)
    {
        Compositor.AddGlyphs(visual, glyphs);
        Commands++;
        _byKind[(int)CommandKind.TextGlyphs]++;
        Glyphs += glyphs.Length;
    }

    public void Reset()
    {
        Commands = TextRuns = Glyphs = Scrolls = Reveals = 0;
        Array.Clear(_byKind);
    }
}
