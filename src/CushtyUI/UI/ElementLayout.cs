using System.Numerics;
using CushtyUI.Compositing;
using CushtyUI.Text;

namespace CushtyUI;

/// <summary>What the layout asks of the window and tells it, an element at a time.</summary>
internal interface ILayoutHost
{
    /// <summary>The app's own layout of the element's children, or null.</summary>
    LayoutState? OwnLayoutOf(int node);

    /// <summary>The element is at its <see cref="Node.Rect"/> now.</summary>
    void Placed(int node);

    /// <summary>The element turned round: its start side is on the other side than when it was last drawn.</summary>
    void Turned(int node);

    /// <summary>The element's text is broken into the lines it keeps at its width.</summary>
    void TextPlaced(int node);

    /// <summary>A tab list shows another tab as selected than when it was last laid out.</summary>
    void TabChosen(int tab);
}

/// <summary>
/// Lays the elements out, flexbox's rows and columns with grids, wrapping lines and virtualised lists: each is measured
/// by what's in it, then given its place by what it's in. Only what changed is done again.
/// </summary>
internal sealed class ElementLayout
{
    private const int MaxPasses = 3;

    private readonly Nodes _nodes;
    private readonly Sender _sender;
    private readonly Popups _popups;
    private readonly PopupBounds _popupBounds;
    private readonly ListPlace _listPlace;
    private readonly NodeStore<SentPicture> _pictures;
    private readonly ILayoutHost _host;
    private readonly ChildRoom _room;
    private readonly WrappedLines _lines;
    private readonly PinnedCells _pinned;
    private readonly ScrollExtents _extents;
    private readonly List<int> _inPlace = []; // new texts that left everything where it was
    private bool _again; // what was arranged changed what it measures
    private bool _rightToLeft; // the window's language runs right to left

    public ElementLayout(
        Nodes nodes,
        Sender sender,
        Fields fields,
        Popups popups,
        PopupBounds popupBounds,
        ListPlace listPlace,
        NodeStore<SentPicture> pictures,
        ILayoutHost host)
    {
        _nodes = nodes;
        _sender = sender;
        _popups = popups;
        _popupBounds = popupBounds;
        _listPlace = listPlace;
        _pictures = pictures;
        _host = host;
        _room = new ChildRoom(nodes);
        _lines = new WrappedLines(nodes, _room);
        _pinned = new PinnedCells(nodes, sender);
        _extents = new ScrollExtents(nodes, sender, fields, listPlace, _pinned);
        Grids = new Grids(nodes, _room);
    }

    /// <summary>The grids, which take their tracks from the description.</summary>
    public Grids Grids { get; }

    /// <summary>How many elements the last run measured.</summary>
    public int Measured { get; private set; }

    /// <summary>How many elements the last run arranged.</summary>
    public int Arranged { get; private set; }

    /// <summary>The passes taken again as text broke at another height, since the window opened.</summary>
    public int ExtraPasses { get; private set; }

    /// <summary>
    /// Lays the window out: measures what changed, from the elements in up, and arranges it, from the window down, the
    /// open popups last. Wrapping text is measured at its unwrapped width, then broken at the width it's arranged to:
    /// where that changes its height, it's all done again, at most <see cref="MaxPasses"/> times, as heights only
    /// depend on widths, which a second pass leaves as they are.
    /// </summary>
    public void Run()
    {
        Measured = Arranged = 0;
        if (_rightToLeft != AppLanguage.IsRightToLeft)
        {
            // The language turned the window round: everything is placed again, mirrored or not.
            _rightToLeft = AppLanguage.IsRightToLeft;
            Scrollbars.AtLeft = _rightToLeft;
            for (int index = 0; index < _nodes.HighWater; index++)
            {
                _nodes[index].ArrangeDirty = true;
            }
        }

        for (int pass = 0; pass < MaxPasses; pass++)
        {
            _again = false;
            Vector2 size = Measure(0);
            Arrange(0, new RectF(0, 0, size.X, size.Y));
            foreach (int popup in _popups.Open)
            {
                if (_nodes[popup].Alive)
                {
                    Arrange(popup, _popupBounds.Of(popup, _sender.PixelScale));
                }
            }

            if (!_again)
            {
                break;
            }

            ExtraPasses++;
        }

        foreach (int text in _inPlace)
        {
            // Placed already where something else moved it, or what it's in.
            if (_nodes[text] is { Alive: true, HasRect: true, ArrangeDirty: true })
            {
                Arranged++;
                _nodes[text].ArrangeDirty = false;
                _host.TextPlaced(text);
            }
        }

        _inPlace.Clear();
    }

    /// <summary>
    /// Whether a text just laid out anew takes the room the one before it took, so nothing round it moves and only its
    /// own glyphs are placed again: a number in a column of its own width, a clock. What it's in goes by its measured
    /// size and, where rows line up by their first lines, by its <paramref name="firstLine"/> as it was. Wrapping text
    /// is broken at the width it's arranged to, so it's arranged.
    /// </summary>
    public bool KeepsPlace(int index, in TextLine firstLine)
    {
        ref Node node = ref _nodes[index];
        if (node.MeasureDirty || node.IsNew || !node.HasRect || node.FirstChild >= 0 || node.Field != null
            || node.TextLayout is not { LineCount: > 0, Style.Wrap: false } text)
        {
            return false;
        }

        Vector2 size = node.Measured;
        node.MeasureDirty = true;
        TextLine line = text.Lines[0];
        bool keeps = Measure(index) == size
            && (line.Top, line.Height, line.Baseline) == (firstLine.Top, firstLine.Height, firstLine.Baseline);
        if (keeps)
        {
            node.ArrangeDirty = true;
            _inPlace.Add(index);
        }

        return keeps;
    }

    private Vector2 Measure(int index)
    {
        ref Node node = ref _nodes[index];
        if (!node.MeasureDirty)
        {
            return node.Measured;
        }

        Measured++;

        ref LayoutStyle layout = ref node.Layout;
        bool row = layout.Direction == Axis.Row;
        float main = 0, cross = 0;
        int flow = 0;
        for (int child = node.FirstChild; child >= 0; child = _nodes[child].NextSibling)
        {
            Vector2 measured = Measure(child);
            if (_nodes[child].Layout.Absolute || _nodes[child].IsSpan)
            {
                continue;
            }

            Edges margin = _nodes[child].Layout.Margin;
            main += row ? measured.X + margin.Horizontal : measured.Y + margin.Vertical;
            cross = MathF.Max(cross, row ? measured.Y + margin.Vertical : measured.X + margin.Horizontal);
            flow++;
        }

        if (flow > 1)
        {
            main += layout.Gap * (flow - 1);
        }

        // A wrapping container asks for one line's length, and is as deep as its lines were at the length it was
        // last arranged to (Arrange lays out again if that changes).
        if (layout.Wrap && !layout.Grid && flow > 0)
        {
            if (node.WrapKnown)
            {
                cross = _lines.DepthAt(index, row, node.WrapAt);
            }

            node.WrapCross = cross;
        }

        float contentW = row ? main : cross;
        float contentH = row ? cross : main;
        if (layout.Grid)
        {
            Vector2 tracks = Grids.Measure(index);
            contentW = tracks.X;
            contentH = tracks.Y;
        }

        if (node.HasText && _nodes[index].TextLayout is { } text)
        {
            // Round up so the arranged box never truncates the line it was measured for.
            // Wrapping text asks for its unwrapped width; Arrange re-breaks it at whatever it gets.
            contentW = MathF.Max(contentW, _sender.RoundUp(text.MaxContentWidth));
            contentH = MathF.Max(contentH, text.Height);
        }
        // Content along a scroll axis scrolls instead of sizing the container, unless the container has a max
        // size there: then it fits its content up to that size and scrolls beyond it (a select's list). A dialog or
        // a popup fits its content too: placing it in the window bounds it. So does a scroller that shrinks, as CSS's
        // flex: its content's size until its parent's line runs out of room, then less, and across the line its
        // content's size too, which a line of a fixed size bounds by stretching it (a list beside a label in a row).
        // And one placed out of the flow, a panel over a canvas, which AbsoluteRect bounds by its parent.
        bool shrinks = layout.Shrink && node.Parent >= 0;

        // A max, in pixels or as a share of the parent, bounds a scroller, which is then its content's size up to it.
        if ((layout.Scroll & ScrollMode.Horizontal) != 0
            && layout.MaxWidth <= 0
            && layout.MaxWidthOfParent <= 0
            && !layout.Absolute
            && !(shrinks && !GrowsAlong(ref node, row: true)))
        {
            contentW = 0;
        }

        // A multi-line field scrolls its own text, but grows with it until something bounds its height.
        if ((layout.Scroll & ScrollMode.Vertical) != 0
            && layout.MaxHeight <= 0
            && layout.MaxHeightOfParent <= 0
            && !layout.Absolute
            && !node.Overlay
            && !(shrinks && !GrowsAlong(ref node, row: false))
            && !FillsSizedDialog(ref node)
            && node.Field == null)
        {
            contentH = 0;
        }

        float width = layout.Width.Kind == SizeKind.Fixed ? layout.Width.Value : contentW + layout.Padding.Horizontal;
        float height = layout.Height.Kind == SizeKind.Fixed ? layout.Height.Value : contentH + layout.Padding.Vertical;
        if (node.HasPicture && _pictures[index].Size.X > 0)
        {
            ref readonly SentPicture picture = ref _pictures[index];
            (width, height) = LayoutRules.PictureSize(in layout, picture.Size, width, height, picture.AspectAt);
        }

        node.Measured = new Vector2(
            LayoutRules.Clamp(width, layout.MinWidth, layout.MaxWidth),
            LayoutRules.Clamp(height, layout.MinHeight, layout.MaxHeight));
        node.MeasureDirty = false;
        return node.Measured;
    }

    // Whether an element grows on this axis: only along the line it's in, so a list growing across a row still has its
    // rows' height.
    private bool GrowsAlong(ref Node node, bool row)
    {
        ref LayoutStyle parent = ref _nodes[node.Parent].Layout;
        return node.Layout.Grow > 0 && (parent.Grid || parent.Direction == Axis.Row == row);
    }

    // A growing list in a dialog that is as tall as its content: it has its rows' height, and gives way where the
    // window is too short for them. In one given a height it fills what is left, as in any column.
    private bool FillsSizedDialog(ref Node node)
    {
        if (node.Layout.Grow <= 0 || node.Parent < 0)
        {
            return false;
        }

        ref Node parent = ref _nodes[node.Parent];
        return parent.Overlay
            && !parent.FillsWindow
            && parent.Layout.Direction == Axis.Column
            && parent.Layout.Height.Kind == SizeKind.Auto
            && parent.Layout.MinHeight <= 0;
    }

    /// <summary>
    /// How big the window's content is, laid out last at the window's size: its children side by side or one under
    /// the other as the window lays them, with its padding, whatever size the window itself is. What scrolls counts
    /// for nothing along its scroll axis.
    /// </summary>
    public Vector2 ContentSize()
    {
        ref Node root = ref _nodes[0];
        ref LayoutStyle layout = ref root.Layout;
        bool row = layout.Direction == Axis.Row;
        float main = 0, cross = 0;
        int flow = 0;
        for (int child = root.FirstChild; child >= 0; child = _nodes[child].NextSibling)
        {
            ref Node node = ref _nodes[child];
            if (node.Layout.Absolute || node.IsSpan)
            {
                continue;
            }

            // Measured after its text wrapped at the width it was arranged to, not grown to the window's.
            Vector2 size = node.Measured;
            Edges margin = node.Layout.Margin;
            main += row ? size.X + margin.Horizontal : size.Y + margin.Vertical;
            cross = MathF.Max(cross, row ? size.Y + margin.Vertical : size.X + margin.Horizontal);
            flow++;
        }

        if (flow > 1)
        {
            main += layout.Gap * (flow - 1);
        }

        float width = (row ? main : cross) + layout.Padding.Horizontal;
        float height = (row ? cross : main) + layout.Padding.Vertical;
        return new Vector2(width, height);
    }

    /// <summary>What a multi-line field has to scroll may have changed with its text, with no layout since.</summary>
    public void ScrollChanged(int field) => _extents.Sync(field);

    private void Arrange(int index, RectF rect)
    {
        ref Node node = ref _nodes[index];
        // Right to left, a child is placed as left to right then mirrored in its parent: one subtraction, and a
        // mirrored parent's start padding, margins and Justify.Start come out on the right. A popup is placed against
        // its anchor, a span shares its paragraph's box and a tab's line follows its tab, which are placed already.
        int parent = node.Parent;
        bool parentMirrors = parent >= 0 && _nodes[parent].Mirrors;
        if (parentMirrors && !node.Overlay && !node.IsSpan && !node.TabIndicator)
        {
            RectF room = _nodes[parent].Rect;
            float width = GoesSideways(ref _nodes[parent]) ? _nodes[parent].TurnsWithin : room.Width;
            rect = new RectF((2 * room.X) + width - rect.X - rect.Width, rect.Y, rect.Width, rect.Height);
        }

        node.RightToLeft = node.Layout.Flow switch
        {
            Flow.LeftToRight => false,
            Flow.RightToLeft => true,
            Flow.Language => _rightToLeft,
            _ => parent < 0 ? _rightToLeft : _nodes[parent].RightToLeft,
        };

        bool mirrors = node.RightToLeft && TurnsRound(index);
        if (mirrors != node.Mirrors)
        {
            node.Mirrors = mirrors;
            node.ArrangeDirty = true;
            _host.Turned(index);
        }

        if (!node.ArrangeDirty && node.HasRect && node.Rect == rect)
        {
            return;
        }

        Arranged++;
        node.Rect = rect;
        node.HasRect = true;
        node.ArrangeDirty = false;
        _host.Placed(index);
        if (node.HasPicture && _pictures[index].Size.X > 0 && rect.Width != _pictures[index].AspectAt)
        {
            FollowAspect(index);
        }

        if (node.HasText && !RewrapText(index))
        {
            _host.TextPlaced(index);
        }

        ArrangeChildren(index, rect);
    }

    private static bool ScrollsSideways(ref Node node) => (node.Layout.Scroll & ScrollMode.Horizontal) != 0;

    // Scrolls sideways, or goes along with what does, as a table's titles: its content may be wider than it is.
    private static bool GoesSideways(ref Node node) => ScrollsSideways(ref node) || node.Layout.FollowsSideways;

    // Whether what's in it turns round in a window right to left. A box that scrolls sideways keeps its content where
    // it is: its extent is measured to the right. A strip of tabs and a list's rows (a wide table's) turn round within
    // their content's width, and it opens at their start, the right; the titles over a list go as it does.
    private bool TurnsRound(int index)
    {
        ref Node node = ref _nodes[index];
        if (ScrollsSideways(ref node))
        {
            return node.Virtual || node.Roving == Roving.Tabs;
        }

        int beside = SidewaysBeside(ref node);
        return beside < 0 || TurnsRound(beside);
    }

    // The scroller an element that follows one goes sideways with; -1 where none does, as beside the rows of a table
    // that fits its columns to its width: its content is then no wider than it is.
    private int SidewaysBeside(ref Node node)
    {
        if (!node.Layout.FollowsSideways || node.Parent < 0)
        {
            return -1;
        }

        int beside = _nodes[node.Parent].FirstChild;
        while (beside >= 0 && !ScrollsSideways(ref _nodes[beside]))
        {
            beside = _nodes[beside].NextSibling;
        }

        return beside;
    }

    // How wide an element's children are together, along it or across it, with its padding, and it at the least.
    private float WidthOfContent(int index, RectF rect, float alongRow)
    {
        ref LayoutStyle layout = ref _nodes[index].Layout;
        float width = alongRow;
        if (layout.Direction == Axis.Column)
        {
            width = 0;
            for (int child = _nodes[index].FirstChild; child >= 0; child = _nodes[child].NextSibling)
            {
                if (!_nodes[child].Layout.Absolute)
                {
                    width = MathF.Max(width, _nodes[child].Measured.X + _nodes[child].Layout.Margin.Horizontal);
                }
            }
        }

        return MathF.Max(rect.Width, width + layout.Padding.Horizontal);
    }

    private void ArrangeChildren(int index, RectF rect)
    {
        ref Node node = ref _nodes[index];
        ref LayoutStyle layout = ref node.Layout;
        node.TurnsWithin = rect.Width;
        var inner = new RectF(rect.X + layout.Padding.Start, rect.Y + layout.Padding.Top,
            MathF.Max(0, rect.Width - layout.Padding.Horizontal), MathF.Max(0, rect.Height - layout.Padding.Vertical));
        if (node.Virtual)
        {
            ArrangeRows(index, inner);
        }
        else if (node.HasInput && _host.OwnLayoutOf(index) is { } own)
        {
            ArrangeOwn(index, inner, layout.Direction, own);
        }
        else if (layout.Grid)
        {
            ArrangeGrid(index, rect, inner);
        }
        else if (layout.Wrap)
        {
            ArrangeWrapped(index, rect, inner, layout.Direction == Axis.Row);
            int tab = node.Roving is Roving.Tabs or Roving.Segments ? PlaceTabIndicator(index, inner) : -1;
            _extents.Sync(index);
            if (tab >= 0)
            {
                _host.TabChosen(tab);
            }
        }
        else
        {
            ArrangeLine(index, rect, inner);
        }
    }

    // A picture's height follows the width it was given: it's measured again at it.
    private void FollowAspect(int index)
    {
        ref Node node = ref _nodes[index];
        if (node.Layout.Height.Kind != SizeKind.Auto || node.Layout.Width.Kind == SizeKind.Fixed)
        {
            return;
        }

        ref SentPicture picture = ref _pictures.Of(index);
        picture.AspectAt = node.Rect.Width;
        float natural = picture.Size.Y / picture.Size.X;
        float height = ((node.Rect.Width - node.Layout.Padding.Horizontal) * natural) + node.Layout.Padding.Vertical;
        if (MathF.Abs(height - node.Rect.Height) > 0.25f)
        {
            _nodes.MarkDirty(index);
            _again = true;
        }
    }

    // Children one after another, along a row or down a column: they share what's over by their growth, or give way
    // where there's too little room.
    private void ArrangeLine(int index, RectF rect, RectF inner)
    {
        ref Node node = ref _nodes[index];
        ref LayoutStyle layout = ref node.Layout;
        bool row = layout.Direction == Axis.Row;
        float innerMain = row ? inner.Width : inner.Height;
        bool byContent = !row && HasNoRoomToShare(index, innerMain);
        bool dialogScrolls = !row && node.Overlay && (layout.Scroll & ScrollMode.Vertical) != 0;
        float baseTotal = 0, growTotal = 0, shrinkTotal = 0, spareTotal = 0;
        int flow = 0;
        for (int childIndex = node.FirstChild; childIndex >= 0; childIndex = _nodes[childIndex].NextSibling)
        {
            ref Node child = ref _nodes[childIndex];
            if (child.Layout.Absolute || child.IsSpan)
            {
                continue;
            }

            if (dialogScrolls)
            {
                spareTotal += _room.SpareInDialog(childIndex, byContent);
            }

            float basis = _room.Basis(childIndex, row, byContent);
            Edges margin = child.Layout.Margin;
            baseTotal += basis + (row ? margin.Horizontal : margin.Vertical);
            float weight = LayoutRules.GrowWeight(ref child.Layout, row);
            growTotal += weight;
            if (_room.Shrinks(childIndex, weight, row))
            {
                shrinkTotal += basis;
            }

            flow++;
        }

        if (flow > 1)
        {
            baseTotal += layout.Gap * (flow - 1);
        }

        if (node.Mirrors && (ScrollsSideways(ref node) || SidewaysBeside(ref node) >= 0))
        {
            node.TurnsWithin = WidthOfContent(index, rect, baseTotal);
        }

        float free = innerMain - baseTotal;
        // Overflow along a scrolling axis scrolls; otherwise growable children give the space back.
        bool scrollsMain = (layout.Scroll & (row ? ScrollMode.Horizontal : ScrollMode.Vertical)) != 0;
        float shrink = !scrollsMain && free < 0 && shrinkTotal > 0
            ? _room.ShrinkFactor(index, row, -free, shrinkTotal, byContent)
            : 0;

        // A dialog's lists give way before the dialog scrolls, so its title and its buttons stay in view.
        float spareUsed = spareTotal > 0 && free < 0 ? MathF.Min(1, -free / spareTotal) : 0;

        // A growing child that reaches its max size keeps it, and the others share what it couldn't take, as in CSS.
        bool capping = growTotal > 0 && free > 0;
        if (capping)
        {
            free = _room.Cap(index, row, free, ref growTotal, byContent);
        }

        (float lead, float between) = growTotal <= 0 && free > 0
            ? LayoutRules.Spread(layout.Justify, free, flow, layout.Gap)
            : (0, layout.Gap);
        float pos = (row ? inner.X : inner.Y) + lead;
        for (int childIndex = node.FirstChild; childIndex >= 0; childIndex = _nodes[childIndex].NextSibling)
        {
            ref Node child = ref _nodes[childIndex];
            ref LayoutStyle childLayout = ref child.Layout;
            if (child.Overlay || child.TabIndicator)
            {
                continue; // popups: Run; a tab underline: below
            }

            if (child.IsSpan)
            {
                // a span shares its paragraph's bounds; its glyphs and pieces came with the paragraph's
                Arrange(childIndex, rect);
                continue;
            }

            if (childLayout.Absolute)
            {
                Arrange(childIndex, LayoutRules.AbsoluteRect(ref child, inner));
                continue;
            }

            Edges margin = childLayout.Margin;
            pos += row ? margin.Start : margin.Top;
            float size = _room.Basis(childIndex, row, byContent);
            bool capped = capping && child.GrowCapped;
            float grow = capped ? 0 : LayoutRules.GrowWeight(ref childLayout, row);
            if (capped)
            {
                size = child.CappedAt;
            }
            else if (grow > 0 && free > 0)
            {
                size += free * grow / growTotal;
            }
            else if (shrink > 0 && _room.Shrinks(childIndex, grow, row))
            {
                size -= size * shrink;
            }
            else if (spareUsed > 0)
            {
                size -= _room.SpareInDialog(childIndex, byContent) * spareUsed;
            }

            size = row
                ? LayoutRules.Clamp(size, childLayout.MinWidth, _room.MaxAlong(childIndex, width: true))
                : LayoutRules.Clamp(size, childLayout.MinHeight, _room.MaxAlong(childIndex, width: false));
            (float offset, float across) = Across(childIndex, in layout, row, row ? inner.Height : inner.Width);
            Arrange(childIndex, row
                ? new RectF(pos, inner.Y + offset, size, across)
                : new RectF(inner.X + offset, pos, across, size));
            pos += size + (row ? margin.End : margin.Bottom) + between;
        }

        int tab = node.Roving is Roving.Tabs or Roving.Segments ? PlaceTabIndicator(index, inner) : -1;
        _extents.Sync(index);
        if (layout.PinsCells || node.PinnedCells)
        {
            _pinned.PinRow(index);
        }

        if (tab >= 0)
        {
            _host.TabChosen(tab);
        }
    }

    // A column no taller than what its children need (one sized to them, as a page stacked when narrow) has no room to
    // share, so Share() there gives each child its own height rather than equal ones, which left the short one empty
    // below its content and the tall one cut short. A row still shares its width, wrapping its text.
    private bool HasNoRoomToShare(int column, float height)
    {
        float need = 0;
        int count = 0;
        for (int childIndex = _nodes[column].FirstChild; childIndex >= 0; childIndex = _nodes[childIndex].NextSibling)
        {
            ref Node child = ref _nodes[childIndex];
            if (child.Layout.Absolute || child.IsSpan || child.Overlay || child.TabIndicator)
            {
                continue;
            }

            need += child.Measured.Y + child.Layout.Margin.Vertical;
            count++;
        }

        if (count > 1)
        {
            need += _nodes[column].Layout.Gap * (count - 1);
        }

        return height <= need + 0.5f;
    }

    // A child's place and size across its line, which is innerCross deep.
    private (float Offset, float Size) Across(int childIndex, in LayoutStyle layout, bool row, float innerCross)
    {
        ref Node child = ref _nodes[childIndex];
        ref LayoutStyle childLayout = ref child.Layout;
        Edges margin = childLayout.Margin;
        Length length = row ? childLayout.Height : childLayout.Width;
        Align align = LayoutRules.CrossAlign(childLayout, layout.AlignItems, row);
        bool stretch = length.Kind == SizeKind.Fill || (length.Kind == SizeKind.Auto && align == Align.Stretch);
        bool scrolls = (layout.Scroll & (row ? ScrollMode.Vertical : ScrollMode.Horizontal)) != 0;
        // The child's line across is the parent's less its margins there.
        float line = MathF.Max(0, innerCross - (row ? margin.Vertical : margin.Horizontal));
        float measured = row ? child.Measured.Y : child.Measured.X;
        // A share is of the parent's whole content box, margins and all, as in CSS.
        float room = length.Kind == SizeKind.OfParent ? innerCross : line;
        float size = LayoutRules.SizeIn(length, room, measured, stretch);
        if (stretch && scrolls && length.Kind == SizeKind.Auto)
        {
            // In a box that scrolls across, a child stretched by default is at least as wide as its content (a code
            // block's long line), so the box scrolls to the end of it rather than cutting it off.
            size = MathF.Max(size, measured);
        }
        else if (!stretch && !scrolls)
        {
            // Wrapping text not stretched across a column fits the column instead of overflowing it, as does a child
            // placing itself (AlignSelf) with its size from its content.
            bool placesItself = childLayout.AlignSelf.HasValue || align != layout.AlignItems;
            bool fits = _room.WrapsAlong(childIndex, !row) || (placesItself && length.Kind == SizeKind.Auto);
            size = fits ? MathF.Min(size, line) : size;
        }

        size = row
            ? LayoutRules.Clamp(size, childLayout.MinHeight, _room.MaxAlong(childIndex, width: false))
            : LayoutRules.Clamp(size, childLayout.MinWidth, _room.MaxAlong(childIndex, width: true));
        float offset = align switch
        {
            Align.Center => (line - size) * 0.5f,
            Align.End => line - size,
            Align.FirstLine or Align.Baseline when row =>
                FirstLines(child.Parent, align) - margin.Top - FirstLine(childIndex, size, align),
            _ => 0,
        };
        return ((row ? margin.Top : margin.Start) + offset, size);
    }

    // Where a row's first lines meet, down from its content's top: the lowest middle, or baseline, of its children's
    // first lines, so none is placed above the top.
    private float FirstLines(int parent, Align align)
    {
        float lowest = 0;
        for (int index = _nodes[parent].FirstChild; index >= 0; index = _nodes[index].NextSibling)
        {
            ref Node child = ref _nodes[index];
            if (child.Layout.Absolute || child.IsSpan || child.Overlay || child.TabIndicator)
            {
                continue;
            }

            lowest = MathF.Max(lowest, child.Layout.Margin.Top + FirstLine(index, child.Measured.Y, align));
        }

        return lowest;
    }

    // How far down a child the middle, or the baseline, of its first line is: a text's own first line under its
    // padding, a column's first child's under the column's padding (when the column starts at its top), else the
    // middle of it, or its bottom.
    private float FirstLine(int index, float height, Align align)
    {
        ref Node node = ref _nodes[index];
        ref LayoutStyle layout = ref node.Layout;
        if (node.TextLayout is { LineCount: > 0 } text)
        {
            TextLine first = text.Lines[0];
            float down = align == Align.Baseline ? first.Baseline : first.Top + (first.Height * 0.5f);
            return layout.Padding.Top + down;
        }

        bool startsAtTop = layout.Direction == Axis.Column && layout.Justify == Justify.Start && !layout.Grid;
        int child = node.FirstChild;
        while (child >= 0 && (_nodes[child].Layout.Absolute || _nodes[child].Overlay || _nodes[child].TabIndicator))
        {
            child = _nodes[child].NextSibling;
        }

        if (!startsAtTop || child < 0 || _nodes[child].IsSpan)
        {
            return align == Align.Baseline ? height : height * 0.5f;
        }

        float top = layout.Padding.Top + _nodes[child].Layout.Margin.Top;
        return top + FirstLine(child, _nodes[child].Measured.Y, align);
    }

    // A tab list's underline goes under its selected tab (zero width with none), along the list's bottom or, where the
    // tabs wrap, its line's; a segmented control's pill goes behind its selected segment. Animate() slides it there.
    // Returns the selected tab when it changed, to bring it into view.
    private int PlaceTabIndicator(int node, RectF inner)
    {
        int indicator = -1, selected = -1;
        for (int child = _nodes[node].FirstChild; child >= 0; child = _nodes[child].NextSibling)
        {
            if (_nodes[child].TabIndicator)
            {
                indicator = child;
            }
            else if (_nodes[child].Checked && selected < 0)
            {
                selected = child;
            }
        }

        if (indicator < 0)
        {
            return -1;
        }

        ref Node line = ref _nodes[indicator];
        float height = line.Measured.Y;
        // With no tab selected the line stays where it was, collapsed to nothing.
        float lineX = line.HasRect ? line.Rect.X : inner.X;
        RectF rect;
        if (_nodes[node].Roving == Roving.Segments || _nodes[node].Droplet)
        {
            rect = selected >= 0
                ? _nodes[selected].Rect
                : new RectF(lineX, inner.Y, 0, inner.Height);
        }
        else if (selected >= 0)
        {
            RectF chosen = _nodes[selected].Rect;
            float bottom = _nodes[node].Layout.Wrap ? chosen.Bottom : inner.Bottom;
            rect = new RectF(chosen.X, bottom - height, chosen.Width, height);
        }
        else
        {
            rect = new RectF(lineX, inner.Bottom - height, 0, height);
        }

        int changed = selected >= 0 && line.OptionIndex != selected + 1 ? selected : -1;
        Arrange(indicator, rect);
        line.OptionIndex = selected + 1; // remembered: the tab it was last placed under
        return changed;
    }

    // Children in lines no longer than the inner length, each line as deep as its deepest child; growable children
    // share what is left of their line. Lays out again if the lines' depth isn't what was measured.
    private void ArrangeWrapped(int node, RectF rect, RectF inner, bool row)
    {
        ref LayoutStyle layout = ref _nodes[node].Layout;
        // Narrower than its padding, the line has no length: each child on a line of its own, as at 0.
        float limit = MathF.Max(0, row ? inner.Width : inner.Height);
        if (!_nodes[node].WrapKnown || _nodes[node].WrapAt != limit)
        {
            _nodes[node].WrapKnown = true;
            _nodes[node].WrapAt = limit;
            if (_lines.DepthAt(node, row, limit) != _nodes[node].WrapCross)
            {
                _nodes.MarkDirty(node);
                _again = true;
            }
        }

        for (int childIndex = _nodes[node].FirstChild; childIndex >= 0; childIndex = _nodes[childIndex].NextSibling)
        {
            ref Node child = ref _nodes[childIndex];
            if (child.IsSpan)
            {
                Arrange(childIndex, rect);
            }
            else if (child.Layout.Absolute && !child.Overlay)
            {
                Arrange(childIndex, LayoutRules.AbsoluteRect(ref child, inner));
            }
        }

        float crossPos = row ? inner.Y : inner.X;
        float breakAt = _lines.BalancedLimit(node, row, limit); // growable children still share up to the whole line
        for (int first = _nodes[node].FirstChild; first >= 0;)
        {
            int next = _lines.EndOf(
                first, row, breakAt, layout.Gap, out float length, out float depth, out float growTotal);
            if (next == first)
            {
                break;
            }

            float free = limit - length;
            // What the line leaves goes before, between or around its children by the justify, as in CSS.
            float used = 0;
            int flow = 0;
            for (int childIndex = first; childIndex != next; childIndex = _nodes[childIndex].NextSibling)
            {
                if (_lines.Holds(childIndex))
                {
                    used += _lines.LengthOf(childIndex, row, free, growTotal, limit) + (flow > 0 ? layout.Gap : 0);
                    flow++;
                }
            }

            float left = limit - used;
            (float lead, float between) = growTotal <= 0 && left > 0
                ? LayoutRules.Spread(layout.Justify, left, flow, layout.Gap)
                : (0, layout.Gap);

            float pos = (row ? inner.X : inner.Y) + lead;
            for (int childIndex = first; childIndex != next; childIndex = _nodes[childIndex].NextSibling)
            {
                if (!_lines.Holds(childIndex))
                {
                    continue;
                }

                ref LayoutStyle childLayout = ref _nodes[childIndex].Layout;
                float size = _lines.LengthOf(childIndex, row, free, growTotal, limit);
                Length crossLength = row ? childLayout.Height : childLayout.Width;
                Align align = LayoutRules.CrossAlign(childLayout, layout.AlignItems, row);
                bool stretch = crossLength.Kind == SizeKind.Fill
                    || (crossLength.Kind == SizeKind.Auto && align == Align.Stretch);
                // A stretched child still keeps its own least and most size across, as in CSS.
                float crossSize;
                if (crossLength.Kind == SizeKind.OfParent)
                {
                    crossSize = crossLength.Value * (row ? inner.Height : inner.Width);
                }
                else if (!stretch)
                {
                    crossSize = _lines.CrossOf(childIndex, row);
                }
                else if (row)
                {
                    float most = _room.MaxAlong(childIndex, width: false);
                    crossSize = LayoutRules.Clamp(depth, childLayout.MinHeight, most);
                }
                else
                {
                    float most = _room.MaxAlong(childIndex, width: true);
                    crossSize = LayoutRules.Clamp(depth, childLayout.MinWidth, most);
                }

                float crossOffset = align switch
                {
                    Align.Center => (depth - crossSize) * 0.5f,
                    Align.End => depth - crossSize,
                    _ => 0,
                };
                Arrange(childIndex, row
                    ? new RectF(pos, crossPos + crossOffset, size, crossSize)
                    : new RectF(crossPos + crossOffset, pos, crossSize, size));
                pos += size + between;
            }

            crossPos += depth + layout.RowGap;
            first = next;
        }
    }

    private void ArrangeGrid(int index, RectF rect, RectF inner)
    {
        Grids.Place(index, inner);
        for (int childIndex = _nodes[index].FirstChild; childIndex >= 0; childIndex = _nodes[childIndex].NextSibling)
        {
            ref Node child = ref _nodes[childIndex];
            if (child.Overlay)
            {
                continue; // placed against its anchor, in Run
            }

            if (child.IsSpan)
            {
                Arrange(childIndex, rect);
            }
            else if (child.Layout.Absolute)
            {
                Arrange(childIndex, LayoutRules.AbsoluteRect(ref child, inner));
            }
            else
            {
                Arrange(childIndex, Grids.CellOf(index, childIndex));
            }
        }

        _extents.Sync(index);
    }

    private void ArrangeOwn(int node, RectF inner, Axis direction, LayoutState state)
    {
        state.Begin(new Vector2(inner.Width, inner.Height), direction);
        for (int child = _nodes[node].FirstChild; child >= 0; child = _nodes[child].NextSibling)
        {
            ref Node own = ref _nodes[child];
            if (own.Layout.Absolute && !own.Overlay)
            {
                Arrange(child, LayoutRules.AbsoluteRect(ref own, inner));
            }
            else if (!own.Overlay)
            {
                state.Add(own.Measured);
            }
        }

        state.Run();
        int place = 0;
        for (int child = _nodes[node].FirstChild; child >= 0; child = _nodes[child].NextSibling)
        {
            if (_nodes[child].Overlay || _nodes[child].Layout.Absolute)
            {
                continue;
            }

            RectF rect = state.RectOf(place++);
            Arrange(child, new RectF(inner.X + rect.X, inner.Y + rect.Y, rect.Width, rect.Height));
        }
    }

    // How wide a list's row is, and where it goes across the list when that's narrower.
    private static float WidthOfRow(ref Node list, ref Node row, RectF inner, out Align align)
    {
        ref LayoutStyle layout = ref row.Layout;
        align = LayoutRules.CrossAlign(layout, list.Layout.AlignItems, row: false);
        bool stretch = layout.Width.Kind == SizeKind.Fill
            || (layout.Width.Kind == SizeKind.Auto && align == Align.Stretch);
        float width = LayoutRules.SizeIn(layout.Width, inner.Width, row.Measured.X, stretch);
        return LayoutRules.Clamp(width, layout.MinWidth, layout.MaxWidth);
    }

    /// <summary>Rows of a virtual list sit at their index's slot; each is one row tall and fills the width.</summary>
    private void ArrangeRows(int list, RectF inner)
    {
        if (_nodes[list].VRows != null)
        {
            _listPlace.Rebase(list);
        }

        ref Node node = ref _nodes[list];
        float stride = node.VRowHeight + node.Layout.Gap;
        int index = node.VFirst;
        if (node.Mirrors && ScrollsSideways(ref node))
        {
            for (int row = node.FirstChild; row >= 0; row = _nodes[row].NextSibling)
            {
                if (!_nodes[row].Overlay && !_nodes[row].Layout.Absolute)
                {
                    float wide = WidthOfRow(ref node, ref _nodes[row], inner, out _) + node.Layout.Padding.Horizontal;
                    node.TurnsWithin = MathF.Max(node.TurnsWithin, wide);
                }
            }
        }

        for (int childIndex = node.FirstChild; childIndex >= 0; childIndex = _nodes[childIndex].NextSibling)
        {
            ref Node child = ref _nodes[childIndex];
            ref LayoutStyle childLayout = ref child.Layout;
            if (child.Overlay)
            {
                continue; // placed against its anchor, in Run
            }

            if (childLayout.Absolute)
            {
                Arrange(childIndex, LayoutRules.AbsoluteRect(ref child, inner));
                continue;
            }

            float width = WidthOfRow(ref node, ref child, inner, out Align align);
            // A row narrower than the list sits where the list's ItemsCenter or ItemsEnd, or its own SelfCenter, puts
            // it, as a column's child does.
            float x = align switch
            {
                Align.Center => inner.X + ((inner.Width - width) / 2),
                Align.End => inner.X + inner.Width - width,
                _ => inner.X,
            };
            // A row of its own height is as tall as it measures; the rows after it follow from there.
            node.VRows?.Measure(index, child.Measured.Y);
            float y = inner.Y + RowPlaces.TopOf(ref node, index);
            Arrange(childIndex, new RectF(x, y, width, RowPlaces.SlotOf(ref node, index)));
            index++;
        }

        _extents.SendExtent(list);
        if (node.VRows != null)
        {
            _listPlace.Hold(list);
        }
    }

    /// <summary>
    /// Re-breaks wrapping text at the arranged content width. Returns true if its height changed,
    /// in which case the ancestors are re-measured in another pass and the glyphs are sent then.
    /// </summary>
    private bool RewrapText(int index)
    {
        ref Node node = ref _nodes[index];
        TextLayout? layout = _nodes[index].TextLayout;
        if (layout == null || !layout.Style.Wrap)
        {
            return false;
        }

        float height = layout.Height;
        if (!layout.Rebreak(MathF.Max(0, node.Rect.Width - node.Layout.Padding.Horizontal)))
        {
            return false;
        }

        node.TextVersion++;
        if (layout.Height == height)
        {
            return false;
        }

        _nodes.MarkDirty(index);
        _again = true;
        return true;
    }
}
