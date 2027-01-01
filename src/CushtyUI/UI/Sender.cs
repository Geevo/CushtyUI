using CushtyUI.Compositing;
using CushtyUI.Text;

namespace CushtyUI;

/// <summary>
/// What a tree tells the compositor goes through here, and the time it says it at: that of the update or the input
/// being handled.
/// </summary>
internal sealed class Sender(ICompositorSink sink)
{
    /// <summary>When what is being handled happened.</summary>
    public double Now { get; set; }

    /// <summary>How many commands have gone since it was last set to 0.</summary>
    public int Count { get; set; }

    /// <summary>Device pixels per logical pixel: what's sent lies on that grid, for crisp edges.</summary>
    public float PixelScale { get; set; } = 1;

    /// <summary>A rectangle with each edge on the nearest device pixel.</summary>
    public RectF Snap(RectF rect)
    {
        float left = PixelSnap.Round(rect.X * PixelScale) / PixelScale;
        float top = PixelSnap.Round(rect.Y * PixelScale) / PixelScale;
        float right = PixelSnap.Round(rect.Right * PixelScale) / PixelScale;
        float bottom = PixelSnap.Round(rect.Bottom * PixelScale) / PixelScale;
        return new RectF(left, top, right - left, bottom - top);
    }

    /// <summary>A size no less than <paramref name="size"/> in whole device pixels.</summary>
    public float RoundUp(float size) => MathF.Ceiling(size * PixelScale) / PixelScale;

    // Text goes a piece at a time through here, so that a long one needs no more room than a short one.
    private readonly PlacedGlyph[] _piece = new PlacedGlyph[256];

    /// <summary>
    /// Sends <paramref name="visual"/> the glyphs of its run in its text colour, from where their text's box starts.
    /// </summary>
    public void Glyphs(int visual, ReadOnlySpan<LayoutGlyph> glyphs, float x, float y)
    {
        while (glyphs.Length > 0)
        {
            Span<PlacedGlyph> piece = _piece.AsSpan(0, Math.Min(glyphs.Length, _piece.Length));
            for (int i = 0; i < piece.Length; i++)
            {
                Place(ref piece[i], in glyphs[i], x, y);
            }

            SendGlyphs(visual, piece);
            glyphs = glyphs[piece.Length..];
        }
    }

    /// <summary>Sends those of a text's <paramref name="glyphs"/> a run has, in <paramref name="order"/>.</summary>
    public void Glyphs(int visual, ReadOnlySpan<LayoutGlyph> glyphs, ReadOnlySpan<int> order, float x, float y)
    {
        while (order.Length > 0)
        {
            Span<PlacedGlyph> piece = _piece.AsSpan(0, Math.Min(order.Length, _piece.Length));
            for (int i = 0; i < piece.Length; i++)
            {
                Place(ref piece[i], in glyphs[order[i]], x, y);
            }

            SendGlyphs(visual, piece);
            order = order[piece.Length..];
        }
    }

    // Written where it goes, a field at a time: made first and copied there whole, each letter waited for the fields
    // just written to be read back as one.
    private static void Place(ref PlacedGlyph into, in LayoutGlyph glyph, float x, float y)
    {
        into.Glyph = glyph.Glyph;
        into.X = x + glyph.X;
        into.Y = y + glyph.Y;
        into.Ink = 0;
    }

    private void SendGlyphs(int visual, ReadOnlySpan<PlacedGlyph> glyphs)
    {
        sink.SendGlyphs(visual, glyphs);
        Count++;
    }

    public void Surface(int visual, in SurfaceUpdate update)
    {
        if (sink.SurfaceUpdates is { } updates)
        {
            updates.Add(update);
            Send(new CompositorCommand { Kind = CommandKind.SetSurface, VisualId = visual, Time = Now });
        }
    }

    public void Send(in CompositorCommand command)
    {
        sink.Send(command);
        Count++;
    }
}
