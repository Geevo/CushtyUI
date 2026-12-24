using CushtyUI.Motion;

namespace CushtyUI;

/// <summary>How an element that replaces another under the same morph key takes its place.</summary>
public enum TransitionKind : byte
{
    /// <summary>
    /// The new element's box springs from where the old one was; their contents cross-fade. The default.
    /// </summary>
    Morph,
    /// <summary>The new one is there at once and the old one is gone.</summary>
    None,
    /// <summary>The old one fades out as the new one fades in, in place.</summary>
    Fade,
    /// <summary>
    /// The new one slides a short way in from an edge as it fades in; the old one slides on and fades out.
    /// </summary>
    Slide,
    /// <summary>
    /// The new one comes in from beyond an edge and pushes the old one out past the other, with no fade.
    /// </summary>
    Push,
    /// <summary>
    /// The new one grows into place as it fades in and the old one grows on and fades out (or both shrink).
    /// </summary>
    Zoom,
}

/// <summary>
/// The edge an element comes in from: its end (the right, or the left in a language written right to left), its start,
/// the bottom or the top.
/// </summary>
public enum TransitionEdge : byte
{
    /// <summary>From where reading ends: the right in English.</summary>
    End,
    /// <summary>From where reading starts: the left in English.</summary>
    Start,
    /// <summary>From the bottom.</summary>
    Bottom,
    /// <summary>From the top.</summary>
    Top,
}

/// <summary>
/// How an element with a morph key replaces the one it matches, such as a page replacing the last. Give it with
/// <c>Element.Transition</c> on both, beside <c>Morph</c>, and give their parent <c>Clip</c> so nothing slides over
/// what is next to them.
/// </summary>
public readonly record struct Transition(
    TransitionKind Kind,
    TransitionEdge From = TransitionEdge.End,
    float Distance = 0,
    SpringSpec Spring = default,
    bool Inward = true)
{
    /// <summary>
    /// How far <see cref="TransitionKind.Slide"/> moves when <see cref="Distance"/> is 0 (logical px).
    /// </summary>
    public const float SlideDistance = 40;

    /// <summary>How much <see cref="TransitionKind.Zoom"/> scales the element it starts or ends at.</summary>
    public const float ZoomScale = 0.06f;

    /// <summary>The spring when <see cref="Spring"/> is left unset.</summary>
    public static readonly SpringSpec DefaultSpring = new(0.4, 0);

    /// <summary>
    /// The spring <see cref="TransitionKind.Push"/> uses when <see cref="Spring"/> is left unset: longer, as it goes
    /// further.
    /// </summary>
    public static readonly SpringSpec PushSpring = new(0.5, 0);

    /// <inheritdoc cref="TransitionKind.Morph"/>
    public static Transition Morph => new(TransitionKind.Morph);
    /// <inheritdoc cref="TransitionKind.None"/>
    public static Transition None => new(TransitionKind.None);
    /// <inheritdoc cref="TransitionKind.Fade"/>
    public static Transition Fade(SpringSpec spring = default) => new(TransitionKind.Fade, Spring: spring);
    /// <inheritdoc cref="TransitionKind.Slide"/>
    public static Transition Slide(TransitionEdge from, float distance = 0, SpringSpec spring = default) =>
        new(TransitionKind.Slide, from, distance, spring);
    /// <inheritdoc cref="TransitionKind.Push"/>
    public static Transition Push(TransitionEdge from, SpringSpec spring = default) =>
        new(TransitionKind.Push, from, Spring: spring);
    /// <summary>
    /// Inward: the new one grows into place from a little smaller; outward: it shrinks into place from a little larger.
    /// </summary>
    public static Transition Zoom(bool inward = true, SpringSpec spring = default) =>
        new(TransitionKind.Zoom, Spring: spring, Inward: inward);

    internal SpringSpec SpringOrDefault
    {
        get
        {
            if (Spring.Duration > 0)
            {
                return Spring;
            }

            return Kind == TransitionKind.Push ? PushSpring : DefaultSpring;
        }
    }
}
