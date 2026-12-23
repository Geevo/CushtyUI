using System.Numerics;

namespace GpuCs.UI;

/// <summary>Where the caret of the text with the focus is, for a popup placed at it.</summary>
internal interface IFocusedCaret
{
    /// <summary>The element of the text with the focus, or -1.</summary>
    int FocusedText { get; }

    /// <summary>
    /// The caret's line in the window, no wider than a caret, <paramref name="back"/> characters before it; false with
    /// no text focused. It is kept inside what its text shows: <paramref name="ahead"/> is how far the text has yet to
    /// scroll to have it there.
    /// </summary>
    bool TryGetCaretLine(int back, out RectF line, out Vector2 ahead);
}

/// <summary>
/// Where a popup goes, once it is measured: a dialog in the middle of the window, a pinned one in a corner of it, and
/// any other beside its anchor or at its point, on the side with room. It is worked out on the screen, from what was
/// last presented, and given in the popup's own scroll context, as it moves with what scrolls its anchor.
/// </summary>
internal sealed class PopupBounds(Nodes nodes, OnScreen onScreen, IFocusedCaret? caret = null)
{
    private int _caretPopup = -1; // the last popup placed at a caret, and where that was: it stays there while the
    private RectF _caretLine;     // focus is in what it holds
    private Vector2 _caretAhead;  // how far the text a popup scrolls with has yet to scroll to its caret

    /// <summary>Between a popup and its anchor, and the least it keeps from the window's edge.</summary>
    public const float Gap = 4;

    /// <summary>The least a dialog keeps from the window's edge.</summary>
    public const float DialogMargin = 24;

    /// <summary>
    /// A tooltip on an element taller than this goes just below the pointer, not under the element's bottom edge.
    /// </summary>
    public const float TallAnchor = 48;

    /// <summary>How far under the pointer that is: a cursor's height, so it doesn't cover what it is on.</summary>
    public const float PointerReach = 20;

    /// <summary>Where <paramref name="popup"/> goes.</summary>
    public RectF Of(int popup, float pixelScale)
    {
        ref Node node = ref nodes[popup];
        RectF window = nodes[0].Rect;
        RectF bounds;
        Vector2 ahead = default;
        if (node.Modal && !node.FillsWindow)
        {
            bounds = InTheMiddle(ref node, window);
        }
        else if (node.Scrim || node.FillsWindow)
        {
            bounds = window;
        }
        else if (node.InWindow)
        {
            bounds = Pinned(ref node, window, nodes[0].RightToLeft);
        }
        else if (node.Follow)
        {
            return Following(ref node, window, AnchorOf(popup), pixelScale);
        }
        else
        {
            _caretAhead = default;
            // Right to left, its start is the anchor's right edge, and Beside is to the left.
            int anchor = node.AnchorNode >= 0 && nodes[node.AnchorNode].Alive ? node.AnchorNode : node.Parent;
            bounds = Beside(ref node, window, AnchorOf(popup), nodes[Math.Max(0, anchor)].RightToLeft);
            ahead = _caretAhead;
        }

        Vector2 shift = onScreen.ShiftIn(node.SentClip) + ahead;
        return new RectF(bounds.X - shift.X, bounds.Y - shift.Y, bounds.Width, bounds.Height);
    }

    private static RectF InTheMiddle(ref Node dialog, RectF window)
    {
        float width = MathF.Min(dialog.Measured.X, MathF.Max(0, window.Width - (2 * DialogMargin)));
        float height = MathF.Min(dialog.Measured.Y, MathF.Max(0, window.Height - (2 * DialogMargin)));
        if (dialog.Layout.MaxWidthOfParent > 0)
        {
            width = MathF.Min(width, window.Width * dialog.Layout.MaxWidthOfParent);
        }

        if (dialog.Layout.MaxHeightOfParent > 0)
        {
            height = MathF.Min(height, window.Height * dialog.Layout.MaxHeightOfParent);
        }

        float top = dialog.DialogTop > 0
            ? MathF.Min(dialog.DialogTop, MathF.Max(DialogMargin, window.Height - DialogMargin - height))
            : (window.Height - height) / 2;
        float left = MathF.Round(window.X + ((window.Width - width) / 2));
        return new RectF(left, MathF.Round(window.Y + top), width, height);
    }

    // In the window's corner its pin names, moved by the pin's offset: Pin(Align.End, Align.Start, 0, 96) is the top
    // end, the right (the left right to left), under 96 px of title bar and toolbar.
    private static RectF Pinned(ref Node node, RectF window, bool rightToLeft)
    {
        float margin = node.WindowMargin;
        ref readonly LayoutStyle layout = ref node.Layout;
        float roomX = window.Width - (2 * margin) - MathF.Abs(layout.Offset.X);
        float roomY = window.Height - (2 * margin) - MathF.Abs(layout.Offset.Y);
        float width = MathF.Min(node.Measured.X, MathF.Max(0, roomX));
        float height = MathF.Min(node.Measured.Y, MathF.Max(0, roomY));
        Align pinX = layout.PinX;
        float offsetX = layout.Offset.X;
        if (rightToLeft)
        {
            pinX = pinX switch { Align.Start or Align.Stretch => Align.End, Align.End => Align.Start, _ => pinX };
            offsetX = -offsetX;
        }

        float left = pinX switch
        {
            Align.Start or Align.Stretch => window.X + margin,
            Align.Center => window.X + ((window.Width - width) / 2),
            _ => window.Right - margin - width,
        };
        float top = layout.PinY switch
        {
            Align.Start => window.Y + margin,
            Align.Center => window.Y + ((window.Height - height) / 2),
            _ => window.Bottom - margin - height,
        };
        return new RectF(left + offsetX, top + layout.Offset.Y, width, height);
    }

    // What it goes beside, as it is on the screen: its anchor, the caret or the point it opens at.
    private RectF AnchorOf(int popup)
    {
        ref Node node = ref nodes[popup];
        if (node.AtCaret)
        {
            if (caret != null && caret.TryGetCaretLine(node.CaretBack, out RectF line, out Vector2 ahead))
            {
                _caretPopup = popup;
                _caretLine = line;
                _caretAhead = caret.FocusedText == node.SentClip ? ahead : default;
            }

            if (_caretPopup == popup)
            {
                return _caretLine;
            }
        }

        if (node.HasPoint)
        {
            // A window made smaller since can end before the point: the popup keeps to what there is.
            RectF window = nodes[0].Rect;
            float x = Math.Clamp(node.Point.X, window.X, window.Right);
            return new RectF(x, Math.Clamp(node.Point.Y, window.Y, window.Bottom), 0, 0);
        }

        int anchor = node.AnchorNode >= 0 && nodes[node.AnchorNode].Alive ? node.AnchorNode : node.Parent;
        Vector2 shift = onScreen.ShiftIn(nodes[anchor].SentClip);
        RectF rect = nodes[anchor].Rect;
        return new RectF(rect.X + shift.X, rect.Y + shift.Y, rect.Width, rect.Height);
    }

    // A drag preview stays under the pointer: kept inside the window, never flipped to the other side. It is on whole
    // device pixels: at a fraction, each line of text and each icon inside snapped to pixels on its own, at different
    // moments, and they stepped a pixel against each other and the card's edges as it moved.
    private RectF Following(ref Node node, RectF window, RectF anchor, float pixelScale)
    {
        float width = node.Measured.X;
        float height = node.Measured.Y;
        float x = MathF.Max(window.X, MathF.Min(anchor.X, window.Right - width));
        float y = MathF.Max(window.Y, MathF.Min(anchor.Y, window.Bottom - height));
        Vector2 shift = onScreen.ShiftIn(node.SentClip);
        float snappedX = PixelSnap.Round((x - shift.X) * pixelScale) / pixelScale;
        float snappedY = PixelSnap.Round((y - shift.Y) * pixelScale) / pixelScale;
        return new RectF(snappedX, snappedY, width, height);
    }

    private static RectF Beside(ref Node node, RectF window, RectF anchor, bool rightToLeft)
    {
        float width = node.Measured.X;
        float height = node.Measured.Y;
        if (node.MatchAnchorWidth)
        {
            width = MathF.Max(width, anchor.Width);
        }

        if (node.HasPointer && anchor.Height > TallAnchor)
        {
            // A tooltip on a tall element, a card or a pane: below the pointer, as a browser places a title, rather
            // than under the element's bottom edge far from it.
            float bottom = MathF.Min(anchor.Bottom, node.Pointer.Y + PointerReach);
            anchor = new RectF(anchor.X, anchor.Y, anchor.Width, MathF.Max(0, bottom - anchor.Y));
        }

        width = MathF.Min(width, MathF.Max(0, window.Width - (2 * Gap)));
        bool toTheSide = node.Placement is PopupPlacement.Start or PopupPlacement.End;
        if (!toTheSide)
        {
            return AboveOrBelow(ref node, window, anchor, width, height, rightToLeft);
        }

        return LeftOrRight(ref node, window, anchor, width, height, rightToLeft);
    }

    private static RectF AboveOrBelow(
        ref Node node, RectF window, RectF anchor, float width, float height, bool rightToLeft)
    {
        float gap = node.HasPoint ? 0 : Gap;
        bool prefersBelow = node.Placement is PopupPlacement.Below or PopupPlacement.BelowEnd;
        bool atEnd = node.Placement is PopupPlacement.BelowEnd or PopupPlacement.AboveEnd;
        float y;
        float roomBelow = window.Bottom - Gap - (anchor.Bottom + gap);
        float roomAbove = anchor.Y - gap - (window.Y + Gap);
        if (node.HasPoint && prefersBelow && height > roomBelow && height > roomAbove)
        {
            // Opened at a point, as a context menu, with room for it on neither side: moved up from the point as far
            // as it must to fit, as a desktop's menus are, rather than cut short at the window's bottom.
            height = MathF.Min(height, MathF.Max(0, window.Height - (2 * Gap)));
            y = MathF.Max(window.Y + Gap, window.Bottom - Gap - height);
        }
        else
        {
            bool below = prefersBelow
                ? height <= roomBelow || roomBelow >= roomAbove
                : !(height <= roomAbove || roomAbove >= roomBelow);
            height = MathF.Min(height, MathF.Max(0, below ? roomBelow : roomAbove));
            y = below ? anchor.Bottom + gap : anchor.Y - gap - height;
        }

        // Its start on the anchor's, or its end on the anchor's end; either way kept in the window. A tooltip's start
        // is at the pointer where it rests, as a browser's title and the system's tooltips, so a wide row's isn't far
        // off at the row's start. Right to left, the start is the right edge.
        bool alignsRight = atEnd != rightToLeft;
        float start = alignsRight ? anchor.Right - width : anchor.X;
        if (node.HasPointer)
        {
            start = rightToLeft ? node.Pointer.X - width : node.Pointer.X;
        }

        float x = MathF.Max(window.X + Gap, MathF.Min(start, window.Right - Gap - width));
        return new RectF(x, y, width, height);
    }

    private static RectF LeftOrRight(
        ref Node node, RectF window, RectF anchor, float width, float height, bool rightToLeft)
    {
        float gap = node.HasPoint ? 0 : Gap;
        height = MathF.Min(height, MathF.Max(0, window.Height - (2 * Gap)));
        float y = MathF.Max(window.Y + Gap, MathF.Min(anchor.Y, window.Bottom - Gap - height));
        float roomRight = window.Right - Gap - (anchor.Right + gap);
        float roomLeft = anchor.X - gap - (window.X + Gap);
        bool right = (node.Placement == PopupPlacement.End) != rightToLeft
            ? width <= roomRight || roomRight >= roomLeft
            : !(width <= roomLeft || roomLeft >= roomRight);
        if (width > roomRight && width > roomLeft)
        {
            // Room on neither side, as a submenu of a menu in a narrow window: laid over the anchor against the
            // window's edge on the side with more room, whole, rather than cut to the room on that side.
            float edge = right ? window.Right - Gap - width : window.X + Gap;
            return new RectF(MathF.Max(window.X + Gap, edge), y, width, height);
        }

        width = MathF.Min(width, MathF.Max(0, right ? roomRight : roomLeft));
        float x = right ? anchor.Right + gap : anchor.X - gap - width;
        return new RectF(x, y, width, height);
    }
}
