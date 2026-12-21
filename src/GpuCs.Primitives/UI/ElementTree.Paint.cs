using System.Numerics;
using GpuCs.Compositing;
using GpuCs.Motion;

namespace GpuCs.UI;

// How an element looks now, by its style and what the pointer and the focus are doing to it, and what of that the
// compositor hasn't been told yet.
public sealed partial class ElementTree<TMsg>
{
    // What an element's fill, border and opacity come to, hover, press, a drag over it and its ring taken in.
    private readonly record struct Look(
        ColorF Fill,
        ColorF BorderColor,
        float BorderWidth,
        Vector4 Sides,
        BorderLine Line,
        float Opacity,
        bool Hovered,
        bool Pressed);

    // How a change of look goes: at once, or on a spring, opacity on its own.
    private readonly record struct PaintMotion(bool Animate, SpringSpec Spring, SpringSpec OpacitySpring);

    private void SyncPaint(int index, bool interaction)
    {
        // A cell that shows its row's ring: its paint goes with the row's focus.
        if (IsListRow(index) && RingCellOf(index) is >= 0 and int cell)
        {
            SyncPaint(cell, interaction);
        }

        ref Node node = ref _nodes[index];
        ref PaintStyle paint = ref node.Paint;
        ref readonly PaintExtras extras = ref _extras[index];
        bool first = !node.HasSentPaint;
        Look look = LookOf(index);
        PaintMotion motion = MotionOf(index, interaction, look.Opacity);
        if (first || node.SentFill != look.Fill)
        {
            SendPaint(index, VisualProperty.Fill, look.Fill.ToVector4(), in motion);
        }

        if (first || node.SentBorderColor != look.BorderColor)
        {
            SendPaint(index, VisualProperty.BorderColor, look.BorderColor.ToVector4(), in motion);
        }

        if (first || node.SentBorderWidth != look.BorderWidth)
        {
            SendPaint(index, VisualProperty.BorderWidth, new Vector4(look.BorderWidth, 0, 0, 0), in motion);
        }

        bool sidesChanged = first
            ? look.Sides != default || look.Line != BorderLine.Solid
            : node.SentBorderSides != look.Sides || node.SentBorderLine != look.Line;
        if (sidesChanged)
        {
            SendPaint(index, VisualProperty.BorderSides, look.Sides);
            SendPaint(index, VisualProperty.BorderLine, new Vector4((float)look.Line, 0, 0, 0));
        }

        float radius = RadiusOf(index);
        if (first || node.SentRadius != radius)
        {
            SendPaint(index, VisualProperty.CornerRadius, new Vector4(radius, 0, 0, 0), in motion);
        }

        if (first && node.Overlay && PopupTransitions && node.Animated)
        {
            SendPaint(index, VisualProperty.Opacity, default);
            SendPaint(index, VisualProperty.Opacity, new Vector4(look.Opacity, 0, 0, 0), true, PopupFadeIn);
        }
        else if (first || node.SentOpacity != look.Opacity)
        {
            var shown = new Vector4(look.Opacity, 0, 0, 0);
            SendPaint(index, VisualProperty.Opacity, shown, motion.Animate, motion.OpacitySpring);
        }

        if (first)
        {
            node.SentShadow = default; // the slot may have held another node
            node.SentGradient = GradientKind.None;
            node.SentTransform = Transform2D.Identity;
            node.SentIsGlass = false;
            node.SentLiquidBlend = 0;
            node.SentLiquidGroup = 0;
        }

        if (!SameBits(in node.SentTransform, in paint.Transform))
        {
            SendTransform(index, in motion);
        }

        BoxShadow shadow = ShadowOf(index);
        if (first ? !shadow.IsNone : !SameBits(in node.SentShadow, in shadow))
        {
            SendShadow(index, first, in shadow, in motion);
        }

        bool gradientChanged = first
            ? paint.Gradient != GradientKind.None
            : node.SentGradient != paint.Gradient
                || node.SentGradientTo != paint.GradientTo
                || node.SentGradientAngle != paint.GradientAngle
                || node.SentStripeWidth != paint.StripeWidth;
        if (gradientChanged)
        {
            SendGradient(index, first, in motion);
        }

        // Compared only for glass: field by field, the look of 108 bytes was most of this for every element.
        if (paint.IsGlass != node.SentIsGlass
            || (paint.IsGlass
                && (!SameBits(in node.SentGlass, in extras.Glass) || node.SentGlassText != extras.GlassText)))
        {
            SendGlass(index, in motion);
        }

        if (node.HasText || node.IsSpan || node.SentPathId != 0 || node.SentPlotId != 0)
        {
            SyncTextColor(index, in look, in motion);
        }

        node.SentFill = look.Fill;
        node.SentBorderColor = look.BorderColor;
        node.SentBorderWidth = look.BorderWidth;
        node.SentBorderSides = look.Sides;
        node.SentBorderLine = look.Line;
        node.SentRadius = radius;
        node.SentOpacity = look.Opacity;
        node.HasSentPaint = true;
        node.IsNew = false;
    }

    private Look LookOf(int index)
    {
        ref Node node = ref _nodes[index];
        ref PaintStyle paint = ref node.Paint;
        ref readonly PaintExtras extras = ref _extras[index];
        ColorF fill = paint.Fill;
        int state = index; // whose hover and press this element shows: its own, or with SharesHover its owner's
        if (paint.SharesHover)
        {
            state = node.Parent >= 0 ? FindUp(node.Parent, pressable: false) : -1;
        }

        bool pressed = state >= 0 && state == _pointer.Pressed;
        bool hovered = state >= 0 && (state == _pointer.Hovered || state == _pointer.Pressed || HoversInside(state));
        bool dragOver = index == _drag.Target;
        if (pressed && paint.HasPressedFill)
        {
            fill = paint.PressedFill;
        }
        else if (hovered && paint.HasHoverFill)
        {
            fill = paint.HoverFill;
        }

        if (dragOver && paint.HasDragOverFill)
        {
            fill = extras.DragOverFill;
        }

        ColorF borderColor = paint.BorderColor;
        float borderWidth = paint.BorderWidth;
        Vector4 sides = paint.BorderSides;
        if (dragOver && paint.HasDragOverBorder)
        {
            borderColor = extras.DragOverBorderColor;
            borderWidth = extras.DragOverBorderWidth >= 0 ? extras.DragOverBorderWidth : borderWidth;
            sides = paint.HasDragOverBorderSides ? extras.DragOverBorderSides : sides;
        }
        else if (hovered && paint.HasHoverBorder)
        {
            borderColor = extras.HoverBorderColor;
            borderWidth = extras.HoverBorderWidth >= 0 ? extras.HoverBorderWidth : borderWidth;
            sides = paint.HasHoverBorderSides ? extras.HoverBorderSides : sides;
        }

        if (node.Mirrors)
        {
            sides = new Vector4(sides.X, sides.W, sides.Z, sides.Y); // its start side is on the right
        }

        BorderLine line = paint.BorderLine;
        if (index == RingOwner(_focus.Node) && !_focus.IsQuiet && !IsListContainer(index) && !node.NoFocusRing)
        {
            // A field whose value is wrong keeps saying so while it has the focus, as it often does then: the ring is
            // the error's colour.
            bool invalid = node.Invalid || _nodes[_focus.Node].Invalid;
            borderColor = invalid ? _theme.Error : _theme.FocusRing;
            borderWidth = MathF.Max(2, borderWidth);
            sides = default; // the ring goes all the way round, solid
            line = BorderLine.Solid;
        }

        float opacity = node.OwnDisabled ? paint.Opacity * _theme.DisabledOpacity : paint.Opacity;
        if ((paint.ShowOnHover && !Revealed(index)) || (paint.HideOnHover && Revealed(index)))
        {
            opacity = 0;
        }

        return new Look(fill, borderColor, borderWidth, sides, line, opacity, hovered, pressed);
    }

    private PaintMotion MotionOf(int index, bool interaction, float opacity)
    {
        ref Node node = ref _nodes[index];
        ref PaintStyle paint = ref node.Paint;
        bool first = !node.HasSentPaint;
        // Hover, press and the focus ring ease on and off, unless the app turned motion off: then they change at once,
        // as the rest does, but where an element asks for motion with Animate.
        bool feedbackEases = interaction && Motion != MotionMode.Off;
        bool animate = !first && !_snapPaint && (_themeFade || node.Animated || feedbackEases);
        // The theme's spring is for movement; colours change on the quick interaction spring unless asked otherwise.
        SpringSpec spec;
        if (_themeFade)
        {
            spec = ThemeFade;
        }
        else if (node.OwnSpring)
        {
            spec = node.Spring;
        }
        else
        {
            spec = InteractionSpring;
        }

        SpringSpec opacitySpec = spec;
        if (interaction && !_themeFade)
        {
            // Hover and press move on these whatever the element's own spring, which is for its motion: a tree's rows
            // animate as they open, and hovered on that spring they lagged behind a table's.
            // Passed straight from one element to the next, feedback comes on quickly where the pointer is and goes
            // quickly where it was; from or to nothing, it eases on and off. A press shows at once.
            bool handover = paint.ShowOnHover || paint.HideOnHover ? _pointer.RevealPassed : _pointer.HoverPassed;
            bool on = index == _pointer.Hovered || ((paint.ShowOnHover || paint.HideOnHover) && opacity > 0);
            if (index == _pointer.Pressed)
            {
                animate = false;
            }

            if (!handover)
            {
                spec = FeedbackSoft;
                opacitySpec = FeedbackSoftOpacity;
            }
            else if (on)
            {
                spec = FeedbackIn;
                opacitySpec = FeedbackInOpacity;
            }
            else
            {
                spec = FeedbackFade;
                opacitySpec = FeedbackFadeOpacity;
            }

            if (paint.Feedback == FeedbackMotion.Instant)
            {
                animate = false;
            }
        }

        if (paint.Feedback == FeedbackMotion.Spring && !_themeFade)
        {
            // Any change to its paint, a press too, as a CSS transition moves it.
            animate = !first && !_snapPaint;
            spec = opacitySpec = _extras[index].FeedbackSpring;
        }

        return new PaintMotion(animate, spec, opacitySpec);
    }

    private void SendTransform(int index, in PaintMotion motion)
    {
        ref Node node = ref _nodes[index];
        ref readonly Transform2D paintTransform = ref node.Paint.Transform;
        var transform = new Vector4(
            paintTransform.TranslateX,
            paintTransform.TranslateY,
            paintTransform.ScaleX,
            paintTransform.ScaleY);
        SendPaint(index, VisualProperty.Transform, transform, in motion);
        var rotation = new Vector4(paintTransform.Rotate, paintTransform.OriginX, paintTransform.OriginY, 0);
        SendPaint(index, VisualProperty.Rotation, rotation, in motion);
        node.SentTransform = paintTransform;
    }

    private void SendShadow(int index, bool first, in BoxShadow shadow, in PaintMotion motion)
    {
        ref Node node = ref _nodes[index];
        // Fading a shadow in or out keeps its geometry: only the colour animates from or to transparent.
        BoxShadow geometry = shadow.IsNone && !first ? node.SentShadow : shadow;
        bool animShadow = motion.Animate && !node.SentShadow.IsNone;
        var shadowGeometry = new Vector4(geometry.OffsetX, geometry.OffsetY, geometry.Blur, geometry.Spread);
        SendPaint(index, VisualProperty.Shadow, shadowGeometry, animShadow, motion.Spring);
        SendPaint(index, VisualProperty.ShadowColor, shadow.Color.ToVector4(), in motion);
        node.SentShadow = shadow.IsNone ? default : shadow;
    }

    private void SendGradient(int index, bool first, in PaintMotion motion)
    {
        ref Node node = ref _nodes[index];
        ref PaintStyle paint = ref node.Paint;
        bool moves = motion.Animate && !first && node.SentGradient == paint.Gradient; // the same kind of gradient
        float radians = paint.GradientAngle * (MathF.PI / 180);
        var gradient = new Vector4(radians, (float)paint.Gradient, paint.StripeWidth, 0);
        SendPaint(index, VisualProperty.Gradient, gradient, moves, motion.Spring);
        SendPaint(index, VisualProperty.GradientColor, paint.GradientTo.ToVector4(), moves, motion.Spring);
        node.SentGradient = paint.Gradient;
        node.SentGradientTo = paint.GradientTo;
        node.SentGradientAngle = paint.GradientAngle;
        node.SentStripeWidth = paint.StripeWidth;
    }

    private void SendGlass(int index, in PaintMotion motion)
    {
        ref Node node = ref _nodes[index];
        ref PaintStyle paint = ref node.Paint;
        ref readonly PaintExtras extras = ref _extras[index];
        // The look is set at once; the tint is the fill, which animates.
        ref readonly GlassStyle glass = ref extras.Glass;
        var lens = new Vector4(glass.Blur, glass.Depth, glass.LensWidth, glass.Chroma);
        SendPaint(index, VisualProperty.Glass, lens);
        var look = new Vector4(glass.Saturation, glass.MinContrast, paint.IsGlass ? 1 : 0, glass.Magnify);
        SendPaint(index, VisualProperty.GlassLook, look);
        SendPaint(index, VisualProperty.GlassText, extras.GlassText.ToVector4());
        SendPaint(index, VisualProperty.GlassRim, glass.Rim.ToVector4());
        var surface = new Vector4(glass.Haze, glass.Texture, glass.TextureScale, glass.Grain);
        SendPaint(index, VisualProperty.GlassSurface, surface);
        node.SentIsGlass = paint.IsGlass;
        node.SentGlass = extras.Glass;
        node.SentGlassText = extras.GlassText;
    }

    // The colour of its text, its icon or its plot, a field's placeholder fainter.
    private void SyncTextColor(int index, in Look look, in PaintMotion motion)
    {
        ref Node node = ref _nodes[index];
        ref PaintStyle paint = ref node.Paint;
        ref readonly PaintExtras extras = ref _extras[index];
        ColorF ownTextColor = paint.TextColor;
        if (look.Pressed && paint.HasPressedTextColor)
        {
            ownTextColor = extras.PressedTextColor;
        }
        else if (look.Hovered && paint.HasHoverTextColor)
        {
            ownTextColor = extras.HoverTextColor;
        }

        ColorF textColor = node.ShowsPlaceholder
            ? ownTextColor with { A = ownTextColor.A * Ui<TMsg>.PlaceholderAlpha }
            : ownTextColor;
        if (!node.HasSentTextColor || node.SentTextColor != textColor)
        {
            bool animate = motion.Animate && node.HasSentTextColor;
            SendPaint(index, VisualProperty.TextColor, textColor.ToVector4(), animate, motion.Spring);
            node.SentTextColor = textColor;
            node.HasSentTextColor = true;
        }
    }

    private void SendPaint(int node, VisualProperty property, Vector4 value) =>
        Send(CompositorCommand.Set(node + 1, property, value, Now));

    private void SendPaint(int node, VisualProperty property, Vector4 value, in PaintMotion motion) =>
        SendPaint(node, property, value, motion.Animate, motion.Spring);

    private void SendPaint(int node, VisualProperty property, Vector4 value, bool animate, in SpringSpec spec) =>
        Send(animate
            ? CompositorCommand.Animate(node + 1, property, value, spec, Now)
            : CompositorCommand.Set(node + 1, property, value, Now));
}
