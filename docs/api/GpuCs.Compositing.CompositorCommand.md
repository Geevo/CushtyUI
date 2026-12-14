# CompositorCommand

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Compositing](GpuCs.Compositing.md). Struct: One compact, blittable message from the application side to the presentation side. Commands are stamped with `CompositorCommand.Time` on the shared `AnimationClock` so a retarget begins at the instant the app asked for it, not whenever the next frame runs.

- `long InputTimestamp`: Stopwatch timestamp of the input event that caused this command, or 0.
- `CommandKind Kind`
- `VisualProperty Property`
- `float SpringBounce`
- `float SpringDuration`
- `double Time`
- `Vector4 Value`
- `int VisualId`
- `static CompositorCommand Animate(int id, VisualProperty property, Vector4 value, in SpringSpec spring, double time)`
- `static CompositorCommand Background(ColorF color, double time, in SpringSpec spring = default(SpringSpec))`: The window's background; with a spring it moves there (a theme fade), without one it is set at once.
- `static CompositorCommand BoundsFollow(int id, int parent, float dx, float dy, double time)`: See `CommandKind.BoundsFollow`.
- `static CompositorCommand BoundsShift(int id, float dx, float dy, double time)`: See `CommandKind.BoundsShift`.
- `static CompositorCommand Caret(int id, float x, float top, float height, double time)`
- `static CompositorCommand Chrome(ChromeColor which, ColorF color, double time, in SpringSpec spring = default(SpringSpec))`
- `static CompositorCommand ClearDecorations(int id, double time)`
- `static CompositorCommand Clip(int id, int clipVisualId, double time, bool unclipped = false, bool passThrough = false, bool noHit = false)`: Sets the visual's clipping/scrolling ancestor. With `unclipped` it moves with that ancestor's scroll offset but is not clipped by it (a popup anchored inside a scroll container).
- `static CompositorCommand Create(int id, double time)`
- `static CompositorCommand Decoration(int id, CommandKind kind, RectF rect, double time)`
- `static CompositorCommand Glyph(int id, uint glyph, float x, float y, double time, int ink = -1)`: One glyph of a text visual's run, in its text colour or, given `ink` (0xRRGGBB), its own, as opaque as the text colour.
- `static CompositorCommand Image(int id, int imageId, ImageFit fit, int version, double time)`
- `static CompositorCommand Loop(int id, LoopKind kind, float period, double time, float from = 0, float span = 0)`
- `static CompositorCommand NoScroll(int id, double time)`: The visual no longer scrolls (its element went from `Scroll()` to none, or to `ScrollsItself()`): its offset goes back to the start and its extent, bars and gutter go.
- `static CompositorCommand Order(int id, int order, double time)`
- `static CompositorCommand Path(int id, int pathId, double time)`
- `static CompositorCommand Rect(int id, CommandKind kind, float x, float y, float width, float height, double time)`: One of the rectangles started by `Rects`: `kind` is BoxRect, LineRect, SelectRect or SpellRect.
- `static CompositorCommand Rects(int id, int count, double time)`
- `static CompositorCommand Remove(int id, double time)`
- `static CompositorCommand Retire(int id, double time)`
- `static CompositorCommand Retire(int id, double time, in SpringSpec fade, bool fadeOut)`: Retires a visual and what it places, as `Retire`, but leaving on its own terms: it fades out on `fade` (a zero duration: at once) or, when `fadeOut` is false, keeps its opacity. Either way it goes once its opacity and its transform have settled (send the transform it leaves on first).
- `static CompositorCommand Reveal(int id, RectF contentRect, double time, bool centred = false)`
- `static CompositorCommand Scroll(int id, float dx, float dy, double time)`
- `static CompositorCommand ScrollExtent(int id, float contentWidth, float contentHeight, double time, float scrollbar = 0, bool stickToEnd = false)`
- `static CompositorCommand ScrollFollow(int id, int scrollerId, double time, ScrollFollowMode mode = Children, float start = 0, float end = 0)`: The visual's children also move with the sideways scroll of `scrollerId` (0: none), or, by `mode`, it is held still against that scroll or clipped to what is between the columns held still at the start (ending at x `start` as laid out) and at the end (from `end`).
- `static CompositorCommand ScrollRange(int id, double origin, double document, double time)`: See `CommandKind.SetScrollRange`.
- `static CompositorCommand ScrollShift(int id, float dx, float dy, double time)`: See `CommandKind.ScrollShift`.
- `static CompositorCommand ScrollTo(int id, float x, float y, ScrollToMode mode, double time, bool dragging = false)`: See `CommandKind.ScrollTo`; pass NaN for an axis to leave it alone.
- `static CompositorCommand ScrollWithin(int id, float dx, float dy, double time)`: Scrolls only this container, within its range: what is left at its end isn't passed to the ones around it, nor pulled past the edge (a drag held at a list's edge).
- `static CompositorCommand Set(int id, VisualProperty property, Vector4 value, double time)`
- `static CompositorCommand Squiggle(int id, float x, float y, float width, double time, int ink = -1)`: A wavy line under text, `width` long from (`x`, `y`): in the window's spelling colour, or given `ink` (0xRRGGBB) its own.
- `static CompositorCommand Text(int id, int glyphCount, int font, float size, double time, bool clip = false)`
- `static CompositorCommand Trim()`: See `CommandKind.Trim`.
- `static CompositorCommand Viewport(int pixelWidth, int pixelHeight, float scale, double time, int inset = 0)`: Viewport in physical pixels (x, y) and DPI scale (z). `inset` (w) is the physical px of transparent margin round the window on each side, part of the surface, where a window with its own frame draws its shadow: the surface is the window plus twice the inset.
- `static CompositorCommand WindowActive(bool active, double time)`: The window gained or lost focus: a frame of its own fades its shadow as the desktop's frames do.
- `static CompositorCommand WindowHidden(bool hidden, double time)`
