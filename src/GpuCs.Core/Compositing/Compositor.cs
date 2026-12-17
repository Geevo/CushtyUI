using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using GpuCs.Imaging;
using GpuCs.Motion;
using GpuCs.Platform;
using GpuCs.Scene;
using GpuCs.Text;

namespace GpuCs.Compositing;

/// <summary>
/// Presentation-side state: the presented value of every visual property and the springs moving them.
/// Owned by a single thread (the render thread). It never calls application code, so animations
/// advance without re-running components, event handlers or layout.
/// </summary>
/// <param name="glyphCache">Rasterizes text runs; without one, text visuals draw only their background.</param>
public sealed class Compositor(GlyphCache? glyphCache = null, ImageCache? imageCache = null)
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

    /// <summary>Wheel scrolling: a short critically damped spring, retargeted by every wheel event.</summary>
    public static readonly SpringSpec ScrollSpring = new(0.18, 0);

    /// <summary>Spring back from overscroll once input stops.</summary>
    public static readonly SpringSpec BounceBackSpring = new(0.4, 0);

    /// <summary>
    /// Overscroll beyond the content edge is resisted by this factor and capped at <see cref="MaxOverscroll"/>.
    /// </summary>
    public const double OverscrollResistance = 0.35;
    public const double MaxOverscroll = 120;

    /// <summary>Seconds without scroll input before an overscrolled container springs back.</summary>
    public const double OverscrollRelease = 0.12;

    private const int ChannelCount = 21;

    // Channel indices.
    private const int X = 0, Y = 1, Width = 2, Height = 3;
    private const int Red = 4, Green = 5, Blue = 6, Alpha = 7;
    private const int Radius = 8, Opacity = 9, BorderWidth = 10;
    private const int BorderRed = 11, BorderGreen = 12, BorderBlue = 13, BorderAlpha = 14;
    private const int TextRed = 15, TextGreen = 16, TextBlue = 17, TextAlpha = 18;
    private const int ScrollX = 19, ScrollY = 20;

    [InlineArray(ChannelCount)]
    private struct Channels
    {
        private SpringTrack _element0;
    }

    // Shadow and gradient channels live in a side table: only visuals that use them pay for the tracks.
    private const int ExtraChannelCount = 18;
    private const int ShadowX = 0, ShadowY = 1, ShadowBlur = 2, ShadowSpread = 3, ShadowRed = 4;
    private const int GradientRed = 8, GradientAngle = 12;
    private const int TrailX0 = 13; // trailing bounds, as edges x0, y0, x1, y1 (BoundsTrail)
    private const int BarHover = 17; // 0 to 1 as the pointer comes over a scroll container's bar (ScrollbarHover)

    [InlineArray(ExtraChannelCount)]
    private struct ExtraChannels
    {
        private SpringTrack _element0;
    }

    private struct Extra
    {
        public ExtraChannels Tracks;
        public UI.GradientKind Gradient;
        public float StripeWidth;
        public bool Glass;
        public GlassPrimitive GlassLook;
        public bool Trail;
        public float LiquidBlend;   // > 0: a liquid group
        public int LiquidGroup;     // visual id of the group this is a member of, 0 = none
        public Vector4 BorderSides; // each side's share of the border width; all 0 = whole
        public float BorderLine;    // GpuCs.UI.BorderLine
        public float BarHoverThickness; // what a scrollbar's thumb grows to with the pointer over it; 0 = its own
        public Vector2 Gutter;      // ScrollGutter: the strip right and bottom its content is clipped short of
    }

    private Extra[] _extras = new Extra[8];
    private int _extraTop;
    private int[] _freeExtras = new int[8];
    private int _freeExtraCount;

    private int AllocExtra()
    {
        int slot;
        if (_freeExtraCount > 0)
        {
            slot = _freeExtras[--_freeExtraCount];
        }
        else
        {
            if (_extraTop == _extras.Length)
            {
                Array.Resize(ref _extras, _extraTop * 2);
                CapacityGrowths++;
            }

            slot = _extraTop++;
        }

        ref Extra extra = ref _extras[slot];
        extra = default;
        for (int channel = 0; channel < ExtraChannelCount; channel++)
        {
            bool geometry = channel is <= ShadowSpread or (>= TrailX0 and < BarHover);
            extra.Tracks[channel].RestDelta = geometry ? GeometryRestDelta : ColorRestDelta;
        }

        return slot + 1;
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
        public bool SpinHeld;           // a spin held still at SpinTurn: nothing moves, so no frames are drawn for it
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

    private Xform[] _xforms = new Xform[8];
    private int _xformTop;
    private int[] _freeXforms = new int[8];
    private int _freeXformCount;

    private int AllocXform()
    {
        int slot;
        if (_freeXformCount > 0)
        {
            slot = _freeXforms[--_freeXformCount];
        }
        else
        {
            if (_xformTop == _xforms.Length)
            {
                Array.Resize(ref _xforms, _xformTop * 2);
                CapacityGrowths++;
            }

            slot = _xformTop++;
        }

        ref Xform xform = ref _xforms[slot];
        xform = default;
        xform.OriginX = xform.OriginY = 0.5f;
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

        return slot + 1;
    }

    private void FreeXform(ref Visual visual)
    {
        if (visual.Xf == 0)
        {
            return;
        }

        if (_freeXformCount == _freeXforms.Length)
        {
            Array.Resize(ref _freeXforms, _freeXformCount * 2);
            CapacityGrowths++;
        }

        _freeXforms[_freeXformCount++] = visual.Xf - 1;
        visual.Xf = 0;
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

    private void FreeExtra(ref Visual visual)
    {
        if (visual.Extra == 0)
        {
            return;
        }

        if (_freeExtraCount == _freeExtras.Length)
        {
            Array.Resize(ref _freeExtras, _freeExtraCount * 2);
            CapacityGrowths++;
        }

        _freeExtras[_freeExtraCount++] = visual.Extra - 1;
        visual.Extra = 0;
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
        public Vector4 Base;        // sampled x, y, w, h (before ancestors' scroll offsets)
        public float BaseOpacity;
        public Vector2 BaseScroll;       // presented scroll offset (float copy for snapshots)
        // While its scroll moves: how far its content is drawn from where it rests (see Frame.Carry).
        public Vector2 ScrollCarry;
        public double BaseScrollX, BaseScrollY;
        public int ClipId;          // visual id of the clipping/scrolling ancestor, 0 = none
        public int ClipIndex;       // resolved index of ClipId (-1 = none); see ResolveClips
        public bool Unclipped;      // follows ClipId's scroll offset but is not clipped by it (popups)
        // An opacity group: visuals placed under it inherit its opacity but are not clipped to it.
        public bool PassThrough;
        public bool NoHit;          // the pointer goes through it to what's under (HitTest(false))
        // != 0: visual id of a scroller whose sideways offset this one's children also follow, or, by ScrollXMode,
        // that it is held still against (a table's pinned column) or clipped short of the pinned columns under.
        public int ScrollXId;
        public int ScrollXIndex;    // resolved index of ScrollXId (-1 = none); see ResolveClips
        public ScrollFollowMode ScrollXMode;
        // ScrollFollowMode.Under: where the columns pinned at the start end and those at the end begin, laid out.
        public Vector2 ScrollXLimits;
        public int RetireGroup;     // != 0: closed popup fading out under a ghost id; the group root's ghost id
        public int GlyphStart, GlyphCount, GlyphFill;
        public int RectStart, RectCount, RectFill;  // text rectangles in _rects (spans, underlines, selection)
        public int BoxRects;            // how many of them are BoxRect: then the box is drawn and hit in those
        // A span's pieces together, left, top, right and bottom in the visual: it shows where they do, not wherever its
        // paragraph does, so the spans of a long paragraph out of sight cost a frame nothing.
        public Vector4 BoxExtent;
        public int Font;
        public float FontSize;
        public int Extra;               // shadow/gradient slot in _extras + 1, 0 = none
        public int Xf;                  // transform slot in _xforms + 1, 0 = none
        public int ImageId;             // GpuCs.Imaging.ImageSource.Id, 0 = none
        public ImageFit ImageFit;
        public int PathId;              // GpuCs.Imaging.VectorPath.Id, 0 = none
        public double SizeChangedAt;    // when FontSize last changed (valid once HasSizeChange)
        public bool HasSizeChange;
        public double SizeBucketUntil;  // drawn from size buckets until then (its size is animating)
        public bool Scrollable;
        public bool StickToEnd;         // at the bottom, stays at the bottom as the content grows
        public bool Overscrolled;
        public bool ClipText;           // glyphs and decorations are clipped to the visual itself (text fields)
        public bool Reveal;             // clipped, with what it holds, to its bounds while they spring
        public int PinnedGlyphs;        // the glyphs at the end of its run held still across its scroll (line numbers)
        public float PinnedEdge;        // from its left: what scrolls across is clipped short of it
        public Vector2 ScrollExtent;
        public float ScrollOrigin;      // SetScrollRange: where the content starts in a longer document
        public float ScrollDocument;    // and the document's height, for the scrollbar; 0 for none
        public float ScrollbarSize;      // overlay scrollbar thickness (0 = none)
        public bool ScrollbarDragging;
        public double LastScrollInput;
        // Slot of its spring tracks in _tracks (kept out of line so moving a visual is cheap).
        public int TrackSlot;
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
        public int World;           // index into _worlds; 0 = drawn untransformed
        public int ChildWorld;
        // Double: a 100,000-row list puts content millions of px down, where a float offset only
        // resolves to 0.5 px and smooth scrolling would step. Positions themselves are exact in float.
        public double ChildOffsetX, ChildOffsetY;
        public RectF ChildClip;
        public RectF TextClip;          // a field's own text, caret and marks: ChildClip inside its border
        public Vector4 ClipRadii;       // Clip's corners rounded (tl, tr, br, bl), from rounded clipping ancestors
        public Vector4 ChildClipRadii;  // ChildClip's
        public bool Visible;        // intersects its clip (else culled from drawing and hit testing)
        // Its box is drawn by its liquid group this frame (set and cleared while building the scene).
        public bool InLiquid;

        public float Opacity;       // own opacity times the inherited group opacity
        public float ChildAlpha;    // group opacity passed to visuals placed under this one (= Opacity)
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
    // Each visual's spring tracks (about 1.3 KB), by Visual.TrackSlot. Out of line so that compaction and paint-order
    // sorting, which move visuals, move only the small header: a list scrolling under a large reader moved megabytes a
    // frame.
    private Channels[] _tracks = new Channels[64];
    private int[] _freeTracks = new int[64];
    private int _freeTrackCount, _trackTop;
    private int _count;
    private int _dead; // removed visuals not yet compacted away (see Compact)
    private readonly Dictionary<int, int> _indexById = new(64);
    private double _lastSampleTime = double.NegativeInfinity;
    private double _sizeSettleAt;
    private bool _sizeSettlePending;
    private int _nextOrder;
    private bool _orderDirty;
    private bool _clipsDirty;
    private Frame[] _frame = new Frame[64];
    private double _frameTime = double.NaN;
    private GlyphRef[] _glyphs = new GlyphRef[1024], _glyphsSpare = new GlyphRef[1024];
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
    private readonly SpringTrack[] _windowColors = new SpringTrack[4 * 8];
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
    public int CapacityGrowths { get; private set; }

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

            for (int rect = visual.RectStart; rect < visual.RectStart + visual.RectCount; rect++)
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

    /// <summary>
    /// What the surface is cleared to: the background, or nothing round a window that draws its own shadow.
    /// </summary>
    public ColorF ClearColor => Inset > 0 ? default : Background;

    // The window within the surface, in logical px: what the app draws is cut to it when there is a margin.
    private RectF WindowClip => Inset > 0
        ? new RectF(0, 0, (ViewportPixelWidth - (2 * Inset)) / Scale, (ViewportPixelHeight - (2 * Inset)) / Scale)
        : RectF.Infinite;
    public ColorF Background { get; private set; } = new(0.08f, 0.08f, 0.1f);

    /// <summary>
    /// How a window drawing its own frame draws it: its shadow, corners and outline (the desktop's by default).
    /// </summary>
    public FrameStyle FrameStyle { get; set; } = FrameStyle.Current;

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
    public bool IsLooping => _loopsDrawn && !_hidden;

    /// <summary>
    /// The window is minimised or hidden: nothing drawn would be seen, so no frame is drawn until it is shown again,
    /// which redraws it.
    /// </summary>
    public bool IsHidden => _hidden;
    private bool _loopsDrawn, _hidden;

    public void Apply(in CompositorCommand command)
    {
        // Never start a segment earlier than the last presented sample: that keeps what is on
        // screen continuous even if a command was stamped slightly before the previous frame.
        double time = Math.Max(command.Time, _lastSampleTime);

        switch (command.Kind)
        {
            case CommandKind.CreateVisual:
                CreateVisual(command.VisualId);
                break;
            case CommandKind.RemoveVisual:
                RemoveVisual(command.VisualId);
                break;
            case CommandKind.RetireVisual:
                RetireVisual(command, time);
                break;
            case CommandKind.SetProperty:
                SetProperty(command, time);
                break;
            case CommandKind.SetViewport:
                SetViewport(in command);
                break;
            case CommandKind.SetOrder:
                SetOrder(in command);
                break;
            case CommandKind.SetBackground:
                SetWindowColor(0, command);
                break;
            case CommandKind.Trim:
                Trim();
                break;
            case CommandKind.SetLoop:
                SetLoop(in command);
                break;
            case CommandKind.SetWindowActive:
                SetFrameActive(command.Value.X != 0, time);
                break;
            case CommandKind.SetWindowHidden:
                SetHidden(command.Value.X != 0);
                break;
            case CommandKind.SetChromeColor:
                SetWindowColor(1 + command.VisualId, command);
                break;
            case CommandKind.SetClip:
                SetClip(in command);
                break;
            case CommandKind.SetScrollFollow:
                SetScrollFollow(in command);
                break;
            case CommandKind.SetText:
                SetText(in command, time);
                break;
            case CommandKind.SetImage:
                SetImage(in command);
                break;
            case CommandKind.SetPath:
                SetPath(in command);
                break;
            case CommandKind.SetCaret:
                SetCaret(in command, time);
                break;
            case CommandKind.ClearDecorations:
                _decoVisual = command.VisualId;
                _decoCount = 0;
                break;
            case CommandKind.Highlight:
            case CommandKind.Underline:
                AddDecoration(in command);
                break;
            case CommandKind.TextGlyph:
                AddGlyph(in command);
                break;
            case CommandKind.SetRects:
                SetRects(in command);
                break;
            case CommandKind.BoxRect:
            case CommandKind.LineRect:
            case CommandKind.SelectRect:
            case CommandKind.InactiveSelectRect:
            case CommandKind.SpellRect:
            case CommandKind.MatchRect:
            case CommandKind.PlotStyle:
            case CommandKind.PlotPoint:
                AddRect(in command);
                break;
            case CommandKind.SetScrollExtent:
                SetScrollExtent(in command, time);
                break;
            case CommandKind.SetScrollRange:
                SetScrollRange(in command);
                break;
            case CommandKind.ScrollIntoView or CommandKind.ScrollIntoViewCentred:
                ScrollIntoView(in command, time);
                break;
            case CommandKind.ScrollBy:
                ScrollBy(in command, time);
                break;
            case CommandKind.ScrollTo:
                ScrollTo(in command, time);
                break;
            case CommandKind.BoundsShift:
                ShiftBounds(in command);
                break;
            case CommandKind.BoundsFollow:
                FollowBounds(in command);
                break;
            case CommandKind.ScrollShift:
                ShiftScroll(in command, time);
                break;
        }

        // A redraw, with every visual placed again unless only a colour changed.
        bool colourOnly = command.Kind == CommandKind.SetProperty
            && command.Property is VisualProperty.Fill
                or VisualProperty.BorderColor
                or VisualProperty.TextColor
                or VisualProperty.ShadowColor
                or VisualProperty.GradientColor;
        _needsRedraw = true;
        _frameStale |= !colourOnly;
    }

    // The window's size in device pixels, its scale, and the inset of a frame it draws itself.
    private void SetViewport(in CompositorCommand command)
    {
        ViewportPixelWidth = (int)command.Value.X;
        ViewportPixelHeight = (int)command.Value.Y;
        Scale = command.Value.Z;
        Inset = (int)command.Value.W;
    }

    // Where a visual paints among those beside it.
    private void SetOrder(in CompositorCommand command)
    {
        if (_indexById.TryGetValue(command.VisualId, out int index) && _visuals[index].Order != (int)command.Value.X)
        {
            _visuals[index].Order = (int)command.Value.X;
            _orderDirty = true;
        }
    }

    // Minimised or hidden, nothing is drawn; shown again, it is redrawn.
    private void SetHidden(bool hidden)
    {
        _hidden = hidden;
        if (!_hidden)
        {
            NeedsRedraw = true;
        }
    }

    // What clips a visual, and whether it is drawn past that, passes its clip on unchanged, or is hit.
    private void SetClip(in CompositorCommand command)
    {
        if (_indexById.TryGetValue(command.VisualId, out int index))
        {
            ref Visual visual = ref _visuals[index];
            visual.ClipId = (int)command.Value.X;
            visual.Unclipped = command.Value.Y != 0;
            visual.PassThrough = command.Value.Z != 0;
            visual.NoHit = command.Value.W != 0;
            _clipsDirty = true;
        }
    }

    // The scroller a visual follows rather than its parent's, how, and within what.
    private void SetScrollFollow(in CompositorCommand command)
    {
        if (_indexById.TryGetValue(command.VisualId, out int index))
        {
            ref Visual visual = ref _visuals[index];
            visual.ScrollXId = (int)command.Value.X;
            visual.ScrollXMode = (ScrollFollowMode)(int)command.Value.Y;
            visual.ScrollXLimits = new Vector2(command.Value.Z, command.Value.W);
            _clipsDirty = true;
            NeedsRedraw = true;
        }
    }

    // A visual's text begins: its glyphs follow, one command each (AddGlyph).
    private void SetText(in CompositorCommand command, double time)
    {
        if (_indexById.TryGetValue(command.VisualId, out int index))
        {
            BeginText(ref _visuals[index], (int)command.Value.X, (int)command.Value.Y, command.Value.Z, time);
            _visuals[index].ClipText = command.Value.W != 0;
        }
    }

    private void SetImage(in CompositorCommand command)
    {
        if (_indexById.TryGetValue(command.VisualId, out int index))
        {
            _visuals[index].ImageId = (int)command.Value.X;
            _visuals[index].ImageFit = (ImageFit)(int)command.Value.Y;
        }
    }

    private void SetPath(in CompositorCommand command)
    {
        if (_indexById.TryGetValue(command.VisualId, out int index))
        {
            _visuals[index].PathId = (int)command.Value.X;
        }
    }

    // A glyph of the text SetText began, as long as there is room for the count it gave.
    private void AddGlyph(in CompositorCommand command)
    {
        if (!_indexById.TryGetValue(command.VisualId, out int index))
        {
            return;
        }

        ref Visual visual = ref _visuals[index];
        if (visual.GlyphFill < visual.GlyphCount)
        {
            _glyphs[visual.GlyphStart + visual.GlyphFill++] = new GlyphRef
            {
                Glyph = (uint)command.Value.X,
                X = command.Value.Y,
                Y = command.Value.Z,
                Ink = (uint)command.Value.W,
            };
        }
    }

    // A visual's rectangles begin: its marks, a span's pieces or a plot's points follow, one command each (AddRect).
    private void SetRects(in CompositorCommand command)
    {
        if (_indexById.TryGetValue(command.VisualId, out int index))
        {
            BeginRects(ref _visuals[index], (int)command.Value.X);
        }
    }

    // Where a long document's scroll offset starts, and how far it goes: the part laid out is less than the whole.
    private void SetScrollRange(in CompositorCommand command)
    {
        if (_indexById.TryGetValue(command.VisualId, out int index))
        {
            _visuals[index].ScrollOrigin = command.Value.X;
            _visuals[index].ScrollDocument = command.Value.Y;
        }
    }

    private void ScrollIntoView(in CompositorCommand command, double time)
    {
        if (_indexById.TryGetValue(command.VisualId, out int index))
        {
            bool centred = command.Kind == CommandKind.ScrollIntoViewCentred;
            _visuals[index].Live = true;
            Reveal(ref _visuals[index], command.Value, time, centred);
        }
    }

    // Scrolled by a step: within this scroller only, or passed on to the one around it at its end.
    private void ScrollBy(in CompositorCommand command, double time)
    {
        if (!_indexById.TryGetValue(command.VisualId, out int index))
        {
            return;
        }

        _visuals[index].Live = true;
        if (command.Value.Z != 0)
        {
            ScrollWithin(index, command.Value.X, command.Value.Y, time);
        }
        else
        {
            ScrollChain(index, command.Value.X, command.Value.Y, time);
        }
    }

    private void ScrollTo(in CompositorCommand command, double time)
    {
        if (_indexById.TryGetValue(command.VisualId, out int index))
        {
            _visuals[index].Live = true;
            ScrollTo(ref _visuals[index], command.Value, time);
        }
    }

    // Where a visual is moves by so much, and its springs with it: what it was doing goes on from there.
    private void ShiftBounds(in CompositorCommand command)
    {
        if (_indexById.TryGetValue(command.VisualId, out int index))
        {
            ref Channels carried = ref _tracks[_visuals[index].TrackSlot];
            carried[X].Shift(command.Value.X);
            carried[Y].Shift(command.Value.Y);
        }
    }

    // A visual that turns, pulses or sweeps for as long as it's there.
    private void SetLoop(in CompositorCommand command)
    {
        if (!_indexById.TryGetValue(command.VisualId, out int index))
        {
            return;
        }

        ref Visual visual = ref _visuals[index];
        if (visual.Xf == 0)
        {
            if (command.Value.X == 0)
            {
                return;
            }

            visual.Xf = AllocXform();
            _xforms[visual.Xf - 1].OriginX = _xforms[visual.Xf - 1].OriginY = 0.5f;
        }

        ref Xform xform = ref _xforms[visual.Xf - 1];
        var kind = (LoopKind)command.Value.X;
        bool held = kind == LoopKind.Spin && command.Value.Z != 0;
        if (kind == LoopKind.Spin && xform.Loop == LoopKind.Spin)
        {
            // Held, resumed or turning at a new speed, a spin goes on from the angle it has now rather than
            // jumping to the one the clock gives the new speed.
            float angle = SpinAngle(xform, command.Time) % 360;
            xform.LoopPeriod = command.Value.Y;
            xform.SpinHeld = false;
            xform.SpinTurn = held
                ? angle
                : angle - SpinAngle(xform with { SpinTurn = 0 }, command.Time);
        }
        else
        {
            xform.SpinTurn = 0;
        }

        xform.SpinHeld = held;
        xform.Loop = kind;
        xform.LoopPeriod = command.Value.Y;
        xform.LoopFrom = held ? 0 : command.Value.Z;
        xform.LoopSpan = command.Value.W;
        NeedsRedraw = true;
    }

    private void SetCaret(in CompositorCommand command, double time)
    {
        if (command.Value.Z > 0)
        {
            _caretVisual = command.VisualId;
            _caret = new Vector3(command.Value.X, command.Value.Y, command.Value.Z);
            _caretEpoch = time;
            _drawnBlinkPhase = -1;
        }
        else if (_caretVisual == command.VisualId)
        {
            _caretVisual = 0;
        }
    }

    // A highlight or an underline of the one visual that has them: another's clears them first.
    private void AddDecoration(in CompositorCommand command)
    {
        if (_decoVisual != command.VisualId)
        {
            _decoVisual = command.VisualId;
            _decoCount = 0;
        }

        if (_decoCount == _decoRects.Length)
        {
            Array.Resize(ref _decoRects, _decoCount * 2);
            Array.Resize(ref _decoUnderline, _decoCount * 2);
            CapacityGrowths++;
        }

        _decoRects[_decoCount] = command.Value;
        _decoUnderline[_decoCount++] = command.Kind == CommandKind.Underline;
    }

    private void AddRect(in CompositorCommand command)
    {
        if (!_indexById.TryGetValue(command.VisualId, out int index))
        {
            return;
        }

        ref Visual visual = ref _visuals[index];
        if (visual.RectFill < visual.RectCount)
        {
            _rects[visual.RectStart + visual.RectFill++] = new TextRect
            {
                Rect = command.Value,
                Kind = command.Kind,
            };
            if (command.Kind == CommandKind.BoxRect)
            {
                bool firstPiece = visual.BoxRects == 0;
                visual.BoxExtent = Extend(visual.BoxExtent, command.Value, firstPiece);
                visual.BoxRects++;
                _boxRectLive++;
            }
        }
    }

    private void SetScrollExtent(in CompositorCommand command, double time)
    {
        if (!_indexById.TryGetValue(command.VisualId, out int index))
        {
            return;
        }

        ref Visual visual = ref _visuals[index];
        visual.Live = true;
        if (float.IsNaN(command.Value.X))
        {
            StopScrolling(ref visual);
            return;
        }

        // At the bottom (or heading there) before the content grew: go on to the new bottom, as a chat or
        // a log does when a line comes in. Scrolled up to read, it stays where it is.
        bool atEnd = visual.Scrollable && visual.StickToEnd && !visual.ScrollbarDragging
            && _tracks[visual.TrackSlot][ScrollY].Target >= MaxScroll(ref visual, 1) - 1;
        visual.Scrollable = true;
        visual.StickToEnd = command.Value.W != 0;
        visual.ScrollExtent = new Vector2(command.Value.X, command.Value.Y);
        visual.ScrollbarSize = command.Value.Z;
        if (atEnd && visual.StickToEnd)
        {
            ref SpringTrack end = ref _tracks[visual.TrackSlot][ScrollY];
            double bottom = MaxScroll(ref visual, 1);
            if (bottom > end.Target)
            {
                end.AnimateTo(bottom, ScrollSpring, time);
                if (end.IsActive)
                {
                    ActiveTrackCount++;
                }
            }
        }
        // Content shrank under the offset (a filtered list, deleted text): jump to the new end,
        // as browsers do. Springing back would sweep through every row in between, and a
        // virtualised list would re-render for each page it passed.
        if (!visual.Overscrolled)
        {
            SnapScrollIntoRange(ref visual);
        }
    }

    // A visual put where another is going, on its way with it.
    private void FollowBounds(in CompositorCommand command)
    {
        if (_indexById.TryGetValue(command.VisualId, out int followerIndex)
            && _indexById.TryGetValue((int)command.Value.X, out int ledIndex))
        {
            ref Channels follower = ref _tracks[_visuals[followerIndex].TrackSlot];
            ref Channels led = ref _tracks[_visuals[ledIndex].TrackSlot];
            follower[X] = led[X];
            follower[X].Shift(command.Value.Y);
            follower[Y] = led[Y];
            follower[Y].Shift(command.Value.Z);
            if (follower[X].IsActive || follower[Y].IsActive)
            {
                ActiveTrackCount++; // corrected on next Tick
            }
        }
    }

    // Content came or went above what a scroller shows: what's on screen stays where it is.
    private void ShiftScroll(in CompositorCommand command, double time)
    {
        if (!_indexById.TryGetValue(command.VisualId, out int index))
        {
            return;
        }

        ref Visual visual = ref _visuals[index];
        visual.Live = true;
        if (visual.Scrollable)
        {
            ref Channels tracks = ref _tracks[visual.TrackSlot];
            // Rows above measured as they came into view, on the way to the end of a list that keeps to its
            // end (jump to the newest message): holding them still would stop that many pixels short of the
            // end, and then the list no longer follows what comes in. It goes on to the end instead.
            bool toEnd = visual.StickToEnd
                && !visual.ScrollbarDragging
                && tracks[ScrollY].Target >= MaxScroll(ref visual, 1) - 1;
            if (command.Value.X != 0)
            {
                tracks[ScrollX].Shift(command.Value.X);
            }

            if (command.Value.Y != 0)
            {
                tracks[ScrollY].Shift(command.Value.Y);
            }

            if (toEnd && tracks[ScrollY].Target != MaxScroll(ref visual, 1))
            {
                if (tracks[ScrollY].IsActive)
                {
                    tracks[ScrollY].AnimateTo(MaxScroll(ref visual, 1), ScrollSpring, time);
                }
                else
                {
                    tracks[ScrollY].Snap(MaxScroll(ref visual, 1));
                }
            }
        }
    }

    private void CreateVisual(int id)
    {
        if (_indexById.ContainsKey(id))
        {
            return;
        }

        if (_count == _visuals.Length)
        {
            Compact();
        }

        if (_count == _visuals.Length)
        {
            Array.Resize(ref _visuals, _count * 2);
            CapacityGrowths++;
        }

        int slot = TakeTracks();
        ref Visual visual = ref _visuals[_count];
        visual = default;
        visual.TrackSlot = slot;
        _tracks[slot] = default;
        visual.Id = id;
        visual.ClipIndex = -1;
        visual.ScrollXIndex = -1;
        visual.Live = true;
        // Default: paint on top of everything created before. Keeps creation order for callers that never set it.
        visual.Order = _nextOrder++;
        if (_count > 0 && _visuals[_count - 1].Order > visual.Order)
        {
            _orderDirty = true;
        }

        _tracks[visual.TrackSlot][Opacity] = new SpringTrack(1);
        _tracks[visual.TrackSlot][Alpha] = new SpringTrack(1);
        _tracks[visual.TrackSlot][TextRed] = new SpringTrack(1);
        _tracks[visual.TrackSlot][TextGreen] = new SpringTrack(1);
        _tracks[visual.TrackSlot][TextBlue] = new SpringTrack(1);
        _tracks[visual.TrackSlot][TextAlpha] = new SpringTrack(1);
        for (int channel = 0; channel < ChannelCount; channel++)
        {
            // Geometry settles to 1/20 px; colours and opacity to ~1/1000. A position carries the visual's text, which
            // glides in fractions of a pixel while it moves (see EmitGlyphs), so it rests as a transform's move does.
            _tracks[visual.TrackSlot][channel].RestDelta = channel switch
            {
                <= Y or ScrollX or ScrollY => MoveRestDelta,
                <= Height or Radius or BorderWidth => GeometryRestDelta,
                _ => ColorRestDelta,
            };

        }

        int capacity = _indexById.Capacity;
        _indexById[id] = _count;
        if (_indexById.Capacity != capacity)
        {
            CapacityGrowths++;
        }

        _count++;
        _clipsDirty = true;
    }

    private int TakeTracks()
    {
        if (_freeTrackCount > 0)
        {
            return _freeTracks[--_freeTrackCount];
        }

        if (_trackTop == _tracks.Length)
        {
            Array.Resize(ref _tracks, _trackTop * 2);
            Array.Resize(ref _freeTracks, _trackTop * 2);
            CapacityGrowths++;
        }

        return _trackTop++;
    }

    private void RemoveVisual(int id)
    {
        if (!_indexById.Remove(id, out int index))
        {
            return;
        }

        if (_caretVisual == id)
        {
            _caretVisual = 0;
        }

        if (_decoVisual == id)
        {
            _decoCount = 0;
        }

        ref Visual visual = ref _visuals[index];
        _glyphLive -= visual.GlyphCount;
        _rectLive -= visual.RectCount;
        _boxRectLive -= visual.BoxRects;
        FreeExtra(ref visual);
        FreeXform(ref visual);
        // Leave a hole and close the holes once, before anything next walks the visuals: a list window
        // shift removes hundreds of rows in one batch, and shifting the array down for each of them
        // (to keep paint order) cost 15 µs a row, 4.5 ms of a 240 Hz scrollbar drag's frame.
        int slot = visual.TrackSlot;
        visual = default;
        visual.TrackSlot = slot; // freed by Compact, once the hole is closed
        visual.Dead = true;
        visual.ClipIndex = -1;
        visual.ScrollXIndex = -1;
        _dead++;
        _clipsDirty = true;
    }

    /// <summary>
    /// Closes the holes <see cref="RemoveVisual"/> left, keeping paint order. One pass for any number of them.
    /// </summary>
    private void Compact()
    {
        if (_dead == 0)
        {
            return;
        }

        int write = 0;
        for (int read = 0; read < _count; read++)
        {
            if (_visuals[read].Dead)
            {
                _freeTracks[_freeTrackCount++] = _visuals[read].TrackSlot;
                continue;
            }

            if (write != read)
            {
                _visuals[write] = _visuals[read];
                _indexById[_visuals[write].Id] = write;
            }

            write++;
        }

        Array.Clear(_visuals, write, _count - write);
        _count = write;
        _dead = 0;
        _clipsDirty = true;
    }

    /// <summary>How many visuals, springs and glyphs the arrays hold room for (tests).</summary>
    internal (int Visuals, int Tracks, int Glyphs) Capacity => (_visuals.Length, _tracks.Length, _glyphs.Length);

    /// <summary>How many times <see cref="Trim"/> ran (tests).</summary>
    internal int Trims { get; private set; }

    /// <summary>
    /// Gives back what grew for a busier moment (<see cref="CommandKind.Trim"/>): the visuals close up, and their
    /// arrays, their springs (renumbered in the visuals' own order), the paint order's keys, the frame and the glyph
    /// and text-rect runs shrink to what is live where each holds four times that. Nothing drawn changes.
    /// </summary>
    public void Trim()
    {
        Trims++;
        Compact();
        int visuals = Collections.Capacity.Trimmed(_visuals.Length, _count, 64);
        if (visuals < _visuals.Length)
        {
            Array.Resize(ref _visuals, visuals);
        }

        if (_frame.Length > _visuals.Length)
        {
            _frame = new Frame[_visuals.Length];
            _frameStale = true;
        }

        if (_orderKeys.Length > _visuals.Length)
        {
            _orderKeys = new long[_visuals.Length];
            _orderSpare = new long[_visuals.Length];
            _orderDirty = true;
        }

        int tracks = Collections.Capacity.Trimmed(_tracks.Length, _count, 64);
        if (tracks < _tracks.Length)
        {
            var kept = new Channels[tracks];
            for (int i = 0; i < _count; i++)
            {
                kept[i] = _tracks[_visuals[i].TrackSlot];
                _visuals[i].TrackSlot = i;
            }

            _tracks = kept;
            _freeTracks = new int[tracks];
            _freeTrackCount = 0;
            _trackTop = _count;
        }

        // CompactGlyphs and CompactRects copy the live runs into the spare buffer, which becomes the buffer.
        int glyphs = Collections.Capacity.Trimmed(_glyphs.Length, _glyphLive, 1024);
        if (glyphs < _glyphs.Length)
        {
            _glyphsSpare = new GlyphRef[glyphs];
            CompactGlyphs(0);
        }

        int rects = Collections.Capacity.Trimmed(_rects.Length, _rectLive, 64);
        if (rects < _rects.Length)
        {
            _rectsSpare = new TextRect[rects];
            CompactRects(0);
        }

        Collections.Capacity.TrimExcess(_indexById, 64);
        Collections.Capacity.GiveBack(); // the last of a rest's trims: the app's tree trimmed before it sent this
    }

    /// <summary>Fade used when a popup closes.</summary>
    public static readonly SpringSpec RetireFade = new(0.12);

    private int _nextGhostId = -1;
    private int _retiringGroups;
    private int[] _retireOld = new int[16], _retireNew = new int[16];

    /// <summary>Visuals still painting after their popup closed (tests/diagnostics).</summary>
    public int RetiringVisualCount { get; private set; }

    private void RetireVisual(in CompositorCommand command, double time)
    {
        Compact();
        if (!_indexById.TryGetValue(command.VisualId, out int root))
        {
            return;
        }

        int group = _nextGhostId;
        int renamed = 0;
        RenameToGhost(root, group, ref renamed);
        ref SpringTrack fade = ref _tracks[_visuals[root].TrackSlot][Opacity];
        if (command.Value.X == 0)
        {
            fade.AnimateTo(0, RetireFade, time); // a popup closing
        }
        else if (command.Value.Y != 0)
        {
            if (command.SpringDuration > 0)
            {
                fade.AnimateTo(0, new SpringSpec(command.SpringDuration, command.SpringBounce), time);
            }
            else
            {
                fade.Snap(0);
            }
        }

        if (fade.IsActive)
        {
            ActiveTrackCount++;
        }

        _visuals[root].Live = true;
        _retiringGroups++;
        // Descendants paint after the root (pre-order); they are the visuals whose clip ancestor was renamed.
        for (int j = root + 1; j < _count; j++)
        {
            ref Visual visual = ref _visuals[j];
            int renamedAt = Array.IndexOf(_retireOld, visual.ClipId, 0, renamed);
            if (renamedAt < 0)
            {
                continue;
            }

            visual.ClipId = _retireNew[renamedAt];
            if (visual.RetireGroup == 0)
            {
                RenameToGhost(j, group, ref renamed);
            }
        }

        _clipsDirty = true;
        _orderDirty = true;
    }

    private void RenameToGhost(int index, int group, ref int renamed)
    {
        ref Visual visual = ref _visuals[index];
        if (renamed == _retireOld.Length)
        {
            Array.Resize(ref _retireOld, renamed * 2);
            Array.Resize(ref _retireNew, renamed * 2);
            CapacityGrowths++;
        }

        int ghost = _nextGhostId--;
        if (_nextGhostId == int.MinValue)
        {
            _nextGhostId = -1;
        }

        _retireOld[renamed] = visual.Id;
        _retireNew[renamed++] = ghost;
        _indexById.Remove(visual.Id);
        if (_caretVisual == visual.Id)
        {
            _caretVisual = 0;
        }

        if (_decoVisual == visual.Id)
        {
            _decoCount = 0;
        }

        _indexById[ghost] = index;
        visual.Id = ghost;
        visual.RetireGroup = group;
        visual.Order += 1 << 28; // stay above live content until gone
        RetiringVisualCount++;
    }

    private static bool XformMoving(ref Xform xform)
    {
        ref XformChannels tracks = ref xform.Tracks;
        return tracks[MoveX].IsActive
            || tracks[MoveY].IsActive
            || tracks[ScaleX].IsActive
            || tracks[ScaleY].IsActive
            || tracks[Rotation].IsActive;
    }

    private void SweepRetired()
    {
        Compact();
        for (int i = 0; i < _count; i++)
        {
            ref Visual visual = ref _visuals[i];
            if (visual.RetireGroup != visual.Id
                || _tracks[visual.TrackSlot][Opacity].IsActive
                || (visual.Xf != 0 && XformMoving(ref _xforms[visual.Xf - 1])))
            {
                continue;
            }

            int group = visual.Id;
            _retiringGroups--;
            int write = 0;
            for (int read = 0; read < _count; read++)
            {
                ref Visual other = ref _visuals[read];
                if (other.RetireGroup == group)
                {
                    _indexById.Remove(other.Id);
                    _glyphLive -= other.GlyphCount;
                    _rectLive -= other.RectCount;
                    _boxRectLive -= other.BoxRects;
                    FreeExtra(ref other);
                    FreeXform(ref other);
                    _freeTracks[_freeTrackCount++] = other.TrackSlot;
                    RetiringVisualCount--;
                    continue;
                }

                if (write != read)
                {
                    _visuals[write] = other;
                    _indexById[other.Id] = write;
                }

                write++;
            }

            for (int slot = write; slot < _count; slot++)
            {
                _visuals[slot] = default;
            }

            _count = write;
            _clipsDirty = true;
            NeedsRedraw = true;
            i = -1; // indices moved: rescan for other settled groups
            if (_retiringGroups == 0)
            {
                return;
            }
        }
    }

    private void SetProperty(in CompositorCommand command, double time)
    {
        if (!_indexById.TryGetValue(command.VisualId, out int index))
        {
            return;
        }

        ref Visual visual = ref _visuals[index];
        visual.Live = true;
        if (command.Property == VisualProperty.Reveal)
        {
            visual.Reveal = command.Value.X != 0;
            return;
        }

        if (command.Property == VisualProperty.PinnedGlyphs)
        {
            visual.PinnedGlyphs = Math.Max(0, (int)command.Value.X);
            visual.PinnedEdge = command.Value.Y;
            NeedsRedraw = true;
            return;
        }

        if (command.Property >= VisualProperty.Glass)
        {
            SetGlassProperty(ref visual, command);
            return;
        }

        if (command.Property >= VisualProperty.Transform)
        {
            SetTransformProperty(ref visual, command, time);
            return;
        }

        if (command.Property >= VisualProperty.Shadow)
        {
            SetExtraProperty(ref visual, command, time);
            return;
        }

        (int first, int count) = command.Property switch
        {
            VisualProperty.Bounds => (X, 4),
            VisualProperty.Fill => (Red, 4),
            VisualProperty.CornerRadius => (Radius, 1),
            VisualProperty.Opacity => (Opacity, 1),
            VisualProperty.BorderWidth => (BorderWidth, 1),
            VisualProperty.BorderColor => (BorderRed, 4),
            VisualProperty.TextColor => (TextRed, 4),
            VisualProperty.ScrollOffset => (ScrollX, 2),
            _ => (0, 0),
        };

        bool animate = command.SpringDuration > 0;
        SpringSpec spec = animate ? new SpringSpec(command.SpringDuration, command.SpringBounce) : default;
        // A list that keeps to its end and is at it (a chat) stays there as it gets shorter or taller: the composer
        // under it growing a line moves the newest message up with the list's bottom edge, not behind the composer.
        bool keepEnd = command.Property == VisualProperty.Bounds
            && visual.Scrollable
            && visual.StickToEnd
            && !visual.ScrollbarDragging
            && _tracks[visual.TrackSlot][ScrollY].Target >= MaxScroll(ref visual, 1) - 1;
        // Colours are animated premultiplied, so a fade to or from transparent changes only coverage. Straight
        // RGBA would pass through darker shades: transparent is (0, 0, 0, 0), so a hover fill fading in from
        // it is half as bright at half alpha, darker than what is behind it (a dark flash on every hover change).
        bool color = command.Property is VisualProperty.Fill or VisualProperty.BorderColor or VisualProperty.TextColor;
        for (int i = 0; i < count; i++)
        {
            ref SpringTrack track = ref _tracks[visual.TrackSlot][first + i];
            double target = color && i < 3 ? command.Value[i] * command.Value[3] : command.Value[i];
            if (animate)
            {
                track.AnimateTo(target, spec, time);
                if (track.IsActive)
                {
                    ActiveTrackCount++; // corrected on next Tick
                }
            }
            else
            {
                track.Snap(target);
            }
        }

        if (keepEnd)
        {
            // On the same spring as the height, so the content's bottom edge moves with the list's.
            ref SpringTrack end = ref _tracks[visual.TrackSlot][ScrollY];
            double bottom = MaxScroll(ref visual, 1);
            if (end.Target != bottom)
            {
                if (animate)
                {
                    end.AnimateTo(bottom, spec, time);
                    if (end.IsActive)
                    {
                        ActiveTrackCount++;
                    }
                }
                else
                {
                    end.Snap(bottom);
                }
            }
        }
    }

    private void SetTransformProperty(ref Visual visual, in CompositorCommand command, double time)
    {
        if (visual.Xf == 0)
        {
            visual.Xf = AllocXform();
        }

        ref Xform xform = ref _xforms[visual.Xf - 1];
        int first = MoveX, count = 4;
        if (command.Property == VisualProperty.Rotation)
        {
            first = Rotation;
            count = 1;
            xform.OriginX = command.Value.Y;
            xform.OriginY = command.Value.Z;
        }

        bool animate = command.SpringDuration > 0;
        SpringSpec spec = animate ? new SpringSpec(command.SpringDuration, command.SpringBounce) : default;
        for (int i = 0; i < count; i++)
        {
            ref SpringTrack track = ref xform.Tracks[first + i];
            if (animate)
            {
                track.AnimateTo(command.Value[i], spec, time);
                if (track.IsActive)
                {
                    ActiveTrackCount++;
                }
            }
            else
            {
                track.Snap(command.Value[i]);
            }
        }

        _xformMoved = true;
    }

    private void SetGlassProperty(ref Visual visual, in CompositorCommand command)
    {
        if (visual.Extra == 0)
        {
            visual.Extra = AllocExtra();
        }

        ref Extra extra = ref _extras[visual.Extra - 1];
        switch (command.Property)
        {
            case VisualProperty.Glass:
                extra.GlassLook.Lens = command.Value;
                break;
            case VisualProperty.GlassLook:
                extra.GlassLook.Look = new Vector4(command.Value.X, command.Value.Y, 0, command.Value.W);
                extra.Glass = command.Value.Z > 0;
                break;
            case VisualProperty.GlassText:
                extra.GlassLook.Text = command.Value;
                break;
            case VisualProperty.GlassRim:
                extra.GlassLook.Rim = command.Value;
                break;
            case VisualProperty.GlassSurface:
                extra.GlassLook.Surface = command.Value;
                break;
            case VisualProperty.BorderSides:
                extra.BorderSides = command.Value;
                break;
            case VisualProperty.BorderLine:
                extra.BorderLine = command.Value.X;
                break;
            case VisualProperty.Liquid:
                extra.LiquidBlend = MathF.Max(0, command.Value.X);
                extra.LiquidGroup = BitConverter.SingleToInt32Bits(command.Value.Y);
                break;
        }
    }

    private void SetExtraProperty(ref Visual visual, in CompositorCommand command, double time)
    {
        if (visual.Extra == 0)
        {
            visual.Extra = AllocExtra();
        }

        ref Extra extra = ref _extras[visual.Extra - 1];
        if (command.Property == VisualProperty.ScrollGutter)
        {
            extra.Gutter = new Vector2(MathF.Max(0, command.Value.X), MathF.Max(0, command.Value.Y));
            return;
        }

        (int first, int count) = command.Property switch
        {
            VisualProperty.Shadow => (ShadowX, 4),
            VisualProperty.ShadowColor => (ShadowRed, 4),
            VisualProperty.GradientColor => (GradientRed, 4),
            VisualProperty.BoundsTrail => (TrailX0, 4),
            VisualProperty.ScrollbarHover => (BarHover, 1),
            _ => (GradientAngle, 1),
        };
        if (command.Property == VisualProperty.ScrollbarHover)
        {
            extra.BarHoverThickness = command.Value.Y;
        }

        if (command.Property == VisualProperty.Gradient)
        {
            extra.Gradient = (UI.GradientKind)(int)command.Value.Y;
            extra.StripeWidth = command.Value.Z;
        }

        Vector4 value = command.Value;
        if (command.Property == VisualProperty.BoundsTrail)
        {
            if (!extra.Trail)
            {
                // First use: the trail starts where the visual is. From zero, a segmented control's pill first moved
                // (after a morph placed it without a trail) by stretching out from the corner of its parent.
                ref Channels bounds = ref _tracks[visual.TrackSlot];
                double x = bounds[X].Value(time), y = bounds[Y].Value(time);
                extra.Tracks[TrailX0].Snap(x);
                extra.Tracks[TrailX0 + 1].Snap(y);
                extra.Tracks[TrailX0 + 2].Snap(x + bounds[Width].Value(time));
                extra.Tracks[TrailX0 + 3].Snap(y + bounds[Height].Value(time));
            }

            extra.Trail = true;
            value = new Vector4(value.X, value.Y, value.X + value.Z, value.Y + value.W);
        }

        bool animate = command.SpringDuration > 0;
        SpringSpec spec = animate ? new SpringSpec(command.SpringDuration, command.SpringBounce) : default;
        bool color = command.Property is VisualProperty.ShadowColor or VisualProperty.GradientColor;
        for (int i = 0; i < count; i++)
        {
            ref SpringTrack track = ref extra.Tracks[first + i];
            double target = color && i < 3 ? value[i] * value[3] : value[i];
            if (animate)
            {
                track.AnimateTo(target, spec, time);
                if (track.IsActive)
                {
                    ActiveTrackCount++;
                }
            }
            else
            {
                track.Snap(target);
            }
        }
    }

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
                if (time - visual.LastScrollInput >= OverscrollRelease)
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

            ref Channels tracks = ref _tracks[visual.TrackSlot];
            bool any = false;
            for (int channel = 0; channel < ChannelCount; channel++)
            {
                ref SpringTrack track = ref tracks[channel];
                if (!track.IsActive)
                {
                    continue;
                }

                _frameStale |= PlacesVisual(channel);
                if (track.Update(time))
                {
                    active++;
                    any = true;
                }
            }

            if (visual.Extra != 0)
            {
                ref ExtraChannels extra = ref _extras[visual.Extra - 1].Tracks;
                for (int channel = 0; channel < ExtraChannelCount; channel++)
                {
                    ref SpringTrack track = ref extra[channel];
                    if (!track.IsActive)
                    {
                        continue;
                    }

                    _frameStale |= channel is >= TrailX0 and < TrailX0 + 4;
                    if (track.Update(time))
                    {
                        active++;
                        any = true;
                    }
                }
            }

            if (visual.Xf != 0)
            {
                ref XformChannels xformTracks = ref _xforms[visual.Xf - 1].Tracks;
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
    /// Sorts the visuals by paint order, stably. Visuals created for new rows of a list belong in the middle of the
    /// order, ahead of everything painted after the list, so an insertion sort shifted each of them past all of that.
    /// Here (order, index) keys are sorted and each visual out of place moves once, following the permutation's cycles.
    /// </summary>
    private void EnsureOrder()
    {
        Compact();
        if (!_orderDirty)
        {
            return;
        }

        _orderDirty = false;
        _clipsDirty = true;
        int count = _count, first = 1;
        while (first < count && _visuals[first - 1].Order <= _visuals[first].Order)
        {
            first++;
        }

        if (first >= count)
        {
            return;
        }

        if (_orderKeys.Length < count)
        {
            _orderKeys = new long[_visuals.Length];
            _orderSpare = new long[_visuals.Length];
            CapacityGrowths++;
        }

        for (int i = 0; i < count; i++)
        {
            _orderKeys[i] = ((long)_visuals[i].Order << 32) | (uint)i;
        }

        MergeRuns(ref _orderKeys, ref _orderSpare, count);
        long[] keys = _orderKeys;
        int start = 0;
        while ((int)(uint)keys[start] == start)
        {
            start++; // stops: the visuals were not in order
        }

        for (int slot = start; slot < count; slot++)
        {
            if ((int)(uint)keys[slot] == slot)
            {
                continue; // in place, or placed by an earlier cycle
            }

            Visual held = _visuals[slot];
            int at = slot;
            while (true)
            {
                int from = (int)(uint)keys[at];
                keys[at] = (keys[at] & ~0xFFFFFFFFL) | (uint)at;
                if (from == slot)
                {
                    _visuals[at] = held;
                    break;
                }

                _visuals[at] = _visuals[from];
                at = from;
            }
        }

        for (int i = start; i < count; i++)
        {
            _indexById[_visuals[i].Id] = i;
        }
    }

    /// <summary>
    /// Sorts <paramref name="keys"/>[0, n) by merging the ascending runs already in it, pairwise, until one is left
    /// (the result may end up in what was the spare: the two are swapped). Near linear for the few runs a frame
    /// makes; no allocation (Array.Sort allocated a little under NativeAOT).
    /// </summary>
    private static void MergeRuns(ref long[] keys, ref long[] spare, int count)
    {
        while (true)
        {
            int runs = 0;
            for (int at = 0; at < count;)
            {
                int mid = at + 1;
                while (mid < count && keys[mid - 1] <= keys[mid])
                {
                    mid++;
                }

                int end = mid;
                if (end < count)
                {
                    end++;
                    while (end < count && keys[end - 1] <= keys[end])
                    {
                        end++;
                    }
                }

                int left = at, right = mid, write = at;
                while (left < mid && right < end)
                {
                    spare[write++] = keys[left] <= keys[right] ? keys[left++] : keys[right++];
                }

                while (left < mid)
                {
                    spare[write++] = keys[left++];
                }

                while (right < end)
                {
                    spare[write++] = keys[right++];
                }

                runs++;
                at = end;
            }

            (keys, spare) = (spare, keys);
            if (runs <= 1)
            {
                return;
            }
        }
    }

    // Text --------------------------------------------------------------------------------------

    private void BeginText(ref Visual visual, int count, int font, float size, double time)
    {
        _glyphLive -= visual.GlyphCount;
        visual.GlyphCount = visual.GlyphFill = 0;
        visual.Font = font;
        if (visual.FontSize != size && visual.FontSize > 0)
        {
            // A second change soon after the first means the size is animating: every frame would
            // otherwise rasterize a new set of glyphs and churn the atlas. Draw from size buckets until
            // it has been still for FontSizeSettle, then once more sharp (a timed redraw).
            if (visual.HasSizeChange && time - visual.SizeChangedAt < FontSizeSettle)
            {
                visual.SizeBucketUntil = time + FontSizeSettle;
                if (!_sizeSettlePending || visual.SizeBucketUntil > _sizeSettleAt)
                {
                    _sizeSettleAt = visual.SizeBucketUntil;
                }

                _sizeSettlePending = true;
            }

            visual.SizeChangedAt = time;
            visual.HasSizeChange = true;
        }

        visual.FontSize = size;
        if (count <= 0)
        {
            return;
        }

        if (_glyphTop + count > _glyphs.Length)
        {
            CompactGlyphs(count);
        }

        visual.GlyphStart = _glyphTop;
        visual.GlyphCount = count;
        _glyphTop += count;
        _glyphLive += count;
    }

    private static Vector4 Extend(Vector4 extent, Vector4 piece, bool first)
    {
        var edges = new Vector4(piece.X, piece.Y, piece.X + piece.Z, piece.Y + piece.W);
        if (first)
        {
            return edges;
        }

        return new Vector4(
            MathF.Min(extent.X, edges.X), MathF.Min(extent.Y, edges.Y),
            MathF.Max(extent.Z, edges.Z), MathF.Max(extent.W, edges.W));
    }

    // Where a span's pieces are, with room for what its glyphs and marks reach past its lines, as EmitGlyphs leaves.
    private static RectF PiecesOf(ref Visual visual, RectF rect)
    {
        float margin = visual.FontSize * 2;
        Vector4 extent = visual.BoxExtent;
        return new RectF(
            rect.X + extent.X - margin,
            rect.Y + extent.Y - margin,
            extent.Z - extent.X + (margin * 2),
            extent.W - extent.Y + (margin * 2));
    }

    private void BeginRects(ref Visual visual, int count)
    {
        _rectLive -= visual.RectCount;
        _boxRectLive -= visual.BoxRects;
        visual.RectCount = visual.RectFill = visual.BoxRects = 0;
        if (count <= 0)
        {
            return;
        }

        if (_rectTop + count > _rects.Length)
        {
            CompactRects(count);
        }

        visual.RectStart = _rectTop;
        visual.RectCount = count;
        _rectTop += count;
        _rectLive += count;
    }

    // Not Compact(): the caller holds a ref into _visuals, which closing holes would move. Dead visuals hold no rects.
    private void CompactRects(int needed)
    {
        if (_rectLive + needed > _rects.Length / 2)
        {
            int size = _rects.Length;
            while (_rectLive + needed > size / 2)
            {
                size *= 2;
            }

            _rectsSpare = new TextRect[size];
            CapacityGrowths++;
        }

        int top = 0;
        for (int i = 0; i < _count; i++)
        {
            ref Visual visual = ref _visuals[i];
            if (visual.RectCount == 0)
            {
                continue;
            }

            Array.Copy(_rects, visual.RectStart, _rectsSpare, top, visual.RectCount);
            visual.RectStart = top;
            top += visual.RectCount;
        }

        (_rects, _rectsSpare) = (_rectsSpare, _rects);
        if (_rectsSpare.Length != _rects.Length)
        {
            _rectsSpare = new TextRect[_rects.Length];
            CapacityGrowths++;
        }

        _rectTop = top;
    }

    // Copies live runs into the spare buffer (no allocation unless the live set itself outgrew it).
    // Not Compact(): the caller holds a ref into _visuals, which closing holes would move (the run went to another
    // visual's slot, and the live count drifted up until the buffer doubled). Dead visuals hold no glyphs.
    private void CompactGlyphs(int needed)
    {
        if (_glyphLive + needed > _glyphs.Length / 2)
        {
            int size = _glyphs.Length;
            while (_glyphLive + needed > size / 2)
            {
                size *= 2;
            }

            _glyphsSpare = new GlyphRef[size];
            CapacityGrowths++;
        }

        int top = 0;
        for (int i = 0; i < _count; i++)
        {
            ref Visual visual = ref _visuals[i];
            if (visual.GlyphCount == 0)
            {
                continue;
            }

            Array.Copy(_glyphs, visual.GlyphStart, _glyphsSpare, top, visual.GlyphCount);
            visual.GlyphStart = top;
            top += visual.GlyphCount;
        }

        (_glyphs, _glyphsSpare) = (_glyphsSpare, _glyphs);
        if (_glyphsSpare.Length != _glyphs.Length)
        {
            _glyphsSpare = new GlyphRef[_glyphs.Length];
            CapacityGrowths++;
        }

        _glyphTop = top;
    }

    // Scrolling ---------------------------------------------------------------------------------

    private double MaxScroll(ref Visual visual, int axis)
    {
        float extent = axis == 0 ? visual.ScrollExtent.X : visual.ScrollExtent.Y;
        double size = _tracks[visual.TrackSlot][axis == 0 ? Width : Height].Target;
        return Math.Max(0, extent - size);
    }

    /// <summary>
    /// Scroll chaining: the container under the pointer takes as much of the delta as it can without
    /// overscrolling, then the remainder moves to the next scrolling ancestor, and so on. Whatever is left
    /// at the ends of every container rubber-bands the innermost one. A container that is mid-bounce
    /// keeps the gesture.
    /// </summary>
    private void ScrollChain(int index, float dx, float dy, double time)
    {
        if (!_visuals[index].Scrollable)
        {
            return;
        }

        double remainingX = dx, remainingY = dy;
        for (int i = index; i >= 0 && (remainingX != 0 || remainingY != 0); i = ScrollParent(i))
        {
            ref Visual visual = ref _visuals[i];
            if (visual.Overscrolled)
            {
                break;
            }

            bool moved = Consume(ref visual, 0, ref remainingX, time);
            moved |= Consume(ref visual, 1, ref remainingY, time);
            if (moved)
            {
                visual.Live = true;
                visual.LastScrollInput = time;
            }
        }

        if (remainingX != 0 || remainingY != 0)
        {
            ScrollBy(ref _visuals[index], (float)remainingX, (float)remainingY, time);
        }
    }

    private void ScrollWithin(int index, float dx, float dy, double time)
    {
        ref Visual visual = ref _visuals[index];
        if (!visual.Scrollable || visual.Overscrolled)
        {
            return;
        }

        double remainingX = dx;
        double remainingY = dy;
        bool moved = Consume(ref visual, 0, ref remainingX, time);
        moved |= Consume(ref visual, 1, ref remainingY, time);
        if (moved)
        {
            visual.Live = true;
            visual.LastScrollInput = time;
        }
    }

    /// <summary>How fast a <see cref="LoopKind.Sweep"/> crosses the window, in px a second: the same over a wide
    /// window as a narrow one, so it passes over what it lights at one pace.</summary>
    public const float SweepSpeed = 900;

    /// <summary>
    /// Nearest scrollable ancestor (through the clip chain), or -1. The chain ends at a popup (a menu, a dialog): what
    /// the scrollers in it can't take rubber-bands them rather than scrolling the page under it, which would carry the
    /// popup, made in the page, away with it.
    /// </summary>
    private int ScrollParent(int index)
    {
        if (_visuals[index].Unclipped)
        {
            return -1;
        }

        int id = _visuals[index].ClipId;
        while (id != 0 && _indexById.TryGetValue(id, out int parent))
        {
            if (_visuals[parent].Scrollable)
            {
                return parent;
            }

            if (_visuals[parent].Unclipped)
            {
                return -1;
            }

            id = _visuals[parent].ClipId;
        }

        return -1;
    }

    /// <summary>Moves one axis within [0, max]; subtracts what was used from <paramref name="delta"/>.</summary>
    private bool Consume(ref Visual visual, int axis, ref double delta, double time)
    {
        if (delta == 0)
        {
            return false;
        }

        ref SpringTrack track = ref _tracks[visual.TrackSlot][ScrollX + axis];
        double max = MaxScroll(ref visual, axis), target = track.Target;
        if (target < 0 || target > max)
        {
            return false;
        }

        double next = Math.Clamp(target + delta, 0, max);
        if (next == target)
        {
            return false;
        }

        track.AnimateTo(next, ScrollSpring, time);
        if (track.IsActive)
        {
            ActiveTrackCount++;
        }

        delta -= next - target;
        if (Math.Abs(delta) < 1e-3)
        {
            delta = 0;
        }

        return true;
    }

    private void ScrollBy(ref Visual visual, float dx, float dy, double time)
    {
        if (!visual.Scrollable)
        {
            return;
        }

        bool any = false;
        for (int axis = 0; axis < 2; axis++)
        {
            double delta = axis == 0 ? dx : dy;
            if (delta == 0)
            {
                continue;
            }

            ref SpringTrack track = ref _tracks[visual.TrackSlot][ScrollX + axis];
            double max = MaxScroll(ref visual, axis);
            if (max <= 0 && track.Target == 0)
            {
                continue; // nothing to scroll on this axis
            }

            double target = track.Target, next = target + delta;
            // Only the part of the movement beyond an edge is resisted.
            if (next > max)
            {
                double from = Math.Max(target, max);
                next = from + ((next - from) * OverscrollResistance);
            }
            else if (next < 0)
            {
                double from = Math.Min(target, 0);
                next = from + ((next - from) * OverscrollResistance);
            }

            next = Math.Clamp(next, -MaxOverscroll, max + MaxOverscroll);
            track.AnimateTo(next, ScrollSpring, time);
            if (track.IsActive)
            {
                ActiveTrackCount++;
            }

            if (next < 0 || next > max)
            {
                visual.Overscrolled = true;
            }

            any = true;
        }

        if (any)
        {
            visual.LastScrollInput = time;
        }
    }

    private void Reveal(ref Visual visual, Vector4 area, double time, bool centred)
    {
        if (!visual.Scrollable)
        {
            return;
        }

        for (int axis = 0; axis < 2; axis++)
        {
            ref SpringTrack track = ref _tracks[visual.TrackSlot][ScrollX + axis];
            double view = _tracks[visual.TrackSlot][axis == 0 ? Width : Height].Target;
            double start = axis == 0 ? area.X : area.Y, end = start + (axis == 0 ? area.Z : area.W);
            double offset = track.Target;
            bool outOfView = end <= offset || start >= offset + view;
            if (centred && outOfView && end - start < view)
            {
                offset = ((start + end) / 2) - (view / 2);
            }
            else if (start < offset)
            {
                offset = start;
            }
            else if (end > offset + view)
            {
                offset = Math.Min(end - view, start); // taller than the view: its start, not flipping between ends
            }

            offset = Math.Clamp(offset, 0, MaxScroll(ref visual, axis));
            if (offset == track.Target)
            {
                continue;
            }

            track.AnimateTo(offset, ScrollSpring, time);
            if (track.IsActive)
            {
                ActiveTrackCount++;
            }
        }
    }

    // CompositorCommand.NoScroll: the content goes back to where it lies, unclipped by a gutter, with no bars.
    private void StopScrolling(ref Visual visual)
    {
        if (visual.Scrollable)
        {
            _tracks[visual.TrackSlot][ScrollX].Snap(0);
            _tracks[visual.TrackSlot][ScrollY].Snap(0);
        }

        // Children are placed by the offset last presented, not the tracks: it goes with them.
        visual.BaseScrollX = 0;
        visual.BaseScrollY = 0;
        visual.BaseScroll = default;
        visual.ScrollCarry = default;
        visual.Scrollable = false;
        visual.StickToEnd = false;
        visual.Overscrolled = false;
        visual.ScrollbarDragging = false;
        visual.ScrollExtent = default;
        visual.ScrollbarSize = 0;
        if (visual.Extra != 0)
        {
            _extras[visual.Extra - 1].Gutter = default;
        }
    }

    private void ScrollTo(ref Visual visual, Vector4 value, double time)
    {
        if (!visual.Scrollable)
        {
            return;
        }

        var mode = (ScrollToMode)(int)value.Z;
        visual.ScrollbarDragging = value.W != 0;
        for (int axis = 0; axis < 2; axis++)
        {
            ref SpringTrack track = ref _tracks[visual.TrackSlot][ScrollX + axis];
            double max = MaxScroll(ref visual, axis);
            if (mode == ScrollToMode.Hold)
            {
                track.Snap(Math.Clamp(track.Value(time), 0, max));
                visual.Overscrolled = false;
                continue;
            }

            double amount = axis == 0 ? value.X : value.Y;
            if (double.IsNaN(amount))
            {
                continue;
            }

            double wanted = mode == ScrollToMode.AnimateBy ? Math.Clamp(track.Target, 0, max) + amount : amount;
            double target = Math.Clamp(wanted, 0, max);
            visual.Overscrolled = false;
            if (mode == ScrollToMode.Snap)
            {
                track.Snap(target);
                continue;
            }

            if (target == track.Target)
            {
                continue;
            }

            track.AnimateTo(target, ScrollSpring, time);
            if (track.IsActive)
            {
                ActiveTrackCount++;
            }
        }
    }

    private void ClampScroll(ref Visual visual, double time, in SpringSpec spring)
    {
        for (int axis = 0; axis < 2; axis++)
        {
            ref SpringTrack track = ref _tracks[visual.TrackSlot][ScrollX + axis];
            double clamped = Math.Clamp(track.Target, 0, MaxScroll(ref visual, axis));
            if (clamped == track.Target)
            {
                continue;
            }

            track.AnimateTo(clamped, spring, time);
            if (track.IsActive)
            {
                ActiveTrackCount++;
            }
        }
    }

    private void SnapScrollIntoRange(ref Visual visual)
    {
        for (int axis = 0; axis < 2; axis++)
        {
            ref SpringTrack track = ref _tracks[visual.TrackSlot][ScrollX + axis];
            double clamped = Math.Clamp(track.Target, 0, MaxScroll(ref visual, axis));
            if (clamped != track.Target)
            {
                track.Snap(clamped);
            }
        }
    }

    /// <summary>Scroll offset (presented) of a scroll container.</summary>
    public Vector2 GetScrollOffset(int id, double time)
    {
        if (!_indexById.TryGetValue(id, out int index))
        {
            return default;
        }

        ref Channels tracks = ref _tracks[_visuals[index].TrackSlot];
        return new Vector2((float)tracks[ScrollX].Value(time), (float)tracks[ScrollY].Value(time));
    }

    // Placement (clip + scroll context) ---------------------------------------------------------

    private void ResolveClips()
    {
        Compact();
        if (!_clipsDirty)
        {
            return;
        }

        _clipsDirty = false;
        _frameStale = true;
        for (int i = 0; i < _count; i++)
        {
            ref Visual visual = ref _visuals[i];
            // An ancestor must paint first (pre-order); anything else is treated as unclipped.
            visual.ClipIndex = visual.ClipId != 0
                && _indexById.TryGetValue(visual.ClipId, out int clipIndex)
                && clipIndex < i
                    ? clipIndex
                    : -1;
            visual.ScrollXIndex = visual.ScrollXId != 0 && _indexById.TryGetValue(visual.ScrollXId, out int scrollIndex)
                ? scrollIndex
                : -1;
        }
    }

    /// <summary>How much a stretching indicator thins: its height goes as its stretch to the minus this.</summary>
    public const float TrailThinning = 0.3f;

    // Drawn over the bounds and the trailing bounds: the leading edge from one, the trailing edge from the other.
    private static Vector4 WithTrail(Vector4 bounds, ref ExtraChannels trail, double time)
    {
        float x0 = MathF.Min(bounds.X, (float)trail[TrailX0].Value(time));
        float y0 = MathF.Min(bounds.Y, (float)trail[TrailX0 + 1].Value(time));
        float x1 = MathF.Max(bounds.X + bounds.Z, (float)trail[TrailX0 + 2].Value(time));
        float y1 = MathF.Max(bounds.Y + bounds.W, (float)trail[TrailX0 + 3].Value(time));
        // Like a drop it keeps its volume: stretched along its way it thins across it, about its middle.
        float width = x1 - x0, height = y1 - y0;
        float stretch = width / MathF.Max(1, bounds.Z);
        if (stretch > 1)
        {
            float thin = height * (1 - MathF.Pow(stretch, -TrailThinning));
            y0 += thin / 2;
            height -= thin;
        }

        return new Vector4(x0, y0, width, height);
    }

    private double SnapScroll(double offset) => Math.Floor((offset * Scale) + 0.5) / Scale;

    /// <summary>
    /// A scroll offset as drawn: whole device pixels at rest, exact while it moves, with <paramref name="carry"/> how
    /// far that puts what it scrolls from where the offset will rest (logical px; 0 at rest).
    /// </summary>
    private double PresentedScroll(ref SpringTrack track, double time, out float carry)
    {
        double value = track.Value(time);
        if (!track.IsActive)
        {
            carry = 0;
            return SnapScroll(value);
        }

        carry = (float)(SnapScroll(track.Target) - value);
        return value;
    }

    private void ComputeFrame(double time)
    {
        EnsureOrder();
        ResolveClips();
        if (_frameTime == time && !NeedsRedraw)
        {
            return;
        }

        if (!_frameStale && _frame.Length >= _count)
        {
            // Nothing placed has moved since the last frame: it stands, as a colour fades.
            _frameTime = time;
            if (_xformMoved || _xformMovedLastFrame)
            {
                ScrollVersion++;
            }

            _xformMovedLastFrame = false;
            _xformMoved = false;
            return;
        }

        if (_frame.Length < _count)
        {
            _frame = new Frame[_visuals.Length];
            CapacityGrowths++;
        }

        FramesPlaced++;
        bool moving = false; // a spring that places something is still going: the next frame is placed again
        bool looping = false; // a transform's loop moves with the clock

        _worldCount = 1;
        // Round a window drawing its own shadow, nothing of the app's reaches the margin: a glow or a popup past the
        // window's edge is cut there, as the system's frame would cut it.
        RectF root = WindowClip;
        Vector4 rootRadii = WindowRadii;
        _worlds[0] = new World
        {
            Matrix = Matrix3x2.Identity,
            Inverse = Matrix3x2.Identity,
            ScreenClip = root,
            Settled = true,
        };
        bool scrollMoved = false;
        for (int i = 0; i < _count; i++)
        {
            ref Visual visual = ref _visuals[i];
            if (visual.Live || visual.Resample)
            {
                moving |= SampleBase(ref visual, time, ref scrollMoved);
            }

            Placement placement = Inherit(ref visual, root, rootRadii);
            if (visual.ScrollXIndex >= 0)
            {
                FollowScroller(ref visual, ref placement, time);
            }

            looping |= Place(i, ref visual, ref placement, time);
        }

        _frameTime = time;
        bool xformMoving = false;
        for (int world = 1; world < _worldCount; world++)
        {
            xformMoving |= !_worlds[world].Settled;
        }

        if (scrollMoved || xformMoving || _xformMoved || _xformMovedLastFrame)
        {
            ScrollVersion++;
        }

        _xformMovedLastFrame = xformMoving;
        _xformMoved = false;
        _frameStale = moving || xformMoving || looping;
    }

    // What a visual takes from what clips it, and what moves it within that: the offset scrolling and pinning move it
    // by, the clip and its corners, the fade, the transform it is drawn in, and how far its text is carried from where
    // it will rest.
    private struct Placement
    {
        public double OffsetX;
        public double OffsetY;
        public RectF Clip;
        public Vector4 ClipRadii;
        public float Alpha;
        public float HitAlpha;
        public int World;
        public Vector2 Carry;
    }

    // Samples where a visual is, its opacity and its scroll offsets from its springs. Whether a spring that places it
    // is still going; scrollMoved is set when its scroll offset changed.
    private bool SampleBase(ref Visual visual, double time, ref bool scrollMoved)
    {
        ref Channels tracks = ref _tracks[visual.TrackSlot];
        bool moving = visual.Live && PlacingActive(ref visual, ref tracks);
        visual.Base = new Vector4(
            (float)tracks[X].Value(time),
            (float)tracks[Y].Value(time),
            (float)tracks[Width].Value(time),
            (float)tracks[Height].Value(time));
        if (visual.Extra != 0 && _extras[visual.Extra - 1].Trail)
        {
            visual.Base = WithTrail(visual.Base, ref _extras[visual.Extra - 1].Tracks, time);
        }

        visual.BaseOpacity = Math.Clamp((float)tracks[Opacity].Value(time), 0, 1);
        if (visual.Scrollable)
        {
            // At rest, whole device pixels, where text snaps. Moving, exact: snapped every frame the whole page
            // stepped a pixel at a time in a slow spring (the bounce back from overscroll), so its content is
            // drawn where it is and its text carried there from where it will rest (Frame.Carry).
            double scrolledX = PresentedScroll(ref tracks[ScrollX], time, out float carryX);
            double scrolledY = PresentedScroll(ref tracks[ScrollY], time, out float carryY);

            if (scrolledX != visual.BaseScrollX || scrolledY != visual.BaseScrollY)
            {
                scrollMoved = true;
            }

            visual.BaseScrollX = scrolledX;
            visual.BaseScrollY = scrolledY;
            visual.BaseScroll = new Vector2((float)scrolledX, (float)scrolledY);
            visual.ScrollCarry = new Vector2(carryX, carryY);
        }

        visual.Resample = false;
        return moving;
    }

    // What the visual's clipping ancestor passes its children, or the window's for one with none.
    private Placement Inherit(ref Visual visual, RectF root, Vector4 rootRadii)
    {
        if (visual.ClipIndex < 0)
        {
            return new Placement { Clip = root, ClipRadii = rootRadii, Alpha = 1, HitAlpha = 1 };
        }

        ref Frame parent = ref _frame[visual.ClipIndex];
        return new Placement
        {
            OffsetX = parent.ChildOffsetX,
            OffsetY = parent.ChildOffsetY,
            Clip = visual.Unclipped ? root : parent.ChildClip,
            ClipRadii = visual.Unclipped ? rootRadii : parent.ChildClipRadii,
            Alpha = parent.ChildAlpha,
            HitAlpha = parent.HitAlpha,
            World = parent.ChildWorld,
            Carry = parent.ChildCarry,
        };
    }

    // A visual that follows another's scrolling rather than its parent's: sticky down it, pinned at a start or end
    // across it, or under pinned columns. One whose children follow is placed with them (PlaceChildren).
    private void FollowScroller(ref Visual visual, ref Placement placement, double time)
    {
        ref Visual scroller = ref _visuals[visual.ScrollXIndex];
        if (!scroller.Scrollable || visual.ScrollXMode == ScrollFollowMode.Children)
        {
            return;
        }

        if (visual.ScrollXMode == ScrollFollowMode.Sticky)
        {
            // Held at the scroller's top once scrolled to it, until its section's end pushes it on.
            ref SpringTrack down = ref _tracks[scroller.TrackSlot][ScrollY];
            double scrolledDown = PresentedScroll(ref down, time, out float carryDown);
            double held = Math.Clamp(scrolledDown - visual.ScrollXLimits.X, 0, visual.ScrollXLimits.Y);
            placement.OffsetY += held;
            if (held > 0 && held < visual.ScrollXLimits.Y)
            {
                placement.Carry.Y -= carryDown;
            }

            return;
        }

        ref SpringTrack scrollerX = ref _tracks[scroller.TrackSlot][ScrollX];
        double scrolled = PresentedScroll(ref scrollerX, time, out float scrollCarry);
        switch (visual.ScrollXMode)
        {
            case ScrollFollowMode.PinStart:
                // Put back by as far as the scroller has gone: still at its start.
                placement.OffsetX += scrolled;
                placement.Carry.X -= scrollCarry;
                break;
            case ScrollFollowMode.PinEnd:
                // Laid out at the content's end: held there as the box's own end.
                placement.OffsetX += scrolled - MaxScroll(ref scroller, 0);
                placement.Carry.X -= scrollCarry;
                break;
            case ScrollFollowMode.Under:
                // The pinned columns' edges, laid out where this is, moved as the pinned ones are moved.
                RectF clip = placement.Clip;
                double unscrolled = placement.OffsetX + scrolled;
                float left = MathF.Max(clip.X, (float)(unscrolled + visual.ScrollXLimits.X));
                float end = (float)(unscrolled - MaxScroll(ref scroller, 0) + visual.ScrollXLimits.Y);
                float right = MathF.Max(left, MathF.Min(clip.Right, end));
                placement.Clip = new RectF(left, clip.Y, right - left, clip.Height);
                break;
        }
    }

    // The visual's frame: where it is, its fade, its clip and transform, and whether it shows. Whether its transform
    // loops with the clock.
    private bool Place(int i, ref Visual visual, ref Placement placement, double time)
    {
        ref Frame frame = ref _frame[i];
        frame.Opacity = visual.BaseOpacity * placement.Alpha;
        // Opacity applies to the subtree (as CSS opacity does): every link in the chain passes its own on.
        frame.ChildAlpha = frame.Opacity;
        frame.HitAlpha = placement.HitAlpha * (float)Math.Clamp(_tracks[visual.TrackSlot][Opacity].Target, 0, 1);
        frame.Rect = new RectF(
            (float)(visual.Base.X + placement.OffsetX),
            (float)(visual.Base.Y + placement.OffsetY),
            visual.Base.Z,
            visual.Base.W);
        if (visual.Reveal)
        {
            // Growing into its place (or shrinking out of it): its text and what it holds are uncovered with its
            // box, as what follows it moves on the same spring, rather than drawn whole under what follows.
            ref Channels placing = ref _tracks[visual.TrackSlot];
            if (placing[Height].IsActive || placing[Width].IsActive || placing[Y].IsActive)
            {
                placement.Clip = placement.Clip.Intersect(frame.Rect);
            }
            else
            {
                visual.Reveal = false;
            }
        }

        bool singular = false;
        if (visual.Xf != 0)
        {
            int outer = placement.World;
            placement.World = PushWorld(ref visual, frame.Rect, outer, ref placement.Clip, time, out singular);
            // The clip moved into the transform's space. Moved only, its rounded corners are where they were;
            // scaled or turned, it is square.
            Matrix3x2 matrix = _worlds[placement.World].Matrix;
            bool moved = matrix.M11 == 1 && matrix.M22 == 1 && matrix.M12 == 0 && matrix.M21 == 0;
            if (placement.World != outer && !moved)
            {
                placement.ClipRadii = default;
            }
        }

        int world = placement.World;
        RectF clip = placement.Clip;
        frame.World = world;
        frame.Clip = clip;
        frame.ClipRadii = placement.ClipRadii;
        RectF shown = visual.BoxRects > 0 ? PiecesOf(ref visual, frame.Rect) : frame.Rect;
        frame.Visible = !singular && shown.Intersects(clip)
            && (world == 0 || Bounds(_worlds[world].Matrix, shown).Intersects(_worlds[world].ScreenClip));
        PlaceChildren(ref visual, ref frame, in placement, singular, time);
        return visual.Xf != 0 && _xforms[visual.Xf - 1].Loop != LoopKind.None;
    }

    // What the visual passes its children: their transform, offset, carry, clip and its corners, and its text's clip.
    private void PlaceChildren(ref Visual visual, ref Frame frame, in Placement placement, bool singular, double time)
    {
        RectF clip = placement.Clip;
        Vector4 clipRadii = placement.ClipRadii;
        frame.ChildWorld = placement.World;
        frame.Carry = placement.Carry;
        frame.ChildCarry = visual.Scrollable ? placement.Carry + visual.ScrollCarry : placement.Carry;
        frame.ChildOffsetX = placement.OffsetX - visual.BaseScrollX;
        if (visual.ScrollXIndex >= 0
            && visual.ScrollXMode == ScrollFollowMode.Children
            && _visuals[visual.ScrollXIndex].Scrollable)
        {
            // Sampled here, not taken from the scroller's frame: it may come later in paint order, and a header
            // a frame behind its table's columns would shear at every step of a scroll.
            ref Visual source = ref _visuals[visual.ScrollXIndex];
            ref SpringTrack sourceScroll = ref _tracks[source.TrackSlot][ScrollX];
            frame.ChildOffsetX -= PresentedScroll(ref sourceScroll, time, out float sourceCarry);
            frame.ChildCarry.X += sourceCarry;
        }

        frame.ChildOffsetY = placement.OffsetY - visual.BaseScrollY;
        if (singular)
        {
            frame.ChildClip = default;
        }
        else
        {
            frame.ChildClip = visual.PassThrough ? clip : clip.Intersect(ContentBox(ref visual, frame.Rect));
        }

        frame.TextClip = visual.ClipText ? InsideBorder(ref visual, frame.Rect, frame.ChildClip, time) : default;

        frame.ChildClipRadii = clipRadii;
        if (!singular && !visual.PassThrough)
        {
            ref SpringTrack radius = ref _tracks[visual.TrackSlot][Radius];
            float cornerRadius = radius.IsActive ? (float)radius.Value(time) : (float)radius.Target;
            if (cornerRadius > 0 || clipRadii != default)
            {
                RectF box = ContentBox(ref visual, frame.Rect);
                frame.ChildClipRadii = ClipCorners(clip, clipRadii, box, cornerRadius, frame.ChildClip);
            }
        }
    }

    // Whether a channel moves where a visual is, or what it clips or hides (ComputeFrame's inputs), not its look.
    private static bool PlacesVisual(int channel) =>
        channel is X or Y or Width or Height or Radius or Opacity or ScrollX or ScrollY;

    // Whether any spring of the visual's that ComputeFrame samples is still going (or it is overscrolled, its trail
    // moving, or its transform moving or looping).
    private bool PlacingActive(ref Visual visual, ref Channels tracks)
    {
        if (visual.Overscrolled || visual.Xf != 0)
        {
            return true;
        }

        if (tracks[X].IsActive || tracks[Y].IsActive || tracks[Width].IsActive || tracks[Height].IsActive
            || tracks[Radius].IsActive || tracks[Opacity].IsActive || tracks[ScrollX].IsActive
            || tracks[ScrollY].IsActive)
        {
            return true;
        }

        if (visual.Extra != 0 && _extras[visual.Extra - 1].Trail)
        {
            ref ExtraChannels extra = ref _extras[visual.Extra - 1].Tracks;
            for (int channel = TrailX0; channel < TrailX0 + 4; channel++)
            {
                if (extra[channel].IsActive)
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// The rounding of <paramref name="cut"/>'s corners, <paramref name="outer"/> (rounded by
    /// <paramref name="outerRadii"/>) cut by a box <paramref name="rect"/> rounded by <paramref name="radius"/>: each
    /// corner takes the rounding of the rect it comes from, and is square where the two rects cross.
    /// </summary>
    private static Vector4 ClipCorners(RectF outer, Vector4 outerRadii, RectF rect, float radius, RectF cut)
    {
        // A spring that overshoots can take a size below zero for a moment (a slider's fill on a bouncy spring).
        radius = Math.Clamp(radius, 0, MathF.Max(0, MathF.Min(rect.Width, rect.Height) * 0.5f));
        return new Vector4(
            Corner(cut.X, cut.Y, rect.X, rect.Y, radius, outer.X, outer.Y, outerRadii.X),
            Corner(cut.Right, cut.Y, rect.Right, rect.Y, radius, outer.Right, outer.Y, outerRadii.Y),
            Corner(cut.Right, cut.Bottom, rect.Right, rect.Bottom, radius, outer.Right, outer.Bottom, outerRadii.Z),
            Corner(cut.X, cut.Bottom, rect.X, rect.Bottom, radius, outer.X, outer.Bottom, outerRadii.W));

        static float Corner(
            float x, float y, float rectX, float rectY, float radius, float outerX, float outerY, float outerRadius)
        {
            const float Eps = 0.01f;
            bool own = MathF.Abs(x - rectX) < Eps && MathF.Abs(y - rectY) < Eps;
            bool outers = MathF.Abs(x - outerX) < Eps && MathF.Abs(y - outerY) < Eps;
            return (own, outers) switch
            {
                (true, true) => MathF.Max(radius, outerRadius),
                (true, false) => radius,
                (false, true) => outerRadius,
                (false, false) => 0,
            };
        }
    }

    /// <summary>
    /// The visual's own transform, if it isn't the identity: a new world composed onto <paramref name="parent"/>, with
    /// the clip carried into its space (exact unless an outer transform rotates: then the clip's bounding box). Returns
    /// the world the visual and what is under it are drawn in. A transform that collapses the visual (scale 0) is
    /// <paramref name="singular"/>.
    /// </summary>
    private int PushWorld(ref Visual visual, RectF rect, int parent, ref RectF clip, double time, out bool singular)
    {
        singular = false;
        ref Xform xform = ref _xforms[visual.Xf - 1];
        ref XformChannels tracks = ref xform.Tracks;
        float tx = (float)tracks[MoveX].Value(time), ty = (float)tracks[MoveY].Value(time);
        float scaleWide = (float)tracks[ScaleX].Value(time), scaleTall = (float)tracks[ScaleY].Value(time);
        float degrees = (float)tracks[Rotation].Value(time);
        bool active = tracks[MoveX].IsActive
            || tracks[MoveY].IsActive
            || tracks[ScaleX].IsActive
            || tracks[ScaleY].IsActive
            || tracks[Rotation].IsActive;
        if (xform.Loop != LoopKind.None && xform.LoopPeriod > 0)
        {
            // Looping motion counts as settled: it doesn't move what is hit (decorations), so it doesn't wake the app.
            double cycles = time / xform.LoopPeriod;
            float phase = (float)(cycles - Math.Floor(cycles));
            if (xform.Loop == LoopKind.Spin)
            {
                degrees += SpinAngle(xform, time);
            }
            else if (xform.Loop == LoopKind.Bounce)
            {
                // Up and back down in the first 40% of the period, then at rest; LoopFrom delays it.
                float bouncePhase = phase - xform.LoopFrom;
                bouncePhase -= MathF.Floor(bouncePhase);
                if (bouncePhase < 0.4f)
                {
                    ty -= xform.LoopSpan * rect.Height * MathF.Sin(bouncePhase / 0.4f * MathF.PI);
                }
            }
            else if (xform.Loop == LoopKind.Shimmer)
            {
                // Lights the glyphs where they are (Shimmer); nothing moves.
            }
            else if (xform.Loop == LoopKind.Sweep)
            {
                // From wholly off the window's left to wholly off its right at SweepSpeed, then LoopPeriod's rest;
                // where it is depends on the window and the clock, not on the visual's place.
                float across = (ViewportPixelWidth / Scale) + rect.Width;
                double cycle = (across / SweepSpeed) + xform.LoopPeriod;
                double at = time - (Math.Floor(time / cycle) * cycle);
                float travelled = (float)Math.Min(at * SweepSpeed, across);
                tx += -rect.Width + travelled - rect.X;
            }
            else
            {
                // Ease in and out.
                phase = phase < 0.5f
                    ? 4 * phase * phase * phase
                    : 1 - (4 * (1 - phase) * (1 - phase) * (1 - phase));
                tx += (xform.LoopFrom + (xform.LoopSpan * phase)) * rect.Width;
            }
        }

        if (tx == 0 && ty == 0 && scaleWide == 1 && scaleTall == 1 && degrees == 0)
        {
            return parent;
        }

        float cx = rect.X + (rect.Width * xform.OriginX), cy = rect.Y + (rect.Height * xform.OriginY);
        // Whole multiples of 90° are exact, so a quarter turn keeps edges on pixels.
        float radians = degrees * (MathF.PI / 180);
        float cos = MathF.Cos(radians), sin = MathF.Sin(radians);
        if (degrees % 90 == 0)
        {
            int quarter = (((int)(degrees / 90) % 4) + 4) % 4;
            (cos, sin) = quarter switch { 0 => (1f, 0f), 1 => (0f, 1f), 2 => (-1f, 0f), _ => (0f, -1f) };
        }
        // Row vectors (System.Numerics): scale, then rotate (clockwise on screen, y down), about the origin, then
        // translate.
        var local = new Matrix3x2(scaleWide * cos, scaleWide * sin, -scaleTall * sin, scaleTall * cos, 0, 0);
        local.Translation = new Vector2(cx + tx, cy + ty) - Vector2.Transform(new Vector2(cx, cy), local);
        if (!Matrix3x2.Invert(local, out Matrix3x2 localInverse))
        {
            singular = true;
            return parent;
        }

        ref World outer = ref _worlds[parent];
        if (_worldCount == _worlds.Length)
        {
            Array.Resize(ref _worlds, _worldCount * 2);
            CapacityGrowths++;
        }

        ref World world = ref _worlds[_worldCount];
        world.Matrix = local * outer.Matrix;
        Matrix3x2.Invert(world.Matrix, out world.Inverse);
        world.Settled = !active && outer.Settled;
        bool moves = scaleWide == 1 && scaleTall == 1 && cos == 1 && sin == 0;
        if (parent == 0)
        {
            // Everything outside the outermost transform clips in the window, exactly. One that only moves keeps its
            // clip too, carried into its space, where it is still exact and its rounded corners can apply.
            world.ScreenClip = clip;
            clip = moves && clip.Width < RectF.Infinite.Width ? Bounds(localInverse, clip) : RectF.Infinite;
        }
        else
        {
            world.ScreenClip = outer.ScreenClip;
            if (clip.Width < RectF.Infinite.Width)
            {
                clip = Bounds(localInverse, clip);
            }
        }

        return _worldCount++;
    }

    /// <summary>Bounding box of <paramref name="rect"/> transformed by <paramref name="matrix"/>.</summary>
    private static RectF Bounds(in Matrix3x2 matrix, RectF rect)
    {
        Vector2 topLeft = Vector2.Transform(new Vector2(rect.X, rect.Y), matrix);
        Vector2 topRight = Vector2.Transform(new Vector2(rect.Right, rect.Y), matrix);
        Vector2 bottomLeft = Vector2.Transform(new Vector2(rect.X, rect.Bottom), matrix);
        Vector2 bottomRight = Vector2.Transform(new Vector2(rect.Right, rect.Bottom), matrix);
        Vector2 min = Vector2.Min(Vector2.Min(topLeft, topRight), Vector2.Min(bottomLeft, bottomRight));
        Vector2 max = Vector2.Max(Vector2.Max(topLeft, topRight), Vector2.Max(bottomLeft, bottomRight));
        return new RectF(min.X, min.Y, max.X - min.X, max.Y - min.Y);
    }

    /// <summary>Presented rect (after ancestors' scroll offsets) and the clip applied to it.</summary>
    public bool TryGetPresented(int id, double time, out RectF rect, out RectF clip)
    {
        ComputeFrame(time);
        if (!_indexById.TryGetValue(id, out int index))
        {
            rect = clip = default;
            return false;
        }

        rect = _frame[index].Rect;
        clip = _frame[index].Clip;
        return true;
    }

    /// <summary>
    /// Where a visual is drawn on screen, after its own and its ancestors' transforms (the bounding box, if one
    /// rotates), and the opacity it is drawn at (its own times its ancestors').
    /// </summary>
    public bool TryGetOnScreen(int id, double time, out RectF rect, out float opacity)
    {
        ComputeFrame(time);
        if (!_indexById.TryGetValue(id, out int index))
        {
            rect = default;
            opacity = 0;
            return false;
        }

        ref Frame frame = ref _frame[index];
        rect = frame.World == 0 ? frame.Rect : Bounds(_worlds[frame.World].Matrix, frame.Rect);
        opacity = frame.Opacity;
        return true;
    }

    /// <summary>Diagnostics only (allocates): lists still-moving channels as "id.channel=value→target".</summary>
    public string DescribeActive(double time)
    {
        Compact();
        var builder = new System.Text.StringBuilder();
        for (int i = 0; i < _count; i++)
        {
            for (int channel = 0; channel < ChannelCount; channel++)
            {
                ref SpringTrack track = ref _tracks[_visuals[i].TrackSlot][channel];
                if (!track.IsActive)
                {
                    continue;
                }

                track.Sample(time, out double value, out double velocity);
                builder.Append($"{_visuals[i].Id}.{channel}={value:G6}→{track.Target:G6}");
                builder.Append($" (v {velocity:G3}, rest {track.RestDelta}) ");
            }
        }

        return builder.ToString();
    }

    /// <summary>Samples every visual at <paramref name="time"/> into <paramref name="scene"/>.</summary>
    public void BuildScene(Scene.Scene scene, double time)
    {
        SampleWindowColors(time);
        ComputeFrame(time);
        int resets = Glyphs?.Resets ?? 0, imageResets = Images.Resets;
        BuildSceneOnce(scene, time);
        // An atlas was full and got cleared mid-frame: earlier glyphs or images point at stale texels. Redo once.
        if ((Glyphs != null && Glyphs.Resets != resets) || Images.Resets != imageResets)
        {
            BuildSceneOnce(scene, time);
        }

        NeedsRedraw = false;
    }

    private void BuildSceneOnce(Scene.Scene scene, double time)
    {
        _sceneTime = time;
        scene.Clear();
        for (int world = 1; world < _worldCount; world++)
        {
            scene.AddTransform(TransformPrimitive.From(_worlds[world].Matrix, _worlds[world].ScreenClip));
        }

        var counts = new SceneCounts();
        float scale = Scale;
        if (Inset > 0)
        {
            EmitWindowFrame(scene, scale, time);
        }

        _loopsDrawn = false;
        LastLiquidGroups = 0;
        LastLayers = 0;
        _groupDepth = 0;
        _barDepth = 0;
        for (int i = 0; i < _count; i++)
        {
            EmitVisual(scene, i, scale, time, ref counts);
        }

        CloseBefore(scene, _count);
        scene.CurrentTransform = 0;
        scene.CurrentClipRadii = default;
        if (Inset > 0)
        {
            EmitInnerOutline(scene, scale);
        }

        LastGlyphCount = counts.Glyphs;
        LastImageCount = counts.Images;
        LastCulledCount = counts.Culled;
    }

    // What a scene drew, for the frame's statistics.
    private struct SceneCounts
    {
        public int Glyphs;
        public int Images;
        public int Culled;
    }

    // One visual: the group its opacity opens, then a span's pieces of its lines, or its box and what's in it.
    private void EmitVisual(Scene.Scene scene, int i, float scale, double time, ref SceneCounts counts)
    {
        ref Frame frame = ref _frame[i];
        ref Visual visual = ref _visuals[i];
        CloseBefore(scene, i);
        // An element with an opacity of its own is drawn with what is under it as one group, faded once (CSS's
        // opacity): its fill doesn't show through its text, nor one child through another.
        if (visual.BaseOpacity < 1 && frame.Opacity > 0)
        {
            BeginGroup(scene, i);
        }

        // A loop keeps frames coming while it shows. A sweep's light rests outside its block between crossings,
        // not drawn, and comes back: it keeps them coming while what clips it shows. Any other loop moves where
        // it is, so one culled is out of sight (scrolled off) and asks for none.
        bool looping = visual.Xf != 0
            && _xforms[visual.Xf - 1].Loop != LoopKind.None
            && !_xforms[visual.Xf - 1].SpinHeld;
        bool sweeping = looping && _xforms[visual.Xf - 1].Loop == LoopKind.Sweep;
        if (sweeping
            && !frame.Visible
            && visual.ClipIndex >= 0
            && _frame[visual.ClipIndex].Visible
            && frame.Opacity > 0)
        {
            _loopsDrawn = true;
        }

        if (!frame.Visible)
        {
            counts.Culled++;
            return;
        }

        float opacity = frame.Opacity / GroupAlpha;
        if (opacity <= 0)
        {
            return;
        }

        if (visual.ScrollbarSize > 0 && visual.Scrollable)
        {
            PushBar(i);
        }

        if (looping)
        {
            _loopsDrawn = true;
        }

        scene.CurrentTransform = frame.World;
        scene.CurrentClipRadii = frame.ClipRadii;
        if (visual.BoxRects > 0)
        {
            counts.Glyphs += EmitSpan(scene, ref visual, ref frame, opacity, scale, time);
            return;
        }

        float width = MathF.Max(0, frame.Rect.Width);
        float height = MathF.Max(0, frame.Rect.Height);
        EmitBox(scene, i, ref visual, ref frame, width, height, opacity, time);
        EmitPictures(scene, ref visual, ref frame, width > 0 && height > 0, opacity, scale, time, ref counts);

        counts.Glyphs += EmitText(scene, ref visual, ref frame, opacity, scale, time);
    }

    // A span: its fill and border are drawn in its pieces of each line, not over the paragraph, then its marks and
    // text in the order a box's are. The glyphs drawn.
    private int EmitSpan(Scene.Scene scene, ref Visual visual, ref Frame frame, float opacity, float scale, double time)
    {
        EmitRects(scene, ref visual, ref frame, opacity, CommandKind.BoxRect, time);
        bool marks = visual.RectFill > visual.BoxRects;
        if (marks)
        {
            EmitRects(scene, ref visual, ref frame, opacity, CommandKind.MatchRect, time);
            EmitRects(scene, ref visual, ref frame, opacity, CommandKind.SelectRect, time);
        }

        int glyphs = 0;
        if (visual.GlyphFill > 0 && Glyphs != null)
        {
            glyphs = EmitGlyphs(scene, ref visual, ref frame, opacity, scale, time);
        }

        if (marks)
        {
            EmitRects(scene, ref visual, ref frame, opacity, CommandKind.LineRect, time);
            EmitRects(scene, ref visual, ref frame, opacity, CommandKind.SpellRect, time);
        }

        return glyphs;
    }

    // An element's box: a liquid group's shape, its shadow, then glass, a gradient or a fill with its border, and a
    // ring's arc over its track.
    private void EmitBox(
        Scene.Scene scene, int i, ref Visual visual, ref Frame frame, float width, float height, float opacity,
        double time)
    {
        ref Channels tracks = ref _tracks[visual.TrackSlot];
        ref Extra extra = ref visual.Extra != 0 ? ref _extras[visual.Extra - 1] : ref s_noExtra;
        // A liquid group draws its members' boxes as one shape; members then draw only their contents.
        if (extra.LiquidBlend > 0)
        {
            EmitLiquid(scene, i, ref extra, ref frame, time);
            return;
        }

        if (frame.InLiquid)
        {
            frame.InLiquid = false;
            return;
        }

        if (visual.Extra != 0)
        {
            EmitShadow(scene, ref extra, ref tracks, ref frame, width, height, opacity, time);
        }

        // Invisible containers (no fill, no border) exist for layout and hit testing only.
        // Glass under an opaque tint shows nothing through: drawn as a plain fill, it costs no backdrop.
        bool sized = width > 0 && height > 0;
        bool glass = extra.Glass && sized && tracks[Alpha].Value(time) < 0.999;
        if (glass)
        {
            ref QuadPrimitive quad = ref AddBoxQuad(scene, ref frame, ref tracks, width, height, opacity, time);
            quad.Background = Straight(ref tracks, Red, time);
            quad.BorderColor = Straight(ref tracks, BorderRed, time);
            quad.BorderWidth = MathF.Max(0, (float)tracks[BorderWidth].Value(time));
            quad.Kind = QuadPrimitive.KindGlass;
            quad.Glass = scene.AddGlass(extra.GlassLook);
        }

        bool gradient = !glass && extra.Gradient != UI.GradientKind.None && sized
            && (tracks[Alpha].Value(time) > 0 || extra.Tracks[GradientRed + 3].Value(time) > 0);
        // A ring's arc goes over its border, the track: drawn after it, below.
        bool ring = gradient && extra.Gradient == UI.GradientKind.Ring;
        if (gradient && !ring)
        {
            ref QuadPrimitive quad = ref AddBoxQuad(scene, ref frame, ref tracks, width, height, opacity, time);
            quad.Background = Straight(ref tracks, Red, time);
            quad.BorderColor = Straight(ref extra.Tracks, GradientRed, time);
            quad.BorderWidth = (float)extra.Tracks[GradientAngle].Value(time);
            quad.GlyphScale = extra.Gradient switch
            {
                UI.GradientKind.Radial => 1,
                UI.GradientKind.RadialToEdges => 2,
                // Stripes: 3 and up, the band's width in logical px above 2.
                UI.GradientKind.Stripes => 2 + MathF.Max(extra.StripeWidth, 0.25f),
                // A checker: below 0, the square's width in logical px.
                UI.GradientKind.Checker => -MathF.Max(extra.StripeWidth, 0.25f),
                _ => 0,
            };
            quad.Kind = QuadPrimitive.KindGradient;
        }

        bool hasFill = !glass
            && ((!gradient && tracks[Alpha].Value(time) > 0)
                || (tracks[BorderAlpha].Value(time) > 0 && tracks[BorderWidth].Value(time) > 0));
        if (hasFill && sized)
        {
            ref QuadPrimitive quad = ref AddBoxQuad(scene, ref frame, ref tracks, width, height, opacity, time);
            quad.Background = gradient ? default : Straight(ref tracks, Red, time);
            quad.BorderColor = Straight(ref tracks, BorderRed, time);
            quad.BorderWidth = MathF.Max(0, (float)tracks[BorderWidth].Value(time));
            quad.GlyphScale = 0;
            quad.Kind = QuadPrimitive.KindRect;
            if (visual.Extra != 0 && (extra.BorderSides != Vector4.Zero || extra.BorderLine != 0))
            {
                SidedBorder(ref quad, ref extra);
            }
        }

        if (ring)
        {
            EmitRing(scene, ref extra, ref tracks, ref frame, width, height, opacity, time);
        }
    }

    // A quad over the element's box with its corners, fade and clip; what fills it is the caller's.
    private static ref QuadPrimitive AddBoxQuad(
        Scene.Scene scene, ref Frame frame, ref Channels tracks, float width, float height, float opacity, double time)
    {
        ref QuadPrimitive quad = ref scene.AddQuad();
        quad.Bounds = new Vector4(frame.Rect.X, frame.Rect.Y, width, height);
        float radius = Math.Clamp((float)tracks[Radius].Value(time), 0, MathF.Min(width, height) * 0.5f);
        quad.CornerRadii = new Vector4(radius);
        quad.Opacity = opacity;
        quad.Clip = ToVector(frame.Clip);
        return ref quad;
    }

    // What an element draws in its box besides text: an image and a path when it has a size, and a plot.
    private void EmitPictures(
        Scene.Scene scene, ref Visual visual, ref Frame frame, bool sized, float opacity, float scale, double time,
        ref SceneCounts counts)
    {
        if (visual.ImageId != 0 && sized && EmitImage(scene, ref visual, ref frame, opacity, scale, time))
        {
            counts.Images++;
        }

        if (visual.PathId != 0 && sized && Glyphs != null)
        {
            counts.Glyphs += EmitPath(scene, ref visual, ref frame, opacity, scale, time);
        }

        if (visual.RectFill > 2 && _rects[visual.RectStart].Kind == CommandKind.PlotStyle)
        {
            EmitPlot(scene, ref visual, ref frame, opacity, time);
        }
    }

    // An element's text and what goes with it, in order: highlights, matches and the selection under the glyphs,
    // lines and misspellings over them, then underlines and the caret. The glyphs drawn.
    private int EmitText(Scene.Scene scene, ref Visual visual, ref Frame frame, float opacity, float scale, double time)
    {
        // A multi-line field scrolls its own text, caret and marks, not children: they move by its offset, clipped
        // to it as they always are, while its box and bar stay put.
        RectF box = frame.Rect;
        RectF textClip = frame.TextClip;
        RectF childClip = frame.ChildClip;
        // Its run is in two parts then, each going down: the text, and the numbers after it.
        bool pinned = visual.ClipText && visual.PinnedGlyphs > 0;
        if (visual.ClipText && visual.Scrollable)
        {
            frame.Rect = new RectF(
                box.X - (float)visual.BaseScrollX, box.Y - (float)visual.BaseScrollY, box.Width, box.Height);
        }

        if (pinned)
        {
            // Line numbers at its left: what scrolls across goes under the gutter they stay in.
            float edge = box.X + visual.PinnedEdge;
            frame.TextClip = ClipLeft(textClip, edge);
            frame.ChildClip = ClipLeft(childClip, edge);
        }

        bool decorated = visual.Id == _decoVisual && _decoCount > 0;
        if (decorated)
        {
            EmitDecorations(scene, ref frame, opacity, underlines: false, time);
        }

        bool marks = visual.RectFill > 0;
        if (marks)
        {
            EmitRects(scene, ref visual, ref frame, opacity, CommandKind.MatchRect, time);
            EmitRects(scene, ref visual, ref frame, opacity, CommandKind.SelectRect, time);
            EmitRects(scene, ref visual, ref frame, opacity, CommandKind.InactiveSelectRect, time);
        }

        int glyphs = 0;
        if (visual.GlyphFill > 0 && Glyphs != null)
        {
            int scrolls = pinned ? Math.Max(0, visual.GlyphFill - visual.PinnedGlyphs) : visual.GlyphFill;
            glyphs = EmitGlyphs(scene, ref visual, ref frame, opacity, scale, time, 0, scrolls);
            if (scrolls < visual.GlyphFill)
            {
                glyphs += EmitPinnedGlyphs(scene, ref visual, ref frame, opacity, scale, time, box, textClip);
            }
        }

        if (marks)
        {
            EmitRects(scene, ref visual, ref frame, opacity, CommandKind.LineRect, time);
            EmitRects(scene, ref visual, ref frame, opacity, CommandKind.SpellRect, time);
        }

        if (decorated)
        {
            EmitDecorations(scene, ref frame, opacity, underlines: true, time);
        }

        if (visual.Id == _caretVisual)
        {
            EmitCaret(scene, ref frame, opacity, scale, time);
        }

        frame.Rect = box;
        frame.TextClip = textClip;
        frame.ChildClip = childClip;
        return glyphs;
    }

    private struct Group
    {
        public int Start;     // the group's own visual
        public int End;       // the first visual after the group's own and its descendants'
        public int Token;     // from Scene.BeginLayer
        public float Alpha;   // its whole opacity, its ancestors' included
    }

    private Group[] _groups = new Group[8];
    private int _groupDepth;

    /// <summary>Layers the last scene drew (groups whose parts overlap, faded as one).</summary>
    public int LastLayers { get; private set; }

    // The opacity what is drawn now is relative to: that of the innermost group open.
    private float GroupAlpha => _groupDepth > 0 ? _groups[_groupDepth - 1].Alpha : 1;

    private void BeginGroup(Scene.Scene scene, int root)
    {
        if (_groupDepth == _groups.Length)
        {
            Array.Resize(ref _groups, _groups.Length * 2);
            CapacityGrowths++;
        }

        _groups[_groupDepth++] = new Group
        {
            Start = root,
            End = SubtreeEnd(root),
            Token = scene.BeginLayer(),
            Alpha = _frame[root].Opacity,
        };
    }

    // The first visual after root's descendants. They follow it in paint order: each is placed under it or under one of
    // them, which come before it.
    private int SubtreeEnd(int root)
    {
        int end = root + 1;
        while (end < _count && _visuals[end].ClipIndex >= root)
        {
            end++;
        }

        return end;
    }

    // Scrollbars waiting to be drawn: a container's bar goes over its own contents, drawn when they end, and under
    // whatever comes after it (a dialog over a list doesn't show the list's bar through it).
    private (int Start, int End)[] _bars = new (int, int)[8];
    private int _barDepth;

    private void PushBar(int container)
    {
        if (_barDepth == _bars.Length)
        {
            Array.Resize(ref _bars, _bars.Length * 2);
            CapacityGrowths++;
        }

        _bars[_barDepth++] = (container, SubtreeEnd(container));
    }

    // Before visual `next` draws: the bars and groups that end before it, innermost first. A popup placed in a
    // scroll container but not clipped to it draws over the container's bar, which is drawn before it.
    private void CloseBefore(Scene.Scene scene, int next)
    {
        bool popup = next < _count && _visuals[next].Unclipped;
        while (true)
        {
            int groupStart = _groupDepth > 0 ? _groups[_groupDepth - 1].Start : -1;
            bool groupEnds = _groupDepth > 0 && _groups[_groupDepth - 1].End <= next;
            bool barInside = _barDepth > 0 && _bars[_barDepth - 1].Start >= groupStart;
            bool barEnds = barInside && (_bars[_barDepth - 1].End <= next || popup);
            if (barEnds)
            {
                EmitBar(scene, _bars[--_barDepth].Start);
            }
            else if (groupEnds && !barInside)
            {
                EndGroup(scene);
            }
            else if (groupEnds)
            {
                // A bar opened inside the group and ending with it: drawn before the group closes.
                EmitBar(scene, _bars[--_barDepth].Start);
            }
            else
            {
                break;
            }
        }
    }

    private double _sceneTime; // the time the scene being built is drawn at

    // What a container's content is clipped to: all of it, or short of the strip a scroller keeps for its bars.
    // Where a visual's own text, caret and marks are drawn: a field's inside its border, so lines it scrolls pass
    // under the border rather than over it (as they did, over a focused field's thicker one); anything else's in
    // the clip it's drawn in.
    private static RectF TextClip(ref Visual visual, ref Frame frame) =>
        visual.ClipText ? frame.TextClip : frame.Clip;

    private RectF InsideBorder(ref Visual visual, RectF rect, RectF clip, double time)
    {
        float border = MathF.Max(0, (float)_tracks[visual.TrackSlot][BorderWidth].Value(time));
        if (border == 0)
        {
            return clip;
        }

        RectF box = ContentBox(ref visual, rect);
        var inside = new RectF(
            box.X + border,
            box.Y + border,
            MathF.Max(0, box.Width - (2 * border)),
            MathF.Max(0, box.Height - (2 * border)));
        return clip.Intersect(inside);
    }

    private RectF ContentBox(ref Visual visual, RectF rect)
    {
        if (visual.Extra == 0)
        {
            return rect;
        }

        Vector2 gutter = _extras[visual.Extra - 1].Gutter;
        if (gutter == Vector2.Zero)
        {
            return rect;
        }

        return new RectF(rect.X, rect.Y, MathF.Max(0, rect.Width - gutter.X), MathF.Max(0, rect.Height - gutter.Y));
    }

    private void EmitBar(Scene.Scene scene, int container)
    {
        ref Visual visual = ref _visuals[container];
        ref Frame frame = ref _frame[container];
        scene.CurrentTransform = frame.World;
        scene.CurrentClipRadii = frame.ClipRadii;
        // With the pointer over its bar the thumb widens towards the content and takes the hover colour.
        float hover = 0;
        float thickness = visual.ScrollbarSize;
        if (visual.Extra != 0)
        {
            ref Extra extra = ref _extras[visual.Extra - 1];
            hover = Math.Clamp((float)extra.Tracks[BarHover].Value(_sceneTime), 0, 1);
            if (extra.BarHoverThickness > thickness)
            {
                thickness += (extra.BarHoverThickness - thickness) * hover;
            }
        }

        for (int axis = 0; axis < 2; axis++)
        {
            double offset = axis == 0 ? visual.BaseScrollX : visual.BaseScrollY;
            Vector2 extent = visual.ScrollExtent;
            if (axis == 1 && visual.ScrollDocument > 0)
            {
                // Part of a longer document: the thumb is where the view is in all of it.
                offset += visual.ScrollOrigin;
                extent.Y = visual.ScrollDocument;
            }

            if (!Scrollbars.Thumb(frame.Rect, extent, thickness, axis, offset, out RectF thumb))
            {
                continue;
            }

            ColorF color = visual.ScrollbarDragging
                ? ScrollbarActiveColor
                : ScrollbarColor.Mix(ScrollbarHoverColor, hover);
            ref QuadPrimitive quad = ref scene.AddQuad();
            quad.Bounds = new Vector4(thumb.X, thumb.Y, thumb.Width, thumb.Height);
            quad.CornerRadii = new Vector4(thickness * 0.5f);
            quad.Background = color.ToVector4();
            quad.BorderColor = default;
            quad.BorderWidth = 0;
            quad.GlyphScale = 0;
            quad.Opacity = frame.Opacity / GroupAlpha;
            quad.Clip = ToVector(frame.Clip);
            quad.Kind = QuadPrimitive.KindRect;
        }
    }

    private void EndGroup(Scene.Scene scene)
    {
        ref Group group = ref _groups[--_groupDepth];
        if (scene.EndLayer(group.Token, group.Alpha / GroupAlpha))
        {
            LastLayers++;
        }
    }

    /// <summary>Liquid groups the last scene drew (one quad each).</summary>
    public int LastLiquidGroups { get; private set; }

    /// <summary>Most shapes a liquid group draws in one quad; further members draw their own boxes.</summary>
    public const int MaxLiquidShapes = 8;

    /// <summary>
    /// Emits liquid group <paramref name="root"/>: one quad over its members' boxes (up to
    /// <see cref="MaxLiquidShapes"/>, visible, under the same transform), and marks them so they draw only their
    /// contents. Members' shadows and borders are not drawn.
    /// </summary>
    private void EmitLiquid(Scene.Scene scene, int root, ref Extra group, ref Frame groupFrame, double time)
    {
        int id = _visuals[root].Id;
        int start = -1, count = 0;
        float x0 = float.MaxValue, y0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue;
        float groupOpacity = MathF.Max(groupFrame.Opacity, 1e-4f);
        RectF clip = default;
        for (int j = root + 1; j < _count && count < MaxLiquidShapes; j++)
        {
            ref Visual member = ref _visuals[j];
            if (member.Extra == 0 || _extras[member.Extra - 1].LiquidGroup != id)
            {
                continue;
            }

            ref Frame memberFrame = ref _frame[j];
            float width = MathF.Max(0, memberFrame.Rect.Width);
            float height = MathF.Max(0, memberFrame.Rect.Height);
            if (!memberFrame.Visible
                || memberFrame.Opacity <= 0
                || width <= 0
                || height <= 0
                || memberFrame.World != groupFrame.World)
            {
                continue;
            }

            ref Channels tracks = ref _tracks[member.TrackSlot];
            float radius = Math.Clamp((float)tracks[Radius].Value(time), 0, MathF.Min(width, height) * 0.5f);
            var shape = new LiquidShape
            {
                Rect = new Vector4(memberFrame.Rect.X, memberFrame.Rect.Y, width, height),
                Fill = Straight(ref tracks, Red, time),
                Params = new Vector4(radius, MathF.Min(1, memberFrame.Opacity / groupOpacity), 0, 0),
            };
            int index = scene.AddLiquid(shape);
            if (count == 0)
            {
                start = index;
                clip = memberFrame.Clip;
            }
            else
            {
                clip = clip.Union(memberFrame.Clip);
            }

            count++;
            memberFrame.InLiquid = true;
            x0 = MathF.Min(x0, memberFrame.Rect.X);
            y0 = MathF.Min(y0, memberFrame.Rect.Y);
            x1 = MathF.Max(x1, memberFrame.Rect.X + width);
            y1 = MathF.Max(y1, memberFrame.Rect.Y + height);
        }

        if (count == 0)
        {
            return;
        }

        LastLiquidGroups++;
        // The smooth minimum grows the union by up to a quarter of the blend distance.
        float blend = group.LiquidBlend, grow = (blend * 0.25f) + 1;
        ref QuadPrimitive quad = ref scene.AddQuad();
        quad.Bounds = new Vector4(x0 - grow, y0 - grow, x1 - x0 + (2 * grow), y1 - y0 + (2 * grow));
        quad.CornerRadii = new Vector4(blend, 0, 0, 0);
        quad.Opacity = groupFrame.Opacity / GroupAlpha;
        quad.Clip = ToVector(clip);
        quad.Kind = QuadPrimitive.KindLiquid;
        quad.Glass = group.Glass ? scene.AddGlass(group.GlassLook) : -1;
        quad.LiquidStart = start;
        quad.LiquidCount = count;
    }

    /// <summary>
    /// Draws the visual's image with its fit: the drawn rect (snapped to device pixels) and the part of the image
    /// shown in it, from the mip level nearest above the size the whole image is drawn at.
    /// </summary>
    private bool EmitImage(
        Scene.Scene scene, ref Visual visual, ref Frame frame, float opacity, float scale, double time)
    {
        ImageSource? source = Images.Resolve(visual.ImageId);
        if (source == null)
        {
            return false;
        }

        RectF rect = frame.Rect;
        float imageWidth = source.Size.X, imageHeight = source.Size.Y;
        if (imageWidth <= 0 || imageHeight <= 0 || rect.Width <= 0 || rect.Height <= 0)
        {
            return false;
        }
        // imageScale: logical px per natural px. shownLeft, shownTop, shownRight, shownBottom: the part of the image
        // shown, as fractions.
        float imageScale, shownLeft = 0, shownTop = 0, shownRight = 1, shownBottom = 1;
        RectF drawn;
        switch (visual.ImageFit)
        {
            case ImageFit.Fill:
                drawn = rect;
                imageScale = MathF.Max(rect.Width / imageWidth, rect.Height / imageHeight);
                break;
            case ImageFit.Cover:
                {
                    imageScale = MathF.Max(rect.Width / imageWidth, rect.Height / imageHeight);
                    // The fraction shown.
                    float shownWidth = rect.Width / (imageWidth * imageScale);
                    float shownHeight = rect.Height / (imageHeight * imageScale);
                    (shownLeft, shownRight) = ((1 - shownWidth) * 0.5f, (1 + shownWidth) * 0.5f);
                    (shownTop, shownBottom) = ((1 - shownHeight) * 0.5f, (1 + shownHeight) * 0.5f);
                    drawn = rect;
                    break;
                }
            case ImageFit.None:
                {
                    imageScale = 1;
                    float x = rect.X + ((rect.Width - imageWidth) * 0.5f);
                    float y = rect.Y + ((rect.Height - imageHeight) * 0.5f);
                    float x0 = MathF.Max(x, rect.X), y0 = MathF.Max(y, rect.Y);
                    float x1 = MathF.Min(x + imageWidth, rect.Right), y1 = MathF.Min(y + imageHeight, rect.Bottom);
                    drawn = new RectF(x0, y0, x1 - x0, y1 - y0);
                    (shownLeft, shownRight) = ((x0 - x) / imageWidth, (x1 - x) / imageWidth);
                    (shownTop, shownBottom) = ((y0 - y) / imageHeight, (y1 - y) / imageHeight);
                    break;
                }
            default: // Contain
                imageScale = MathF.Min(rect.Width / imageWidth, rect.Height / imageHeight);
                drawn = new RectF(
                    rect.X + ((rect.Width - (imageWidth * imageScale)) * 0.5f),
                    rect.Y + ((rect.Height - (imageHeight * imageScale)) * 0.5f),
                    imageWidth * imageScale,
                    imageHeight * imageScale);
                break;
        }
        // Whole device pixels: a letterboxed image otherwise starts mid-pixel and every edge is soft.
        // Under a scroll still moving, snapped where it will rest and carried from there with the text (Frame.Carry).
        Vector2 carry = frame.Carry * scale;
        float left = PixelSnap.Round((drawn.X * scale) - carry.X) + carry.X;
        float top = PixelSnap.Round((drawn.Y * scale) - carry.Y) + carry.Y;
        float right = PixelSnap.Round((drawn.Right * scale) - carry.X) + carry.X;
        float bottom = PixelSnap.Round((drawn.Bottom * scale) - carry.Y) + carry.Y;
        if (right <= left || bottom <= top)
        {
            return false;
        }

        float worldScale = WorldScale(frame.World);
        int level = Images.ChooseLevel(
            source, imageWidth * imageScale * scale * worldScale, imageHeight * imageScale * scale * worldScale);
        ImageEntry entry = Images.Get(source, level);
        ref QuadPrimitive quad = ref scene.AddQuad();
        quad.Bounds = new Vector4(left / scale, top / scale, (right - left) / scale, (bottom - top) / scale);
        float radius = Math.Clamp(
            (float)_tracks[visual.TrackSlot][Radius].Value(time), 0, MathF.Min(quad.Bounds.Z, quad.Bounds.W) * 0.5f);
        quad.CornerRadii = new Vector4(radius);
        quad.Background = Vector4.One;
        quad.BorderColor = new Vector4(
            entry.X + (shownLeft * entry.Width),
            entry.Y + (shownTop * entry.Height),
            (shownRight - shownLeft) * entry.Width,
            (shownBottom - shownTop) * entry.Height);
        quad.Opacity = opacity;
        quad.Clip = ToVector(frame.Clip);
        quad.Kind = QuadPrimitive.KindImage;
        return true;
    }

    /// <summary>
    /// Draws the visual's vector path in its text colour: the view box fitted into the visual (aspect kept, centred),
    /// its origin on a whole device pixel, rasterized once per path and size into the coverage atlas.
    /// </summary>
    private int EmitPath(Scene.Scene scene, ref Visual visual, ref Frame frame, float opacity, float scale, double time)
    {
        Vector4 color = Straight(ref _tracks[visual.TrackSlot], TextRed, time);
        if (color.W <= 0)
        {
            return 0;
        }

        VectorPathInfo info = PathInfo(visual.PathId);
        if (info.Width <= 0)
        {
            return 0;
        }

        RectF rect = frame.Rect;
        float fit = MathF.Min(rect.Width / info.Width, rect.Height / info.Height);
        Vector2 origin = new(
            rect.X + ((rect.Width - (info.Width * fit)) * 0.5f), rect.Y + ((rect.Height - (info.Height * fit)) * 0.5f));
        RectF clip = frame.Clip;
        Vector2 local = origin;
        float zoom = 1;
        bool resample = false;
        if (frame.World != 0)
        {
            ref World world = ref _worlds[frame.World];
            if (SnapsToWindow(in world, out zoom))
            {
                // A settled scale and move: drawn in the window, rasterized at the size it appears.
                local = origin;
                origin = Vector2.Transform(origin, world.Matrix);
                clip = Bounds(world.Matrix, clip).Intersect(world.ScreenClip);
            }
            else
            {
                zoom = WorldScale(frame.World);
                if (NearRest(frame.World))
                {
                    // As text does (see EmitTransformedGlyphs): the bitmap it rests with, where it will be.
                    zoom = 1;
                    origin = new Vector2(PixelSnap.Round(origin.X * scale), PixelSnap.Round(origin.Y * scale)) / scale;
                }
                else if (!world.Settled)
                {
                    zoom = SizeBucket(fit * scale * zoom) / (fit * scale);
                }

                resample = true;
            }
        }

        GlyphEntry entry = Glyphs!.GetPath(visual.PathId, fit * scale * zoom, MathF.Max(info.Width, info.Height));
        if (entry.Width == 0)
        {
            return 0;
        }

        Vector4 box = GlyphBox(entry);

        scene.CurrentTransform = resample ? frame.World : 0; // snapped: in the window
        ref QuadPrimitive quad = ref scene.AddQuad();
        if (resample)
        {
            // Through the transform: the bitmap is resampled, its texels 1 / (scale · zoom) local px apart.
            float texelSize = 1 / (scale * zoom);
            quad.Bounds = new Vector4(
                origin.X + (box.X * texelSize),
                origin.Y - (box.Y * texelSize),
                box.Z * texelSize,
                box.W * texelSize);
            quad.GlyphScale = 1 / zoom;
        }
        else
        {
            float inverseScale = 1 / scale;
            // A move still moving: see EmitTransformedGlyphs.
            bool glide = frame.World != 0 && !_worlds[frame.World].Settled;
            if (glide)
            {
                origin = local;
            }

            float ox = PixelSnap.Round(origin.X * scale), oy = PixelSnap.Round(origin.Y * scale);
            if (glide)
            {
                ox += _worlds[frame.World].Matrix.M31 * scale;
                oy += _worlds[frame.World].Matrix.M32 * scale;
            }
            else if (frame.World == 0)
            {
                // Its own move, as text's (see EmitGlyphs): snapped where it rests, carried the rest of the way.
                Vector2 own = Glide(ref _tracks[visual.TrackSlot], time, scale, out glide) + (frame.Carry * scale);
                glide |= own != Vector2.Zero;
                if (glide)
                {
                    ox = PixelSnap.Round((origin.X * scale) - own.X) + own.X;
                    oy = PixelSnap.Round((origin.Y * scale) - own.Y) + own.Y;
                }
            }

            quad.Bounds = new Vector4(
                (ox + box.X) * inverseScale,
                (oy - box.Y) * inverseScale,
                box.Z * inverseScale,
                box.W * inverseScale);
            if (glide)
            {
                quad.GlyphScale = 1;
            }
        }

        quad.CornerRadii = new Vector4(entry.X, entry.Y, entry.Width, entry.Height);
        quad.Background = color;
        quad.Opacity = opacity;
        quad.Clip = ToVector(clip);
        // A layered icon keeps its own colours.
        quad.Kind = entry.Color ? QuadPrimitive.KindColorGlyph : QuadPrimitive.KindGlyph;
        ResampleIfScaled(ref quad, entry);
        scene.CurrentTransform = frame.World;
        return 1;
    }

    private readonly record struct VectorPathInfo(float Width, float Height);
    private readonly Dictionary<int, VectorPathInfo> _pathInfo = [];

    /// <summary>A path's view box size, looked up once (the registry takes a lock).</summary>
    private VectorPathInfo PathInfo(int id)
    {
        if (_pathInfo.TryGetValue(id, out VectorPathInfo info))
        {
            return info;
        }

        info = VectorPath.Find(id) is { } path ? new VectorPathInfo(path.ViewBox.Width, path.ViewBox.Height) : default;
        _pathInfo[id] = info;
        return info;
    }

    // A field's line numbers, the end of its run: down with its scroll, held still across it, in the clip its text has
    // before it is kept out of their gutter.
    private int EmitPinnedGlyphs(
        Scene.Scene scene,
        ref Visual visual,
        ref Frame frame,
        float opacity,
        float scale,
        double time,
        RectF box,
        RectF textClip)
    {
        RectF scrolled = frame.Rect, clipped = frame.TextClip;
        Vector2 carry = frame.ChildCarry;
        frame.Rect = new RectF(box.X, scrolled.Y, scrolled.Width, scrolled.Height);
        frame.TextClip = textClip;
        frame.ChildCarry.X -= visual.ScrollCarry.X;
        int from = Math.Max(0, visual.GlyphFill - visual.PinnedGlyphs);
        int emitted = EmitGlyphs(scene, ref visual, ref frame, opacity, scale, time, from, visual.GlyphFill);
        frame.Rect = scrolled;
        frame.TextClip = clipped;
        frame.ChildCarry = carry;
        return emitted;
    }

    private static RectF ClipLeft(RectF clip, float left)
    {
        float from = MathF.Max(clip.X, left);
        return new RectF(from, clip.Y, MathF.Max(0, clip.Right - from), clip.Height);
    }

    private int EmitGlyphs(
        Scene.Scene scene,
        ref Visual visual,
        ref Frame frame,
        float opacity,
        float scale,
        double time,
        int from = 0,
        int to = -1)
    {
        int start = scene.QuadCount;
        int emitted = EmitGlyphRun(scene, ref visual, ref frame, opacity, scale, time, from, to);
        bool shimmers = visual.Xf != 0
            && _xforms[visual.Xf - 1].Loop == LoopKind.Shimmer
            && _xforms[visual.Xf - 1].LoopPeriod > 0;
        if (shimmers)
        {
            Shimmer(scene.WritableQuads[start..], visual.FontSize, _xforms[visual.Xf - 1], time);
        }

        return emitted;
    }

    // A light 4 em wide crossing the words once a period, from wholly before the first glyph to wholly past the last
    // (not the text's box, which may be wider): each glyph is faded to the rest's level by how far its middle is from
    // the light's, smoothly to none at the light's edge.
    private static void Shimmer(Span<QuadPrimitive> glyphs, float fontSize, in Xform xform, double time)
    {
        float start = float.MaxValue, end = float.MinValue;
        foreach (ref readonly QuadPrimitive glyph in glyphs)
        {
            if (IsGlyph(glyph))
            {
                start = MathF.Min(start, glyph.Bounds.X);
                end = MathF.Max(end, glyph.Bounds.X + glyph.Bounds.Z);
            }
        }

        float rest = xform.LoopFrom > 0 ? xform.LoopFrom : 0.45f;
        float reach = MathF.Max(fontSize * 2, 12);
        double cycles = time / xform.LoopPeriod;
        float phase = (float)(cycles - Math.Floor(cycles));
        float light = start - reach + (phase * (end - start + (reach * 2)));
        foreach (ref QuadPrimitive glyph in glyphs)
        {
            if (!IsGlyph(glyph))
            {
                continue;
            }

            float distance = MathF.Abs(glyph.Bounds.X + (glyph.Bounds.Z / 2) - light) / reach;
            float lit = distance < 1 ? 0.5f * (1 + MathF.Cos(distance * MathF.PI)) : 0;
            glyph.Opacity *= rest + ((1 - rest) * lit);
        }
    }

    // A glyph's own colour where it has one (a text field's coloured ranges, its line numbers), as opaque as the
    // visual's text colour is.
    private static Vector4 InkOf(in GlyphRef glyph, Vector4 color)
    {
        if (glyph.Ink == 0)
        {
            return color;
        }

        return InkColor(glyph.Ink - 1, color.W);
    }

    // A colour sent as 0xRRGGBB, as opaque as alpha.
    private static Vector4 InkColor(uint rgb, float alpha) =>
        new(((rgb >> 16) & 0xFF) / 255f, ((rgb >> 8) & 0xFF) / 255f, (rgb & 0xFF) / 255f, alpha);

    private static bool IsGlyph(in QuadPrimitive quad) =>
        quad.Kind is QuadPrimitive.KindGlyph or QuadPrimitive.KindColorGlyph;

    private int EmitGlyphRun(
        Scene.Scene scene,
        ref Visual visual,
        ref Frame frame,
        float opacity,
        float scale,
        double time,
        int from,
        int to)
    {
        ref Channels tracks = ref _tracks[visual.TrackSlot];
        Vector4 color = Straight(ref tracks, TextRed, time);
        if (color.W <= 0)
        {
            return 0;
        }

        GlyphCache cache = Glyphs!;
        var font = new FontId(visual.Font);
        float pixelSize = visual.FontSize * scale;
        RectF textClip = TextClip(ref visual, ref frame);
        Vector4 clip = ToVector(textClip);
        if (visual.ClipText)
        {
            scene.CurrentClipRadii = frame.ChildClipRadii; // the rest of this visual is clipped the same way
        }

        float inverseScale = 1 / scale;
        int emitted = 0;
        int end = to < 0 ? visual.GlyphFill : Math.Min(to, visual.GlyphFill);
        ReadOnlySpan<GlyphRef> run = _glyphs.AsSpan(visual.GlyphStart + from, Math.Max(0, end - from));
        if (frame.World != 0 && pixelSize > 0)
        {
            bool sizeMoving = time < visual.SizeBucketUntil;
            return EmitTransformedGlyphs(
                scene, run, ref frame, font, pixelSize, color, opacity, textClip, scale, sizeMoving);
        }

        if (time < visual.SizeBucketUntil && pixelSize > 0)
        {
            return EmitBucketedGlyphs(scene, run, ref frame, font, pixelSize, color, opacity, clip, scale);
        }
        // Still moving (a dialog growing and recentring, a row sliding to its new place): the glyphs placed as they
        // will be where it rests, snapped there, then carried the exact distance it still has to go, blended between
        // pixels as box edges are. Snapped every frame, text stepped a pixel at a time against its own box.
        Vector2 glide = Glide(ref tracks, time, scale, out bool gliding);
        // Its own scroll moves its text too.
        Vector2 carried = (visual.ClipText && visual.Scrollable ? frame.ChildCarry : frame.Carry) * scale;
        if (carried != Vector2.Zero)
        {
            (glide, gliding) = (glide + carried, true);
        }

        RectF clipRect = textClip;
        int first = FirstInClip(run, frame.Rect.Y, clipRect.Y - (visual.FontSize * 2));
        float last = clipRect.Y + clipRect.Height + (visual.FontSize * 2) - frame.Rect.Y;
        foreach (ref readonly GlyphRef glyph in run[first..])
        {
            // Lines go down the run: past the clip's foot, the rest is out of sight too.
            if (glyph.Y > last)
            {
                break;
            }

            // Pen position in physical px: integer pixel + subpixel bin horizontally, whole-pixel baseline.
            float px = ((frame.Rect.X + glyph.X) * scale) - glide.X;
            float baseline = PixelSnap.Round(((frame.Rect.Y + glyph.Y) * scale) - glide.Y);
            float snappedX = PixelSnap.Floor(px);
            int bin = Math.Min(
                GlyphCache.SubpixelBins - 1, (int)((px + (1f / 256) - snappedX) * GlyphCache.SubpixelBins));
            GlyphEntry entry = cache.Get(GlyphIds.Font(glyph.Glyph, font), GlyphIds.Glyph(glyph.Glyph), pixelSize, bin);
            if (entry.Width == 0)
            {
                continue;
            }

            Vector4 box = GlyphBox(entry);

            ref QuadPrimitive quad = ref scene.AddQuad();
            quad.Bounds = new Vector4(
                (snappedX + glide.X + box.X) * inverseScale,
                (baseline + glide.Y - box.Y) * inverseScale,
                box.Z * inverseScale,
                box.W * inverseScale);
            quad.CornerRadii = new Vector4(entry.X, entry.Y, entry.Width, entry.Height);
            quad.Background = InkOf(glyph, color);
            quad.Opacity = opacity;
            quad.Clip = clip;
            quad.Kind = entry.Color ? QuadPrimitive.KindColorGlyph : QuadPrimitive.KindGlyph;
            if (gliding)
            {
                quad.GlyphScale = 1; // resampled 1:1 at the fractional position
            }

            ResampleIfScaled(ref quad, entry);
            emitted++;
        }

        return emitted;
    }

    // The first glyph whose baseline is at or below top, in a run whose lines go down: a long paragraph scrolled far
    // draws from the lines in its clip rather than turning each of its glyphs above into a quad clipped away. A mark
    // sits off its baseline by less than the margin the caller leaves.
    private static int FirstInClip(ReadOnlySpan<GlyphRef> run, float originY, float top)
    {
        int low = 0;
        int high = run.Length;
        while (low < high)
        {
            int middle = (low + high) >>> 1;
            if (originY + run[middle].Y < top)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        return low;
    }

    /// <summary>
    /// How far, in device px, a visual's own position spring still has to go to rest (zero when it isn't moving).
    /// </summary>
    private static Vector2 Glide(ref Channels tracks, double time, float scale, out bool gliding)
    {
        ref SpringTrack x = ref tracks[X], y = ref tracks[Y];
        gliding = x.IsActive || y.IsActive;
        if (!gliding)
        {
            return default;
        }

        var distance = new Vector2(
            (float)((x.Value(time) - x.Target) * scale), (float)((y.Value(time) - y.Target) * scale));
        gliding = distance != Vector2.Zero;
        return distance;
    }

    /// <summary>
    /// Text under a transform. Once the transform has settled to a scale and a move it is drawn in the window,
    /// rasterized at the size it appears and snapped like other text, so it is as sharp as text laid out at that size.
    /// Otherwise (moving, or turned) it is rasterized at the size it appears (from size buckets while anything
    /// animates) and resampled through the transform.
    /// </summary>
    private int EmitTransformedGlyphs(Scene.Scene scene, ReadOnlySpan<GlyphRef> run, ref Frame frame, FontId font,
        float pixelSize, Vector4 color, float opacity, RectF clipRect, float scale, bool sizeAnimating)
    {
        ref World world = ref _worlds[frame.World];
        GlyphCache cache = Glyphs!;
        int emitted = 0;
        if (!sizeAnimating && SnapsToWindow(in world, out float zoom))
        {
            Vector4 screenClip = ToVector(Bounds(world.Matrix, clipRect).Intersect(world.ScreenClip));
            float size = pixelSize * zoom, inv = 1 / scale;
            // A move still moving: the glyphs placed as they will be where the move started from (snapped there),
            // then carried the exact distance it has gone, blended between pixels as box edges are. So the slow end
            // of a slide glides rather than stepping a pixel at a time, and lands on the same pixels it settles on.
            bool glide = !world.Settled;
            Vector2 move = new Vector2(world.Matrix.M31, world.Matrix.M32) * scale; // a move alone: see SnapsToWindow
            Vector2 carried = frame.Carry * (scale * zoom); // scrolling inside the transform: as in EmitGlyphs
            scene.CurrentTransform = 0;
            foreach (ref readonly GlyphRef glyph in run)
            {
                var pen = new Vector2(frame.Rect.X + glyph.X, frame.Rect.Y + glyph.Y);
                pen = ((glide ? pen : Vector2.Transform(pen, world.Matrix)) * scale) - carried;
                float baseline = PixelSnap.Round(pen.Y) + carried.Y;
                float snappedX = PixelSnap.Floor(pen.X);
                int bin = Math.Min(
                    GlyphCache.SubpixelBins - 1, (int)((pen.X + (1f / 256) - snappedX) * GlyphCache.SubpixelBins));
                GlyphEntry entry = cache.Get(GlyphIds.Font(glyph.Glyph, font), GlyphIds.Glyph(glyph.Glyph), size, bin);
                if (entry.Width == 0)
                {
                    continue;
                }

                Vector4 box = GlyphBox(entry);

                snappedX += carried.X;
                if (glide)
                {
                    (snappedX, baseline) = (snappedX + move.X, baseline + move.Y);
                }

                ref QuadPrimitive quad = ref scene.AddQuad();
                quad.Bounds = new Vector4(
                    (snappedX + box.X) * inv, (baseline - box.Y) * inv, box.Z * inv, box.W * inv);
                quad.CornerRadii = new Vector4(entry.X, entry.Y, entry.Width, entry.Height);
                quad.Background = InkOf(glyph, color);
                quad.Opacity = opacity;
                quad.Clip = screenClip;
                quad.Kind = entry.Color ? QuadPrimitive.KindColorGlyph : QuadPrimitive.KindGlyph;
                if (glide || carried != Vector2.Zero)
                {
                    quad.GlyphScale = 1; // resampled 1:1 at the fractional position
                }

                ResampleIfScaled(ref quad, entry);
                emitted++;
            }

            scene.CurrentTransform = frame.World;
            return emitted;
        }

        if (!sizeAnimating && NearRest(frame.World))
        {
            // Close to the size it rests at (a page zooming into place): the glyphs it will be drawn with once it
            // rests, snapped where they will be, resampled through the transform. As the zoom ends they become exactly
            // those pixels, rather than switching from a size bucket's glyphs to them.
            float inverseScale = 1 / scale;
            Vector4 restClip = ToVector(clipRect);
            foreach (ref readonly GlyphRef glyph in run)
            {
                float px = (frame.Rect.X + glyph.X) * scale;
                float baseline = PixelSnap.Round((frame.Rect.Y + glyph.Y) * scale);
                float snappedX = PixelSnap.Floor(px);
                int bin = Math.Min(
                    GlyphCache.SubpixelBins - 1, (int)((px + (1f / 256) - snappedX) * GlyphCache.SubpixelBins));
                GlyphEntry entry = cache.Get(
                    GlyphIds.Font(glyph.Glyph, font), GlyphIds.Glyph(glyph.Glyph), pixelSize, bin);
                if (entry.Width == 0)
                {
                    continue;
                }

                Vector4 box = GlyphBox(entry);

                ref QuadPrimitive quad = ref scene.AddQuad();
                quad.Bounds = new Vector4(
                    (snappedX + box.X) * inverseScale,
                    (baseline - box.Y) * inverseScale,
                    box.Z * inverseScale,
                    box.W * inverseScale);
                quad.CornerRadii = new Vector4(entry.X, entry.Y, entry.Width, entry.Height);
                quad.Background = InkOf(glyph, color);
                quad.Opacity = opacity;
                quad.Clip = restClip;
                quad.Kind = entry.Color ? QuadPrimitive.KindColorGlyph : QuadPrimitive.KindGlyph;
                quad.GlyphScale = 1;
                ResampleIfScaled(ref quad, entry);
                emitted++;
            }

            return emitted;
        }

        float raster = pixelSize * WorldScale(frame.World);
        if (!world.Settled || sizeAnimating)
        {
            raster = SizeBucket(raster);
        }

        float texelSize = 1 / (raster / pixelSize * scale); // local px per texel
        Vector4 clip = ToVector(clipRect);
        foreach (ref readonly GlyphRef glyph in run)
        {
            float px = frame.Rect.X + glyph.X, py = frame.Rect.Y + glyph.Y;
            GlyphEntry entry = cache.Get(GlyphIds.Font(glyph.Glyph, font), GlyphIds.Glyph(glyph.Glyph), raster, 0);
            if (entry.Width == 0)
            {
                continue;
            }

            Vector4 box = GlyphBox(entry);

            ref QuadPrimitive quad = ref scene.AddQuad();
            quad.Bounds = new Vector4(
                px + (box.X * texelSize),
                py - (box.Y * texelSize),
                box.Z * texelSize,
                box.W * texelSize);
            quad.CornerRadii = new Vector4(entry.X, entry.Y, entry.Width, entry.Height);
            quad.Background = InkOf(glyph, color);
            quad.Opacity = opacity;
            quad.Clip = clip;
            quad.Kind = entry.Color ? QuadPrimitive.KindColorGlyph : QuadPrimitive.KindGlyph;
            quad.GlyphScale = texelSize * scale;
            ResampleIfScaled(ref quad, entry);
            emitted++;
        }

        return emitted;
    }

    /// <summary>
    /// True when <paramref name="world"/> has settled to a uniform scale and a move (no turn): what is under it can be
    /// drawn in the window at <paramref name="zoom"/> times its size, snapped to pixels.
    /// </summary>
    private static bool SnapsToWindow(in World world, out float zoom)
    {
        zoom = world.Matrix.M11;
        // A move alone is drawn in the window while it moves too: resampled through it at a size bucket, text came
        // out softer and a little different, and changed back the moment the move settled (a page sliding in popped
        // at the end).
        if (IsMove(in world.Matrix))
        {
            return true;
        }

        return world.Settled
            && world.Matrix.M12 == 0
            && world.Matrix.M21 == 0
            && zoom > 0
            && MathF.Abs(zoom - world.Matrix.M22) <= 1e-5f * zoom;
    }

    /// <summary>
    /// True when world <paramref name="world"/> is still moving, has no turn, and is within a size bucket of the size
    /// it rests at (taken as its own size): what is under it is drawn from the bitmaps it will rest with.
    /// </summary>
    private bool NearRest(int world)
    {
        ref World space = ref _worlds[world];
        if (space.Settled || space.Matrix.M12 != 0 || space.Matrix.M21 != 0)
        {
            return false;
        }

        float zoom = WorldScale(world);
        return zoom is > 0.84f and < 1.19f;
    }

    /// <summary>True when <paramref name="matrix"/> only moves: no scale and no turn.</summary>
    private static bool IsMove(in Matrix3x2 matrix) =>
        matrix.M11 == 1 && matrix.M22 == 1 && matrix.M12 == 0 && matrix.M21 == 0;

    /// <summary>
    /// Window px per local px along the more stretched axis of world <paramref name="world"/> (1 for none).
    /// </summary>
    private float WorldScale(int world)
    {
        if (world == 0)
        {
            return 1;
        }

        ref Matrix3x2 matrix = ref _worlds[world].Matrix;
        return MathF.Max(
            MathF.Sqrt((matrix.M11 * matrix.M11) + (matrix.M12 * matrix.M12)),
            MathF.Sqrt((matrix.M21 * matrix.M21) + (matrix.M22 * matrix.M22)));
    }

    /// <summary>
    /// Text whose size is animating: glyphs come from the next size bucket up (four per octave, so at most
    /// about 19% larger than drawn) and are resampled to their exact size and unsnapped position. A
    /// 12 → 48 px animation then rasterizes 9 sizes instead of one per frame.
    /// </summary>
    private int EmitBucketedGlyphs(Scene.Scene scene, ReadOnlySpan<GlyphRef> run, ref Frame frame, FontId font,
        float pixelSize, Vector4 color, float opacity, Vector4 clip, float scale)
    {
        float bucket = SizeBucket(pixelSize);
        float shrink = pixelSize / bucket;
        float inverseScale = 1 / scale;
        int emitted = 0;
        foreach (ref readonly GlyphRef glyph in run)
        {
            float px = (frame.Rect.X + glyph.X) * scale;
            float py = (frame.Rect.Y + glyph.Y) * scale;
            GlyphEntry entry = Glyphs!.Get(GlyphIds.Font(glyph.Glyph, font), GlyphIds.Glyph(glyph.Glyph), bucket, 0);
            if (entry.Width == 0)
            {
                continue;
            }

            Vector4 box = GlyphBox(entry);

            ref QuadPrimitive quad = ref scene.AddQuad();
            quad.Bounds = new Vector4(
                (px + (box.X * shrink)) * inverseScale,
                (py - (box.Y * shrink)) * inverseScale,
                box.Z * shrink * inverseScale,
                box.W * shrink * inverseScale);
            quad.CornerRadii = new Vector4(entry.X, entry.Y, entry.Width, entry.Height);
            quad.Background = InkOf(glyph, color);
            quad.Opacity = opacity;
            quad.Clip = clip;
            quad.Kind = entry.Color ? QuadPrimitive.KindColorGlyph : QuadPrimitive.KindGlyph;
            quad.GlyphScale = shrink;
            ResampleIfScaled(ref quad, entry);
            emitted++;
        }

        return emitted;
    }

    /// <summary>
    /// A glyph's or path's box from its pen, in the pixels it was asked for: its bitmap's, times the entry's scale
    /// where it was drawn from a smaller raster (too big for the atlas).
    /// </summary>
    private static Vector4 GlyphBox(in GlyphEntry entry) => new(
        entry.Left * entry.Scale, entry.Top * entry.Scale, entry.Width * entry.Scale, entry.Height * entry.Scale);

    /// <summary>A glyph drawn from a smaller raster is resampled to its box, not drawn a texel to a pixel.</summary>
    private static void ResampleIfScaled(ref QuadPrimitive quad, in GlyphEntry entry)
    {
        if (entry.Scale != 1 && quad.GlyphScale == 0)
        {
            quad.GlyphScale = entry.Scale;
        }
    }

    /// <summary>The smallest size of the form 2^(n/4) at or above <paramref name="pixelSize"/>.</summary>
    internal static float SizeBucket(float pixelSize)
    {
        float steps = MathF.Ceiling((MathF.Log2(pixelSize) * 4) - 1e-3f);
        return MathF.Pow(2, steps / 4);
    }

    private static Extra s_noExtra; // never written: Gradient stays None

    // A window with its own frame: its shadow in the margin round it, its outline and its background, under everything
    // else, as FrameStyle says the desktop's frames are drawn. The shadow changes with focus (SetFrameActive).
    private void EmitWindowFrame(Scene.Scene scene, float scale, double time)
    {
        float inset = Inset / scale;
        float width = (ViewportPixelWidth / scale) - (2 * inset);
        float height = (ViewportPixelHeight / scale) - (2 * inset);

        if (width <= 0 || height <= 0)
        {
            return;
        }

        FrameStyle style = FrameStyle;
        var surface = new Vector4(-inset, -inset, width + (2 * inset), height + (2 * inset));
        Vector4 radii = WindowRadii;
        Span<FrameShadow> shadows = stackalloc FrameShadow[4];
        int count = style.ShadowsAt(FrameActiveAt(time, out _), shadows);
        float corner = style.CornerAt(style.TopCorner, scale) + style.ShadowCornerExtra;
        // Split the window's shadow and outer outline into four perimeter strips around the opaque interior so the
        // GPU never rasterises the millions of hidden pixels behind the window background.
        float maxRadius = MathF.Max(corner, MathF.Max(MathF.Max(radii.X, radii.Y), MathF.Max(radii.Z, radii.W)));
        float cut = maxRadius + 2;
        Span<Vector4> strips = stackalloc Vector4[4];
        int stripCount = 1;
        if (width > (2 * cut) && height > (2 * cut))
        {
            strips[0] = new Vector4(-inset, -inset, width + (2 * inset), inset + cut);
            strips[1] = new Vector4(-inset, height - cut, width + (2 * inset), inset + cut);
            strips[2] = new Vector4(-inset, cut, inset + cut, height - (2 * cut));
            strips[3] = new Vector4(width - cut, cut, inset + cut, height - (2 * cut));
            stripCount = 4;
        }
        else
        {
            strips[0] = surface;
        }

        for (int i = 0; i < count; i++)
        {
            FrameShadow shadow = shadows[i];
            float alpha = shadow.Alpha * style.ShadowColor.A;
            if (alpha <= 0)
            {
                continue;
            }

            float castWidth = width + (2 * shadow.Spread), castHeight = height + (2 * shadow.Spread);
            if (castWidth <= 0 || castHeight <= 0)
            {
                continue;
            }

            var bounds = new Vector4(shadow.X - shadow.Spread, shadow.Y - shadow.Spread, castWidth, castHeight);
            var shadowRadii = new Vector4(MathF.Max(0, corner + (style.ShadowCornerGrows ? shadow.Spread : 0)));
            Vector4 shadowColor = style.ShadowColor.ToVector4() with { W = alpha };
            var cutout = new Vector4(shadow.X, shadow.Y, shadow.Spread, 0); // cut out under the window
            for (int strip = 0; strip < stripCount; strip++)
            {
                ref QuadPrimitive quad = ref scene.AddQuad();
                quad.Bounds = bounds;
                quad.CornerRadii = shadowRadii;
                quad.Background = shadowColor;
                quad.BorderColor = cutout;
                quad.BorderWidth = shadow.Sigma;
                quad.Opacity = 1;
                quad.Clip = strips[strip];
                quad.Kind = QuadPrimitive.KindShadow;
            }
        }

        if (style.OutlineContrast > 0)
        {
            // Outside the window, so under its background: a ring the outline's width round it.
            float outline = FrameStyle.OutlineWidth(scale);
            var outlineBounds = new Vector4(-outline, -outline, width + (2 * outline), height + (2 * outline));
            var outlineRadii = new Vector4(radii.X + outline, radii.Y + outline, radii.Z + outline, radii.W + outline);
            Vector4 outlineColor = Background.Mix(WindowTextColor, style.OutlineContrast).ToVector4() with { W = 1 };
            for (int strip = 0; strip < stripCount; strip++)
            {
                ref QuadPrimitive quad = ref scene.AddQuad();
                quad.Bounds = outlineBounds;
                quad.CornerRadii = outlineRadii;
                quad.Background = outlineColor;
                quad.Opacity = 1;
                quad.Clip = strips[strip];
                quad.Kind = QuadPrimitive.KindRect;
            }
        }

        ref QuadPrimitive background = ref scene.AddQuad();
        background.Bounds = new Vector4(0, 0, width, height);
        background.CornerRadii = radii;
        background.Background = Background.ToVector4() with { W = 1 };
        background.Opacity = 1;
        background.Clip = surface;
        background.Kind = QuadPrimitive.KindRect;
    }

    // Adwaita's outline is the window's own, inside its edge, over what the app drew there.
    private void EmitInnerOutline(Scene.Scene scene, float scale)
    {
        ColorF color = FrameStyle.InnerOutline;
        if (color.A <= 0)
        {
            return;
        }

        float inset = Inset / scale;
        float width = (ViewportPixelWidth / scale) - (2 * inset);
        float height = (ViewportPixelHeight / scale) - (2 * inset);
        if (width <= 0 || height <= 0)
        {
            return;
        }

        ref QuadPrimitive quad = ref scene.AddQuad();
        quad.Bounds = new Vector4(0, 0, width, height);
        quad.CornerRadii = WindowRadii;
        quad.Background = default;
        quad.BorderColor = color.ToVector4();
        quad.BorderWidth = 1;
        quad.Opacity = 1;
        quad.Clip = new Vector4(0, 0, width, height);
        quad.Kind = QuadPrimitive.KindRect;
    }

    /// <summary>
    /// The visual's drop shadow, behind its fill: the casting shape is its rect offset and grown by the spread.
    /// </summary>
    private static void EmitShadow(
        Scene.Scene scene,
        ref Extra extra,
        ref Channels tracks,
        ref Frame frame,
        float width,
        float height,
        float opacity,
        double time)
    {
        ref ExtraChannels channels = ref extra.Tracks;
        Vector4 color = Straight(ref channels, ShadowRed, time);
        if (color.W <= 0)
        {
            return;
        }

        float spread = (float)channels[ShadowSpread].Value(time);
        float castWidth = width + (2 * spread), castHeight = height + (2 * spread);
        if (castWidth <= 0 || castHeight <= 0)
        {
            return;
        }

        float ox = (float)channels[ShadowX].Value(time), oy = (float)channels[ShadowY].Value(time);
        float blur = MathF.Max(0, (float)channels[ShadowBlur].Value(time));
        float radius = Math.Clamp((float)tracks[Radius].Value(time), 0, MathF.Min(width, height) * 0.5f);
        if (radius > 0)
        {
            radius = Math.Clamp(radius + spread, 0, MathF.Min(castWidth, castHeight) * 0.5f);
        }

        ref QuadPrimitive quad = ref scene.AddQuad();
        quad.Bounds = new Vector4(frame.Rect.X + ox - spread, frame.Rect.Y + oy - spread, castWidth, castHeight);
        quad.CornerRadii = new Vector4(radius);
        quad.Background = color;
        quad.BorderColor = new Vector4(ox, oy, spread, 0);
        quad.BorderWidth = blur * 0.5f; // sigma
        quad.GlyphScale = 0;
        quad.Opacity = opacity;
        quad.Clip = ToVector(frame.Clip);
        quad.Kind = QuadPrimitive.KindShadow;
    }

    private static Vector4 Straight(ref ExtraChannels tracks, int first, double time) =>
        Straight(
            (float)tracks[first].Value(time),
            (float)tracks[first + 1].Value(time),
            (float)tracks[first + 2].Value(time),
            (float)tracks[first + 3].Value(time));

    private static Vector4 Straight(ref Channels tracks, int first, double time) =>
        Straight(
            (float)tracks[first].Value(time),
            (float)tracks[first + 1].Value(time),
            (float)tracks[first + 2].Value(time),
            (float)tracks[first + 3].Value(time));

    // A premultiplied colour as straight RGBA, clamped.
    private static Vector4 Straight(float red, float green, float blue, float alpha)
    {
        alpha = Math.Clamp(alpha, 0, 1);
        if (alpha <= 0)
        {
            return default;
        }

        float inverseAlpha = 1 / alpha;
        return Clamp01(new Vector4(red * inverseAlpha, green * inverseAlpha, blue * inverseAlpha, alpha));
    }

    /// <summary>
    /// The visual's text rectangles of one kind: span boxes in its fill and border, selection in
    /// <see cref="SelectionColor"/>, lines in its text colour. Clipped like its glyphs.
    /// </summary>
    private void EmitRects(
        Scene.Scene scene, ref Visual visual, ref Frame frame, float opacity, CommandKind kind, double time)
    {
        ref Channels tracks = ref _tracks[visual.TrackSlot];
        Vector4 color, border = default;
        float borderWidth = 0, radius = 0;
        if (kind == CommandKind.BoxRect)
        {
            color = tracks[Alpha].Value(time) > 0 ? Straight(ref tracks, Red, time) : default;
            borderWidth = tracks[BorderAlpha].Value(time) > 0
                ? MathF.Max(0, (float)tracks[BorderWidth].Value(time))
                : 0;
            if (borderWidth > 0)
            {
                border = Straight(ref tracks, BorderRed, time);
            }

            if (color.W <= 0 && borderWidth <= 0)
            {
                return;
            }

            radius = MathF.Max(0, (float)tracks[Radius].Value(time));
        }
        else
        {
            color = kind switch
            {
                CommandKind.SelectRect => SelectionColor.ToVector4(),
                CommandKind.InactiveSelectRect => (SelectionColor with { A = SelectionColor.A * 0.5f }).ToVector4(),
                CommandKind.SpellRect => SpellErrorColor.ToVector4(),
                CommandKind.MatchRect => MatchColor.ToVector4(),
                _ => Straight(ref tracks, TextRed, time),
            };
        }

        if (kind != CommandKind.BoxRect && color.W <= 0)
        {
            return;
        }

        Vector4 clip = ToVector(TextClip(ref visual, ref frame));
        if (visual.ClipText)
        {
            scene.CurrentClipRadii = frame.ChildClipRadii;
        }

        float scale = Scale;
        ReadOnlySpan<TextRect> rects = _rects.AsSpan(visual.RectStart, visual.RectFill);
        foreach (ref readonly TextRect textRect in rects)
        {
            if (textRect.Kind != kind)
            {
                continue;
            }

            if (kind == CommandKind.SpellRect)
            {
                float squiggleX = frame.Rect.X + textRect.Rect.X;
                float squiggleY = frame.Rect.Y + textRect.Rect.Y;
                Vector4 ink = textRect.Rect.W > 0 ? InkColor((uint)textRect.Rect.W - 1, color.W) : color;
                EmitSquiggle(scene, squiggleX, squiggleY, textRect.Rect.Z, ink, opacity, clip, scale);
                continue;
            }

            ref QuadPrimitive quad = ref scene.AddQuad();
            float x = frame.Rect.X + textRect.Rect.X;
            float y = frame.Rect.Y + textRect.Rect.Y;
            float width = textRect.Rect.Z;
            float height = textRect.Rect.W;
            if (kind == CommandKind.LineRect)
            {
                // Whole device pixels, at least one thick, so a thin underline stays crisp and even.
                float y0 = PixelSnap.Round(y * scale), thickness = MathF.Max(1, MathF.Round(height * scale));
                y = y0 / scale;
                height = thickness / scale;
            }

            quad.Bounds = new Vector4(x, y, width, height);
            quad.CornerRadii = new Vector4(Math.Clamp(radius, 0, MathF.Min(width, height) * 0.5f));
            quad.Background = color;
            quad.BorderColor = border;
            quad.BorderWidth = borderWidth;
            quad.GlyphScale = 0;
            quad.Opacity = opacity;
            quad.Clip = clip;
            quad.Kind = QuadPrimitive.KindRect;
        }
    }

    /// <summary>
    /// Draws the visual's plot (see <see cref="CommandKind.PlotStyle"/>): one quad per segment, the line in the text
    /// colour with round ends and joins, and under it the same colour at the style's opacity fading to nothing at
    /// the visual's bottom edge. A NaN point leaves a gap.
    /// </summary>
    private void EmitPlot(Scene.Scene scene, ref Visual visual, ref Frame frame, float opacity, double time)
    {
        Vector4 color = Straight(ref _tracks[visual.TrackSlot], TextRed, time);
        if (color.W <= 0)
        {
            return;
        }

        ReadOnlySpan<TextRect> rects = _rects.AsSpan(visual.RectStart, visual.RectFill);
        float width = MathF.Max(0, rects[0].Rect.X), area = Math.Clamp(rects[0].Rect.Y, 0, 1);
        Vector4 fill = area > 0 ? color with { W = color.W * area } : default;
        RectF rect = frame.Rect;
        Vector4 clip = ToVector(frame.Clip);
        float reach = width + 1;
        for (int i = 2; i < rects.Length; i++)
        {
            Vector4 fromPoint = rects[i - 1].Rect, toPoint = rects[i].Rect;
            if (float.IsNaN(fromPoint.Y) || float.IsNaN(toPoint.Y))
            {
                continue;
            }

            float ax = rect.X + (fromPoint.X * rect.Width), ay = rect.Y + ((1 - fromPoint.Y) * rect.Height);
            float bx = rect.X + (toPoint.X * rect.Width), by = rect.Y + ((1 - toPoint.Y) * rect.Height);
            if (bx < ax)
            {
                (ax, ay, bx, by) = (bx, by, ax, ay);
            }

            float top = MathF.Min(ay, by) - reach, bottom = MathF.Max(ay, by) + reach;
            if (area > 0)
            {
                bottom = MathF.Max(bottom, rect.Bottom);
            }

            ref QuadPrimitive quad = ref scene.AddQuad();
            quad.Bounds = new Vector4(ax - reach, top, bx - ax + (2 * reach), bottom - top);
            quad.CornerRadii = new Vector4(ax, ay, bx, by);
            quad.Background = color;
            quad.BorderColor = fill;
            quad.BorderWidth = width;
            quad.GlyphScale = rect.Y;
            quad.Glass = rect.Bottom;
            quad.LiquidStart = quad.LiquidCount = 0;
            quad.Opacity = opacity;
            quad.Clip = clip;
            quad.Kind = QuadPrimitive.KindPlot;
        }
    }

    /// <summary>
    /// Draws a <see cref="UI.GradientKind.Ring"/>: an arc from 12 o'clock through the gradient's angle, as wide as its
    /// stripe width, from the fill colour to the gradient's. Nothing when the angle has sprung to 0 or below.
    /// </summary>
    private static void EmitRing(
        Scene.Scene scene, ref Extra extra, ref Channels tracks, ref Frame frame, float width, float height,
        float opacity, double time)
    {
        float sweep = (float)extra.Tracks[GradientAngle].Value(time);
        if (sweep <= 0)
        {
            return;
        }

        ref QuadPrimitive quad = ref scene.AddQuad();
        quad.Bounds = new Vector4(frame.Rect.X, frame.Rect.Y, width, height);
        quad.CornerRadii = new Vector4(0, sweep, 0, 0);
        quad.Background = Straight(ref tracks, Red, time);
        quad.BorderColor = Straight(ref extra.Tracks, GradientRed, time);
        quad.BorderWidth = MathF.Max(extra.StripeWidth, 0.5f);
        quad.Opacity = opacity;
        quad.Clip = ToVector(frame.Clip);
        quad.Kind = QuadPrimitive.KindArc;
    }

    // A rect quad's border with its own width per side, or dashed or dotted: see QuadPrimitive.KindRect.
    private static void SidedBorder(ref QuadPrimitive quad, ref Extra extra)
    {
        float width = quad.BorderWidth;
        Vector4 sides = extra.BorderSides == Vector4.Zero ? Vector4.One : extra.BorderSides;
        quad.GlyphScale = 1 + extra.BorderLine;
        quad.BorderWidth = width * sides.X;
        quad.Glass = width * sides.Y;
        quad.LiquidStart = width * sides.Z;
        quad.LiquidCount = width * sides.W;
    }

    /// <summary>
    /// A wavy line from (x, y), <paramref name="length"/> long: a zigzag of whole-pixel steps (one device pixel, or
    /// more at higher scales) going down two steps and up two, as desktops draw spelling errors.
    /// </summary>
    private static void EmitSquiggle(
        Scene.Scene scene, float x, float y, float length, Vector4 color, float opacity, Vector4 clip, float scale)
    {
        float step = MathF.Max(1, MathF.Round(scale)); // device pixels per step
        float x0 = PixelSnap.Round(x * scale), y0 = PixelSnap.Round(y * scale);
        int steps = (int)MathF.Floor(length * scale / step);
        if (steps < 2)
        {
            steps = 2;
        }

        float inverseScale = 1 / scale;
        ReadOnlySpan<int> wave = [0, 1, 2, 1];
        for (int i = 0; i < steps; i++)
        {
            ref QuadPrimitive quad = ref scene.AddQuad();
            quad.Bounds = new Vector4(
                (x0 + (i * step)) * inverseScale,
                (y0 + (wave[i & 3] * step)) * inverseScale,
                step * inverseScale,
                step * inverseScale);
            quad.CornerRadii = default;
            quad.Background = color;
            quad.BorderColor = default;
            quad.BorderWidth = 0;
            quad.GlyphScale = 0;
            quad.Opacity = opacity;
            quad.Clip = clip;
            quad.Kind = QuadPrimitive.KindRect;
        }
    }

    private void EmitDecorations(Scene.Scene scene, ref Frame frame, float opacity, bool underlines, double time)
    {
        int decoIndex = _indexById[_decoVisual];
        ref Channels tracks = ref _tracks[_visuals[decoIndex].TrackSlot];
        Vector4 color = underlines
            ? Straight(ref tracks, TextRed, time)
            : SelectionColor.ToVector4();
        Vector4 clip = ToVector(frame.ChildClip);
        Vector4 radii = scene.CurrentClipRadii;
        scene.CurrentClipRadii = frame.ChildClipRadii;
        for (int i = 0; i < _decoCount; i++)
        {
            if (_decoUnderline[i] != underlines)
            {
                continue;
            }

            Vector4 rect = _decoRects[i];
            ref QuadPrimitive quad = ref scene.AddQuad();
            quad.Bounds = new Vector4(frame.Rect.X + rect.X, frame.Rect.Y + rect.Y, rect.Z, rect.W);
            quad.Background = color;
            quad.Opacity = opacity;
            quad.Clip = clip;
            quad.Kind = QuadPrimitive.KindRect;
        }

        scene.CurrentClipRadii = radii;
    }

    private long BlinkPhase(double time)
    {
        double age = time - _caretEpoch;
        return age >= CaretBlinkTimeout ? long.MaxValue : (long)Math.Floor(Math.Max(0, age) / CaretBlinkHalfPeriod);
    }

    private void EmitCaret(Scene.Scene scene, ref Frame frame, float opacity, float scale, double time)
    {
        long phase = BlinkPhase(time);
        _drawnBlinkPhase = phase;
        if (phase != long.MaxValue && (phase & 1) != 0)
        {
            return; // the "off" half
        }

        int caretIndex = _indexById[_caretVisual];
        ref Channels tracks = ref _tracks[_visuals[caretIndex].TrackSlot];
        // One device pixel per logical px, never thinner than one.
        float width = MathF.Max(1, MathF.Round(scale)) / scale;
        float x = PixelSnap.Round((frame.Rect.X + _caret.X) * scale) / scale;
        float y = PixelSnap.Round((frame.Rect.Y + _caret.Y) * scale) / scale;
        ref QuadPrimitive quad = ref scene.AddQuad();
        quad.Bounds = new Vector4(x, y, width, PixelSnap.Round(_caret.Z * scale) / scale);
        // The text colour, opaque: an empty field's dimmed placeholder must not dim the caret.
        quad.Background = Straight(ref tracks, TextRed, time) with { W = 1 };
        quad.Opacity = opacity;
        quad.Clip = ToVector(frame.ChildClip);
        quad.ClipRadii = frame.ChildClipRadii;
        quad.Kind = QuadPrimitive.KindRect;
    }

    /// <summary>
    /// When the next timed redraw is due (a caret blink toggle), or +∞. The render loop sleeps until
    /// then instead of forever; once the caret stops blinking there is no deadline and idle is zero frames again.
    /// </summary>
    public double NextDeadline(double now)
    {
        double due = _sizeSettlePending ? _sizeSettleAt : double.PositiveInfinity;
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

        if (_sizeSettlePending && now >= _sizeSettleAt)
        {
            // Text whose size stopped animating is redrawn sharp at its exact size.
            _sizeSettlePending = false;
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

        ref Visual visual = ref _visuals[index];
        int count = 0;
        for (int slot = visual.RectStart; slot < visual.RectStart + visual.RectFill; slot++)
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
                snapshot.AddScroll(_visuals[i].Id, _visuals[i].BaseScroll);
            }

            ref Visual visual = ref _visuals[i];
            if (!frame.Visible || visual.RetireGroup != 0 || visual.Id >= InertVisualIds || visual.NoHit)
            {
                continue; // a closing popup can't be hit, nor a mark, nor what the app let the pointer through
            }
            // Hit testing follows where opacity is heading: an opening popup is clickable from its first frame,
            // and anything under a group fading to 0 stops taking clicks at once.
            if (visual.BoxRects > 0)
            {
                // A span is hit only in its pieces of each line.
                ReadOnlySpan<TextRect> rects = _rects.AsSpan(visual.RectStart, visual.RectFill);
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
                            visual.Id, box, frame.HitAlpha, frame.Clip, frame.World);
                    }
                }

                continue;
            }

            entries[count++] = new PresentationSnapshot.Entry(
                visual.Id, frame.Rect, frame.HitAlpha, frame.Clip, frame.World);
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

        ref Channels tracks = ref _tracks[_visuals[index].TrackSlot];
        bounds = new RectF(
            (float)tracks[X].Value(time),
            (float)tracks[Y].Value(time),
            (float)tracks[Width].Value(time),
            (float)tracks[Height].Value(time));
        return true;
    }

    private static Vector4 Clamp01(Vector4 value) => Vector4.Clamp(value, Vector4.Zero, Vector4.One);
}
