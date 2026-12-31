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

    /// <summary>
    /// Sends <paramref name="visual"/> the glyphs of its run in its text colour, as many of a line to a command as it
    /// holds, from where their text's box starts.
    /// </summary>
    public void Glyphs(int visual, ReadOnlySpan<LayoutGlyph> glyphs, float x, float y)
    {
        int start = 0;
        while (start < glyphs.Length)
        {
            int end = start + 1;
            int most = Math.Min(glyphs.Length, start + CompositorCommand.MaxGlyphs);
            while (end < most && glyphs[end].Y == glyphs[start].Y)
            {
                end++;
            }

            Send(CompositorCommand.Glyphs(visual, glyphs[start..end], x, y));
            start = end;
        }
    }

    /// <summary>Sends those of a text's <paramref name="glyphs"/> a run has, in <paramref name="order"/>.</summary>
    public void Glyphs(int visual, ReadOnlySpan<LayoutGlyph> glyphs, ReadOnlySpan<int> order, float x, float y)
    {
        Span<LayoutGlyph> together = stackalloc LayoutGlyph[CompositorCommand.MaxGlyphs];
        int count = 0;
        foreach (int glyph in order)
        {
            if (count == together.Length || (count > 0 && glyphs[glyph].Y != together[0].Y))
            {
                Send(CompositorCommand.Glyphs(visual, together[..count], x, y));
                count = 0;
            }

            together[count++] = glyphs[glyph];
        }

        if (count > 0)
        {
            Send(CompositorCommand.Glyphs(visual, together[..count], x, y));
        }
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
