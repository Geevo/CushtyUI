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
public sealed class Compositor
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

    /// <summary>Overscroll beyond the content edge is resisted by this factor and capped at <see cref="MaxOverscroll"/>.</summary>
    public const double OverscrollResistance = 0.35;
    public const double MaxOverscroll = 120;

    /// <summary>Seconds without scroll input before an overscrolled container springs back.</summary>
    public const double OverscrollRelease = 0.12;

    private const int ChannelCount = 21;

    // Channel indices.
    private const int X = 0, Y = 1, W = 2, H = 3;
    private const int R = 4, G = 5, B = 6, A = 7;
    private const int Radius = 8, Opacity = 9, BorderW = 10;
    private const int BR = 11, BG = 12, BB = 13, BA = 14;
    private const int TR = 15, TG = 16, TB = 17, TA = 18;
    private const int SX = 19, SY = 20;

    [InlineArray(ChannelCount)]
    private struct Channels
    {
        private SpringTrack _element0;
    }

    // Shadow and gradient channels live in a side table: only visuals that use them pay for the tracks.
    private const int ExtraChannelCount = 17;
    private const int ShX = 0, ShY = 1, ShBlur = 2, ShSpread = 3, ShR = 4, GR = 8, GAngle = 12;
    private const int TrX0 = 13; // trailing bounds, as edges x0, y0, x1, y1 (BoundsTrail)

    [InlineArray(ExtraChannelCount)]
    private struct ExtraChannels
    {
        private SpringTrack _element0;
    }

    private struct Extra
    {
        public ExtraChannels Tracks;
        public GpuCs.UI.GradientKind Gradient;
        public float StripeWidth;
        public bool Glass;
        public GlassPrimitive GlassLook;
        public bool Trail;
        public float LiquidBlend;   // > 0: a liquid group
        public int LiquidGroup;     // visual id of the group this is a member of, 0 = none
        public Vector4 BorderSides; // each side's share of the border width; all 0 = whole
        public float BorderLine;    // GpuCs.UI.BorderLine
    }

    private Extra[] _extras = new Extra[8];
    private int _extraTop;
    private int[] _freeExtras = new int[8];
    private int _freeExtraCount;

    private int AllocExtra()
    {
        int i;
        if (_freeExtraCount > 0) i = _freeExtras[--_freeExtraCount];
        else
        {
            if (_extraTop == _extras.Length)
            {
                Array.Resize(ref _extras, _extraTop * 2);
                CapacityGrowths++;
            }
            i = _extraTop++;
        }
        ref Extra e = ref _extras[i];
        e = default;
        for (int c = 0; c < ExtraChannelCount; c++)
            e.Tracks[c].RestDelta = c <= ShSpread || c >= TrX0 ? GeometryRestDelta : ColorRestDelta;
        return i + 1;
    }

    // Transform channels: another side table, for visuals that have had a transform.
    private const int XformChannelCount = 5;
    private const int XTx = 0, XTy = 1, XSx = 2, XSy = 3, XRot = 4;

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
    /// its text's edges changing by 12 levels in one frame, after frames that changed them by 1. A visual's own position
    /// rests to this too, for the same reason (a dialog recentring as it grows).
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
        public float SpinTurn;          // degrees added to a spin's angle, so a held or resumed spin goes on from where it was
        public bool SpinHeld;           // a spin held still at SpinTurn: nothing moves, so no frames are drawn for it
    }

    // A spin's angle at a time: its turn plus, unless held, how far the clock has turned it.
    private static float SpinAngle(in Xform x, double time)
    {
        if (x.SpinHeld || x.LoopPeriod <= 0) return x.SpinTurn;
        double cycles = time / x.LoopPeriod;
        return x.SpinTurn + (float)(360 * (cycles - Math.Floor(cycles)));
    }

    private Xform[] _xforms = new Xform[8];
    private int _xformTop;
    private int[] _freeXforms = new int[8];
    private int _freeXformCount;

    private int AllocXform()
    {
        int i;
        if (_freeXformCount > 0) i = _freeXforms[--_freeXformCount];
        else
        {
            if (_xformTop == _xforms.Length)
            {
                Array.Resize(ref _xforms, _xformTop * 2);
                CapacityGrowths++;
            }
            i = _xformTop++;
        }
        ref Xform x = ref _xforms[i];
        x = default;
        x.OriginX = x.OriginY = 0.5f;
        x.Tracks[XSx] = new SpringTrack(1);
        x.Tracks[XSy] = new SpringTrack(1);
        for (int c = 0; c < XformChannelCount; c++)
            x.Tracks[c].RestDelta = c switch { XSx or XSy => ScaleRestDelta, XRot => RotationRestDelta, _ => MoveRestDelta };
        return i + 1;
    }

    private void FreeXform(ref Visual v)
    {
        if (v.Xf == 0) return;
        if (_freeXformCount == _freeXforms.Length)
        {
            Array.Resize(ref _freeXforms, _freeXformCount * 2);
            CapacityGrowths++;
        }
        _freeXforms[_freeXformCount++] = v.Xf - 1;
        v.Xf = 0;
    }

    /// <summary>
    /// A transform as drawn this frame: from the space of the visuals under it (their laid-out, scrolled
    /// coordinates) to the window, its inverse, and the window clip that applied outside the outermost transform.
    /// </summary>
    private struct World
    {
        public Matrix3x2 M;
        public Matrix3x2 Inverse;
        public RectF ScreenClip;
        public bool Settled;    // no transform in the chain is animating
    }

    private World[] _worlds = new World[8];
    private int _worldCount;

    private void FreeExtra(ref Visual v)
    {
        if (v.Extra == 0) return;
        if (_freeExtraCount == _freeExtras.Length)
        {
            Array.Resize(ref _freeExtras, _freeExtraCount * 2);
            CapacityGrowths++;
        }
        _freeExtras[_freeExtraCount++] = v.Extra - 1;
        v.Extra = 0;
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
        public Vector2 ScrollCarry;      // while its scroll moves: how far its content is drawn from where it rests (see Frame.Carry)
        public double BaseScrollX, BaseScrollY;
        public int ClipId;          // visual id of the clipping/scrolling ancestor, 0 = none
        public int ClipIndex;       // resolved index of ClipId (-1 = none); see ResolveClips
        public bool Unclipped;      // follows ClipId's scroll offset but is not clipped by it (popups)
        public bool PassThrough;    // an opacity group: visuals placed under it inherit its opacity but are not clipped to it
        public int ScrollXId;       // != 0: visual id of a scroller whose sideways offset this one's children also follow
        public int ScrollXIndex;    // resolved index of ScrollXId (-1 = none); see ResolveClips
        public int RetireGroup;     // != 0: closed popup fading out under a ghost id; the group root's ghost id
        public int GlyphStart, GlyphCount, GlyphFill;
        public int RectStart, RectCount, RectFill;  // text rectangles in _rects (spans, underlines, selection)
        public int BoxRects;            // how many of them are BoxRect: then the box is drawn and hit in those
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
        public Vector2 ScrollExtent;
        public float ScrollbarSize;      // overlay scrollbar thickness (0 = none)
        public bool ScrollbarDragging;
        public double LastScrollInput;
        public int T;                   // slot of its spring tracks in _tracks (kept out of line so moving a visual is cheap)
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GlyphRef
    {
        public uint Glyph;
        public float X, Y;
    }

    /// <summary>Per-frame derived placement: presented rect and clip, plus what children of this visual inherit.</summary>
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
        public Vector4 ClipRadii;       // Clip's corners rounded (tl, tr, br, bl), from rounded clipping ancestors
        public Vector4 ChildClipRadii;  // ChildClip's
        public bool Visible;        // intersects its clip (else culled from drawing and hit testing)
        public bool InLiquid;       // its box is drawn by its liquid group this frame (set and cleared while building the scene)
        public float Opacity;       // own opacity times the inherited group opacity
        public float ChildAlpha;    // group opacity passed to visuals placed under this one (= Opacity)
        public float HitAlpha;      // opacity targets multiplied down the chain: what hit testing goes by
        // Logical px: how far scrolling ancestors still moving carry this visual from where it will rest, the offsets
        // there being whole device pixels. Text and icons snap where they rest and are carried the rest, blended between
        // pixels, so a slow scroll (the bounce back from overscroll) glides rather than stepping a pixel at a time.
        public Vector2 Carry;
        public Vector2 ChildCarry;  // what visuals placed under this one are carried: Carry plus its own scroll's
    }

    private Visual[] _visuals = new Visual[64];

    /// <summary>
    /// Visual ids from here up are the window's own marks over the content (an inspector's outline): never hit by the
    /// pointer. Elements use ids below it.
    /// </summary>
    public const int InertVisualIds = 0x7F000000;
    // Each visual's spring tracks (about 1.3 KB), by Visual.T. Out of line so that compaction and paint-order sorting,
    // which move visuals, move only the small header: a list scrolling under a large reader moved megabytes a frame.
    private Channels[] _tracks = new Channels[64];
    private int[] _freeTracks = new int[64];
    private int _freeTrackCount, _trackTop;
    private int _count;
    private int _dead; // removed visuals not yet compacted away (see Compact)
    private readonly Dictionary<int, int> _indexById = new(64);
    private double _lastSampleTime = double.NegativeInfinity;
    private double _sizeSettleAt;
    private bool _sizeSettlePending;
    private int _activeTracks;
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
    private readonly GlyphCache? _glyphCache;
    private readonly ImageCache _imageCache;

    // The text caret and the focused field's decorations (selection, composition underline).
    private int _caretVisual;           // 0 = none
    private Vector3 _caret;             // x, top, height (relative to the visual)
    private double _caretEpoch;         // blink restarts here
    private long _drawnBlinkPhase = -1;
    private int _decoVisual;
    private Vector4[] _decoRects = new Vector4[8];
    private bool[] _decoUnderline = new bool[8];
    private int _decoCount;

    /// <summary>Caret on/off half-period, and how long after the last edit or move it keeps blinking (then it stays on and frames stop).</summary>
    public const double CaretBlinkHalfPeriod = 0.53;
    public const double CaretBlinkTimeout = 20 * CaretBlinkHalfPeriod;

    /// <summary>Selection highlight colour, and scrollbar thumbs at rest and while dragged (the theme's; see <see cref="ChromeColor"/>).</summary>
    public ColorF SelectionColor { get; private set; } = new(0.30f, 0.50f, 0.95f, 0.45f);
    public ColorF ScrollbarColor { get; private set; } = new(1, 1, 1, 0.28f);
    public ColorF ScrollbarActiveColor { get; private set; } = new(1, 1, 1, 0.55f);
    /// <summary>The wavy line under misspelled words.</summary>
    public ColorF SpellErrorColor { get; private set; } = new(1f, 0.33f, 0.33f);
    /// <summary>Find matches, behind the text.</summary>
    public ColorF MatchColor { get; private set; } = new(1f, 0.80f, 0.25f, 0.30f);
    /// <summary>The theme's text colour, which a frame of the window's own mixes its outline from.</summary>
    public ColorF WindowTextColor { get; private set; } = new(0.92f, 0.92f, 0.94f);

    // The window's own colours (background, selection, scrollbars), four channels each, on springs so a theme
    // change can fade them with everything else. Slot 0 is the background, then ChromeColor + 1.
    private readonly SpringTrack[] _windowColors = new SpringTrack[4 * 7];
    private bool _windowColorsSet;
    private int _windowColorsActive;

    private ColorF WindowColor(int slot, double time)
    {
        int b = slot * 4;
        return new((float)_windowColors[b].Value(time), (float)_windowColors[b + 1].Value(time),
            (float)_windowColors[b + 2].Value(time), (float)_windowColors[b + 3].Value(time));
    }

    private void SetWindowColor(int slot, in CompositorCommand cmd)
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
        }
        int b = slot * 4;
        SpringSpec spec = cmd.SpringDuration > 0 ? new SpringSpec(cmd.SpringDuration, cmd.SpringBounce) : default;
        for (int c = 0; c < 4; c++)
        {
            ref SpringTrack t = ref _windowColors[b + c];
            double v = cmd.Value[c];
            if (cmd.SpringDuration > 0) t.AnimateTo(v, spec, cmd.Time);
            else t.Snap(v);
            if (t.IsActive) { _windowColorsActive++; _activeTracks++; }
        }
        SampleWindowColors(cmd.Time);
        NeedsRedraw = true;
    }

    private void SeedWindowColor(int slot, ColorF color)
    {
        Vector4 v = color.ToVector4();
        for (int c = 0; c < 4; c++) _windowColors[slot * 4 + c] = new SpringTrack(v[c]) { RestDelta = 0.5 / 255 };
    }

    private void SampleWindowColors(double time)
    {
        if (!_windowColorsSet) return;
        Background = WindowColor(0, time);
        SelectionColor = WindowColor(1 + (int)ChromeColor.Selection, time);
        ScrollbarColor = WindowColor(1 + (int)ChromeColor.Scrollbar, time);
        ScrollbarActiveColor = WindowColor(1 + (int)ChromeColor.ScrollbarActive, time);
        SpellErrorColor = WindowColor(1 + (int)ChromeColor.SpellError, time);
        MatchColor = WindowColor(1 + (int)ChromeColor.Match, time);
        WindowTextColor = WindowColor(1 + (int)ChromeColor.WindowText, time);
    }

    // Advances the window colours; returns how many channels still move.
    private int TickWindowColors(double time)
    {
        if (_windowColorsActive == 0) return 0;
        int active = 0;
        for (int i = 0; i < _windowColors.Length; i++)
            if (_windowColors[i].IsActive && _windowColors[i].Update(time)) active++;
        _windowColorsActive = active;
        return active;
    }

    /// <param name="glyphCache">Rasterizes text runs; without one, text visuals draw only their background.</param>
    public Compositor(GlyphCache? glyphCache = null, ImageCache? imageCache = null)
    {
        _glyphCache = glyphCache;
        _imageCache = imageCache ?? new ImageCache();
    }

    /// <summary>The image atlas this compositor fills (the renderer mirrors <see cref="ImageCache.Page"/>).</summary>
    public ImageCache Images => _imageCache;

    /// <summary>Image quads emitted by the last <see cref="BuildScene"/>.</summary>
    public int LastImageCount { get; private set; }

    public GlyphCache? Glyphs => _glyphCache;

    /// <summary>Glyph quads emitted by the last <see cref="BuildScene"/>.</summary>
    public int LastGlyphCount { get; private set; }

    /// <summary>Visuals skipped by the last <see cref="BuildScene"/> because they were clipped out entirely.</summary>
    public int LastCulledCount { get; private set; }

    /// <summary>Times the visual storage grew (a new high-water mark of live visuals; each one allocates once).</summary>
    public int CapacityGrowths { get; private set; }

    /// <summary>
    /// Incremented whenever a sampled scroll offset changes or a transform moves (each frame it animates, the frame
    /// after, and when one is set). Content then moved under a stationary pointer, so the host re-runs hover hit testing.
    /// </summary>
    public int ScrollVersion { get; private set; }

    private bool _xformMoved, _xformMovedLastFrame;

    public int VisualCount => _count - _dead;

    /// <summary>How many text rectangles of a kind the live visuals hold (tests: squiggles, selection).</summary>
    internal int CountRects(CommandKind kind)
    {
        int n = 0;
        for (int i = 0; i < _count; i++)
        {
            ref Visual v = ref _visuals[i];
            if (v.Dead) continue;
            for (int r = v.RectStart; r < v.RectStart + v.RectCount; r++) if (_rects[r].Kind == kind) n++;
        }
        return n;
    }

    /// <summary>Number of spring channels that were still moving after the last <see cref="Tick"/>.</summary>
    public int ActiveTrackCount => _activeTracks;

    /// <summary>True when something changed that requires a redraw even if nothing is animating.</summary>
    public bool NeedsRedraw { get; private set; } = true;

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

    /// <summary>What the surface is cleared to: the background, or nothing round a window that draws its own shadow.</summary>
    public ColorF ClearColor => Inset > 0 ? default : Background;

    // The window within the surface, in logical px: what the app draws is cut to it when there is a margin.
    private RectF WindowClip => Inset > 0
        ? new RectF(0, 0, (ViewportPixelWidth - 2 * Inset) / Scale, (ViewportPixelHeight - 2 * Inset) / Scale)
        : RectF.Infinite;
    public ColorF Background { get; private set; } = new(0.08f, 0.08f, 0.1f);

    /// <summary>How a window drawing its own frame draws it: its shadow, corners and outline (the desktop's by default).</summary>
    public FrameStyle FrameStyle { get; set; } = FrameStyle.Current;

    // The window's corners (top-left, top-right, bottom-right, bottom-left) while it has a margin, square without.
    private Vector4 WindowRadii
    {
        get
        {
            if (Inset <= 0) return default;
            float top = FrameStyle.CornerAt(FrameStyle.TopCorner, Scale), bottom = FrameStyle.CornerAt(FrameStyle.BottomCorner, Scale);
            return new Vector4(top, top, bottom, bottom);
        }
    }

    // Focus, for the frame's shadow: the target, and where the change towards it began (progress, value shown, time).
    private bool _frameActive = true, _frameFading;
    private float _frameFromProgress = 1, _frameFromValue = 1;
    private double _frameFromTime;

    private void SetFrameActive(bool active, double time)
    {
        if (active == _frameActive) return;
        float p = FrameActiveAt(time, out _, out float progress);
        (_frameFromProgress, _frameFromValue, _frameFromTime) = (progress, p, time);
        _frameActive = active;
        _frameFading = true;
        _activeTracks++;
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
        (progress, float value) = FrameStyle.Fade(_frameFromProgress, _frameFromValue, _frameActive, Math.Max(0, time - _frameFromTime));
        float target = _frameActive ? 1 : 0;
        done = value == target && progress == target;
        return value;
    }

    public bool IsAnimating => _activeTracks > 0;

    /// <summary>
    /// A looping visual (a spinner) was drawn in the last frame and the window isn't hidden: the next frame is due
    /// at the display's pace. Removed, scrolled out, transparent or in a hidden window, a loop draws nothing.
    /// </summary>
    public bool IsLooping => _loopsDrawn && !_hidden;
    private bool _loopsDrawn, _hidden;

    public void Apply(in CompositorCommand cmd)
    {
        // Never start a segment earlier than the last presented sample: that keeps what is on
        // screen continuous even if a command was stamped slightly before the previous frame.
        double time = Math.Max(cmd.Time, _lastSampleTime);

        switch (cmd.Kind)
        {
            case CommandKind.CreateVisual:
                CreateVisual(cmd.VisualId);
                break;
            case CommandKind.RemoveVisual:
                RemoveVisual(cmd.VisualId);
                break;
            case CommandKind.RetireVisual:
                RetireVisual(cmd, time);
                break;
            case CommandKind.SetProperty:
                SetProperty(cmd, time);
                break;
            case CommandKind.SetViewport:
                ViewportPixelWidth = (int)cmd.Value.X;
                ViewportPixelHeight = (int)cmd.Value.Y;
                Scale = cmd.Value.Z;
                Inset = (int)cmd.Value.W;
                break;
            case CommandKind.SetOrder:
                if (_indexById.TryGetValue(cmd.VisualId, out int oi) && _visuals[oi].Order != (int)cmd.Value.X)
                {
                    _visuals[oi].Order = (int)cmd.Value.X;
                    _orderDirty = true;
                }
                break;
            case CommandKind.SetBackground:
                SetWindowColor(0, cmd);
                break;
            case CommandKind.SetLoop:
            {
                if (!_indexById.TryGetValue(cmd.VisualId, out int li)) break;
                ref Visual lv = ref _visuals[li];
                if (lv.Xf == 0)
                {
                    if (cmd.Value.X == 0) break;
                    lv.Xf = AllocXform();
                    _xforms[lv.Xf - 1].OriginX = _xforms[lv.Xf - 1].OriginY = 0.5f;
                }
                ref Xform lx = ref _xforms[lv.Xf - 1];
                var kind = (LoopKind)cmd.Value.X;
                bool held = kind == LoopKind.Spin && cmd.Value.Z != 0;
                if (kind == LoopKind.Spin && lx.Loop == LoopKind.Spin)
                {
                    // Held, resumed or turning at a new speed, a spin goes on from the angle it has now rather than
                    // jumping to the one the clock gives the new speed.
                    float angle = SpinAngle(lx, cmd.Time) % 360;
                    lx.LoopPeriod = cmd.Value.Y;
                    lx.SpinHeld = false;
                    lx.SpinTurn = held ? angle : angle - SpinAngle(lx with { SpinTurn = 0 }, cmd.Time);
                }
                else lx.SpinTurn = 0;
                lx.SpinHeld = held;
                lx.Loop = kind;
                (lx.LoopPeriod, lx.LoopFrom, lx.LoopSpan) = (cmd.Value.Y, held ? 0 : cmd.Value.Z, cmd.Value.W);
                NeedsRedraw = true;
                break;
            }
            case CommandKind.SetWindowActive:
                SetFrameActive(cmd.Value.X != 0, time);
                break;
            case CommandKind.SetWindowHidden:
                _hidden = cmd.Value.X != 0;
                if (!_hidden) NeedsRedraw = true;
                break;
            case CommandKind.SetChromeColor:
            {
                SetWindowColor(1 + cmd.VisualId, cmd);
                break;
            }
            case CommandKind.SetClip:
                if (_indexById.TryGetValue(cmd.VisualId, out int ci))
                {
                    _visuals[ci].ClipId = (int)cmd.Value.X;
                    _visuals[ci].Unclipped = cmd.Value.Y != 0;
                    _visuals[ci].PassThrough = cmd.Value.Z != 0;
                    _clipsDirty = true;
                }
                break;
            case CommandKind.SetScrollFollow:
                if (_indexById.TryGetValue(cmd.VisualId, out int fi))
                {
                    _visuals[fi].ScrollXId = (int)cmd.Value.X;
                    _clipsDirty = true;
                    NeedsRedraw = true;
                }
                break;
            case CommandKind.SetText:
                if (_indexById.TryGetValue(cmd.VisualId, out int ti))
                {
                    BeginText(ref _visuals[ti], (int)cmd.Value.X, (int)cmd.Value.Y, cmd.Value.Z, time);
                    _visuals[ti].ClipText = cmd.Value.W != 0;
                }
                break;
            case CommandKind.SetImage:
                if (_indexById.TryGetValue(cmd.VisualId, out int ii))
                {
                    _visuals[ii].ImageId = (int)cmd.Value.X;
                    _visuals[ii].ImageFit = (ImageFit)(int)cmd.Value.Y;
                }
                break;
            case CommandKind.SetPath:
                if (_indexById.TryGetValue(cmd.VisualId, out int pi)) _visuals[pi].PathId = (int)cmd.Value.X;
                break;
            case CommandKind.SetCaret:
                if (cmd.Value.Z > 0)
                {
                    _caretVisual = cmd.VisualId;
                    _caret = new Vector3(cmd.Value.X, cmd.Value.Y, cmd.Value.Z);
                    _caretEpoch = time;
                    _drawnBlinkPhase = -1;
                }
                else if (_caretVisual == cmd.VisualId) _caretVisual = 0;
                break;
            case CommandKind.ClearDecorations:
                _decoVisual = cmd.VisualId;
                _decoCount = 0;
                break;
            case CommandKind.Highlight:
            case CommandKind.Underline:
                if (_decoVisual != cmd.VisualId) { _decoVisual = cmd.VisualId; _decoCount = 0; }
                if (_decoCount == _decoRects.Length)
                {
                    Array.Resize(ref _decoRects, _decoCount * 2);
                    Array.Resize(ref _decoUnderline, _decoCount * 2);
                    CapacityGrowths++;
                }
                _decoRects[_decoCount] = cmd.Value;
                _decoUnderline[_decoCount++] = cmd.Kind == CommandKind.Underline;
                break;
            case CommandKind.TextGlyph:
                if (_indexById.TryGetValue(cmd.VisualId, out int gi))
                {
                    ref Visual tv = ref _visuals[gi];
                    if (tv.GlyphFill < tv.GlyphCount)
                        _glyphs[tv.GlyphStart + tv.GlyphFill++] = new GlyphRef { Glyph = (uint)cmd.Value.X, X = cmd.Value.Y, Y = cmd.Value.Z };
                }
                break;
            case CommandKind.SetRects:
                if (_indexById.TryGetValue(cmd.VisualId, out int rbi)) BeginRects(ref _visuals[rbi], (int)cmd.Value.X);
                break;
            case CommandKind.BoxRect:
            case CommandKind.LineRect:
            case CommandKind.SelectRect:
            case CommandKind.SpellRect:
            case CommandKind.MatchRect:
            case CommandKind.PlotStyle:
            case CommandKind.PlotPoint:
                if (_indexById.TryGetValue(cmd.VisualId, out int rr))
                {
                    ref Visual rv = ref _visuals[rr];
                    if (rv.RectFill < rv.RectCount)
                    {
                        _rects[rv.RectStart + rv.RectFill++] = new TextRect { Rect = cmd.Value, Kind = cmd.Kind };
                        if (cmd.Kind == CommandKind.BoxRect) { rv.BoxRects++; _boxRectLive++; }
                    }
                }
                break;
            case CommandKind.SetScrollExtent:
                if (_indexById.TryGetValue(cmd.VisualId, out int ei))
                {
                    ref Visual sv = ref _visuals[ei];
                    // At the bottom (or heading there) before the content grew: go on to the new bottom, as a chat or
                    // a log does when a line comes in. Scrolled up to read, it stays where it is.
                    bool atEnd = sv.Scrollable && sv.StickToEnd && !sv.ScrollbarDragging
                        && _tracks[sv.T][SY].Target >= MaxScroll(ref sv, 1) - 1;
                    sv.Scrollable = true;
                    sv.StickToEnd = cmd.Value.W != 0;
                    sv.ScrollExtent = new Vector2(cmd.Value.X, cmd.Value.Y);
                    sv.ScrollbarSize = cmd.Value.Z;
                    if (atEnd && sv.StickToEnd)
                    {
                        ref SpringTrack end = ref _tracks[sv.T][SY];
                        double bottom = MaxScroll(ref sv, 1);
                        if (bottom > end.Target)
                        {
                            end.AnimateTo(bottom, ScrollSpring, time);
                            if (end.IsActive) _activeTracks++;
                        }
                    }
                    // Content shrank under the offset (a filtered list, deleted text): jump to the new end,
                    // as browsers do. Springing back would sweep through every row in between, and a
                    // virtualised list would re-render for each page it passed.
                    if (!sv.Overscrolled) SnapScrollIntoRange(ref sv);
                }
                break;
            case CommandKind.ScrollIntoView:
                if (_indexById.TryGetValue(cmd.VisualId, out int ri)) Reveal(ref _visuals[ri], cmd.Value, time);
                break;
            case CommandKind.ScrollBy:
                if (_indexById.TryGetValue(cmd.VisualId, out int si) && cmd.Value.Z != 0)
                {
                    ScrollWithin(si, cmd.Value.X, cmd.Value.Y, time);
                }
                else if (_indexById.TryGetValue(cmd.VisualId, out si))
                {
                    ScrollChain(si, cmd.Value.X, cmd.Value.Y, time);
                }
                break;
            case CommandKind.ScrollTo:
                if (_indexById.TryGetValue(cmd.VisualId, out int ti2)) ScrollTo(ref _visuals[ti2], cmd.Value, time);
                break;
            case CommandKind.ScrollShift:
                if (_indexById.TryGetValue(cmd.VisualId, out int hi) && _visuals[hi].Scrollable)
                {
                    ref Visual hv = ref _visuals[hi];
                    ref Channels ht = ref _tracks[hv.T];
                    // Rows above measured as they came into view, on the way to the end of a list that keeps to its
                    // end (jump to the newest message): holding them still would stop that many pixels short of the
                    // end, and then the list no longer follows what comes in. It goes on to the end instead.
                    bool toEnd = hv.StickToEnd && !hv.ScrollbarDragging && ht[SY].Target >= MaxScroll(ref hv, 1) - 1;
                    if (cmd.Value.X != 0) ht[SX].Shift(cmd.Value.X);
                    if (cmd.Value.Y != 0) ht[SY].Shift(cmd.Value.Y);
                    if (toEnd && ht[SY].Target != MaxScroll(ref hv, 1))
                    {
                        if (ht[SY].IsActive) ht[SY].AnimateTo(MaxScroll(ref hv, 1), ScrollSpring, time);
                        else ht[SY].Snap(MaxScroll(ref hv, 1));
                    }
                }
                break;
        }
        if (cmd.Kind is CommandKind.SetProperty or CommandKind.ScrollBy or CommandKind.SetScrollExtent or CommandKind.ScrollIntoView or CommandKind.ScrollTo or CommandKind.ScrollShift
            && _indexById.TryGetValue(cmd.VisualId, out int live))
            _visuals[live].Live = true;
        NeedsRedraw = true;
    }

    private void CreateVisual(int id)
    {
        if (_indexById.ContainsKey(id)) return;
        if (_count == _visuals.Length) Compact();
        if (_count == _visuals.Length)
        {
            Array.Resize(ref _visuals, _count * 2);
            CapacityGrowths++;
        }
        int slot = TakeTracks();
        ref Visual v = ref _visuals[_count];
        v = default;
        v.T = slot;
        _tracks[slot] = default;
        v.Id = id;
        v.ClipIndex = -1;
        v.ScrollXIndex = -1;
        v.Live = true;
        // Default: paint on top of everything created before. Keeps creation order for callers that never set it.
        v.Order = _nextOrder++;
        if (_count > 0 && _visuals[_count - 1].Order > v.Order) _orderDirty = true;
        _tracks[v.T][Opacity] = new SpringTrack(1);
        _tracks[v.T][A] = new SpringTrack(1);
        _tracks[v.T][TR] = new SpringTrack(1);
        _tracks[v.T][TG] = new SpringTrack(1);
        _tracks[v.T][TB] = new SpringTrack(1);
        _tracks[v.T][TA] = new SpringTrack(1);
        for (int c = 0; c < ChannelCount; c++)
        {
            // Geometry settles to 1/20 px; colours and opacity to ~1/1000. A position carries the visual's text, which glides
            // in fractions of a pixel while it moves (see EmitGlyphs), so it rests as a transform's move does.
            _tracks[v.T][c].RestDelta = c <= Y || c == SX || c == SY ? MoveRestDelta
                : c <= H || c == Radius || c == BorderW || c >= SX ? GeometryRestDelta : ColorRestDelta;
        }
        int capacity = _indexById.Capacity;
        _indexById[id] = _count;
        if (_indexById.Capacity != capacity) CapacityGrowths++;
        _count++;
        _clipsDirty = true;
    }

    private int TakeTracks()
    {
        if (_freeTrackCount > 0) return _freeTracks[--_freeTrackCount];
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
        if (!_indexById.Remove(id, out int index)) return;
        if (_caretVisual == id) _caretVisual = 0;
        if (_decoVisual == id) _decoCount = 0;
        ref Visual v = ref _visuals[index];
        _glyphLive -= v.GlyphCount;
        _rectLive -= v.RectCount;
        _boxRectLive -= v.BoxRects;
        FreeExtra(ref v);
        FreeXform(ref v);
        // Leave a hole and close the holes once, before anything next walks the visuals: a list window
        // shift removes hundreds of rows in one batch, and shifting the array down for each of them
        // (to keep paint order) cost 15 µs a row, 4.5 ms of a 240 Hz scrollbar drag's frame.
        int slot = v.T;
        v = default;
        v.T = slot; // freed by Compact, once the hole is closed
        v.Dead = true;
        v.ClipIndex = -1;
        v.ScrollXIndex = -1;
        _dead++;
        _clipsDirty = true;
    }

    /// <summary>Closes the holes <see cref="RemoveVisual"/> left, keeping paint order. One pass for any number of them.</summary>
    private void Compact()
    {
        if (_dead == 0) return;
        int w = 0;
        for (int r = 0; r < _count; r++)
        {
            if (_visuals[r].Dead)
            {
                _freeTracks[_freeTrackCount++] = _visuals[r].T;
                continue;
            }
            if (w != r)
            {
                _visuals[w] = _visuals[r];
                _indexById[_visuals[w].Id] = w;
            }
            w++;
        }
        Array.Clear(_visuals, w, _count - w);
        _count = w;
        _dead = 0;
        _clipsDirty = true;
    }

    /// <summary>Fade used when a popup closes.</summary>
    public static readonly SpringSpec RetireFade = new(0.12);

    private int _nextGhostId = -1;
    private int _retiringGroups;
    private int[] _retireOld = new int[16], _retireNew = new int[16];

    /// <summary>Visuals still painting after their popup closed (tests/diagnostics).</summary>
    public int RetiringVisualCount { get; private set; }

    private void RetireVisual(in CompositorCommand cmd, double time)
    {
        Compact();
        if (!_indexById.TryGetValue(cmd.VisualId, out int root)) return;
        int group = _nextGhostId;
        int n = 0;
        RenameToGhost(root, group, ref n);
        ref SpringTrack fade = ref _tracks[_visuals[root].T][Opacity];
        if (cmd.Value.X == 0) fade.AnimateTo(0, RetireFade, time); // a popup closing
        else if (cmd.Value.Y != 0)
        {
            if (cmd.SpringDuration > 0) fade.AnimateTo(0, new SpringSpec(cmd.SpringDuration, cmd.SpringBounce), time);
            else fade.Snap(0);
        }
        if (fade.IsActive) _activeTracks++;
        _visuals[root].Live = true;
        _retiringGroups++;
        // Descendants paint after the root (pre-order); they are the visuals whose clip ancestor was renamed.
        for (int j = root + 1; j < _count; j++)
        {
            ref Visual v = ref _visuals[j];
            int k = Array.IndexOf(_retireOld, v.ClipId, 0, n);
            if (k < 0) continue;
            v.ClipId = _retireNew[k];
            if (v.RetireGroup == 0) RenameToGhost(j, group, ref n);
        }
        _clipsDirty = true;
        _orderDirty = true;
    }

    private void RenameToGhost(int index, int group, ref int n)
    {
        ref Visual v = ref _visuals[index];
        if (n == _retireOld.Length)
        {
            Array.Resize(ref _retireOld, n * 2);
            Array.Resize(ref _retireNew, n * 2);
            CapacityGrowths++;
        }
        int ghost = _nextGhostId--;
        if (_nextGhostId == int.MinValue) _nextGhostId = -1;
        _retireOld[n] = v.Id;
        _retireNew[n++] = ghost;
        _indexById.Remove(v.Id);
        if (_caretVisual == v.Id) _caretVisual = 0;
        if (_decoVisual == v.Id) _decoCount = 0;
        _indexById[ghost] = index;
        v.Id = ghost;
        v.RetireGroup = group;
        v.Order += 1 << 28; // stay above live content until gone
        RetiringVisualCount++;
    }

    private static bool XformMoving(ref Xform x)
    {
        ref XformChannels t = ref x.Tracks;
        return t[XTx].IsActive || t[XTy].IsActive || t[XSx].IsActive || t[XSy].IsActive || t[XRot].IsActive;
    }

    private void SweepRetired()
    {
        Compact();
        for (int i = 0; i < _count; i++)
        {
            ref Visual v = ref _visuals[i];
            if (v.RetireGroup != v.Id || _tracks[v.T][Opacity].IsActive || (v.Xf != 0 && XformMoving(ref _xforms[v.Xf - 1]))) continue;
            int group = v.Id;
            _retiringGroups--;
            int w = 0;
            for (int r = 0; r < _count; r++)
            {
                ref Visual x = ref _visuals[r];
                if (x.RetireGroup == group)
                {
                    _indexById.Remove(x.Id);
                    _glyphLive -= x.GlyphCount;
                    _rectLive -= x.RectCount;
                    _boxRectLive -= x.BoxRects;
                    FreeExtra(ref x);
                    FreeXform(ref x);
                    _freeTracks[_freeTrackCount++] = x.T;
                    RetiringVisualCount--;
                    continue;
                }
                if (w != r)
                {
                    _visuals[w] = x;
                    _indexById[x.Id] = w;
                }
                w++;
            }
            for (int r = w; r < _count; r++) _visuals[r] = default;
            _count = w;
            _clipsDirty = true;
            NeedsRedraw = true;
            i = -1; // indices moved: rescan for other settled groups
            if (_retiringGroups == 0) return;
        }
    }

    private void SetProperty(in CompositorCommand cmd, double time)
    {
        if (!_indexById.TryGetValue(cmd.VisualId, out int index)) return;
        ref Visual v = ref _visuals[index];
        if (cmd.Property >= VisualProperty.Glass)
        {
            SetGlassProperty(ref v, cmd);
            return;
        }
        if (cmd.Property >= VisualProperty.Transform)
        {
            SetTransformProperty(ref v, cmd, time);
            return;
        }
        if (cmd.Property >= VisualProperty.Shadow)
        {
            SetExtraProperty(ref v, cmd, time);
            return;
        }
        (int first, int n) = cmd.Property switch
        {
            VisualProperty.Bounds => (X, 4),
            VisualProperty.Fill => (R, 4),
            VisualProperty.CornerRadius => (Radius, 1),
            VisualProperty.Opacity => (Opacity, 1),
            VisualProperty.BorderWidth => (BorderW, 1),
            VisualProperty.BorderColor => (BR, 4),
            VisualProperty.TextColor => (TR, 4),
            VisualProperty.ScrollOffset => (SX, 2),
            _ => (0, 0),
        };

        bool animate = cmd.SpringDuration > 0;
        SpringSpec spec = animate ? new SpringSpec(cmd.SpringDuration, cmd.SpringBounce) : default;
        // A list that keeps to its end and is at it (a chat) stays there as it gets shorter or taller: the composer
        // under it growing a line moves the newest message up with the list's bottom edge, not behind the composer.
        bool keepEnd = cmd.Property == VisualProperty.Bounds && v.Scrollable && v.StickToEnd && !v.ScrollbarDragging
            && _tracks[v.T][SY].Target >= MaxScroll(ref v, 1) - 1;
        // Colours are animated premultiplied, so a fade to or from transparent changes only coverage. Straight
        // RGBA would pass through darker shades: transparent is (0, 0, 0, 0), so a hover fill fading in from
        // it is half as bright at half alpha, darker than what is behind it (a dark flash on every hover change).
        bool color = cmd.Property is VisualProperty.Fill or VisualProperty.BorderColor or VisualProperty.TextColor;
        for (int i = 0; i < n; i++)
        {
            ref SpringTrack track = ref _tracks[v.T][first + i];
            double target = color && i < 3 ? cmd.Value[i] * cmd.Value[3] : cmd.Value[i];
            if (animate)
            {
                track.AnimateTo(target, spec, time);
                if (track.IsActive) _activeTracks++; // corrected on next Tick
            }
            else
            {
                track.Snap(target);
            }
        }
        if (keepEnd)
        {
            // On the same spring as the height, so the content's bottom edge moves with the list's.
            ref SpringTrack end = ref _tracks[v.T][SY];
            double bottom = MaxScroll(ref v, 1);
            if (end.Target != bottom)
            {
                if (animate)
                {
                    end.AnimateTo(bottom, spec, time);
                    if (end.IsActive) _activeTracks++;
                }
                else end.Snap(bottom);
            }
        }
    }

    private void SetTransformProperty(ref Visual v, in CompositorCommand cmd, double time)
    {
        if (v.Xf == 0) v.Xf = AllocXform();
        ref Xform x = ref _xforms[v.Xf - 1];
        int first = XTx, n = 4;
        if (cmd.Property == VisualProperty.Rotation)
        {
            first = XRot;
            n = 1;
            x.OriginX = cmd.Value.Y;
            x.OriginY = cmd.Value.Z;
        }
        bool animate = cmd.SpringDuration > 0;
        SpringSpec spec = animate ? new SpringSpec(cmd.SpringDuration, cmd.SpringBounce) : default;
        for (int i = 0; i < n; i++)
        {
            ref SpringTrack track = ref x.Tracks[first + i];
            if (animate)
            {
                track.AnimateTo(cmd.Value[i], spec, time);
                if (track.IsActive) _activeTracks++;
            }
            else track.Snap(cmd.Value[i]);
        }
        _xformMoved = true;
    }

    private void SetGlassProperty(ref Visual v, in CompositorCommand cmd)
    {
        if (v.Extra == 0) v.Extra = AllocExtra();
        ref Extra e = ref _extras[v.Extra - 1];
        switch (cmd.Property)
        {
            case VisualProperty.Glass: e.GlassLook.Lens = cmd.Value; break;
            case VisualProperty.GlassLook:
                e.GlassLook.Look = new Vector4(cmd.Value.X, cmd.Value.Y, 0, 0);
                e.Glass = cmd.Value.Z > 0;
                break;
            case VisualProperty.GlassText: e.GlassLook.Text = cmd.Value; break;
            case VisualProperty.GlassRim: e.GlassLook.Rim = cmd.Value; break;
            case VisualProperty.BorderSides: e.BorderSides = cmd.Value; break;
            case VisualProperty.BorderLine: e.BorderLine = cmd.Value.X; break;
            case VisualProperty.Liquid:
                e.LiquidBlend = MathF.Max(0, cmd.Value.X);
                e.LiquidGroup = BitConverter.SingleToInt32Bits(cmd.Value.Y);
                break;
        }
    }

    private void SetExtraProperty(ref Visual v, in CompositorCommand cmd, double time)
    {
        if (v.Extra == 0) v.Extra = AllocExtra();
        ref Extra e = ref _extras[v.Extra - 1];
        (int first, int n) = cmd.Property switch
        {
            VisualProperty.Shadow => (ShX, 4),
            VisualProperty.ShadowColor => (ShR, 4),
            VisualProperty.GradientColor => (GR, 4),
            VisualProperty.BoundsTrail => (TrX0, 4),
            _ => (GAngle, 1),
        };
        if (cmd.Property == VisualProperty.Gradient)
        {
            e.Gradient = (GpuCs.UI.GradientKind)(int)cmd.Value.Y;
            e.StripeWidth = cmd.Value.Z;
        }
        Vector4 value = cmd.Value;
        if (cmd.Property == VisualProperty.BoundsTrail)
        {
            if (!e.Trail)
            {
                // First use: the trail starts where the visual is. From zero, a segmented control's pill first moved
                // (after a morph placed it without a trail) by stretching out from the corner of its parent.
                ref Channels b = ref _tracks[v.T];
                double x = b[X].Value(time), y = b[Y].Value(time);
                e.Tracks[TrX0].Snap(x);
                e.Tracks[TrX0 + 1].Snap(y);
                e.Tracks[TrX0 + 2].Snap(x + b[W].Value(time));
                e.Tracks[TrX0 + 3].Snap(y + b[H].Value(time));
            }
            e.Trail = true;
            value = new Vector4(value.X, value.Y, value.X + value.Z, value.Y + value.W);
        }
        bool animate = cmd.SpringDuration > 0;
        SpringSpec spec = animate ? new SpringSpec(cmd.SpringDuration, cmd.SpringBounce) : default;
        bool color = cmd.Property is VisualProperty.ShadowColor or VisualProperty.GradientColor;
        for (int i = 0; i < n; i++)
        {
            ref SpringTrack track = ref e.Tracks[first + i];
            double target = color && i < 3 ? value[i] * value[3] : value[i];
            if (animate)
            {
                track.AnimateTo(target, spec, time);
                if (track.IsActive) _activeTracks++;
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
            ref Visual v = ref _visuals[i];
            if (!v.Live && !v.Overscrolled) continue;
            if (v.Overscrolled)
            {
                if (time - v.LastScrollInput >= OverscrollRelease)
                {
                    v.Overscrolled = false;
                    ClampScroll(ref v, time, BounceBackSpring);
                    v.Live = true;
                }
                else active++; // keep frames coming until the release check fires
            }
            ref Channels tracks = ref _tracks[v.T];
            bool any = false;
            for (int c = 0; c < ChannelCount; c++)
            {
                ref SpringTrack t = ref tracks[c];
                if (t.IsActive && t.Update(time)) { active++; any = true; }
            }
            if (v.Extra != 0)
            {
                ref ExtraChannels extra = ref _extras[v.Extra - 1].Tracks;
                for (int c = 0; c < ExtraChannelCount; c++)
                {
                    ref SpringTrack t = ref extra[c];
                    if (t.IsActive && t.Update(time)) { active++; any = true; }
                }
            }
            if (v.Xf != 0)
            {
                ref XformChannels xf = ref _xforms[v.Xf - 1].Tracks;
                for (int c = 0; c < XformChannelCount; c++)
                {
                    ref SpringTrack t = ref xf[c];
                    if (t.IsActive && t.Update(time)) { active++; any = true; }
                }
            }
            if (!any && !v.Overscrolled)
            {
                v.Live = false;
                v.Resample = true;
            }
        }
        active += TickWindowColors(time);
        if (_frameFading)
        {
            FrameActiveAt(time, out bool done);
            if (done) _frameFading = false;
            else active++;
            NeedsRedraw = true;
        }
        _activeTracks = active;
        _lastSampleTime = time;
        if (_retiringGroups > 0) SweepRetired();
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
        if (!_orderDirty) return;
        _orderDirty = false;
        _clipsDirty = true;
        int n = _count, first = 1;
        while (first < n && _visuals[first - 1].Order <= _visuals[first].Order) first++;
        if (first >= n) return;
        if (_orderKeys.Length < n)
        {
            _orderKeys = new long[_visuals.Length];
            _orderSpare = new long[_visuals.Length];
            CapacityGrowths++;
        }
        for (int i = 0; i < n; i++) _orderKeys[i] = ((long)_visuals[i].Order << 32) | (uint)i;
        MergeRuns(ref _orderKeys, ref _orderSpare, n);
        long[] keys = _orderKeys;
        int start = 0;
        while ((int)(uint)keys[start] == start) start++; // stops: the visuals were not in order
        for (int p = start; p < n; p++)
        {
            if ((int)(uint)keys[p] == p) continue; // in place, or placed by an earlier cycle
            Visual held = _visuals[p];
            int at = p;
            while (true)
            {
                int from = (int)(uint)keys[at];
                keys[at] = (keys[at] & ~0xFFFFFFFFL) | (uint)at;
                if (from == p)
                {
                    _visuals[at] = held;
                    break;
                }
                _visuals[at] = _visuals[from];
                at = from;
            }
        }
        for (int i = start; i < n; i++) _indexById[_visuals[i].Id] = i;
    }

    /// <summary>
    /// Sorts <paramref name="keys"/>[0, n) by merging the ascending runs already in it, pairwise, until one is left
    /// (the result may end up in what was the spare: the two are swapped). Near linear for the few runs a frame
    /// makes; no allocation (Array.Sort allocated a little under NativeAOT).
    /// </summary>
    private static void MergeRuns(ref long[] keys, ref long[] spare, int n)
    {
        while (true)
        {
            int runs = 0;
            for (int at = 0; at < n;)
            {
                int mid = at + 1;
                while (mid < n && keys[mid - 1] <= keys[mid]) mid++;
                int end = mid;
                if (end < n)
                {
                    end++;
                    while (end < n && keys[end - 1] <= keys[end]) end++;
                }
                int a = at, b = mid, w = at;
                while (a < mid && b < end) spare[w++] = keys[a] <= keys[b] ? keys[a++] : keys[b++];
                while (a < mid) spare[w++] = keys[a++];
                while (b < end) spare[w++] = keys[b++];
                runs++;
                at = end;
            }
            (keys, spare) = (spare, keys);
            if (runs <= 1) return;
        }
    }

    // Text --------------------------------------------------------------------------------------

    private void BeginText(ref Visual v, int count, int font, float size, double time)
    {
        _glyphLive -= v.GlyphCount;
        v.GlyphCount = v.GlyphFill = 0;
        v.Font = font;
        if (v.FontSize != size && v.FontSize > 0)
        {
            // A second change soon after the first means the size is animating: every frame would
            // otherwise rasterize a new set of glyphs and churn the atlas. Draw from size buckets until
            // it has been still for FontSizeSettle, then once more sharp (a timed redraw).
            if (v.HasSizeChange && time - v.SizeChangedAt < FontSizeSettle)
            {
                v.SizeBucketUntil = time + FontSizeSettle;
                if (!_sizeSettlePending || v.SizeBucketUntil > _sizeSettleAt) _sizeSettleAt = v.SizeBucketUntil;
                _sizeSettlePending = true;
            }
            v.SizeChangedAt = time;
            v.HasSizeChange = true;
        }
        v.FontSize = size;
        if (count <= 0) return;
        if (_glyphTop + count > _glyphs.Length) CompactGlyphs(count);
        v.GlyphStart = _glyphTop;
        v.GlyphCount = count;
        _glyphTop += count;
        _glyphLive += count;
    }

    private void BeginRects(ref Visual v, int count)
    {
        _rectLive -= v.RectCount;
        _boxRectLive -= v.BoxRects;
        v.RectCount = v.RectFill = v.BoxRects = 0;
        if (count <= 0) return;
        if (_rectTop + count > _rects.Length) CompactRects(count);
        v.RectStart = _rectTop;
        v.RectCount = count;
        _rectTop += count;
        _rectLive += count;
    }

    // Not Compact(): the caller holds a ref into _visuals, which closing holes would move. Dead visuals hold no rects.
    private void CompactRects(int needed)
    {
        if (_rectLive + needed > _rects.Length / 2)
        {
            int size = _rects.Length;
            while (_rectLive + needed > size / 2) size *= 2;
            _rectsSpare = new TextRect[size];
            CapacityGrowths++;
        }
        int top = 0;
        for (int i = 0; i < _count; i++)
        {
            ref Visual v = ref _visuals[i];
            if (v.RectCount == 0) continue;
            Array.Copy(_rects, v.RectStart, _rectsSpare, top, v.RectCount);
            v.RectStart = top;
            top += v.RectCount;
        }
        (_rects, _rectsSpare) = (_rectsSpare, _rects);
        if (_rectsSpare.Length != _rects.Length)
        {
            _rectsSpare = new TextRect[_rects.Length];
            CapacityGrowths++;
        }
        _rectTop = top;
    }

    /// <summary>Copies live runs into the spare buffer (no allocation unless the live set itself outgrew it).</summary>
    // Not Compact(): the caller holds a ref into _visuals, which closing holes would move (the run went to another
    // visual's slot, and the live count drifted up until the buffer doubled). Dead visuals hold no glyphs.
    private void CompactGlyphs(int needed)
    {
        if (_glyphLive + needed > _glyphs.Length / 2)
        {
            int size = _glyphs.Length;
            while (_glyphLive + needed > size / 2) size *= 2;
            _glyphsSpare = new GlyphRef[size];
            CapacityGrowths++;
        }
        int top = 0;
        for (int i = 0; i < _count; i++)
        {
            ref Visual v = ref _visuals[i];
            if (v.GlyphCount == 0) continue;
            Array.Copy(_glyphs, v.GlyphStart, _glyphsSpare, top, v.GlyphCount);
            v.GlyphStart = top;
            top += v.GlyphCount;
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

    private double MaxScroll(ref Visual v, int axis) =>
        Math.Max(0, (axis == 0 ? v.ScrollExtent.X : v.ScrollExtent.Y) - _tracks[v.T][axis == 0 ? W : H].Target);

    /// <summary>
    /// Scroll chaining: the container under the pointer takes as much of the delta as it can without
    /// overscrolling, then the remainder moves to the next scrolling ancestor, and so on. Whatever is left
    /// at the ends of every container rubber-bands the innermost one. A container that is mid-bounce
    /// keeps the gesture.
    /// </summary>
    private void ScrollChain(int index, float dx, float dy, double time)
    {
        if (!_visuals[index].Scrollable) return;
        double rx = dx, ry = dy;
        for (int i = index; i >= 0 && (rx != 0 || ry != 0); i = ScrollParent(i))
        {
            ref Visual v = ref _visuals[i];
            if (v.Overscrolled) break;
            bool moved = Consume(ref v, 0, ref rx, time);
            moved |= Consume(ref v, 1, ref ry, time);
            if (moved)
            {
                v.Live = true;
                v.LastScrollInput = time;
            }
        }
        if (rx != 0 || ry != 0) ScrollBy(ref _visuals[index], (float)rx, (float)ry, time);
    }

    private void ScrollWithin(int index, float dx, float dy, double time)
    {
        ref Visual v = ref _visuals[index];
        if (!v.Scrollable || v.Overscrolled)
        {
            return;
        }

        double rx = dx;
        double ry = dy;
        bool moved = Consume(ref v, 0, ref rx, time);
        moved |= Consume(ref v, 1, ref ry, time);
        if (moved)
        {
            v.Live = true;
            v.LastScrollInput = time;
        }
    }

    /// <summary>How fast a <see cref="LoopKind.Sweep"/> crosses the window, in px a second: the same over a wide
    /// window as a narrow one, so it passes over what it lights at one pace.</summary>
    public const float SweepSpeed = 900;

    /// <summary>Nearest scrollable ancestor (through the clip chain), or -1.</summary>
    private int ScrollParent(int index)
    {
        int id = _visuals[index].ClipId;
        while (id != 0 && _indexById.TryGetValue(id, out int p))
        {
            if (_visuals[p].Scrollable) return p;
            id = _visuals[p].ClipId;
        }
        return -1;
    }

    /// <summary>Moves one axis within [0, max]; subtracts what was used from <paramref name="delta"/>.</summary>
    private bool Consume(ref Visual v, int axis, ref double delta, double time)
    {
        if (delta == 0) return false;
        ref SpringTrack track = ref _tracks[v.T][SX + axis];
        double max = MaxScroll(ref v, axis), t = track.Target;
        if (t < 0 || t > max) return false;
        double next = Math.Clamp(t + delta, 0, max);
        if (next == t) return false;
        track.AnimateTo(next, ScrollSpring, time);
        if (track.IsActive) _activeTracks++;
        delta -= next - t;
        if (Math.Abs(delta) < 1e-3) delta = 0;
        return true;
    }

    private void ScrollBy(ref Visual v, float dx, float dy, double time)
    {
        if (!v.Scrollable) return;
        bool any = false;
        for (int axis = 0; axis < 2; axis++)
        {
            double d = axis == 0 ? dx : dy;
            if (d == 0) continue;
            ref SpringTrack track = ref _tracks[v.T][SX + axis];
            double max = MaxScroll(ref v, axis);
            if (max <= 0 && track.Target == 0) continue; // nothing to scroll on this axis
            double t = track.Target, next = t + d;
            // Only the part of the movement beyond an edge is resisted.
            if (next > max) { double from = Math.Max(t, max); next = from + (next - from) * OverscrollResistance; }
            else if (next < 0) { double from = Math.Min(t, 0); next = from + (next - from) * OverscrollResistance; }
            next = Math.Clamp(next, -MaxOverscroll, max + MaxOverscroll);
            track.AnimateTo(next, ScrollSpring, time);
            if (track.IsActive) _activeTracks++;
            if (next < 0 || next > max) v.Overscrolled = true;
            any = true;
        }
        if (any) v.LastScrollInput = time;
    }

    private void Reveal(ref Visual v, Vector4 r, double time)
    {
        if (!v.Scrollable) return;
        for (int axis = 0; axis < 2; axis++)
        {
            ref SpringTrack track = ref _tracks[v.T][SX + axis];
            double view = _tracks[v.T][axis == 0 ? W : H].Target;
            double start = axis == 0 ? r.X : r.Y, end = start + (axis == 0 ? r.Z : r.W);
            double t = track.Target;
            if (start < t) t = start;
            else if (end > t + view) t = Math.Min(end - view, start); // taller than the view: its start, not flipping between ends
            t = Math.Clamp(t, 0, MaxScroll(ref v, axis));
            if (t == track.Target) continue;
            track.AnimateTo(t, ScrollSpring, time);
            if (track.IsActive) _activeTracks++;
        }
    }

    private void ScrollTo(ref Visual v, Vector4 value, double time)
    {
        if (!v.Scrollable) return;
        var mode = (ScrollToMode)(int)value.Z;
        v.ScrollbarDragging = value.W != 0;
        for (int axis = 0; axis < 2; axis++)
        {
            double d = axis == 0 ? value.X : value.Y;
            if (double.IsNaN(d)) continue;
            ref SpringTrack track = ref _tracks[v.T][SX + axis];
            double max = MaxScroll(ref v, axis);
            double target = Math.Clamp(mode == ScrollToMode.AnimateBy ? Math.Clamp(track.Target, 0, max) + d : d, 0, max);
            v.Overscrolled = false;
            if (mode == ScrollToMode.Snap)
            {
                track.Snap(target);
                continue;
            }
            if (target == track.Target) continue;
            track.AnimateTo(target, ScrollSpring, time);
            if (track.IsActive) _activeTracks++;
        }
    }

    private void ClampScroll(ref Visual v, double time, in SpringSpec spring)
    {
        for (int axis = 0; axis < 2; axis++)
        {
            ref SpringTrack track = ref _tracks[v.T][SX + axis];
            double clamped = Math.Clamp(track.Target, 0, MaxScroll(ref v, axis));
            if (clamped == track.Target) continue;
            track.AnimateTo(clamped, spring, time);
            if (track.IsActive) _activeTracks++;
        }
    }

    private void SnapScrollIntoRange(ref Visual v)
    {
        for (int axis = 0; axis < 2; axis++)
        {
            ref SpringTrack track = ref _tracks[v.T][SX + axis];
            double clamped = Math.Clamp(track.Target, 0, MaxScroll(ref v, axis));
            if (clamped != track.Target) track.Snap(clamped);
        }
    }

    /// <summary>Scroll offset (presented) of a scroll container.</summary>
    public Vector2 GetScrollOffset(int id, double time)
    {
        if (!_indexById.TryGetValue(id, out int i)) return default;
        ref Channels t = ref _tracks[_visuals[i].T];
        return new Vector2((float)t[SX].Value(time), (float)t[SY].Value(time));
    }

    // Placement (clip + scroll context) ---------------------------------------------------------

    private void ResolveClips()
    {
        Compact();
        if (!_clipsDirty) return;
        _clipsDirty = false;
        for (int i = 0; i < _count; i++)
        {
            ref Visual v = ref _visuals[i];
            // An ancestor must paint first (pre-order); anything else is treated as unclipped.
            v.ClipIndex = v.ClipId != 0 && _indexById.TryGetValue(v.ClipId, out int c) && c < i ? c : -1;
            v.ScrollXIndex = v.ScrollXId != 0 && _indexById.TryGetValue(v.ScrollXId, out int x) ? x : -1;
        }
    }

    /// <summary>How much a stretching indicator thins: its height goes as its stretch to the minus this.</summary>
    public const float TrailThinning = 0.3f;

    // Drawn over the bounds and the trailing bounds: the leading edge from one, the trailing edge from the other.
    private static Vector4 WithTrail(Vector4 b, ref ExtraChannels t, double time)
    {
        float x0 = MathF.Min(b.X, (float)t[TrX0].Value(time)), y0 = MathF.Min(b.Y, (float)t[TrX0 + 1].Value(time));
        float x1 = MathF.Max(b.X + b.Z, (float)t[TrX0 + 2].Value(time)), y1 = MathF.Max(b.Y + b.W, (float)t[TrX0 + 3].Value(time));
        // Like a drop it keeps its volume: stretched along its way it thins across it, about its middle.
        float w = x1 - x0, h = y1 - y0;
        float stretch = w / MathF.Max(1, b.Z);
        if (stretch > 1)
        {
            float thin = h * (1 - MathF.Pow(stretch, -TrailThinning));
            y0 += thin / 2;
            h -= thin;
        }
        return new Vector4(x0, y0, w, h);
    }

    private double SnapScroll(double offset) => Math.Floor(offset * Scale + 0.5) / Scale;

    /// <summary>
    /// A scroll offset as drawn: whole device pixels at rest, exact while it moves, with <paramref name="carry"/> how far
    /// that puts what it scrolls from where the offset will rest (logical px; 0 at rest).
    /// </summary>
    private double PresentedScroll(ref SpringTrack track, double time, out float carry)
    {
        double value = track.Value(time);
        if (!track.IsActive) { carry = 0; return SnapScroll(value); }
        carry = (float)(SnapScroll(track.Target) - value);
        return value;
    }

    private void ComputeFrame(double time)
    {
        EnsureOrder();
        ResolveClips();
        if (_frameTime == time && !NeedsRedraw) return;
        if (_frame.Length < _count)
        {
            _frame = new Frame[_visuals.Length];
            CapacityGrowths++;
        }
        _worldCount = 1;
        // Round a window drawing its own shadow, nothing of the app's reaches the margin: a glow or a popup past the
        // window's edge is cut there, as the system's frame would cut it.
        RectF root = WindowClip;
        Vector4 rootRadii = WindowRadii;
        _worlds[0] = new World { M = Matrix3x2.Identity, Inverse = Matrix3x2.Identity, ScreenClip = root, Settled = true };
        bool scrollMoved = false;
        for (int i = 0; i < _count; i++)
        {
            ref Visual v = ref _visuals[i];
            if (v.Live || v.Resample)
            {
                ref Channels t = ref _tracks[v.T];
                v.Base = new Vector4((float)t[X].Value(time), (float)t[Y].Value(time), (float)t[W].Value(time), (float)t[H].Value(time));
                if (v.Extra != 0 && _extras[v.Extra - 1].Trail) v.Base = WithTrail(v.Base, ref _extras[v.Extra - 1].Tracks, time);
                v.BaseOpacity = Math.Clamp((float)t[Opacity].Value(time), 0, 1);
                if (v.Scrollable)
                {
                    // At rest, whole device pixels, where text snaps. Moving, exact: snapped every frame the whole page
                    // stepped a pixel at a time in a slow spring (the bounce back from overscroll), so its content is
                    // drawn where it is and its text carried there from where it will rest (Frame.Carry).
                    double sx = PresentedScroll(ref t[SX], time, out float cx), sy = PresentedScroll(ref t[SY], time, out float cy);
                    if (sx != v.BaseScrollX || sy != v.BaseScrollY) scrollMoved = true;
                    v.BaseScrollX = sx;
                    v.BaseScrollY = sy;
                    v.BaseScroll = new Vector2((float)sx, (float)sy);
                    v.ScrollCarry = new Vector2(cx, cy);
                }
                v.Resample = false;
            }
            double ox = 0, oy = 0;
            RectF clip = root;
            Vector4 clipRadii = rootRadii;
            float alpha = 1, hitAlpha = 1;
            int world = 0;
            Vector2 carry = default;
            if (v.ClipIndex >= 0)
            {
                ref Frame parent = ref _frame[v.ClipIndex];
                carry = parent.ChildCarry;
                ox = parent.ChildOffsetX;
                oy = parent.ChildOffsetY;
                clip = v.Unclipped ? root : parent.ChildClip;
                clipRadii = v.Unclipped ? rootRadii : parent.ChildClipRadii;
                alpha = parent.ChildAlpha;
                hitAlpha = parent.HitAlpha;
                world = parent.ChildWorld;
            }
            ref Frame f = ref _frame[i];
            f.Opacity = v.BaseOpacity * alpha;
            // Opacity applies to the subtree (as CSS opacity does): every link in the chain passes its own on.
            f.ChildAlpha = f.Opacity;
            f.HitAlpha = hitAlpha * (float)Math.Clamp(_tracks[v.T][Opacity].Target, 0, 1);
            f.Rect = new RectF((float)(v.Base.X + ox), (float)(v.Base.Y + oy), v.Base.Z, v.Base.W);
            bool singular = false;
            if (v.Xf != 0)
            {
                int outer = world;
                world = PushWorld(ref v, f.Rect, world, ref clip, time, out singular);
                // The clip moved into the transform's space. Moved only, its rounded corners are where they were;
                // scaled or turned, it is square.
                Matrix3x2 m = _worlds[world].M;
                bool moved = m.M11 == 1 && m.M22 == 1 && m.M12 == 0 && m.M21 == 0;
                if (world != outer && !moved)
                {
                    clipRadii = default;
                }
            }
            f.World = world;
            f.Clip = clip;
            f.ClipRadii = clipRadii;
            f.Visible = !singular && f.Rect.Intersects(clip)
                && (world == 0 || Bounds(_worlds[world].M, f.Rect).Intersects(_worlds[world].ScreenClip));
            f.ChildWorld = world;
            f.Carry = carry;
            f.ChildCarry = v.Scrollable ? carry + v.ScrollCarry : carry;
            f.ChildOffsetX = ox - v.BaseScrollX;
            if (v.ScrollXIndex >= 0 && _visuals[v.ScrollXIndex].Scrollable)
            {
                // Sampled here, not taken from the scroller's frame: it may come later in paint order, and a header
                // a frame behind its table's columns would shear at every step of a scroll.
                ref Visual source = ref _visuals[v.ScrollXIndex];
                f.ChildOffsetX -= PresentedScroll(ref _tracks[source.T][SX], time, out float sourceCarry);
                f.ChildCarry.X += sourceCarry;
            }
            f.ChildOffsetY = oy - v.BaseScrollY;
            f.ChildClip = singular ? default : v.PassThrough ? clip : clip.Intersect(f.Rect);
            f.ChildClipRadii = clipRadii;
            if (!singular && !v.PassThrough)
            {
                ref SpringTrack radius = ref _tracks[v.T][Radius];
                float r = radius.IsActive ? (float)radius.Value(time) : (float)radius.Target;
                if (r > 0 || clipRadii != default) f.ChildClipRadii = ClipCorners(clip, clipRadii, f.Rect, r, f.ChildClip);
            }
        }
        _frameTime = time;
        bool xformMoving = false;
        for (int w = 1; w < _worldCount; w++) xformMoving |= !_worlds[w].Settled;
        if (scrollMoved || xformMoving || _xformMoved || _xformMovedLastFrame) ScrollVersion++;
        _xformMovedLastFrame = xformMoving;
        _xformMoved = false;
    }

    /// <summary>
    /// The rounding of <paramref name="cut"/>'s corners, <paramref name="outer"/> (rounded by <paramref name="outerRadii"/>)
    /// cut by a box <paramref name="rect"/> rounded by <paramref name="radius"/>: each corner takes the rounding of the
    /// rect it comes from, and is square where the two rects cross.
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

        static float Corner(float x, float y, float rx, float ry, float r, float ox, float oy, float or)
        {
            const float Eps = 0.01f;
            bool own = MathF.Abs(x - rx) < Eps && MathF.Abs(y - ry) < Eps;
            bool outers = MathF.Abs(x - ox) < Eps && MathF.Abs(y - oy) < Eps;
            return own && outers ? MathF.Max(r, or) : own ? r : outers ? or : 0;
        }
    }

    /// <summary>
    /// The visual's own transform, if it isn't the identity: a new world composed onto <paramref name="parent"/>, with the
    /// clip carried into its space (exact unless an outer transform rotates: then the clip's bounding box). Returns the
    /// world the visual and what is under it are drawn in. A transform that collapses the visual (scale 0) is <paramref name="singular"/>.
    /// </summary>
    private int PushWorld(ref Visual v, RectF rect, int parent, ref RectF clip, double time, out bool singular)
    {
        singular = false;
        ref Xform x = ref _xforms[v.Xf - 1];
        ref XformChannels t = ref x.Tracks;
        float tx = (float)t[XTx].Value(time), ty = (float)t[XTy].Value(time);
        float sx = (float)t[XSx].Value(time), sy = (float)t[XSy].Value(time);
        float deg = (float)t[XRot].Value(time);
        bool active = t[XTx].IsActive || t[XTy].IsActive || t[XSx].IsActive || t[XSy].IsActive || t[XRot].IsActive;
        if (x.Loop != LoopKind.None && x.LoopPeriod > 0)
        {
            // Looping motion counts as settled: it doesn't move what is hit (decorations), so it doesn't wake the app.
            double cycles = time / x.LoopPeriod;
            float u = (float)(cycles - Math.Floor(cycles));
            if (x.Loop == LoopKind.Spin) deg += SpinAngle(x, time);
            else if (x.Loop == LoopKind.Bounce)
            {
                // Up and back down in the first 40% of the period, then at rest; LoopFrom delays it.
                float b = u - x.LoopFrom;
                b -= MathF.Floor(b);
                if (b < 0.4f) ty -= x.LoopSpan * rect.Height * MathF.Sin(b / 0.4f * MathF.PI);
            }
            else if (x.Loop == LoopKind.Sweep)
            {
                // From wholly off the window's left to wholly off its right at SweepSpeed, then LoopPeriod's rest;
                // where it is depends on the window and the clock, not on the visual's place.
                float across = ViewportPixelWidth / Scale + rect.Width;
                double cycle = across / SweepSpeed + x.LoopPeriod;
                double at = time - Math.Floor(time / cycle) * cycle;
                float travelled = (float)Math.Min(at * SweepSpeed, across);
                tx += -rect.Width + travelled - rect.X;
            }
            else
            {
                u = u < 0.5f ? 4 * u * u * u : 1 - 4 * (1 - u) * (1 - u) * (1 - u); // ease in and out
                tx += (x.LoopFrom + x.LoopSpan * u) * rect.Width;
            }
        }
        if (tx == 0 && ty == 0 && sx == 1 && sy == 1 && deg == 0) return parent;
        float cx = rect.X + rect.Width * x.OriginX, cy = rect.Y + rect.Height * x.OriginY;
        // Whole multiples of 90° are exact, so a quarter turn keeps edges on pixels.
        float rad = deg * (MathF.PI / 180);
        float cos = MathF.Cos(rad), sin = MathF.Sin(rad);
        if (deg % 90 == 0)
        {
            int q = ((int)(deg / 90) % 4 + 4) % 4;
            (cos, sin) = q switch { 0 => (1f, 0f), 1 => (0f, 1f), 2 => (-1f, 0f), _ => (0f, -1f) };
        }
        // Row vectors (System.Numerics): scale, then rotate (clockwise on screen, y down), about the origin, then translate.
        var local = new Matrix3x2(sx * cos, sx * sin, -sy * sin, sy * cos, 0, 0);
        local.Translation = new Vector2(cx + tx, cy + ty) - Vector2.Transform(new Vector2(cx, cy), local);
        if (!Matrix3x2.Invert(local, out Matrix3x2 localInverse))
        {
            singular = true;
            return parent;
        }
        ref World p = ref _worlds[parent];
        if (_worldCount == _worlds.Length)
        {
            Array.Resize(ref _worlds, _worldCount * 2);
            CapacityGrowths++;
        }
        ref World w = ref _worlds[_worldCount];
        w.M = local * p.M;
        Matrix3x2.Invert(w.M, out w.Inverse);
        w.Settled = !active && p.Settled;
        bool moves = sx == 1 && sy == 1 && cos == 1 && sin == 0;
        if (parent == 0)
        {
            // Everything outside the outermost transform clips in the window, exactly. One that only moves keeps its
            // clip too, carried into its space, where it is still exact and its rounded corners can apply.
            w.ScreenClip = clip;
            clip = moves && clip.Width < RectF.Infinite.Width ? Bounds(localInverse, clip) : RectF.Infinite;
        }
        else
        {
            w.ScreenClip = p.ScreenClip;
            if (clip.Width < RectF.Infinite.Width) clip = Bounds(localInverse, clip);
        }
        return _worldCount++;
    }

    /// <summary>Bounding box of <paramref name="r"/> transformed by <paramref name="m"/>.</summary>
    private static RectF Bounds(in Matrix3x2 m, RectF r)
    {
        Vector2 a = Vector2.Transform(new Vector2(r.X, r.Y), m), b = Vector2.Transform(new Vector2(r.Right, r.Y), m);
        Vector2 c = Vector2.Transform(new Vector2(r.X, r.Bottom), m), d = Vector2.Transform(new Vector2(r.Right, r.Bottom), m);
        Vector2 min = Vector2.Min(Vector2.Min(a, b), Vector2.Min(c, d)), max = Vector2.Max(Vector2.Max(a, b), Vector2.Max(c, d));
        return new RectF(min.X, min.Y, max.X - min.X, max.Y - min.Y);
    }

    /// <summary>Presented rect (after ancestors' scroll offsets) and the clip applied to it.</summary>
    public bool TryGetPresented(int id, double time, out RectF rect, out RectF clip)
    {
        ComputeFrame(time);
        if (!_indexById.TryGetValue(id, out int i)) { rect = clip = default; return false; }
        rect = _frame[i].Rect;
        clip = _frame[i].Clip;
        return true;
    }

    /// <summary>
    /// Where a visual is drawn on screen, after its own and its ancestors' transforms (the bounding box, if one
    /// rotates), and the opacity it is drawn at (its own times its ancestors').
    /// </summary>
    public bool TryGetOnScreen(int id, double time, out RectF rect, out float opacity)
    {
        ComputeFrame(time);
        if (!_indexById.TryGetValue(id, out int i)) { rect = default; opacity = 0; return false; }
        ref Frame f = ref _frame[i];
        rect = f.World == 0 ? f.Rect : Bounds(_worlds[f.World].M, f.Rect);
        opacity = f.Opacity;
        return true;
    }

    /// <summary>Diagnostics only (allocates): lists still-moving channels as "id.channel=value→target".</summary>
    public string DescribeActive(double time)
    {
        Compact();
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < _count; i++)
            for (int c = 0; c < ChannelCount; c++)
            {
                ref SpringTrack t = ref _tracks[_visuals[i].T][c];
                if (!t.IsActive) continue;
                t.Sample(time, out double x, out double v);
                sb.Append($"{_visuals[i].Id}.{c}={x:G6}→{t.Target:G6} (v {v:G3}, rest {t.RestDelta}) ");
            }
        return sb.ToString();
    }

    /// <summary>Samples every visual at <paramref name="time"/> into <paramref name="scene"/>.</summary>
    public void BuildScene(global::GpuCs.Scene.Scene scene, double time)
    {
        SampleWindowColors(time);
        ComputeFrame(time);
        int resets = _glyphCache?.Resets ?? 0, imageResets = _imageCache.Resets;
        BuildSceneOnce(scene, time);
        // An atlas was full and got cleared mid-frame: earlier glyphs or images point at stale texels. Redo once.
        if ((_glyphCache != null && _glyphCache.Resets != resets) || _imageCache.Resets != imageResets) BuildSceneOnce(scene, time);
        NeedsRedraw = false;
    }

    private void BuildSceneOnce(global::GpuCs.Scene.Scene scene, double time)
    {
        scene.Clear();
        for (int w = 1; w < _worldCount; w++) scene.AddTransform(TransformPrimitive.From(_worlds[w].M, _worlds[w].ScreenClip));
        int glyphs = 0, culled = 0, images = 0;
        float scale = Scale;
        if (Inset > 0) EmitWindowFrame(scene, scale, time);
        _loopsDrawn = false;
        LastLiquidGroups = 0;
        LastLayers = 0;
        _groupDepth = 0;
        _barDepth = 0;
        for (int i = 0; i < _count; i++)
        {
            ref Frame f = ref _frame[i];
            ref Visual v = ref _visuals[i];
            CloseBefore(scene, i);
            // An element with an opacity of its own is drawn with what is under it as one group, faded once (CSS's
            // opacity): its fill doesn't show through its text, nor one child through another.
            if (v.BaseOpacity < 1 && f.Opacity > 0) BeginGroup(scene, i);
            // A loop keeps frames coming while it shows. A sweep's light rests outside its block between crossings,
            // not drawn, and comes back: it keeps them coming while what clips it shows. Any other loop moves where
            // it is, so one culled is out of sight (scrolled off) and asks for none.
            bool looping = v.Xf != 0 && _xforms[v.Xf - 1].Loop != LoopKind.None && !_xforms[v.Xf - 1].SpinHeld;
            bool sweeping = looping && _xforms[v.Xf - 1].Loop == LoopKind.Sweep;
            if (sweeping && !f.Visible && v.ClipIndex >= 0 && _frame[v.ClipIndex].Visible && f.Opacity > 0)
            {
                _loopsDrawn = true;
            }

            if (!f.Visible) { culled++; continue; }
            float opacity = f.Opacity / GroupAlpha;
            if (opacity <= 0) continue;
            if (v.ScrollbarSize > 0 && v.Scrollable) PushBar(i);
            if (looping) _loopsDrawn = true;
            scene.CurrentTransform = f.World;
            scene.CurrentClipRadii = f.ClipRadii;
            ref Channels t = ref _tracks[v.T];
            float w = MathF.Max(0, f.Rect.Width), h = MathF.Max(0, f.Rect.Height);

            ref Extra extra = ref v.Extra != 0 ? ref _extras[v.Extra - 1] : ref _noExtra;
            if (v.BoxRects > 0)
            {
                // A span: its fill and border are drawn in its pieces of each line, not over the paragraph.
                EmitRects(scene, ref v, ref f, opacity, CommandKind.BoxRect, time);
                if (v.RectFill > v.BoxRects) EmitRects(scene, ref v, ref f, opacity, CommandKind.MatchRect, time);
                if (v.RectFill > v.BoxRects) EmitRects(scene, ref v, ref f, opacity, CommandKind.SelectRect, time);
                if (v.GlyphFill > 0 && _glyphCache != null) glyphs += EmitGlyphs(scene, ref v, ref f, opacity, scale, time);
                if (v.RectFill > v.BoxRects) EmitRects(scene, ref v, ref f, opacity, CommandKind.LineRect, time);
                if (v.RectFill > v.BoxRects) EmitRects(scene, ref v, ref f, opacity, CommandKind.SpellRect, time);
                continue;
            }
            // A liquid group draws its members' boxes as one shape; members then draw only their contents.
            bool boxless = false;
            if (extra.LiquidBlend > 0) { EmitLiquid(scene, i, ref extra, ref f, time); boxless = true; }
            else if (f.InLiquid) { f.InLiquid = false; boxless = true; }
            if (v.Extra != 0 && !boxless) EmitShadow(scene, ref extra, ref t, ref f, w, h, opacity, time);

            // Invisible containers (no fill, no border) exist for layout and hit testing only.
            // Glass under an opaque tint shows nothing through: drawn as a plain fill, it costs no backdrop.
            bool glass = !boxless && extra.Glass && w > 0 && h > 0 && t[A].Value(time) < 0.999;
            if (glass)
            {
                ref QuadPrimitive q = ref scene.AddQuad();
                q.Bounds = new Vector4(f.Rect.X, f.Rect.Y, w, h);
                float radius = Math.Clamp((float)t[Radius].Value(time), 0, MathF.Min(w, h) * 0.5f);
                q.CornerRadii = new Vector4(radius);
                q.Background = Straight(ref t, R, time);
                q.BorderColor = Straight(ref t, BR, time);
                q.BorderWidth = MathF.Max(0, (float)t[BorderW].Value(time));
                q.Opacity = opacity;
                q.Clip = ToVector(f.Clip);
                q.Kind = QuadPrimitive.KindGlass;
                q.Glass = scene.AddGlass(extra.GlassLook);
            }
            bool gradient = !boxless && !glass && extra.Gradient != GpuCs.UI.GradientKind.None && w > 0 && h > 0
                && (t[A].Value(time) > 0 || extra.Tracks[GR + 3].Value(time) > 0);
            if (gradient)
            {
                ref QuadPrimitive q = ref scene.AddQuad();
                q.Bounds = new Vector4(f.Rect.X, f.Rect.Y, w, h);
                float radius = Math.Clamp((float)t[Radius].Value(time), 0, MathF.Min(w, h) * 0.5f);
                q.CornerRadii = new Vector4(radius);
                q.Background = Straight(ref t, R, time);
                q.BorderColor = Straight(ref extra.Tracks, GR, time);
                q.BorderWidth = (float)extra.Tracks[GAngle].Value(time);
                q.GlyphScale = extra.Gradient switch
                {
                    GpuCs.UI.GradientKind.Radial => 1,
                    GpuCs.UI.GradientKind.RadialToEdges => 2,
                    // Stripes: 3 and up, the band's width in logical px above 2.
                    GpuCs.UI.GradientKind.Stripes => 2 + MathF.Max(extra.StripeWidth, 0.25f),
                    _ => 0,
                };
                q.Opacity = opacity;
                q.Clip = ToVector(f.Clip);
                q.Kind = QuadPrimitive.KindGradient;
            }
            bool hasFill = !boxless && !glass && ((!gradient && t[A].Value(time) > 0) || (t[BA].Value(time) > 0 && t[BorderW].Value(time) > 0));
            if (hasFill && w > 0 && h > 0)
            {
                ref QuadPrimitive q = ref scene.AddQuad();
                q.Bounds = new Vector4(f.Rect.X, f.Rect.Y, w, h);
                float radius = Math.Clamp((float)t[Radius].Value(time), 0, MathF.Min(w, h) * 0.5f);
                q.CornerRadii = new Vector4(radius);
                q.Background = gradient ? default : Straight(ref t, R, time);
                q.BorderColor = Straight(ref t, BR, time);
                q.BorderWidth = MathF.Max(0, (float)t[BorderW].Value(time));
                q.GlyphScale = 0;
                q.Opacity = opacity;
                q.Clip = ToVector(f.Clip);
                q.Kind = QuadPrimitive.KindRect;
                if (v.Extra != 0 && (extra.BorderSides != Vector4.Zero || extra.BorderLine != 0)) SidedBorder(ref q, ref extra);
            }

            if (v.ImageId != 0 && w > 0 && h > 0 && EmitImage(scene, ref v, ref f, opacity, scale, time)) images++;
            if (v.PathId != 0 && w > 0 && h > 0 && _glyphCache != null) glyphs += EmitPath(scene, ref v, ref f, opacity, scale, time);
            if (v.RectFill > 2 && _rects[v.RectStart].Kind == CommandKind.PlotStyle) EmitPlot(scene, ref v, ref f, opacity, time);

            // A multi-line field scrolls its own text, caret and marks, not children: they move by its offset, clipped
            // to it as they always are, while its box and bar stay put.
            RectF box = f.Rect;
            if (v.ClipText && v.Scrollable) f.Rect = new RectF(box.X - (float)v.BaseScrollX, box.Y - (float)v.BaseScrollY, box.Width, box.Height);
            bool decorated = v.Id == _decoVisual && _decoCount > 0;
            if (decorated) EmitDecorations(scene, ref f, opacity, underlines: false, time);
            if (v.RectFill > 0) EmitRects(scene, ref v, ref f, opacity, CommandKind.MatchRect, time);
            if (v.RectFill > 0) EmitRects(scene, ref v, ref f, opacity, CommandKind.SelectRect, time);
            if (v.GlyphFill > 0 && _glyphCache != null)
                glyphs += EmitGlyphs(scene, ref v, ref f, opacity, scale, time);
            if (v.RectFill > 0) EmitRects(scene, ref v, ref f, opacity, CommandKind.LineRect, time);
            if (v.RectFill > 0) EmitRects(scene, ref v, ref f, opacity, CommandKind.SpellRect, time);
            if (decorated) EmitDecorations(scene, ref f, opacity, underlines: true, time);
            if (v.Id == _caretVisual) EmitCaret(scene, ref f, opacity, scale, time);
            f.Rect = box;
        }
        CloseBefore(scene, _count);
        scene.CurrentTransform = 0;
        scene.CurrentClipRadii = default;
        if (Inset > 0) EmitInnerOutline(scene, scale);
        LastGlyphCount = glyphs;
        LastImageCount = images;
        LastCulledCount = culled;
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

    private void BeginGroup(global::GpuCs.Scene.Scene scene, int g)
    {
        if (_groupDepth == _groups.Length)
        {
            Array.Resize(ref _groups, _groups.Length * 2);
            CapacityGrowths++;
        }
        _groups[_groupDepth++] = new Group { Start = g, End = SubtreeEnd(g), Token = scene.BeginLayer(), Alpha = _frame[g].Opacity };
    }

    // The first visual after g's descendants. They follow it in paint order: each is placed under it or under one of
    // them, which come before it.
    private int SubtreeEnd(int g)
    {
        int end = g + 1;
        while (end < _count && _visuals[end].ClipIndex >= g) end++;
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
    private void CloseBefore(global::GpuCs.Scene.Scene scene, int next)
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

    private void EmitBar(global::GpuCs.Scene.Scene scene, int i)
    {
        ref Visual v = ref _visuals[i];
        ref Frame f = ref _frame[i];
        scene.CurrentTransform = f.World;
        scene.CurrentClipRadii = f.ClipRadii;
        for (int axis = 0; axis < 2; axis++)
        {
            double offset = axis == 0 ? v.BaseScrollX : v.BaseScrollY;
            if (!Scrollbars.Thumb(f.Rect, v.ScrollExtent, v.ScrollbarSize, axis, offset, out RectF thumb))
            {
                continue;
            }

            ref QuadPrimitive q = ref scene.AddQuad();
            q.Bounds = new Vector4(thumb.X, thumb.Y, thumb.Width, thumb.Height);
            q.CornerRadii = new Vector4(v.ScrollbarSize * 0.5f);
            q.Background = (v.ScrollbarDragging ? ScrollbarActiveColor : ScrollbarColor).ToVector4();
            q.BorderColor = default;
            q.BorderWidth = 0;
            q.GlyphScale = 0;
            q.Opacity = f.Opacity / GroupAlpha;
            q.Clip = ToVector(f.Clip);
            q.Kind = QuadPrimitive.KindRect;
        }
    }

    private void EndGroup(global::GpuCs.Scene.Scene scene)
    {
        ref Group group = ref _groups[--_groupDepth];
        if (scene.EndLayer(group.Token, group.Alpha / GroupAlpha)) LastLayers++;
    }

    /// <summary>Liquid groups the last scene drew (one quad each).</summary>
    public int LastLiquidGroups { get; private set; }

    /// <summary>Most shapes a liquid group draws in one quad; further members draw their own boxes.</summary>
    public const int MaxLiquidShapes = 8;

    /// <summary>
    /// Emits liquid group <paramref name="g"/>: one quad over its members' boxes (up to <see cref="MaxLiquidShapes"/>,
    /// visible, under the same transform), and marks them so they draw only their contents. Members' shadows and
    /// borders are not drawn.
    /// </summary>
    private void EmitLiquid(global::GpuCs.Scene.Scene scene, int g, ref Extra group, ref Frame gf, double time)
    {
        int id = _visuals[g].Id;
        int start = -1, n = 0;
        float x0 = float.MaxValue, y0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue;
        float groupOpacity = MathF.Max(gf.Opacity, 1e-4f);
        RectF clip = default;
        for (int j = g + 1; j < _count && n < MaxLiquidShapes; j++)
        {
            ref Visual m = ref _visuals[j];
            if (m.Extra == 0 || _extras[m.Extra - 1].LiquidGroup != id) continue;
            ref Frame mf = ref _frame[j];
            float w = MathF.Max(0, mf.Rect.Width), h = MathF.Max(0, mf.Rect.Height);
            if (!mf.Visible || mf.Opacity <= 0 || w <= 0 || h <= 0 || mf.World != gf.World) continue;
            ref Channels t = ref _tracks[m.T];
            var shape = new LiquidShape
            {
                Rect = new Vector4(mf.Rect.X, mf.Rect.Y, w, h),
                Fill = Straight(ref t, R, time),
                Params = new Vector4(Math.Clamp((float)t[Radius].Value(time), 0, MathF.Min(w, h) * 0.5f), MathF.Min(1, mf.Opacity / groupOpacity), 0, 0),
            };
            int index = scene.AddLiquid(shape);
            if (n == 0) { start = index; clip = mf.Clip; }
            else clip = clip.Union(mf.Clip);
            n++;
            mf.InLiquid = true;
            x0 = MathF.Min(x0, mf.Rect.X); y0 = MathF.Min(y0, mf.Rect.Y);
            x1 = MathF.Max(x1, mf.Rect.X + w); y1 = MathF.Max(y1, mf.Rect.Y + h);
        }
        if (n == 0) return;
        LastLiquidGroups++;
        // The smooth minimum grows the union by up to a quarter of the blend distance.
        float k = group.LiquidBlend, grow = k * 0.25f + 1;
        ref QuadPrimitive q = ref scene.AddQuad();
        q.Bounds = new Vector4(x0 - grow, y0 - grow, x1 - x0 + 2 * grow, y1 - y0 + 2 * grow);
        q.CornerRadii = new Vector4(k, 0, 0, 0);
        q.Opacity = gf.Opacity / GroupAlpha;
        q.Clip = ToVector(clip);
        q.Kind = QuadPrimitive.KindLiquid;
        q.Glass = group.Glass ? scene.AddGlass(group.GlassLook) : -1;
        q.LiquidStart = start;
        q.LiquidCount = n;
    }

    /// <summary>
    /// Draws the visual's image with its fit: the drawn rect (snapped to device pixels) and the part of the image
    /// shown in it, from the mip level nearest above the size the whole image is drawn at.
    /// </summary>
    private bool EmitImage(global::GpuCs.Scene.Scene scene, ref Visual v, ref Frame f, float opacity, float scale, double time)
    {
        ImageSource? source = _imageCache.Resolve(v.ImageId);
        if (source == null) return false;
        RectF r = f.Rect;
        float iw = source.Size.X, ih = source.Size.Y;
        if (iw <= 0 || ih <= 0 || r.Width <= 0 || r.Height <= 0) return false;
        // k: logical px per natural px. (u0, v0, u1, v1): the part of the image shown, as fractions.
        float k, u0 = 0, v0 = 0, u1 = 1, v1 = 1;
        RectF dst;
        switch (v.ImageFit)
        {
            case ImageFit.Fill:
                dst = r;
                k = MathF.Max(r.Width / iw, r.Height / ih);
                break;
            case ImageFit.Cover:
            {
                k = MathF.Max(r.Width / iw, r.Height / ih);
                float sw = r.Width / (iw * k), sh = r.Height / (ih * k); // fraction shown
                (u0, u1) = ((1 - sw) * 0.5f, (1 + sw) * 0.5f);
                (v0, v1) = ((1 - sh) * 0.5f, (1 + sh) * 0.5f);
                dst = r;
                break;
            }
            case ImageFit.None:
            {
                k = 1;
                float x = r.X + (r.Width - iw) * 0.5f, y = r.Y + (r.Height - ih) * 0.5f;
                float x0 = MathF.Max(x, r.X), y0 = MathF.Max(y, r.Y);
                float x1 = MathF.Min(x + iw, r.Right), y1 = MathF.Min(y + ih, r.Bottom);
                dst = new RectF(x0, y0, x1 - x0, y1 - y0);
                (u0, u1) = ((x0 - x) / iw, (x1 - x) / iw);
                (v0, v1) = ((y0 - y) / ih, (y1 - y) / ih);
                break;
            }
            default: // Contain
                k = MathF.Min(r.Width / iw, r.Height / ih);
                dst = new RectF(r.X + (r.Width - iw * k) * 0.5f, r.Y + (r.Height - ih * k) * 0.5f, iw * k, ih * k);
                break;
        }
        // Whole device pixels: a letterboxed image otherwise starts mid-pixel and every edge is soft.
        // Under a scroll still moving, snapped where it will rest and carried from there with the text (Frame.Carry).
        Vector2 c = f.Carry * scale;
        float l = PixelSnap.Round(dst.X * scale - c.X) + c.X, t = PixelSnap.Round(dst.Y * scale - c.Y) + c.Y;
        float rr = PixelSnap.Round(dst.Right * scale - c.X) + c.X, b = PixelSnap.Round(dst.Bottom * scale - c.Y) + c.Y;
        if (rr <= l || b <= t) return false;

        float ws = WorldScale(f.World);
        int level = _imageCache.ChooseLevel(source, iw * k * scale * ws, ih * k * scale * ws);
        ImageEntry e = _imageCache.Get(source, level);
        ref QuadPrimitive q = ref scene.AddQuad();
        q.Bounds = new Vector4(l / scale, t / scale, (rr - l) / scale, (b - t) / scale);
        float radius = Math.Clamp((float)_tracks[v.T][Radius].Value(time), 0, MathF.Min(q.Bounds.Z, q.Bounds.W) * 0.5f);
        q.CornerRadii = new Vector4(radius);
        q.Background = Vector4.One;
        q.BorderColor = new Vector4(e.X + u0 * e.Width, e.Y + v0 * e.Height, (u1 - u0) * e.Width, (v1 - v0) * e.Height);
        q.Opacity = opacity;
        q.Clip = ToVector(f.Clip);
        q.Kind = QuadPrimitive.KindImage;
        return true;
    }

    /// <summary>
    /// Draws the visual's vector path in its text colour: the view box fitted into the visual (aspect kept, centred),
    /// its origin on a whole device pixel, rasterized once per path and size into the coverage atlas.
    /// </summary>
    private int EmitPath(global::GpuCs.Scene.Scene scene, ref Visual v, ref Frame f, float opacity, float scale, double time)
    {
        Vector4 color = Straight(ref _tracks[v.T], TR, time);
        if (color.W <= 0) return 0;
        VectorPathInfo info = PathInfo(v.PathId);
        if (info.Width <= 0) return 0;
        RectF r = f.Rect;
        float k = MathF.Min(r.Width / info.Width, r.Height / info.Height);
        Vector2 origin = new(r.X + (r.Width - info.Width * k) * 0.5f, r.Y + (r.Height - info.Height * k) * 0.5f);
        RectF clip = f.Clip;
        Vector2 local = origin;
        float zoom = 1;
        bool resample = false;
        if (f.World != 0)
        {
            ref World w = ref _worlds[f.World];
            if (SnapsToWindow(in w, out zoom))
            {
                // A settled scale and move: drawn in the window, rasterized at the size it appears.
                local = origin;
                origin = Vector2.Transform(origin, w.M);
                clip = Bounds(w.M, clip).Intersect(w.ScreenClip);
            }
            else
            {
                zoom = WorldScale(f.World);
                if (NearRest(f.World))
                {
                    // As text does (see EmitTransformedGlyphs): the bitmap it rests with, where it will be.
                    zoom = 1;
                    origin = new Vector2(PixelSnap.Round(origin.X * scale), PixelSnap.Round(origin.Y * scale)) / scale;
                }
                else if (!w.Settled) zoom = SizeBucket(k * scale * zoom) / (k * scale);
                resample = true;
            }
        }
        GlyphEntry e = _glyphCache!.GetPath(v.PathId, k * scale * zoom);
        if (e.Width == 0) return 0;
        scene.CurrentTransform = resample ? f.World : 0; // snapped: in the window
        ref QuadPrimitive q = ref scene.AddQuad();
        if (resample)
        {
            // Through the transform: the bitmap is resampled, its texels 1 / (scale · zoom) local px apart.
            float t = 1 / (scale * zoom);
            q.Bounds = new Vector4(origin.X + e.Left * t, origin.Y - e.Top * t, e.Width * t, e.Height * t);
            q.GlyphScale = 1 / zoom;
        }
        else
        {
            float inv = 1 / scale;
            bool glide = f.World != 0 && !_worlds[f.World].Settled; // a move still moving: see EmitTransformedGlyphs
            if (glide) origin = local;
            float ox = PixelSnap.Round(origin.X * scale), oy = PixelSnap.Round(origin.Y * scale);
            if (glide) (ox, oy) = (ox + _worlds[f.World].M.M31 * scale, oy + _worlds[f.World].M.M32 * scale);
            else if (f.World == 0)
            {
                // Its own move, as text's (see EmitGlyphs): snapped where it rests, carried the rest of the way.
                Vector2 own = Glide(ref _tracks[v.T], time, scale, out glide) + f.Carry * scale;
                glide |= own != Vector2.Zero;
                if (glide) (ox, oy) = (PixelSnap.Round(origin.X * scale - own.X) + own.X, PixelSnap.Round(origin.Y * scale - own.Y) + own.Y);
            }
            q.Bounds = new Vector4((ox + e.Left) * inv, (oy - e.Top) * inv, e.Width * inv, e.Height * inv);
            if (glide) q.GlyphScale = 1;
        }
        q.CornerRadii = new Vector4(e.X, e.Y, e.Width, e.Height);
        q.Background = color;
        q.Opacity = opacity;
        q.Clip = ToVector(clip);
        q.Kind = QuadPrimitive.KindGlyph;
        scene.CurrentTransform = f.World;
        return 1;
    }

    private readonly record struct VectorPathInfo(float Width, float Height);
    private readonly Dictionary<int, VectorPathInfo> _pathInfo = new();

    /// <summary>A path's view box size, looked up once (the registry takes a lock).</summary>
    private VectorPathInfo PathInfo(int id)
    {
        if (_pathInfo.TryGetValue(id, out VectorPathInfo info)) return info;
        info = GpuCs.Imaging.VectorPath.Find(id) is { } p ? new VectorPathInfo(p.ViewBox.Width, p.ViewBox.Height) : default;
        _pathInfo[id] = info;
        return info;
    }

    private int EmitGlyphs(global::GpuCs.Scene.Scene scene, ref Visual v, ref Frame f, float opacity, float scale, double time)
    {
        ref Channels t = ref _tracks[v.T];
        Vector4 color = Straight(ref t, TR, time);
        if (color.W <= 0) return 0;
        GlyphCache cache = _glyphCache!;
        var font = new FontId(v.Font);
        float pixelSize = v.FontSize * scale;
        Vector4 clip = ToVector(v.ClipText ? f.ChildClip : f.Clip);
        if (v.ClipText) scene.CurrentClipRadii = f.ChildClipRadii; // the rest of this visual is clipped the same way
        float inv = 1 / scale;
        int emitted = 0;
        ReadOnlySpan<GlyphRef> run = _glyphs.AsSpan(v.GlyphStart, v.GlyphFill);
        if (f.World != 0 && pixelSize > 0)
            return EmitTransformedGlyphs(scene, run, ref f, font, pixelSize, color, opacity, v.ClipText ? f.ChildClip : f.Clip, scale, time < v.SizeBucketUntil);
        if (time < v.SizeBucketUntil && pixelSize > 0)
            return EmitBucketedGlyphs(scene, run, ref f, font, pixelSize, color, opacity, clip, scale);
        // Still moving (a dialog growing and recentring, a row sliding to its new place): the glyphs placed as they will
        // be where it rests, snapped there, then carried the exact distance it still has to go, blended between pixels as
        // box edges are. Snapped every frame, text stepped a pixel at a time against its own box.
        Vector2 glide = Glide(ref t, time, scale, out bool gliding);
        Vector2 carried = (v.ClipText && v.Scrollable ? f.ChildCarry : f.Carry) * scale; // its own scroll moves its text too
        if (carried != Vector2.Zero) (glide, gliding) = (glide + carried, true);
        foreach (ref readonly GlyphRef g in run)
        {
            // Pen position in physical px: integer pixel + subpixel bin horizontally, whole-pixel baseline.
            float px = (f.Rect.X + g.X) * scale - glide.X;
            float baseline = PixelSnap.Round((f.Rect.Y + g.Y) * scale - glide.Y);
            float ix = PixelSnap.Floor(px);
            int bin = Math.Min(GlyphCache.SubpixelBins - 1, (int)((px + 1f / 256 - ix) * GlyphCache.SubpixelBins));
            GlyphEntry e = cache.Get(GlyphIds.Font(g.Glyph, font), GlyphIds.Glyph(g.Glyph), pixelSize, bin);
            if (e.Width == 0) continue;
            ref QuadPrimitive q = ref scene.AddQuad();
            q.Bounds = new Vector4((ix + glide.X + e.Left) * inv, (baseline + glide.Y - e.Top) * inv, e.Width * inv, e.Height * inv);
            q.CornerRadii = new Vector4(e.X, e.Y, e.Width, e.Height);
            q.Background = color;
            q.Opacity = opacity;
            q.Clip = clip;
            q.Kind = e.Color ? QuadPrimitive.KindColorGlyph : QuadPrimitive.KindGlyph;
            if (gliding) q.GlyphScale = 1; // resampled 1:1 at the fractional position
            emitted++;
        }
        return emitted;
    }

    /// <summary>
    /// How far, in device px, a visual's own position spring still has to go to rest (zero when it isn't moving).
    /// </summary>
    private static Vector2 Glide(ref Channels t, double time, float scale, out bool gliding)
    {
        ref SpringTrack x = ref t[X], y = ref t[Y];
        gliding = x.IsActive || y.IsActive;
        if (!gliding) return default;
        var d = new Vector2((float)((x.Value(time) - x.Target) * scale), (float)((y.Value(time) - y.Target) * scale));
        gliding = d != Vector2.Zero;
        return d;
    }

    /// <summary>
    /// Text under a transform. Once the transform has settled to a scale and a move it is drawn in the window, rasterized at
    /// the size it appears and snapped like other text, so it is as sharp as text laid out at that size. Otherwise (moving,
    /// or turned) it is rasterized at the size it appears (from size buckets while anything animates) and resampled through
    /// the transform.
    /// </summary>
    private int EmitTransformedGlyphs(global::GpuCs.Scene.Scene scene, ReadOnlySpan<GlyphRef> run, ref Frame f, FontId font,
        float pixelSize, Vector4 color, float opacity, RectF clipRect, float scale, bool sizeAnimating)
    {
        ref World w = ref _worlds[f.World];
        GlyphCache cache = _glyphCache!;
        int emitted = 0;
        if (!sizeAnimating && SnapsToWindow(in w, out float zoom))
        {
            Vector4 screenClip = ToVector(Bounds(w.M, clipRect).Intersect(w.ScreenClip));
            float size = pixelSize * zoom, inv = 1 / scale;
            // A move still moving: the glyphs placed as they will be where the move started from (snapped there),
            // then carried the exact distance it has gone, blended between pixels as box edges are. So the slow end
            // of a slide glides rather than stepping a pixel at a time, and lands on the same pixels it settles on.
            bool glide = !w.Settled;
            Vector2 move = new Vector2(w.M.M31, w.M.M32) * scale; // a move alone: see SnapsToWindow
            Vector2 carried = f.Carry * (scale * zoom); // scrolling inside the transform: as in EmitGlyphs
            scene.CurrentTransform = 0;
            foreach (ref readonly GlyphRef g in run)
            {
                Vector2 pen = new Vector2(f.Rect.X + g.X, f.Rect.Y + g.Y);
                pen = (glide ? pen : Vector2.Transform(pen, w.M)) * scale - carried;
                float baseline = PixelSnap.Round(pen.Y) + carried.Y;
                float ix = PixelSnap.Floor(pen.X);
                int bin = Math.Min(GlyphCache.SubpixelBins - 1, (int)((pen.X + 1f / 256 - ix) * GlyphCache.SubpixelBins));
                GlyphEntry e = cache.Get(GlyphIds.Font(g.Glyph, font), GlyphIds.Glyph(g.Glyph), size, bin);
                if (e.Width == 0) continue;
                ix += carried.X;
                if (glide) (ix, baseline) = (ix + move.X, baseline + move.Y);
                ref QuadPrimitive q = ref scene.AddQuad();
                q.Bounds = new Vector4((ix + e.Left) * inv, (baseline - e.Top) * inv, e.Width * inv, e.Height * inv);
                q.CornerRadii = new Vector4(e.X, e.Y, e.Width, e.Height);
                q.Background = color;
                q.Opacity = opacity;
                q.Clip = screenClip;
                q.Kind = e.Color ? QuadPrimitive.KindColorGlyph : QuadPrimitive.KindGlyph;
                if (glide || carried != Vector2.Zero) q.GlyphScale = 1; // resampled 1:1 at the fractional position
                emitted++;
            }
            scene.CurrentTransform = f.World;
            return emitted;
        }
        if (!sizeAnimating && NearRest(f.World))
        {
            // Close to the size it rests at (a page zooming into place): the glyphs it will be drawn with once it rests,
            // snapped where they will be, resampled through the transform. As the zoom ends they become exactly those
            // pixels, rather than switching from a size bucket's glyphs to them.
            float inv = 1 / scale;
            Vector4 restClip = ToVector(clipRect);
            foreach (ref readonly GlyphRef g in run)
            {
                float px = (f.Rect.X + g.X) * scale;
                float baseline = PixelSnap.Round((f.Rect.Y + g.Y) * scale);
                float ix = PixelSnap.Floor(px);
                int bin = Math.Min(GlyphCache.SubpixelBins - 1, (int)((px + 1f / 256 - ix) * GlyphCache.SubpixelBins));
                GlyphEntry e = cache.Get(GlyphIds.Font(g.Glyph, font), GlyphIds.Glyph(g.Glyph), pixelSize, bin);
                if (e.Width == 0) continue;
                ref QuadPrimitive q = ref scene.AddQuad();
                q.Bounds = new Vector4((ix + e.Left) * inv, (baseline - e.Top) * inv, e.Width * inv, e.Height * inv);
                q.CornerRadii = new Vector4(e.X, e.Y, e.Width, e.Height);
                q.Background = color;
                q.Opacity = opacity;
                q.Clip = restClip;
                q.Kind = e.Color ? QuadPrimitive.KindColorGlyph : QuadPrimitive.KindGlyph;
                q.GlyphScale = 1;
                emitted++;
            }
            return emitted;
        }
        float raster = pixelSize * WorldScale(f.World);
        if (!w.Settled || sizeAnimating) raster = SizeBucket(raster);
        float t = 1 / (raster / pixelSize * scale); // local px per texel
        Vector4 clip = ToVector(clipRect);
        foreach (ref readonly GlyphRef g in run)
        {
            float px = f.Rect.X + g.X, py = f.Rect.Y + g.Y;
            GlyphEntry e = cache.Get(GlyphIds.Font(g.Glyph, font), GlyphIds.Glyph(g.Glyph), raster, 0);
            if (e.Width == 0) continue;
            ref QuadPrimitive q = ref scene.AddQuad();
            q.Bounds = new Vector4(px + e.Left * t, py - e.Top * t, e.Width * t, e.Height * t);
            q.CornerRadii = new Vector4(e.X, e.Y, e.Width, e.Height);
            q.Background = color;
            q.Opacity = opacity;
            q.Clip = clip;
            q.Kind = e.Color ? QuadPrimitive.KindColorGlyph : QuadPrimitive.KindGlyph;
            q.GlyphScale = t * scale;
            emitted++;
        }
        return emitted;
    }

    /// <summary>
    /// True when <paramref name="w"/> has settled to a uniform scale and a move (no turn): what is under it can be drawn in
    /// the window at <paramref name="zoom"/> times its size, snapped to pixels.
    /// </summary>
    private static bool SnapsToWindow(in World w, out float zoom)
    {
        zoom = w.M.M11;
        // A move alone is drawn in the window while it moves too: resampled through it at a size bucket, text came
        // out softer and a little different, and changed back the moment the move settled (a page sliding in popped
        // at the end).
        if (IsMove(in w.M)) return true;
        return w.Settled && w.M.M12 == 0 && w.M.M21 == 0 && zoom > 0 && MathF.Abs(zoom - w.M.M22) <= 1e-5f * zoom;
    }

    /// <summary>
    /// True when world <paramref name="world"/> is still moving, has no turn, and is within a size bucket of the size it
    /// rests at (taken as its own size): what is under it is drawn from the bitmaps it will rest with.
    /// </summary>
    private bool NearRest(int world)
    {
        ref World w = ref _worlds[world];
        if (w.Settled || w.M.M12 != 0 || w.M.M21 != 0) return false;
        float zoom = WorldScale(world);
        return zoom > 0.84f && zoom < 1.19f;
    }

    /// <summary>True when <paramref name="m"/> only moves: no scale and no turn.</summary>
    private static bool IsMove(in Matrix3x2 m) => m.M11 == 1 && m.M22 == 1 && m.M12 == 0 && m.M21 == 0;

    /// <summary>Window px per local px along the more stretched axis of world <paramref name="world"/> (1 for none).</summary>
    private float WorldScale(int world)
    {
        if (world == 0) return 1;
        ref Matrix3x2 m = ref _worlds[world].M;
        return MathF.Max(MathF.Sqrt(m.M11 * m.M11 + m.M12 * m.M12), MathF.Sqrt(m.M21 * m.M21 + m.M22 * m.M22));
    }

    /// <summary>
    /// Text whose size is animating: glyphs come from the next size bucket up (four per octave, so at most
    /// about 19% larger than drawn) and are resampled to their exact size and unsnapped position. A
    /// 12 → 48 px animation then rasterizes 9 sizes instead of one per frame.
    /// </summary>
    private int EmitBucketedGlyphs(global::GpuCs.Scene.Scene scene, ReadOnlySpan<GlyphRef> run, ref Frame f, FontId font,
        float pixelSize, Vector4 color, float opacity, Vector4 clip, float scale)
    {
        float bucket = SizeBucket(pixelSize);
        float k = pixelSize / bucket;
        float inv = 1 / scale;
        int emitted = 0;
        foreach (ref readonly GlyphRef g in run)
        {
            float px = (f.Rect.X + g.X) * scale;
            float py = (f.Rect.Y + g.Y) * scale;
            GlyphEntry e = _glyphCache!.Get(GlyphIds.Font(g.Glyph, font), GlyphIds.Glyph(g.Glyph), bucket, 0);
            if (e.Width == 0) continue;
            ref QuadPrimitive q = ref scene.AddQuad();
            q.Bounds = new Vector4((px + e.Left * k) * inv, (py - e.Top * k) * inv, e.Width * k * inv, e.Height * k * inv);
            q.CornerRadii = new Vector4(e.X, e.Y, e.Width, e.Height);
            q.Background = color;
            q.Opacity = opacity;
            q.Clip = clip;
            q.Kind = e.Color ? QuadPrimitive.KindColorGlyph : QuadPrimitive.KindGlyph;
            q.GlyphScale = k;
            emitted++;
        }
        return emitted;
    }

    /// <summary>The smallest size of the form 2^(n/4) at or above <paramref name="pixelSize"/>.</summary>
    internal static float SizeBucket(float pixelSize)
    {
        float n = MathF.Ceiling(MathF.Log2(pixelSize) * 4 - 1e-3f);
        return MathF.Pow(2, n / 4);
    }

    private static Extra _noExtra; // never written: Gradient stays None

    // A window with its own frame: its shadow in the margin round it, its outline and its background, under everything
    // else, as FrameStyle says the desktop's frames are drawn. The shadow changes with focus (SetFrameActive).
    private void EmitWindowFrame(global::GpuCs.Scene.Scene scene, float scale, double time)
    {
        float inset = Inset / scale, w = ViewportPixelWidth / scale - 2 * inset, h = ViewportPixelHeight / scale - 2 * inset;
        if (w <= 0 || h <= 0) return;
        FrameStyle style = FrameStyle;
        var surface = new Vector4(-inset, -inset, w + 2 * inset, h + 2 * inset);
        Vector4 radii = WindowRadii;
        Span<FrameShadow> shadows = stackalloc FrameShadow[4];
        int n = style.ShadowsAt(FrameActiveAt(time, out _), shadows);
        float corner = style.CornerAt(style.TopCorner, scale) + style.ShadowCornerExtra;
        for (int i = 0; i < n; i++)
        {
            FrameShadow s = shadows[i];
            float alpha = s.Alpha * style.ShadowColor.A;
            if (alpha <= 0) continue;
            float sw = w + 2 * s.Spread, sh = h + 2 * s.Spread;
            if (sw <= 0 || sh <= 0) continue;
            ref QuadPrimitive q = ref scene.AddQuad();
            q.Bounds = new Vector4(s.X - s.Spread, s.Y - s.Spread, sw, sh);
            q.CornerRadii = new Vector4(MathF.Max(0, corner + (style.ShadowCornerGrows ? s.Spread : 0)));
            q.Background = style.ShadowColor.ToVector4() with { W = alpha };
            q.BorderColor = new Vector4(s.X, s.Y, s.Spread, 0); // cut out under the window
            q.BorderWidth = s.Sigma;
            q.Opacity = 1;
            q.Clip = surface;
            q.Kind = QuadPrimitive.KindShadow;
        }
        if (style.OutlineContrast > 0)
        {
            // Outside the window, so under its background: a ring the outline's width round it.
            float o = FrameStyle.OutlineWidth(scale);
            ref QuadPrimitive q = ref scene.AddQuad();
            q.Bounds = new Vector4(-o, -o, w + 2 * o, h + 2 * o);
            q.CornerRadii = new Vector4(radii.X + o, radii.Y + o, radii.Z + o, radii.W + o);
            q.Background = Background.Mix(WindowTextColor, style.OutlineContrast).ToVector4() with { W = 1 };
            q.Opacity = 1;
            q.Clip = surface;
            q.Kind = QuadPrimitive.KindRect;
        }
        ref QuadPrimitive bg = ref scene.AddQuad();
        bg.Bounds = new Vector4(0, 0, w, h);
        bg.CornerRadii = radii;
        bg.Background = Background.ToVector4() with { W = 1 };
        bg.Opacity = 1;
        bg.Clip = surface;
        bg.Kind = QuadPrimitive.KindRect;
    }

    // Adwaita's outline is the window's own, inside its edge, over what the app drew there.
    private void EmitInnerOutline(global::GpuCs.Scene.Scene scene, float scale)
    {
        ColorF color = FrameStyle.InnerOutline;
        if (color.A <= 0) return;
        float inset = Inset / scale, w = ViewportPixelWidth / scale - 2 * inset, h = ViewportPixelHeight / scale - 2 * inset;
        if (w <= 0 || h <= 0) return;
        ref QuadPrimitive q = ref scene.AddQuad();
        q.Bounds = new Vector4(0, 0, w, h);
        q.CornerRadii = WindowRadii;
        q.Background = default;
        q.BorderColor = color.ToVector4();
        q.BorderWidth = 1;
        q.Opacity = 1;
        q.Clip = new Vector4(0, 0, w, h);
        q.Kind = QuadPrimitive.KindRect;
    }

    /// <summary>The visual's drop shadow, behind its fill: the casting shape is its rect offset and grown by the spread.</summary>
    private static void EmitShadow(global::GpuCs.Scene.Scene scene, ref Extra extra, ref Channels t, ref Frame f, float w, float h, float opacity, double time)
    {
        ref ExtraChannels e = ref extra.Tracks;
        Vector4 color = Straight(ref e, ShR, time);
        if (color.W <= 0) return;
        float spread = (float)e[ShSpread].Value(time);
        float sw = w + 2 * spread, sh = h + 2 * spread;
        if (sw <= 0 || sh <= 0) return;
        float ox = (float)e[ShX].Value(time), oy = (float)e[ShY].Value(time);
        float blur = MathF.Max(0, (float)e[ShBlur].Value(time));
        float radius = Math.Clamp((float)t[Radius].Value(time), 0, MathF.Min(w, h) * 0.5f);
        if (radius > 0) radius = Math.Clamp(radius + spread, 0, MathF.Min(sw, sh) * 0.5f);
        ref QuadPrimitive q = ref scene.AddQuad();
        q.Bounds = new Vector4(f.Rect.X + ox - spread, f.Rect.Y + oy - spread, sw, sh);
        q.CornerRadii = new Vector4(radius);
        q.Background = color;
        q.BorderColor = new Vector4(ox, oy, spread, 0);
        q.BorderWidth = blur * 0.5f; // sigma
        q.GlyphScale = 0;
        q.Opacity = opacity;
        q.Clip = ToVector(f.Clip);
        q.Kind = QuadPrimitive.KindShadow;
    }

    private static Vector4 Straight(ref ExtraChannels t, int first, double time)
    {
        float a = Math.Clamp((float)t[first + 3].Value(time), 0, 1);
        if (a <= 0) return default;
        float inv = 1 / a;
        return Clamp01(new Vector4((float)t[first].Value(time) * inv, (float)t[first + 1].Value(time) * inv, (float)t[first + 2].Value(time) * inv, a));
    }

    // A colour track group (r, g, b, a premultiplied) as straight RGBA, clamped.
    private static Vector4 Straight(ref Channels t, int first, double time)
    {
        float a = Math.Clamp((float)t[first + 3].Value(time), 0, 1);
        if (a <= 0) return default;
        float inv = 1 / a;
        return Clamp01(new Vector4((float)t[first].Value(time) * inv, (float)t[first + 1].Value(time) * inv, (float)t[first + 2].Value(time) * inv, a));
    }

    /// <summary>
    /// The visual's text rectangles of one kind: span boxes in its fill and border, selection in
    /// <see cref="SelectionColor"/>, lines in its text colour. Clipped like its glyphs.
    /// </summary>
    private void EmitRects(global::GpuCs.Scene.Scene scene, ref Visual v, ref Frame f, float opacity, CommandKind kind, double time)
    {
        ref Channels t = ref _tracks[v.T];
        Vector4 color, border = default;
        float borderWidth = 0, radius = 0;
        if (kind == CommandKind.BoxRect)
        {
            color = t[A].Value(time) > 0 ? Straight(ref t, R, time) : default;
            borderWidth = t[BA].Value(time) > 0 ? MathF.Max(0, (float)t[BorderW].Value(time)) : 0;
            if (borderWidth > 0) border = Straight(ref t, BR, time);
            if (color.W <= 0 && borderWidth <= 0) return;
            radius = MathF.Max(0, (float)t[Radius].Value(time));
        }
        else color = kind switch
        {
            CommandKind.SelectRect => SelectionColor.ToVector4(),
            CommandKind.SpellRect => SpellErrorColor.ToVector4(),
            CommandKind.MatchRect => MatchColor.ToVector4(),
            _ => Straight(ref t, TR, time),
        };
        if (kind != CommandKind.BoxRect && color.W <= 0) return;
        Vector4 clip = ToVector(v.ClipText ? f.ChildClip : f.Clip);
        if (v.ClipText) scene.CurrentClipRadii = f.ChildClipRadii;
        float scale = Scale;
        ReadOnlySpan<TextRect> rects = _rects.AsSpan(v.RectStart, v.RectFill);
        foreach (ref readonly TextRect r in rects)
        {
            if (r.Kind != kind) continue;
            if (kind == CommandKind.SpellRect)
            {
                EmitSquiggle(scene, f.Rect.X + r.Rect.X, f.Rect.Y + r.Rect.Y, r.Rect.Z, color, opacity, clip, scale);
                continue;
            }
            ref QuadPrimitive q = ref scene.AddQuad();
            float x = f.Rect.X + r.Rect.X, y = f.Rect.Y + r.Rect.Y, w = r.Rect.Z, h = r.Rect.W;
            if (kind == CommandKind.LineRect)
            {
                // Whole device pixels, at least one thick, so a thin underline stays crisp and even.
                float y0 = PixelSnap.Round(y * scale), th = MathF.Max(1, MathF.Round(h * scale));
                y = y0 / scale;
                h = th / scale;
            }
            q.Bounds = new Vector4(x, y, w, h);
            q.CornerRadii = new Vector4(Math.Clamp(radius, 0, MathF.Min(w, h) * 0.5f));
            q.Background = color;
            q.BorderColor = border;
            q.BorderWidth = borderWidth;
            q.GlyphScale = 0;
            q.Opacity = opacity;
            q.Clip = clip;
            q.Kind = QuadPrimitive.KindRect;
        }
    }

    /// <summary>
    /// Draws the visual's plot (see <see cref="CommandKind.PlotStyle"/>): one quad per segment, the line in the text
    /// colour with round ends and joins, and under it the same colour at the style's opacity fading to nothing at
    /// the visual's bottom edge. A NaN point leaves a gap.
    /// </summary>
    private void EmitPlot(global::GpuCs.Scene.Scene scene, ref Visual v, ref Frame f, float opacity, double time)
    {
        Vector4 color = Straight(ref _tracks[v.T], TR, time);
        if (color.W <= 0) return;
        ReadOnlySpan<TextRect> rects = _rects.AsSpan(v.RectStart, v.RectFill);
        float width = MathF.Max(0, rects[0].Rect.X), area = Math.Clamp(rects[0].Rect.Y, 0, 1);
        Vector4 fill = area > 0 ? color with { W = color.W * area } : default;
        RectF r = f.Rect;
        Vector4 clip = ToVector(f.Clip);
        float reach = width + 1;
        for (int i = 2; i < rects.Length; i++)
        {
            Vector4 p0 = rects[i - 1].Rect, p1 = rects[i].Rect;
            if (float.IsNaN(p0.Y) || float.IsNaN(p1.Y)) continue;
            float ax = r.X + p0.X * r.Width, ay = r.Y + (1 - p0.Y) * r.Height;
            float bx = r.X + p1.X * r.Width, by = r.Y + (1 - p1.Y) * r.Height;
            if (bx < ax) (ax, ay, bx, by) = (bx, by, ax, ay);
            float top = MathF.Min(ay, by) - reach, bottom = MathF.Max(ay, by) + reach;
            if (area > 0) bottom = MathF.Max(bottom, r.Bottom);
            ref QuadPrimitive q = ref scene.AddQuad();
            q.Bounds = new Vector4(ax - reach, top, bx - ax + 2 * reach, bottom - top);
            q.CornerRadii = new Vector4(ax, ay, bx, by);
            q.Background = color;
            q.BorderColor = fill;
            q.BorderWidth = width;
            q.GlyphScale = r.Y;
            q.Glass = r.Bottom;
            q.LiquidStart = q.LiquidCount = 0;
            q.Opacity = opacity;
            q.Clip = clip;
            q.Kind = QuadPrimitive.KindPlot;
        }
    }

    // A rect quad's border with its own width per side, or dashed or dotted: see QuadPrimitive.KindRect.
    private static void SidedBorder(ref QuadPrimitive q, ref Extra extra)
    {
        float w = q.BorderWidth;
        Vector4 sides = extra.BorderSides == Vector4.Zero ? Vector4.One : extra.BorderSides;
        q.GlyphScale = 1 + extra.BorderLine;
        q.BorderWidth = w * sides.X;
        q.Glass = w * sides.Y;
        q.LiquidStart = w * sides.Z;
        q.LiquidCount = w * sides.W;
    }

    /// <summary>
    /// A wavy line from (x, y), <paramref name="w"/> long: a zigzag of whole-pixel steps (one device pixel, or more at
    /// higher scales) going down two steps and up two, as desktops draw spelling errors.
    /// </summary>
    private static void EmitSquiggle(global::GpuCs.Scene.Scene scene, float x, float y, float w, Vector4 color, float opacity, Vector4 clip, float scale)
    {
        float step = MathF.Max(1, MathF.Round(scale)); // device pixels per step
        float x0 = PixelSnap.Round(x * scale), y0 = PixelSnap.Round(y * scale);
        int steps = (int)MathF.Floor(w * scale / step);
        if (steps < 2) steps = 2;
        float inv = 1 / scale;
        ReadOnlySpan<int> wave = [0, 1, 2, 1];
        for (int i = 0; i < steps; i++)
        {
            ref QuadPrimitive q = ref scene.AddQuad();
            q.Bounds = new Vector4((x0 + i * step) * inv, (y0 + wave[i & 3] * step) * inv, step * inv, step * inv);
            q.CornerRadii = default;
            q.Background = color;
            q.BorderColor = default;
            q.BorderWidth = 0;
            q.GlyphScale = 0;
            q.Opacity = opacity;
            q.Clip = clip;
            q.Kind = QuadPrimitive.KindRect;
        }
    }

    private void EmitDecorations(global::GpuCs.Scene.Scene scene, ref Frame f, float opacity, bool underlines, double time)
    {
        int vi = _indexById[_decoVisual];
        ref Channels t = ref _tracks[_visuals[vi].T];
        Vector4 color = underlines
            ? Straight(ref t, TR, time)
            : SelectionColor.ToVector4();
        Vector4 clip = ToVector(f.ChildClip);
        Vector4 radii = scene.CurrentClipRadii;
        scene.CurrentClipRadii = f.ChildClipRadii;
        for (int i = 0; i < _decoCount; i++)
        {
            if (_decoUnderline[i] != underlines) continue;
            Vector4 r = _decoRects[i];
            ref QuadPrimitive q = ref scene.AddQuad();
            q.Bounds = new Vector4(f.Rect.X + r.X, f.Rect.Y + r.Y, r.Z, r.W);
            q.Background = color;
            q.Opacity = opacity;
            q.Clip = clip;
            q.Kind = QuadPrimitive.KindRect;
        }
        scene.CurrentClipRadii = radii;
    }

    private long BlinkPhase(double time)
    {
        double age = time - _caretEpoch;
        return age >= CaretBlinkTimeout ? long.MaxValue : (long)Math.Floor(Math.Max(0, age) / CaretBlinkHalfPeriod);
    }

    private void EmitCaret(global::GpuCs.Scene.Scene scene, ref Frame f, float opacity, float scale, double time)
    {
        long phase = BlinkPhase(time);
        _drawnBlinkPhase = phase;
        if (phase != long.MaxValue && (phase & 1) != 0) return; // the "off" half
        int vi = _indexById[_caretVisual];
        ref Channels t = ref _tracks[_visuals[vi].T];
        float width = MathF.Max(1, MathF.Round(scale)) / scale; // one device pixel per logical px, never thinner than one
        float x = PixelSnap.Round((f.Rect.X + _caret.X) * scale) / scale;
        float y = PixelSnap.Round((f.Rect.Y + _caret.Y) * scale) / scale;
        ref QuadPrimitive q = ref scene.AddQuad();
        q.Bounds = new Vector4(x, y, width, PixelSnap.Round(_caret.Z * scale) / scale);
        // The text colour, opaque: an empty field's dimmed placeholder must not dim the caret.
        q.Background = Straight(ref t, TR, time) with { W = 1 };
        q.Opacity = opacity;
        q.Clip = ToVector(f.ChildClip);
        q.ClipRadii = f.ChildClipRadii;
        q.Kind = QuadPrimitive.KindRect;
    }

    /// <summary>
    /// When the next timed redraw is due (a caret blink toggle), or +∞. The render loop sleeps until
    /// then instead of forever; once the caret stops blinking there is no deadline and idle is zero frames again.
    /// </summary>
    public double NextDeadline(double now)
    {
        double due = _sizeSettlePending ? _sizeSettleAt : double.PositiveInfinity;
        if (_caretVisual == 0 || now - _caretEpoch >= CaretBlinkTimeout) return due;
        long phase = BlinkPhase(now);
        return Math.Min(due, _caretEpoch + (phase + 1) * CaretBlinkHalfPeriod);
    }

    /// <summary>Marks a redraw if a timed change (caret blink) happened since the last frame drew the caret.</summary>
    public void CheckTimers(double now)
    {
        if (_caretVisual != 0 && _drawnBlinkPhase != BlinkPhase(now)) NeedsRedraw = true;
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

    /// <summary>The visual's text rectangles of one kind (BoxRect, LineRect, SelectRect), relative to it; returns how many (tests).</summary>
    public int GetTextRects(int visualId, CommandKind kind, Span<Vector4> output)
    {
        if (!_indexById.TryGetValue(visualId, out int i)) return 0;
        ref Visual v = ref _visuals[i];
        int n = 0;
        for (int r = v.RectStart; r < v.RectStart + v.RectFill; r++)
            if (_rects[r].Kind == kind)
            {
                if (n < output.Length) output[n] = _rects[r].Rect;
                n++;
            }
        return n;
    }

    /// <summary>The visual's glyph count, font and size (tests).</summary>
    public (int Count, int Font, float Size) GetTextRun(int visualId) =>
        _indexById.TryGetValue(visualId, out int i) ? (_visuals[i].GlyphFill, _visuals[i].Font, _visuals[i].FontSize) : default;

    private static Vector4 ToVector(RectF r) => new(r.X, r.Y, r.Width, r.Height);

    /// <summary>Writes presented bounds and clips (for hit testing on the app side) at <paramref name="time"/>.</summary>
    public void WriteSnapshot(PresentationSnapshot snapshot, double time)
    {
        ComputeFrame(time);
        Span<PresentationSnapshot.Entry> entries = snapshot.BeginWrite(_count + _boxRectLive);
        for (int w = 1; w < _worldCount; w++)
            snapshot.AddTransform(new PresentationSnapshot.TransformEntry(_worlds[w].Inverse, _worlds[w].M, _worlds[w].ScreenClip));
        int n = 0;
        for (int i = 0; i < _count; i++)
        {
            ref Frame f = ref _frame[i];
            // Clipped-out visuals can't be hit; leaving them out keeps the app-side scan short.
            if (_visuals[i].Scrollable) snapshot.AddScroll(_visuals[i].Id, _visuals[i].BaseScroll);
            ref Visual v = ref _visuals[i];
            if (!f.Visible || v.RetireGroup != 0 || v.Id >= InertVisualIds) continue; // a closing popup can't be hit, nor a mark
            // Hit testing follows where opacity is heading: an opening popup is clickable from its first frame,
            // and anything under a group fading to 0 stops taking clicks at once.
            if (v.BoxRects > 0)
            {
                // A span is hit only in its pieces of each line.
                ReadOnlySpan<TextRect> rects = _rects.AsSpan(v.RectStart, v.RectFill);
                foreach (ref readonly TextRect r in rects)
                    if (r.Kind == CommandKind.BoxRect)
                        entries[n++] = new PresentationSnapshot.Entry(v.Id, new RectF(f.Rect.X + r.Rect.X, f.Rect.Y + r.Rect.Y, r.Rect.Z, r.Rect.W), f.HitAlpha, f.Clip, f.World);
                continue;
            }
            entries[n++] = new PresentationSnapshot.Entry(v.Id, f.Rect, f.HitAlpha, f.Clip, f.World);
        }
        snapshot.EndWrite(n);
    }

    /// <summary>Test/diagnostic access to a presented value.</summary>
    public bool TryGetBounds(int id, double time, out RectF bounds)
    {
        if (!_indexById.TryGetValue(id, out int index))
        {
            bounds = default;
            return false;
        }
        ref Channels t = ref _tracks[_visuals[index].T];
        bounds = new RectF((float)t[X].Value(time), (float)t[Y].Value(time), (float)t[W].Value(time), (float)t[H].Value(time));
        return true;
    }

    private static Vector4 Clamp01(Vector4 v) => Vector4.Clamp(v, Vector4.Zero, Vector4.One);
}
