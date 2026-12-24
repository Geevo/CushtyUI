using System.Numerics;

namespace CushtyUI;

/// <summary>Main axis of a container.</summary>
public enum Axis : byte
{
    /// <summary>Down the page.</summary>
    Column,
    /// <summary>Across the page, from its start.</summary>
    Row,
}

/// <summary>
/// Cross-axis placement of children. <see cref="Stretch"/> (default) fills the cross axis for auto-sized children.
/// <see cref="FirstLine"/>, in a row, centres each child's first line on one line across the row: a mark beside a
/// label that wraps stays beside its first line. <see cref="Baseline"/> stands the first lines on one baseline, as
/// CSS's <c>align-items: baseline</c>: a big number and the small unit after it. A text's first line is its own; a
/// column's is its first child's; anything else is its whole height, standing on the baseline. In a column, or a row
/// that wraps its items, both place children as <see cref="Start"/>.
/// </summary>
public enum Align : byte
{
    /// <summary>As wide as the column, or as high as the row, unless given a size of its own.</summary>
    Stretch,
    /// <summary>At the start: the top of a row, the side reading starts at in a column.</summary>
    Start,
    /// <summary>In the middle.</summary>
    Center,
    /// <summary>At the end: the bottom of a row, the side reading ends at in a column.</summary>
    End,
    /// <summary>In a row: each child's first line of text centred on one line.</summary>
    FirstLine,
    /// <summary>In a row: each child's first line of text standing on one baseline.</summary>
    Baseline,
}

/// <summary>
/// A step of the theme's type scale, smallest first, for <c>.TextSize(size)</c>: the theme's <c>CaptionSize</c> to
/// <c>DisplaySize</c>, <see cref="Body"/> its <c>FontSize</c>.
/// </summary>
public enum TextSize : byte
{
    /// <summary>A caption, a timestamp or a hint.</summary>
    Caption,

    /// <summary>Secondary text.</summary>
    Small,

    /// <summary>Body text, the theme's <c>FontSize</c>.</summary>
    Body,

    /// <summary>A lead paragraph or a card's title.</summary>
    Lead,

    /// <summary>A section's heading.</summary>
    Heading,

    /// <summary>A page's title.</summary>
    Title,

    /// <summary>A hero's headline or a big number.</summary>
    Display,
}

/// <summary>How a tab list (<c>Tabs</c>) looks. Its tabs can have icons in every look.</summary>
public enum TabLook : byte
{
    /// <summary>A row of tabs with an underline that slides to the selected one.</summary>
    Underline,

    /// <summary>A row of tabs with a pill over the selected one that slides and stretches to it.</summary>
    Droplet,

    /// <summary>A column of rows, each its icon and label, the selected one tinted in the accent.</summary>
    Sidebar,

    /// <summary>
    /// A sidebar narrowed to its icons: each tab is its icon alone, its label its accessible name. Name it to sight
    /// too with <c>.Tooltip(name)</c>.
    /// </summary>
    Rail,
}

/// <summary>
/// How <c>WrapItems</c> breaks its children into lines: each line taking as many as fit, or the lines filled evenly
/// (seven tiles that fit six to a line go four and three, not six and one alone).
/// </summary>
public enum Wrapping : byte
{
    /// <summary>Each line takes as many as fit.</summary>
    Filled,
    /// <summary>As many lines, filled evenly.</summary>
    Balanced,
}

/// <summary>Main-axis distribution of free space when no child grows.</summary>
public enum Justify : byte
{
    /// <summary>Together at the start.</summary>
    Start,
    /// <summary>Together in the middle.</summary>
    Center,
    /// <summary>Together at the end.</summary>
    End,
    /// <summary>The first at the start, the last at the end, and equal space between.</summary>
    SpaceBetween,
    /// <summary>Equal space round each: half as much at the ends as between.</summary>
    SpaceAround,
}

/// <summary>
/// Which way an element's content runs: as what it's in (the window's language's way, right to left in Arabic), or
/// left to right whatever the language (<c>Mirror(false)</c>: a media player's controls, a map), right to left, or the
/// window's language's way whatever it's in (<c>Mirror(true)</c>).
/// </summary>
public enum Flow : byte
{
    /// <summary>As what it's in.</summary>
    Inherit,
    /// <summary>Left to right, whatever the language.</summary>
    LeftToRight,
    /// <summary>Right to left, whatever the language.</summary>
    RightToLeft,
    /// <summary>The way the window's language is written, whatever it's in.</summary>
    Language,
}

/// <summary>Scroll axes of a scroll container (see <c>Element.Scroll</c>).</summary>
[Flags]
public enum ScrollMode : byte
{
    /// <summary>It doesn't scroll.</summary>
    None = 0,
    /// <summary>Up and down.</summary>
    Vertical = 1,
    /// <summary>Sideways.</summary>
    Horizontal = 2,
    /// <summary>Up and down, and sideways.</summary>
    Both = 3,
}

/// <summary>How a <see cref="Length"/> says its size.</summary>
public enum SizeKind : byte
{
    /// <summary>Size to content (children plus padding).</summary>
    Auto,
    /// <summary>Fixed size in logical pixels.</summary>
    Fixed,
    /// <summary>
    /// Take a share (weighted by <see cref="Length.Value"/>) of the parent's remaining space; on the cross axis, fill
    /// it.
    /// </summary>
    Fill,
    /// <summary>
    /// <see cref="Length.Value"/> of the parent's content box, 0.5 for half (CSS's <c>width: 50%</c>), whatever is
    /// beside it. In a parent sized to its content it is as <see cref="Auto"/> when the parent measures.
    /// </summary>
    OfParent,
}

/// <summary>A width or height. Implicitly converts from a float (logical pixels).</summary>
public readonly record struct Length(SizeKind Kind, float Value)
{
    /// <summary>As big as its content.</summary>
    public static Length Auto => default;
    /// <summary>This many logical px, whatever is in it.</summary>
    public static Length Px(float value) => new(SizeKind.Fixed, value);
    /// <summary>A share of the room its siblings leave: two with weights 1 and 2 take a third and two thirds.</summary>
    public static Length Fill(float weight = 1) => new(SizeKind.Fill, weight);
    /// <summary>A part of its parent's size, 0.5 for half.</summary>
    public static Length OfParent(float share) => new(SizeKind.OfParent, share);
    /// <summary>A plain number is logical px: <c>width: 120</c>.</summary>
    public static implicit operator Length(float px) => Px(px);

    /// <summary>"Auto", "120" (logical px), "Fill" or "Fill 2" (its weight), "50%", as an inspector shows it.</summary>
    public override string ToString() => Kind switch
    {
        SizeKind.Fixed => Value.ToString("0.##"),
        SizeKind.Fill => Value == 1 ? "Fill" : "Fill " + Value.ToString("0.##"),
        SizeKind.OfParent => Value.ToString("0.#%"),
        _ => "Auto",
    };
}

/// <summary>
/// Insets in logical pixels: <c>padding: 12</c>, <c>padding: (32, 28)</c> for start and end then top and bottom, or
/// each side, <c>padding: new Edges(Top: 8)</c> or <c>padding: (0, 8, 0, 0)</c> as start, top, end, bottom. The start
/// is the side a line of text starts at: the left in English, the right in Arabic or Hebrew.
/// </summary>
public readonly record struct Edges(float Start = 0, float Top = 0, float End = 0, float Bottom = 0)
{
    /// <summary>The same on every side.</summary>
    public static Edges All(float size) => new(size, size, size, size);

    /// <summary>
    /// Each side, in the order <see cref="Edges"/> takes them: start, top, end, bottom (not CSS's top first), so
    /// <c>padding: (0, 8, 0, 0)</c> is 8 at the top.
    /// </summary>
    public static implicit operator Edges((float Start, float Top, float End, float Bottom) sides) =>
        new(sides.Start, sides.Top, sides.End, sides.Bottom);

    /// <summary>The same on every side: <c>padding: 12</c>.</summary>
    public static implicit operator Edges(float all) => All(all);

    /// <summary>Start and end, then top and bottom: <c>padding: (32, 28)</c>.</summary>
    public static implicit operator Edges((float Horizontal, float Vertical) sides) =>
        Symmetric(sides.Horizontal, sides.Vertical);
    /// <summary>One size for start and end, another for top and bottom.</summary>
    public static Edges Symmetric(float horizontal, float vertical) => new(horizontal, vertical, horizontal, vertical);
    /// <summary>Start and end together.</summary>
    public float Horizontal => Start + End;
    /// <summary>Top and bottom together.</summary>
    public float Vertical => Top + Bottom;

    /// <summary>The sides as on screen: start and end swapped where the element is laid out right to left.</summary>
    public Edges OnScreen(bool rightToLeft) => rightToLeft ? new(End, Top, Start, Bottom) : this;

    /// <summary>The inset on the left of the screen: the start, or the end right to left.</summary>
    public float LeftOnScreen(bool rightToLeft) => rightToLeft ? End : Start;

    /// <summary>
    /// "8 all round", "4 top and bottom, 12 start and end", else each side, as an inspector shows them.
    /// </summary>
    public override string ToString()
    {
        if (Start == End && Top == Bottom)
        {
            return Start == Top ? $"{Start:0.##} all round" : $"{Top:0.##} top and bottom, {Start:0.##} start and end";
        }

        return $"top {Top:0.##}, end {End:0.##}, bottom {Bottom:0.##}, start {Start:0.##}";
    }
}

/// <summary>Layout-affecting properties. A change here marks the node (and its ancestors) for re-layout.</summary>
internal record struct LayoutStyle
{
    public Length Width;
    public Length Height;
    public float MinWidth;
    public float MinHeight;
    /// <summary>0 = unbounded.</summary>
    public float MaxWidth;
    /// <summary>0 = unbounded.</summary>
    public float MaxHeight;
    /// <summary>
    /// The most of its parent's content width the element takes, 0.55 for CSS's max-width: 55%; 0 = unbounded. With
    /// <see cref="MaxWidth"/> too, the smaller holds. It holds where a row or column places the element.
    /// </summary>
    public float MaxWidthOfParent;
    /// <summary>The most of its parent's content height the element takes, as <see cref="MaxWidthOfParent"/>.</summary>
    public float MaxHeightOfParent;
    public Edges Padding;
    /// <summary>
    /// Room kept round the element in its row or column, as CSS's margin: the parent counts it in its size and places
    /// the element inside it, on top of <see cref="Gap"/>. Margins don't collapse into each other, and a grid, a
    /// wrapping row and a list's rows don't use them (a cell's padding or the gap does there).
    /// </summary>
    public Edges Margin;
    public float Gap;
    /// <summary>Weight for taking remaining space along the parent's main axis (0 = don't grow).</summary>
    public float Grow;
    /// <summary>
    /// Grows from nothing rather than from its content's size, so growing siblings split the line by weight alone
    /// (<c>Share</c>).
    /// </summary>
    public bool GrowFromZero;
    /// <summary>
    /// Gives way along the parent's main axis when the line is short of room, in proportion to its size and down to
    /// its min size, as CSS's flex-shrink does: a fixed <c>Width()</c> is then where it starts, not what it must be.
    /// </summary>
    public bool Shrink;
    /// <summary>
    /// Never gives way along the parent's main axis, as CSS's <c>flex-shrink: 0</c>: set by <c>shrink: false</c>, it
    /// keeps an ellipsised or wrapping text, or a growing child, at its size where it would shrink by default.
    /// </summary>
    public bool KeepsSize;
    /// <summary>
    /// A min width or height was given, which lets the element shrink to it along its row or column, as CSS's
    /// min-width: 0 lets a flex item shrink below its content.
    /// </summary>
    public bool MinWidthGiven;
    /// <summary>See <see cref="MinWidthGiven"/>.</summary>
    public bool MinHeightGiven;
    public Axis Direction;
    public Align AlignItems;
    /// <summary>This child's own cross-axis placement, over its parent's <see cref="AlignItems"/> (null: the parent's).
    /// Not stretched, an auto-sized child is as wide as its content but no wider than the parent, as CSS fits
    /// it.</summary>
    public Align? AlignSelf;
    /// <summary>
    /// Kept at its content's width in a column that stretches its children, as a button is: at the column's start,
    /// unless it fills (<c>FillWidth</c>) or places itself (<c>AlignSelf</c>, <c>SelfStretch</c>).
    /// </summary>
    public bool NaturalWidth;
    public Justify Justify;
    /// <summary>Taken out of flow and placed at <see cref="Offset"/> inside the parent's padding box.</summary>
    public bool Absolute;
    public Vector2 Offset;

    // Drawn where it is laid out, between two pixels too, not moved to whole ones: a sloping line's box, whose ends
    // are to meet the next line's.
    internal bool OffGrid;

    /// <summary>
    /// An absolute element's place in its parent before <see cref="Offset"/>: at the start (the default), the middle
    /// or the end of each axis. Set by <c>Pin</c>.
    /// </summary>
    public Align PinX, PinY;
    /// <summary>Descendants are clipped to this element's bounds.</summary>
    public bool Clip;
    /// <summary>Which way its content runs, its own or what it's in (<see cref="Flow.Inherit"/>).</summary>
    public Flow Flow;
    /// <summary>Scroll axes; content along them doesn't size the element. Implies <see cref="Clip"/>.</summary>
    public ScrollMode Scroll;
    /// <summary>
    /// The axes along which the app moves the content itself (a reader scrolling by line, its rows translated): the
    /// element clips, check treats its content as a scroller's, and nothing scrolls it natively, by wheel, keys or
    /// bar. Set by <c>ScrollsItself()</c>.
    /// </summary>
    public ScrollMode ScrollsItself;
    /// <summary>
    /// Overlay scrollbar thickness on overflowing scroll axes (0 = none). Drawn and moved by the compositor.
    /// </summary>
    public float Scrollbar;
    /// <summary>
    /// The content keeps out of the bar's way: a strip as wide as the bar, widened on hover, and the gap either side of
    /// it is added to the padding on the bar's side of each scroll axis, whether or not it overflows (as CSS's
    /// <c>scrollbar-gutter: stable</c>), so content doesn't move when a bar comes, and the content is clipped short
    /// of it. Set by <c>Scrollbars(gutter: true)</c>.
    /// </summary>
    public bool ScrollbarGutter;
    /// <summary>
    /// Goes sideways with the scroller beside it, as a table's titles with its rows. Set by <c>FollowSideways()</c>.
    /// </summary>
    public bool FollowsSideways;
    /// <summary>
    /// How many of a row's children, the first ones, stay put as what the row is in scrolls sideways, the others going
    /// under them. Set by <c>PinCells</c>.
    /// </summary>
    public byte PinnedAtStart;
    /// <summary>How many of them, the last ones, stay put at the end.</summary>
    public byte PinnedAtEnd;

    internal readonly bool PinsCells => PinnedAtStart + PinnedAtEnd > 0;

    /// <summary>Scrolled to the bottom, a scroll container stays there as its content grows (a chat, a log).</summary>
    public bool StickToEnd;
    /// <summary>A grid: children are placed in cells of its column and row tracks instead of in a line.</summary>
    public bool Grid;
    /// <summary>Children that don't fit flow onto more lines (rows of a row, columns of a column), <see cref="RowGap"/>
    /// apart. It asks for the length of one line and shrinks like wrapping text.</summary>
    public bool Wrap;
    /// <summary>
    /// Wrapped lines evenly filled (as CSS's text-wrap: balance): as short as they can be in as few lines.
    /// </summary>
    public bool Balance;
    /// <summary>A grid's gap between rows (<see cref="Gap"/> is between columns).</summary>
    public float RowGap;
    /// <summary>In a grid: the cell's column and row, 1-based (0 = placed in the next free cell).</summary>
    public short Column, Row;
    /// <summary>In a grid: columns and rows the cell spans (0 = 1).</summary>
    public short ColumnSpan, RowSpan;
}

/// <summary>How a <see cref="Track"/> says its size.</summary>
public enum TrackKind : byte
{
    /// <summary>A fixed number of pixels.</summary>
    Px,
    /// <summary>As big as its content.</summary>
    Auto,
    /// <summary>A share of what the others leave.</summary>
    Fr,
}

/// <summary>
/// A grid column or row: a fixed size in logical px, <see cref="Auto"/> (fits the largest child in it, spanning
/// children included) or a fraction (<see cref="Fr"/>) of the space left after the others.
/// </summary>
public readonly record struct Track(TrackKind Kind, float Value)
{
    /// <summary>A column or row of this many logical px.</summary>
    public static Track Px(float px) => new(TrackKind.Px, MathF.Max(0, px));
    /// <summary>As big as the largest thing in it.</summary>
    public static Track Auto => new(TrackKind.Auto, 0);
    /// <summary>A share of the room the others leave: 2 takes twice what 1 does.</summary>
    public static Track Fr(float fraction = 1) => new(TrackKind.Fr, MathF.Max(0, fraction));
}

/// <summary>
/// A drop shadow (CSS box-shadow): offset, blur radius (the Gaussian's sigma is half of it), spread (grows or shrinks
/// the shape) and colour, in logical px. It is drawn behind the element and not under it, so it never shows through
/// a translucent fill. Default: none.
/// </summary>
public readonly record struct BoxShadow(float OffsetX, float OffsetY, float Blur, ColorF Color, float Spread = 0)
{
    /// <summary>Its colour is transparent: nothing is drawn.</summary>
    public bool IsNone => Color.A <= 0;
}

/// <summary>
/// How a <c>ui.Button</c> looks: on the raised surface, in the accent colour, in the error colour, or as a link (accent
/// text, no fill until hovered: "Manage billing", "Forgot password?").
/// </summary>
public enum ButtonKind : byte
{
    /// <summary>On the raised surface: most buttons.</summary>
    Standard,
    /// <summary>In the accent colour: the one thing to do next.</summary>
    Primary,
    /// <summary>In the error colour: deletes, or can't be undone.</summary>
    Destructive,
    /// <summary>Accent text, with no fill until hovered.</summary>
    Link,
    /// <summary>Ordinary text, with no fill until hovered: a toolbar's.</summary>
    Ghost,
}

/// <summary>
/// The look of glass (<c>.Glass()</c>): what is behind the element shows through, blurred, saturated and tinted, bent
/// near the edge as by a rounded lens, with a light along the rim. Lengths are logical px.
/// </summary>
public readonly record struct GlassStyle
{
    /// <summary>
    /// Laid over the blurred backdrop; its alpha is how much (the element's fill, so it animates and hovers).
    /// </summary>
    public ColorF Tint { get; init; }
    /// <summary>Gaussian blur of the backdrop (sigma).</summary>
    public float Blur { get; init; }
    /// <summary>How far in the edge reads what is behind it: the lens's strength (0: flat).</summary>
    public float Depth { get; init; }
    /// <summary>The band along the edge that bends.</summary>
    public float LensWidth { get; init; }
    /// <summary>How far the colour channels split in the lens (0..1; 0: none).</summary>
    public float Chroma { get; init; }
    /// <summary>Saturation of the backdrop (1: as is).</summary>
    public float Saturation { get; init; }
    /// <summary>The rim light's colour; its alpha is its strength.</summary>
    public ColorF Rim { get; init; }
    /// <summary>
    /// Minimum contrast ratio (WCAG) between the theme's text colour and the glass under it (0: none). Glass over a
    /// backdrop that would fall below it is darkened or lightened just enough.
    /// </summary>
    public float MinContrast { get; init; }
    /// <summary>The shadow under glass that doesn't set its own.</summary>
    public BoxShadow Shadow { get; init; }
    /// <summary>
    /// How much the glass magnifies what is behind it, as a lens does (0..0.5; 0.1 reads a point a tenth of the way
    /// from the middle nearer it, so the picture grows by about a ninth). A liquid group has no one middle: none.
    /// </summary>
    public float Magnify { get; init; }
    /// <summary>
    /// How milky the glass is (0..1): the blurred backdrop is mixed towards the rim's colour by this much, flattening
    /// its contrast the way etched glass does, so what is behind is a soft wash of colour and not a picture.
    /// </summary>
    public float Haze { get; init; }
    /// <summary>
    /// How far a rough surface bends what is behind (logical px; 0: smooth). Fixed to the window, so a pebbled pane
    /// shows the same bumps wherever it moves over the picture. Use a small <see cref="Blur"/> with it.
    /// </summary>
    public float Texture { get; init; }
    /// <summary>The distance between the bumps of <see cref="Texture"/> (logical px).</summary>
    public float TextureScale { get; init; }
    /// <summary>The strength of the fine static grain of a matt surface (0..1; 0.03 shows, 0.1 is rough).</summary>
    public float Grain { get; init; }

    // The theme's glass is the liquid look: little blur, a deep lens and a colour split. These derive the other common
    // looks from any glass, keeping its colours, rim, shadow and contrast minimum. Every field stays the caller's to
    // change after: theme.Glass.Frosted() with { Blur = 20 }.

    /// <summary>
    /// Frosted: etched glass. A heavy blur so what is behind is a soft wash of its own colours, kept vivid, with a
    /// little milky haze and a fine grain, no bend and no colour split, and only a thin bright line along the edge.
    /// Etched glass scatters light, so it is pale in either theme: its tint is the rim's light, thin, not a dark
    /// theme's dark veil, and the contrast minimum alone keeps light text readable on it.
    /// </summary>
    public GlassStyle Frosted() => this with
    {
        Tint = Rim with { A = 0.12f },
        Blur = 28,
        Depth = 0,
        LensWidth = 2,
        Chroma = 0,
        Magnify = 0,
        Saturation = 1.5f,
        Haze = 0.12f,
        Grain = 0.03f,
        Texture = 0,
    };

    /// <summary>
    /// Clear: a flat pane of window glass. No blur, half the tint, no magnifying and no colour split, and only a
    /// narrow bevel at the edge, so what is behind shows as it is and the pane is told by its rim and shadow.
    /// </summary>
    public GlassStyle Clear() => this with
    {
        Tint = Tint with { A = Tint.A * 0.5f },
        Blur = 0,
        Depth = 6,
        LensWidth = 6,
        Chroma = 0,
        Magnify = 0,
        Saturation = 1,
    };
}

/// <summary>
/// A 2D transform drawn on an element and its subtree, without affecting layout (CSS transform): scaled and rotated
/// about the origin (fractions of the element's size, 0.5 = centre), then translated, all in logical px and degrees
/// (clockwise). Nested transforms compose.
/// </summary>
public readonly record struct Transform2D(
    float TranslateX,
    float TranslateY,
    float ScaleX,
    float ScaleY,
    float Rotate,
    float OriginX = 0.5f,
    float OriginY = 0.5f)
{
    /// <summary>As laid out: not moved, scaled or turned.</summary>
    public static Transform2D Identity => new(0, 0, 1, 1, 0);

    /// <summary>It changes nothing.</summary>
    public bool IsIdentity => TranslateX == 0 && TranslateY == 0 && ScaleX == 1 && ScaleY == 1 && Rotate == 0;

    /// <summary>
    /// What it does, "none" for the identity: "move 4, 0  scale 1.03  rotate 90°", as an inspector shows it.
    /// </summary>
    public override string ToString()
    {
        if (IsIdentity)
        {
            return "none";
        }

        var parts = new List<string>(3);
        if (TranslateX != 0 || TranslateY != 0)
        {
            parts.Add($"move {TranslateX:0.##}, {TranslateY:0.##}");
        }

        if (ScaleX != 1 || ScaleY != 1)
        {
            parts.Add(ScaleX == ScaleY ? $"scale {ScaleX:0.###}" : $"scale {ScaleX:0.###} × {ScaleY:0.###}");
        }

        if (Rotate != 0)
        {
            parts.Add($"rotate {Rotate:0.##}°");
        }

        if ((ScaleX != 1 || ScaleY != 1 || Rotate != 0) && (OriginX != 0.5f || OriginY != 0.5f))
        {
            parts.Add($"about {OriginX:0.##}, {OriginY:0.##}");
        }

        return string.Join("  ", parts);
    }
}

/// <summary>How a border's line is drawn, as CSS's border-style.</summary>
public enum BorderLine : byte
{
    /// <summary>One unbroken line. The default.</summary>
    Solid,
    /// <summary>
    /// Dashes three times as long as the border is wide, with gaps as long, fitted to end at each corner.
    /// </summary>
    Dashed,
    /// <summary>Round dots as wide as the border, a dot's width apart, fitted to end at each corner.</summary>
    Dotted,
}

/// <summary>
/// How an element's hover and press feedback moves (see <c>Element.InstantFeedback</c> and
/// <c>Element.FeedbackSpring</c>).
/// </summary>
public enum FeedbackMotion : byte
{
    /// <summary>CushtyUI's feedback curves: quick where the pointer goes, eased on and off from nothing.</summary>
    Default,
    /// <summary>In one frame, as KWin's Breeze buttons change.</summary>
    Instant,
    /// <summary>On the element's own spring.</summary>
    Spring,
}

/// <summary>Paint-only properties. A change here never causes layout.</summary>
internal record struct PaintStyle
{
    public ColorF Fill;
    public ColorF BorderColor;
    public float BorderWidth;
    /// <summary>
    /// Each side's share of <see cref="BorderWidth"/>: top, right, bottom, left, from 0 to 1. All zero (the default)
    /// draws every side at the full width. Set by <c>Border(Edges, ColorF)</c>.
    /// </summary>
    public Vector4 BorderSides;
    public BorderLine BorderLine;
    public float Radius;
    public float Opacity;
    public ColorF HoverFill;
    public ColorF PressedFill;
    public bool HasHoverFill;
    public bool HasPressedFill;
    // Which of PaintExtras the element has: their values are kept apart, as most elements have none.
    public bool HasHoverTextColor;
    public bool HasPressedTextColor;
    public bool HasHoverBorder;
    public bool HasDragOverFill;
    public bool HasDragOverBorder;
    public bool HasHoverBorderSides;
    public bool HasDragOverBorderSides;
    public bool HasShadow;
    public bool HasTransform;

    /// <summary>Whether anything about it changes while hovered: it lights up as a button does.</summary>
    public readonly bool HasHoverPaint => HasHoverFill || HasHoverTextColor || HasHoverBorder;

    /// <summary>Whether anything about it changes while pressed.</summary>
    public readonly bool HasPressedPaint => HasPressedFill || HasPressedTextColor;
    /// <summary>
    /// Shown only while the pointer is over the nearest element above it that reacts to hover (a row with a hover
    /// fill or a click), or the focus is inside that element. Set by <c>ShowOnHover</c>.
    /// </summary>
    public bool ShowOnHover;
    /// <summary>
    /// The other way round from <see cref="ShowOnHover"/>: hidden while that row is hovered or holds the focus, so a
    /// row's time can give way to its actions in the same place. Set by <c>HideOnHover</c>.
    /// </summary>
    public bool HideOnHover;
    /// <summary>
    /// Takes its hover and press from the nearest element above it that reacts to them: <see cref="HoverFill"/> and
    /// <see cref="PressedFill"/> show while that one is hovered or pressed. Set by <c>SharesHover</c>.
    /// </summary>
    public bool SharesHover;
    /// <summary>
    /// How hover and press feedback moves on this element; <see cref="PaintExtras.FeedbackSpring"/> with <see
    /// cref="FeedbackMotion.Spring"/>.
    /// </summary>
    public FeedbackMotion Feedback;
    /// <summary>Glyph colour of text elements.</summary>
    public ColorF TextColor;
    /// <summary>
    /// With a gradient, <see cref="Fill"/> is its start colour and <see cref="PaintExtras.GradientTo"/> its end.
    /// </summary>
    public GradientKind Gradient;
    /// <summary>
    /// Drawn as glass (<see cref="PaintExtras.Glass"/>, tinted by <see cref="Fill"/>), its contrast kept against
    /// <see cref="PaintExtras.GlassText"/>.
    /// </summary>
    public bool IsGlass;
    /// <summary>Morph key (see <c>Element.Morph</c>); 0 = none.</summary>
    public long Morph;
    /// <summary>A liquid group's blend distance (see <c>Element.Liquid</c>); 0 = not a group.</summary>
    public float LiquidBlend;
}

/// <summary>
/// The paint few elements have: what hover, a press and a drag change besides the fill, a feedback spring of the
/// element's own, and glass. <see cref="PaintStyle"/> says which are set; these are over half its size, and it's
/// compared and copied for every element whose paint changes.
/// </summary>
internal record struct PaintExtras
{
    /// <summary>
    /// The text's colour while hovered, or while the owner is with <see cref="PaintStyle.SharesHover"/>.
    /// </summary>
    public ColorF HoverTextColor;
    /// <summary>The text's colour while pressed.</summary>
    public ColorF PressedTextColor;
    /// <summary>
    /// The border's colour while hovered, and its width when <see cref="HoverBorderWidth"/> isn't negative.
    /// </summary>
    public ColorF HoverBorderColor;
    public float HoverBorderWidth;
    /// <summary>
    /// Each side's share of <see cref="HoverBorderWidth"/>, as <see cref="PaintStyle.BorderSides"/>, when
    /// <see cref="PaintStyle.HasHoverBorderSides"/>: an <see cref="Outline"/> with a width of its own on each side.
    /// </summary>
    public Vector4 HoverBorderSides;
    /// <summary>The fill while a drag inside the app is over this drop target.</summary>
    public ColorF DragOverFill;
    /// <summary>The border's colour while a drag is over this drop target, and its width unless negative.</summary>
    public ColorF DragOverBorderColor;
    public float DragOverBorderWidth;
    /// <summary>
    /// Each side's share of <see cref="DragOverBorderWidth"/> when <see cref="PaintStyle.HasDragOverBorderSides"/>.
    /// </summary>
    public Vector4 DragOverBorderSides;
    /// <summary>How its paint moves with <see cref="FeedbackMotion.Spring"/>.</summary>
    public Motion.SpringSpec FeedbackSpring;
    /// <summary>The look of an element drawn as glass (<see cref="PaintStyle.IsGlass"/>).</summary>
    public GlassStyle Glass;
    /// <summary>The text colour the glass is kept readable under.</summary>
    public ColorF GlassText;
    /// <summary>The shadow under it, with <see cref="PaintStyle.HasShadow"/>.</summary>
    public BoxShadow Shadow;
    /// <summary>The end colour of its <see cref="PaintStyle.Gradient"/>.</summary>
    public ColorF GradientTo;
    /// <summary>Linear gradients: degrees, 0 = towards the top, clockwise (CSS); 180 runs top to bottom.</summary>
    public float GradientAngle;
    /// <summary>A ring's slice: the angle it starts at, in degrees clockwise from 12 o'clock.</summary>
    public float GradientStart;
    /// <summary>Stripes: how wide each band is, in logical px; a checker: how wide each square is.</summary>
    public float StripeWidth;
    /// <summary>
    /// Drawn transform (see <see cref="Transform2D"/>), with <see cref="PaintStyle.HasTransform"/>; the identity
    /// without.
    /// </summary>
    public Transform2D Transform;
}

/// <summary>
/// A border: its width on each side and its colour, <c>border: (1, theme.Border)</c> all round or
/// <c>border: (new Edges(0, 0, 1, 0), theme.Border)</c> on the right only.
/// </summary>
public readonly record struct Outline(Edges Widths, ColorF Color)
{
    /// <summary>The same width on every side: <c>border: (1, theme.Border)</c>.</summary>
    public static implicit operator Outline((float Width, ColorF Color) border) =>
        new(Edges.All(border.Width), border.Color);

    /// <summary>A width for each side: <c>border: (new Edges(Bottom: 1), theme.Border)</c>.</summary>
    public static implicit operator Outline((Edges Widths, ColorF Color) border) => new(border.Widths, border.Color);
}

/// <summary>
/// Where a pinned element sits inside its parent's padding (its content box, not CSS's padding box),
/// <c>pin: (Align.End, Align.Start)</c>, then moved by <see cref="Dx"/> and <see cref="Dy"/>:
/// <c>pin: (Align.Center, Align.End, 0, -14)</c> is a "jump to latest" button over the bottom of a list. A negative
/// offset reaches back into the padding: a row padded 40 on the left draws a guide line 10 from its edge with
/// <c>pin: (Align.Start, Align.Start, -30, 0)</c>.
/// </summary>
public readonly record struct PinPosition(Align X, Align Y, float Dx = 0, float Dy = 0)
{
    /// <summary>A corner, a side or the middle: <c>pin: (Align.End, Align.Start)</c>.</summary>
    public static implicit operator PinPosition((Align X, Align Y) pin) => new(pin.X, pin.Y);

    /// <summary>The same, then moved by so many logical px.</summary>
    public static implicit operator PinPosition((Align X, Align Y, float Dx, float Dy) pin) =>
        new(pin.X, pin.Y, pin.Dx, pin.Dy);
}

/// <summary>
/// Where a radial gradient reaches its outer colour: the element's corners, or its edges, so a glow on a round element
/// fades out with no rim.
/// </summary>
public enum RadialExtent : byte
{
    /// <summary>It reaches its outer colour at the corners.</summary>
    Corners,
    /// <summary>It reaches its outer colour at the edges.</summary>
    Edges,
}

/// <summary>
/// A fill that changes across the element, <c>gradient: GradientFill.Linear(from, to, 90)</c>: what
/// <c>.LinearGradient</c>, <c>.RadialGradient</c> and <c>.Stripes</c> draw, as a setting.
/// </summary>
public readonly record struct GradientFill(
    GradientKind Kind,
    ColorF From,
    ColorF To,
    float Angle = 180,
    float Width = 0)
{
    /// <summary>From one colour to the other along the angle, in degrees as in CSS: 90 runs left to right.</summary>
    public static GradientFill Linear(ColorF from, ColorF to, float angleDegrees = 180) =>
        new(GradientKind.Linear, from, to, angleDegrees);

    /// <summary>From the centre to the corners, or to the edges (<see cref="RadialExtent.Edges"/>).</summary>
    public static GradientFill Radial(ColorF inner, ColorF outer, RadialExtent extent = RadialExtent.Corners) =>
        new(extent == RadialExtent.Edges ? GradientKind.RadialToEdges : GradientKind.Radial, inner, outer, 0);

    /// <summary>Bands <paramref name="width"/> px wide in turn along the angle.</summary>
    public static GradientFill Stripes(ColorF first, ColorF second, float width, float angleDegrees = 180) =>
        new(GradientKind.Stripes, first, second, angleDegrees, width);

    /// <summary>
    /// Squares <paramref name="size"/> px wide in the two colours in turn from the top left, as behind a transparent
    /// image so its clear parts show as clear: <c>GradientFill.Checker(theme.Hover, ColorF.Transparent, 8)</c>, CSS's
    /// <c>repeating-conic-gradient(ghost 0 25%, transparent 0 50%) 0 0 / 16px 16px</c>.
    /// </summary>
    public static GradientFill Checker(ColorF first, ColorF second, float size = 8) =>
        new(GradientKind.Checker, first, second, 0, size);

    /// <summary>
    /// Dots <paramref name="size"/> px wide, one in the middle of each <paramref name="spacing"/> px square from the
    /// top left, over <paramref name="background"/> (clear with none): a canvas's grid.
    /// </summary>
    public static GradientFill Dots(ColorF color, float spacing, float size = 2, ColorF? background = null) =>
        new(GradientKind.Dots, color, background ?? color.WithAlpha(0), size, spacing);
}

/// <summary>
/// An element's id, <c>id: row.Id</c> or <c>id: "header"</c>: which one it is among its siblings. A number, a string
/// or a <see cref="Guid"/>, as a row's key in a database often is, taken as it is with nothing made.
/// </summary>
public readonly struct ElementId
{
    private ElementId(long value, string? text = null)
    {
        Value = value;
        Text = text;
    }

    internal long Value { get; }

    // A string id as it was given, kept for what's said when nothing has it; the rest are read back from Value.
    internal string? Text { get; }

    /// <summary>A plain value is an id: <c>id: order.Id</c>, <c>id: "email"</c>.</summary>
    public static implicit operator ElementId(int id) => new(ElementIds.Of(id));

    /// <summary>A plain value is an id: <c>id: order.Id</c>, <c>id: "email"</c>.</summary>
    public static implicit operator ElementId(long id) => new(ElementIds.Of(id));

    /// <summary>A plain value is an id: <c>id: order.Id</c>, <c>id: "email"</c>.</summary>
    public static implicit operator ElementId(string id) => new(ElementIds.Of(id), id);

    /// <summary>A plain value is an id: <c>id: order.Id</c>, <c>id: "email"</c>.</summary>
    public static implicit operator ElementId(Guid id) => new(ElementIds.Of(id));

    /// <summary>The id as it's written in code: <c>"email"</c>, <c>12</c>, or <c>a Guid</c>, for a message.</summary>
    public override string ToString()
    {
        ulong kind = (ulong)Value >> 62;
        return kind switch
        {
            1 => ((int)(uint)Value).ToString(System.Globalization.CultureInfo.InvariantCulture),
            3 => (Value & 0x3FFF_FFFF_FFFF_FFFFL).ToString(System.Globalization.CultureInfo.InvariantCulture),
            _ when Text != null => $"\"{Text}\"",
            _ => "a Guid",
        };
    }
}
