using System.Numerics;
using CushtyUI.Motion;

namespace CushtyUI;

// How an element moves: the spring its changes take, its transform, a spin, bounce or other loop, and a morph
// from the element it replaces.
public readonly partial struct Element<TMsg> where TMsg : struct
{
    /// <summary>
    /// Changes to this element's paint (fill, colours, opacity) and transform, hover and press included, move on
    /// <paramref name="spring"/> rather than CushtyUI's own curves; its layout doesn't. For a native control's own
    /// transition, as libadwaita's 200 ms on a window control's circle.
    /// </summary>
    public Element<TMsg> PaintSpring(SpringSpec spring)
    {
        Desc.Paint.Feedback = FeedbackMotion.Spring;
        ExtrasPart.FeedbackSpring = spring;
        return this;
    }

    // Transforms: drawn only, never laid out. The element and everything inside it move, scale and turn
    // together; hit testing, sliders, text fields and selection follow. They animate with the element's spring.

    /// <summary>Moves the element by (x, y) logical px after layout.</summary>
    public Element<TMsg> Translate(float x, float y)
    {
        return Transform(OwnTransform with { TranslateX = x, TranslateY = y });
    }

    /// <summary>Scales the element about its transform origin (the centre by default).</summary>
    public Element<TMsg> Scale(float scale)
    {
        return Scale(scale, scale);
    }

    /// <summary>Draws it larger or smaller about its middle. Its place in the layout stays.</summary>
    public Element<TMsg> Scale(float scaleX, float scaleY)
    {
        return Transform(OwnTransform with { ScaleX = scaleX, ScaleY = scaleY });
    }

    /// <summary>Rotates the element clockwise by <paramref name="degrees"/> about its transform origin.</summary>
    public Element<TMsg> Rotate(float degrees)
    {
        return Transform(OwnTransform with { Rotate = degrees });
    }

    /// <summary>
    /// Turns the element and what is in it a full turn every <paramref name="secondsPerTurn"/>, run by the compositor
    /// (the app is not woken). Like <c>Spinner</c>, it draws frames only while it is on screen.
    /// With <paramref name="turning"/> false it stops where it is and draws nothing more, and turning again goes on
    /// from there, as a change of speed does: a picture that turns while music plays. Starting or stopping a spin
    /// with <c>Spin</c> and no <c>Spin</c> instead makes it a new element, as a button becoming a spinner is.
    /// </summary>
    public Element<TMsg> Spin(float secondsPerTurn, bool turning = true)
    {
        float period = MathF.Max(0.05f, secondsPerTurn);
        MotionPart.Loop = new Vector4((float)Compositing.LoopKind.Spin, period, turning ? 0 : 1, 0);
        return this;
    }

    /// <summary>
    /// Lifts the element by <paramref name="height"/> of its own height and sets it down again once every
    /// <paramref name="period"/> seconds, <paramref name="delay"/> of a period late (typing dots take turns with
    /// delays 0, 0.15 and 0.3). Run by the compositor, like <see cref="Spin"/>: the app is not woken.
    /// </summary>
    public Element<TMsg> Bounce(float period, float height = 0.8f, float delay = 0)
    {
        MotionPart.Loop = new Vector4((float)Compositing.LoopKind.Bounce, MathF.Max(0.05f, period), delay, height);
        return this;
    }

    /// <summary>
    /// The point scaling and rotation are about, as fractions of the element's size: (0, 0) top left, (0.5, 0.5) the
    /// centre (default).
    /// </summary>
    public Element<TMsg> TransformOrigin(float x, float y)
    {
        return Transform(OwnTransform with { OriginX = x, OriginY = y });
    }

    /// <summary>Draws it moved, turned or scaled. Its place in the layout stays.</summary>
    public Element<TMsg> Transform(in Transform2D transform)
    {
        if (Desc.Paint.HasTransform || transform != Transform2D.Identity)
        {
            Desc.Paint.HasTransform = true;
            ExtrasPart.Transform = transform;
        }

        return this;
    }

    private Transform2D OwnTransform =>
        Desc.Paint.HasTransform ? _ui.Extras[Desc.Extras].Transform : Transform2D.Identity;

    /// <summary>
    /// Gives the element a morph key. When an element with a morph key goes and another with the same key comes in
    /// the same update, the new one starts at the old one's place, size, corner radius and fill and springs to its
    /// own (on its <c>Animate</c> spring, or <see cref="ElementTree{TMsg}.MorphSpring"/>); the old one's contents
    /// fade out over it and the new one's fade in. The two can be anywhere in the tree. Without a match, the
    /// element just comes or goes.
    /// </summary>
    public Element<TMsg> Morph(ElementId key)
    {
        Desc.Paint.Morph = key.Value;
        return this;
    }

    internal Element<TMsg> SetMorph(long key)
    {
        Desc.Paint.Morph = key;
        return this;
    }

    /// <summary>
    /// How the element replaces the one with the same morph key (see <c>Morph</c>), in place of the
    /// default morph: the old one leaves with all it holds as the new one comes, by a fade, a slide, a push or a zoom.
    /// Give it to both (the new one's decides) and give their parent <c>Clip</c>, so neither moves over what is
    /// beside them. With reduced motion, or when nothing animates, the new one is there at once.
    /// </summary>
    public Element<TMsg> Transition(in Transition transition)
    {
        MotionPart.Transition = transition;
        return this;
    }

    /// <summary>
    /// Attaches a compositor-driven looping animation (<see cref="Compositing.LoopKind"/>) that runs on the GPU without
    /// waking the app thread. Only draws frames while the element is on screen. A text's
    /// <c>.Loop(LoopKind.Shimmer, 2)</c> runs a light through its glyphs.
    /// </summary>
    public Element<TMsg> Loop(Compositing.LoopKind kind, float period, float from = 0, float span = 0)
    {
        MotionPart.Loop = new Vector4((float)kind, period, from, span);
        return this;
    }

    /// <summary>
    /// Changes to this element's bounds and paint (from re-render or re-layout) spring to their new values on
    /// <paramref name="spring"/>, and so do its descendants'. Every element already moves on the theme's spring
    /// (see <see cref="ElementTree{TMsg}.Motion"/>); this picks another spring, or brings motion back inside a
    /// <see cref="Snap"/>. It also holds while the pointer drags, which otherwise snaps what moves.
    /// </summary>
    public Element<TMsg> Animate(in SpringSpec spring)
    {
        MotionPart.Spring = spring;
        MotionPart.Animated = true;
        MotionPart.Snap = false;
        return this;
    }

    /// <summary>
    /// Changes to this element's bounds and paint, and its descendants', take effect at once instead of
    /// springing. For content that follows something live (a ticking value, a chart fed every frame). An
    /// <see cref="Animate"/> inside brings motion back for that part.
    /// </summary>
    public Element<TMsg> Snap()
    {
        MotionPart.Snap = true;
        MotionPart.Animated = false;
        return this;
    }
}
