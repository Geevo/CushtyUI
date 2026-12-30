using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using CushtyUI.Imaging;
using CushtyUI.Motion;
using CushtyUI.Platform;
using CushtyUI.Scene;
using CushtyUI.Text;
using Channel = CushtyUI.Compositing.VisualChannels.Channel;
using Channels = CushtyUI.Compositing.VisualChannels.Channels;

namespace CushtyUI.Compositing;

/// <summary>
/// Presentation-side state: the presented value of every visual property and the springs moving them.
/// Owned by a single thread (the render thread). It never calls application code, so animations
/// advance without re-running components, event handlers or layout.
/// </summary>
/// <param name="glyphCache">Rasterizes text runs; without one, text visuals draw only their background.</param>
internal sealed partial class Compositor(GlyphCache? glyphCache = null, ImageCache? imageCache = null)
{
    /// <summary>Settle threshold for geometry channels, in logical px (≤ 0.1 physical px at 2× scale).</summary>
    public const double GeometryRestDelta = 0.05;

    /// <summary>
    /// Settle threshold for colour/opacity channels: half an 8-bit step, so the final snap is at most one
    /// rounding step on screen. A quarter step (0.001) kept a 0.15 s spring presenting for about 19 ms of
    /// frames that changed nothing visible.
    /// </summary>
    public const double ColorRestDelta = 0.5 / 255;

    /// <summary>
    /// A text visual whose font size changed again within this many seconds is drawn from size buckets;
    /// this long after its last change it is redrawn sharp at its exact size.
    /// </summary>
    public const double FontSizeSettle = 0.1;

    /// <summary>
    /// A transform set again, with no spring, within this many seconds is taken as moving (a camera worked out each
    /// frame); this long after its last change what is under it is redrawn snapped and sharp.
    /// </summary>
    public const double TransformSettle = 0.1;

    /// <summary>Wheel scrolling: a short critically damped spring, retargeted by every wheel event.</summary>
    public static readonly SpringSpec ScrollSpring = new(0.18, 0);

    /// <summary>
    /// How far into its spring, in seconds, a scroll from rest begins. The frame that takes the wheel's event is drawn
    /// for the same moment, when a spring from rest hasn't moved: begun there it would show nothing new, and the scroll
    /// be seen a refresh late. This far in it has moved about as much as it does in the next frame of a fast display.
    /// </summary>
    private const double ScrollHeadStart = 0.008;

    /// <summary>Spring back from overscroll once input stops.</summary>
    public static readonly SpringSpec BounceBackSpring = new(0.4, 0);

    /// <summary>
    /// Overscroll beyond the content edge is resisted by this factor and capped at <see cref="MaxOverscroll"/>.
    /// </summary>
    public const double OverscrollResistance = 0.35;
    public const double MaxOverscroll = 120;

    /// <summary>Seconds without scroll input before an overscrolled container springs back.</summary>
    public const double OverscrollRelease = 0.12;

    private const int ChannelCount = VisualChannels.Count;

    // Channel indices.
    private const int X = 0, Y = 1, Width = 2, Height = 3;
    private const int Red = 4, Green = 5, Blue = 6, Alpha = 7;
    private const int Radius = 8, Opacity = 9, BorderWidth = 10;
    private const int BorderRed = 11, BorderGreen = 12, BorderBlue = 13, BorderAlpha = 14;
    private const int TextRed = 15, TextGreen = 16, TextBlue = 17, TextAlpha = 18;
    private const int ScrollX = 19, ScrollY = 20;

    // Geometry settles to 1/20 px; colours and opacity to ~1/1000. A position carries the visual's text, which glides
    // in fractions of a pixel while it moves (see EmitGlyphs), so it rests as a transform's move does.
    private static double[] RestDeltas()
    {
        double[] deltas = new double[ChannelCount];
        for (int channel = 0; channel < ChannelCount; channel++)
        {
            deltas[channel] = channel switch
            {
                <= Y or ScrollX or ScrollY => MoveRestDelta,
                <= Height or Radius or BorderWidth => GeometryRestDelta,
                _ => ColorRestDelta,
            };
        }

        return deltas;
    }

    // Shadow and gradient channels live in a side table: only visuals that use them pay for the tracks.
    private const int ShadowX = 0, ShadowY = 1, ShadowBlur = 2, ShadowSpread = 3, ShadowRed = 4;
    private const int GradientRed = 8, GradientAngle = 12, GradientStart = 13; // the start is a ring slice's
    private const int TrailX0 = 14; // trailing bounds, as edges x0, y0, x1, y1 (BoundsTrail)
    private const uint TrailChannels = 0b1111u << TrailX0;
    private const int BarHover = 18; // 0 to 1 as the pointer comes over a scroll container's bar (ScrollbarHover)

    private struct Extra
    {
        public int Tracks;          // slot of its channels in _extraTracks
        public GradientKind Gradient;
        public float StripeWidth;
        public bool Glass;
        public GlassPrimitive GlassLook;
        public bool Trail;
        public float LiquidBlend;   // > 0: a liquid group
        public int LiquidGroup;     // visual id of the group this is a member of, 0 = none
        public Vector4 BorderSides; // each side's share of the border width; all 0 = whole
        public float BorderLine;    // CushtyUI.BorderLine
        public float BarHoverThickness; // what a scrollbar's thumb grows to with the pointer over it; 0 = its own
        public Vector2 Gutter;      // ScrollGutter: the strip right and bottom its content is clipped short of
    }

    private readonly SideTable<Extra> _extras = new(default);
    private readonly VisualChannels _extraTracks = ExtraTracks();

    // The first slot is the blank extra's: all 0.
    private static VisualChannels ExtraTracks()
    {
        double[] deltas = new double[ChannelCount];
        for (int channel = 0; channel < ChannelCount; channel++)
        {
            bool geometry = channel is <= ShadowSpread or (>= TrailX0 and < BarHover);
            deltas[channel] = geometry ? GeometryRestDelta : ColorRestDelta;
        }

        var tracks = new VisualChannels(deltas);
        tracks.Take();
        return tracks;
    }

    // The visual's extra to write to, made if it has none.
    private ref Extra ExtraOf(ref Visual visual)
    {
        if (visual.Extra == 0)
        {
            visual.Extra = _extras.Take();
            _extras[visual.Extra].Tracks = _extraTracks.Take();
        }

        return ref _extras[visual.Extra];
    }

    // Transform channels: another side table, for visuals that have had a transform.
    private const int XformChannelCount = 5;
    private const int MoveX = 0, MoveY = 1, ScaleX = 2, ScaleY = 3, Rotation = 4;

    /// <summary>
    /// Settle threshold for scale channels: 700 px from the origin, half a wide window, rests within 1/256 px, under a
    /// level at a sharp edge. At 0.00005 a page zooming into place changed by 8 levels everywhere in its last frame.
    /// </summary>
    public const double ScaleRestDelta = 0.000005;

    /// <summary>Settle threshold for rotation, in degrees (0.1 px at 600 px from the origin).</summary>
    public const double RotationRestDelta = 0.01;

    /// <summary>
    /// Settle threshold for a transform's move, in logical px. What it carries moves in fractions of a pixel, text too,
    /// so the snap to rest must be too small to see: at <see cref="GeometryRestDelta"/> a page sliding in ended with
    /// its text's edges changing by 12 levels in one frame, after frames that changed them by 1. A visual's own
    /// position rests to this too, for the same reason (a dialog recentring as it grows).
    /// </summary>
    public const double MoveRestDelta = 0.01;

    [InlineArray(XformChannelCount)]
    private struct XformChannels
    {
        private SpringTrack _element0;
    }

    private struct Xform
    {
        public XformChannels Tracks;
        public float OriginX, OriginY;
        public LoopKind Loop;           // a looping motion added to the tracks' values (SetLoop)
        public float LoopPeriod, LoopFrom, LoopSpan;
        // Degrees added to a spin's angle, so a held or resumed spin goes on from where it was.
        public float SpinTurn;
        // When it was last set to something else with no spring, and until when that counts as moving.
        public double SteppedAt, SteppingUntil;
        public bool SpinHeld;           // a spin held still at SpinTurn: nothing moves, so no frames are drawn for it
    }

    // Notes a transform set with no spring. Set once, it has only been put somewhere. Set again soon after, it is
    // moving: snapped to pixels each frame, its text would step a pixel at a time.
    private void StepTransform(ref Xform xform, double time)
    {
        if (time > xform.SteppedAt && time - xform.SteppedAt < TransformSettle)
        {
            xform.SteppingUntil = time + TransformSettle;
            SettleAt(xform.SteppingUntil);
        }

        xform.SteppedAt = time;
    }

    // Asks for a frame at a time, to draw what stopped changing as it rests.
    private void SettleAt(double time)
    {
        _settleAt = _settlePending ? Math.Max(_settleAt, time) : time;
        _settlePending = true;
    }

    // Asks for frames a second after the last change of the window's size. Its textures are made with room to grow
    // while it's dragged and cut to fit by the next frame after (WindowRoom), and a window at rest draws none: without
    // these it kept the large ones till something on the page changed.
    private void FrameOnceResized(in CompositorCommand viewport)
    {
        bool opening = ViewportPixelWidth == 0;
        bool resized = ViewportPixelWidth != (int)viewport.Value.X || ViewportPixelHeight != (int)viewport.Value.Y;
        if (resized && !opening)
        {
            _resizedAt = viewport.Time + ResizeRest;
            _resizedFrames = ResizeFrames;
        }
    }

    // A spin's angle at a time: its turn plus, unless held, how far the clock has turned it.
    private static float SpinAngle(in Xform xform, double time)
    {
        if (xform.SpinHeld || xform.LoopPeriod <= 0)
        {
            return xform.SpinTurn;
        }

        double cycles = time / xform.LoopPeriod;
        return xform.SpinTurn + (float)(360 * (cycles - Math.Floor(cycles)));
    }

    private readonly SideTable<Xform> _xforms = new(NoXform());

    private static Xform NoXform()
    {
        var xform = new Xform
        {
            OriginX = 0.5f,
            OriginY = 0.5f,
            SteppedAt = double.NegativeInfinity,
            SteppingUntil = double.NegativeInfinity,
        };
        xform.Tracks[ScaleX] = new SpringTrack(1);
        xform.Tracks[ScaleY] = new SpringTrack(1);
        for (int channel = 0; channel < XformChannelCount; channel++)
        {
            xform.Tracks[channel].RestDelta = channel switch
            {
                ScaleX or ScaleY => ScaleRestDelta,
                Rotation => RotationRestDelta,
                _ => MoveRestDelta,
            };
        }

        return xform;
    }

    // The visual's transform to write to, made if it has none.
    private ref Xform XformOf(ref Visual visual)
    {
        if (visual.Xf == 0)
        {
            visual.Xf = _xforms.Take();
        }

        return ref _xforms[visual.Xf];
    }

    /// <summary>
    /// A transform as drawn this frame: from the space of the visuals under it (their laid-out, scrolled
    /// coordinates) to the window, its inverse, and the window clip that applied outside the outermost transform.
    /// </summary>
    private struct World
    {
        public Matrix3x2 Matrix;
        public Matrix3x2 Inverse;
        public RectF ScreenClip;
        public bool Settled;    // no transform in the chain is animating
    }

    private World[] _worlds = new World[8];
    private int _worldCount;

    // Gives back what the visual has in the side tables.
    private void FreeSides(ref Visual visual)
    {
        if (visual.Extra != 0)
        {
            _extraTracks.Free(_extras[visual.Extra].Tracks);
        }

        _extras.Free(visual.Extra);
        _xforms.Free(visual.Xf);
        if (visual.Detail != 0)
        {
            _details[visual.Detail].Surface = null;
        }

        _details.Free(visual.Detail);
        visual.Extra = visual.Xf = visual.Detail = 0;
    }

    // What few visuals have: a scroller's offsets and extent, what follows a scroller, a text's rectangles, pinned
    // line numbers, a font size that changes. Of the 12,000 visuals of a 1,000-row table, one has any.
    private struct Detail
    {
        public SurfaceContent? Surface;
        public double BaseScrollX, BaseScrollY; // presented scroll offset
        // While its scroll moves: how far its content is drawn from where it rests (see Frame.Carry).
        public Vector2 ScrollCarry;
        public Vector2 ScrollExtent;
        public float ScrollOrigin;      // SetScrollRange: where the content starts in a longer document
        public float ScrollDocument;    // and the document's height, for the scrollbar; 0 for none
        public float ScrollbarSize;     // overlay scrollbar thickness (0 = none)
        public double LastScrollInput;
        // != 0: visual id of a scroller whose sideways offset this one's children also follow, or, by ScrollXMode,
        // that it is held still against (a table's pinned column) or clipped short of the pinned columns under.
        public int ScrollXId;
        public int ScrollXIndex;        // resolved index of ScrollXId (-1 = none); see ResolveClips
        public ScrollFollowMode ScrollXMode;
        // ScrollFollowMode.Under: where the columns pinned at the start end and those at the end begin, laid out.
        public Vector2 ScrollXLimits;
        public int RectStart, RectCount, RectFill;  // text rectangles in _rects (spans, underlines, selection)
        public int BoxRects;            // how many of them are BoxRect: then the box is drawn and hit in those
        // A span's pieces together, left, top, right and bottom in the visual: it shows where they do, not wherever its
        // paragraph does, so the spans of a long paragraph out of sight cost a frame nothing.
        public Vector4 BoxExtent;
        public double SizeChangedAt;    // when FontSize last changed (valid once Visual.HasSizeChange)
        public double SizeBucketUntil;  // drawn from size buckets until then (its size is animating)
        public int PinnedGlyphs;        // the glyphs at the end of its run held still across its scroll (line numbers)
        public float PinnedEdge;        // from its left: what scrolls across is clipped short of it
    }

    private readonly SideTable<Detail> _details = new(new Detail { ScrollXIndex = -1 });

    // The visual's details to write to, made if it has none.
    private ref Detail DetailOf(ref Visual visual)
    {
        if (visual.Detail == 0)
        {
            visual.Detail = _details.Take();
        }

        return ref _details[visual.Detail];
    }

    private struct Visual
    {
        // Hot header: everything a frame needs for a resting visual sits in the first cache line, so
        // sweeping thousands of off-screen visuals never touches their spring tracks.
        public int Id;
        public int Order;
        public bool Dead;           // removed; Compact closes the hole
        public bool Live;           // tracks may be animating or changed since the last sample
        public bool Resample;       // settled since the last sample: sample once more
        public bool Unclipped;      // follows ClipId's scroll offset but is not clipped by it (popups)
        // An opacity group: visuals placed under it inherit its opacity but are not clipped to it.
        public bool PassThrough;
        public bool NoHit;          // the pointer goes through it to what's under (HitTest(false))
        public bool ClipText;       // glyphs and decorations are clipped to the visual itself (text fields)
        public bool Reveal;         // clipped, with what it holds, to its bounds while they spring
        public bool Scrollable;
        public bool StickToEnd;     // at the bottom, stays at the bottom as the content grows
        public bool Overscrolled;
        public bool Seeking;        // on its way to a part that isn't measured yet (CommandKind.SeekScroll)
        public bool ScrollbarDragging;
        public bool HasSizeChange;  // FontSize has changed, at Detail.SizeChangedAt
        public ImageFit ImageFit;
        public bool ImagePixelated;
        public Vector4 Base;        // sampled x, y, w, h (before ancestors' scroll offsets)
        public float BaseOpacity;
        public float BaseHitOpacity;   // the opacity it is going to
        public float BaseRadius;
        public int ClipId;          // visual id of the clipping/scrolling ancestor, 0 = none
        public int ClipIndex;       // resolved index of ClipId (-1 = none); see ResolveClips
        public int Detail;          // item in _details, 0 = none
        public int Extra;           // shadow/gradient item in _extras, 0 = none
        public int Xf;              // transform item in _xforms, 0 = none
        // Slot of its spring tracks in _tracks (kept out of line so moving a visual is cheap).
        public int TrackSlot;
        public int RetireGroup;     // != 0: closed popup fading out under a ghost id; the group root's ghost id
        public int GlyphStart, GlyphCount, GlyphFill;
        public int Font;
        public float FontSize;
        public int ImageId;         // CushtyUI.Imaging.ImageSource.Id, 0 = none
        public int PathId;          // CushtyUI.Imaging.VectorPath.Id, 0 = none
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GlyphRef
    {
        public uint Glyph;
        public float X, Y;
        // Its own colour, 0xRRGGBB + 1, or 0 for the visual's text colour (whose alpha it takes).
        public uint Ink;
    }

    /// <summary>
    /// Per-frame derived placement: presented rect and clip, plus what children of this visual inherit.
    /// </summary>
    private struct Frame
    {
        public RectF Rect;
        // In the space of World: the window for World 0, else the transform's own space (the window clip outside
        // the transforms is World's ScreenClip).
        public RectF Clip;
        public int World;           // index into _worlds; 0 = drawn untransformed. Its children's too
        // Double: a 100,000-row list puts content millions of px down, where a float offset only
        // resolves to 0.5 px and smooth scrolling would step. Positions themselves are exact in float.
        public double ChildOffsetX, ChildOffsetY;
        public RectF ChildClip;
        public int ClipCorners;         // Clip's corners in _corners, from rounded clipping ancestors
        public int ChildClipCorners;    // ChildClip's
        public bool Visible;        // intersects its clip (else culled from drawing and hit testing)
        // Its box is drawn by its liquid group this frame (set and cleared while building the scene).
        public bool InLiquid;
        public bool HasClipChildren; // resolved with ClipIndex, including children that inherit only the offset

        // Its own opacity times the inherited group opacity, and what it passes to visuals placed under it.
        public float Opacity;
        public float HitAlpha;      // opacity targets multiplied down the chain: what hit testing goes by
        // Logical px: how far scrolling ancestors still moving carry this visual from where it will rest, the offsets
        // there being whole device pixels. Text and icons snap where they rest and are carried the rest, blended
        // between pixels, so a slow scroll (the bounce back from overscroll) glides rather than stepping a pixel at a
        // time.
        public Vector2 Carry;
        public Vector2 ChildCarry;  // what visuals placed under this one are carried: Carry plus its own scroll's
    }

    private Visual[] _visuals = new Visual[64];

    /// <summary>
    /// Visual ids from here up are the window's own marks over the content (an inspector's outline): never hit by the
    /// pointer. Elements use ids below it.
    /// </summary>
    public const int InertVisualIds = 0x7F000000;
    // Each visual's animated values, by Visual.TrackSlot.
    private readonly VisualChannels _tracks = new(RestDeltas());
    private int _count;
    private int _dead; // removed visuals not yet compacted away (see Compact)
    private readonly Dictionary<int, int> _indexById = new(64);
    private double _lastSampleTime = double.NegativeInfinity;
    private double _settleAt;
    private bool _settlePending;
    private const double ResizeRest = 1; // seconds, longer than WindowRoom waits to call a window's size settled
    private const double ResizeFrameGap = 0.05;
    private const int ResizeFrames = 3; // the first makes the textures that fit, the next two free what it let go of
    private double _resizedAt;
    private int _resizedFrames;
    private int _nextOrder;
    private bool _orderDirty;
    private bool _clipsDirty;
    private Frame[] _frame = new Frame[64];
    private double _frameTime = double.NaN;
    // The corner radii (tl, tr, br, bl) of the clips in _frame, each once for a run of the same; the first is square.
    private Vector4[] _corners = new Vector4[8];
    private int _cornerCount;
    private const int FirstGlyphs = 1024;

    private GlyphRef[] _glyphs = new GlyphRef[FirstGlyphs], _glyphsSpare = new GlyphRef[FirstGlyphs];
    private int _glyphTop, _glyphLive;

    private struct TextRect
    {
        public Vector4 Rect;
        public CommandKind Kind;
    }
    private TextRect[] _rects = new TextRect[64], _rectsSpare = new TextRect[64];
    private int _rectTop, _rectLive, _boxRectLive;

    // The text caret and the focused field's decorations (selection, composition underline).
    private int _caretVisual;           // 0 = none
    private Vector3 _caret;             // x, top, height (relative to the visual)
    private double _caretEpoch;         // blink restarts here
    private long _drawnBlinkPhase = -1;
    private int _decoVisual;
    private Vector4[] _decoRects = new Vector4[8];
    private bool[] _decoUnderline = new bool[8];
    private int _decoCount;

    /// <summary>
    /// Caret on/off half-period, and how long after the last edit or move it keeps blinking (then it stays on and
    /// frames stop).
    /// </summary>
    public const double CaretBlinkHalfPeriod = 0.53;
    public const double CaretBlinkTimeout = 20 * CaretBlinkHalfPeriod;

    /// <summary>
    /// Selection highlight colour, and scrollbar thumbs at rest and while dragged (the theme's; see
    /// <see cref="ChromeColor"/>).
    /// </summary>
    public ColorF SelectionColor { get; private set; } = new(0.30f, 0.50f, 0.95f, 0.45f);
    public ColorF ScrollbarColor { get; private set; } = new(1, 1, 1, 0.28f);
    public ColorF ScrollbarActiveColor { get; private set; } = new(1, 1, 1, 0.55f);
    public ColorF ScrollbarHoverColor { get; private set; } = new(1, 1, 1, 0.28f);
    /// <summary>The wavy line under misspelled words.</summary>
    public ColorF SpellErrorColor { get; private set; } = new(1f, 0.33f, 0.33f);
    /// <summary>Find matches, behind the text.</summary>
    public ColorF MatchColor { get; private set; } = new(1f, 0.80f, 0.25f, 0.30f);
    /// <summary>The theme's text colour, which a frame of the window's own mixes its outline from.</summary>
    public ColorF WindowTextColor { get; private set; } = new(0.92f, 0.92f, 0.94f);

    // The window's own colours (background, selection, scrollbars), four channels each, on springs so a theme
    // change can fade them with everything else. Slot 0 is the background, then ChromeColor + 1.
    private readonly SpringTrack[] _windowColors = new SpringTrack[4 * 9];
    private bool _windowColorsSet;
    private int _windowColorsActive;

    private ColorF WindowColor(int slot, double time)
    {
        int start = slot * 4;
        return new((float)_windowColors[start].Value(time), (float)_windowColors[start + 1].Value(time),
            (float)_windowColors[start + 2].Value(time), (float)_windowColors[start + 3].Value(time));
    }

    private void SetWindowColor(int slot, in CompositorCommand command)
    {
        if (!_windowColorsSet)
        {
            // Seed every slot from its current colour, so the first fade starts from what is on screen.
            _windowColorsSet = true;
            SeedWindowColor(0, Background);
            SeedWindowColor(1 + (int)ChromeColor.Selection, SelectionColor);
            SeedWindowColor(1 + (int)ChromeColor.Scrollbar, ScrollbarColor);
            SeedWindowColor(1 + (int)ChromeColor.ScrollbarActive, ScrollbarActiveColor);
            SeedWindowColor(1 + (int)ChromeColor.SpellError, SpellErrorColor);
            SeedWindowColor(1 + (int)ChromeColor.Match, MatchColor);
            SeedWindowColor(1 + (int)ChromeColor.WindowText, WindowTextColor);
            SeedWindowColor(1 + (int)ChromeColor.ScrollbarHover, ScrollbarHoverColor);
            SeedWindowColor(1 + (int)ChromeColor.DesktopTint, DesktopTintColor);
        }

        int start = slot * 4;
        SpringSpec spec = command.SpringDuration > 0
            ? new SpringSpec(command.SpringDuration, command.SpringBounce)
            : default;
        for (int channel = 0; channel < 4; channel++)
        {
            ref SpringTrack track = ref _windowColors[start + channel];
            double value = command.Value[channel];
            if (command.SpringDuration > 0)
            {
                track.AnimateTo(value, spec, command.Time);
            }
            else
            {
                track.Snap(value);
            }

            if (track.IsActive)
            {
                _windowColorsActive++;
                ActiveTrackCount++;
            }
        }

        SampleWindowColors(command.Time);
        NeedsRedraw = true;
    }

    private void SeedWindowColor(int slot, ColorF color)
    {
        var rgba = color.ToVector4();
        for (int channel = 0; channel < 4; channel++)
        {
            _windowColors[(slot * 4) + channel] = new SpringTrack(rgba[channel]) { RestDelta = 0.5 / 255 };
        }
    }

    private void SampleWindowColors(double time)
    {
        if (!_windowColorsSet)
        {
            return;
        }

        Background = WindowColor(0, time);
        SelectionColor = WindowColor(1 + (int)ChromeColor.Selection, time);
        ScrollbarColor = WindowColor(1 + (int)ChromeColor.Scrollbar, time);
        ScrollbarActiveColor = WindowColor(1 + (int)ChromeColor.ScrollbarActive, time);
        SpellErrorColor = WindowColor(1 + (int)ChromeColor.SpellError, time);
        MatchColor = WindowColor(1 + (int)ChromeColor.Match, time);
        WindowTextColor = WindowColor(1 + (int)ChromeColor.WindowText, time);
        ScrollbarHoverColor = WindowColor(1 + (int)ChromeColor.ScrollbarHover, time);
        DesktopTintColor = WindowColor(1 + (int)ChromeColor.DesktopTint, time);
    }

    // Advances the window colours; returns how many channels still move.
    private int TickWindowColors(double time)
    {
        if (_windowColorsActive == 0)
        {
            return 0;
        }

        int active = 0;
        for (int i = 0; i < _windowColors.Length; i++)
        {
            if (_windowColors[i].IsActive && _windowColors[i].Update(time))
            {
                active++;
            }
        }

        _windowColorsActive = active;
        return active;
    }

    /// <summary>The image atlas this compositor fills (the renderer mirrors <see cref="ImageCache.Page"/>).</summary>
    public ImageCache Images { get; } = imageCache ?? new ImageCache();

    /// <summary>
    /// <see cref="Rendering.IRenderer.LargestBlockImage"/> of this window's renderer, set by the host. Other windows
    /// can draw the same source through the atlas.
    /// </summary>
    public uint LargestBlockImage { get; set; }

    // The app can commit a surface before the renderer tells us whether it can draw one.
    public SurfaceUpdates SurfaceUpdates => field ??= new();
    public uint MaxSurfaceSide { get; set; }

    /// <summary>Image quads emitted by the last <see cref="BuildScene"/>.</summary>
    public int LastImageCount { get; private set; }

    public GlyphCache? Glyphs { get; } = glyphCache;

    /// <summary>Glyph quads emitted by the last <see cref="BuildScene"/>.</summary>
    public int LastGlyphCount { get; private set; }

    /// <summary>Visuals skipped by the last <see cref="BuildScene"/> because they were clipped out entirely.</summary>
    public int LastCulledCount { get; private set; }

    /// <summary>
    /// Times the visual storage grew (a new high-water mark of live visuals; each one allocates once).
    /// </summary>
    public int CapacityGrowths => _growths + _tracks.Growths + _extraTracks.Growths
        + _extras.Growths + _xforms.Growths + _details.Growths;

    private int _growths;

    /// <summary>
    /// Times every visual was placed again (where it is, what clips it, its opacity): a frame where only colours
    /// changed, a hover fading, reuses the last frame's places.
    /// </summary>
    public int FramesPlaced { get; private set; }

    /// <summary>
    /// Incremented whenever a sampled scroll offset changes or a transform moves (each frame it animates, the frame
    /// after, and when one is set). Content then moved under a stationary pointer, so the host re-runs hover hit
    /// testing.
    /// </summary>
    public int ScrollVersion { get; private set; }

    private bool _xformMoved, _xformMovedLastFrame;

    public int VisualCount => _count - _dead;

    /// <summary>How many text rectangles of a kind the live visuals hold (tests: squiggles, selection).</summary>
    internal int CountRects(CommandKind kind)
    {
        int count = 0;
        for (int i = 0; i < _count; i++)
        {
            ref Visual visual = ref _visuals[i];
            if (visual.Dead)
            {
                continue;
            }

            ref Detail detail = ref _details[visual.Detail];
            for (int rect = detail.RectStart; rect < detail.RectStart + detail.RectCount; rect++)
            {
                if (_rects[rect].Kind == kind)
                {
                    count++;
                }
            }
        }

        return count;
    }

    /// <summary>Number of spring channels that were still moving after the last <see cref="Tick"/>.</summary>
    public int ActiveTrackCount { get; private set; }

    /// <summary>True when something changed that requires a redraw even if nothing is animating.</summary>
    public bool NeedsRedraw
    {
        get => _needsRedraw;
        private set
        {
            _needsRedraw = value;
            _frameStale |= value;
        }
    }

    private bool _needsRedraw = true;

    // Whether ComputeFrame's placing of every visual may be out of date: anything that asks for a redraw makes it so,
    // but a colour's command or spring, which changes nothing placed. A hover fading on a page of 25k spans otherwise
    // placed all of them again each frame (about 0.5 ms), for a fill.
    private bool _frameStale = true;

    /// <summary>Forces one redraw of the current state (after the GPU device was replaced, for example).</summary>
    public void Invalidate() => NeedsRedraw = true;

    public int ViewportPixelWidth { get; private set; }
    public int ViewportPixelHeight { get; private set; }
    public float Scale { get; private set; } = 1;

    /// <summary>
    /// Physical px of transparent margin round the window on each side, where a window with its own frame draws its
    /// shadow (0: the surface is the window). The surface is the viewport; the scene starts this far into it.
    /// </summary>
    public int Inset { get; private set; }

    /// <summary>The system blurs the desktop behind the window, which shows through where nothing is drawn.</summary>
    public bool Blurred { get; private set; }

    // The background as the theme has it over the blurred desktop, which shows through as far as its alpha lets it.
    private ColorF DesktopTintColor { get; set; } = new(0.08f, 0.08f, 0.1f, 0.85f);

    // What the window has where the app draws nothing.
    private ColorF WindowFill => Blurred ? DesktopTintColor : Background;

    /// <summary>
    /// What the surface is cleared to: the background, or nothing round a window that draws its own shadow.
    /// </summary>
    public ColorF ClearColor => Inset > 0 ? default : WindowFill;

    // The window within the surface, in logical px: what the app draws is cut to it when there is a margin.
    private RectF WindowClip => Inset > 0
        ? new RectF(0, 0, (ViewportPixelWidth - (2 * Inset)) / Scale, (ViewportPixelHeight - (2 * Inset)) / Scale)
        : RectF.Infinite;
    public ColorF Background { get; private set; } = new(0.08f, 0.08f, 0.1f);

    /// <summary>
    /// How a window drawing its own frame draws it: its shadow, corners and outline (the desktop's by default).
    /// </summary>
    public FrameStyle FrameStyle { get; set; } = FrameStyle.Current;

    /// <summary>
    /// Drawn on a CPU adapter (WARP, lavapipe), where every pixel shaded costs the CPU: glass is a plain fill of its
    /// tint with no backdrop to blur, and the window's own shadow is its strongest layer alone.
    /// </summary>
    public bool Software
    {
        get => _software;
        set
        {
            if (value != _software)
            {
                _software = value;
                NeedsRedraw = true;
            }
        }
    }

    private bool _software;

    // The window's corners (top-left, top-right, bottom-right, bottom-left) while it has a margin, square without.
    private Vector4 WindowRadii
    {
        get
        {
            if (Inset <= 0)
            {
                return default;
            }

            float top = FrameStyle.CornerAt(FrameStyle.TopCorner, Scale);
            float bottom = FrameStyle.CornerAt(FrameStyle.BottomCorner, Scale);
            return new Vector4(top, top, bottom, bottom);
        }
    }

    // Focus, for the frame's shadow: the target, and where the change towards it began (progress, value shown, time).
    private bool _frameActive = true, _frameFading;
    private float _frameFromProgress = 1, _frameFromValue = 1;
    private double _frameFromTime;

    private void SetFrameActive(bool active, double time)
    {
        if (active == _frameActive)
        {
            return;
        }

        float shown = FrameActiveAt(time, out _, out float progress);
        (_frameFromProgress, _frameFromValue, _frameFromTime) = (progress, shown, time);
        _frameActive = active;
        _frameFading = true;
        ActiveTrackCount++;
        NeedsRedraw = true;
    }

    /// <summary>How active the frame looks at <paramref name="time"/>, 0 to 1.</summary>
    public float FrameActiveAt(double time, out bool done) => FrameActiveAt(time, out done, out _);

    private float FrameActiveAt(double time, out bool done, out float progress)
    {
        if (!_frameFading)
        {
            done = true;
            progress = _frameActive ? 1 : 0;
            return progress;
        }

        double elapsed = Math.Max(0, time - _frameFromTime);
        (progress, float value) = FrameStyle.Fade(_frameFromProgress, _frameFromValue, _frameActive, elapsed);
        float target = _frameActive ? 1 : 0;
        done = value == target && progress == target;
        return value;
    }

    public bool IsAnimating => ActiveTrackCount > 0;

    /// <summary>
    /// A looping visual (a spinner) was drawn in the last frame and the window isn't hidden: the next frame is due
    /// at the display's pace. Removed, scrolled out, transparent or in a hidden window, a loop draws nothing.
    /// </summary>
    public bool IsLooping => _loopsDrawn && !IsHidden;

    /// <summary>
    /// The window is minimised or hidden, or the screen is locked: nothing drawn would be seen, so no frame is drawn
    /// until it is shown again, which redraws it.
    /// </summary>
    public bool IsHidden => _hidden || _screenLocked;
    private bool _loopsDrawn, _hidden, _screenLocked;

    /// <summary>
    /// Advances all springs to <paramref name="time"/> and retires settled ones.
    /// Returns true if anything is still animating (another frame will be needed).
    /// </summary>
    public bool Tick(double time)
    {
        Compact();
        int active = 0;
        for (int i = 0; i < _count; i++)
        {
            ref Visual visual = ref _visuals[i];
            if (!visual.Live && !visual.Overscrolled)
            {
                continue;
            }

            if (visual.Overscrolled)
            {
                _frameStale = true;
                if (time - _details[visual.Detail].LastScrollInput >= OverscrollRelease)
                {
                    visual.Overscrolled = false;
                    ClampScroll(ref visual, time, BounceBackSpring);
                    visual.Live = true;
                }
                else
                {
                    active++; // keep frames coming until the release check fires
                }
            }

            int moving = _tracks.Update(visual.TrackSlot, time, out uint moved);
            _frameStale |= (moved & PlacingChannels) != 0;
            active += moving;
            bool any = moving > 0;

            if (visual.Extra != 0)
            {
                int extraMoving = _extraTracks.Update(_extras[visual.Extra].Tracks, time, out uint extraMoved);
                _frameStale |= (extraMoved & TrailChannels) != 0;
                active += extraMoving;
                any |= extraMoving > 0;
            }

            if (visual.Xf != 0)
            {
                ref XformChannels xformTracks = ref _xforms[visual.Xf].Tracks;
                for (int channel = 0; channel < XformChannelCount; channel++)
                {
                    ref SpringTrack track = ref xformTracks[channel];
                    if (!track.IsActive)
                    {
                        continue;
                    }

                    _frameStale = true;
                    if (track.Update(time))
                    {
                        active++;
                        any = true;
                    }
                }
            }

            if (!any && !visual.Overscrolled)
            {
                visual.Live = false;
                visual.Resample = true;
                _frameStale = true;
            }
        }

        active += TickWindowColors(time);
        if (_frameFading)
        {
            FrameActiveAt(time, out bool done);
            if (done)
            {
                _frameFading = false;
            }
            else
            {
                active++;
            }

            NeedsRedraw = true;
        }

        ActiveTrackCount = active;
        _lastSampleTime = time;
        if (_retiringGroups > 0)
        {
            SweepRetired();
        }

        return active > 0;
    }

    private long[] _orderKeys = new long[64], _orderSpare = new long[64];

    /// <summary>
    /// When the next timed redraw is due (a caret blink toggle), or +∞. The render loop sleeps until
    /// then instead of forever; once the caret stops blinking there is no deadline and idle is zero frames again.
    /// </summary>
    public double NextDeadline(double now)
    {
        double due = _settlePending ? _settleAt : double.PositiveInfinity;
        if (_resizedFrames > 0)
        {
            due = Math.Min(due, _resizedAt);
        }

        if (_caretVisual == 0 || now - _caretEpoch >= CaretBlinkTimeout)
        {
            return due;
        }

        long phase = BlinkPhase(now);
        return Math.Min(due, _caretEpoch + ((phase + 1) * CaretBlinkHalfPeriod));
    }

    /// <summary>Marks a redraw if a timed change (caret blink) happened since the last frame drew the caret.</summary>
    public void CheckTimers(double now)
    {
        if (_caretVisual != 0 && _drawnBlinkPhase != BlinkPhase(now))
        {
            NeedsRedraw = true;
        }

        if (_settlePending && now >= _settleAt)
        {
            // Text whose size or transform stopped changing is redrawn sharp at its exact size.
            _settlePending = false;
            NeedsRedraw = true;
        }

        if (_resizedFrames > 0 && now >= _resizedAt)
        {
            _resizedFrames--;
            _resizedAt = now + ResizeFrameGap;
            NeedsRedraw = true;
        }
    }

    /// <summary>The caret's visual and rect relative to it (tests, IME placement); false if hidden.</summary>
    public bool TryGetCaret(out int visualId, out Vector3 caret)
    {
        visualId = _caretVisual;
        caret = _caret;
        return _caretVisual != 0;
    }

    /// <summary>Visual whose decorations are shown, and how many (tests).</summary>
    public int DecorationCount(int visualId) => _decoVisual == visualId ? _decoCount : 0;

    /// <summary>
    /// The visual's text rectangles of one kind (BoxRect, LineRect, SelectRect), relative to it; returns how many
    /// (tests).
    /// </summary>
    public int GetTextRects(int visualId, CommandKind kind, Span<Vector4> output)
    {
        if (!_indexById.TryGetValue(visualId, out int index))
        {
            return 0;
        }

        ref Detail detail = ref _details[_visuals[index].Detail];
        int count = 0;
        for (int slot = detail.RectStart; slot < detail.RectStart + detail.RectFill; slot++)
        {
            if (_rects[slot].Kind == kind)
            {
                if (count < output.Length)
                {
                    output[count] = _rects[slot].Rect;
                }

                count++;
            }
        }

        return count;
    }

    /// <summary>The colour a text visual's glyph was sent with, 0xRRGGBB, or -1 for the visual's own.</summary>
    internal int GetGlyphInk(int visualId, int glyph) =>
        _indexById.TryGetValue(visualId, out int index) && glyph < _visuals[index].GlyphFill
            ? (int)_glyphs[_visuals[index].GlyphStart + glyph].Ink - 1
            : -1;

    /// <summary>Where a text visual's glyph was sent, in its own space.</summary>
    internal System.Numerics.Vector2 GetGlyphAt(int visualId, int glyph) =>
        _indexById.TryGetValue(visualId, out int index) && glyph < _visuals[index].GlyphFill
            ? new(_glyphs[_visuals[index].GlyphStart + glyph].X, _glyphs[_visuals[index].GlyphStart + glyph].Y)
            : default;

    public (int Count, int Font, float Size) GetTextRun(int visualId) =>
        _indexById.TryGetValue(visualId, out int index)
            ? (_visuals[index].GlyphFill, _visuals[index].Font, _visuals[index].FontSize)
            : default;

    private static Vector4 ToVector(RectF rect) => new(rect.X, rect.Y, rect.Width, rect.Height);

    /// <summary>
    /// Writes presented bounds and clips (for hit testing on the app side) at <paramref name="time"/>.
    /// </summary>
    public void WriteSnapshot(PresentationSnapshot snapshot, double time)
    {
        ComputeFrame(time);
        Span<PresentationSnapshot.Entry> entries = snapshot.BeginWrite(_count + _boxRectLive);
        for (int world = 1; world < _worldCount; world++)
        {
            ref World transform = ref _worlds[world];
            snapshot.AddTransform(
                new PresentationSnapshot.TransformEntry(transform.Inverse, transform.Matrix, transform.ScreenClip));
        }

        int count = 0;
        for (int i = 0; i < _count; i++)
        {
            ref Frame frame = ref _frame[i];
            // Clipped-out visuals can't be hit; leaving them out keeps the app-side scan short.
            if (_visuals[i].Scrollable)
            {
                ref Detail scroller = ref _details[_visuals[i].Detail];
                snapshot.AddScroll(
                    _visuals[i].Id, new Vector2((float)scroller.BaseScrollX, (float)scroller.BaseScrollY));
            }

            ref Visual visual = ref _visuals[i];
            if (!frame.Visible || visual.RetireGroup != 0 || visual.Id >= InertVisualIds)
            {
                continue; // a closing popup can't be hit, nor a mark
            }
            // Hit testing follows where opacity is heading: an opening popup is clickable from its first frame,
            // and anything under a group fading to 0 stops taking clicks at once.
            ref Detail detail = ref _details[visual.Detail];
            if (detail.BoxRects > 0)
            {
                // A span is hit only in its pieces of each line.
                ReadOnlySpan<TextRect> rects = _rects.AsSpan(detail.RectStart, detail.RectFill);
                foreach (ref readonly TextRect textRect in rects)
                {
                    if (textRect.Kind == CommandKind.BoxRect)
                    {
                        var box = new RectF(
                            frame.Rect.X + textRect.Rect.X,
                            frame.Rect.Y + textRect.Rect.Y,
                            textRect.Rect.Z,
                            textRect.Rect.W);
                        entries[count++] = new PresentationSnapshot.Entry(
                            visual.Id, box, frame.HitAlpha, frame.Clip, frame.World, visual.NoHit);
                    }
                }

                continue;
            }

            entries[count++] = new PresentationSnapshot.Entry(
                visual.Id, frame.Rect, frame.HitAlpha, frame.Clip, frame.World, visual.NoHit);
        }

        snapshot.EndWrite(count);
    }

    /// <summary>Test/diagnostic access to a presented value.</summary>
    public bool TryGetBounds(int id, double time, out RectF bounds)
    {
        if (!_indexById.TryGetValue(id, out int index))
        {
            bounds = default;
            return false;
        }

        Channels tracks = _tracks[_visuals[index].TrackSlot];
        bounds = new RectF(
            (float)tracks[X].Value(time),
            (float)tracks[Y].Value(time),
            (float)tracks[Width].Value(time),
            (float)tracks[Height].Value(time));
        return true;
    }

    private static Vector4 Clamp01(Vector4 value) => Vector4.Clamp(value, Vector4.Zero, Vector4.One);
}
