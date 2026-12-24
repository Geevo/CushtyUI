using System.Numerics;

namespace CushtyUI;

// Where an element goes and how big it is: its size, the room it takes or gives, padding, gaps, alignment, a
// layout of the app's own, and an overlay over what it's in or the whole window.
public readonly partial struct Element<TMsg> where TMsg : struct
{
    /// <summary>
    /// Whether what is in it turns round in a language written right to left, Arabic or Hebrew, as the rest of the
    /// window does: its start on the right, its first child rightmost. <c>Mirror(false)</c> keeps it left to right in
    /// every language, for what is laid out as the world is rather than as text is: a media player's controls, a
    /// map, a clock face, a phone's keypad. Its text still runs the language's way: an address or a code, in a field
    /// too, takes <see cref="TextDirection"/>. <c>Mirror(true)</c> in one of those follows the language again: a panel
    /// of text over a map.
    /// </summary>
    public Element<TMsg> Mirror(bool mirrors)
    {
        Desc.Layout.Flow = mirrors ? Flow.Language : Flow.LeftToRight;
        return this;
    }

    /// <summary>
    /// The element's width. A fixed width below a control's own minimum (a select's or a field's) lowers it, so the
    /// width asked for is the one drawn; a minWidth given with it still holds.
    /// </summary>
    public Element<TMsg> Width(Length width)
    {
        Desc.Layout.Width = width;
        if (width.Kind == SizeKind.Fixed && Desc.Layout.MinWidth > width.Value)
        {
            Desc.Layout.MinWidth = width.Value;
        }

        return this;
    }

    /// <summary>
    /// The element's height. A fixed height below a control's own minimum (a select's 30 px) lowers it, so the
    /// height asked for is the one drawn; a minHeight given with it still holds.
    /// </summary>
    public Element<TMsg> Height(Length height)
    {
        Desc.Layout.Height = height;
        if (height.Kind == SizeKind.Fixed && Desc.Layout.MinHeight > height.Value)
        {
            Desc.Layout.MinHeight = height.Value;
        }

        return this;
    }

    /// <summary>Its width and height.</summary>
    public Element<TMsg> Size(Length width, Length height)
    {
        Desc.Layout.Width = width;
        Desc.Layout.Height = height;
        return this;
    }

    /// <summary>The same width and height, a square.</summary>
    public Element<TMsg> Size(Length side) => Size(side, side);

    /// <summary>
    /// The element's least width. Below the width its content gives it, it also lets the element shrink to it in a
    /// row short of room, as CSS's min-width: 0 does a flex item, without shrink: true.
    /// </summary>
    public Element<TMsg> MinWidth(float width)
    {
        Desc.Layout.MinWidth = width;
        Desc.Layout.MinWidthGiven = true;
        return this;
    }

    /// <summary>The element's least height, which it may shrink to in a column short of room, as MinWidth.</summary>
    public Element<TMsg> MinHeight(float height)
    {
        Desc.Layout.MinHeight = height;
        Desc.Layout.MinHeightGiven = true;
        return this;
    }

    /// <summary>The widest it gets, whatever its content or its room.</summary>
    public Element<TMsg> MaxWidth(float width)
    {
        Desc.Layout.MaxWidth = width;
        return this;
    }

    /// <summary>The highest it gets, whatever its content or its room.</summary>
    public Element<TMsg> MaxHeight(float height)
    {
        Desc.Layout.MaxHeight = height;
        return this;
    }

    /// <summary>
    /// The share of its parent's content width this takes, 0.55 for CSS's width: 55%, whatever is beside it: a bar in
    /// a chart, a panel over part of a page. <see cref="Share"/> splits a line between its children instead.
    /// </summary>
    public Element<TMsg> WidthOfParent(float share)
    {
        Desc.Layout.Width = Length.OfParent(share);
        return this;
    }

    /// <summary>The share of its parent's content height this takes, 0.55 for CSS's height: 55%.</summary>
    public Element<TMsg> HeightOfParent(float share)
    {
        Desc.Layout.Height = Length.OfParent(share);
        return this;
    }

    /// <summary>The most of its parent's content width this takes, 0.55 for CSS's max-width: 55%.</summary>
    public Element<TMsg> MaxWidthOfParent(float share)
    {
        Desc.Layout.MaxWidthOfParent = share;
        return this;
    }

    /// <summary>The most of its parent's content height this takes, 0.55 for CSS's max-height: 55%.</summary>
    public Element<TMsg> MaxHeightOfParent(float share)
    {
        Desc.Layout.MaxHeightOfParent = share;
        return this;
    }

    /// <summary>As wide as what it's in.</summary>
    public Element<TMsg> FillWidth()
    {
        Desc.Layout.Width = Length.Fill();
        return this;
    }

    /// <summary>As high as what it's in.</summary>
    public Element<TMsg> FillHeight()
    {
        Desc.Layout.Height = Length.Fill();
        return this;
    }

    /// <summary>
    /// Takes the room left over in the row or column it's in, by <paramref name="weight"/> when others grow too.
    /// </summary>
    public Element<TMsg> Grow(float weight = 1)
    {
        Desc.Layout.Grow = weight;
        Desc.Layout.GrowFromZero = false;
        return this;
    }

    /// <summary>
    /// Takes a share of its row's (or column's) room by <paramref name="weight"/> alone, whatever its content: three
    /// cards with <c>Share()</c> are a third each, and <c>Share(2)</c> beside <c>Share()</c> two thirds.
    /// <see cref="Grow"/>
    /// and <see cref="FillWidth"/> start from the content's size and share only what is left, so a card with more text
    /// gets more. This is CSS's <c>flex: 1</c>, and what <c>Width(1).Grow()</c> was written for. In a column no taller
    /// than its children need, as columns stacked when narrow by <c>Direction(Axis.Column)</c>, each keeps its own
    /// height, there being no room to share.
    /// </summary>
    public Element<TMsg> Share(float weight = 1)
    {
        Desc.Layout.Grow = weight;
        Desc.Layout.GrowFromZero = true;
        return this;
    }

    /// <summary>
    /// Lets this element give way when its row (or column) is short of room, in proportion to its size and down to its
    /// <see cref="MinWidth"/> (or <see cref="MinHeight"/>), as CSS's flex-shrink. Its <c>Width</c> is
    /// then where it starts: <c>.Width(200).Shrink().MinWidth(120)</c> is 200 where it fits and narrower where it
    /// doesn't. <see cref="KeepSize"/> is the opposite.
    /// </summary>
    public Element<TMsg> Shrink()
    {
        Desc.Layout.Shrink = true;
        Desc.Layout.KeepsSize = false;
        return this;
    }

    /// <summary>
    /// Keeps this element's size when its row (or column) is short of room: what gives way by default (an ellipsised
    /// or wrapping text, a growing child, a scroll area) holds its width or height, and the others give way instead.
    /// <c>Text(name).Ellipsis().KeepSize()</c> is a file name that pushes its row's other cells narrower.
    /// <see cref="Shrink"/> is the opposite.
    /// </summary>
    public Element<TMsg> KeepSize()
    {
        Desc.Layout.Shrink = false;
        Desc.Layout.KeepsSize = true;
        return this;
    }

    /// <summary>
    /// Padding on every side; <c>PadX</c>, <c>PadY</c>, <c>PadTop</c> and the rest then change only their own:
    /// <c>.PadX(12).PadY(8)</c>, <c>.Pad(12).PadTop(16)</c>.
    /// </summary>
    public Element<TMsg> Pad(float all)
    {
        Desc.Layout.Padding = Edges.All(all);
        return this;
    }

    /// <summary>Padding on each side as given, one side alone with <c>new Edges(Top: 8)</c>.</summary>
    public Element<TMsg> Pad(Edges padding)
    {
        Desc.Layout.Padding = padding;
        return this;
    }

    /// <summary>
    /// More padding on top of what it has: a control lines up what the page put in it, as it closes (<c>OnClose</c>).
    /// </summary>
    public Element<TMsg> PadMore(Edges more)
    {
        Edges padding = Desc.Layout.Padding;
        Desc.Layout.Padding = new Edges(
            padding.Start + more.Start,
            padding.Top + more.Top,
            padding.End + more.End,
            padding.Bottom + more.Bottom);
        return this;
    }

    /// <summary>
    /// Room kept round the element in its row or column, on top of the parent's gap: a gap above one child of a column
    /// without a spacer. See <see cref="LayoutStyle.Margin"/>.
    /// </summary>
    public Element<TMsg> Margin(Edges margin)
    {
        Desc.Layout.Margin = margin;
        return this;
    }

    /// <summary>The space between its children.</summary>
    public Element<TMsg> Gap(float gap)
    {
        Desc.Layout.Gap = gap;
        Desc.Layout.RowGap = gap;
        return this;
    }

    /// <summary>
    /// Children that don't fit flow onto more lines: a row's onto rows below, a column's into columns beside, spaced by
    /// <c>Gap(along, between)</c>. Growable children share what is left of their line. It asks for one line's length
    /// and shrinks to fit like wrapping text. Each line takes as many as fit (<see cref="Wrapping.Filled"/>); with
    /// <see cref="Wrapping.Balanced"/> the lines are filled evenly, as CSS's <c>text-wrap: balance</c> does for words:
    /// in as few lines, each as short as it can be, so seven tiles that fit six to a line go four and three, not six
    /// and one alone. Good for tiles and cards; chips and tags read fine filled line by line.
    /// </summary>
    public Element<TMsg> WrapItems(Wrapping wrapping = Wrapping.Filled)
    {
        Desc.Layout.Wrap = true;
        Desc.Layout.Balance = wrapping == Wrapping.Balanced;
        return this;
    }

    /// <summary>
    /// A grid's gaps between columns and between rows; a wrapping row's between items and between lines.
    /// </summary>
    public Element<TMsg> Gap(float column, float row)
    {
        Desc.Layout.Gap = column;
        Desc.Layout.RowGap = row;
        return this;
    }

    /// <summary>A grid's column tracks, left to right.</summary>
    public Element<TMsg> Columns(params ReadOnlySpan<Track> tracks)
    {
        int start = _ui.AppendTracks(tracks);
        GridPart.ColumnStart = start;
        GridPart.ColumnCount = tracks.Length;
        return this;
    }

    /// <summary>A grid of <paramref name="count"/> equal columns (<c>Track.Fr(1)</c> each).</summary>
    public Element<TMsg> Columns(int count)
    {
        count = Math.Max(1, count);
        GridPart.ColumnStart = _ui.TrackCount;
        _ui.AppendTracks(count, Track.Fr(1));
        GridPart.ColumnCount = count;
        return this;
    }

    /// <summary>A grid's row tracks, top to bottom; rows needed past these are <see cref="Track.Auto"/>.</summary>
    public Element<TMsg> Rows(params ReadOnlySpan<Track> tracks)
    {
        int start = _ui.AppendTracks(tracks);
        GridPart.RowStart = start;
        GridPart.RowCount = tracks.Length;
        return this;
    }

    /// <summary>
    /// Puts this child of a grid in a cell (0-based column and row), spanning columns and rows to its right and below.
    /// </summary>
    public Element<TMsg> Cell(int column, int row, int columnSpan = 1, int rowSpan = 1)
    {
        Desc.Layout.Column = (short)Math.Clamp(column + 1, 1, short.MaxValue);
        Desc.Layout.Row = (short)Math.Clamp(row + 1, 1, short.MaxValue);
        return CellSpan(columnSpan, rowSpan);
    }

    /// <summary>Makes this child of a grid span columns and rows, in the next free cells that fit it.</summary>
    public Element<TMsg> CellSpan(int columnSpan, int rowSpan = 1)
    {
        Desc.Layout.ColumnSpan = (short)Math.Clamp(columnSpan, 1, short.MaxValue);
        Desc.Layout.RowSpan = (short)Math.Clamp(rowSpan, 1, short.MaxValue);
        return this;
    }

    /// <summary>Lays its children out in a row or down a column.</summary>
    public Element<TMsg> Direction(Axis axis)
    {
        Desc.Layout.Direction = axis;
        return this;
    }

    /// <summary>Where children sit across the way it lays them out (up and down in a row).</summary>
    public Element<TMsg> AlignItems(Align align)
    {
        Desc.Layout.AlignItems = align;
        return this;
    }

    /// <summary>
    /// Where its children sit along the way it lays them out: at the start, the end, the middle or spread.
    /// </summary>
    public Element<TMsg> Justify(Justify justify)
    {
        Desc.Layout.Justify = justify;
        return this;
    }

    /// <summary>
    /// Places this element across its parent's main axis itself, over the parent's <c>AlignItems</c>: a block
    /// centred in a column, say. Not stretched and sized by its content, it is no wider than the parent.
    /// </summary>
    public Element<TMsg> AlignSelf(Align align)
    {
        Desc.Layout.AlignSelf = align;
        return this;
    }

    /// <summary>
    /// Keeps this element at its content's width in a column that stretches its children, at the column's start, as
    /// a button is made; <c>FillWidth()</c> or <c>SelfStretch()</c> stretches it again.
    /// </summary>
    public Element<TMsg> NaturalWidth()
    {
        Desc.Layout.NaturalWidth = true;
        return this;
    }

    /// <summary>
    /// Centres what's inside, both ways: a container's children, or the text of a <c>Text</c>, as
    /// <c>TextAlign(TextAlign.Center)</c>. The element itself stays where its parent puts it; <c>SelfCenter()</c>
    /// centres that.
    /// </summary>
    public Element<TMsg> Center()
    {
        TextDesc.Text.Align = CushtyUI.Text.TextAlign.Center;
        Desc.Layout.AlignItems = Align.Center;
        Desc.Layout.Justify = CushtyUI.Justify.Center;
        return this;
    }

    /// <summary>Removes the element from flow and places it at (x, y) within the parent's padding box.</summary>
    public Element<TMsg> Absolute(float x, float y)
    {
        Desc.Layout.Absolute = true;
        Desc.Layout.Offset = new Vector2(x, y);
        return this;
    }

    /// <summary>
    /// Removes the element from flow and pins it inside its parent's padding (its content box): <paramref name="x"/>
    /// and <paramref name="y"/> say where along each axis (<c>Start</c>, <c>Center</c> or <c>End</c>), then
    /// <paramref name="dx"/> and <paramref name="dy"/> move it from there, a negative one back into the padding. A
    /// "jump to latest" button over the bottom of a list is <c>Pin(Align.Center, Align.End, 0, -14)</c>. It stays
    /// pinned as the parent changes size.
    /// </summary>
    public Element<TMsg> Pin(Align x, Align y, float dx = 0, float dy = 0)
    {
        ref LayoutStyle layout = ref Desc.Layout;
        layout.Absolute = true;
        layout.PinX = x;
        layout.PinY = y;
        layout.Offset = new Vector2(dx, dy);
        return this;
    }

    /// <summary>Pins the element where <paramref name="pin"/> says.</summary>
    public Element<TMsg> Pin(PinPosition pin) => Pin(pin.X, pin.Y, pin.Dx, pin.Dy);

    /// <summary>
    /// Lays out what the element holds with a layout of the app's own: <paramref name="layout"/> says where each child
    /// goes. Keep one per element.
    /// </summary>
    public Element<TMsg> Layout(LayoutState layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        InputPart.Layout = layout;
        ControlPart.LayoutVersion = layout.Version;
        return this;
    }

    /// <summary>Marks this element as an overlay layered above normal document flow.</summary>
    public Element<TMsg> Overlay(bool overlay = true)
    {
        OverlayPart.Shown = overlay;
        return this;
    }

    /// <summary>
    /// Lays the element over the whole window's content rather than beside what it's in, where its <c>Pin</c> says:
    /// <c>.OverWindow(16).Pin(Align.End, Align.End)</c> is the bottom right corner, 16 px from both edges. It is kept
    /// inside the window, and what's pressed beside it goes to what is under.
    /// </summary>
    public Element<TMsg> OverWindow(float margin = 0)
    {
        ref ElementDesc<TMsg> desc = ref Desc;
        ref OverlayDesc overlay = ref _ui.Overlays.Of(ref desc.Overlay, ref desc.Parts);
        overlay.Shown = true;
        overlay.InWindow = true;
        overlay.WindowMargin = margin;
        return this;
    }
}
