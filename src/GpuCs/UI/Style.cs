using System.Numerics;

namespace GpuCs.UI;

/// <summary>Main axis of a container.</summary>
public enum Axis : byte { Column, Row }

/// <summary>Cross-axis placement of children. <see cref="Stretch"/> (default) fills the cross axis for auto-sized children.</summary>
public enum Align : byte { Stretch, Start, Center, End }

/// <summary>Main-axis distribution of free space when no child grows.</summary>
public enum Justify : byte { Start, Center, End, SpaceBetween, SpaceAround }

/// <summary>Scroll axes of a scroll container (see <c>Element.Scroll</c>).</summary>
[Flags]
public enum ScrollMode : byte { None = 0, Vertical = 1, Horizontal = 2, Both = 3 }

public enum SizeKind : byte
{
    /// <summary>Size to content (children plus padding).</summary>
    Auto,
    /// <summary>Fixed size in logical pixels.</summary>
    Fixed,
    /// <summary>Take a share (weighted by <see cref="Length.Value"/>) of the parent's remaining space; on the cross axis, fill it.</summary>
    Fill,
}

/// <summary>A width or height. Implicitly converts from a float (logical pixels).</summary>
public readonly record struct Length(SizeKind Kind, float Value)
{
    public static Length Auto => default;
    public static Length Px(float value) => new(SizeKind.Fixed, value);
    public static Length Fill(float weight = 1) => new(SizeKind.Fill, weight);
    public static implicit operator Length(float px) => Px(px);
}

/// <summary>Insets in logical pixels.</summary>
public readonly record struct Edges(float Left, float Top, float Right, float Bottom)
{
    public static Edges All(float v) => new(v, v, v, v);
    public static Edges Symmetric(float horizontal, float vertical) => new(horizontal, vertical, horizontal, vertical);
    public float Horizontal => Left + Right;
    public float Vertical => Top + Bottom;
}

/// <summary>Layout-affecting properties. A change here marks the node (and its ancestors) for re-layout.</summary>
public record struct LayoutStyle
{
    public Length Width;
    public Length Height;
    public float MinWidth;
    public float MinHeight;
    /// <summary>0 = unbounded.</summary>
    public float MaxWidth;
    /// <summary>0 = unbounded.</summary>
    public float MaxHeight;
    public Edges Padding;
    public float Gap;
    /// <summary>Weight for taking remaining space along the parent's main axis (0 = don't grow).</summary>
    public float Grow;
    public Axis Direction;
    public Align AlignItems;
    public Justify Justify;
    /// <summary>Taken out of flow and placed at <see cref="Offset"/> inside the parent's padding box.</summary>
    public bool Absolute;
    public Vector2 Offset;
    /// <summary>Descendants are clipped to this element's bounds.</summary>
    public bool Clip;
    /// <summary>Scroll axes; content along them doesn't size the element. Implies <see cref="Clip"/>.</summary>
    public ScrollMode Scroll;
    /// <summary>Overlay scrollbar thickness on overflowing scroll axes (0 = none). Drawn and moved by the compositor.</summary>
    public float Scrollbar;
}

/// <summary>
/// A drop shadow (CSS box-shadow): offset, blur radius (the Gaussian's sigma is half of it), spread (grows or shrinks
/// the shape) and colour, in logical px. It is drawn behind the element and not under it, so it never shows through
/// a translucent fill. Default: none.
/// </summary>
public readonly record struct BoxShadow(float OffsetX, float OffsetY, float Blur, ColorF Color, float Spread = 0)
{
    public bool IsNone => Color.A <= 0;
}

public enum GradientKind : byte { None, Linear, Radial }

/// <summary>Paint-only properties. A change here never causes layout.</summary>
public record struct PaintStyle
{
    public ColorF Fill;
    public ColorF BorderColor;
    public float BorderWidth;
    public float Radius;
    public float Opacity;
    public ColorF HoverFill;
    public ColorF PressedFill;
    public bool HasHoverFill;
    public bool HasPressedFill;
    /// <summary>Glyph colour of text elements.</summary>
    public ColorF TextColor;
    public BoxShadow Shadow;
    /// <summary>With a gradient, <see cref="Fill"/> is its start colour and <see cref="GradientTo"/> its end.</summary>
    public GradientKind Gradient;
    public ColorF GradientTo;
    /// <summary>Linear gradients: degrees, 0 = towards the top, clockwise (CSS); 180 runs top to bottom.</summary>
    public float GradientAngle;
}
