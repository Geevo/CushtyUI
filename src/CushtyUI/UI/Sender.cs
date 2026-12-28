using CushtyUI.Compositing;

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

    // The glyphs of a run added since the last command with some went.
    private CompositorCommand _glyphs;

    /// <summary>
    /// Adds a glyph to the run <paramref name="visual"/> is being sent, in its text colour. It goes with those after
    /// it on its line: <see cref="EndGlyphs"/> sends the last.
    /// </summary>
    public void AddGlyph(int visual, uint glyph, float x, float y)
    {
        if (_glyphs.GlyphCount == CompositorCommand.MaxGlyphs || (_glyphs.GlyphCount > 0 && _glyphs.Value.W != y))
        {
            EndGlyphs();
        }

        if (_glyphs.GlyphCount == 0)
        {
            _glyphs = CompositorCommand.Glyphs(visual, y);
        }

        _glyphs.AddGlyph(glyph, x);
    }

    /// <summary>The run's last glyph was added.</summary>
    public void EndGlyphs()
    {
        if (_glyphs.GlyphCount > 0)
        {
            Send(_glyphs);
            _glyphs.GlyphCount = 0;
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
