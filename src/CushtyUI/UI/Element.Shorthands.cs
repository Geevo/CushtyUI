using System.Runtime.CompilerServices;

namespace CushtyUI;

public readonly partial struct Element<TMsg>
{
    /// <summary>Padding left and right, the top and bottom left as they were: <c>.Pad(8).PadX(16)</c>.</summary>
    public Element<TMsg> PadX(float horizontal)
    {
        Desc.Layout.Padding = Desc.Layout.Padding with { Start = horizontal, End = horizontal };
        return this;
    }

    /// <summary>Padding top and bottom, the left and right left as they were: <c>.PadX(16).PadY(8)</c>.</summary>
    public Element<TMsg> PadY(float vertical)
    {
        Desc.Layout.Padding = Desc.Layout.Padding with { Top = vertical, Bottom = vertical };
        return this;
    }

    /// <summary>Padding above, the other sides left as they were: <c>.Pad(12).PadTop(16)</c>.</summary>
    public Element<TMsg> PadTop(float top)
    {
        Desc.Layout.Padding = Desc.Layout.Padding with { Top = top };
        return this;
    }

    /// <summary>Padding below, the other sides left as they were.</summary>
    public Element<TMsg> PadBottom(float bottom)
    {
        Desc.Layout.Padding = Desc.Layout.Padding with { Bottom = bottom };
        return this;
    }

    /// <summary>
    /// Padding at the start, where a line of text starts (the left, or the right in Arabic), the other sides left as
    /// they were.
    /// </summary>
    public Element<TMsg> PadStart(float start)
    {
        Desc.Layout.Padding = Desc.Layout.Padding with { Start = start };
        return this;
    }

    /// <summary>Padding at the end (the right, or the left in Arabic), the other sides left as they were.</summary>
    public Element<TMsg> PadEnd(float end)
    {
        Desc.Layout.Padding = Desc.Layout.Padding with { End = end };
        return this;
    }

    /// <summary>Puts children in the middle of the main axis (<see cref="CushtyUI.Justify.Center"/>).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Element<TMsg> JustifyCenter() => Justify(CushtyUI.Justify.Center);

    /// <summary>
    /// Puts children at the end of the main axis (<see cref="CushtyUI.Justify.End"/>): a dialog's buttons.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Element<TMsg> JustifyEnd() => Justify(CushtyUI.Justify.End);

    /// <summary>Aligns children to the start of the cross axis (<see cref="Align.Start"/>).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Element<TMsg> ItemsStart() => AlignItems(Align.Start);

    /// <summary>Centres children along the cross axis (<see cref="Align.Center"/>).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Element<TMsg> ItemsCenter() => AlignItems(Align.Center);

    /// <summary>Aligns children to the end of the cross axis (<see cref="Align.End"/>).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Element<TMsg> ItemsEnd() => AlignItems(Align.End);

    /// <summary>
    /// Centres the children of a row on one line through their first lines (<see cref="Align.FirstLine"/>): an icon
    /// or a mark beside a text that wraps stays beside its first line.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Element<TMsg> ItemsFirstLine() => AlignItems(Align.FirstLine);

    /// <summary>
    /// Stands the children of a row on one baseline (<see cref="Align.Baseline"/>), texts of different sizes read as
    /// one line: a big number and its unit.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Element<TMsg> ItemsBaseline() => AlignItems(Align.Baseline);

    /// <summary>Stretches children across the cross axis (<see cref="Align.Stretch"/>).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Element<TMsg> ItemsStretch() => AlignItems(Align.Stretch);

    /// <summary>Aligns this element to the start of its parent's cross axis (<see cref="Align.Start"/>).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Element<TMsg> SelfStart() => AlignSelf(Align.Start);

    /// <summary>Centres this element along its parent's cross axis (<see cref="Align.Center"/>).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Element<TMsg> SelfCenter() => AlignSelf(Align.Center);

    /// <summary>Aligns this element to the end of its parent's cross axis (<see cref="Align.End"/>).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Element<TMsg> SelfEnd() => AlignSelf(Align.End);

    /// <summary>
    /// Stretches this element across its parent's cross axis (<see cref="Align.Stretch"/>): a button as wide as
    /// its column, which a button isn't unless told.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Element<TMsg> SelfStretch() => AlignSelf(Align.Stretch);

    /// <summary>Enables vertical scrolling (<see cref="ScrollMode.Vertical"/>).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Element<TMsg> ScrollY() => Scroll(ScrollMode.Vertical);

    /// <summary>Enables horizontal scrolling (<see cref="ScrollMode.Horizontal"/>).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Element<TMsg> ScrollX() => Scroll(ScrollMode.Horizontal);

    /// <summary>Enables scrolling on both axes (<see cref="ScrollMode.Both"/>).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Element<TMsg> ScrollBoth() => Scroll(ScrollMode.Both);

    /// <summary>Draws a border along the top edge only.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Element<TMsg> BorderTop(float width, ColorF color) => Border(new Edges(0, width, 0, 0), color);

    /// <summary>Draws a border along the bottom edge only.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Element<TMsg> BorderBottom(float width, ColorF color) => Border(new Edges(0, 0, 0, width), color);

    /// <summary>Draws a border along the start edge only: the left, or the right in Arabic.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Element<TMsg> BorderStart(float width, ColorF color) => Border(new Edges(width, 0, 0, 0), color);

    /// <summary>Draws a border along the end edge only: the right, or the left in Arabic.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Element<TMsg> BorderEnd(float width, ColorF color) => Border(new Edges(0, 0, width, 0), color);

    /// <summary>Sets the text colour to the current theme's <see cref="Theme.MutedText"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Element<TMsg> Muted() => TextColor(_ui.Theme.MutedText);

    /// <summary>Sets the font size to the theme's CaptionSize (a caption, a timestamp or a hint).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Element<TMsg> Caption() => FontSize(_ui.Theme.CaptionSize);

    /// <summary>Sets the font size to the theme's SmallSize (secondary text).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Element<TMsg> Small() => FontSize(_ui.Theme.SmallSize);

    /// <summary>Sets the font size to the theme's FontSize (body text, where an element set another size).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Element<TMsg> Body() => FontSize(_ui.Theme.FontSize);

    /// <summary>Sets the font size to the theme's LeadSize (a lead paragraph or a card's title).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Element<TMsg> Lead() => FontSize(_ui.Theme.LeadSize);

    /// <summary>Sets the font size to the theme's HeadingSize (a section's heading; its role stays text).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Element<TMsg> Heading() => FontSize(_ui.Theme.HeadingSize);

    /// <summary>Sets the font size to the theme's TitleSize (a page's title).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Element<TMsg> Title() => FontSize(_ui.Theme.TitleSize);

    /// <summary>Sets the font size to the theme's DisplaySize (a hero's headline or a big number).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Element<TMsg> Display() => FontSize(_ui.Theme.DisplaySize);

    /// <summary>
    /// Sets the font size to a step of the theme's type scale: the long form of <see cref="Small()"/>,
    /// <see cref="Title()"/> and the rest, for a size worked out from state,
    /// <c>.TextSize(compact ? TextSize.Small : TextSize.Body)</c>.
    /// </summary>
    public Element<TMsg> TextSize(TextSize size)
    {
        Theme theme = _ui.Theme;
        float pixels = size switch
        {
            CushtyUI.TextSize.Caption => theme.CaptionSize,
            CushtyUI.TextSize.Small => theme.SmallSize,
            CushtyUI.TextSize.Lead => theme.LeadSize,
            CushtyUI.TextSize.Heading => theme.HeadingSize,
            CushtyUI.TextSize.Title => theme.TitleSize,
            CushtyUI.TextSize.Display => theme.DisplaySize,
            _ => theme.FontSize,
        };
        return FontSize(pixels);
    }

    /// <summary>Marks this element as purely decorative (<see cref="CushtyUI.Role.Decoration"/>).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Element<TMsg> Decorative() => Role(CushtyUI.Role.Decoration);

    /// <summary>Rounds corners into a full pill shape.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Element<TMsg> Pill() => Radius(9999);
}
