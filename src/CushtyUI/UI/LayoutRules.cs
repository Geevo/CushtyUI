using System.Numerics;

namespace CushtyUI;

/// <summary>The sums of the layout that need nothing but what they're given: one child's style and its sizes.</summary>
internal static class LayoutRules
{
    /// <summary>How much of the room left along its line a child asks for: 0 for none.</summary>
    public static float GrowWeight(ref LayoutStyle layout, bool row)
    {
        Length main = row ? layout.Width : layout.Height;
        if (main.Kind == SizeKind.Fill)
        {
            return main.Value > 0 ? main.Value : 1;
        }

        return layout.Grow;
    }

    /// <summary>
    /// A child's size along an axis it has <paramref name="room"/> on to itself: all of it when it stretches, the part
    /// it asks for as a share of its parent, else what it measured.
    /// </summary>
    public static float SizeIn(Length length, float room, float measured, bool stretch)
    {
        if (length.Kind == SizeKind.OfParent)
        {
            return length.Value * room;
        }

        return stretch ? room : measured;
    }

    /// <summary>A size held to its least and its most, 0 for no most.</summary>
    public static float Clamp(float value, float min, float max)
    {
        value = MathF.Max(value, min);
        return max > 0 ? MathF.Min(value, max) : value;
    }

    /// <summary>
    /// A child's place across its parent: its own, else the parent's, but a child keeping its natural width (a button)
    /// isn't stretched across a column by the parent's: it sits at the start.
    /// </summary>
    public static Align CrossAlign(in LayoutStyle child, Align parentAlign, bool row)
    {
        if (child.AlignSelf is { } own)
        {
            return own;
        }

        if (parentAlign == Align.Stretch && child.NaturalWidth && !row)
        {
            return Align.Start;
        }

        return parentAlign;
    }

    /// <summary>
    /// How what a line leaves <paramref name="free"/> goes round its <paramref name="count"/> children by the justify:
    /// before the first of them, and between each and the next.
    /// </summary>
    public static (float Lead, float Between) Spread(Justify justify, float free, int count, float gap) =>
        justify switch
        {
            Justify.Center => (free * 0.5f, gap),
            Justify.End => (free, gap),
            Justify.SpaceBetween when count > 1 => (0, gap + (free / (count - 1))),
            Justify.SpaceAround => (free / count * 0.5f, gap + (free / count)),
            _ => (0, gap),
        };

    /// <summary>
    /// An absolute child's place inside its parent's padding (inner, the content box, not CSS's padding box): pinned to
    /// a side or the middle of each axis, then moved by its offset, which may reach back into the padding. One that
    /// scrolls is its content's size as far as the parent has room for it.
    /// </summary>
    public static RectF AbsoluteRect(ref Node child, RectF inner)
    {
        ref LayoutStyle childLayout = ref child.Layout;
        bool fillsWidth = childLayout.Width.Kind == SizeKind.Fill;
        bool fillsHeight = childLayout.Height.Kind == SizeKind.Fill;
        float width = SizeIn(childLayout.Width, inner.Width, child.Measured.X, fillsWidth);
        float height = SizeIn(childLayout.Height, inner.Height, child.Measured.Y, fillsHeight);
        if (childLayout.Width.Kind == SizeKind.Auto && (childLayout.Scroll & ScrollMode.Horizontal) != 0)
        {
            float least = MathF.Max(childLayout.MinWidth, childLayout.Padding.Horizontal);
            width = ScrollerSize(width, least, inner.Width, childLayout.PinX, childLayout.Offset.X);
        }

        if (childLayout.Height.Kind == SizeKind.Auto && (childLayout.Scroll & ScrollMode.Vertical) != 0)
        {
            float least = MathF.Max(childLayout.MinHeight, childLayout.Padding.Vertical);
            height = ScrollerSize(height, least, inner.Height, childLayout.PinY, childLayout.Offset.Y);
        }

        float x = childLayout.PinX switch
        {
            Align.Center => (inner.Width - width) / 2,
            Align.End => inner.Width - width,
            _ => 0,
        };
        float y = childLayout.PinY switch
        {
            Align.Center => (inner.Height - height) / 2,
            Align.End => inner.Height - height,
            _ => 0,
        };
        return new RectF(inner.X + x + childLayout.Offset.X, inner.Y + y + childLayout.Offset.Y, width, height);
    }

    // A placed scroller's size: its content's, or the room between where it starts and the parent's far side.
    private static float ScrollerSize(float content, float least, float room, Align pin, float offset)
    {
        float taken = pin switch
        {
            Align.End => -offset,
            Align.Center => 2 * MathF.Abs(offset),
            _ => offset,
        };
        return MathF.Min(content, MathF.Max(least, room - MathF.Max(0, taken)));
    }

    /// <summary>
    /// The size of an image or an icon: the natural size, scaled down (aspect kept) to its max width and height; with
    /// one side fixed, the other from the aspect ratio. Both fixed: as given. Never smaller than its content. With an
    /// auto height, once laid out at a width (<paramref name="at"/>: stretched, grown or shrunk), as tall as the
    /// aspect ratio makes that width, as a browser sizes an image with <c>width: 100%</c>.
    /// </summary>
    public static (float W, float H) PictureSize(
        in LayoutStyle layout, Vector2 natural, float width, float height, float at)
    {
        if (natural.X <= 0 || natural.Y <= 0)
        {
            return (width, height);
        }

        bool fixedW = layout.Width.Kind == SizeKind.Fixed, fixedH = layout.Height.Kind == SizeKind.Fixed;
        if (fixedW && fixedH)
        {
            return (width, height);
        }

        if (fixedW)
        {
            return (width, MathF.Max(height, width * natural.Y / natural.X));
        }

        if (!fixedH && layout.Height.Kind == SizeKind.Auto && at > 0)
        {
            float fitScale = 1;
            if (layout.MaxWidth > 0)
            {
                fitScale = MathF.Min(fitScale, layout.MaxWidth / natural.X);
            }

            if (layout.MaxHeight > 0)
            {
                fitScale = MathF.Min(fitScale, layout.MaxHeight / natural.Y);
            }

            float aspectHeight = MathF.Max(0, at - layout.Padding.Horizontal) * natural.Y / natural.X;
            return (MathF.Max(width, natural.X * fitScale), aspectHeight + layout.Padding.Vertical);
        }

        if (fixedH)
        {
            return (MathF.Max(width, height * natural.X / natural.Y), height);
        }

        float scale = 1;
        if (layout.MaxWidth > 0)
        {
            scale = MathF.Min(scale, layout.MaxWidth / natural.X);
        }

        if (layout.MaxHeight > 0)
        {
            scale = MathF.Min(scale, layout.MaxHeight / natural.Y);
        }

        return (MathF.Max(width, natural.X * scale), MathF.Max(height, natural.Y * scale));
    }
}
