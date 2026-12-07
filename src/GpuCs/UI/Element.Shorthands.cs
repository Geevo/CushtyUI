using System.Runtime.CompilerServices;

namespace GpuCs.UI;

public readonly partial struct Element<TMsg>
{
    /// <summary>Shorthand for <see cref="Padding(float)"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Element<TMsg> Pad(float all) => Padding(all);

    /// <summary>Shorthand for <see cref="Padding(float, float)"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Element<TMsg> Pad(float horizontal, float vertical) => Padding(horizontal, vertical);

    /// <summary>Shorthand for <see cref="Padding(float, float, float, float)"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Element<TMsg> Pad(float left, float top, float right, float bottom) => Padding(left, top, right, bottom);

    /// <summary>Horizontal padding only (left and right).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Element<TMsg> PadX(float horizontal) => Padding(horizontal, 0);

    /// <summary>Vertical padding only (top and bottom).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Element<TMsg> PadY(float vertical) => Padding(0, vertical);

    /// <summary>Aligns children to the start of the cross axis (<see cref="Align.Start"/>).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Element<TMsg> ItemsStart() => AlignItems(Align.Start);

    /// <summary>Centres children along the cross axis (<see cref="Align.Center"/>).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Element<TMsg> ItemsCenter() => AlignItems(Align.Center);

    /// <summary>Aligns children to the end of the cross axis (<see cref="Align.End"/>).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Element<TMsg> ItemsEnd() => AlignItems(Align.End);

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

    /// <summary>Draws a border along the left edge only.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Element<TMsg> BorderLeft(float width, ColorF color) => Border(new Edges(width, 0, 0, 0), color);

    /// <summary>Draws a border along the right edge only.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Element<TMsg> BorderRight(float width, ColorF color) => Border(new Edges(0, 0, width, 0), color);

    /// <summary>Sets the text colour to the current theme's <see cref="Theme.MutedText"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Element<TMsg> Muted() => TextColor(_ui.Theme.MutedText);

    /// <summary>Marks this element as purely decorative (<see cref="GpuCs.UI.Role.Decoration"/>).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Element<TMsg> Decorative() => Role(GpuCs.UI.Role.Decoration);

    /// <summary>Rounds corners into a full pill shape.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Element<TMsg> Pill() => Radius(9999);
}
