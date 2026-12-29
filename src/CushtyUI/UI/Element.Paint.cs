using System.Numerics;

namespace CushtyUI;

// How an element looks: its fill, border, corners, opacity, shadow, glass, gradients and stripes, its look while
// hovered, pressed or dragged over, and a ring's arc.
public readonly partial struct Element<TMsg> where TMsg : struct
{
    /// <summary>The colour behind its content. Take it from the theme: <c>Colors.Surface</c>.</summary>
    public Element<TMsg> Fill(ColorF color)
    {
        if (_ui.Controls[Desc.Control].KeepsSelection)
        {
            ControlPart.HeldFill = color;
            ControlPart.HasHeldFill = true;
            return this;
        }

        Desc.Paint.Fill = color;
        return this;
    }

    /// <summary>How round its corners are.</summary>
    public Element<TMsg> Radius(float radius)
    {
        Desc.Paint.Radius = radius;
        return this;
    }

    /// <summary>A border on every side, inside the element's edge, in the colour given.</summary>
    public Element<TMsg> Border(float width, ColorF color)
    {
        Desc.Paint.BorderWidth = width;
        Desc.Paint.BorderColor = color;
        Desc.Paint.BorderSides = default;
        return this;
    }

    /// <summary>
    /// A border with its own width on each side, in one colour, as CSS's border-top and the rest: zero leaves a side
    /// out. <c>Border(new Edges(0, 0, 0, 1), color)</c> is a line along the bottom. The widths animate together.
    /// </summary>
    public Element<TMsg> Border(Edges widths, ColorF color)
    {
        ref PaintStyle paint = ref Desc.Paint;
        paint.BorderWidth = Widest(widths);
        paint.BorderColor = color;
        paint.BorderSides = SidesOf(widths);
        return this;
    }

    // The widest side, which the border's width is, and each side's share of it (top, end, bottom, start: right and
    // left until the element is laid out right to left); all zero when every side is the same.
    private static float Widest(Edges widths) =>
        MathF.Max(0, MathF.Max(MathF.Max(widths.Start, widths.Top), MathF.Max(widths.End, widths.Bottom)));

    private static Vector4 SidesOf(Edges widths)
    {
        float max = Widest(widths);
        if (max <= 0)
        {
            return default;
        }

        var sides = new Vector4(
            MathF.Max(0, widths.Top) / max,
            MathF.Max(0, widths.End) / max,
            MathF.Max(0, widths.Bottom) / max,
            MathF.Max(0, widths.Start) / max);
        return sides == Vector4.One ? default : sides;
    }

    /// <summary>The border an <see cref="Outline"/> holds, its widths and colour.</summary>
    public Element<TMsg> Border(Outline outline) => Border(outline.Widths, outline.Color);

    /// <summary>The border's line: solid (the default), dashed or dotted.</summary>
    public Element<TMsg> BorderLine(BorderLine line)
    {
        Desc.Paint.BorderLine = line;
        return this;
    }

    /// <summary>How solid it and all in it are, from 0 (not seen) to 1.</summary>
    public Element<TMsg> Opacity(float opacity)
    {
        Desc.Paint.Opacity = opacity;
        return this;
    }

    /// <summary>
    /// Shows this element only while the pointer is over the row it belongs to (the nearest element above it with a
    /// hover fill, a click, a drag or a double click), or the focus is inside that row: the actions on a chat message
    /// or a mail row, the line down a sidebar's edge. It fades in and out, stays in the accessibility tree and can
    /// still be reached with Tab.
    /// </summary>
    public Element<TMsg> ShowOnHover()
    {
        Desc.Paint.ShowOnHover = true;
        return this;
    }

    /// <summary>
    /// Hides this element while the pointer is over its row or the focus is inside it, the other way round from
    /// <see cref="ShowOnHover"/>: a row's time that its actions take the place of. It fades as they do.
    /// </summary>
    public Element<TMsg> HideOnHover()
    {
        Desc.Paint.HideOnHover = true;
        return this;
    }

    /// <summary>
    /// Takes its hover and press from the nearest element above it that reacts to them (a button, a clickable row):
    /// its <see cref="HoverFill"/> and <see cref="PressedFill"/> show while that one is hovered or pressed, and the
    /// pointer over it is over that one. For a part of a control that changes with it, such as the circle inside a
    /// caption button that is smaller than the button's box.
    /// </summary>
    public Element<TMsg> SharesHover()
    {
        Desc.Paint.SharesHover = true;
        return this;
    }

    /// <summary>
    /// Hover and press feedback on this element changes in one frame, not on CushtyUI's feedback curves.
    /// </summary>
    public Element<TMsg> InstantFeedback()
    {
        Desc.Paint.Feedback = FeedbackMotion.Instant;
        return this;
    }

    /// <summary>The colour behind its content while the pointer is on it.</summary>
    public Element<TMsg> HoverFill(ColorF color)
    {
        if (_ui.Controls[Desc.Control].KeepsSelection)
        {
            ControlPart.HeldHoverFill = color;
            ControlPart.HasHeldHoverFill = true;
            return this;
        }

        Desc.Paint.HoverFill = color;
        Desc.Paint.HasHoverFill = true;
        return this;
    }

    /// <summary>The colour behind its content while it's pressed.</summary>
    public Element<TMsg> PressedFill(ColorF color)
    {
        Desc.Paint.PressedFill = color;
        Desc.Paint.HasPressedFill = true;
        return this;
    }

    /// <summary>
    /// The text's colour while the pointer is over the element, as CSS's <c>:hover { color }</c>: a muted icon
    /// button that comes up to the text's colour, a link that darkens. Drawn by the compositor, with no render. A
    /// part of a row that changes with the row takes <see cref="SharesHover"/> too.
    /// </summary>
    public Element<TMsg> HoverTextColor(ColorF color)
    {
        ExtrasPart.HoverTextColor = color;
        Desc.Paint.HasHoverTextColor = true;
        // An icon button's label and icon change with the button, the pointer over either being over it.
        foreach (int part in (ReadOnlySpan<int>)[_ui.Scopes[Desc.Scope].TextTo, _ui.Scopes[Desc.Scope].IconTo])
        {
            if (part != 0)
            {
                ref ElementDesc<TMsg> shares = ref _ui.Items[part - 1];
                _ui.Extras.Of(ref shares.Extras, ref shares.Parts).HoverTextColor = color;
                shares.Paint.HasHoverTextColor = true;
                shares.Paint.SharesHover = true;
            }
        }

        return this;
    }

    /// <summary>The text's colour while the element is pressed, in place of <see cref="HoverTextColor"/>.</summary>
    public Element<TMsg> PressedTextColor(ColorF color)
    {
        ExtrasPart.PressedTextColor = color;
        Desc.Paint.HasPressedTextColor = true;
        foreach (int part in (ReadOnlySpan<int>)[_ui.Scopes[Desc.Scope].TextTo, _ui.Scopes[Desc.Scope].IconTo])
        {
            if (part != 0)
            {
                ref ElementDesc<TMsg> shares = ref _ui.Items[part - 1];
                _ui.Extras.Of(ref shares.Extras, ref shares.Parts).PressedTextColor = color;
                shares.Paint.HasPressedTextColor = true;
                shares.Paint.SharesHover = true;
            }
        }

        return this;
    }

    /// <summary>
    /// The border's colour while the pointer is over the element, at the width <see cref="Border(float, ColorF)"/>
    /// gave: a field or card whose edge comes up on hover. The focus ring still wins while it has the focus.
    /// </summary>
    public Element<TMsg> HoverBorder(ColorF color) => HoverBorder(-1, color);

    /// <summary>The border while the pointer is over the element, its width and colour.</summary>
    public Element<TMsg> HoverBorder(float width, ColorF color)
    {
        ExtrasPart.HoverBorderColor = color;
        ExtrasPart.HoverBorderWidth = width;
        Desc.Paint.HasHoverBorder = true;
        Desc.Paint.HasHoverBorderSides = false;
        return this;
    }

    /// <summary>
    /// The fill while a drag inside the app is over this drop target (<see cref="OnDrop"/>), in place of working out
    /// <c>ui.IsDragOver(drop)</c> in the render: the target under the drag lights up and the one it left goes back.
    /// Give it only while the drag is one the target takes, <c>.DragOverFill(takesFiles ? lit : null)</c>.
    /// </summary>
    public Element<TMsg> DragOverFill(ColorF color)
    {
        ExtrasPart.DragOverFill = color;
        Desc.Paint.HasDragOverFill = true;
        return this;
    }

    /// <summary>The border's colour while a drag is over this drop target, at the width it has.</summary>
    public Element<TMsg> DragOverBorder(ColorF color) => DragOverBorder(-1, color);

    /// <summary>
    /// The border while a drag is over this drop target, as an <see cref="Outline"/>: <c>(2, t.Accent)</c>.
    /// </summary>
    public Element<TMsg> DragOverBorder(Outline outline)
    {
        DragOverBorder(Widest(outline.Widths), outline.Color);
        ExtrasPart.DragOverBorderSides = SidesOf(outline.Widths);
        Desc.Paint.HasDragOverBorderSides = true;
        return this;
    }

    /// <summary>
    /// The border while the pointer is over the element, as an <see cref="Outline"/>: each side at its own width,
    /// <c>(new Edges(0, 0, 0, 2), t.Accent)</c> a line along the bottom.
    /// </summary>
    public Element<TMsg> HoverBorder(Outline outline)
    {
        HoverBorder(Widest(outline.Widths), outline.Color);
        ExtrasPart.HoverBorderSides = SidesOf(outline.Widths);
        Desc.Paint.HasHoverBorderSides = true;
        return this;
    }

    /// <summary>The border while a drag is over this drop target, its width and colour.</summary>
    public Element<TMsg> DragOverBorder(float width, ColorF color)
    {
        ExtrasPart.DragOverBorderColor = color;
        ExtrasPart.DragOverBorderWidth = width;
        Desc.Paint.HasDragOverBorder = true;
        Desc.Paint.HasDragOverBorderSides = false;
        return this;
    }

    /// <summary>
    /// A drop shadow (CSS box-shadow): offset, blur radius and colour in logical px, and a spread that grows the shape.
    /// It follows the corner radius, animates with the element's spring, and isn't drawn under the element.
    /// </summary>
    public Element<TMsg> Shadow(float offsetX, float offsetY, float blur, ColorF color, float spread = 0)
    {
        return Shadow(new BoxShadow(offsetX, offsetY, blur, color, spread));
    }

    /// <summary>A shadow under it.</summary>
    public Element<TMsg> Shadow(in BoxShadow shadow)
    {
        Desc.Paint.HasShadow = !shadow.IsNone;
        if (Desc.Paint.HasShadow || Desc.Extras != 0)
        {
            ExtrasPart.Shadow = shadow;
        }

        return this;
    }

    /// <summary>
    /// The look of something picked up, for what a <c>DragPreview</c> holds: a little larger, edged in the accent,
    /// on a soft shadow. Flat: tilting makes edges and text jagged.
    /// </summary>
    public Element<TMsg> Lifted()
    {
        Theme theme = _ui.Theme;
        return Scale(1.03f).Border(1, theme.Accent.WithAlpha(0.45f))
            .Shadow(0, 14, 30, new ColorF(0, 0, 0, theme.IsDark ? 0.5f : 0.16f));
    }

    /// <summary>
    /// Makes the element a liquid group: its children's boxes (the first
    /// <see cref="Compositing.Compositor.MaxLiquidShapes"/>) are drawn as one shape. Where two come within
    /// <paramref name="blend"/> logical px of each other they grow a neck and run together, and they come apart the
    /// same way as they move away; each keeps its own springs. The shape is filled with the children's fills, shading
    /// from one to the next across a neck, or drawn as glass when the group has <c>Glass()</c> (then the children's
    /// fills are its tint). The group draws no box of its own, and the children's shadows and borders are not drawn;
    /// their contents are, over the shape.
    /// </summary>
    public Element<TMsg> Liquid(float blend = 24)
    {
        Desc.Paint.LiquidBlend = MathF.Max(0.01f, blend);
        return this;
    }

    /// <summary>
    /// Draws the element as glass in the theme's look (<see cref="Theme.Glass"/>): what is behind it shows through,
    /// blurred and bent at the edge. Its fill is the tint (a later <c>Fill</c> or <c>HoverFill</c> changes it), and
    /// the theme's glass shadow applies unless the element sets one. With reduced transparency it is the theme's
    /// solid surface instead.
    /// </summary>
    public Element<TMsg> Glass() => Glass(_ui.Theme.Glass);

    /// <summary>
    /// On a <c>Segmented</c> control: fills the sliding active pill with <see cref="Theme.AccentFill"/>
    /// and its label with <see cref="Theme.OnAccent"/> instead of the neutral surface pill.
    /// </summary>
    public Element<TMsg> Accent(bool accent = true)
    {
        ControlPart.AccentPill = accent;
        return this;
    }

    /// <summary>Draws the element as glass with its own look (see <see cref="Glass()"/>).</summary>
    public Element<TMsg> Glass(in GlassStyle style)
    {
        if (_ui.ReducedTransparency)
        {
            Desc.Paint.Fill = _ui.Theme.Surface;
            Desc.Paint.IsGlass = false;
        }
        else
        {
            Desc.Paint.Fill = style.Tint;
            Desc.Paint.IsGlass = true;
            ExtrasPart.Glass = style;
            ExtrasPart.GlassText = _ui.Theme.Text;
        }

        return Desc.Paint.HasShadow ? this : Shadow(style.Shadow);
    }

    /// <summary>
    /// Draws an arc along the inside of the element's largest centred square, clockwise from 12 o'clock, over a track
    /// all the way round: a gauge or a progress ring of your own. For a ring or pie chart see <see cref="RingSlice"/>.
    /// </summary>
    /// <param name="start">The arc's colour where it starts.</param>
    /// <param name="end">Its colour where it ends, blended along it: the same one for a plain arc.</param>
    /// <param name="angleDegrees">How far round it goes: 360 is all the way. A change springs.</param>
    /// <param name="thickness">How wide the arc and its track are. The arc's ends are round.</param>
    /// <param name="track">The colour under the arc, or a transparent one for none.</param>
    /// <param name="radius">The track's corner radius: half the element's size or more makes it round.</param>
    public Element<TMsg> RingArc(
        ColorF start, ColorF end, float angleDegrees, float thickness, ColorF track, float radius)
    {
        Desc.Paint.Radius = radius;
        Desc.Paint.BorderWidth = thickness;
        Desc.Paint.BorderColor = track;
        Desc.Paint.Fill = start;
        SetGradient(GradientKind.Ring, end, angleDegrees, thickness);
        return this;
    }

    /// <summary>
    /// Draws one slice of a ring chart along the inside of the element's largest centred square: from
    /// <paramref name="fromDegrees"/> (0 is 12 o'clock) clockwise through <paramref name="angleDegrees"/>, with square
    /// ends that meet the next slice's. Lay the slices over each other, a box each at
    /// <c>Absolute(0, 0)</c> with an <c>id</c>: a change of either angle then springs. Half the element's size or
    /// more in <paramref name="thickness"/> leaves no hole, a pie chart.
    /// </summary>
    public Element<TMsg> RingSlice(ColorF color, float fromDegrees, float angleDegrees, float thickness)
    {
        Desc.Paint.Fill = color;
        SetGradient(GradientKind.RingSlice, color, angleDegrees, thickness);
        ExtrasPart.GradientStart = fromDegrees;
        return this;
    }

    /// <summary>
    /// Fills with a linear gradient from <paramref name="from"/> to <paramref name="to"/>. The angle is in degrees as
    /// in CSS: 0 runs bottom to top, 90 left to right, 180 (the default) top to bottom; the ends reach the corners.
    /// </summary>
    public Element<TMsg> LinearGradient(ColorF from, ColorF to, float angleDegrees = 180)
    {
        FillFrom(from);
        SetGradient(GradientKind.Linear, to, angleDegrees);
        return this;
    }

    /// <summary>Fills with a gradient or stripes: <c>.Gradient(GradientFill.Linear(from, to, 90))</c>.</summary>
    public Element<TMsg> Gradient(GradientFill gradient)
    {
        FillFrom(gradient.From);
        SetGradient(gradient.Kind, gradient.To, gradient.Angle, gradient.Width);
        return this;
    }

    // The gradient's start colour is the fill, which hover and press replace. A control's own hover is a wash over the
    // fill it was made with, so it goes over the gradient's start instead: left as it was, one end of a button's
    // gradient turned the grey of a plain one. A hover fill the app gave is the app's.
    private void FillFrom(ColorF from)
    {
        ref PaintStyle paint = ref Desc.Paint;
        Theme theme = _ui.Theme;
        if (paint.HasHoverFill && IsWash(paint.HoverFill, paint.Fill, theme.Hover))
        {
            paint.HoverFill = ColorF.Over(from, theme.Hover);
        }

        if (paint.HasPressedFill && IsWash(paint.PressedFill, paint.Fill, theme.Pressed))
        {
            paint.PressedFill = ColorF.Over(from, theme.Pressed);
        }

        paint.Fill = from;
    }

    private static bool IsWash(ColorF fill, ColorF under, ColorF wash) =>
        fill == wash || fill == ColorF.Over(under, wash);

    private void SetGradient(GradientKind kind, ColorF to, float angle, float stripeWidth = 0)
    {
        Desc.Paint.Gradient = kind;
        if (kind == GradientKind.None && Desc.Extras == 0)
        {
            return;
        }

        ref PaintExtras extras = ref ExtrasPart;
        extras.GradientTo = to;
        extras.GradientAngle = angle;
        extras.StripeWidth = stripeWidth;
    }

    /// <summary>
    /// Fills with a radial gradient from <paramref name="inner"/> at the centre to <paramref name="outer"/> at the
    /// corners, or at the edges with <see cref="RadialExtent.Edges"/> (a glow on a round element then fades out with
    /// no rim).
    /// </summary>
    public Element<TMsg> RadialGradient(ColorF inner, ColorF outer, RadialExtent extent = RadialExtent.Corners)
    {
        FillFrom(inner);
        SetGradient(extent == RadialExtent.Edges ? GradientKind.RadialToEdges : GradientKind.Radial, outer, 0);
        return this;
    }

    /// <summary>
    /// Fills with stripes: bands <paramref name="width"/> px wide, <paramref name="first"/> then
    /// <paramref name="second"/> in turn, counted from the start edge along the angle (as in
    /// <see cref="LinearGradient"/>: 180, the default, runs top to bottom, so the bands lie across). A CSS
    /// repeating-linear-gradient with hard stops, as a diff's deleted-line bar is drawn.
    /// </summary>
    public Element<TMsg> Stripes(ColorF first, ColorF second, float width, float angleDegrees = 180)
    {
        Desc.Paint.Fill = first;
        SetGradient(GradientKind.Stripes, second, angleDegrees, width);
        return this;
    }

    /// <summary>
    /// Fills with a grid of dots <paramref name="size"/> px wide, <paramref name="spacing"/> px apart, the first half
    /// a spacing in from the top left: a canvas's or a diagram's ground. <paramref name="background"/> is what's
    /// between them, clear with none.
    /// </summary>
    public Element<TMsg> Dots(ColorF color, float spacing, float size = 2, ColorF? background = null) =>
        Gradient(GradientFill.Dots(color, spacing, size, background));

    /// <summary>Clips descendants to this element's bounds.</summary>
    public Element<TMsg> Clip()
    {
        Desc.Layout.Clip = true;
        return this;
    }
}
