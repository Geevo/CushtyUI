using System.Numerics;

namespace CushtyUI.Compositing;

/// <summary>
/// Overlay scrollbar geometry, shared by the compositor (which draws the thumb every frame from the
/// presented scroll offset) and the element tree (which hit-tests and drags it on the app thread).
/// A bar exists only on an axis whose content overflows. Axis 0 = horizontal, 1 = vertical.
/// </summary>
public static class Scrollbars
{
    /// <summary>Gap between the bar and the container's edges.</summary>
    public const float Inset = 2;

    /// <summary>Shortest thumb, so a 100,000-row list still has something to grab.</summary>
    public const float MinThumb = 24;

    /// <summary>
    /// The vertical bars are at the left: the app shows a language written right to left, whose lines start at the
    /// right and whose bars are at their end.
    /// </summary>
    public static bool AtLeft { get; set; }

    private static bool Overflows(RectF rect, Vector2 extent, int axis) =>
        (axis == 0 ? extent.X - rect.Width : extent.Y - rect.Height) > 0.5f;

    /// <summary>
    /// The bar's track along <paramref name="axis"/> inside the container's presented <paramref name="rect"/>; false if
    /// that axis doesn't overflow.
    /// </summary>
    public static bool Track(RectF rect, Vector2 extent, float thickness, int axis, out RectF track)
    {
        track = default;
        if (thickness <= 0 || !Overflows(rect, extent, axis))
        {
            return false;
        }

        // When both axes have bars, each stops short of the corner the other one runs into.
        float corner = Overflows(rect, extent, 1 - axis) ? thickness + Inset : 0;
        if (axis == 1)
        {
            float length = MathF.Max(0, rect.Height - (2 * Inset) - corner);
            float x = AtLeft ? rect.X + Inset : rect.Right - thickness - Inset;
            track = new RectF(x, rect.Y + Inset, thickness, length);
        }
        else
        {
            float length = MathF.Max(0, rect.Width - (2 * Inset) - corner);
            float x = AtLeft ? rect.X + Inset + corner : rect.X + Inset;
            track = new RectF(x, rect.Bottom - thickness - Inset, length, thickness);
        }

        return true;

    }

    /// <summary>
    /// The thumb for scroll <paramref name="offset"/> (overscroll is clamped: the thumb stays in its track).
    /// </summary>
    public static bool Thumb(RectF rect, Vector2 extent, float thickness, int axis, double offset, out RectF thumb)
    {
        thumb = default;
        if (!Track(rect, extent, thickness, axis, out RectF track))
        {
            return false;
        }

        double view = axis == 0 ? rect.Width : rect.Height;
        double content = axis == 0 ? extent.X : extent.Y;
        float length = axis == 0 ? track.Width : track.Height;
        float thumbLength = MathF.Min(length, MathF.Max(MinThumb, (float)(length * view / content)));
        double max = content - view;
        float at = (float)((length - thumbLength) * Math.Clamp(offset / max, 0, 1));
        thumb = axis == 1
            ? new RectF(track.X, track.Y + at, track.Width, thumbLength)
            : new RectF(track.X + at, track.Y, thumbLength, track.Height);
        return true;
    }

    /// <summary>
    /// Inverse of <see cref="Thumb"/>: the scroll offset that puts the thumb's leading edge at
    /// <paramref name="thumbStart"/>.
    /// </summary>
    public static double OffsetForThumb(RectF rect, Vector2 extent, float thickness, int axis, float thumbStart)
    {
        if (!Thumb(rect, extent, thickness, axis, 0, out RectF thumb))
        {
            return 0;
        }

        Track(rect, extent, thickness, axis, out RectF track);
        float travel = axis == 1 ? track.Height - thumb.Height : track.Width - thumb.Width;
        double max = axis == 0 ? extent.X - rect.Width : extent.Y - rect.Height;
        if (travel <= 0)
        {
            return 0;
        }

        float from = axis == 1 ? track.Y : track.X;
        return Math.Clamp((thumbStart - from) / travel, 0, 1) * max;
    }
}
