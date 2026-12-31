using System.Numerics;
using System.Runtime.InteropServices;
using CushtyUI.Motion;
using CushtyUI.Text;

namespace CushtyUI.Compositing;

internal enum CommandKind : byte
{
    CreateVisual,
    RemoveVisual,
    SetProperty,
    SetViewport,
    SetBackground,
    /// <summary>Sets the paint order key (Value.X); lower paints first. Visuals default to creation order.</summary>
    SetOrder,
    /// <summary>
    /// Value.X = visual id of the nearest clipping/scrolling ancestor (0 = none). Bounds are relative to its content.
    /// </summary>
    SetClip,
    /// <summary>
    /// Starts a new glyph run: Value = (glyph count, font id, font size, 1 = clip the run to the visual's own bounds).
    /// Followed by that many glyphs, in <see cref="TextGlyphs"/> and <see cref="TextGlyph"/>.
    /// </summary>
    SetText,
    /// <summary>
    /// One glyph of the current run: Value = (glyph id, x, baseline y) relative to the visual's origin.
    /// </summary>
    TextGlyph,
    /// <summary>
    /// Up to <see cref="CompositorCommand.MaxGlyphs"/> glyphs of the current run on one baseline, in the text's
    /// colour, packed: made by <see cref="CompositorCommand.Glyphs"/>. A page of text is mostly these, and one
    /// command a glyph was most of what a page sent.
    /// </summary>
    TextGlyphs,
    /// <summary>
    /// Makes the visual a scroll container: Value = (content width, content height, scrollbar thickness; 0 = no bars,
    /// 1 to stay at the end: scrolled to the bottom when the content grows, it scrolls on to the new bottom).
    /// </summary>
    SetScrollExtent,
    /// <summary>
    /// Wheel/trackpad input: Value = (dx, dy) in logical px. Applied with rubber-banding on the render thread.
    /// </summary>
    ScrollBy,
    /// <summary>Scrolls the container just enough to show Value (x, y, w, h, relative to its content).</summary>
    ScrollIntoView,
    /// <summary>
    /// As <see cref="ScrollIntoView"/>, but an area out of view is scrolled to the middle of the view rather than to
    /// its nearer edge (a row type-ahead lands on); one already in view stays where it is.
    /// </summary>
    ScrollIntoViewCentred,
    /// <summary>
    /// Scrolls down or up to show a part whose place is an estimate until it's measured: Value = (y, height, 1 to put
    /// it in the middle, 1 at the start). Sent again, with 0, as that place becomes known, it goes on there from where
    /// it is, unless the container has been scrolled otherwise since.
    /// </summary>
    SeekScroll,
    /// <summary>
    /// Scrolls to a position: Value = (x, y, <see cref="ScrollToMode"/>, 1 while a scrollbar is being dragged).
    /// NaN leaves that axis alone; the result is clamped to the content (never overscrolls).
    /// </summary>
    ScrollTo,
    /// <summary>
    /// The text caret: Value = (x, top, height) relative to the visual; height 0 hides it. There is one
    /// caret: setting it on another visual moves it. It blinks on the render thread, restarting at
    /// <see cref="CompositorCommand.Time"/>.
    /// </summary>
    SetCaret,
    /// <summary>Clears the visual's text decorations (one visual has them at a time: the focused field).</summary>
    ClearDecorations,
    /// <summary>A selection highlight behind the visual's text: Value = (x, y, w, h) relative to the visual.</summary>
    Highlight,
    /// <summary>
    /// An underline over the visual's text (IME composition): Value = (x, y, w, h) relative to the visual.
    /// </summary>
    Underline,
    /// <summary>
    /// Closes a popup with a fade: the visual and every visual clipped under it leave the id space at once
    /// (the ids can be reused straight away) and keep painting until the fade settles, then are removed.
    /// </summary>
    RetireVisual,
    /// <summary>
    /// Draws an image in the visual: Value = (<see cref="Imaging.ImageSource.Id"/>, <see cref="Imaging.ImageFit"/>,
    /// a version that changes when the image finishes loading, 1 to show its pixels when enlarged). Id 0 removes it.
    /// It paints above the fill, below text.
    /// </summary>
    SetImage,
    /// <summary>Take this visual's next GPU drawing from the window's queue of surface updates.</summary>
    SetSurface,
    /// <summary>
    /// Draws a vector path in the visual's text colour: Value.X = <see cref="Imaging.VectorPath.Id"/> (0 removes
    /// it). Its view box is fitted into the visual (aspect kept, centred). It paints above the fill and any image.
    /// </summary>
    SetPath,
    /// <summary>
    /// Replaces the visual's text rectangles: Value.X = count, followed by that many <see cref="BoxRect"/>,
    /// <see cref="LineRect"/> and <see cref="SelectRect"/>. Each is Value = (x, y, w, h) relative to the visual.
    /// </summary>
    SetRects,
    /// <summary>
    /// A piece of the visual's box (a span's part of one line): with any of these the visual's fill and border are
    /// drawn in each piece instead of its bounds, and it is hit only inside them.
    /// </summary>
    BoxRect,
    /// <summary>A line drawn over the visual's text in its text colour (underline, strikethrough).</summary>
    LineRect,
    /// <summary>A selection highlight drawn behind the visual's text.</summary>
    SelectRect,
    /// <summary>
    /// A wavy line under a misspelled word, over the visual's text: Value = (x, y, w, h), the line's box.
    /// </summary>
    SpellRect,
    /// <summary>One of the window's own colours (<see cref="ChromeColor"/> in VisualId): Value = r, g, b, a.</summary>
    SetChromeColor,
    /// <summary>
    /// A looping motion on the visual, sampled from the clock on the render thread: <see cref="LoopKind"/> in
    /// Value.X, the period in seconds in Value.Y; a slide moves from Value.Z to Value.Z + Value.W of the visual's
    /// own width; a bounce lifts it by Value.W of its own height, Value.Z of a period late. Drawn frames continue only
    /// while a looping visual is drawn. Kind None stops it.
    /// </summary>
    SetLoop,
    /// <summary>
    /// The window is hidden or minimised (Value.X = 1) or shown again (0): looping motion draws no frames while hidden.
    /// </summary>
    SetWindowHidden,
    /// <summary>
    /// The screen is locked (Value.X = 1) or unlocked (0). Apart from <see cref="SetWindowHidden"/>, as a window can be
    /// resized or restored behind the lock screen, which shows it but not to anyone.
    /// </summary>
    SetScreenLocked,
    /// <summary>
    /// The desktop shows through the window, blurred by the system, where the app draws nothing (Value.X 1).
    /// </summary>
    SetWindowBlurred,
    /// <summary>
    /// The visual and the sideways scroll of the scroller with visual id Value.X (0 stops it), as
    /// <see cref="ScrollFollowMode"/> Value.Y says: its children follow it (a table's header moving with its body),
    /// it stays put (a pinned column), or it is clipped to between x Value.Z and Value.W as laid out, the edges of
    /// the columns pinned at the start and at the end.
    /// </summary>
    SetScrollFollow,
    /// <summary>The visual is drawn in by the system (a web page) when Value.X isn't 0: see
    /// <see cref="Scene.HolePrimitive"/>.</summary>
    SetHole,
    /// <summary>
    /// A find match highlighted behind the visual's text, in <see cref="ChromeColor.Match"/>; two over each other for
    /// the current one.
    /// </summary>
    MatchRect,
    /// <summary>
    /// Starts a plot's points in the visual's rectangles (after <see cref="SetRects"/>): Value = (line width in logical
    /// px, the area's opacity under the line, 1 where the area is even, 0). The line is drawn in the text colour.
    /// </summary>
    PlotStyle,
    /// <summary>
    /// One point of a plot, in order: Value = (x, y, 0, 0), 0 to 1 across and up the visual. NaN y: a gap.
    /// </summary>
    PlotPoint,
    /// <summary>
    /// Content moved inside a scroll container (rows loaded above, a row above the view resized): moves the offset by
    /// Value = (dx, dy) at once, keeping any scroll in progress, so what is in view stays where it is.
    /// </summary>
    ScrollShift,
    /// <summary>
    /// What the visual is in or marks jumped (moved at once, not on a spring): moves the visual by Value = (dx, dy)
    /// and resizes it by (dwidth, dheight) at once, keeping any move of its own in progress, so it goes with it.
    /// </summary>
    BoundsShift,
    /// <summary>
    /// What the visual is in moves on a spring and the visual keeps its place in it: its position goes on that
    /// spring, Value = (the visual it's in, dx, dy from that one's corner), after its bounds are set.
    /// </summary>
    BoundsFollow,
    /// <summary>Whether the window has focus (Value.X 1 or 0), for the shadow of a frame of its own.</summary>
    SetWindowActive,
    /// <summary>
    /// A scroll container showing part of a longer document (a list of millions of rows laid out from an origin near
    /// the view): Value = (where its content starts in the document, the document's height; 0 for none), so its
    /// scrollbar is the whole document's.
    /// </summary>
    SetScrollRange,
    /// <summary>
    /// The app is at rest: what grew for a busier moment (visuals, their springs, glyph runs) shrinks to what is
    /// shown now, and the renderer's buffers with it. Nothing on screen changes.
    /// </summary>
    Trim,
    /// <summary>
    /// A selection behind the visual's text while it hasn't the focus (a field whose find box has it), in the
    /// selection's colour at half its strength.
    /// </summary>
    InactiveSelectRect,
    /// <summary>
    /// A picture of the visual as the next frame shows it, answered through <see cref="PictureRequests"/>.
    /// </summary>
    TakePicture,
}

/// <summary>How a visual goes with another's sideways scroll (<see cref="CommandKind.SetScrollFollow"/>).</summary>
public enum ScrollFollowMode : byte
{
    /// <summary>Its children move with it, as the scroller's own do: a table's header over its body.</summary>
    Children,
    /// <summary>It stays at the scroller's start however far that scrolls: a column pinned at the start.</summary>
    PinStart,
    /// <summary>It stays at the scroller's end: a column pinned at the end.</summary>
    PinEnd,
    /// <summary>It scrolls, clipped to between the columns pinned at the start and those at the end.</summary>
    Under,
    /// <summary>
    /// Down the scroller's other axis: it scrolls until it reaches the scroller's top (the first limit, how far down
    /// the content it's laid out), is held there, and goes on once it has been held as far as the second limit (its
    /// section's end): a group's header.
    /// </summary>
    Sticky,
}

/// <summary>
/// A movement an element repeats by itself, <c>.Loop(kind, period)</c>, drawn without the page rendering.
/// </summary>
public enum LoopKind : byte
{
    /// <summary>No movement.</summary>
    None,
    /// <summary>Turns round its centre, once a period: a spinner.</summary>
    Spin,
    /// <summary>
    /// Moves sideways once a period, easing in and out, from <c>from</c> to <c>from + span</c> of its own width: the
    /// bar of a progress whose end isn't known.
    /// </summary>
    Slide,
    /// <summary>Hops up and back down, then waits for the period to end: typing dots.</summary>
    Bounce,
    /// <summary>Across the window from its left edge to its right at a steady pace, then a rest of the period's
    /// length; at the same place on every visual sweeping at once, so a skeleton's blocks shimmer as one.</summary>
    Sweep,

    /// <summary>
    /// A light through a text's glyphs, left to right once a period: the glyphs under it at the text's colour, the
    /// rest faded to <c>from</c> of it (0.45 when 0), for "Working…" or "Thinking". It doesn't move the text.
    /// </summary>
    Shimmer,
}

/// <summary>Colours the compositor draws itself, set from the window's theme.</summary>
internal enum ChromeColor : byte
{
    Selection, Scrollbar, ScrollbarActive, SpellError, Match,
    /// <summary>The theme's text: a frame of the window's own mixes its outline from it and the background.</summary>
    WindowText,
    /// <summary>A scrollbar thumb with the pointer over its bar, when the theme widens or lights it.</summary>
    ScrollbarHover,
    /// <summary>What the window has over the blurred desktop, where the app draws nothing.</summary>
    DesktopTint,
}

internal enum ScrollToMode : byte
{
    /// <summary>Jump there (direct manipulation: scrollbar dragging).</summary>
    Snap,
    /// <summary>Animate there with the scroll spring (Home, End).</summary>
    Animate,
    /// <summary>Animate by (x, y) from the current target (PageUp/PageDown, arrow keys).</summary>
    AnimateBy,
    /// <summary>Stop where it is drawn now, both axes, the amounts unused (a touch on a fling).</summary>
    Hold,
}

/// <summary>Animatable property groups of a visual. Each maps to 1–4 scalar spring channels.</summary>
internal enum VisualProperty : byte
{
    /// <summary>x, y, width, height (logical px).</summary>
    Bounds,
    /// <summary>r, g, b, a.</summary>
    Fill,
    /// <summary>Uniform corner radius in x.</summary>
    CornerRadius,
    /// <summary>Opacity in x.</summary>
    Opacity,
    /// <summary>Border width in x.</summary>
    BorderWidth,
    /// <summary>r, g, b, a.</summary>
    BorderColor,
    /// <summary>r, g, b, a of the visual's glyph run.</summary>
    TextColor,
    /// <summary>Scroll offset x, y of a scroll container (logical px).</summary>
    ScrollOffset,
    /// <summary>
    /// x = 1: the visual and what it holds are clipped to its bounds while they spring, so an element growing into
    /// its place from no height is uncovered as what follows it makes room, not drawn under it. Dropped once they
    /// settle. Set at once.
    /// </summary>
    Reveal,
    /// <summary>
    /// A text field's line numbers: x glyphs at the end of its run go down with its scroll but not across, and what
    /// does scroll across (its text, caret and marks) is clipped short of y logical px from its left, the gutter they
    /// stay in. x = 0: none. Set at once.
    /// </summary>
    PinnedGlyphs,
    /// <summary>Drop shadow geometry: offset x, offset y, blur radius, spread (logical px).</summary>
    Shadow,
    /// <summary>Drop shadow r, g, b, a (alpha 0 = none).</summary>
    ShadowColor,
    /// <summary>
    /// Gradient: angle in radians in x (animated); kind in y (<see cref="CushtyUI.GradientKind"/>, set at once).
    /// </summary>
    Gradient,
    /// <summary>The gradient's end colour r, g, b, a; the fill is its start.</summary>
    GradientColor,
    /// <summary>
    /// Trailing bounds x, y, width, height (logical px), usually on a slower spring than <see cref="Bounds"/>. The
    /// visual is drawn over both rects, so the edge that leads moves on the bounds' spring and the one that trails
    /// on this one's: it stretches as it moves and catches up.
    /// </summary>
    BoundsTrail,
    /// <summary>
    /// A scroll container's bar with the pointer over it: x = 1 over it and 0 not (animated), y the thickness its
    /// thumb grows to (logical px; 0 or less keeps its own). The thumb's colour moves to
    /// <see cref="ChromeColor.ScrollbarHover"/> with it.
    /// </summary>
    ScrollbarHover,
    /// <summary>
    /// The strip a scroll container keeps for its bars, right in x and bottom in y (logical px): its content is clipped
    /// short of it. Set at once.
    /// </summary>
    ScrollGutter,
    /// <summary>
    /// Drawn transform: translate x, y (logical px), scale x, y. With any transform the visual places what is under it.
    /// </summary>
    Transform,
    /// <summary>
    /// Drawn rotation in x (degrees, clockwise, animated); transform origin in y, z (fractions of the size, set at
    /// once).
    /// </summary>
    Rotation,
    /// <summary>
    /// Glass lens: blur, depth, lens width (logical px), chroma split. Set at once; the tint is the fill.
    /// </summary>
    Glass,
    /// <summary>Glass: saturation x, minimum contrast y, z = 1 drawn as glass (0 not), magnification w.</summary>
    GlassLook,
    /// <summary>Glass: r, g, b, a of the text on it (for the contrast minimum).</summary>
    GlassText,
    /// <summary>Glass: r, g, b of the rim light, its strength in a.</summary>
    GlassRim,
    /// <summary>Glass: haze in x, texture strength in y, texture scale in z, grain in w.</summary>
    GlassSurface,
    /// <summary>
    /// Liquid: x &gt; 0 makes the visual a liquid group with that blend distance (logical px); y is the group a member
    /// belongs to (its visual id, as the float's bits; 0 = none). Set at once. A group draws its members' boxes as one
    /// shape (<see cref="Scene.QuadPrimitive.KindLiquid"/>), as glass when the group is glass.
    /// </summary>
    Liquid,
    /// <summary>
    /// Border sides: each side's share of the border width (top, right, bottom, left; all 0 = every side whole), and
    /// the line in <see cref="Vector4"/> order after them is sent as <see cref="BorderLine"/>. Set at once.
    /// </summary>
    BorderSides,

    /// <summary>The border's line in x (<c>BorderLine</c>). Set at once.</summary>
    BorderLine,
}

/// <summary>
/// One compact, blittable message from the application side to the presentation side.
/// Commands are stamped with <see cref="Time"/> on the shared <see cref="AnimationClock"/> so a
/// retarget begins at the instant the app asked for it, not whenever the next frame runs.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct CompositorCommand
{
    public Vector4 Value;
    public double Time;
    /// <summary>Stopwatch timestamp of the input event that caused this command, or 0.</summary>
    public long InputTimestamp;
    public int VisualId;
    public float SpringDuration; // 0 = snap, no animation
    public float SpringBounce;
    public CommandKind Kind;
    public VisualProperty Property;
    /// <summary>How many glyphs a <see cref="CommandKind.TextGlyphs"/> holds.</summary>
    public byte GlyphCount;

    public static CompositorCommand Create(int id, double time) =>
        new() { Kind = CommandKind.CreateVisual, VisualId = id, Time = time };

    public static CompositorCommand Remove(int id, double time) =>
        new() { Kind = CommandKind.RemoveVisual, VisualId = id, Time = time };

    public static CompositorCommand Retire(int id, double time) =>
        new() { Kind = CommandKind.RetireVisual, VisualId = id, Time = time };

    /// <summary>
    /// Retires a visual and what it places, as <see cref="Retire(int, double)"/>, but leaving on its own terms: it
    /// fades out on <paramref name="fade"/> (a zero duration: at once) or, when <paramref name="fadeOut"/> is false,
    /// keeps its opacity. Either way it goes once its opacity and its transform have settled (send the transform it
    /// leaves on first).
    /// </summary>
    public static CompositorCommand Retire(int id, double time, in SpringSpec fade, bool fadeOut) =>
        new()
        {
            Kind = CommandKind.RetireVisual,
            VisualId = id,
            Time = time,
            Value = new Vector4(1, fadeOut ? 1 : 0, 0, 0),
            SpringDuration = (float)fade.Duration,
            SpringBounce = (float)fade.Bounce,
        };

    public static CompositorCommand Set(int id, VisualProperty property, Vector4 value, double time) =>
        new() { Kind = CommandKind.SetProperty, VisualId = id, Property = property, Value = value, Time = time };

    public static CompositorCommand Animate(
        int id, VisualProperty property, Vector4 value, in SpringSpec spring, double time) =>
        new()
        {
            Kind = CommandKind.SetProperty,
            VisualId = id,
            Property = property,
            Value = value,
            Time = time,
            SpringDuration = (float)spring.Duration,
            SpringBounce = (float)spring.Bounce,
        };

    /// <summary>
    /// Viewport in physical pixels (x, y) and DPI scale (z). <paramref name="inset"/> (w) is the physical px of
    /// transparent margin round the window on each side, part of the surface, where a window with its own frame
    /// draws its shadow: the surface is the window plus twice the inset.
    /// </summary>
    public static CompositorCommand Viewport(
        int pixelWidth, int pixelHeight, float scale, double time, int inset = 0) =>
        new() { Kind = CommandKind.SetViewport, Value = new(pixelWidth, pixelHeight, scale, inset), Time = time };

    public static CompositorCommand Order(int id, int order, double time) =>
        new() { Kind = CommandKind.SetOrder, VisualId = id, Value = new(order, 0, 0, 0), Time = time };

    /// <summary>
    /// Places a visual under <paramref name="clipVisualId"/>: it moves with that visual's scroll offset, takes its
    /// opacity and is clipped to it, unless <paramref name="unclipped"/> (a popup anchored inside a scroller). A
    /// <paramref name="passThrough"/> visual is an opacity group: what is placed under it takes its opacity but is not
    /// clipped to it. A <paramref name="noHit"/> visual takes no pointer: hit testing finds what is under it.
    /// </summary>
    public static CompositorCommand Clip(
        int id, int clipVisualId, double time, bool unclipped = false, bool passThrough = false, bool noHit = false) =>
        new()
        {
            Kind = CommandKind.SetClip,
            VisualId = id,
            Value = new(clipVisualId, unclipped ? 1 : 0, passThrough ? 1 : 0, noHit ? 1 : 0),
            Time = time,
        };

    /// <summary>
    /// The visual's children also move with the sideways scroll of <paramref name="scrollerId"/> (0: none), or, by
    /// <paramref name="mode"/>, it is held still against that scroll or clipped to what is between the columns held
    /// still at the start (ending at x <paramref name="start"/> as laid out) and at the end (from
    /// <paramref name="end"/>).
    /// </summary>
    public static CompositorCommand ScrollFollow(
        int id, int scrollerId, double time,
        ScrollFollowMode mode = ScrollFollowMode.Children, float start = 0, float end = 0) =>
        new()
        {
            Kind = CommandKind.SetScrollFollow,
            VisualId = id,
            Value = new(scrollerId, (int)mode, start, end),
            Time = time,
        };

    /// <summary>The system draws in the visual's place (a web page) from now on, or no longer.</summary>
    public static CompositorCommand Hole(int id, bool hole, double time) =>
        new() { Kind = CommandKind.SetHole, VisualId = id, Value = new(hole ? 1 : 0, 0, 0, 0), Time = time };

    /// <summary>The system drew a new frame in the visual's place (a web page's): the window draws again.</summary>
    public static CompositorCommand HoleDrawn(int id, double time) =>
        new() { Kind = CommandKind.SetHole, VisualId = id, Value = new(1, 1, 0, 0), Time = time };

    public static CompositorCommand Text(
        int id, int glyphCount, int font, float size, double time, bool clip = false) =>
        new()
        {
            Kind = CommandKind.SetText,
            VisualId = id,
            Value = new(glyphCount, font, size, clip ? 1 : 0),
            Time = time,
        };

    public static CompositorCommand Caret(int id, float x, float top, float height, double time) =>
        new() { Kind = CommandKind.SetCaret, VisualId = id, Value = new(x, top, height, 0), Time = time };

    public static CompositorCommand ClearDecorations(int id, double time) =>
        new() { Kind = CommandKind.ClearDecorations, VisualId = id, Time = time };

    public static CompositorCommand Decoration(int id, CommandKind kind, RectF rect, double time) =>
        new() { Kind = kind, VisualId = id, Value = new(rect.X, rect.Y, rect.Width, rect.Height), Time = time };

    public static CompositorCommand Rects(int id, int count, double time) =>
        new() { Kind = CommandKind.SetRects, VisualId = id, Value = new(count, 0, 0, 0), Time = time };

    /// <summary>
    /// One of the rectangles started by <see cref="Rects"/>: <paramref name="kind"/> is BoxRect, LineRect, SelectRect
    /// or SpellRect.
    /// </summary>
    public static CompositorCommand Rect(
        int id, CommandKind kind, float x, float y, float width, float height, double time) =>
        new() { Kind = kind, VisualId = id, Value = new(x, y, width, height), Time = time };

    /// <summary>
    /// A wavy line under text, <paramref name="width"/> long from (<paramref name="x"/>, <paramref name="y"/>): in
    /// the window's spelling colour, or given <paramref name="ink"/> (0xRRGGBB) its own.
    /// </summary>
    public static CompositorCommand Squiggle(int id, float x, float y, float width, double time, int ink = -1) =>
        new()
        {
            Kind = CommandKind.SpellRect,
            VisualId = id,
            Value = new(x, y, width, ink < 0 ? 0 : (ink & 0xFFFFFF) + 1),
            Time = time,
        };

    /// <summary>
    /// One glyph of a text visual's run, in its text colour or, given <paramref name="ink"/> (0xRRGGBB), its own,
    /// as opaque as the text colour.
    /// </summary>
    public static CompositorCommand Glyph(int id, uint glyph, float x, float y, double time, int ink = -1) =>
        new()
        {
            Kind = CommandKind.TextGlyph,
            VisualId = id,
            Value = new(glyph, x, y, ink < 0 ? 0 : (ink & 0xFFFFFF) + 1),
            Time = time,
        };

    /// <summary>The most glyphs one <see cref="CommandKind.TextGlyphs"/> holds.</summary>
    public const int MaxGlyphs = 3;

    /// <summary>
    /// Up to <see cref="MaxGlyphs"/> glyphs of a run on one line, from where their text's box starts. It has no time
    /// or bounce: their room holds the glyphs' ids. Not the spring's duration, which reduced motion sets to 0 on its
    /// way. Made whole: filling one a glyph at a time and then copying it took far longer.
    /// </summary>
    public static CompositorCommand Glyphs(int id, ReadOnlySpan<LayoutGlyph> glyphs, float x, float y)
    {
        ref readonly LayoutGlyph first = ref glyphs[0];
        LayoutGlyph second = glyphs.Length > 1 ? glyphs[1] : default;
        LayoutGlyph third = glyphs.Length > 2 ? glyphs[2] : default;
        return new CompositorCommand
        {
            Kind = CommandKind.TextGlyphs,
            VisualId = id,
            Value = new Vector4(x + first.X, x + second.X, x + third.X, y + first.Y),
            Time = BitConverter.UInt64BitsToDouble(first.Glyph | ((ulong)second.Glyph << 32)),
            SpringBounce = BitConverter.UInt32BitsToSingle(third.Glyph),
            GlyphCount = (byte)glyphs.Length,
        };
    }

    /// <summary>The id of one of a <see cref="CommandKind.TextGlyphs"/>' glyphs; its x is in Value.</summary>
    public readonly uint GlyphAt(int index) => index switch
    {
        0 => (uint)BitConverter.DoubleToUInt64Bits(Time),
        1 => (uint)(BitConverter.DoubleToUInt64Bits(Time) >> 32),
        _ => BitConverter.SingleToUInt32Bits(SpringBounce),
    };

    public static CompositorCommand ScrollExtent(
        int id, float contentWidth, float contentHeight, double time, float scrollbar = 0, bool stickToEnd = false) =>
        new()
        {
            Kind = CommandKind.SetScrollExtent,
            VisualId = id,
            Value = new(contentWidth, contentHeight, scrollbar, stickToEnd ? 1 : 0),
            Time = time,
        };

    /// <summary>
    /// The visual no longer scrolls (its element went from <c>Scroll()</c> to none, or to <c>ScrollsItself()</c>): its
    /// offset goes back to the start and its extent, bars and gutter go.
    /// </summary>
    public static CompositorCommand NoScroll(int id, double time) => ScrollExtent(id, float.NaN, 0, time);

    /// <summary>See <see cref="CommandKind.SetScrollRange"/>.</summary>
    public static CompositorCommand ScrollRange(int id, double origin, double document, double time) =>
        new()
        {
            Kind = CommandKind.SetScrollRange,
            VisualId = id,
            Value = new((float)origin, (float)document, 0, 0),
            Time = time,
        };

    /// <summary>See <see cref="CommandKind.BoundsShift"/>.</summary>
    public static CompositorCommand BoundsShift(int id, Vector2 moved, Vector2 resized, double time) =>
        new() { Kind = CommandKind.BoundsShift, VisualId = id, Value = new(moved, resized.X, resized.Y), Time = time };

    /// <summary>See <see cref="CommandKind.BoundsFollow"/>.</summary>
    public static CompositorCommand BoundsFollow(int id, int parent, float dx, float dy, double time) =>
        new() { Kind = CommandKind.BoundsFollow, VisualId = id, Value = new(parent, dx, dy, 0), Time = time };

    /// <summary>See <see cref="CommandKind.ScrollShift"/>.</summary>
    public static CompositorCommand ScrollShift(int id, float dx, float dy, double time, bool toTop = false) =>
        new() { Kind = CommandKind.ScrollShift, VisualId = id, Value = new(dx, dy, toTop ? 1 : 0, 0), Time = time };

    /// <summary>See <see cref="CommandKind.ScrollTo"/>; pass NaN for an axis to leave it alone.</summary>
    public static CompositorCommand ScrollTo(
        int id, float x, float y, ScrollToMode mode, double time, bool dragging = false) =>
        new()
        {
            Kind = CommandKind.ScrollTo,
            VisualId = id,
            Value = new(x, y, (float)mode, dragging ? 1 : 0),
            Time = time,
        };

    public static CompositorCommand Scroll(int id, float dx, float dy, double time) =>
        new() { Kind = CommandKind.ScrollBy, VisualId = id, Value = new(dx, dy, 0, 0), Time = time };

    /// <summary>Scrolls only this container, within its range: what is left at its end isn't passed to the ones
    /// around it, nor pulled past the edge (a drag held at a list's edge).</summary>
    public static CompositorCommand ScrollWithin(int id, float dx, float dy, double time) =>
        new() { Kind = CommandKind.ScrollBy, VisualId = id, Value = new(dx, dy, 1, 0), Time = time };

    public static CompositorCommand Reveal(
        int id, RectF contentRect, double time, bool centred = false, double seconds = 0) =>
        new()
        {
            Kind = centred ? CommandKind.ScrollIntoViewCentred : CommandKind.ScrollIntoView,
            VisualId = id,
            Value = new(contentRect.X, contentRect.Y, contentRect.Width, contentRect.Height),
            SpringDuration = (float)seconds,
            Time = time,
        };

    /// <summary>See <see cref="CommandKind.SeekScroll"/>.</summary>
    public static CompositorCommand Seek(int id, float y, float height, bool centred, bool start, double time) =>
        new()
        {
            Kind = CommandKind.SeekScroll,
            VisualId = id,
            Value = new(y, height, centred ? 1 : 0, start ? 1 : 0),
            Time = time,
        };

    public static CompositorCommand Image(
        int id, int imageId, Imaging.ImageFit fit, int version, double time, bool pixelated = false) =>
        new()
        {
            Kind = CommandKind.SetImage,
            VisualId = id,
            Value = new(imageId, (float)fit, version, pixelated ? 1 : 0),
            Time = time,
        };

    public static CompositorCommand Path(int id, int pathId, double time) =>
        new() { Kind = CommandKind.SetPath, VisualId = id, Value = new(pathId, 0, 0, 0), Time = time };

    /// <summary>
    /// The window gained or lost focus: a frame of its own fades its shadow as the desktop's frames do.
    /// </summary>
    public static CompositorCommand WindowActive(bool active, double time) =>
        new() { Kind = CommandKind.SetWindowActive, Value = new Vector4(active ? 1 : 0, 0, 0, 0), Time = time };

    /// <summary>See <see cref="CommandKind.Trim"/>.</summary>
    public static CompositorCommand Trim() => new() { Kind = CommandKind.Trim };

    /// <summary>
    /// The window's background; with a spring it moves there (a theme fade), without one it is set at once.
    /// </summary>
    public static CompositorCommand Background(ColorF color, double time, in SpringSpec spring = default) =>
        new()
        {
            Kind = CommandKind.SetBackground,
            Value = color.ToVector4(),
            Time = time,
            SpringDuration = (float)spring.Duration,
            SpringBounce = (float)spring.Bounce,
        };

    public static CompositorCommand Loop(
        int id, LoopKind kind, float period, double time, float from = 0, float span = 0) =>
        new()
        {
            Kind = CommandKind.SetLoop,
            VisualId = id,
            Value = new Vector4((float)kind, period, from, span),
            Time = time,
        };

    public static CompositorCommand WindowHidden(bool hidden, double time) =>
        new() { Kind = CommandKind.SetWindowHidden, Value = new Vector4(hidden ? 1 : 0, 0, 0, 0), Time = time };

    public static CompositorCommand ScreenLocked(bool locked, double time) =>
        new() { Kind = CommandKind.SetScreenLocked, Value = new Vector4(locked ? 1 : 0, 0, 0, 0), Time = time };

    /// <summary>Whether the system blurs the desktop behind the window, which then shows through it.</summary>
    public static CompositorCommand Blurred(bool blurred, double time) =>
        new() { Kind = CommandKind.SetWindowBlurred, Value = new Vector4(blurred ? 1 : 0, 0, 0, 0), Time = time };

    public static CompositorCommand Chrome(
        ChromeColor which, ColorF color, double time, in SpringSpec spring = default) =>
        new()
        {
            Kind = CommandKind.SetChromeColor,
            VisualId = (int)which,
            Value = color.ToVector4(),
            Time = time,
            SpringDuration = (float)spring.Duration,
            SpringBounce = (float)spring.Bounce,
        };

}
