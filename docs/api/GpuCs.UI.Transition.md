# Transition

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Readonly struct: How an element with a morph key replaces the one it matches, such as a page replacing the last. Give it with `Element.Transition` on both, beside `Morph`, and give their parent `Clip` so nothing slides over what is next to them.

- `Transition(TransitionKind Kind, TransitionEdge From = Right, float Distance = 0, SpringSpec Spring = default(SpringSpec), bool Inward = true)`: How an element with a morph key replaces the one it matches, such as a page replacing the last. Give it with `Element.Transition` on both, beside `Morph`, and give their parent `Clip` so nothing slides over what is next to them.
- `static SpringSpec DefaultSpring`: The spring when `Transition.Spring` is left unset.
- `float Distance { get; init; }`
- `TransitionEdge From { get; init; }`
- `bool Inward { get; init; }`
- `TransitionKind Kind { get; init; }`
- `static Transition Morph { get; }`
- `static Transition None { get; }`
- `static SpringSpec PushSpring`: The spring `TransitionKind.Push` uses when `Transition.Spring` is left unset: longer, as it goes further.
- `static float SlideDistance = 40`: How far `TransitionKind.Slide` moves when `Transition.Distance` is 0 (logical px).
- `SpringSpec Spring { get; init; }`
- `static float ZoomScale = 0.06`: How much `TransitionKind.Zoom` scales the element it starts or ends at.
- `void Deconstruct(out TransitionKind Kind, out TransitionEdge From, out float Distance, out SpringSpec Spring, out bool Inward)`
- `static Transition Fade(SpringSpec spring = default(SpringSpec))`
- `static Transition Push(TransitionEdge from, SpringSpec spring = default(SpringSpec))`
- `static Transition Slide(TransitionEdge from, float distance = 0, SpringSpec spring = default(SpringSpec))`
- `static Transition Zoom(bool inward = true, SpringSpec spring = default(SpringSpec))`: Inward: the new one grows into place from a little smaller; outward: it shrinks into place from a little larger.
