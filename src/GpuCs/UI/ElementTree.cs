using System.Runtime.CompilerServices;
using GpuCs.Imaging;
using System.Numerics;
using GpuCs.Compositing;
using GpuCs.Motion;
using GpuCs.Text;
using GpuCs.Platform;

namespace GpuCs.UI;

/// <summary>What a text-field input did: nothing (not for the field), handled, or changed the text (re-render).</summary>
public enum EditResult : byte { None, Handled, TextChanged }

/// <summary>
/// The persistent element tree. Each <see cref="Update"/> reconciles a fresh <see cref="Ui{TMsg}"/>
/// description against the retained nodes by (parent, key), re-lays out only dirty subtrees, and sends
/// the compositor commands for what actually changed. Steady-state passes allocate nothing.
/// </summary>
/// <remarks>Application-thread only. One compositor visual per node; visual id = node index + 1.</remarks>
public sealed partial class ElementTree<TMsg> : IVirtualWindows, ISemanticTree where TMsg : struct
{
    /// <summary>Spring used for hover/press fill changes on elements without their own <c>Animate</c>.</summary>
    public static readonly SpringSpec InteractionSpring = new(0.15, 0);

    /// <summary>
    /// When hover passes straight from one element to the next (rows that touch), the old one goes out on this: fast
    /// at first, gone in about 100 ms. On a spring from rest the row the pointer left held near full before it fell,
    /// so moving across a list lit three or four rows alike.
    /// </summary>
    public static readonly SpringSpec FeedbackFade = SpringSpec.Decay(0.028);

    /// <summary>
    /// <see cref="FeedbackFade"/> for opacity. Opacity blends in linear light, where the eye sees a fade as slower
    /// than the same curve on a colour: on 28 ms a row's actions read at 80% a frame after the row went out, its
    /// fill at 56%. On 14 ms they keep within a step of the fill.
    /// </summary>
    public static readonly SpringSpec FeedbackFadeOpacity = SpringSpec.Decay(0.014);

    /// <summary>
    /// ...and the new one comes on on this: most of the way in 60 ms. Switched on in one frame, at 240 Hz rows
    /// touching each other read as a hard cut next to a list that eased; this way the two cross.
    /// Press feedback comes on at once.
    /// </summary>
    public static readonly SpringSpec FeedbackIn = SpringSpec.Decay(0.025);

    /// <summary>
    /// <see cref="FeedbackIn"/> for opacity, longer this time: blended in linear light an opacity fading in looks
    /// further on than a colour on the same curve (220 to the fill's 123 a 60 Hz frame in, on 12.5 ms; 159 on 50 ms).
    /// </summary>
    public static readonly SpringSpec FeedbackInOpacity = SpringSpec.Decay(0.05);

    /// <summary>
    /// When hover comes from nothing or goes to nothing (items with space between them), it eases on and off on
    /// this instead: a light popping on at once next to empty space reads as a blink, not as one light moving.
    /// </summary>
    public static readonly SpringSpec FeedbackSoft = SpringSpec.Decay(0.05);

    /// <summary><see cref="FeedbackSoft"/> for opacity, shorter for the reason <see cref="FeedbackFadeOpacity"/> is.</summary>
    public static readonly SpringSpec FeedbackSoftOpacity = SpringSpec.Decay(0.025);

    /// <summary>Every colour, the window's own included, moves to a new theme together on this, with no bounce.</summary>
    public static readonly SpringSpec ThemeFade = new(0.3, 0);

    /// <summary>
    /// <see cref="MotionMode.Full"/> (the default): every change to an element's bounds or paint springs, on the
    /// theme's spring or an <c>Animate</c> one, what comes into a parent on screen fades in, what goes fades out
    /// where it was, and a theme change fades; an element inherits this from its parent, <c>Snap</c> turning it
    /// off for a subtree and <c>Animate</c> back on. <see cref="MotionMode.Off"/>: only elements with
    /// <c>Animate</c> move. Either way an element's first frame, a window resize, a virtualised list's rows as
    /// it scrolls, what follows the pointer (a drag preview, all a held <c>OnDrag</c>, slider or column edge
    /// changes) and what typing reflows are placed at once, and reduced motion snaps all. A drag and drop is
    /// not a hold: what it moves aside springs.
    /// </summary>
    public MotionMode Motion { get; set; } = MotionMode.Full;

    private struct Node
    {
        public long Key;
        public int Parent;
        public int FirstChild;
        public int NextSibling;
        public uint Generation;
        public bool Alive;
        public bool IsNew;
        public int MorphFrom;           // 1 + index in _morphFrom this update when it starts from a morph source
        public int ReplacedBy;          // 1 + the node that took its key this update (a button that became a spinner)
        public bool ReplacerLoops;      //   and whether that one loops
        public uint MorphGeneration;    // == _generation: this update it (or an ancestor) morphs, its contents
        public Vector2 MorphShift;      //   start shifted by this (the source's corner less its own)
        public SpringSpec MorphSpec;
        public RectF MorphSource;       //   the rect it morphs from, when it is the element that replaces another
        public int RowIndex;            // a virtual list's row: its index when last described
        public uint EnterGeneration;    // == _generation: it comes into a list whose rows move, from EnterShift off its place
        public float EnterShift;
        public bool EnterFades;         //   and fades in (it was inserted, not carried in from past the window)
        public bool Appears;            // new under a parent already shown, with motion: fades in where layout puts it
        public bool MeasureDirty;
        public bool ArrangeDirty;
        public bool HasClick;
        public bool Animated;           // effective: moves on Spring (the default, an Animate(), unless a Snap())
        public bool OwnSpring;          // Spring comes from an Animate() on it or an ancestor, not the theme
        public SpringSpec Spring;       // effective spring
        public LayoutStyle Layout;
        public PaintStyle Paint;
        public Vector2 Measured;        // base size from content / fixed sizes
        public RectF Rect;              // arranged, absolute, logical px
        public bool HasRect;
        public RectF SentRect;
        public bool HasSentRect;
        public int SentOrder;
        public bool HasSentPaint;
        public ColorF SentFill;
        public ColorF SentBorderColor;
        public float SentBorderWidth;
        public Vector4 SentBorderSides;
        public BorderLine SentBorderLine;
        public float SentRadius;
        public float SentOpacity;
        public BoxShadow SentShadow;
        public GradientKind SentGradient;
        public ColorF SentGradientTo;
        public float SentGradientAngle;
        public float SentStripeWidth;
        public bool SentIsGlass;
        public GlassStyle SentGlass;
        public ColorF SentGlassText;
        public float SentLiquidBlend;
        public int SentLiquidGroup;     // visual id of the liquid group it was sent as a member of
        public bool HasText;
        public int TextVersion;         // bumped whenever the shaped layout changes
        public bool HasSentText;
        public int SentTextVersion;
        public Vector4 SentTextBox;     // content origin (relative to the visual) and size
        public bool HasSentTextColor;
        public ColorF SentTextColor;
        public int SentClip;            // node index of the clip ancestor last sent (-1 = none)
        public bool HasSentExtent;
        public Vector2 SentExtent;
        public float SentScrollbar;
        public long Path;               // identity path, as the builder computes it
        public bool Virtual;            // a Virtualize() list: children are rows VFirst.. at a fixed stride
        public int VCount;
        public float VRowHeight;
        public int[]? VHeaders;         // VirtualHeaders(): the tree's own copy, ascending
        public int VHeaderCount;
        public float VHeaderHeight;
        public int VFirst, VEnd;        // the window the last description realised
        public ListRows? VRows;         // Virtualize(rows, edges): rows of their own heights, measured as they're laid out
        public int VRowsVersion;        // its Version as last laid out
        public long ShiftedUntil;       // a snapshot frame: offsets presented before it may not have the last shift yet
        public bool SentStick;          // StickToEnd() as last sent with the extent
        public bool RevealGroup;        // has ShowOnHover elements below it that it shows while hovered
        public bool HasSharers;         // has SharesHover elements below it that follow its hover and press
        public bool VRowsSwapped;       // another ListRows took the list over (another chat): put it back where it was read
        public float ScrollY;           // presented scroll offset, from the snapshot
        public bool ShowsPlaceholder;   // a text field showing its placeholder (dimmed, caret at 0)
        public bool Spellcheck;         // a text field or rich editor whose words are checked
        public int SpellHash;           // the squiggles sent on this text's visual (0: none)
        public int MatchHash;           // the find highlights sent on this text's visual (0: none)
        public int FindKey;             // a rich editor: the matches and blocks its highlights were last sent for
        public long FindShown;          // a rich editor: the current match last scrolled into view (its find version and start)
        public bool FindRoot;           // a rich editor listed in _findRoots
        public int FindPass;            // the find pass that last visited this root (drops a root listed twice)
        public int SpellKey;            // a spellchecked root: the state its marks were last brought up to
        public int SpellPass;           // the spelling pass that last visited this root (drops a root listed twice)
        public float EditScrollX;       // a single-line field's horizontal scroll, keeping the caret in view
        public float WrapAt;            // a wrapping container: the line length it was last arranged to (0: not yet)
        public float WrapCross;         // and the depth of its lines measured at that length
        public bool HasSentCaret;       // caret + decorations sent for the current focus
        public Vector3 SentCaret;
        public bool HasRichLink;       // a rich-text editor given a link message
        public int SentEditVersion, SentEditTextVersion;
        public Vector4 SentEditBox;
        public bool Overlay;            // a popup: placed against its anchor after layout, ordered last, unclipped
        public PopupPlacement Placement;
        public bool MatchAnchorWidth;
        public int AnchorNode;          // explicit anchor node (-1 = the parent)
        public bool HasDismiss;
        public bool SentUnclipped;
        public bool SentPassThrough;
        public int SentScrollFollow;    // visual id of the scroller this one's children follow sideways (a table's header)
        public bool AlphaGroup;     // has had an opacity other than 1: its children are placed under it to inherit it
        public bool TransformGroup; // has had a transform: its children are placed under it to be drawn through it
        public Transform2D SentTransform;
        public Role Role;               // as described (None = worked out when the semantic tree is read)
        public bool Checked;
        public Roving Roving;
        public SelectPart SelectPart;
        public int OptionIndex;
        public bool TabIndicator;       // a tab list's underline: placed under the selected tab by layout
        public bool Droplet;            // a tab list whose indicator covers the selected tab, as a segmented control's
        public bool RingsFocus;         // draws the focus ring of the text field directly inside it
        public bool NoFocusRing;        // its focus shows another way (a caret)
        public Transition Transition;   // how it replaces the element with the same morph key
        public bool GrowCapped;         // arrange scratch: its share would pass its max (or fall short of its min), so it takes CappedAt and the rest share what is left
        public float CappedAt;
        public MenuPart MenuPart;
        public bool Expanded;           // a menu title or submenu item whose menu is open
        public bool IsDefault;          // the button Enter presses in its dialog
        public bool Invalid;            // a field whose value is wrong (Error, Field)
        public bool Busy;               // what it holds is still loading
        public bool Scrim;              // a dialog's scrim: placed over the whole window
        public bool Modal;              // a dialog: centred in the window; holds the keyboard and the pointer
        public float DialogTop;         // a dialog placed this far from the window's top; 0 in the middle
        public Vector4 SentLoop;        // the looping motion last sent (SetLoop)
        public bool HasProgress;
        public float Progress;          // 0..1, or -1: indeterminate
        public bool OwnDisabled;        // Disabled() on this element (dimmed)
        public bool Disabled;           // effective: its own or an ancestor's
        public bool Inert;              // inside a shut expander (or another Inert element): no input, not in the semantic tree
        public int SentImageId;
        public ImageFit SentFit;
        public ImageState SentImageState;
        public int SentPathId;
        public int SentPlotId, SentPlotVersion; // a Plot's series and its version when last sent
        public float SentPlotWidth, SentPlotArea;
        public Vector2 PathSize;        // an Icon's view box size: its natural size in logical px
        public float AspectAt;          // the width an image or icon with an auto height was last given: its height follows it
        public bool HasContextMenu;
        public bool HasChange;
        public KeyChord Shortcut;
        public bool HasPoint;           // a popup at Point (window px) instead of beside its anchor
        public Vector2 Point;
        public bool Follow;             // a drag preview: at Point, clamped without flipping, never hit
        public bool Draggable;
        public WindowPart WindowPart;   // WindowDrag() or a caption button
        public DragAxis DragAxis;
        public bool DropGap;
        public bool HasInput;           // _inputs[n] holds handlers or screen-reader values
        public long Payload;
        public bool HasDrop;
        public bool HasResize;
        public Vector2 ReportedSize; // the size last sent with OnResize
        public bool HasFileDrop;
        public bool IsParagraph;        // its children are spans: their text is laid out as its own
        public bool IsSpan;             // a run of its parent paragraph: gets that paragraph's glyphs for its characters
        public int SpanStart, SpanEnd;  // a span's characters in its paragraph's text
        public TextDecoration Decoration;
        public bool Selectable;
        public int SelA, SelB;          // the part of the text selection in this text node
        public bool SelMore;            // the selection runs on past its end (a sliver shows the break)
        public uint SelStamp;
        public int GridColumns, GridRows;  // a grid's tracks as described (in _gridTracks: columns, then rows)
        public int GridColumnsN, GridRowsN; // and as placed, with the implicit ones its children needed
        public int CellColumn, CellRow;     // a grid child's cell, 0-based, as placed
        public ControlPart Part;            // a splitter, tree or table part (its state is in _controls)
        public bool Masked;                 // a password's text: shown as dots, not copied
        public float SplitPosition;         // a Split: the position it was described with
    }

    private readonly record struct NodeKey(int Parent, long Key);

    private readonly ICompositorSink _sink;
    private readonly Dictionary<NodeKey, int> _byKey = new(256);

    /// <summary>
    /// Sibling elements seen with a key an earlier sibling already used, since the tree was created. They
    /// are kept (with a derived key) rather than failing the update; the first is reported once on stderr.
    /// </summary>
    public int DuplicateKeys { get; private set; }

    // An element the app made without a Key() is known by the line that made it, and among elements from that line by
    // which one it is: one shown or hidden above it (an error, a bar) doesn't move it to another's place. A control's
    // own parts, which have no line, go by position. A key from a line has bit 61 set and the top two clear, so it
    // meets neither a position nor a Key().
    private void CallSiteKeys(ElementDesc<TMsg>[] items, int first)
    {
        if (_callSiteKeys.Length < items.Length) Array.Resize(ref _callSiteKeys, Math.Max(items.Length, _callSiteKeys.Length * 2));
        int sites = 0;
        for (int dc = first; dc >= 0; dc = items[dc].NextSibling)
        {
            if (items[dc].HasKey || items[dc].SourceFile is not { } file) continue;
            long site = ((long)RuntimeHelpers.GetHashCode(file) << 24) ^ items[dc].SourceLine;
            int seen = 0;
            while (seen < sites && _sites[seen] != site) seen++;
            if (seen == sites)
            {
                if (sites == _sites.Length) { Array.Resize(ref _sites, sites * 2); Array.Resize(ref _siteCounts, sites * 2); }
                _sites[sites] = site;
                _siteCounts[sites++] = 0;
            }
            long mixed = ElementPath.Mix(site, _siteCounts[seen]++);
            _callSiteKeys[dc] = (1L << 61) | (mixed & ((1L << 61) - 1));
        }
    }
    private long[] _callSiteKeys = new long[256];
    private long[] _sites = new long[16];
    private int[] _siteCounts = new int[16];

    private long ResolveDuplicateKey(int parent, long key)
    {
        if (DuplicateKeys++ == 0)
            Console.Error.WriteLine($"gpu-cs: duplicate element key {key} among siblings (parent visual {parent + 1}); later ones get derived keys and lose state when the order changes. Give siblings distinct Key()s.");
        for (long d = 1; ; d++)
        {
            long candidate = ElementPath.Mix(key, unchecked((long)0x9E3779B97F4A7C15UL * d));
            if (!_byKey.TryGetValue(new NodeKey(parent, candidate), out int other) || _nodes[other].Generation != _generation)
                return candidate;
        }
    }
    private readonly Dictionary<long, int> _virtualByPath = new(4);
    private Node[] _nodes = new Node[256];
    private TMsg[] _clicks = new TMsg[256];
    private int _highWater;
    private int[] _free = new int[64];
    private int _freeCount;
    private int[] _scratch = new int[256];
    private int _scratchTop;
    private uint _generation;
    private double _now;
    private bool _animateLayout;
    private bool _orderDirty;
    private int _hovered = -1;
    private int _pressed = -1;
    private int _focused = -1;
    private bool _hoverHandover, _revealHandover; // the last hover or reveal change went from one element straight to another
    private int _revealGroup = -1;      // the element under the pointer that shows its ShowOnHover elements
    private TextLayout?[] _texts = new TextLayout?[256];
    // Layouts of removed elements, for the next label: a slot that only ever held boxes would otherwise
    // allocate one the first time it holds text, which a long-running list does for a long time.
    private TextLayout[] _spareTexts = new TextLayout[16];
    private int _spareTextCount;
    private TextEditor?[] _editors = new TextEditor?[256];
    private TMsg[] _dismiss = new TMsg[256];
    private TMsg[] _contextMenus = new TMsg[256];
    private TMsg[] _changes = new TMsg[256];
    private TMsg[] _drops = new TMsg[256];
    private TMsg[] _resizes = new TMsg[256];
    private TMsg[] _fileDrops = new TMsg[256];
    private string?[] _tooltips = new string?[256];
    private SelectState?[] _selects = new SelectState?[256];
    private object?[] _controls = new object?[256]; // a splitter's, tree's or table's state, on each of its parts
    private string?[] _labels = new string?[256];
    private SourceRef[] _sources = new SourceRef[256]; // the app's line that described each element (for the inspector)
    private ImageSource?[] _images = new ImageSource?[256];
    private A11y[] _a11y = new A11y[256]; // relations and description: read only when semantics are built

    private struct A11y
    {
        public long LabelledBy, DescribedBy;
        public string? Description;
        public bool LabelIsFallback;
    }
    private int[] _overlays = new int[8];
    private int _overlayCount;
    private LayoutGlyph[] _placed = new LayoutGlyph[256];
    private int[]? _lineEnds = new int[16];
    private int[] _runCounts = new int[16], _runOrder = new int[256], _glyphRun = new int[256];
    private TextRun[] _runScratch = new TextRun[16];
    private int _paragraphStart;    // the paragraph being reconciled: its text's start in the description's chars
    private char[] _chars = [];
    private Track[] _uiTracks = [];
    private InputDesc<TMsg>[] _uiInputs = [];
    private InputDesc<TMsg>[] _inputs = new InputDesc<TMsg>[256]; // custom controls' handlers and values (Node.HasInput)
    private Track[]?[] _gridTracks = new Track[]?[256]; // a grid's tracks (kept with the slot, reused)
    private float[]?[] _gridSizes = new float[]?[256];  // a grid's base track sizes, then column and row offsets
    private bool[] _occupied = new bool[64];             // grid placement scratch

    // The theme of the last Update (ui.Theme): the focus ring, disabled opacity, and the window's own colours.
    private Theme _theme = Theme.Dark;
    private bool _themeSent;
    private bool _snapPaint, _themeFade, _typed;

    /// <summary>
    /// What was last presented (set by the host). Popups use it to place themselves against where
    /// their anchor is on screen; without it they assume nothing is scrolled.
    /// </summary>
    public PresentationSnapshot? Snapshot { get; set; }

    /// <summary>Shapes text elements; without one they measure as empty.</summary>
    public ITextShaper? Shaper { get; set; }

    public ElementTree(ICompositorSink sink)
    {
        _sink = sink;
        CreateNode(parent: -1, key: 0); // root = node 0
        _nodes[0].Path = ElementPath.Root;
    }

    /// <summary>Lets <paramref name="ui"/> ask this tree which rows of each virtualised list to describe.</summary>
    public void Attach(Ui<TMsg> ui)
    {
        ui.Windows = this;
        _ui = ui;
    }

    private Ui<TMsg>? _ui;

    /// <summary>Device pixels per logical pixel; bounds are snapped to this grid for crisp edges.</summary>
    public float PixelScale { get; set; } = 1;

    public int NodeCount { get; private set; }

    /// <summary>Nodes re-measured / re-arranged and commands sent by the last operation (for tests and profiling).</summary>
    public int LastMeasured { get; private set; }
    public int LastArranged { get; private set; }
    public int LastCommands { get; private set; }

    public const int RootVisualId = 1;

    private const int MaxLayoutPasses = 3;
    private bool _layoutAgain;

    /// <summary>Extra layout passes caused by text re-wrapping (total since creation; tests and profiling).</summary>
    public int LayoutPasses { get; private set; }

    /// <summary>
    /// Reconciles <paramref name="ui"/> into the tree and lays it out. With <paramref name="animate"/>
    /// false (e.g. window resize) every change snaps regardless of <c>Animate()</c>.
    /// </summary>
    private readonly List<int> _revealNew = [];

    public void Update(Ui<TMsg> ui, double now, bool animate = true)
    {
        ui.Finish();
        _now = now;
        _animateLayout = animate;
        LastCommands = LastMeasured = LastArranged = 0;
        _generation++;
        _nodes[0].Generation = _generation;
        _chars = ui.Chars;
        _uiTracks = ui.Tracks;
        _uiInputs = ui.Inputs;
        _overlayCount = 0;
        _toastStack = -1;
        bool firstTheme = !_themeSent;
        bool themeChanged = firstTheme || !ReferenceEquals(ui.Theme, _theme);
        // A new theme fades every colour together on one timing (or switches in one frame without motion).
        _themeFade = themeChanged && !firstTheme && Motion == MotionMode.Full && animate;
        _snapPaint = themeChanged && !_themeFade;
        if (themeChanged) SendTheme(ui.Theme);

        // What the pointer drags follows it: the default spring would lag behind.
        // What the pointer drags and what typing reflows follow the hand at once.
        bool defaultMotion = Motion == MotionMode.Full && !PointerHolds && !_typed;
        Reconcile(ui.Items, 0, 0, parentAnimated: defaultMotion, parentOwn: false, parentSpring: ui.Theme.Spring, clipAncestor: -1, parentDisabled: false, parentInert: false);
        if (_morphFromCount > 0 || _morphToCount > 0) ResolveMorphs();
        DropDisabledInteraction();
        RestoreListFocus();
        SyncToasts();
        if (themeChanged) RepaintAll();
        bool typed = _typed;
        _snapPaint = _themeFade = _typed = false;

        // Wrapping text is measured at its unwrapped width, then re-broken at the width it is
        // arranged to. When that changes a label's height, layout runs again (bounded: heights only
        // depend on widths, which the second pass leaves unchanged).
        for (int pass = 0; pass < MaxLayoutPasses; pass++)
        {
            _layoutAgain = false;
            Vector2 size = Measure(0);
            Arrange(0, new RectF(0, 0, size.X, size.Y));
            ArrangeOverlays();
            if (!_layoutAgain) break;
            LayoutPasses++;
        }
        if (_orderDirty) AssignOrder();
        foreach (int r in _revealNew)
            if (_nodes[r].Alive) RevealInScroller(r);
        _revealNew.Clear();
        TrackMenus();
        ApplyPendingDay();
        ApplyPendingEdge();
        ApplyOrphanFocus();
        CollectNoHit();
        if (_focused >= 0 && _editors[_focused] != null) SyncEditor(_focused);
        _richGeneration++;
        if (_focused >= 0 && _nodes[_focused].Part == ControlPart.RichText) SyncRich(_focused);
        SyncSpelling(typed, force: true);
        SyncFind();
        ValidateSelection();
        _semanticChanges++;
        FinishReplacements();
        _morphFromCount = 0;
    }

    // Pairs elements that went with those that came under the same morph key. Runs after reconciling, when
    // every removal of this update is known, and before layout places the new ones (SyncBounds starts them
    // at their source). A source's contents fade out as a ghost; its box is hidden, the new element draws it.
    private void ResolveMorphs()
    {
        for (int t = 0; t < _morphToCount; t++)
        {
            int n = _morphTo[t];
            ref Node node = ref _nodes[n];
            if (!node.Alive) continue;
            int si = -1;
            for (int s = 0; s < _morphFromCount; s++)
                if (!_morphFrom[s].Matched && _morphFrom[s].Key == node.Paint.Morph) { si = s; break; }
            if (si < 0) continue;
            ref MorphSource src = ref _morphFrom[si];
            src.Matched = true;
            if (node.Transition.Kind != TransitionKind.Morph)
            {
                src.Transitioned = true;
                src.By = node.Transition;
                Enter(n, node.Transition, src.Rect);
                continue;
            }
            node.MorphFrom = si + 1;
            SpringSpec spec = node.OwnSpring ? node.Spring : MorphSpring;
            Send(CompositorCommand.Set(n + 1, VisualProperty.Fill, src.Fill.ToVector4(), _now));
            Send(CompositorCommand.Animate(n + 1, VisualProperty.Fill, node.SentFill.ToVector4(), spec, _now));
            Send(CompositorCommand.Set(n + 1, VisualProperty.CornerRadius, new Vector4(src.Radius, 0, 0, 0), _now));
            Send(CompositorCommand.Animate(n + 1, VisualProperty.CornerRadius, new Vector4(node.SentRadius, 0, 0, 0), spec, _now));
            if (node.HasSentTextColor) FadeIn(n, VisualProperty.TextColor, node.SentTextColor.ToVector4());
            for (int c = node.FirstChild; c >= 0; c = _nodes[c].NextSibling)
                if (_nodes[c].HasSentPaint) FadeIn(c, VisualProperty.Opacity, new Vector4(_nodes[c].SentOpacity, 0, 0, 0));
        }
        _morphToCount = 0;
        for (int s = 0; s < _morphFromCount; s++)
        {
            int n = _morphFrom[s].Node;
            if (_morphFrom[s].Replacer != 0) continue; // after layout, when its replacement's place is known
            if (_morphFrom[s].Transitioned) Leave(n, _morphFrom[s].By, _morphFrom[s].Rect);
            else if (_morphFrom[s].Matched)
            {
                Send(CompositorCommand.Set(n + 1, VisualProperty.Fill, default, _now));
                Send(CompositorCommand.Set(n + 1, VisualProperty.BorderWidth, default, _now));
                Send(CompositorCommand.Set(n + 1, VisualProperty.ShadowColor, default, _now));
                Send(CompositorCommand.Set(n + 1, VisualProperty.GradientColor, default, _now));
                if (_nodes[n].SentIsGlass) Send(CompositorCommand.Set(n + 1, VisualProperty.GlassLook, default, _now));
                RetireSubtree(n); // the removals below then miss
            }
            RemoveSubtree(n);
        }
    }

    // A transition: the element that came starts offset, scaled or clear, and springs to its place; the one that
    // went (with all it places, as its subtree is a group) leaves the other way under a ghost id.
    private void Enter(int n, in Transition t, RectF rect)
    {
        if (t.Kind == TransitionKind.None) return;
        SpringSpec spec = t.SpringOrDefault;
        Vector4 from = TransitionPose(t, rect, entering: true);
        if (from != IdentityPose)
        {
            Send(CompositorCommand.Set(n + 1, VisualProperty.Transform, from, _now));
            Send(CompositorCommand.Animate(n + 1, VisualProperty.Transform, new Vector4(0, 0, 1, 1), spec, _now));
        }
        if (t.Kind != TransitionKind.Push)
        {
            Send(CompositorCommand.Set(n + 1, VisualProperty.Opacity, default, _now));
            Send(CompositorCommand.Animate(n + 1, VisualProperty.Opacity, new Vector4(_nodes[n].SentOpacity, 0, 0, 0), spec, _now));
        }
    }

    private void Leave(int n, in Transition t, RectF rect)
    {
        SpringSpec spec = t.SpringOrDefault;
        if (t.Kind != TransitionKind.None)
        {
            Vector4 to = TransitionPose(t, rect, entering: false);
            if (to != IdentityPose) Send(CompositorCommand.Animate(n + 1, VisualProperty.Transform, to, spec, _now));
        }
        // The old one fades quicker than the new one comes, so the two aren't half there together for long.
        SpringSpec fade = t.Kind == TransitionKind.None ? default : new SpringSpec(spec.Duration * LeaveFade, 0);
        Send(CompositorCommand.Retire(n + 1, _now, fade, fadeOut: t.Kind != TransitionKind.Push));
        for (int c = _nodes[n].FirstChild; c >= 0; c = _nodes[c].NextSibling) RetireSubtree(c); // any it doesn't place
    }

    private static readonly Vector4 IdentityPose = new(0, 0, 1, 1);

    /// <summary>
    /// The share of its spring a row leaving a list fades out over: quickly, as it draws above the row it tucks under.
    /// </summary>
    public const double RowLeaveFade = 0.4;

    /// <summary>The share of a transition's spring the element that leaves fades out over.</summary>
    public const double LeaveFade = 0.6;

    // Where an element entering starts, or one leaving ends: translate x, y and scale x, y.
    private static Vector4 TransitionPose(in Transition t, RectF rect, bool entering)
    {
        float sign = entering ? 1 : -1;
        switch (t.Kind)
        {
            case TransitionKind.Slide:
            case TransitionKind.Push:
                float d = t.Kind == TransitionKind.Slide ? (t.Distance > 0 ? t.Distance : Transition.SlideDistance) : 0;
                float dx = t.Kind == TransitionKind.Push ? rect.Width : d, dy = t.Kind == TransitionKind.Push ? rect.Height : d;
                return t.From switch
                {
                    TransitionEdge.Right => new Vector4(sign * dx, 0, 1, 1),
                    TransitionEdge.Left => new Vector4(-sign * dx, 0, 1, 1),
                    TransitionEdge.Bottom => new Vector4(0, sign * dy, 1, 1),
                    _ => new Vector4(0, -sign * dy, 1, 1),
                };
            case TransitionKind.Zoom:
                // Inward: the new one grows from smaller, the old one grows on past its size; outward, both shrink.
                float s = 1 + (t.Inward ? -sign : sign) * Transition.ZoomScale;
                return new Vector4(0, 0, s, s);
            default:
                return new Vector4(0, 0, 1, 1);
        }
    }

    // A row coming into a list whose rows move. After a row that stayed, it is carried in as far as that row moves
    // (rows realised at the window's end as the rows above close); otherwise it was inserted, and starts tucked under
    // the row before its run and fades in.
    private void EnterRow(int list, int cn, int row, ref float carried, ref int run)
    {
        ref Node r = ref _nodes[cn];
        if (!r.IsNew)
        {
            carried = r.HasSentRect ? RowTop(ref _nodes[list], r.RowIndex) - RowTop(ref _nodes[list], row) : 0;
            run = -1;
            return;
        }
        r.EnterGeneration = _generation;
        if (carried != 0)
        {
            r.EnterShift = carried;
            r.EnterFades = false;
            return;
        }
        if (run < 0) run = row;
        float stride = _nodes[list].VRowHeight + _nodes[list].Layout.Gap;
        r.EnterShift = RowTop(ref _nodes[list], run) - stride - RowTop(ref _nodes[list], row);
        r.EnterFades = true;
    }

    // A row going from a list whose rows move: it and all it places slide by dy and fade out under ghost ids.
    private void LeaveRow(int n, float dy, in SpringSpec spring)
    {
        ref Node node = ref _nodes[n];
        if (node.HasSentRect)
        {
            RectF r = node.SentRect;
            Send(CompositorCommand.Animate(n + 1, VisualProperty.Bounds, new Vector4(r.X, r.Y + dy, r.Width, r.Height), spring, _now));
        }
        Send(CompositorCommand.Retire(n + 1, _now, new SpringSpec(spring.Duration * RowLeaveFade, 0), fadeOut: true));
        for (int c = node.FirstChild; c >= 0; c = _nodes[c].NextSibling) LeaveRow(c, dy, spring);
    }

    // What goes from a parent still on screen fades out where it was, as what appears fades in (Appears), when it
    // and its parent move: not a popup (its own fade), a virtual list's row (LeaveRow) or what typing or a hold took.
    private bool Disappears(int n, int parent)
    {
        ref Node node = ref _nodes[n];
        return node.Animated && _animateLayout && node.HasSentRect && node.HasSentPaint && !node.Overlay
            && _nodes[parent].Animated && _nodes[parent].HasSentRect && !_nodes[parent].Virtual;
    }

    private void FadeOutSubtree(int n, in SpringSpec fade)
    {
        Send(CompositorCommand.Retire(n + 1, _now, fade, fadeOut: true));
        for (int c = _nodes[n].FirstChild; c >= 0; c = _nodes[c].NextSibling) FadeOutSubtree(c, fade);
    }

    // Each visual fades out under a ghost id (a retire takes along only what the visual clips, so each is sent).
    private void RetireSubtree(int n)
    {
        Send(CompositorCommand.Retire(n + 1, _now));
        for (int c = _nodes[n].FirstChild; c >= 0; c = _nodes[c].NextSibling) RetireSubtree(c);
    }

    // From clear to the value: a fade, at once with the morph.
    private void FadeIn(int n, VisualProperty property, Vector4 value)
    {
        Vector4 from = property == VisualProperty.Opacity ? default : value with { W = 0 };
        Send(CompositorCommand.Set(n + 1, property, from, _now));
        Send(CompositorCommand.Animate(n + 1, property, value, MorphFade, _now));
    }

    // The window's background, selection and scrollbar colours come from the theme, sent on the first update and
    // whenever it changes (an app that calls SetBackground itself should do so after that).
    private void SendTheme(Theme theme)
    {
        _theme = theme;
        _themeSent = true;
        SpringSpec fade = _themeFade ? ThemeFade : default;
        Send(CompositorCommand.Background(theme.Background, _now, fade));
        Send(CompositorCommand.Chrome(ChromeColor.Selection, theme.Selection, _now, fade));
        Send(CompositorCommand.Chrome(ChromeColor.Scrollbar, theme.Scrollbar, _now, fade));
        Send(CompositorCommand.Chrome(ChromeColor.ScrollbarActive, theme.ScrollbarActive, _now, fade));
        Send(CompositorCommand.Chrome(ChromeColor.SpellError, theme.SpellError.A > 0 ? theme.SpellError : theme.Error, _now, fade));
        Send(CompositorCommand.Chrome(ChromeColor.Match, theme.Match.A > 0 ? theme.Match : theme.Warning with { A = 0.3f }, _now, fade));
        Send(CompositorCommand.Chrome(ChromeColor.WindowText, theme.Text, _now, fade));
    }

    // After a theme switch: the focus ring and disabled opacity are the tree's, not the description's, so every
    // painted node is checked (SyncPaint sends only what differs). Runs once per switch.
    private void RepaintAll()
    {
        for (int n = 0; n < _nodes.Length; n++)
            if (_nodes[n].Alive && _nodes[n].HasSentPaint) SyncPaint(n, interaction: false);
    }

    // Reconciliation -----------------------------------------------------------------------------

    private static bool ClipsChildren(in ElementDesc<TMsg> desc) => desc.Overlay || desc.Layout.Clip || desc.Layout.Scroll != ScrollMode.None;

    private void Reconcile(ElementDesc<TMsg>[] items, int d, int n, bool parentAnimated, bool parentOwn, SpringSpec parentSpring, int clipAncestor, bool parentDisabled, bool parentInert)
    {
        ref ElementDesc<TMsg> desc = ref items[d];
        bool inert = desc.Inert || parentInert;
        bool disabled = desc.Disabled || parentDisabled || inert; // inert takes no input, as disabled does, but isn't dimmed
        // A drag preview follows the pointer, so it and what's in it are placed at once, as Snap does.
        bool snap = desc.Snap || desc.Follow;
        bool own = desc.Animated || (parentOwn && !snap);
        bool animated = own || (parentAnimated && !snap);
        SpringSpec spring = desc.Animated ? desc.Spring : parentSpring;
        bool rowMotion = false;
        int countChange = 0;
        {
            ref Node node = ref _nodes[n];
            if (node.IsNew || !node.Layout.Equals(desc.Layout))
            {
                node.Layout = desc.Layout;
                MarkDirty(n);
            }
            node.Animated = animated;
            node.OwnSpring = own;
            node.Spring = spring;
            // What comes into a parent already on screen fades in, as what moves springs, unless something else
            // brings it: a popup, a morph or transition, a virtual list's rows (EnterRow).
            if (node.IsNew)
                node.Appears = animated && _animateLayout && node.Parent >= 0 && _nodes[node.Parent].HasSentRect
                    && !_nodes[node.Parent].Virtual && !desc.Overlay && desc.Paint.Morph == 0 && desc.Transition.Kind == TransitionKind.Morph;
            node.HasClick = desc.HasClick;
            _clicks[n] = desc.Click;
            if (desc.Input > 0)
            {
                _inputs[n] = _uiInputs[desc.Input - 1];
                node.HasInput = true;
            }
            else if (node.HasInput)
            {
                _inputs[n] = default;
                node.HasInput = false;
            }
            _tooltips[n] = desc.Tooltip;
            _selects[n] = desc.Select;
            _controls[n] = desc.Control;
            node.Part = desc.Part;
            if (desc.Part == ControlPart.RichText) ReconcileRich(n, ref desc);
            if (desc.Part == ControlPart.Toasts) _toastStack = n;
            node.Masked = desc.Masked;
            if (node.SplitPosition != desc.SplitPosition)
            {
                node.SplitPosition = desc.SplitPosition;
                MarkDirty(n);
            }
            node.SelectPart = desc.SelectPart;
            if (!desc.TabIndicator) node.OptionIndex = desc.OptionIndex; // an underline keeps the tab it was under
            if (desc.Label == null && desc.LabelLength > 0)
            {
                // A name formatted this render: a string only when it changed.
                ReadOnlySpan<char> label = _chars.AsSpan(desc.LabelStart, desc.LabelLength);
                if (!label.SequenceEqual(_labels[n])) _labels[n] = new string(label);
            }
            else _labels[n] = desc.Label;
            _sources[n] = new SourceRef(desc.SourceFile, desc.SourceLine, desc.SourceMember);
            _a11y[n] = new A11y { LabelledBy = desc.LabelledBy, DescribedBy = desc.DescribedBy, Description = desc.Description, LabelIsFallback = desc.LabelIsFallback };
            node.Role = desc.Role;
            // A tab list's underline follows its selected tab: a selection change re-lays out the list.
            if (node.Checked != desc.Checked && node.Parent >= 0 && _nodes[node.Parent].Roving is Roving.Tabs or Roving.Segments) MarkDirty(node.Parent);
            node.Checked = desc.Checked;
            node.Roving = desc.Roving;
            node.TabIndicator = desc.TabIndicator;
            if (node.Droplet != desc.Droplet) MarkDirty(n);
            node.Droplet = desc.Droplet;
            node.RingsFocus = desc.RingsFocus;
            node.NoFocusRing = desc.NoFocusRing;
            node.Transition = desc.Transition;
            node.MenuPart = desc.MenuPart;
            node.Expanded = desc.Expanded;
            node.IsDefault = desc.IsDefault;
            node.Invalid = desc.Invalid;
            node.Busy = desc.Busy;
            // An error that comes under a field already shown is scrolled to: it may be below the window's edge.
            if (node.IsNew && desc.RevealOnAppear && node.Parent >= 0 && _nodes[node.Parent].HasSentRect) _revealNew.Add(n);
            node.Scrim = desc.Scrim;
            node.Modal = desc.Modal;
            node.DialogTop = desc.DialogTop;
            node.Disabled = disabled;
            node.Inert = inert;
            node.HasContextMenu = desc.HasContextMenu;
            _contextMenus[n] = desc.ContextMenu;
            node.HasChange = desc.HasChange;
            _changes[n] = desc.Change;
            node.Shortcut = desc.Shortcut;
            node.Draggable = desc.Draggable;
            node.WindowPart = desc.WindowPart;
            node.Payload = desc.Payload;
            node.DragAxis = desc.DragAxis;
            node.DropGap = desc.DropGap;
            node.HasDrop = desc.HasDrop;
            _drops[n] = desc.Drop;
            node.HasResize = desc.HasResize;
            _resizes[n] = desc.Resize;
            node.HasFileDrop = desc.HasFileDrop;
            _fileDrops[n] = desc.FileDrop;
            SyncImage(n, ref desc);
            SyncGridTracks(n, ref desc);
            bool pathToggled = SyncPath(n, ref desc); // an icon is drawn in the text colour
            pathToggled |= SyncPlot(n, ref desc); // and so is a plot
            if (desc.Loop != node.SentLoop)
            {
                node.SentLoop = desc.Loop;
                Send(CompositorCommand.Loop(n + 1, (LoopKind)desc.Loop.X, desc.Loop.Y, _now, desc.Loop.Z, desc.Loop.W));
            }
            node.HasProgress = desc.HasProgress;
            node.Progress = desc.Progress;
            bool overlay = desc.Overlay;
            if (overlay != node.Overlay || (overlay && (node.Placement != desc.Placement || node.MatchAnchorWidth != desc.MatchAnchorWidth
                || node.HasPoint != desc.HasPoint || node.Point != desc.Point || node.Follow != desc.Follow)))
            {
                node.Overlay = overlay;
                node.Placement = desc.Placement;
                node.MatchAnchorWidth = desc.MatchAnchorWidth;
                node.HasPoint = desc.HasPoint;
                node.Point = desc.Point;
                node.Follow = desc.Follow;
                node.ArrangeDirty = true;
                _orderDirty = true;
            }
            node.HasDismiss = desc.HasDismiss;
            _dismiss[n] = desc.Dismiss;
            if (overlay)
            {
                node.AnchorNode = desc.AnchorVisual > 0 ? NodeOf(desc.AnchorVisual) : -1;
                if (_overlayCount == _overlays.Length) Array.Resize(ref _overlays, _overlayCount * 2);
                _overlays[_overlayCount++] = n;
            }
            // A popup keeps its clip ancestor for the scroll offset it moves with, but isn't clipped by it.
            // Opacity other than 1 makes the node a group for good (an animation ending at 1 doesn't re-place
            // the subtree); a group that doesn't clip passes opacity through without clipping.
            if (desc.Paint.Opacity != 1 || desc.Disabled || desc.Paint.ShowOnHover || desc.Paint.HideOnHover || node.Appears)
                node.AlphaGroup = true;
            // A loop moves its subtree too, and so does a transition.
            if (!desc.Paint.Transform.IsIdentity || desc.Loop.X != 0 || desc.Transition.Kind != TransitionKind.Morph) node.TransformGroup = true;
            // A drag preview doesn't clip what it holds: a card scaled up as it lifts keeps its edges.
            bool passThrough = (node.AlphaGroup || node.TransformGroup) && !ClipsChildren(in desc) || desc.Follow;
            if (node.SentClip != clipAncestor || node.SentUnclipped != overlay || node.SentPassThrough != passThrough)
            {
                node.SentClip = clipAncestor;
                node.SentUnclipped = overlay;
                node.SentPassThrough = passThrough;
                Send(CompositorCommand.Clip(n + 1, clipAncestor + 1, _now, unclipped: overlay, passThrough: passThrough));
            }
            if (desc.Virtual)
            {
                // An animated list whose row count changed (a node opened or closed): its rows, keyed by the app's
                // ids, move to their new places; those that come are tucked under the row before them, those that go
                // tuck away. A scroll changes no count, so rows realised by scrolling just appear.
                countChange = desc.VirtualCount - node.VCount;
                ListRows? rows = desc.Control as ListRows;
                // Rows of their own heights don't slide by a stride; a new message can bring its own transition.
                // By default (no Animate of its own) only when the window stayed where it was: a filter that drops a list
                // scrolled deep to a few rows jumps to the new end at once.
                rowMotion = node.Virtual && (own || animated && desc.VirtualFirst == node.VFirst) && _animateLayout && node.HasSentRect
                    && countChange != 0 && rows == null;
                if (!node.Virtual) _virtualByPath[node.Path] = n;
                if (!node.Virtual || node.VCount != desc.VirtualCount || node.VRowHeight != desc.RowHeight || node.VFirst != desc.VirtualFirst
                    || !ReferenceEquals(node.VRows, rows) || rows != null && rows.Version != node.VRowsVersion)
                    MarkDirty(n);
                if (!ReferenceEquals(node.VRows, rows) && rows is { Fresh: false }) node.VRowsSwapped = true;
                node.VRows = rows;
                node.VRowsVersion = rows?.Version ?? 0;
                if (TakeHeaders(ref node, in desc)) MarkDirty(n);
                node.Virtual = true;
                node.VCount = desc.VirtualCount;
                node.VRowHeight = desc.RowHeight;
                node.VFirst = desc.VirtualFirst;
                node.VEnd = desc.VirtualEnd;
            }
            else if (node.Virtual)
            {
                _virtualByPath.Remove(node.Path);
                node.Virtual = false;
                node.VHeaderCount = 0;
                node.VRows = null;
                MarkDirty(n);
            }
            bool textToggled = node.HasText != desc.HasText || node.ShowsPlaceholder != desc.ShowsPlaceholder;
            _editors[n] = desc.Editor;
            node.ShowsPlaceholder = desc.ShowsPlaceholder;
            bool spell = desc.Spellcheck && !desc.Masked && (desc.Editor != null || desc.Part == ControlPart.RichText);
            if (spell != node.Spellcheck) { node.Spellcheck = spell; AddSpellRoot(n); } // on: checked from now; off: its marks go
            if (desc.Part == ControlPart.RichText && !node.FindRoot) { node.FindRoot = true; AddFindRoot(n); }
            if (desc.IsSpan) ReconcileSpan(n, ref desc);
            else if (desc.HasText) ReconcileText(n, items, ref desc);
            else if (node.HasText) ClearText(n);
            if (!desc.IsSpan && node.IsSpan) ClearSpan(n);
            node.Selectable = desc.Selectable;
            bool disabledToggled = node.OwnDisabled != desc.Disabled;
            if (node.IsNew || textToggled || pathToggled || disabledToggled || !node.Paint.Equals(desc.Paint))
            {
                bool isNew = node.IsNew;
                node.Paint = desc.Paint;
                node.OwnDisabled = desc.Disabled;
                if ((node.Paint.ShowOnHover || node.Paint.HideOnHover) && node.Parent >= 0
                    && FindUp(node.Parent, pressable: false) is >= 0 and int group)
                    _nodes[group].RevealGroup = true;
                if (node.Paint.SharesHover && node.Parent >= 0 && FindUp(node.Parent, pressable: false) is >= 0 and int owner)
                    _nodes[owner].HasSharers = true;
                SyncPaint(n, interaction: disabledToggled && !isNew);
                if (isNew && node.Paint.Morph != 0 && _animateLayout) AddMorphTarget(n);
            }
            // A child of a liquid group is one of its shapes.
            int liquidGroup = node.Parent >= 0 && _nodes[node.Parent].Paint.LiquidBlend > 0 ? node.Parent + 1 : 0;
            if (node.SentLiquidBlend != node.Paint.LiquidBlend || node.SentLiquidGroup != liquidGroup)
            {
                Send(CompositorCommand.Set(n + 1, VisualProperty.Liquid,
                    new Vector4(node.Paint.LiquidBlend, BitConverter.Int32BitsToSingle(liquidGroup), 0, 0), _now));
                node.SentLiquidBlend = node.Paint.LiquidBlend;
                node.SentLiquidGroup = liquidGroup;
            }
        }
        int childClip = ClipsChildren(in desc) || _nodes[n].AlphaGroup || _nodes[n].TransformGroup ? n : clipAncestor;

        // Remember the previous child order, then rebuild the child list from the description.
        int oldStart = _scratchTop;
        for (int c = _nodes[n].FirstChild; c >= 0; c = _nodes[c].NextSibling) PushScratch(c);
        int oldEnd = _scratchTop;

        int cursor = oldStart;
        bool orderChanged = false;
        int prev = -1;
        int position = 0;
        float carried = 0; // how far the last row that stayed moves: one that comes after it is carried in with it
        int run = -1;      // the first row of the run being inserted
        CallSiteKeys(items, desc.FirstChild);
        for (int dc = desc.FirstChild; dc >= 0; dc = items[dc].NextSibling, position++)
        {
            long key = items[dc].HasKey ? items[dc].Key : items[dc].SourceFile != null ? _callSiteKeys[dc] : position;
            bool found = _byKey.TryGetValue(new NodeKey(n, key), out int cn);
            if (found && _nodes[cn].Generation == _generation)
            {
                // A key already used by an earlier sibling this update (or a Key() equal to an unkeyed
                // sibling's position). Don't fail the frame: the first keeps the key and this one gets a
                // derived key, stable across updates as long as the sibling order is.
                key = ResolveDuplicateKey(n, key);
                found = _byKey.TryGetValue(new NodeKey(n, key), out cn);
            }
            // An element that starts or stops looping under the same key, a button that becomes a spinner, is a new
            // element: kept, the spinner sprang from the button's box and drew its fill, turned by the spin, a tall
            // tilted pill. The old one shrinks into the new one's box as it fades, and the new one comes in where it
            // is (FinishReplacements). Role alone isn't the test: a password field shown and hidden changes role and
            // keeps its focus.
            int replaced = -1;
            if (found && !_nodes[cn].IsNew && _nodes[cn].SentLoop.X != items[dc].Loop.X)
            {
                _byKey.Remove(new NodeKey(n, key));
                found = false;
                replaced = cn;
            }
            if (!found)
            {
                cn = CreateNode(n, key);
                orderChanged = true;
                if (replaced >= 0)
                {
                    _nodes[replaced].ReplacedBy = cn + 1;
                    _nodes[replaced].ReplacerLoops = items[dc].Loop.X != 0;
                }
            }

            if (!orderChanged)
            {
                if (cursor < oldEnd && _scratch[cursor] == cn) cursor++;
                else orderChanged = true;
            }

            _nodes[cn].Generation = _generation;
            if (_nodes[cn].IsNew) _nodes[cn].Path = ElementPath.Mix(_nodes[n].Path, key);
            if (prev < 0) _nodes[n].FirstChild = cn;
            else _nodes[prev].NextSibling = cn;
            _nodes[cn].NextSibling = -1;
            prev = cn;
            if (desc.Virtual)
            {
                int row = desc.VirtualFirst + position;
                if (rowMotion) EnterRow(n, cn, row, ref carried, ref run);
                _nodes[cn].RowIndex = row;
            }

            // A virtualised list's rows may be matched by slot, so a scroll would slide each one to another row's
            // place: they move by default only when rows came or went (rowMotion), which a scroll never does.
            Reconcile(items, dc, cn, desc.Virtual ? own || rowMotion : animated, own, spring, childClip, disabled, inert);
        }
        if (prev < 0) _nodes[n].FirstChild = -1;
        if (cursor != oldEnd) orderChanged = true;

        int gone = int.MinValue, goneRun = 0; // the last row that went, and the first of its run
        for (int i = oldStart; i < oldEnd; i++)
        {
            int old = _scratch[i];
            if (!_nodes[old].Alive || _nodes[old].Generation == _generation) continue;
            if (rowMotion && _nodes[old].HasSentRect)
            {
                // Rows pushed past the window's end go down with the rest; closed rows tuck under the row before them.
                int row = _nodes[old].RowIndex;
                if (row != gone + 1) goneRun = row;
                gone = row;
                float stride = _nodes[n].VRowHeight + _nodes[n].Layout.Gap;
                float dy = countChange > 0 ? countChange * stride : RowTop(ref _nodes[n], goneRun) - stride - RowTop(ref _nodes[n], row);
                LeaveRow(old, dy, _nodes[old].Spring);
                RemoveSubtree(old);
                continue;
            }
            if (_nodes[old].HasSentRect && _nodes[old].HasSentPaint && _animateLayout && (_nodes[old].Paint.Morph != 0 || _nodes[old].ReplacedBy != 0))
                AddMorphSource(old);
            else
            {
                if (Disappears(old, n)) FadeOutSubtree(old, new SpringSpec(_nodes[old].Spring.Duration * RowLeaveFade, 0));
                RemoveSubtree(old);
            }
        }
        _scratchTop = oldStart;

        if (orderChanged)
        {
            MarkDirty(n);
            _orderDirty = true;
        }
    }

    // Removal of an element with a morph key waits until the update has reconciled everything (ResolveMorphs).
    // It is already out of its parent's children; its slot isn't freed, so no new node can take it meanwhile.
    private void AddMorphSource(int n)
    {
        if (_morphFromCount == _morphFrom.Length) Array.Resize(ref _morphFrom, _morphFromCount * 2);
        ref Node node = ref _nodes[n];
        // Replaced, it is no morph source for others: it goes into what took its key.
        int replacer = node.ReplacedBy;
        _morphFrom[_morphFromCount++] = new MorphSource
        {
            Key = replacer != 0 ? 0 : node.Paint.Morph, Node = n, Rect = node.SentRect, Fill = node.SentFill, Radius = node.SentRadius,
            Matched = replacer != 0, Replacer = replacer,
        };
        // What stopped looping (a spinner that becomes a button again) grows from its box, as a morph does.
        if (replacer != 0 && !node.ReplacerLoops) _nodes[replacer - 1].MorphFrom = _morphFromCount;
    }

    // An element that started or stopped looping under another's key (Reconcile): now that layout has placed the new
    // one, the old one, its box and contents, shrinks or grows into the new one's box and fades as it goes; the new
    // one fades in, a spinner growing from half its size where it turns (the button's own size, turned by its spin,
    // was the tilted pill). A button that comes back has grown from the spinner's box (SyncBounds).
    private void FinishReplacements()
    {
        for (int s = 0; s < _morphFromCount; s++)
        {
            if (_morphFrom[s].Replacer == 0) continue;
            int old = _morphFrom[s].Node, nw = _morphFrom[s].Replacer - 1;
            RectF from = _morphFrom[s].Rect;
            if (_nodes[nw].Alive && _nodes[nw].HasSentRect)
            {
                RectF to = _nodes[nw].SentRect;
                SpringSpec spec = _nodes[nw].OwnSpring ? _nodes[nw].Spring : MorphSpring;
                var pose = new Vector4(to.X + to.Width / 2 - (from.X + from.Width / 2), to.Y + to.Height / 2 - (from.Y + from.Height / 2),
                    from.Width > 0 ? to.Width / from.Width : 1, from.Height > 0 ? to.Height / from.Height : 1);
                Send(CompositorCommand.Animate(old + 1, VisualProperty.Transform, pose, spec, _now));
                Send(CompositorCommand.Retire(old + 1, _now, new SpringSpec(spec.Duration * LeaveFade, 0), fadeOut: true));
                for (int c = _nodes[old].FirstChild; c >= 0; c = _nodes[c].NextSibling) RetireSubtree(c);
                if (_nodes[nw].HasSentPaint)
                {
                    FadeIn(nw, VisualProperty.Opacity, new Vector4(_nodes[nw].SentOpacity, 0, 0, 0));
                    if (_nodes[nw].SentLoop.X != 0)
                    {
                        Send(CompositorCommand.Set(nw + 1, VisualProperty.Transform, new Vector4(0, 0, 0.5f, 0.5f), _now));
                        Send(CompositorCommand.Animate(nw + 1, VisualProperty.Transform, IdentityPose, spec, _now));
                    }
                }
            }
            RemoveSubtree(old);
        }
    }

    private void AddMorphTarget(int n)
    {
        if (_morphToCount == _morphTo.Length) Array.Resize(ref _morphTo, _morphToCount * 2);
        _morphTo[_morphToCount++] = n;
    }

    private int CreateNode(int parent, long key)
    {
        int n;
        if (_freeCount > 0) n = _free[--_freeCount];
        else
        {
            n = _highWater++;
            if (n == _nodes.Length)
            {
                Array.Resize(ref _nodes, n * 2);
                Array.Resize(ref _clicks, n * 2);
                Array.Resize(ref _texts, n * 2);
                Array.Resize(ref _editors, n * 2);
                Array.Resize(ref _richShapes, n * 2);
                Array.Resize(ref _richLinks, n * 2);
                Array.Resize(ref _dismiss, n * 2);
                Array.Resize(ref _contextMenus, n * 2);
                Array.Resize(ref _changes, n * 2);
                Array.Resize(ref _drops, n * 2);
                Array.Resize(ref _resizes, n * 2);
                Array.Resize(ref _fileDrops, n * 2);
                Array.Resize(ref _tooltips, n * 2);
                Array.Resize(ref _inputs, n * 2);
                Array.Resize(ref _selects, n * 2);
                Array.Resize(ref _controls, n * 2);
                Array.Resize(ref _labels, n * 2);
                Array.Resize(ref _sources, n * 2);
                Array.Resize(ref _a11y, n * 2);
                Array.Resize(ref _images, n * 2);
                Array.Resize(ref _gridTracks, n * 2);
                Array.Resize(ref _gridSizes, n * 2);
            }
        }

        ref Node node = ref _nodes[n];
        node = default;
        node.Key = key;
        node.Parent = parent;
        node.FirstChild = node.NextSibling = -1;
        node.SentOrder = -1;
        node.SentClip = -1;
        node.AnchorNode = -1;
        _editors[n] = null;
        _tooltips[n] = null;
        _inputs[n] = default;
        _selects[n] = null;
        _controls[n] = null;
        _labels[n] = null;
        _sources[n] = default;
        _a11y[n] = default;
        _images[n] = null;
        node.Alive = node.IsNew = node.MeasureDirty = node.ArrangeDirty = true;
        if (parent >= 0) _byKey.Add(new NodeKey(parent, key), n);
        NodeCount++;
        Send(CompositorCommand.Create(n + 1, _now));
        return n;
    }

    /// <summary>Popups fade in when they open and out when they close.</summary>
    public bool PopupTransitions { get; set; } = true;

    /// <summary>Fade-in of an opening popup.</summary>
    public static readonly SpringSpec PopupFadeIn = new(0.12);

    /// <summary>Spring a morph moves on when the new element has no <c>Animate</c> of its own.</summary>
    public static readonly SpringSpec MorphSpring = new(0.45, 0.1);

    /// <summary>A tab underline's leading and trailing edges move on its spring's duration times these.</summary>
    public const double StretchLead = 0.6, StretchTrail = 1.3;

    /// <summary>How fast a morph's contents cross-fade.</summary>
    public static readonly SpringSpec MorphFade = new(0.3);

    // Morphs: elements with a morph key that went this update (kept until it ends), and those that came.
    private struct MorphSource
    {
        public long Key;
        public int Node;
        public RectF Rect;
        public ColorF Fill;
        public float Radius;
        public bool Matched;
        public bool Transitioned;       // matched by an element with a transition: it leaves as that says
        public Transition By;
        public int Replacer;            // 1 + the element that took its key and started or stopped looping (FinishReplacements)
    }
    private MorphSource[] _morphFrom = new MorphSource[8];
    private int _morphFromCount;
    private int[] _morphTo = new int[8];
    private int _morphToCount;

    /// <summary>
    /// Sends the image (and its fit) when it, its fit or its loading state changed. A load finishing changes the
    /// natural size, so layout runs again.
    /// </summary>
    /// <summary>Copies a grid's tracks from the pass's arena when they changed (re-laying it out).</summary>
    private void SyncGridTracks(int n, ref ElementDesc<TMsg> desc)
    {
        ref Node node = ref _nodes[n];
        int columns = desc.Layout.Grid ? desc.ColumnCount : 0, rows = desc.Layout.Grid ? desc.RowCount : 0;
        ReadOnlySpan<Track> c = _uiTracks.AsSpan(desc.ColumnStart, columns), r = _uiTracks.AsSpan(desc.RowStart, rows);
        Track[]? held = _gridTracks[n];
        if (node.GridColumns == columns && node.GridRows == rows
            && (columns + rows == 0 || (c.SequenceEqual(held.AsSpan(0, columns)) && r.SequenceEqual(held.AsSpan(columns, rows)))))
            return;
        if (columns + rows > (held?.Length ?? 0)) _gridTracks[n] = held = new Track[Math.Max(8, columns + rows)];
        c.CopyTo(held.AsSpan());
        r.CopyTo(held.AsSpan(columns));
        node.GridColumns = columns;
        node.GridRows = rows;
        MarkDirty(n);
    }

    private void SyncImage(int n, ref ElementDesc<TMsg> desc)
    {
        ref Node node = ref _nodes[n];
        ImageSource? image = desc.Image;
        _images[n] = image;
        int id = image?.Id ?? 0;
        ImageState state = image?.State ?? ImageState.Loading;
        bool changed = id != node.SentImageId || state != node.SentImageState;
        if (!changed && (id == 0 || desc.Fit == node.SentFit)) return;
        if (changed) MarkDirty(n);
        node.SentImageId = id;
        node.SentImageState = state;
        node.SentFit = desc.Fit;
        Send(CompositorCommand.Image(n + 1, id, desc.Fit, (int)state, _now));
    }

    /// <summary>Sends the icon's path when it changed; a new view box size lays out again.</summary>
    /// <returns>Whether it became or stopped being an icon.</returns>
    private bool SyncPath(int n, ref ElementDesc<TMsg> desc)
    {
        ref Node node = ref _nodes[n];
        GpuCs.Imaging.VectorPath? path = desc.IconPath;
        int id = path?.Id ?? 0;
        if (id == node.SentPathId) return false;
        bool toggled = (id == 0) != (node.SentPathId == 0);
        Vector2 size = path == null ? default : new Vector2(path.ViewBox.Width, path.ViewBox.Height);
        if (size != node.PathSize) MarkDirty(n);
        node.PathSize = size;
        node.SentPathId = id;
        Send(CompositorCommand.Path(n + 1, id, _now));
        return toggled;
    }

    /// <summary>Sends a plot's points when its series, its version or its style changed.</summary>
    /// <returns>Whether it became or stopped being a plot.</returns>
    private bool SyncPlot(int n, ref ElementDesc<TMsg> desc)
    {
        ref Node node = ref _nodes[n];
        PlotSeries? series = desc.Plot;
        int id = series?.Id ?? 0;
        if (id == 0 && node.SentPlotId == 0) return false;
        if (id == node.SentPlotId && series!.Version == node.SentPlotVersion && desc.PlotWidth == node.SentPlotWidth
            && desc.PlotArea == node.SentPlotArea) return false;
        bool toggled = (id == 0) != (node.SentPlotId == 0);
        node.SentPlotId = id;
        if (series == null)
        {
            Send(CompositorCommand.Rects(n + 1, 0, _now));
            return toggled;
        }
        node.SentPlotVersion = series.Version;
        node.SentPlotWidth = desc.PlotWidth;
        node.SentPlotArea = desc.PlotArea;
        ReadOnlySpan<float> values = series.Values;
        Send(CompositorCommand.Rects(n + 1, values.Length + 1, _now));
        Send(CompositorCommand.Rect(n + 1, CommandKind.PlotStyle, desc.PlotWidth, desc.PlotArea, 0, 0, _now));
        for (int i = 0; i < values.Length; i++)
            Send(CompositorCommand.Rect(n + 1, CommandKind.PlotPoint, series.XOf(i), series.YOf(values[i]), 0, 0, _now));
        return toggled;
    }

    /// <summary>After an update: a disabled element loses hover, press, focus and any drag in progress.</summary>
    private void DropDisabledInteraction()
    {
        if (_focused >= 0 && _nodes[_focused].Disabled) SetFocus(-1);
        if (_hovered >= 0 && _nodes[_hovered].Disabled) { int h = _hovered; _hovered = -1; SyncInteraction(h); }
        if (_pressed >= 0 && _nodes[_pressed].Disabled) { int p = _pressed; _pressed = -1; SyncInteraction(p); }
        if (_sliding >= 0 && _nodes[_sliding].Disabled) _sliding = -1;
        if (_held >= 0 && _nodes[_held].Disabled) _held = -1;
        if (_selecting >= 0 && _nodes[_selecting].Disabled) _selecting = -1;
    }

    private void RemoveSubtree(int n)
    {
        // A presented popup fades out under ghost ids in the compositor; the removals below then miss.
        if (_nodes[n].Overlay && _nodes[n].HasSentPaint && PopupTransitions) Send(CompositorCommand.Retire(n + 1, _now));
        for (int c = _nodes[n].FirstChild; c >= 0;)
        {
            int next = _nodes[c].NextSibling;
            RemoveSubtree(c);
            c = next;
        }
        ref Node node = ref _nodes[n];
        // Only when the key is still this node's: a morph source is removed late, after its parent may have gone
        // and its slot (and so this key) been taken by another node.
        var nodeKey = new NodeKey(node.Parent, node.Key);
        if (_byKey.TryGetValue(nodeKey, out int owner) && owner == n) _byKey.Remove(nodeKey);
        if (node.Virtual) _virtualByPath.Remove(node.Path);
        node.Virtual = false;
        node.Alive = false;
        node.FirstChild = node.NextSibling = -1;
        if (_hovered == n) _hovered = -1;
        if (_revealGroup == n) _revealGroup = -1;
        node.RevealGroup = false;
        node.HasSharers = false;
        if (_pressed == n) _pressed = -1;
        if (_focused == n)
        {
            _focused = IsListRow(n) && node.Parent >= 0 && _nodes[node.Parent].Alive ? node.Parent : -1; // the list holds it while the row is away
            // A row of a virtual list scrolled out of its window isn't gone: focusing another would scroll back.
            if (_focused < 0 && !(node.Parent >= 0 && _nodes[node.Parent].Virtual)) OrphanFocus(n);
        }
        for (int i = 0; i < _menuDepth; i++)
        {
            if (_menuReturn[i] == n) _menuReturn[i] = -1;
            if (_menuPopup[i] == n) _menuPopup[i] = -1;
        }
        if (_selecting == n) _selecting = -1;
        if (_parkedSelection == n) _parkedSelection = -1;
        if (_sliding == n) _sliding = -1;
        if (_held == n) _held = -1;
        if (_moveOwner == n) _moveOwner = -1;
        if (_tooltipOwner == n) _tooltipOwner = -1;
        if (_dragCandidate == n) _dragCandidate = -1;
        if (_dragTarget == n) _dragTarget = -1;
        if (_autoScroll == n) _autoScroll = -1;
        _editors[n] = null;
        _tooltips[n] = null;
        if (node.HasInput) { _inputs[n] = default; node.HasInput = false; }
        _selects[n] = null;
        _controls[n] = null;
        _images[n] = null;
        ReleaseText(n);
        node.Overlay = false;
        if (_freeCount == _free.Length) Array.Resize(ref _free, _free.Length * 2);
        _free[_freeCount++] = n;
        NodeCount--;
        Send(CompositorCommand.Remove(n + 1, _now));
    }

    private void ReleaseText(int n)
    {
        if (_texts[n] is not { } spare) return;
        if (_spareTextCount == _spareTexts.Length) Array.Resize(ref _spareTexts, _spareTextCount * 2);
        _spareTexts[_spareTextCount++] = spare;
        _texts[n] = null;
    }

    // Best fit among the newest spares: the smallest that holds the text, else the largest. Taking
    // just the top hands a date to a layout that held "Folder", so rows scrolling in grew one recycled
    // layout after another for many passes; matched by size, each kind of text keeps finding a layout
    // that already fits it.
    private TextLayout SpareText(int length)
    {
        if (_spareTextCount == 0) return new TextLayout();
        int best = _spareTextCount - 1, stop = Math.Max(0, _spareTextCount - 32);
        int bestCap = _spareTexts[best].Capacity;
        for (int i = best - 1; i >= stop && bestCap != length; i--)
        {
            int cap = _spareTexts[i].Capacity;
            bool fits = cap >= length, bestFits = bestCap >= length;
            if (fits ? !bestFits || cap < bestCap : !bestFits && cap > bestCap) { best = i; bestCap = cap; }
        }
        // None of those fits: look through the older ones before growing one.
        for (int i = stop - 1; i >= 0 && bestCap < length; i--)
            if (_spareTexts[i].Capacity >= length) { best = i; bestCap = _spareTexts[i].Capacity; }
        TextLayout layout = _spareTexts[best];
        _spareTexts[best] = _spareTexts[--_spareTextCount];
        _spareTexts[_spareTextCount] = null!;
        return layout;
    }

    // A text that outgrows its layout trades it for a spare that holds it, if there is one, and only
    // grows a layout when none does. Best fit hands a short label the smallest spare that holds it; a
    // table cell laid out for a short client name and then given a longer one grew that layout, one cell
    // each time a filter brought the rows back, while larger spares sat unused.
    private bool TradeText(int n, ref TextLayout layout, int length)
    {
        if (layout.Capacity >= length || _spareTextCount == 0) return false;
        TextLayout spare = SpareText(length);
        if (spare.Capacity < length)
        {
            _spareTexts[_spareTextCount++] = spare; // there was room: it just came out
            return false;
        }
        _spareTexts[_spareTextCount++] = layout;
        _texts[n] = layout = spare;
        return true;
    }

    private void MarkDirty(int n)
    {
        // Invariant: a dirty node's ancestors are dirty, so the walk can stop at the first dirty one.
        while (n >= 0 && !_nodes[n].MeasureDirty)
        {
            _nodes[n].MeasureDirty = true;
            _nodes[n].ArrangeDirty = true;
            n = _nodes[n].Parent;
        }
        if (n >= 0) _nodes[n].ArrangeDirty = true;
    }

    // Text ---------------------------------------------------------------------------------------

    private static float WrapWidth(in LayoutStyle l)
    {
        if (l.Width.Kind == SizeKind.Fixed) return MathF.Max(0, l.Width.Value - l.Padding.Horizontal);
        if (l.MaxWidth > 0) return MathF.Max(0, l.MaxWidth - l.Padding.Horizontal);
        return 0;
    }

    /// <summary>
    /// A span has no layout of its own: its paragraph shapes it with the others. A new span, or one whose lines
    /// change, has the paragraph send its glyphs again (a changed run of text re-lays the paragraph out anyway).
    /// </summary>
    private void ReconcileSpan(int n, ref ElementDesc<TMsg> desc)
    {
        ref Node node = ref _nodes[n];
        if (node.HasText) ClearText(n);
        bool changed = node.IsNew || !node.IsSpan || node.Decoration != desc.Decoration;
        node.IsSpan = true;
        node.Decoration = desc.Decoration;
        int parent = node.Parent;
        int start = desc.TextStart - _paragraphStart;
        if (node.SpanStart != start || node.SpanEnd != start + desc.TextLength) changed = true;
        node.SpanStart = start;
        node.SpanEnd = start + desc.TextLength;
        if (changed && parent >= 0)
        {
            _nodes[parent].TextVersion++;
            MarkDirty(parent);
        }
    }

    private void ClearSpan(int n)
    {
        ref Node node = ref _nodes[n];
        node.IsSpan = false;
        if (node.HasSentText) Send(CompositorCommand.Text(n + 1, 0, 0, 0, _now));
        if (node.HasSentText) Send(CompositorCommand.Rects(n + 1, 0, _now));
        node.HasSentText = false;
        node.HasSentTextColor = false;
        MarkDirty(n);
    }

    private void ReconcileText(int n, ElementDesc<TMsg>[] items, ref ElementDesc<TMsg> desc)
    {
        ref Node node = ref _nodes[n];
        if (desc.IsParagraph || node.IsParagraph)
        {
            node.IsParagraph = desc.IsParagraph;
            _paragraphStart = desc.TextStart;
            if (desc.IsParagraph) { ReconcileParagraph(n, items, ref desc); return; }
        }
        node.HasText = true;
        ReadOnlySpan<char> text = _chars.AsSpan(desc.TextStart, desc.TextLength);
        bool fresh = _texts[n] == null; // new, or text again after none: a spare knows nothing of this node
        TextLayout layout = _texts[n] ??= SpareText(text.Length); // per node slot, reused when the slot is
        // Once arranged, the wrap width is the arranged content width (kept by Arrange); before
        // that, the best guess is a fixed or maximum width.
        float wrap = !desc.Text.Wrap ? 0 : fresh || node.IsNew || !node.HasRect ? WrapWidth(desc.Layout) : layout.WrapWidth;
        fresh |= TradeText(n, ref layout, text.Length);
        // Unchanged label: one span compare and a struct compare, no allocation.
        if (Shaper == null)
        {
            layout.KeepText(text); // no fonts: nothing is shaped, but the semantic tree still has the text
            return;
        }
        if (!(node.IsNew || fresh || layout.NeedsLayout(text, desc.Text, wrap))) return;
        layout.Layout(Shaper, text, desc.Text, wrap);
        node.TextVersion++;
        MarkDirty(n);
        node.ArrangeDirty = true;
    }

    /// <summary>A paragraph is laid out like a label, with one style run per span.</summary>
    private void ReconcileParagraph(int n, ElementDesc<TMsg>[] items, ref ElementDesc<TMsg> desc)
    {
        ref Node node = ref _nodes[n];
        node.HasText = true;
        ReadOnlySpan<char> text = _chars.AsSpan(desc.TextStart, desc.TextLength);
        bool fresh = _texts[n] == null;
        TextLayout layout = _texts[n] ??= SpareText(text.Length);
        int runs = 0;
        for (int c = desc.FirstChild; c >= 0; c = items[c].NextSibling)
        {
            if (runs == _runScratch.Length) Array.Resize(ref _runScratch, runs * 2);
            ref ElementDesc<TMsg> span = ref items[c];
            _runScratch[runs++] = new TextRun(
                span.TextStart + span.TextLength - desc.TextStart,
                span.Text.Font,
                span.Text.Size,
                span.Layout.Padding.Left,
                span.Layout.Padding.Right);
        }
        if (runs == 0)
        {
            if (_runScratch.Length == 0) Array.Resize(ref _runScratch, 4);
            _runScratch[runs++] = new TextRun(0, desc.Text.Font, desc.Text.Size);
        }
        ReadOnlySpan<TextRun> runSpan = _runScratch.AsSpan(0, runs);
        float wrap = !desc.Text.Wrap ? 0 : fresh || node.IsNew || !node.HasRect ? WrapWidth(desc.Layout) : layout.WrapWidth;
        fresh |= TradeText(n, ref layout, text.Length);
        if (Shaper == null)
        {
            layout.KeepText(text);
            return;
        }
        if (!(node.IsNew || fresh || layout.NeedsLayout(text, desc.Text, wrap, runSpan))) return;
        layout.Layout(Shaper, text, desc.Text, wrap, runSpan);
        node.TextVersion++;
        MarkDirty(n);
        node.ArrangeDirty = true;
    }

    // A node that no longer shows text gives its layout back, so a long one isn't kept by a box.
    private void ClearText(int n)
    {
        ref Node node = ref _nodes[n];
        node.HasText = false;
        ReleaseText(n);
        MarkDirty(n);
        if (node.HasSentText && (node.SelB > node.SelA || node.SelMore || node.SpellHash != 0 || node.MatchHash != 0)) Send(CompositorCommand.Rects(n + 1, 0, _now));
        node.SpellHash = 0;
        node.MatchHash = 0;
        node.SelA = node.SelB = 0;
        node.SelMore = false;
        if (node.HasSentText) Send(CompositorCommand.Text(n + 1, 0, 0, 0, _now));
        node.HasSentText = false;
        node.HasSentTextColor = false;
    }

    /// <summary>Places shaped glyphs in the arranged content box and sends them if anything changed.</summary>
    private void SyncText(int n)
    {
        ref Node node = ref _nodes[n];
        TextLayout? layout = _texts[n];
        if (!node.HasText || layout == null || Shaper == null) return;
        ref LayoutStyle l = ref node.Layout;
        var box = new Vector4(
            node.Rect.X + l.Padding.Left - node.SentRect.X - node.EditScrollX, node.Rect.Y + l.Padding.Top - node.SentRect.Y,
            MathF.Max(0, node.Rect.Width - l.Padding.Horizontal), MathF.Max(0, node.Rect.Height - l.Padding.Vertical));
        if (node.HasSentText && node.SentTextVersion == node.TextVersion && node.SentTextBox == box) return;
        if (node.IsParagraph)
        {
            SyncParagraph(n, layout, box);
            node.HasSentText = true;
            node.SentTextVersion = node.TextVersion;
            node.SentTextBox = box;
            if (node.SelB > node.SelA || node.SelMore || node.SpellHash != 0 || node.MatchHash != 0) SendSelectRects(n);
            return;
        }

        int count = layout.Place(Shaper, box.Z, box.W, ref _placed);
        TextStyle style = layout.Style;
        Send(CompositorCommand.Text(n + 1, count, style.Font.Value, style.Size, _now, clip: _editors[n] != null));
        for (int i = 0; i < count; i++)
        {
            ref LayoutGlyph g = ref _placed[i];
            Send(CompositorCommand.Glyph(n + 1, g.Glyph, box.X + g.X, box.Y + g.Y, _now));
        }
        node.HasSentText = true;
        node.SentTextVersion = node.TextVersion;
        node.SentTextBox = box;
        if (node.SelB > node.SelA || node.SelMore || node.SpellHash != 0 || node.MatchHash != 0) SendSelectRects(n);
    }

    /// <summary>
    /// Sends a paragraph's glyphs to its spans, each with its own font and size, and each span's pieces of each
    /// line as its box (fill, border, hit area) with its underline and strikethrough. Glyphs that belong to no span
    /// (an ellipsis) stay on the paragraph's own visual. Spans share the paragraph's bounds, so positions are the same.
    /// </summary>
    private void SyncParagraph(int n, TextLayout layout, Vector4 box)
    {
        int count = layout.Place(Shaper!, box.Z, box.W, ref _placed, ref _lineEnds);
        int runs = layout.Runs.Length;
        if (_runCounts.Length < runs + 1) Array.Resize(ref _runCounts, Math.Max(_runCounts.Length * 2, runs + 1));
        if (_runOrder.Length < count) Array.Resize(ref _runOrder, Math.Max(_runOrder.Length * 2, count));
        if (_glyphRun.Length < count) Array.Resize(ref _glyphRun, Math.Max(_glyphRun.Length * 2, count));
        // Bucket the placed glyphs by run (the last bucket: no run), keeping their order.
        Array.Clear(_runCounts, 0, runs + 1);
        for (int i = 0; i < count; i++)
        {
            int r = _placed[i].Cluster < 0 ? runs : layout.RunOf(_placed[i].Cluster);
            _glyphRun[i] = r;
            _runCounts[r]++;
        }
        int sum = 0;
        for (int r = 0; r <= runs; r++) { int c = _runCounts[r]; _runCounts[r] = sum; sum += c; }
        for (int i = 0; i < count; i++) _runOrder[_runCounts[_glyphRun[i]]++] = i;
        // _runCounts[r] is now the end of run r's glyphs in _runOrder.

        float dy = layout.PlaceOffsetY(box.W);
        ReadOnlySpan<TextLine> lines = layout.Lines;
        int k = 0;
        for (int c = _nodes[n].FirstChild; c >= 0; c = _nodes[c].NextSibling, k++)
        {
            ref Node span = ref _nodes[c];
            if (!span.IsSpan) continue;
            int from = k == 0 ? 0 : _runCounts[k - 1], to = k < runs ? _runCounts[k] : from;
            if (k >= runs) from = to;
            TextRun run = k < runs ? layout.Runs[k] : default;
            Send(CompositorCommand.Text(c + 1, to - from, run.Font.Value, run.Size, _now));
            for (int j = from; j < to; j++)
            {
                ref LayoutGlyph g = ref _placed[_runOrder[j]];
                Send(CompositorCommand.Glyph(c + 1, g.Glyph, box.X + g.X, box.Y + g.Y, _now));
            }
            SendSpanRects(c, k, run, count, lines, box, dy);
            span.HasSentText = true;
        }
        int own = runs == 0 ? 0 : _runCounts[runs - 1];
        int ownCount = count - own;
        Send(CompositorCommand.Text(n + 1, ownCount, layout.Style.Font.Value, layout.Style.Size, _now));
        for (int j = own; j < count; j++)
        {
            ref LayoutGlyph g = ref _placed[_runOrder[j]];
            Send(CompositorCommand.Glyph(n + 1, g.Glyph, box.X + g.X, box.Y + g.Y, _now));
        }
    }

    /// <summary>
    /// A span's pieces: on each line, each stretch of consecutive glyphs from its run (right-to-left text inside
    /// left-to-right text can split it) covering the line's height, plus a line under or through each piece.
    /// </summary>
    private void SendSpanRects(int c, int run, TextRun style, int count, ReadOnlySpan<TextLine> lines, Vector4 box, float dy)
    {
        TextDecoration deco = _nodes[c].Decoration;
        DecorationMetrics m = deco != TextDecoration.None ? Shaper!.GetDecorationMetrics(style.Font, style.Size) : default;
        int perPiece = 1 + ((deco & TextDecoration.Underline) != 0 ? 1 : 0) + ((deco & TextDecoration.Strikethrough) != 0 ? 1 : 0);
        // Count first: the compositor reserves the rectangles up front.
        int pieces = 0;
        for (int l = 0, i = 0; l < lines.Length; l++)
        {
            int end = _lineEnds![l];
            bool inPiece = false;
            for (; i < end; i++)
            {
                bool mine = InPiece(i, run, in lines[l]);
                if (mine && !inPiece) pieces++;
                inPiece = mine;
            }
        }
        Send(CompositorCommand.Rects(c + 1, pieces * perPiece, _now));
        if (pieces == 0) return;
        // A padded span is an inline box, as CSS draws one: its fill covers its font's height and its padding, not
        // the line's.
        Edges pad = _nodes[c].Layout.Padding;
        bool inline = pad != default;
        float boxAbove = 0, boxHeight = 0;
        if (inline)
        {
            FontMetrics font = Shaper!.GetMetrics(style.Font, style.Size);
            boxAbove = font.Ascent + pad.Top;
            boxHeight = font.Ascent + font.Descent + pad.Top + pad.Bottom;
        }
        for (int l = 0, i = 0; l < lines.Length; l++)
        {
            int end = _lineEnds![l];
            ref readonly TextLine line = ref lines[l];
            float top = box.Y + dy + line.Top, baseline = box.Y + dy + line.Baseline;
            while (i < end)
            {
                if (!InPiece(i, run, in line)) { i++; continue; }
                // A piece that starts the run starts at its padding, which is before its first glyph.
                bool startsRun = i == 0 || _glyphRun[i - 1] != run;
                float x0 = _placed[i].X - (startsRun ? style.PadStart : 0), x1 = x0 + _placed[i].Advance;
                for (i++; i < end && InPiece(i, run, in line); i++)
                {
                    x0 = MathF.Min(x0, _placed[i].X);
                    x1 = MathF.Max(x1, _placed[i].X + _placed[i].Advance);
                }
                float x = box.X + x0, w = x1 - x0;
                if (inline)
                    Send(CompositorCommand.Rect(c + 1, CommandKind.BoxRect, x, baseline - boxAbove, w, boxHeight, _now));
                else
                    Send(CompositorCommand.Rect(c + 1, CommandKind.BoxRect, x, top, w, line.Height, _now));
                if ((deco & TextDecoration.Underline) != 0)
                    Send(CompositorCommand.Rect(c + 1, CommandKind.LineRect, x, baseline + m.UnderlineOffset - m.UnderlineThickness * 0.5f, w, m.UnderlineThickness, _now));
                if ((deco & TextDecoration.Strikethrough) != 0)
                    Send(CompositorCommand.Rect(c + 1, CommandKind.LineRect, x, baseline + m.StrikeOffset, w, m.StrikeThickness, _now));
            }
        }
    }

    // A placed glyph of this run that isn't the space a line wrapped at (which hangs past the line's end).
    private bool InPiece(int i, int run, in TextLine line) =>
        _glyphRun[i] == run && _placed[i].Cluster < line.CharEnd;

    /// <summary>Shaped layout of a text element (tests, tooling); null if none.</summary>
    public TextLayout? GetTextLayout(int visualId)
    {
        int n = NodeOf(visualId);
        return n >= 0 && _nodes[n].HasText ? _texts[n] : null;
    }

    private void PushScratch(int value)
    {
        if (_scratchTop == _scratch.Length) Array.Resize(ref _scratch, _scratch.Length * 2);
        _scratch[_scratchTop++] = value;
    }

    // Layout (flexbox subset) --------------------------------------------------------------------

    private Vector2 Measure(int n)
    {
        ref Node node = ref _nodes[n];
        if (!node.MeasureDirty) return node.Measured;
        LastMeasured++;

        ref LayoutStyle l = ref node.Layout;
        bool row = l.Direction == Axis.Row;
        float main = 0, cross = 0;
        int flow = 0;
        for (int c = node.FirstChild; c >= 0; c = _nodes[c].NextSibling)
        {
            Vector2 m = Measure(c);
            if (_nodes[c].Layout.Absolute || _nodes[c].IsSpan) continue;
            main += row ? m.X : m.Y;
            cross = MathF.Max(cross, row ? m.Y : m.X);
            flow++;
        }
        if (flow > 1) main += l.Gap * (flow - 1);

        // A wrapping container asks for one line's length, and is as deep as its lines were at the length it was
        // last arranged to (Arrange lays out again if that changes).
        if (l.Wrap && !l.Grid && flow > 0)
        {
            if (node.WrapAt > 0) cross = WrappedCross(n, row, node.WrapAt);
            node.WrapCross = cross;
        }
        float contentW = row ? main : cross, contentH = row ? cross : main;
        if (l.Grid)
        {
            PlaceGrid(n);
            contentW = SizeGridTracks(n, columns: true);
            contentH = SizeGridTracks(n, columns: false);
        }
        if (node.HasText && _texts[n] is { } text && Shaper != null)
        {
            // Round up so the arranged box never truncates the line it was measured for.
            // Wrapping text asks for its unwrapped width; Arrange re-breaks it at whatever it gets.
            contentW = MathF.Max(contentW, MathF.Ceiling(text.MaxContentWidth * PixelScale) / PixelScale);
            contentH = MathF.Max(contentH, text.Height);
        }
        // Content along a scroll axis scrolls instead of sizing the container, unless the container has a max
        // size there: then it fits its content up to that size and scrolls beyond it (a select's list). A dialog
        // fits its content too: placing it in the window bounds it.
        if ((l.Scroll & ScrollMode.Horizontal) != 0 && l.MaxWidth <= 0) contentW = 0;
        // A multi-line field scrolls its own text, but grows with it until something bounds its height.
        if ((l.Scroll & ScrollMode.Vertical) != 0 && l.MaxHeight <= 0 && !node.Modal && _editors[n] == null) contentH = 0;

        float w = l.Width.Kind == SizeKind.Fixed ? l.Width.Value : contentW + l.Padding.Horizontal;
        float h = l.Height.Kind == SizeKind.Fixed ? l.Height.Value : contentH + l.Padding.Vertical;
        if (_images[n] is { State: ImageState.Ready } image) (w, h) = ImageSize(in l, image.Size, w, h, node.AspectAt);
        else if (node.PathSize.X > 0) (w, h) = ImageSize(in l, node.PathSize, w, h, node.AspectAt);
        node.Measured = new Vector2(Clamp(w, l.MinWidth, l.MaxWidth), Clamp(h, l.MinHeight, l.MaxHeight));
        node.MeasureDirty = false;
        return node.Measured;
    }

    /// <summary>
    /// An image element's size: the natural size, scaled down (aspect kept) to its max width and height; with
    /// one side fixed, the other from the aspect ratio. Both fixed: as given. Never smaller than its content. With an
    /// auto height, once laid out at a width (<paramref name="at"/>: stretched, grown or shrunk), as tall as the
    /// aspect ratio makes that width, as a browser sizes an image with <c>width: 100%</c>.
    /// </summary>
    private static (float W, float H) ImageSize(in LayoutStyle l, Vector2 natural, float w, float h, float at)
    {
        if (natural.X <= 0 || natural.Y <= 0) return (w, h);
        bool fixedW = l.Width.Kind == SizeKind.Fixed, fixedH = l.Height.Kind == SizeKind.Fixed;
        if (fixedW && fixedH) return (w, h);
        if (fixedW) return (w, MathF.Max(h, w * natural.Y / natural.X));
        if (!fixedH && l.Height.Kind == SizeKind.Auto && at > 0)
        {
            float k0 = 1;
            if (l.MaxWidth > 0) k0 = MathF.Min(k0, l.MaxWidth / natural.X);
            if (l.MaxHeight > 0) k0 = MathF.Min(k0, l.MaxHeight / natural.Y);
            return (MathF.Max(w, natural.X * k0), MathF.Max(0, at - l.Padding.Horizontal) * natural.Y / natural.X + l.Padding.Vertical);
        }
        if (fixedH) return (MathF.Max(w, h * natural.X / natural.Y), h);
        float k = 1;
        if (l.MaxWidth > 0) k = MathF.Min(k, l.MaxWidth / natural.X);
        if (l.MaxHeight > 0) k = MathF.Min(k, l.MaxHeight / natural.Y);
        return (MathF.Max(w, natural.X * k), MathF.Max(h, natural.Y * k));
    }

    private void Arrange(int n, RectF rect)
    {
        ref Node node = ref _nodes[n];
        if (!node.ArrangeDirty && node.HasRect && node.Rect == rect) return;
        LastArranged++;
        node.Rect = rect;
        node.HasRect = true;
        node.ArrangeDirty = false;
        SyncBounds(n);
        if (node.HasResize && (rect.Width != node.ReportedSize.X || rect.Height != node.ReportedSize.Y))
        {
            node.ReportedSize = new Vector2(rect.Width, rect.Height);
            QueueMessage(_resizes[n]);
        }
        if (node.Layout.Height.Kind == SizeKind.Auto && node.Layout.Width.Kind != SizeKind.Fixed && rect.Width != node.AspectAt
            && (_images[n] is { State: ImageState.Ready } || node.PathSize.X > 0))
        {
            // An image's height follows the width it was given: measure again at it.
            node.AspectAt = rect.Width;
            float natural = _images[n] is { State: ImageState.Ready } ready ? ready.Size.Y / ready.Size.X : node.PathSize.Y / node.PathSize.X;
            if (MathF.Abs((rect.Width - node.Layout.Padding.Horizontal) * natural + node.Layout.Padding.Vertical - rect.Height) > 0.25f)
            {
                MarkDirty(n);
                _layoutAgain = true;
            }
        }
        if (node.HasText && !RewrapText(n))
        {
            if (_editors[n] != null) SyncEditor(n);
            else SyncText(n);
        }

        ref LayoutStyle l = ref node.Layout;
        bool row = l.Direction == Axis.Row;
        var inner = new RectF(rect.X + l.Padding.Left, rect.Y + l.Padding.Top,
            MathF.Max(0, rect.Width - l.Padding.Horizontal), MathF.Max(0, rect.Height - l.Padding.Vertical));
        float innerMain = row ? inner.Width : inner.Height;
        float innerCross = row ? inner.Height : inner.Width;

        if (node.Virtual)
        {
            ArrangeRows(n, inner);
            return;
        }
        if (node.Part == ControlPart.Split && _controls[n] is SplitState split)
        {
            ArrangeSplit(n, inner, row, split);
            return;
        }
        if (l.Grid)
        {
            ArrangeGrid(n, rect, inner);
            return;
        }
        if (l.Wrap)
        {
            ArrangeWrapped(n, rect, inner, row);
            if (l.Scroll != ScrollMode.None) SyncScrollExtent(n);
            return;
        }

        // A column no taller than what its children need (one sized to them, as a page stacked when narrow) has no
        // room to share, so Share() there gives each child its own height rather than equal ones, which left the short
        // one empty below its content and the tall one cut short. A row still shares its width, wrapping its text.
        bool byContent = false;
        if (!row)
        {
            float need = 0;
            int count = 0;
            for (int c = node.FirstChild; c >= 0; c = _nodes[c].NextSibling)
            {
                ref Node child = ref _nodes[c];
                if (child.Layout.Absolute || child.IsSpan || child.Overlay || child.TabIndicator) continue;
                need += child.Measured.Y;
                count++;
            }
            if (count > 1) need += l.Gap * (count - 1);
            byContent = innerMain <= need + 0.5f;
        }

        float baseTotal = 0, growTotal = 0, shrinkTotal = 0;
        int flow = 0;
        for (int c = node.FirstChild; c >= 0; c = _nodes[c].NextSibling)
        {
            ref Node child = ref _nodes[c];
            if (child.Layout.Absolute || child.IsSpan) continue;
            float b = Basis(c, row, byContent);
            baseTotal += b;
            float g = GrowWeight(ref child.Layout, row);
            growTotal += g;
            if (Shrinks(c, g, row)) shrinkTotal += b; // growable children, wrapping and ellipsised text shrink, in proportion to their size
            flow++;
        }
        if (flow > 1) baseTotal += l.Gap * (flow - 1);
        float free = innerMain - baseTotal;
        // Overflow along a scrolling axis scrolls; otherwise growable children give the space back.
        bool scrollsMain = (l.Scroll & (row ? ScrollMode.Horizontal : ScrollMode.Vertical)) != 0;
        float shrink = !scrollsMain && free < 0 && shrinkTotal > 0 ? MathF.Min(1, -free / shrinkTotal) : 0;

        // A growing child that reaches its max size keeps it, and the others share what it couldn't take, as in CSS.
        bool capping = growTotal > 0 && free > 0;
        if (capping) free = CapGrowth(n, row, free, ref growTotal, byContent);

        float lead = 0, between = l.Gap;
        if (growTotal <= 0 && free > 0)
        {
            switch (l.Justify)
            {
                case Justify.Center: lead = free * 0.5f; break;
                case Justify.End: lead = free; break;
                case Justify.SpaceBetween: if (flow > 1) between += free / (flow - 1); break;
                case Justify.SpaceAround: lead = free / flow * 0.5f; between += free / flow; break;
            }
        }

        float pos = (row ? inner.X : inner.Y) + lead;
        for (int c = node.FirstChild; c >= 0; c = _nodes[c].NextSibling)
        {
            ref Node child = ref _nodes[c];
            ref LayoutStyle cl = ref child.Layout;
            if (child.Overlay || child.TabIndicator) continue; // popups: ArrangeOverlays; a tab underline: below
            if (child.IsSpan)
            {
                Arrange(c, rect); // a span shares its paragraph's bounds; its glyphs and pieces came with the paragraph's
                continue;
            }
            if (cl.Absolute)
            {
                Arrange(c, AbsoluteRect(ref child, inner));
                continue;
            }

            float size = Basis(c, row, byContent);
            bool capped = capping && child.GrowCapped;
            float grow = capped ? 0 : GrowWeight(ref cl, row);
            if (capped) size = child.CappedAt;
            else if (grow > 0 && free > 0) size += free * grow / growTotal;
            else if (shrink > 0 && Shrinks(c, grow, row)) size -= size * shrink;
            size = row ? Clamp(size, cl.MinWidth, cl.MaxWidth) : Clamp(size, cl.MinHeight, cl.MaxHeight);

            Length crossLength = row ? cl.Height : cl.Width;
            Align align = cl.AlignSelf ?? l.AlignItems;
            bool stretch = crossLength.Kind == SizeKind.Fill || (crossLength.Kind == SizeKind.Auto && align == Align.Stretch);
            float measuredCross = row ? child.Measured.Y : child.Measured.X;
            float crossSize = stretch ? innerCross : measuredCross;
            // In a box that scrolls across, a child stretched by default is at least as wide as its content (a code
            // block's long line), so the box scrolls to the end of it rather than cutting it off.
            bool scrollsCross = (l.Scroll & (row ? ScrollMode.Vertical : ScrollMode.Horizontal)) != 0;
            if (stretch && scrollsCross && crossLength.Kind == SizeKind.Auto)
                crossSize = MathF.Max(crossSize, measuredCross);
            // Wrapping text not stretched across a column fits the column instead of overflowing it, as does a
            // child placing itself (AlignSelf) with its size from its content.
            if (!stretch && (WrapsAlong(c, !row) || cl.AlignSelf.HasValue && crossLength.Kind == SizeKind.Auto)
                && (l.Scroll & (row ? ScrollMode.Vertical : ScrollMode.Horizontal)) == 0)
                crossSize = MathF.Min(crossSize, innerCross);
            crossSize = row ? Clamp(crossSize, cl.MinHeight, cl.MaxHeight) : Clamp(crossSize, cl.MinWidth, cl.MaxWidth);
            float crossOffset = align switch
            {
                Align.Center => (innerCross - crossSize) * 0.5f,
                Align.End => innerCross - crossSize,
                _ => 0,
            };

            Arrange(c, row
                ? new RectF(pos, inner.Y + crossOffset, size, crossSize)
                : new RectF(inner.X + crossOffset, pos, crossSize, size));
            pos += size + between;
        }

        int tab = _nodes[n].Roving is Roving.Tabs or Roving.Segments ? PlaceTabIndicator(n, inner) : -1;
        if (_nodes[n].Layout.Scroll != ScrollMode.None) SyncScrollExtent(n);
        if (tab >= 0) RevealInScroller(tab);
    }

    // Where a child's size along the main axis starts before growing: its measured size, or a fixed size it grows
    // from (CSS's flex-basis), which its min doesn't raise until the space is shared (Width(0).Grow() shares by weight).
    private float Basis(int c, bool row, bool byContent = false)
    {
        ref Node child = ref _nodes[c];
        Length main = row ? child.Layout.Width : child.Layout.Height;
        if (child.Layout.GrowFromZero && child.Layout.Grow > 0 && !byContent) return 0;
        if (main.Kind == SizeKind.Fixed && child.Layout.Grow > 0) return main.Value;
        return row ? child.Measured.X : child.Measured.Y;
    }

    // Marks the growing children whose share would take them past their max size, which then take only that, and
    // returns the space left for the rest, with growTotal less the capped ones' weight. Each capped child gives more to
    // the rest, so it repeats until no share passes a max (at most once per child).
    private float CapGrowth(int n, bool row, float free, ref float growTotal, bool byContent)
    {
        for (int c = _nodes[n].FirstChild; c >= 0; c = _nodes[c].NextSibling) _nodes[c].GrowCapped = false;
        bool capped = true;
        while (capped && growTotal > 0)
        {
            capped = false;
            for (int c = _nodes[n].FirstChild; c >= 0; c = _nodes[c].NextSibling)
            {
                ref Node child = ref _nodes[c];
                if (child.GrowCapped || child.Layout.Absolute || child.IsSpan || child.Overlay || child.TabIndicator) continue;
                float g = GrowWeight(ref child.Layout, row);
                float max = row ? child.Layout.MaxWidth : child.Layout.MaxHeight;
                float min = row ? child.Layout.MinWidth : child.Layout.MinHeight;
                if (g <= 0) continue;
                float basis = Basis(c, row, byContent), share = basis + free * g / growTotal;
                if (max > 0 && share > max + 0.01f) child.CappedAt = max;
                else if (min > 0 && share < min - 0.01f) child.CappedAt = min;
                else continue;
                child.GrowCapped = true;
                free -= child.CappedAt - basis;
                growTotal -= g;
                capped = true;
            }
        }
        return MathF.Max(0, free);
    }

    // A tab list's underline goes under its selected tab (zero width with none), a segmented control's pill behind its
    // selected segment; Animate() slides it there.
    // Returns the selected tab when it changed, to bring it into view.
    private int PlaceTabIndicator(int n, RectF inner)
    {
        int indicator = -1, selected = -1;
        for (int c = _nodes[n].FirstChild; c >= 0; c = _nodes[c].NextSibling)
        {
            if (_nodes[c].TabIndicator) indicator = c;
            else if (_nodes[c].Checked && selected < 0) selected = c;
        }
        if (indicator < 0) return -1;
        ref Node line = ref _nodes[indicator];
        float h = line.Measured.Y;
        RectF r;
        if (_nodes[n].Roving == Roving.Segments || _nodes[n].Droplet)
            r = selected >= 0 ? _nodes[selected].Rect
                : new RectF(line.HasRect ? line.Rect.X : inner.X, inner.Y, 0, inner.Height);
        else
            r = selected >= 0
                ? new RectF(_nodes[selected].Rect.X, inner.Bottom - h, _nodes[selected].Rect.Width, h)
                : new RectF(line.HasRect ? line.Rect.X : inner.X, inner.Bottom - h, 0, h);
        int changed = selected >= 0 && line.OptionIndex != selected + 1 ? selected : -1;
        line.OptionIndex = selected + 1; // remembered: the tab it was last placed under
        Arrange(indicator, r);
        return changed;
    }

    // Grids ---------------------------------------------------------------------------------------

    // A child laid out in its grid's cells (not taken out of flow, a popup or a text run).
    private bool InGrid(int c) => !_nodes[c].Layout.Absolute && !_nodes[c].Overlay && !_nodes[c].IsSpan;

    private static int SpanOf(short span) => span < 1 ? 1 : span;

    private Track TrackAt(int n, bool columns, int i)
    {
        ref Node node = ref _nodes[n];
        if (columns) return i < node.GridColumns ? _gridTracks[n]![i] : Track.Auto;
        return i < node.GridRows ? _gridTracks[n]![node.GridColumns + i] : Track.Auto;
    }

    /// <summary>
    /// Puts each child of a grid in its cells: those with a <c>Cell</c> first, then the rest in the next free cells
    /// that fit them, row by row, never going back (CSS's sparse auto-placement). Adds the columns a cell reaches past
    /// the last track and the rows the children need.
    /// </summary>
    private void PlaceGrid(int n)
    {
        ref Node node = ref _nodes[n];
        int cols = Math.Max(1, node.GridColumns), rows = node.GridRows;
        for (int c = node.FirstChild; c >= 0; c = _nodes[c].NextSibling)
        {
            ref LayoutStyle cl = ref _nodes[c].Layout;
            if (InGrid(c) && cl.Column > 0) cols = Math.Max(cols, cl.Column - 1 + SpanOf(cl.ColumnSpan));
        }
        int occRows = 0;
        for (int c = node.FirstChild; c >= 0; c = _nodes[c].NextSibling)
        {
            ref Node child = ref _nodes[c];
            if (!InGrid(c) || (child.Layout.Column == 0 && child.Layout.Row == 0)) continue;
            int r0 = Math.Max(0, child.Layout.Row - 1), c0 = Math.Max(0, child.Layout.Column - 1);
            int rs = SpanOf(child.Layout.RowSpan), cs = SpanOf(child.Layout.ColumnSpan);
            Occupy(r0, c0, rs, cs, cols, ref occRows);
            child.CellRow = r0;
            child.CellColumn = c0;
            rows = Math.Max(rows, r0 + rs);
        }
        int cr = 0, cc = 0;
        for (int c = node.FirstChild; c >= 0; c = _nodes[c].NextSibling)
        {
            ref Node child = ref _nodes[c];
            if (!InGrid(c) || child.Layout.Column != 0 || child.Layout.Row != 0) continue;
            int rs = SpanOf(child.Layout.RowSpan), cs = Math.Min(cols, SpanOf(child.Layout.ColumnSpan));
            while (true)
            {
                if (cc + cs > cols) { cc = 0; cr++; continue; }
                if (Free(cr, cc, rs, cs, cols, ref occRows)) break;
                cc++;
            }
            Occupy(cr, cc, rs, cs, cols, ref occRows);
            child.CellRow = cr;
            child.CellColumn = cc;
            rows = Math.Max(rows, cr + rs);
            cc += cs;
        }
        node.GridColumnsN = cols;
        node.GridRowsN = rows;
    }

    private bool Free(int r0, int c0, int rs, int cs, int cols, ref int occRows)
    {
        EnsureOccupied(r0 + rs, cols, ref occRows);
        for (int r = r0; r < r0 + rs; r++)
            for (int c = c0; c < c0 + cs; c++)
                if (_occupied[r * cols + c]) return false;
        return true;
    }

    private void Occupy(int r0, int c0, int rs, int cs, int cols, ref int occRows)
    {
        EnsureOccupied(r0 + rs, cols, ref occRows);
        for (int r = r0; r < r0 + rs; r++)
            for (int c = c0; c < Math.Min(cols, c0 + cs); c++)
                _occupied[r * cols + c] = true;
    }

    // Grows the placement grid to cover rows, clearing the rows it adds (it is reused from grid to grid).
    private void EnsureOccupied(int rows, int cols, ref int occRows)
    {
        if (rows <= occRows) return;
        if (rows * cols > _occupied.Length) Array.Resize(ref _occupied, Math.Max(_occupied.Length * 2, rows * cols));
        Array.Clear(_occupied, occRows * cols, (rows - occRows) * cols);
        occRows = rows;
    }

    private float[] GridSizes(int n)
    {
        ref Node node = ref _nodes[n];
        int need = 2 * (node.GridColumnsN + node.GridRowsN) + 2;
        float[]? sizes = _gridSizes[n];
        if (sizes == null || sizes.Length < need) _gridSizes[n] = sizes = new float[Math.Max(16, need)];
        return sizes;
    }

    /// <summary>
    /// A grid's tracks along one axis at their content size: fixed tracks as given; auto tracks fit the children
    /// in them (a spanning child's excess shared between the auto tracks it spans); fractional tracks at the
    /// smallest size per fraction that fits their children, spanning ones included. Stores the base sizes and
    /// returns their total with the gaps.
    /// </summary>
    private float SizeGridTracks(int n, bool columns)
    {
        ref Node node = ref _nodes[n];
        float[] sizes = GridSizes(n);
        int count = columns ? node.GridColumnsN : node.GridRowsN, off = columns ? 0 : node.GridColumnsN;
        float gap = columns ? node.Layout.Gap : node.Layout.RowGap;
        Span<float> size = sizes.AsSpan(off, count);
        for (int t = 0; t < count; t++)
        {
            Track k = TrackAt(n, columns, t);
            size[t] = k.Kind == TrackKind.Px ? k.Value : 0;
        }
        float unit = 0;
        // Children in one track.
        for (int c = node.FirstChild; c >= 0; c = _nodes[c].NextSibling)
        {
            if (!InGrid(c)) continue;
            ref Node child = ref _nodes[c];
            int start = columns ? child.CellColumn : child.CellRow;
            int span = Math.Min(count - start, SpanOf(columns ? child.Layout.ColumnSpan : child.Layout.RowSpan));
            if (span != 1) continue;
            float item = columns ? child.Measured.X : child.Measured.Y;
            Track k = TrackAt(n, columns, start);
            if (k.Kind == TrackKind.Auto) size[start] = MathF.Max(size[start], item);
            else if (k.Kind == TrackKind.Fr && k.Value > 0) unit = MathF.Max(unit, item / k.Value);
        }
        // Spanning children: over auto tracks only, the excess is shared between them; over fractional tracks, it
        // raises the size per fraction.
        for (int pass = 0; pass < 2; pass++)
            for (int c = node.FirstChild; c >= 0; c = _nodes[c].NextSibling)
            {
                if (!InGrid(c)) continue;
                ref Node child = ref _nodes[c];
                int start = columns ? child.CellColumn : child.CellRow;
                int span = Math.Min(count - start, SpanOf(columns ? child.Layout.ColumnSpan : child.Layout.RowSpan));
                if (span < 2) continue;
                float item = columns ? child.Measured.X : child.Measured.Y;
                float fixedPart = gap * (span - 1), fr = 0;
                int autos = 0;
                for (int t = start; t < start + span; t++)
                {
                    Track k = TrackAt(n, columns, t);
                    if (k.Kind == TrackKind.Fr) fr += k.Value;
                    else fixedPart += size[t];
                    if (k.Kind == TrackKind.Auto) autos++;
                }
                if (pass == 0 && fr == 0 && autos > 0 && item > fixedPart)
                {
                    float each = (item - fixedPart) / autos;
                    for (int t = start; t < start + span; t++)
                        if (TrackAt(n, columns, t).Kind == TrackKind.Auto) size[t] += each;
                }
                else if (pass == 1 && fr > 0) unit = MathF.Max(unit, (item - fixedPart) / fr);
            }
        float total = count > 1 ? gap * (count - 1) : 0;
        for (int t = 0; t < count; t++)
        {
            Track k = TrackAt(n, columns, t);
            if (k.Kind == TrackKind.Fr) size[t] = unit * k.Value;
            total += size[t];
        }
        return total;
    }

    /// <summary>
    /// Where a grid's tracks start along one axis in <paramref name="available"/> space: fixed and auto tracks at their
    /// base size, fractional tracks sharing what is left by their fraction (none if nothing is: they can end smaller
    /// than their children); with no fractional tracks, the auto tracks share it equally. Along a scrolling axis
    /// every track keeps its content size.
    /// </summary>
    private void PlaceGridTracks(int n, bool columns, float origin, float available, bool scrolls)
    {
        ref Node node = ref _nodes[n];
        float[] sizes = _gridSizes[n]!;
        int cols = node.GridColumnsN, rows = node.GridRowsN;
        int count = columns ? cols : rows, off = columns ? 0 : cols;
        int at = cols + rows + (columns ? 0 : cols + 1);
        float gap = columns ? node.Layout.Gap : node.Layout.RowGap;
        float rest = available - (count > 1 ? gap * (count - 1) : 0), frSum = 0;
        for (int t = 0; t < count; t++)
        {
            Track k = TrackAt(n, columns, t);
            if (k.Kind == TrackKind.Fr) frSum += k.Value;
            else rest -= sizes[off + t];
        }
        float unit = frSum > 0 ? MathF.Max(0, rest) / frSum : 0;
        // With no fractional tracks, auto tracks share what is left (as CSS stretches them).
        int autos = 0;
        if (frSum == 0 && rest > 0 && !scrolls)
            for (int t = 0; t < count; t++)
                if (TrackAt(n, columns, t).Kind == TrackKind.Auto) autos++;
        float extra = autos > 0 ? rest / autos : 0;
        float pos = origin;
        for (int t = 0; t < count; t++)
        {
            sizes[at + t] = pos;
            Track k = TrackAt(n, columns, t);
            pos += k.Kind switch
            {
                TrackKind.Fr when !scrolls => unit * k.Value,
                TrackKind.Auto => sizes[off + t] + extra,
                _ => sizes[off + t],
            } + gap;
        }
        sizes[at + count] = pos;
    }

    private void ArrangeGrid(int n, RectF rect, RectF inner)
    {
        ref Node node = ref _nodes[n];
        ref LayoutStyle l = ref node.Layout;
        int cols = node.GridColumnsN, rows = node.GridRowsN;
        PlaceGridTracks(n, columns: true, inner.X, inner.Width, (l.Scroll & ScrollMode.Horizontal) != 0);
        PlaceGridTracks(n, columns: false, inner.Y, inner.Height, (l.Scroll & ScrollMode.Vertical) != 0);
        float[] at = _gridSizes[n]!;
        int x0 = cols + rows, y0 = x0 + cols + 1;
        for (int c = node.FirstChild; c >= 0; c = _nodes[c].NextSibling)
        {
            ref Node child = ref _nodes[c];
            ref LayoutStyle cl = ref child.Layout;
            if (child.Overlay) continue; // placed against its anchor by ArrangeOverlays
            if (child.IsSpan) { Arrange(c, rect); continue; }
            if (cl.Absolute)
            {
                Arrange(c, AbsoluteRect(ref child, inner));
                continue;
            }
            int ce = Math.Min(cols, child.CellColumn + SpanOf(cl.ColumnSpan)), re = Math.Min(rows, child.CellRow + SpanOf(cl.RowSpan));
            float cx = at[x0 + child.CellColumn], cw = MathF.Max(0, at[x0 + ce] - l.Gap - cx);
            float cy = at[y0 + child.CellRow], ch = MathF.Max(0, at[y0 + re] - l.RowGap - cy);
            (float x, float w) = CellAxis(cl.Width, child.Measured.X, cx, cw, l.AlignItems, WrapsAlong(c, true), cl.MinWidth, cl.MaxWidth);
            (float y, float h) = CellAxis(cl.Height, child.Measured.Y, cy, ch, l.AlignItems, false, cl.MinHeight, cl.MaxHeight);
            Arrange(c, new RectF(x, y, w, h));
        }
        if (l.Scroll != ScrollMode.None) SyncScrollExtent(n);
    }

    // A grid child's place along one axis of its cell: stretched (auto size, Stretch) or filling it, else at its
    // own size aligned by the grid's AlignItems (wrapping text no wider than the cell).
    private static (float Pos, float Size) CellAxis(Length length, float measured, float start, float cell, Align align, bool wraps, float min, float max)
    {
        bool stretch = length.Kind == SizeKind.Fill || (length.Kind == SizeKind.Auto && align == Align.Stretch);
        float size = stretch ? cell : wraps ? MathF.Min(measured, cell) : measured;
        size = Clamp(size, min, max);
        float pos = align switch
        {
            Align.Center => start + (cell - size) * 0.5f,
            Align.End => start + cell - size,
            _ => start,
        };
        return (pos, size);
    }

    // Splitters ------------------------------------------------------------------------------------

    /// <summary>The first pane at the split's position (kept between the minimums), the divider, then the second pane.</summary>
    private void ArrangeSplit(int n, RectF inner, bool row, SplitState state)
    {
        int first = -1, divider = -1, second = -1;
        for (int c = _nodes[n].FirstChild; c >= 0; c = _nodes[c].NextSibling)
        {
            ref Node child = ref _nodes[c];
            if (child.Overlay) continue;
            if (child.Layout.Absolute)
            {
                Arrange(c, AbsoluteRect(ref child, inner));
                continue;
            }
            if (child.Part == ControlPart.Divider) divider = c;
            else if (first < 0) first = c;
            else if (second < 0) second = c;
            else Arrange(c, new RectF(inner.X, inner.Y, 0, 0)); // a third pane has no room
        }
        float avail = row ? inner.Width : inner.Height;
        float size = divider >= 0 ? Ui<TMsg>.DividerSize : 0;
        float max = MathF.Max(state.MinFirst, avail - size - state.MinSecond);
        float pos = MathF.Round(Math.Clamp(state.Position, state.MinFirst, max));
        if (second < 0 && divider < 0) pos = avail;
        state.Shown = pos;
        state.Max = max;
        float rest = MathF.Max(0, avail - pos - size);
        if (row)
        {
            if (first >= 0) Arrange(first, new RectF(inner.X, inner.Y, pos, inner.Height));
            if (divider >= 0) Arrange(divider, new RectF(inner.X + pos, inner.Y, size, inner.Height));
            if (second >= 0) Arrange(second, new RectF(inner.X + pos + size, inner.Y, rest, inner.Height));
        }
        else
        {
            if (first >= 0) Arrange(first, new RectF(inner.X, inner.Y, inner.Width, pos));
            if (divider >= 0) Arrange(divider, new RectF(inner.X, inner.Y + pos, inner.Width, size));
            if (second >= 0) Arrange(second, new RectF(inner.X, inner.Y + pos + size, inner.Width, rest));
        }
    }

    // Virtualised lists ---------------------------------------------------------------------------

    /// <summary>Rows of a virtual list sit at their index's slot; each is one row tall and fills the width.</summary>
    private void ArrangeRows(int n, RectF inner)
    {
        ref Node node = ref _nodes[n];
        float stride = node.VRowHeight + node.Layout.Gap;
        int index = node.VFirst;
        for (int c = node.FirstChild; c >= 0; c = _nodes[c].NextSibling)
        {
            ref Node child = ref _nodes[c];
            ref LayoutStyle cl = ref child.Layout;
            if (child.Overlay) continue; // placed against its anchor by ArrangeOverlays
            if (cl.Absolute)
            {
                Arrange(c, AbsoluteRect(ref child, inner));
                continue;
            }
            bool stretch = cl.Width.Kind == SizeKind.Fill || (cl.Width.Kind == SizeKind.Auto && node.Layout.AlignItems == Align.Stretch);
            float w = Clamp(stretch ? inner.Width : child.Measured.X, cl.MinWidth, cl.MaxWidth);
            // A row of its own height is as tall as it measures; the rows after it follow from there.
            node.VRows?.Measure(index, child.Measured.Y);
            Arrange(c, new RectF(inner.X, inner.Y + RowTop(ref node, index), w, RowSlot(ref node, index)));
            index++;
        }
        SyncScrollExtent(n);
        if (node.VRows != null) HoldPlace(n);
    }

    /// <summary>
    /// After a list of measured rows is laid out: the first time, it starts at its end if it sticks to it; after that,
    /// the row that was at the top of the view goes back there, so rows inserted or resized above it don't move what
    /// is being read. At the end of a list that sticks to it, the compositor follows the end instead.
    /// </summary>
    private void HoldPlace(int n)
    {
        ref Node node = ref _nodes[n];
        ListRows rows = node.VRows!;
        float max = MathF.Max(0, node.SentExtent.Y - node.Rect.Height);
        if (rows.Fresh)
        {
            // Shown for the first time: at its end if it sticks to it, else at its start, wherever the list's last rows were.
            rows.Fresh = false;
            node.VRowsSwapped = false;
            Jump(n, node.Layout.StickToEnd ? max : 0);
            Anchor(n);
            return;
        }
        if (node.VRowsSwapped)
        {
            // Back to rows read before: at the end if they were left there, else with the same row at the top.
            node.VRowsSwapped = false;
            int r = rows.AnchorRow;
            Jump(n, node.Layout.StickToEnd && rows.AtEnd || (uint)r >= (uint)rows.Count ? max
                : MathF.Min(max, node.Layout.Padding.Top + RowTop(ref node, r) + rows.AnchorWithin));
            Edges(n);
            return;
        }
        if (node.Layout.StickToEnd && rows.AtEnd) return;
        int a = rows.AnchorRow;
        if (a < 0 || a >= rows.Count) return;
        float want = node.Layout.Padding.Top + RowTop(ref node, a) + rows.AnchorWithin;
        float delta = MathF.Min(want, max) - node.ScrollY;
        if (MathF.Abs(delta) < 0.01f) return;
        Send(CompositorCommand.ScrollShift(n + 1, 0, delta, _now));
        node.ScrollY += delta;
        Shifted(n);
        // The anchor stays as it was (the offset may be clamped short of it); the edges move with the offset.
        Edges(n);
    }

    // Puts the list at y at once.
    private void Jump(int n, float y)
    {
        ref Node node = ref _nodes[n];
        if (MathF.Abs(node.ScrollY - y) < 0.01f) return;
        Send(CompositorCommand.ScrollTo(n + 1, float.NaN, y, ScrollToMode.Snap, _now));
        node.ScrollY = y;
        Shifted(n);
    }

    // The offset was just moved here: snapshots taken before the render thread applies it would put it back.
    private void Shifted(int n) => _nodes[n].ShiftedUntil = (Snapshot?.Frame ?? 0) + 2;

    // The row at the top of the view at the list's offset, and the edges it is near; the edges message when they change.
    private void Anchor(int n)
    {
        ref Node node = ref _nodes[n];
        ListRows rows = node.VRows!;
        float gap = node.Layout.Gap, y = MathF.Max(0, node.ScrollY - node.Layout.Padding.Top);
        int a = rows.RowAt(y, gap);
        rows.AnchorRow = rows.Count == 0 ? -1 : a;
        rows.AnchorWithin = y - (rows.TopOf(a) + a * gap);
        Edges(n);
    }

    // Whether the list is at its end and near its start at its offset; the edges message when either changes.
    private void Edges(int n)
    {
        ref Node node = ref _nodes[n];
        ListRows rows = node.VRows!;
        float view = node.Rect.Height, max = MathF.Max(0, node.SentExtent.Y - view);
        // A third of a screen of slack: a list following its end is a little short of it while it springs there.
        bool atEnd = node.ScrollY >= max - MathF.Max(2, view / 3), nearStart = node.ScrollY <= view;
        if (atEnd == rows.AtEnd && nearStart == rows.NearStart) return;
        rows.AtEnd = atEnd;
        rows.NearStart = nearStart;
        QueueMessage(_changes[n]);
    }

    // Rows with headers (VirtualHeaders) ----------------------------------------------------------

    // Copies the description's header rows when they differ from the node's; true when they did.
    private static bool TakeHeaders(ref Node node, in ElementDesc<TMsg> desc)
    {
        int count = desc.HeaderRows is null ? 0 : desc.HeaderCount;
        float height = count > 0 ? desc.HeaderHeight : 0;
        if (count == node.VHeaderCount && height == node.VHeaderHeight
            && (count == 0 || desc.HeaderRows.AsSpan(0, count).SequenceEqual(node.VHeaders.AsSpan(0, count))))
            return false;
        if (count > 0)
        {
            if (node.VHeaders is null || node.VHeaders.Length < count) node.VHeaders = new int[Math.Max(count, 2 * (node.VHeaders?.Length ?? 0))];
            desc.HeaderRows.AsSpan(0, count).CopyTo(node.VHeaders);
        }
        node.VHeaderCount = count;
        node.VHeaderHeight = height;
        return true;
    }

    // How many header rows come before row (not counting the row's own).
    private static int HeadersBefore(ref Node node, int row)
    {
        int lo = 0, hi = node.VHeaderCount;
        int[] rows = node.VHeaders!;
        while (lo < hi)
        {
            int mid = (lo + hi) >>> 1;
            if (rows[mid] < row) lo = mid + 1; else hi = mid;
        }
        return lo;
    }

    private static bool HasHeader(ref Node node, int row)
    {
        if (node.VHeaderCount == 0) return false;
        int i = HeadersBefore(ref node, row);
        return i < node.VHeaderCount && node.VHeaders![i] == row;
    }

    /// <summary>Row's top, from the list's padding edge.</summary>
    private static float RowTop(ref Node node, int row)
    {
        if (node.VRows is { } rows) return rows.TopOf(row) + row * node.Layout.Gap;
        float top = row * (node.VRowHeight + node.Layout.Gap);
        return node.VHeaderCount == 0 ? top : top + node.VHeaderHeight * HeadersBefore(ref node, row);
    }

    /// <summary>Row's height: one row, and its header's room when it has one.</summary>
    private static float RowSlot(ref Node node, int row) => node.VRows is { } rows ? rows.HeightOf(row) : HasHeader(ref node, row) ? node.VRowHeight + node.VHeaderHeight : node.VRowHeight;

    // The first count rows' height with their gaps (each row's gap after it).
    private static float RowsHeight(ref Node node, int count, float stride) =>
        node.VRows is { } rows ? rows.TopOf(count) + count * node.Layout.Gap :
        count * stride + (node.VHeaderCount == 0 ? 0 : node.VHeaderHeight * HeadersBefore(ref node, count));

    // The last row whose top is at or above y.
    private static int RowAt(ref Node node, float y, float stride)
    {
        int lo = 0, hi = Math.Max(0, node.VCount - 1);
        while (lo < hi)
        {
            int mid = (lo + hi + 1) >>> 1;
            if (mid * stride + node.VHeaderHeight * HeadersBefore(ref node, mid) <= y) lo = mid; else hi = mid - 1;
        }
        return lo;
    }

    /// <summary>A virtual row's place in its list, from the list's padding edge: for scrolling it into view.</summary>
    internal RectF RowRect(int list, int row)
    {
        ref Node node = ref _nodes[list];
        return new RectF(0, node.Layout.Padding.Top + RowTop(ref node, row), node.Rect.Width, RowSlot(ref node, row));
    }

    /// <summary>
    /// The rows to realise: the page holding the top of the viewport, the next page (the viewport can
    /// span two), and one page of overscan either side. It only moves when the scroll crosses a page
    /// boundary, so steady scrolling re-renders once per page, not per frame.
    /// </summary>
    private VirtualWindow DesiredWindow(int n, int count, float stride)
    {
        ref Node node = ref _nodes[n];
        if (node.VRows is { } rows) return MeasuredWindow(ref node, rows);
        float viewport = MathF.Max(stride, node.Rect.Height - node.Layout.Padding.Vertical);
        int page = Math.Max(1, (int)MathF.Ceiling(viewport / stride));
        // Clamped to the current extent: after the row count drops (a filter), the last presented offset
        // can lie past the end, which would otherwise ask for an empty window below the last row.
        float offset = Math.Clamp(node.ScrollY - node.Layout.Padding.Top, 0, MathF.Max(0, RowsHeight(ref node, count, stride) - viewport));
        int at = (node.VHeaderCount > 0 ? RowAt(ref node, offset, stride) : (int)(offset / stride)) / page;
        int end = Math.Min(count, (at + 3) * page);
        int first = Math.Min(end, Math.Max(0, (at - 1) * page));
        return new VirtualWindow(first, end);
    }

    // Rows of their own heights: the screens around the one holding the top of the view, by pixels.
    private static VirtualWindow MeasuredWindow(ref Node node, ListRows rows)
    {
        int count = Math.Min(rows.Count, node.VCount);
        if (count == 0) return default;
        float gap = node.Layout.Gap;
        float viewport = MathF.Max(rows.Estimate, node.Rect.Height - node.Layout.Padding.Vertical);
        float total = rows.TopOf(count) + count * gap;
        float offset = Math.Clamp(node.ScrollY - node.Layout.Padding.Top, 0, MathF.Max(0, total - viewport));
        int at = (int)(offset / viewport);
        int first = at < 1 ? 0 : rows.RowAt((at - 1) * viewport, gap);
        int end = Math.Min(count, rows.RowAt((at + 3) * viewport, gap) + 1);
        return new VirtualWindow(Math.Min(first, end), end);
    }

    private static VirtualWindow ReturnWindow(ListRows rows, float viewport)
    {
        int count = rows.Count;
        // The gap isn't known here; a window of four screens is wide enough without it.
        float top = rows.AtEnd || (uint)rows.AnchorRow >= (uint)count ? rows.Total - viewport : rows.TopOf(rows.AnchorRow);
        int first = rows.RowAt(MathF.Max(0, top - viewport)), end = Math.Min(count, rows.RowAt(top + 3 * viewport) + 1);
        return new VirtualWindow(Math.Min(first, end), end);
    }

    VirtualWindow IVirtualWindows.WindowFor(long path, int count, float stride, float viewportGuess)
    {
        if (_virtualByPath.TryGetValue(path, out int n) && _nodes[n].HasRect) return DesiredWindow(n, count, stride);
        return new VirtualWindow(0, Math.Min(count, (int)MathF.Ceiling(viewportGuess / stride) * 2));
    }

    VirtualWindow IVirtualWindows.WindowFor(object control, int count, float stride, float viewportGuess)
    {
        foreach (KeyValuePair<long, int> entry in _virtualByPath)
            if (ReferenceEquals(_controls[entry.Value], control) && _nodes[entry.Value].HasRect) return DesiredWindow(entry.Value, count, stride);
        // Rows read before in a list that shows other rows now (another chat): the window where they were left.
        if (control is ListRows { Fresh: false, Count: > 0 } rows) return ReturnWindow(rows, viewportGuess);
        return new VirtualWindow(0, Math.Min(count, (int)MathF.Ceiling(viewportGuess / stride) * 2));
    }

    /// <summary>
    /// True if an image this tree shows has finished loading (or failed) since it was last described: re-render, so it
    /// lays out at its natural size and is drawn. An image finishing in another window, or nowhere on screen, is false.
    /// </summary>
    public bool ImagesChanged
    {
        get
        {
            for (int n = 0; n < _highWater; n++)
                if (_images[n] is { } image && image.State != _nodes[n].SentImageState) return true;
            return false;
        }
    }

    /// <summary>
    /// True if a virtualised list needs a different window of rows than the last description gave it
    /// (scrolled across a page boundary, resized, or laid out for the first time): re-render.
    /// </summary>
    public bool VirtualWindowsStale
    {
        get
        {
            foreach (KeyValuePair<long, int> entry in _virtualByPath)
            {
                ref Node node = ref _nodes[entry.Value];
                if (!node.HasRect) continue;
                VirtualWindow w = DesiredWindow(entry.Value, node.VCount, node.VRowHeight + node.Layout.Gap);
                if (w.First != node.VFirst || w.End != node.VEnd) return true;
            }
            return false;
        }
    }

    /// <summary>Takes the presented scroll offsets of virtualised lists from the render thread's snapshot.</summary>
    public void SyncScrollOffsets(PresentationSnapshot snapshot)
    {
        // A held thumb owns its list's offset; the snapshot lags it (see ScrollbarPointerMove).
        foreach (KeyValuePair<long, int> entry in _virtualByPath)
        {
            int n = entry.Value;
            ref Node node = ref _nodes[n];
            // Until the render thread has the last shift, what it presents is from before it.
            if (node.VRows != null && snapshot.Frame < node.ShiftedUntil) continue;
            if (n == _dragScroller || !snapshot.TryGetScrollOffset(n + 1, out Vector2 offset)) continue;
            node.ScrollY = offset.Y;
            if (node.VRows != null && node.HasRect && !node.VRows.Fresh) Anchor(n);
        }
    }

    /// <summary>Rows realised by the virtualised list with this visual id: [First, End).</summary>
    public VirtualWindow RealisedRows(int visualId)
    {
        int n = NodeOf(visualId);
        return n >= 0 && _nodes[n].Virtual ? new VirtualWindow(_nodes[n].VFirst, _nodes[n].VEnd) : default;
    }

    // Whether a child gives up room when its line is short: growable children and text that wraps or ellipsises do, in
    // proportion to their size. Growable text that does neither keeps its width, as a CSS flex item never shrinks below
    // its content: shrunk, it drew under the value beside it ("Estimated cost" over "$1,831.70"), where kept, it runs
    // past the line, which a clip or ElementChecks' text-fit shows.
    private bool Shrinks(int c, float grow, bool row) =>
        _nodes[c].Layout.Shrink || ShrinksAlong(c, row) || grow > 0 && !(_nodes[c].HasText && (row ? _nodes[c].Layout.Width : _nodes[c].Layout.Height).Kind == SizeKind.Auto);

    // True for an auto-width wrapping text node when its width runs along the given axis (row = horizontal).
    // Can be narrower than it measured: text that wraps, or text that ends in an ellipsis when cut (as CSS shrinks a
    // flex item whose min-content is nothing).
    private bool ShrinksAlong(int c, bool row) =>
        WrapsAlong(c, row) || row && _nodes[c].Layout.Width.Kind == SizeKind.Auto && _nodes[c].HasText && _texts[c] is { Style.Ellipsis: true };

    private bool WrapsAlong(int c, bool row) =>
        row && _nodes[c].Layout.Width.Kind == SizeKind.Auto
        && (_nodes[c].HasText && _texts[c] is { Style.Wrap: true } || _nodes[c].Layout is { Wrap: true, Direction: Axis.Row, Grid: false });

    // Wrapping containers -----------------------------------------------------------------------------

    // Laid out in a wrapping container's lines (not taken out of flow, a popup or a text run).
    private bool InLine(int c) => !_nodes[c].Layout.Absolute && !_nodes[c].Overlay && !_nodes[c].IsSpan && !_nodes[c].TabIndicator;

    private float MainOf(int c, bool row) => row ? _nodes[c].Measured.X : _nodes[c].Measured.Y;

    private float CrossOf(int c, bool row) => row ? _nodes[c].Measured.Y : _nodes[c].Measured.X;

    // The first child of the next line after the line starting at `first`, a line being at most `limit` long.
    private int LineEnd(int first, bool row, float limit, float gap, out float length, out float depth, out float grow)
    {
        length = depth = grow = 0;
        int count = 0, c = first;
        for (; c >= 0; c = _nodes[c].NextSibling)
        {
            if (!InLine(c)) continue;
            float m = MainOf(c, row);
            if (count > 0 && length + gap + m > limit + 0.01f) break;
            length += (count > 0 ? gap : 0) + m;
            depth = MathF.Max(depth, CrossOf(c, row));
            grow += GrowWeight(ref _nodes[c].Layout, row);
            count++;
        }
        return c;
    }

    // How many lines a wrapping container's children take at a line length of `limit`.
    private int LinesAt(int n, bool row, float limit)
    {
        int lines = 0;
        for (int c = _nodes[n].FirstChild; c >= 0;)
        {
            int next = LineEnd(c, row, limit, _nodes[n].Layout.Gap, out _, out _, out _);
            if (next == c) break;
            lines++;
            c = next;
        }
        return lines;
    }

    // The line length a balanced wrapping container breaks at: the shortest that takes no more lines than `limit`
    // does, found by halving to a tenth of a px.
    private float BalancedLimit(int n, bool row, float limit)
    {
        if (!_nodes[n].Layout.Balance) return limit;
        int lines = LinesAt(n, row, limit);
        if (lines <= 1) return limit;
        float lo = 0;
        for (int c = _nodes[n].FirstChild; c >= 0; c = _nodes[c].NextSibling)
            if (InLine(c)) lo = MathF.Max(lo, MainOf(c, row));
        float hi = limit;
        if (lo >= hi) return limit;
        while (hi - lo > 0.1f)
        {
            float mid = (lo + hi) * 0.5f;
            if (LinesAt(n, row, mid) <= lines) hi = mid;
            else lo = mid;
        }
        return hi;
    }

    // How deep a wrapping container's lines are at a line length of `limit`.
    private float WrappedCross(int n, bool row, float limit)
    {
        ref LayoutStyle l = ref _nodes[n].Layout;
        limit = BalancedLimit(n, row, limit);
        float total = 0;
        int lines = 0;
        for (int c = _nodes[n].FirstChild; c >= 0;)
        {
            int next = LineEnd(c, row, limit, l.Gap, out _, out float depth, out _);
            if (next == c) break;
            total += depth;
            lines++;
            c = next;
        }
        return lines > 1 ? total + l.RowGap * (lines - 1) : total;
    }

    // Children in lines no longer than the inner length, each line as deep as its deepest child; growable children
    // share what is left of their line. Lays out again if the lines' depth isn't what was measured.
    private void ArrangeWrapped(int n, RectF rect, RectF inner, bool row)
    {
        ref LayoutStyle l = ref _nodes[n].Layout;
        float limit = row ? inner.Width : inner.Height;
        if (_nodes[n].WrapAt != limit)
        {
            _nodes[n].WrapAt = limit;
            if (WrappedCross(n, row, limit) != _nodes[n].WrapCross)
            {
                MarkDirty(n);
                _layoutAgain = true;
            }
        }
        for (int c = _nodes[n].FirstChild; c >= 0; c = _nodes[c].NextSibling)
        {
            ref Node child = ref _nodes[c];
            if (child.IsSpan) Arrange(c, rect);
            else if (child.Layout.Absolute && !child.Overlay) Arrange(c, AbsoluteRect(ref child, inner));
        }
        float crossPos = row ? inner.Y : inner.X;
        float breakAt = BalancedLimit(n, row, limit); // growable children still share up to the whole line
        for (int first = _nodes[n].FirstChild; first >= 0;)
        {
            int next = LineEnd(first, row, breakAt, l.Gap, out float length, out float depth, out float growTotal);
            if (next == first) break;
            float free = limit - length, pos = row ? inner.X : inner.Y;
            for (int c = first; c != next; c = _nodes[c].NextSibling)
            {
                if (!InLine(c)) continue;
                ref LayoutStyle cl = ref _nodes[c].Layout;
                float size = MainOf(c, row), grow = GrowWeight(ref cl, row);
                if (grow > 0 && free > 0) size += free * grow / growTotal;
                size = row ? Clamp(size, cl.MinWidth, cl.MaxWidth) : Clamp(size, cl.MinHeight, cl.MaxHeight);
                if (size > limit && (grow > 0 || WrapsAlong(c, row))) size = MathF.Max(0, limit);
                Length crossLength = row ? cl.Height : cl.Width;
                Align align = cl.AlignSelf ?? l.AlignItems;
                bool stretch = crossLength.Kind == SizeKind.Fill || (crossLength.Kind == SizeKind.Auto && align == Align.Stretch);
                // A stretched child still keeps its own least and most size across, as in CSS.
                float crossSize = !stretch ? CrossOf(c, row)
                    : row ? Clamp(depth, cl.MinHeight, cl.MaxHeight) : Clamp(depth, cl.MinWidth, cl.MaxWidth);
                float crossOffset = align switch
                {
                    Align.Center => (depth - crossSize) * 0.5f,
                    Align.End => depth - crossSize,
                    _ => 0,
                };
                Arrange(c, row
                    ? new RectF(pos, crossPos + crossOffset, size, crossSize)
                    : new RectF(crossPos + crossOffset, pos, crossSize, size));
                pos += size + l.Gap;
            }
            crossPos += depth + l.RowGap;
            first = next;
        }
    }

    /// <summary>
    /// Re-breaks wrapping text at the arranged content width. Returns true if its height changed,
    /// in which case the ancestors are re-measured in another pass and the glyphs are sent then.
    /// </summary>
    private bool RewrapText(int n)
    {
        ref Node node = ref _nodes[n];
        TextLayout? layout = _texts[n];
        if (layout == null || !layout.Style.Wrap || Shaper == null) return false;
        float height = layout.Height;
        if (!layout.Rebreak(MathF.Max(0, node.Rect.Width - node.Layout.Padding.Horizontal))) return false;
        node.TextVersion++;
        if (layout.Height == height) return false;
        MarkDirty(n);
        _layoutAgain = true;
        return true;
    }

    private void SyncScrollExtent(int n)
    {
        ref Node node = ref _nodes[n];
        if (node.Part == ControlPart.TableBody) FollowTableBody(n);
        float right = node.Rect.X, bottom = node.Rect.Y;
        for (int c = node.FirstChild; c >= 0; c = _nodes[c].NextSibling)
        {
            right = MathF.Max(right, _nodes[c].Rect.Right);
            bottom = MathF.Max(bottom, _nodes[c].Rect.Bottom);
        }
        if (_editors[n] != null && _texts[n] is { } text) // a multi-line field: its own text is what scrolls
            bottom = MathF.Max(bottom, node.Rect.Y + node.Layout.Padding.Top + text.Height);
        if (node.Virtual && node.VCount > 0) // every row counts, realised or not
            bottom = node.Rect.Y + node.Layout.Padding.Top + RowsHeight(ref node, node.VCount, node.VRowHeight + node.Layout.Gap) - node.Layout.Gap;
        // Snapped edge by edge, as the bounds are: content that just fits is exactly as wide as the snapped box, and a
        // box at half a pixel gets no bar from a whole-size rounding that the box's own edges didn't make.
        RectF snapped = SnapToPixels(new RectF(node.Rect.X, node.Rect.Y,
            right + node.Layout.Padding.Right - node.Rect.X, bottom + node.Layout.Padding.Bottom - node.Rect.Y));
        var extent = new Vector2(snapped.Width, snapped.Height);
        float bar = node.Layout.Scrollbar;
        bool stick = node.Layout.StickToEnd;
        if (node.HasSentExtent && node.SentExtent == extent && node.SentScrollbar == bar && node.SentStick == stick) return;
        bool first = !node.HasSentExtent;
        node.HasSentExtent = true;
        node.SentExtent = extent;
        node.SentScrollbar = bar;
        node.SentStick = stick;
        Send(CompositorCommand.ScrollExtent(n + 1, extent.X, extent.Y, _now, bar, stick));
        // A scrolled box that keeps to its end (a chat's messages, a log) opens at its end, as a list of measured
        // rows does in HoldPlace; from then on the compositor follows the end while it's there.
        if (first && stick && node.VRows == null)
            Jump(n, MathF.Max(0, extent.Y - node.Rect.Height));
    }

    // A table's header moves sideways with its body, on the render thread, so the titles stay over their columns.
    private void FollowTableBody(int body)
    {
        int table = _nodes[body].Parent;
        if (table < 0) return;
        for (int h = _nodes[table].FirstChild; h >= 0; h = _nodes[h].NextSibling)
        {
            if (_nodes[h].Part != ControlPart.TableHeader) continue;
            int source = _nodes[body].Layout.Scroll == ScrollMode.Both ? body + 1 : 0;
            if (_nodes[h].SentScrollFollow == source) return;
            _nodes[h].SentScrollFollow = source;
            Send(CompositorCommand.ScrollFollow(h + 1, source, _now));
            return;
        }
    }

    private static float GrowWeight(ref LayoutStyle l, bool row)
    {
        Length main = row ? l.Width : l.Height;
        if (main.Kind == SizeKind.Fill) return main.Value > 0 ? main.Value : 1;
        return l.Grow;
    }

    private static float Clamp(float v, float min, float max)
    {
        v = MathF.Max(v, min);
        return max > 0 ? MathF.Min(v, max) : v;
    }

    // Compositor sync ----------------------------------------------------------------------------

    private void SyncBounds(int n)
    {
        ref Node node = ref _nodes[n];
        RectF r = SnapToPixels(node.Rect);
        if (node.HasSentRect && node.SentRect == r) return;
        var v = new Vector4(r.X, r.Y, r.Width, r.Height);
        bool enters = node.EnterGeneration == _generation;
        if (!node.HasSentRect && (node.MorphFrom != 0 || enters || (node.Parent >= 0 && _nodes[node.Parent].MorphGeneration == _generation)))
        {
            // A morph: from where the element it replaces was, to its own place. Its contents start shifted by
            // as much as it does, keeping their own size, and travel with its corner.
            RectF from;
            if (node.MorphFrom != 0)
            {
                RectF src = _morphFrom[node.MorphFrom - 1].Rect;
                node.MorphFrom = 0;
                node.MorphShift = new Vector2(src.X - r.X, src.Y - r.Y);
                node.MorphSpec = node.OwnSpring ? node.Spring : MorphSpring;
                node.MorphSource = src;
                from = src;
            }
            else if (enters)
            {
                // A row coming into a list whose rows move: from EnterShift above or below, with its contents.
                node.MorphSource = default;
                node.MorphShift = new Vector2(0, node.EnterShift);
                node.MorphSpec = node.Spring;
                from = new RectF(r.X, r.Y + node.EnterShift, r.Width, r.Height);
            }
            else
            {
                ref Node parent = ref _nodes[node.Parent];
                node.MorphSource = default;
                node.MorphShift = parent.MorphShift;
                node.MorphSpec = parent.MorphSpec;
                from = new RectF(r.X + node.MorphShift.X, r.Y + node.MorphShift.Y, r.Width, r.Height);
                if (parent.EnterGeneration == _generation)
                {
                    node.EnterGeneration = _generation;
                    node.EnterFades = parent.EnterFades;
                    enters = true;
                }
            }
            node.MorphGeneration = _generation;
            Send(CompositorCommand.Set(n + 1, VisualProperty.Bounds, new Vector4(from.X, from.Y, from.Width, from.Height), _now));
            Send(CompositorCommand.Animate(n + 1, VisualProperty.Bounds, v, node.MorphSpec, _now));
            if (enters && node.EnterFades) FadeIn(n, VisualProperty.Opacity, new Vector4(node.SentOpacity, 0, 0, 0));
            node.SentRect = r;
            node.HasSentRect = true;
            return;
        }
        if (node.MorphGeneration == _generation)
        {
            // Placed again in the update its morph began (text re-wrapped): the morph starts over from the new place,
            // so the element still travels with the rest. Retargeting the first spring instead left it growing
            // into its size, its text drawn at that size already and what follows it sliding past.
            RectF from = node.MorphSource.Width > 0 || node.MorphSource.Height > 0
                ? node.MorphSource
                : new RectF(r.X + node.MorphShift.X, r.Y + node.MorphShift.Y, r.Width, r.Height);
            Send(CompositorCommand.Set(n + 1, VisualProperty.Bounds, new Vector4(from.X, from.Y, from.Width, from.Height), _now));
            Send(CompositorCommand.Animate(n + 1, VisualProperty.Bounds, v, node.MorphSpec, _now));
            node.SentRect = r;
            return;
        }
        bool animate = node.Animated && !node.Follow && _animateLayout && node.HasSentRect;
        if (node.TabIndicator)
        {
            // The underline stretches: its leading edge goes on a quick spring, the trailing one catches up.
            SpringSpec lead = new(node.Spring.Duration * StretchLead, node.Spring.Bounce);
            SpringSpec trail = new(node.Spring.Duration * StretchTrail, node.Spring.Bounce);
            Send(animate
                ? CompositorCommand.Animate(n + 1, VisualProperty.BoundsTrail, v, trail, _now)
                : CompositorCommand.Set(n + 1, VisualProperty.BoundsTrail, v, _now));
            Send(animate
                ? CompositorCommand.Animate(n + 1, VisualProperty.Bounds, v, lead, _now)
                : CompositorCommand.Set(n + 1, VisualProperty.Bounds, v, _now));
            node.SentRect = r;
            node.HasSentRect = true;
            return;
        }
        Send(animate
            ? CompositorCommand.Animate(n + 1, VisualProperty.Bounds, v, node.Spring, _now)
            : CompositorCommand.Set(n + 1, VisualProperty.Bounds, v, _now));
        if (!node.HasSentRect && node.Appears && node.HasSentPaint)
        {
            Send(CompositorCommand.Set(n + 1, VisualProperty.Opacity, default, _now));
            Send(CompositorCommand.Animate(n + 1, VisualProperty.Opacity, new Vector4(node.SentOpacity, 0, 0, 0), node.Spring, _now));
        }
        node.Appears = false;
        node.SentRect = r;
        node.HasSentRect = true;
    }

    // An absolute child's place in its parent's padding box: pinned to a side or the middle of each axis, then moved by its offset.
    private static RectF AbsoluteRect(ref Node child, RectF inner)
    {
        ref LayoutStyle cl = ref child.Layout;
        float w = cl.Width.Kind == SizeKind.Fill ? inner.Width : child.Measured.X;
        float h = cl.Height.Kind == SizeKind.Fill ? inner.Height : child.Measured.Y;
        float x = cl.PinX switch { Align.Center => (inner.Width - w) / 2, Align.End => inner.Width - w, _ => 0 };
        float y = cl.PinY switch { Align.Center => (inner.Height - h) / 2, Align.End => inner.Height - h, _ => 0 };
        return new RectF(inner.X + x + cl.Offset.X, inner.Y + y + cl.Offset.Y, w, h);
    }

    private RectF SnapToPixels(RectF r)
    {
        float s = PixelScale;
        float x0 = PixelSnap.Round(r.X * s) / s, y0 = PixelSnap.Round(r.Y * s) / s;
        float x1 = PixelSnap.Round(r.Right * s) / s, y1 = PixelSnap.Round(r.Bottom * s) / s;
        return new RectF(x0, y0, x1 - x0, y1 - y0);
    }

    private void SyncPaint(int n, bool interaction)
    {
        ref Node node = ref _nodes[n];
        ref PaintStyle p = ref node.Paint;
        ColorF fill = p.Fill;
        int state = n; // whose hover and press this element shows: its own, or with SharesHover its owner's
        if (p.SharesHover) state = node.Parent >= 0 ? FindUp(node.Parent, pressable: false) : -1;
        if (state >= 0 && state == _pressed && p.HasPressedFill) fill = p.PressedFill;
        else if (state >= 0 && (state == _hovered || state == _pressed) && p.HasHoverFill) fill = p.HoverFill;

        ColorF borderColor = p.BorderColor;
        float borderWidth = p.BorderWidth;
        Vector4 sides = p.BorderSides;
        BorderLine line = p.BorderLine;
        if (n == RingOwner(_focused) && !_quietFocus && !IsListContainer(n) && !node.NoFocusRing)
        {
            borderColor = _theme.FocusRing;
            borderWidth = MathF.Max(2, borderWidth);
            sides = default; // the ring goes all the way round, solid
            line = BorderLine.Solid;
        }

        float opacity = node.OwnDisabled ? p.Opacity * _theme.DisabledOpacity : p.Opacity;
        if (p.ShowOnHover && !Revealed(n) || p.HideOnHover && Revealed(n)) opacity = 0;
        bool first = !node.HasSentPaint;
        bool animate = !first && !_snapPaint && (_themeFade || node.Animated || interaction);
        // The theme's spring is for movement; colours change on the quick interaction spring unless asked otherwise.
        SpringSpec spec = _themeFade ? ThemeFade : node.OwnSpring ? node.Spring : InteractionSpring;
        SpringSpec opacitySpec = spec;
        if (interaction && !_themeFade)
        {
            // Hover and press move on these whatever the element's own spring, which is for its motion: a tree's rows
            // animate as they open, and hovered on that spring they lagged behind a table's.
            // Passed straight from one element to the next, feedback comes on quickly where the pointer is and goes
            // quickly where it was; from or to nothing, it eases on and off. A press shows at once.
            bool handover = p.ShowOnHover || p.HideOnHover ? _revealHandover : _hoverHandover;
            bool on = n == _hovered || (p.ShowOnHover || p.HideOnHover) && opacity > 0;
            if (n == _pressed) animate = false;
            spec = !handover ? FeedbackSoft : on ? FeedbackIn : FeedbackFade;
            opacitySpec = !handover ? FeedbackSoftOpacity : on ? FeedbackInOpacity : FeedbackFadeOpacity;
            if (p.Feedback == FeedbackMotion.Instant) animate = false;
        }
        if (p.Feedback == FeedbackMotion.Spring && !_themeFade)
        {
            // Any change to its paint, a press too, as a CSS transition moves it.
            animate = !first && !_snapPaint;
            spec = opacitySpec = p.FeedbackSpring;
        }

        if (first || node.SentFill != fill) SendPaint(n, VisualProperty.Fill, fill.ToVector4(), animate, spec);
        if (first || node.SentBorderColor != borderColor) SendPaint(n, VisualProperty.BorderColor, borderColor.ToVector4(), animate, spec);
        if (first || node.SentBorderWidth != borderWidth) SendPaint(n, VisualProperty.BorderWidth, new Vector4(borderWidth, 0, 0, 0), animate, spec);
        if (first ? sides != default || line != BorderLine.Solid : node.SentBorderSides != sides || node.SentBorderLine != line)
        {
            SendPaint(n, VisualProperty.BorderSides, sides, false, spec);
            SendPaint(n, VisualProperty.BorderLine, new Vector4((float)line, 0, 0, 0), false, spec);
        }
        if (first || node.SentRadius != p.Radius) SendPaint(n, VisualProperty.CornerRadius, new Vector4(p.Radius, 0, 0, 0), animate, spec);
        if (first && node.Overlay && PopupTransitions)
        {
            SendPaint(n, VisualProperty.Opacity, default, false, spec);
            SendPaint(n, VisualProperty.Opacity, new Vector4(opacity, 0, 0, 0), true, PopupFadeIn);
        }
        else if (first || node.SentOpacity != opacity) SendPaint(n, VisualProperty.Opacity, new Vector4(opacity, 0, 0, 0), animate, opacitySpec);
        if (first)
        {
            node.SentShadow = default; // the slot may have held another node
            node.SentGradient = GradientKind.None;
            node.SentTransform = Transform2D.Identity;
            node.SentIsGlass = false;
            node.SentLiquidBlend = 0;
            node.SentLiquidGroup = 0;
        }
        ref readonly Transform2D xf = ref p.Transform;
        if (node.SentTransform != xf)
        {
            SendPaint(n, VisualProperty.Transform, new Vector4(xf.TranslateX, xf.TranslateY, xf.ScaleX, xf.ScaleY), animate, spec);
            SendPaint(n, VisualProperty.Rotation, new Vector4(xf.Rotate, xf.OriginX, xf.OriginY, 0), animate, spec);
            node.SentTransform = xf;
        }
        ref readonly BoxShadow shadow = ref p.Shadow;
        if (first ? !shadow.IsNone : node.SentShadow != shadow)
        {
            // Fading a shadow in or out keeps its geometry: only the colour animates from or to transparent.
            BoxShadow geometry = shadow.IsNone && !first ? node.SentShadow : shadow;
            bool animShadow = animate && !node.SentShadow.IsNone;
            SendPaint(n, VisualProperty.Shadow, new Vector4(geometry.OffsetX, geometry.OffsetY, geometry.Blur, geometry.Spread), animShadow, spec);
            SendPaint(n, VisualProperty.ShadowColor, shadow.Color.ToVector4(), animate, spec);
            node.SentShadow = shadow.IsNone ? default : shadow;
        }
        if (first ? p.Gradient != GradientKind.None : node.SentGradient != p.Gradient || node.SentGradientTo != p.GradientTo || node.SentGradientAngle != p.GradientAngle
            || node.SentStripeWidth != p.StripeWidth)
        {
            bool sameKind = !first && node.SentGradient == p.Gradient;
            SendPaint(n, VisualProperty.Gradient, new Vector4(p.GradientAngle * (MathF.PI / 180), (float)p.Gradient, p.StripeWidth, 0), animate && sameKind, spec);
            SendPaint(n, VisualProperty.GradientColor, p.GradientTo.ToVector4(), animate && sameKind, spec);
            node.SentGradient = p.Gradient;
            node.SentGradientTo = p.GradientTo;
            node.SentGradientAngle = p.GradientAngle;
            node.SentStripeWidth = p.StripeWidth;
        }
        if (p.IsGlass != node.SentIsGlass || (p.IsGlass && (node.SentGlass != p.Glass || node.SentGlassText != p.GlassText)))
        {
            // The look is set at once; the tint is the fill, which animates.
            ref readonly GlassStyle g = ref p.Glass;
            SendPaint(n, VisualProperty.Glass, new Vector4(g.Blur, g.Depth, g.LensWidth, g.Chroma), false, spec);
            SendPaint(n, VisualProperty.GlassLook, new Vector4(g.Saturation, g.MinContrast, p.IsGlass ? 1 : 0, 0), false, spec);
            SendPaint(n, VisualProperty.GlassText, p.GlassText.ToVector4(), false, spec);
            SendPaint(n, VisualProperty.GlassRim, g.Rim.ToVector4(), false, spec);
            node.SentIsGlass = p.IsGlass;
            node.SentGlass = p.Glass;
            node.SentGlassText = p.GlassText;
        }
        ColorF textColor = node.ShowsPlaceholder ? p.TextColor with { A = p.TextColor.A * PlaceholderAlpha } : p.TextColor;
        if ((node.HasText || node.IsSpan || node.SentPathId != 0 || node.SentPlotId != 0) && (!node.HasSentTextColor || node.SentTextColor != textColor))
        {
            SendPaint(n, VisualProperty.TextColor, textColor.ToVector4(), animate && node.HasSentTextColor, spec);
            node.SentTextColor = textColor;
            node.HasSentTextColor = true;
        }

        node.SentFill = fill;
        node.SentBorderColor = borderColor;
        node.SentBorderWidth = borderWidth;
        node.SentBorderSides = sides;
        node.SentBorderLine = line;
        node.SentRadius = p.Radius;
        node.SentOpacity = opacity;
        node.HasSentPaint = true;
        node.IsNew = false;
    }

    private void SendPaint(int n, VisualProperty property, Vector4 value, bool animate, in SpringSpec spec) =>
        Send(animate
            ? CompositorCommand.Animate(n + 1, property, value, spec, _now)
            : CompositorCommand.Set(n + 1, property, value, _now));

    private void AssignOrder()
    {
        _orderDirty = false;
        int order = 0;
        AssignOrder(0, ref order);
        // Popups paint after everything else, nested ones after their parents (the list is in tree order).
        for (int i = 0; i < _overlayCount; i++)
            if (_nodes[_overlays[i]].Alive) AssignOrder(_overlays[i], ref order);
    }

    private void AssignOrder(int n, ref int order)
    {
        ref Node node = ref _nodes[n];
        if (node.SentOrder != order)
        {
            node.SentOrder = order;
            Send(CompositorCommand.Order(n + 1, order, _now));
        }
        order++;
        for (int c = node.FirstChild; c >= 0; c = _nodes[c].NextSibling)
            if (!_nodes[c].Overlay) AssignOrder(c, ref order);
    }

    private void Send(in CompositorCommand command)
    {
        _sink.Send(command);
        LastCommands++;
    }

    // Interaction --------------------------------------------------------------------------------

    /// <summary>Node index of the element currently hovered (has hover fill or a click handler), or -1.</summary>
    public int HoveredVisualId => _hovered < 0 ? -1 : _hovered + 1;
    public int PressedVisualId => _pressed < 0 ? -1 : _pressed + 1;

    /// <summary>Pointer moved; <paramref name="hitVisualId"/> is the top-most presented visual under it (or -1).</summary>
    public bool PointerMove(int hitVisualId, double now)
    {
        _now = now;
        LastCommands = 0;
        int hit = NodeOf(hitVisualId);
        int modal = TopModal();
        if (modal >= 0 && !IsInside(hit, modal)) hit = -1; // nothing behind a dialog hovers
        _tooltipOwner = TooltipAbove(hit);
        int target = FindUp(hit, pressable: false);
        bool revealed = Reveal(RevealGroupAt(hit));
        if (target == _hovered) return revealed;
        int old = _hovered;
        _hovered = target;
        _hoverHandover = old >= 0 && target >= 0;
        if (old >= 0) SyncInteraction(old);
        if (target >= 0) SyncInteraction(target);
        SyncToasts();
        return true;
    }

    public bool PointerLeave(double now) => PointerMove(-1, now);

    /// <summary>
    /// Whether the last input was the pointer's, not a key's: a <c>Focus</c> the app asks for after a click focuses
    /// with no ring, as a click's own focus does, until a key is used. The host clears it on each key.
    /// </summary>
    public bool PointerLed { get; set; }

    // A pressed button, tab, option or the like takes the focus as it's pressed; a list's rows (their list holds it),
    // a text field (its own press places the caret), a menu and a toolbar inside an editor's reach keep their own ways.
    private bool FocusesOnPress(int n) =>
        IsFocusable(n) && _editors[n] == null && !IsListRow(n) && !IsListContainer(n) && _nodes[n].Part == ControlPart.None && _nodes[n].MenuPart == MenuPart.None
        && RovingGroupOf(n) is var g && (g < 0 || _nodes[g].Roving is not (Roving.List or Roving.Grid));

    private void QuietFocus(int n)
    {
        SetFocus(n);
        if (_focused != n) return;
        _quietFocus = true;
        _pressFocus = true;
        SyncPaint(RingOwner(n), interaction: true);
        if (RevealGroupAt(n) is >= 0 and int group) SyncReveals(group);
    }

    public bool PointerDown(int hitVisualId, double now)
    {
        _now = now;
        LastCommands = 0;
        int target = FindUp(NodeOf(hitVisualId), pressable: true);
        _pressKeptFocus = false;
        if (KeepsFocusAbove(NodeOf(hitVisualId))) _pressKeptFocus = _focused >= 0; // a toolbar: the editor keeps it
        else if (HandlerAbove(NodeOf(hitVisualId), InputKind.Focus) >= 0) FocusForPress(NodeOf(hitVisualId)); // a custom control takes the focus, quietly
        else if (target >= 0 && FocusesOnPress(target)) QuietFocus(target); // as a browser does: Tab goes on from here, Escape from a dialog it opened comes back
        else if (_focused >= 0) SetFocus(-1); // pointer interaction hides the keyboard focus ring
        PointerLed = true;
        _pressed = target;
        if (target >= 0) SyncInteraction(target);
        return target >= 0;
    }

    /// <summary>Returns true and the element's message if the release completes a click.</summary>
    public bool PointerUp(int hitVisualId, double now, out TMsg message)
    {
        _now = now;
        LastCommands = 0;
        message = default;
        int pressed = _pressed;
        if (pressed < 0) return false;
        _pressed = -1;
        SyncInteraction(pressed);
        int over = NodeOf(hitVisualId);
        for (int n = over; n >= 0; n = _nodes[n].Parent)
        {
            if (n != pressed) continue;
            if (!_nodes[pressed].HasClick) return false;
            if (IsFieldClick(pressed)) return FieldClick(pressed, out message);
            if (_selects[pressed] != null) return SelectClick(pressed, out message);
            PrepareHeaderClick(pressed);
            message = Click(pressed);
            return true;
        }
        return false;
    }

    /// <summary>
    /// Scrolls the scroll containers at and above <paramref name="hitVisualId"/>: each takes the part of the delta
    /// along the axes it scrolls, nearest first, and the rest goes on to the ones around it. A touchpad's scroll down
    /// over a code block that scrolls sideways moves the page, and only its sideways part moves the block. Only sends
    /// commands: the render thread animates the offsets.
    /// </summary>
    public bool Wheel(int hitVisualId, float dx, float dy, double now)
    {
        _now = now;
        LastCommands = 0;
        bool scrolled = false;
        for (int n = NodeOf(hitVisualId); n >= 0 && (dx != 0 || dy != 0); n = _nodes[n].Parent)
        {
            ScrollMode mode = _nodes[n].Layout.Scroll;
            float sx = (mode & ScrollMode.Horizontal) != 0 ? dx : 0;
            float sy = (mode & ScrollMode.Vertical) != 0 ? dy : 0;
            // A plain wheel scrolls a sideways-only row (tabs) when nothing around it scrolls down.
            bool turnsSideways = mode == ScrollMode.Horizontal && dx == 0 && !ScrollsDownAbove(n);
            if (turnsSideways)
                sx = dy;
            if (sx == 0 && sy == 0)
                continue;
            Send(CompositorCommand.Scroll(n + 1, sx, sy, now));
            scrolled = true;
            if (turnsSideways)
                break;
            if (sx != 0)
                dx = 0;
            if (sy != 0)
                dy = 0;
        }
        return scrolled;
    }

    private bool ScrollsDownAbove(int node)
    {
        for (int n = _nodes[node].Parent; n >= 0; n = _nodes[n].Parent)
        {
            if ((_nodes[n].Layout.Scroll & ScrollMode.Vertical) != 0)
                return true;
        }
        return false;
    }

    // Scrollbars and scrolling keys -------------------------------------------------------------

    private int _dragScroller = -1, _dragAxis;
    private float _dragGrab;          // pointer position minus the thumb's leading edge at grab time
    private float _dragOffset, _dragSentOffset; // recorded and last sent drag offsets
    private bool _dragPending;        // _dragOffset not sent yet
    private RectF _dragRect;          // the container's presented rect when the drag began
    private Matrix3x2 _dragToLocal = Matrix3x2.Identity; // window to the container's own space (its transforms)

    /// <summary>True while a scrollbar thumb is held.</summary>
    public bool DraggingScrollbar => _dragScroller >= 0;

    /// <summary>Extra reach outside the bar, so a 6 px thumb is not a 6 px target.</summary>
    public const float ScrollbarHitSlop = 4;

    /// <summary>
    /// Pointer pressed at (<paramref name="x"/>, <paramref name="y"/>) over <paramref name="hitVisualId"/>.
    /// On a scrollbar thumb it starts a drag; on its track it pages towards the pointer. Returns true if
    /// a scrollbar took the press (the element under it must not be pressed).
    /// </summary>
    public bool ScrollbarPointerDown(int hitVisualId, float x, float y, PresentationSnapshot snapshot, double now)
    {
        _now = now;
        LastCommands = 0;
        for (int n = NodeOf(hitVisualId); n >= 0; n = _nodes[n].Parent)
        {
            ref Node node = ref _nodes[n];
            if (node.Layout.Scrollbar <= 0 || node.Layout.Scroll == ScrollMode.None || !node.HasSentExtent) continue;
            if (!snapshot.TryGetBounds(n + 1, out RectF rect)) continue;
            snapshot.TryGetScrollOffset(n + 1, out Vector2 offset);
            snapshot.TryGetToLocal(n + 1, out Matrix3x2 toLocal);
            // Each scroller converts the window point itself, through every transform above it.
            Vector2 at = Vector2.Transform(new Vector2(x, y), toLocal);
            bool bars = false;
            for (int axis = 1; axis >= 0; axis--)
            {
                if (!Scrollbars.Track(rect, node.SentExtent, node.Layout.Scrollbar, axis, out RectF track)) continue;
                bars = true;
                RectF hit = axis == 1
                    ? new RectF(track.X - ScrollbarHitSlop, track.Y, track.Width + 2 * ScrollbarHitSlop, track.Height)
                    : new RectF(track.X, track.Y - ScrollbarHitSlop, track.Width, track.Height + 2 * ScrollbarHitSlop);
                if (!hit.Contains(at.X, at.Y)) continue;
                Scrollbars.Thumb(rect, node.SentExtent, node.Layout.Scrollbar, axis, axis == 0 ? offset.X : offset.Y, out RectF thumb);
                float p = axis == 1 ? at.Y : at.X, start = axis == 1 ? thumb.Y : thumb.X, length = axis == 1 ? thumb.Height : thumb.Width;
                if (p >= start && p < start + length)
                {
                    _dragScroller = n;
                    _dragPending = false;
                    _dragSentOffset = axis == 0 ? offset.X : offset.Y;
                    _dragAxis = axis;
                    _dragGrab = p - start;
                    _dragRect = rect;
                    _dragToLocal = toLocal;
                    Send(CompositorCommand.ScrollTo(n + 1, float.NaN, float.NaN, ScrollToMode.Snap, now, dragging: true));
                }
                else
                {
                    float page = (axis == 1 ? rect.Height : rect.Width) * PageFraction;
                    float d = p < start ? -page : page;
                    Send(CompositorCommand.ScrollTo(n + 1, axis == 0 ? d : float.NaN, axis == 1 ? d : float.NaN, ScrollToMode.AnimateBy, now));
                }
                return true;
            }
            // The innermost container showing a bar owns the press; one with nothing to scroll shows none, and an
            // outer list's bar over it still takes the press.
            if (bars) return false;
        }
        return false;
    }

    /// <summary>Pointer moved: if a thumb is held, scrolls so the thumb follows the pointer. Returns true while dragging.</summary>
    public bool ScrollbarPointerMove(float x, float y, double now)
    {
        if (!ScrollbarDragTo(x, y)) return false;
        LastCommands = 0;
        FlushScrollbarDrag(now);
        return true;
    }

    /// <summary>
    /// Pointer moved while a thumb is held: records where the list should scroll to, without sending
    /// anything. <see cref="FlushScrollbarDrag"/> sends it. Several moves can arrive per frame: the app
    /// records each and flushes once per presented frame, together with the rows for the new offset.
    /// Returns true while dragging.
    /// </summary>
    public bool ScrollbarDragTo(float x, float y)
    {
        if (_dragScroller < 0) return false;
        int n = _dragScroller;
        if (!_nodes[n].Alive) { _dragScroller = -1; return false; }
        Vector2 at = Vector2.Transform(new Vector2(x, y), _dragToLocal);
        float p = (_dragAxis == 1 ? at.Y : at.X) - _dragGrab;
        float offset = (float)Scrollbars.OffsetForThumb(_dragRect, _nodes[n].SentExtent, _nodes[n].Layout.Scrollbar, _dragAxis, p);
        if (offset == _dragSentOffset) return true;
        _dragOffset = offset;
        _dragPending = true;
        // The app sets this offset, so it knows it before the compositor presents it. A virtualised list
        // takes it at once: if the drag crossed a page, VirtualWindowsStale turns true and the caller
        // re-renders the new rows before flushing, so the rows and the scroll land in one batch.
        // Waiting for the presented offset would show the jump a frame or more before the rows.
        if (_dragAxis == 1 && _nodes[n].Virtual) _nodes[n].ScrollY = offset;
        return true;
    }

    /// <summary>True if a thumb drag has moved since it was last flushed.</summary>
    public bool ScrollbarDragPending => _dragPending && _dragScroller >= 0;

    /// <summary>Sends the recorded thumb-drag offset to the compositor.</summary>
    public void FlushScrollbarDrag(double now)
    {
        _now = now;
        if (!_dragPending || _dragScroller < 0) return;
        _dragPending = false;
        int n = _dragScroller;
        _dragSentOffset = _dragOffset;
        Send(CompositorCommand.ScrollTo(n + 1, _dragAxis == 0 ? _dragOffset : float.NaN, _dragAxis == 1 ? _dragOffset : float.NaN, ScrollToMode.Snap, now, dragging: true));
    }

    /// <summary>Ends a thumb drag. Returns true if one was in progress.</summary>
    public bool ScrollbarPointerUp(double now)
    {
        if (_dragScroller < 0) return false;
        _now = now;
        LastCommands = 0;
        FlushScrollbarDrag(now); // the last recorded position, if it was not sent yet
        int n = _dragScroller;
        _dragScroller = -1;
        if (_nodes[n].Alive) Send(CompositorCommand.ScrollTo(n + 1, float.NaN, float.NaN, ScrollToMode.Snap, now));
        return true;
    }

    /// <summary>PageUp/PageDown and track clicks move by this fraction of the viewport, keeping a little context.</summary>
    public const float PageFraction = 0.9f;

    /// <summary>Arrow keys scroll by this many logical px.</summary>
    public const float LineStep = 40;

    /// <summary>
    /// PageUp/PageDown, Home/End and Up/Down arrows scroll the container holding keyboard focus, else the
    /// one under the pointer (<paramref name="hitVisualId"/>), else the first one in the tree. Returns
    /// true if the key scrolled something.
    /// </summary>
    public bool ScrollKey(int key, int hitVisualId, double now)
    {
        if (key is not (Keys.PageUp or Keys.PageDown or Keys.Home or Keys.End or Keys.Up or Keys.Down)) return false;
        _now = now;
        LastCommands = 0;
        int s = ScrollerAbove(_focused);
        if (s < 0) s = ScrollerAbove(NodeOf(hitVisualId));
        if (s < 0)
            for (int n = 0; n >= 0 && n < _highWater; n = NextPreOrder(n))
                if (_nodes[n].Alive && (_nodes[n].Layout.Scroll & ScrollMode.Vertical) != 0) { s = n; break; }
        if (s < 0) return false;
        ref Node node = ref _nodes[s];
        float page = MathF.Max(LineStep, node.Rect.Height * PageFraction);
        int id = s + 1;
        switch (key)
        {
            case Keys.PageUp: Send(CompositorCommand.ScrollTo(id, float.NaN, -page, ScrollToMode.AnimateBy, now)); break;
            case Keys.PageDown: Send(CompositorCommand.ScrollTo(id, float.NaN, page, ScrollToMode.AnimateBy, now)); break;
            case Keys.Up: Send(CompositorCommand.ScrollTo(id, float.NaN, -LineStep, ScrollToMode.AnimateBy, now)); break;
            case Keys.Down: Send(CompositorCommand.ScrollTo(id, float.NaN, LineStep, ScrollToMode.AnimateBy, now)); break;
            case Keys.Home: Send(CompositorCommand.ScrollTo(id, float.NaN, 0, ScrollToMode.Animate, now)); break;
            case Keys.End: Send(CompositorCommand.ScrollTo(id, float.NaN, float.MaxValue, ScrollToMode.Animate, now)); break;
        }
        return true;
    }

    // Nearest vertically scrolling ancestor-or-self of n, or -1.
    private int ScrollerAbove(int n)
    {
        for (; n >= 0; n = _nodes[n].Parent)
            if ((_nodes[n].Layout.Scroll & ScrollMode.Vertical) != 0) return n;
        return -1;
    }

    // Text fields ---------------------------------------------------------------------------------

    /// <summary>Alpha multiplier of a field's placeholder text.</summary>
    public const float PlaceholderAlpha = 0.45f;

    private int _selecting = -1;      // field whose selection a held pointer is extending
    private float _stickyX = float.NaN; // Up/Down keep the caret's original x across short lines

    /// <summary>The focused text field's editor, or null (start/stop platform text input on change).</summary>
    public TextEditor? FocusedEditor => _focused >= 0 && _nodes[_focused].Alive ? _editors[_focused] : null;

    /// <summary>Visual id of the focused text field, or -1.</summary>
    public int FocusedEditorVisualId => FocusedEditor != null ? _focused + 1 : -1;

    /// <summary>
    /// Re-sends the focused field's caret, selection and composition after the app changed its editor
    /// without re-rendering (caret moves and selection never need a re-render).
    /// </summary>
    public void SyncFocusedEditor(double now)
    {
        _now = now;
        LastCommands = 0;
        if (FocusedEditor != null) SyncEditor(_focused);
        else if (FocusedRich != null) SyncRich(_focused);
    }

    // Display text = text[..caret] + preedit + text[caret..] (see Ui.TextField); indices map across it.
    private static int ToDisplay(TextEditor ed, int index) =>
        ed.Preedit.IsEmpty || index <= ed.Caret ? index : index + ed.Preedit.Length;

    private static int FromDisplay(TextEditor ed, int index)
    {
        int p = ed.Preedit.Length;
        if (p == 0 || index <= ed.Caret) return index;
        return index <= ed.Caret + p ? ed.Caret : index - p;
    }

    private int DisplayCaret(int n)
    {
        TextEditor ed = _editors[n]!;
        return _nodes[n].ShowsPlaceholder ? 0 : ed.Caret + (ed.Preedit.IsEmpty ? 0 : ed.PreeditCursor);
    }

    /// <summary>
    /// Keeps a field's caret in view (horizontal scroll of a single-line field), sends its glyphs, and
    /// while focused its caret, selection highlight and composition underline. Sends nothing unless
    /// the editor, its layout or its box changed.
    /// </summary>
    private void SyncEditor(int n)
    {
        ref Node node = ref _nodes[n];
        TextEditor? ed = _editors[n];
        TextLayout? layout = _texts[n];
        if (ed == null || layout == null || Shaper == null || !node.HasRect || !node.HasText)
        {
            SyncText(n);
            return;
        }
        ref LayoutStyle l = ref node.Layout;
        float contentW = MathF.Max(0, node.Rect.Width - l.Padding.Horizontal);
        float contentH = MathF.Max(0, node.Rect.Height - l.Padding.Vertical);
        float dy = layout.PlaceOffsetY(contentH);
        int caret = DisplayCaret(n);
        int line = layout.LineOf(caret);
        float cx = layout.CaretX(caret, line) + layout.AlignOffset(line, contentW);

        float scroll = 0;
        if (!ed.Multiline)
        {
            scroll = node.EditScrollX;
            float caretW = 1 / PixelScale;
            if (cx - scroll > contentW - caretW) scroll = cx - contentW + caretW;
            if (cx < scroll) scroll = cx;
            scroll = Math.Clamp(scroll, 0, MathF.Max(0, MathF.Max(layout.Width, cx) + caretW - contentW)); // trailing spaces count
            scroll = PixelSnap.Round(scroll * PixelScale) / PixelScale;
        }
        node.EditScrollX = scroll;
        SyncText(n);
        if (node.Layout.Scroll != ScrollMode.None) SyncScrollExtent(n);

        if (n != _focused) return;
        float ox = node.Rect.X + l.Padding.Left - node.SentRect.X - scroll;
        float oy = node.Rect.Y + l.Padding.Top - node.SentRect.Y + dy;
        var box = new Vector4(ox, oy, contentW, contentH);
        if (node.HasSentCaret && node.SentEditVersion == ed.Version && node.SentEditTextVersion == node.TextVersion && node.SentEditBox == box) return;

        float lineTop = 0, lh = layout.LineHeight;
        if (line < layout.LineCount) { lineTop = layout.Lines[line].Top; lh = layout.Lines[line].Height; }
        var caretRect = new Vector3(ox + cx, oy + lineTop, lh);
        Send(CompositorCommand.Caret(n + 1, caretRect.X, caretRect.Y, caretRect.Z, _now)); // also restarts the blink
        Send(CompositorCommand.ClearDecorations(n + 1, _now));
        if (!ed.Preedit.IsEmpty)
        {
            int start = ed.Caret;
            AddRanges(n, layout, start, start + ed.Preedit.Length, ox, oy, contentW, CommandKind.Underline);
        }
        else if (ed.HasSelection && !node.ShowsPlaceholder)
            AddRanges(n, layout, ed.SelectionStart, ed.SelectionEnd, ox, oy, contentW, CommandKind.Highlight);

        // Keep the caret visible: in the field itself once its height is bounded, else in a scroll container round it.
        if (ed.Multiline && (!node.HasSentCaret || node.SentCaret != caretRect))
            for (int s = n; s >= 0; s = _nodes[s].Parent)
            {
                if (_nodes[s].Layout.Scroll == ScrollMode.None) continue;
                RectF origin = _nodes[s].Rect;
                float x = node.SentRect.X + caretRect.X - origin.X, y = node.SentRect.Y + caretRect.Y - origin.Y;
                Send(CompositorCommand.Reveal(s + 1, new RectF(x - 4, y - 4, 8, lh + 8), _now));
                break;
            }

        node.HasSentCaret = true;
        node.SentCaret = caretRect;
        node.SentEditVersion = ed.Version;
        node.SentEditTextVersion = node.TextVersion;
        node.SentEditBox = box;
    }

    // One rect per visual line that [start, end) (display indices) covers.
    private void AddRanges(int n, TextLayout layout, int start, int end, float ox, float oy, float contentW, CommandKind kind)
    {
        ReadOnlySpan<TextLine> lines = layout.Lines;
        float px = 1 / PixelScale;
        for (int i = 0; i < lines.Length; i++)
        {
            ref readonly TextLine line = ref lines[i];
            float lh = line.Height, top = line.Top;
            if (end < line.CharStart || start > line.CharEnd || (start == end)) continue;
            if (end == line.CharStart && i > 0) continue; // ends at the start of this line: nothing on it
            int a = Math.Max(start, line.CharStart), b = Math.Min(end, line.CharEnd);
            float align = layout.AlignOffset(i, contentW);
            float x0 = layout.CaretX(a, i) + align, x1 = layout.CaretX(b, i) + align;
            if (x1 < x0) (x0, x1) = (x1, x0); // right-to-left text runs the other way
            // A selection running past the line's end (its newline or wrap) shows a sliver there.
            if (kind == CommandKind.Highlight && end > line.CharEnd) x1 += MathF.Max(4, lh * 0.25f);
            if (x1 <= x0) continue;
            RectF r = kind == CommandKind.Underline
                ? new RectF(ox + x0, oy + top + lh - 2 * px - PixelSnap.Round(lh * 0.08f * PixelScale) / PixelScale, x1 - x0, MathF.Max(1, MathF.Round(PixelScale)) / PixelScale)
                : new RectF(ox + x0, oy + top, x1 - x0, lh);
            Send(CompositorCommand.Decoration(n + 1, kind, r, _now));
        }
    }

    // Nearest text field at or above n, or -1.
    private int EditorAbove(int n)
    {
        for (; n >= 0; n = _nodes[n].Parent)
            if (_editors[n] != null) return _nodes[n].Disabled ? -1 : n;
        return -1;
    }

    // Caret index (editor coordinates) under a window point, using the field's presented position.
    private int EditorIndexAt(int n, float x, float y, PresentationSnapshot? snapshot)
    {
        ref Node node = ref _nodes[n];
        TextEditor ed = _editors[n]!;
        TextLayout? layout = _texts[n];
        if (layout == null || node.ShowsPlaceholder) return 0;
        RectF rect = snapshot != null && snapshot.TryGetBounds(n + 1, out RectF presented) ? presented : node.SentRect;
        if (snapshot != null && snapshot.TryMapToLocal(n + 1, x, y, out Vector2 at)) (x, y) = (at.X, at.Y);
        ref LayoutStyle l = ref node.Layout;
        float dy = layout.PlaceOffsetY(MathF.Max(0, node.Rect.Height - l.Padding.Vertical));
        float lx = x - rect.X - l.Padding.Left + node.EditScrollX;
        float ly = y - rect.Y - l.Padding.Top - dy;
        if (l.Scroll != ScrollMode.None && snapshot != null && snapshot.TryGetScrollOffset(n + 1, out Vector2 scrolled)) ly += scrolled.Y;
        int line = layout.LineAt(ly);
        return FromDisplay(ed, layout.HitTestLine(line, lx - layout.AlignOffset(line, MathF.Max(0, node.Rect.Width - l.Padding.Horizontal))));
    }

    /// <summary>
    /// Pointer pressed over <paramref name="hitVisualId"/>: inside a text field it focuses the field and
    /// places the caret (Shift extends the selection, a double click selects a word, a triple click
    /// everything); holding and dragging then extends the selection. Returns true if a field took the press.
    /// </summary>
    public bool EditorPointerDown(int hitVisualId, float x, float y, int clicks, KeyModifiers modifiers, PresentationSnapshot? snapshot, double now)
    {
        _now = now;
        LastCommands = 0;
        int n = EditorAbove(NodeOf(hitVisualId));
        if (n < 0 && RichPointerDown(NodeOf(hitVisualId), x, y, clicks, modifiers, snapshot)) return true;
        if (n < 0) return SelectionPointerDown(hitVisualId, x, y, clicks, modifiers, snapshot);
        ClearTextSelection();
        TextEditor ed = _editors[n]!;
        SetFocus(n);
        int index = EditorIndexAt(n, x, y, snapshot);
        if (clicks >= 3) ed.SelectAll();
        else if (clicks == 2)
        {
            if (_nodes[n].Masked) ed.SelectAll(); // the dots are one word
            else ed.SelectWord(index);
        }
        else
        {
            ed.MoveTo(index, extend: (modifiers & KeyModifiers.Shift) != 0);
            _selecting = n;
        }
        _stickyX = float.NaN;
        SyncEditor(n);
        return true;
    }

    /// <summary>While a press that began in a field is held, extends its selection to the pointer. Returns true while selecting.</summary>
    public bool EditorPointerMove(float x, float y, PresentationSnapshot? snapshot, double now)
    {
        _now = now;
        int n = _selecting;
        if (n < 0 && _richSelecting >= 0) return RichPointerMove(x, y, snapshot);
        if (n < 0)
        {
            if (!_selDragging) return false;
            LastCommands = 0;
            return SelectionPointerMove(x, y, snapshot);
        }
        if (!_nodes[n].Alive || _editors[n] == null) { _selecting = -1; return false; }
        LastCommands = 0;
        _editors[n]!.MoveTo(EditorIndexAt(n, x, y, snapshot), extend: true);
        SyncEditor(n);
        return true;
    }

    /// <summary>Ends a selection drag. Returns true if one was in progress.</summary>
    public bool EditorPointerUp()
    {
        if (_richSelecting >= 0)
        {
            _richSelecting = -1;
            return true;
        }
        if (_selecting < 0) return SelectionPointerUp();
        _selecting = -1;
        return true;
    }

    /// <summary>
    /// A key pressed while a text field has focus: caret movement, selection, deletion, clipboard
    /// (through <paramref name="host"/>), undo/redo; Escape leaves the field. Printable keys are
    /// swallowed (their characters arrive as <see cref="PlatformEventKind.TextInput"/>). Returns
    /// <see cref="EditResult.TextChanged"/> when the field must be re-rendered.
    /// </summary>
    public EditResult EditorKey(in PlatformEvent ev, ITextInputHost? host, double now)
    {
        EditResult r = EditorKeyCore(in ev, host, now);
        if (r == EditResult.TextChanged) _typed = true;
        return r;
    }

    private EditResult EditorKeyCore(in PlatformEvent ev, ITextInputHost? host, double now)
    {
        _now = now;
        TextEditor? ed = FocusedEditor;
        if (ed == null && FocusedRich != null) return ev.Kind == PlatformEventKind.KeyDown ? RichKey(in ev, host) : EditResult.None;
        if (ed == null)
        {
            if (ev.Kind != PlatformEventKind.KeyDown) return EditResult.None;
            LastCommands = 0;
            return SelectionKey(in ev, host);
        }
        LastCommands = 0;
        int n = _focused;
        bool shift = (ev.Modifiers & KeyModifiers.Shift) != 0;
        bool ctrl = (ev.Modifiers & (KeyModifiers.Ctrl | KeyModifiers.Meta)) != 0;
        int textVersion = ed.TextVersion;
        bool vertical = false;
        switch (ev.Key)
        {
            case Keys.Left:
            case Keys.Right:
            {
                // In a right-to-left paragraph Left moves forward through the text (towards its end).
                bool forward = ev.Key == Keys.Right;
                if (_texts[n] is { LineCount: > 0 } bidi && bidi.Lines[bidi.LineOf(DisplayCaret(n))].Rtl) forward = !forward;
                if (ctrl && _nodes[n].Masked) ed.Move(forward ? CaretMove.End : CaretMove.Start, shift); // words would show through the dots
                else ed.Move(forward ? (ctrl ? CaretMove.WordRight : CaretMove.Right) : (ctrl ? CaretMove.WordLeft : CaretMove.Left), shift);
                break;
            }
            case Keys.Home:
            case Keys.End:
            {
                bool home = ev.Key == Keys.Home;
                if (ctrl || !ed.Multiline || _texts[n] is not { } layout) { ed.Move(home ? CaretMove.Start : CaretMove.End, shift); break; }
                TextLine line = layout.Lines[layout.LineOf(DisplayCaret(n))];
                ed.MoveTo(FromDisplay(ed, home ? line.CharStart : line.CharEnd), shift);
                break;
            }
            case Keys.Up:
            case Keys.Down:
            {
                bool up = ev.Key == Keys.Up;
                // A one-line field with its own OnKey sees Up and Down (a search field moving through its results);
                // one without takes the caret to the start or end.
                // So does one offering suggestions, its list moving instead of its caret.
                if ((!ed.Multiline || ed.Suggesting) && !shift && _nodes[n].HasInput && _inputs[n].Key != null)
                    return EditResult.None;
                if (!ed.Multiline || _texts[n] is not { } layout) { ed.Move(up ? CaretMove.Start : CaretMove.End, shift); break; }
                int caret = DisplayCaret(n), line = layout.LineOf(caret);
                float width = MathF.Max(0, _nodes[n].Rect.Width - _nodes[n].Layout.Padding.Horizontal);
                if (float.IsNaN(_stickyX)) _stickyX = layout.CaretX(caret, line) + layout.AlignOffset(line, width);
                int target = line + (up ? -1 : 1);
                if (target < 0) ed.Move(CaretMove.Start, shift);
                else if (target >= layout.LineCount) ed.Move(CaretMove.End, shift);
                else ed.MoveTo(FromDisplay(ed, layout.HitTestLine(target, _stickyX - layout.AlignOffset(target, width))), shift);
                vertical = true;
                break;
            }
            case Keys.Backspace: ed.DeleteBackward(word: ctrl && !_nodes[n].Masked); break;
            case Keys.Delete: ed.DeleteForward(word: ctrl && !_nodes[n].Masked); break;
            case Keys.Enter:
            case Keys.KeypadEnter:
                // The app's to handle: submit, or pick the suggestion.
                if (!ed.Multiline || ed.EnterSends && !shift || ed.Suggesting) return EditResult.None;
                ed.Insert("\n");
                break;
            case Keys.Escape:
                // A field with its own OnKey sees Escape first (a search field clears on it, then can call
                // Focus(-1) to leave); one without leaves the field.
                if (_nodes[n].HasInput && _inputs[n].Key != null) return EditResult.None;
                if (InDismissible(n)) return EditResult.None; // closes the dialog or popup it is in
                SetFocus(-1);
                return EditResult.Handled;
            case Keys.Tab:
            case Keys.PageUp:
            case Keys.PageDown:
                return EditResult.None;
            case 'a' when ctrl: ed.SelectAll(); break;
            case 'c' when ctrl:
                if (ed.HasSelection && !_nodes[n].Masked) host?.SetClipboardText(ed.SelectedText); // a password isn't copied
                break;
            case 'x' when ctrl:
                if (ed.HasSelection && !_nodes[n].Masked)
                {
                    host?.SetClipboardText(ed.SelectedText);
                    ed.DeleteBackward();
                }
                break;
            case 'v' when ctrl:
                if (host != null)
                {
                    int length = host.GetClipboardText(ref _clipboard);
                    if (length > 0 && !ChipText(_clipboard.AsSpan(0, length))) ed.Insert(_clipboard.AsSpan(0, length));
                }
                break;
            case 'z' when ctrl:
                if (shift) ed.Redo();
                else ed.Undo();
                break;
            case 'y' when ctrl: ed.Redo(); break;
            default:
                // Other shortcuts belong to the app; plain keys type (their text comes separately).
                if (ctrl || (ev.Modifiers & KeyModifiers.Alt) != 0 || (ev.Key & (1 << 30)) != 0) return EditResult.None;
                return EditResult.Handled;
        }
        if (!vertical) _stickyX = float.NaN;
        if (ed.TextVersion != textVersion)
        {
            ComboEdited();
            return EditResult.TextChanged;
        }
        SyncEditor(n);
        return EditResult.Handled;
    }

    private char[] _clipboard = new char[256];

    /// <summary>
    /// <see cref="PlatformEventKind.TextInput"/> (committed text: typed over the selection) or
    /// <see cref="PlatformEventKind.TextEditing"/> (the IME's composition) for the focused field.
    /// </summary>
    public EditResult EditorText(in PlatformEvent ev, double now)
    {
        EditResult r = EditorTextCore(in ev, now);
        if (r == EditResult.TextChanged) _typed = true;
        return r;
    }

    private EditResult EditorTextCore(in PlatformEvent ev, double now)
    {
        TextEditor? ed = FocusedEditor;
        if (ed == null && FocusedRich != null)
        {
            _now = now;
            LastCommands = 0;
            return RichText(in ev);
        }
        if (ed == null) return EditResult.None;
        _now = now;
        LastCommands = 0;
        _stickyX = float.NaN;
        if (ev.Kind == PlatformEventKind.TextEditing)
        {
            int version = ed.Version;
            ed.SetPreedit(PlatformEvent.GetText(in ev), ev.EditCursor);
            return ed.Version != version ? EditResult.TextChanged : EditResult.Handled;
        }
        if (ev.Kind != PlatformEventKind.TextInput) return EditResult.None;
        if (!ed.Preedit.IsEmpty) ed.SetPreedit(default, 0);
        if (ChipText(PlatformEvent.GetText(in ev))) return EditResult.TextChanged;
        ed.Insert(PlatformEvent.GetText(in ev));
        ComboEdited();
        return EditResult.TextChanged;
    }

    /// <summary>
    /// Where the IME should put its candidate window: the focused field's caret line, in window
    /// logical px (using its presented position), and the caret's x within it.
    /// </summary>
    public bool TryGetTextInputArea(PresentationSnapshot? snapshot, out RectF area, out float caretX)
    {
        area = default;
        caretX = 0;
        if (FocusedRich != null) return RichInputArea(snapshot, out area, out caretX);
        if (FocusedEditor == null || !_nodes[_focused].HasSentCaret) return false;
        ref Node node = ref _nodes[_focused];
        RectF rect = snapshot != null && snapshot.TryGetBounds(_focused + 1, out RectF presented) ? presented : node.SentRect;
        area = new RectF(rect.X, rect.Y + node.SentCaret.Y, rect.Width, node.SentCaret.Z);
        caretX = Math.Clamp(node.SentCaret.X, 0, rect.Width);
        return true;
    }

    // Popups ---------------------------------------------------------------------------------------

    /// <summary>Gap between a popup and its anchor, and the least distance it keeps from the window edge.</summary>
    public const float PopupGap = 4;

    /// <summary>The least distance a dialog keeps from the window's edge.</summary>
    public const float DialogMargin = 24;

    private void ArrangeOverlays()
    {
        for (int i = 0; i < _overlayCount; i++)
        {
            int o = _overlays[i];
            if (_nodes[o].Alive) Arrange(o, PlaceOverlay(o));
        }
    }

    // Offset the compositor adds to visuals clipped by node c: c's own presented displacement minus its
    // scroll offset (both from the last presented frame). Zero without a snapshot or a clip ancestor.
    private Vector2 PresentedShift(int c)
    {
        if (c < 0 || Snapshot == null || !Snapshot.TryGetBounds(c + 1, out RectF presented)) return default;
        Vector2 shift = new(presented.X - _nodes[c].SentRect.X, presented.Y - _nodes[c].SentRect.Y);
        if (_nodes[c].Layout.Scroll != ScrollMode.None && Snapshot.TryGetScrollOffset(c + 1, out Vector2 scroll)) shift -= scroll;
        return shift;
    }

    // Window-space placement against the anchor's on-screen rect, converted back into the popup's own
    // scroll context (it moves with its clip ancestor's scrolling, like the anchor does).
    private RectF PlaceOverlay(int o)
    {
        ref Node node = ref _nodes[o];
        if (node.Scrim || node.Modal)
        {
            // A scrim covers the window; a dialog sits in its middle, kept DialogMargin from the edges.
            RectF screen = _nodes[0].Rect;
            RectF r = screen;
            if (node.Modal)
            {
                float dw = MathF.Min(node.Measured.X, MathF.Max(0, screen.Width - 2 * DialogMargin));
                float dh = MathF.Min(node.Measured.Y, MathF.Max(0, screen.Height - 2 * DialogMargin));
                float top = node.DialogTop > 0
                    ? MathF.Min(node.DialogTop, MathF.Max(DialogMargin, screen.Height - DialogMargin - dh))
                    : (screen.Height - dh) / 2;
                r = new RectF(MathF.Round(screen.X + (screen.Width - dw) / 2), MathF.Round(screen.Y + top), dw, dh);
            }
            Vector2 at = PresentedShift(node.SentClip);
            return new RectF(r.X - at.X, r.Y - at.Y, r.Width, r.Height);
        }
        if (node.Part == ControlPart.Toasts)
        {
            // Toasts stack up from the window's bottom right corner.
            RectF win0 = _nodes[0].Rect;
            float tw = MathF.Min(node.Measured.X, MathF.Max(0, win0.Width - 2 * ToastMargin));
            float th = MathF.Min(node.Measured.Y, MathF.Max(0, win0.Height - 2 * ToastMargin));
            Vector2 at = PresentedShift(node.SentClip);
            return new RectF(win0.Right - ToastMargin - tw - at.X, win0.Bottom - ToastMargin - th - at.Y, tw, th);
        }
        RectF a;
        float Gap = PopupGap;
        const float Margin = PopupGap;
        if (node.HasPoint)
        {
            a = new RectF(node.Point.X, node.Point.Y, 0, 0); // already in window space; opens right at the point
            Gap = 0;
        }
        else
        {
            int anchor = node.AnchorNode >= 0 && _nodes[node.AnchorNode].Alive ? node.AnchorNode : node.Parent;
            Vector2 anchorShift = PresentedShift(_nodes[anchor].SentClip);
            a = _nodes[anchor].Rect;
            a = new RectF(a.X + anchorShift.X, a.Y + anchorShift.Y, a.Width, a.Height);
        }
        RectF win = _nodes[0].Rect;

        float w = node.Measured.X, h = node.Measured.Y;
        if (node.Follow)
        {
            // A drag preview stays under the pointer: kept inside the window, never flipped to the other side.
            float fx = MathF.Max(win.X, MathF.Min(a.X, win.Right - w)), fy = MathF.Max(win.Y, MathF.Min(a.Y, win.Bottom - h));
            // On whole device pixels: at a fraction, each line of text and each icon inside snapped to pixels on its
            // own, at different moments, and they stepped a pixel against each other and the card's edges as it moved.
            Vector2 shift = PresentedShift(node.SentClip);
            float px = PixelScale;
            return new RectF(PixelSnap.Round((fx - shift.X) * px) / px, PixelSnap.Round((fy - shift.Y) * px) / px, w, h);
        }
        if (node.MatchAnchorWidth) w = MathF.Max(w, a.Width);
        w = MathF.Min(w, MathF.Max(0, win.Width - 2 * Margin));
        float x, y;
        if (node.Placement is PopupPlacement.Below or PopupPlacement.Above or PopupPlacement.BelowEnd
            or PopupPlacement.AboveEnd)
        {
            float below = win.Bottom - Margin - (a.Bottom + Gap), above = a.Y - Gap - (win.Y + Margin);
            bool down = node.Placement is PopupPlacement.Below or PopupPlacement.BelowEnd
                ? h <= below || below >= above
                : !(h <= above || above >= below);
            h = MathF.Min(h, MathF.Max(0, down ? below : above));
            y = down ? a.Bottom + Gap : a.Y - Gap - h;
            // Its start on the anchor's, or its end on the anchor's end; either way kept in the window.
            bool atEnd = node.Placement is PopupPlacement.BelowEnd or PopupPlacement.AboveEnd;
            float start = atEnd ? a.Right - w : a.X;
            x = MathF.Max(win.X + Margin, MathF.Min(start, win.Right - Margin - w));
        }
        else
        {
            h = MathF.Min(h, MathF.Max(0, win.Height - 2 * Margin));
            float right = win.Right - Margin - (a.Right + Gap), left = a.X - Gap - (win.X + Margin);
            bool toRight = node.Placement == PopupPlacement.Right
                ? w <= right || right >= left
                : !(w <= left || left >= right);
            w = MathF.Min(w, MathF.Max(0, toRight ? right : left));
            x = toRight ? a.Right + Gap : a.X - Gap - w;
            y = MathF.Max(win.Y + Margin, MathF.Min(a.Y, win.Bottom - Margin - h));
        }
        Vector2 own = PresentedShift(node.SentClip);
        return new RectF(x - own.X, y - own.Y, w, h);
    }

    // An open popup that holds the keyboard: one with OnDismiss (a menu), or a dialog.
    private bool HoldsKeys(int o) => _nodes[o].Alive && _nodes[o].Overlay && (_nodes[o].HasDismiss || _nodes[o].Modal);

    private int TopDismissible()
    {
        for (int i = _overlayCount - 1; i >= 0; i--)
        {
            int o = _overlays[i];
            if (HoldsKeys(o)) return o;
        }
        return -1;
    }

    // True when n is in the top dialog or popup: Escape there closes that, not only the field.
    private bool InDismissible(int n)
    {
        int top = TopDismissible();
        return top >= 0 && IsInside(n, top);
    }

    // The top-most open dialog, or -1.
    private int TopModal()
    {
        for (int i = _overlayCount - 1; i >= 0; i--)
        {
            int o = _overlays[i];
            if (_nodes[o].Alive && _nodes[o].Modal) return o;
        }
        return -1;
    }

    /// <summary>Visual id of the top-most open popup that has <c>OnDismiss</c>, or a dialog; -1 if none.</summary>
    public int TopPopupVisualId
    {
        get
        {
            int o = TopDismissible();
            return o < 0 ? -1 : o + 1;
        }
    }

    /// <summary>True while a dialog is open and <paramref name="hitVisualId"/> is outside it: the input goes nowhere.</summary>
    public bool ModalBlocks(int hitVisualId)
    {
        int m = TopModal();
        return m >= 0 && !IsInside(NodeOf(hitVisualId), m);
    }

    /// <summary>
    /// A press on <paramref name="hitVisualId"/>: if it is outside the top-most dismissible popup,
    /// returns that popup's dismiss message. The press should then go no further.
    /// </summary>
    public bool TryDismissOutside(int hitVisualId, out TMsg message) => TryDismissOutside(hitVisualId, out message, out _);

    /// <summary>
    /// As <see cref="TryDismissOutside(int, out TMsg)"/>, closing every open menu the press is outside of at once: the
    /// message is the outermost one's. <paramref name="insideMenu"/> is true when the press is in a menu that stays
    /// open (a submenu's parent): it then goes on to what it hit. Dialogs are never closed from outside.
    /// </summary>
    public bool TryDismissOutside(int hitVisualId, out TMsg message, out bool insideMenu)
    {
        message = default;
        insideMenu = false;
        int o = TopDismissible();
        if (o < 0 || _nodes[o].Modal) return false;
        int hit = NodeOf(hitVisualId);
        if (IsInside(hit, o)) return false;
        int target = o;
        for (int a = _nodes[o].Parent; a >= 0; a = _nodes[a].Parent)
        {
            if (!_nodes[a].Overlay) continue;
            if (_nodes[a].Modal || !_nodes[a].HasDismiss) break;
            if (IsInside(hit, a))
            {
                insideMenu = _nodes[a].MenuPart == MenuPart.Menu;
                break;
            }
            target = a;
        }
        message = _dismiss[target];
        return true;
    }

    /// <summary>Escape: the top-most dismissible popup's dismiss message (none for a dialog without <c>OnDismiss</c>).</summary>
    public bool TryDismissTop(out TMsg message)
    {
        int o = TopDismissible();
        bool has = o >= 0 && _nodes[o].HasDismiss;
        message = has ? _dismiss[o] : default;
        return has;
    }

    /// <summary>
    /// Enter, when the focus isn't on something that takes it: the click message of the open dialog's
    /// <c>Default()</c> button, or with no dialog or popup open, the window's (a window used as a dialog). False
    /// with an open popup, no default, or a disabled one.
    /// </summary>
    public bool TryDefault(out TMsg message)
    {
        message = default;
        int top = TopDismissible();
        if (top >= 0 && !_nodes[top].Modal) return false;
        if (_focused >= 0 && _editors[_focused] is { Multiline: true, EnterSends: false }) return false; // a new line, not the default
        int d = DefaultIn(top >= 0 ? top : 0);
        if (d < 0) return false;
        message = _clicks[d];
        return true;
    }

    // A dialog that asks for a line of text opens on its first single-line field; Enter there still presses the default.
    private int FieldIn(int dialog)
    {
        int end = NextOutside(dialog);
        for (int n = _nodes[dialog].FirstChild; n >= 0 && n != end; n = NextPreOrder(n))
            if (_editors[n] is { Multiline: false } && IsFocusable(n)) return n;
        return -1;
    }

    private int DefaultIn(int dialog)
    {
        int end = NextOutside(dialog);
        for (int n = _nodes[dialog].FirstChild; n >= 0 && n != end; n = NextPreOrder(n))
            if (_nodes[n].IsDefault && _nodes[n].HasClick && !_nodes[n].Disabled) return n;
        return -1;
    }

    // Context menus and shortcuts ----------------------------------------------------------------

    /// <summary>
    /// A right-button press on <paramref name="hitVisualId"/>: the context-menu message of the nearest
    /// element at or above it that has one. False if there is none, or the element (or one above it) is disabled.
    /// </summary>
    public bool TryContextMenu(int hitVisualId, out TMsg message)
    {
        message = default;
        for (int n = NodeOf(hitVisualId); n >= 0; n = _nodes[n].Parent)
        {
            if (_nodes[n].Disabled) return false;
            if (!_nodes[n].HasContextMenu) continue;
            message = _contextMenus[n];
            return true;
        }
        return false;
    }

    /// <summary>
    /// The Menu key or Shift+F10: the context-menu message of the focused element or the nearest element above it
    /// with one, and where to open it (the focused element's presented bottom-left corner, window px).
    /// </summary>
    public bool TryContextMenuFocused(out TMsg message, out Vector2 point)
    {
        message = default;
        point = default;
        if (_focused < 0 || !_nodes[_focused].Alive) return false;
        if (!TryContextMenu(_focused + 1, out message)) return false;
        // On screen as a popup anchored to it would be: its layout rect moved with its clip ancestor's scrolling.
        RectF r = _nodes[_focused].Rect;
        Vector2 shift = PresentedShift(_nodes[_focused].SentClip);
        point = new Vector2(r.X + shift.X, r.Bottom + shift.Y);
        return true;
    }

    /// <summary>
    /// A key press: the click message of the first live, enabled element whose <c>Shortcut</c> is this chord, in
    /// tree order. While a dismissible popup (a menu) is open only elements inside it count, and
    /// <paramref name="menuOpen"/> says so, so window-level shortcuts can be skipped too.
    /// </summary>
    public bool TryShortcut(int key, KeyModifiers modifiers, out TMsg message, out bool menuOpen)
    {
        message = default;
        int top = TopDismissible();
        menuOpen = top >= 0;
        int start = top >= 0 ? top : 0, end = top >= 0 ? NextOutside(top) : -1;
        if (_highWater == 0 || !_nodes[start].Alive) return false;
        for (int n = start; n >= 0 && n != end; n = NextPreOrder(n))
        {
            ref Node node = ref _nodes[n];
            if (!node.HasClick || node.Disabled || !node.Shortcut.Matches(key, modifiers)) continue;
            message = _clicks[n];
            return true;
        }
        return false;
    }

    // Menu keyboard navigation --------------------------------------------------------------------
    // A dismissible popup is modal for the keyboard: Tab and the arrow keys move focus only among its
    // focusable elements. Opening one with the keyboard (focus was on the opener, since any pointer
    // press clears focus) focuses its first item; closing it puts focus back where it was.

    // Open dismissible popups, outermost first, with the element that had focus when each opened.
    private int[] _menuPopup = new int[4];
    private int[] _menuReturn = new int[4];
    private bool[] _menuReturnQuiet = new bool[4]; // that element had a press's quiet focus, with no ring
    private int _menuDepth;
    private bool _pressKeptFocus; // the last press was in a KeepsFocus element, with something focused
    private bool _menuSwitch; // the next menu to open was asked for with Left or Right from its neighbour's

    private bool IsInside(int n, int ancestor)
    {
        for (; n >= 0; n = _nodes[n].Parent)
            if (n == ancestor) return true;
        return false;
    }

    private void TrackMenus()
    {
        // Closed ones (removed, or no longer dismissible popups): unwind, restoring focus.
        int restore = -1;
        bool restoreQuiet = false;
        bool closed = false;
        while (_menuDepth > 0)
        {
            int p = _menuPopup[_menuDepth - 1];
            if (p >= 0 && HoldsKeys(p)) break;
            --_menuDepth;
            restore = _menuReturn[_menuDepth];
            restoreQuiet = _menuReturnQuiet[_menuDepth];
            closed = true;
        }
        int top = TopDismissible();
        if (closed)
        {
            bool focusLost = _focused < 0 || (top >= 0 && !IsInside(_focused, top));
            if (focusLost && restore >= 0 && _nodes[restore].Alive && (top < 0 || IsInside(restore, top)))
            {
                // A button pressed to open the menu, and the menu closed with the pointer (a pick, a press outside):
                // the focus goes back without the ring, as a browser's :focus-visible. A key closing it shows it.
                if (restoreQuiet && PointerLed) QuietFocus(restore);
                else SetFocus(restore);
            }
        }
        // A newly opened one.
        if (top >= 0 && (_menuDepth == 0 || _menuPopup[_menuDepth - 1] != top))
        {
            if (_menuDepth == _menuPopup.Length)
            {
                Array.Resize(ref _menuPopup, _menuDepth * 2);
                Array.Resize(ref _menuReturn, _menuDepth * 2);
                Array.Resize(ref _menuReturnQuiet, _menuDepth * 2);
            }
            // Switched to with Left or Right from a neighbour's menu: focus goes back to its own title.
            int title = _nodes[top].Parent;
            bool switched = _menuSwitch && title >= 0 && _nodes[title].MenuPart == MenuPart.Title;
            _menuSwitch = false;
            _menuPopup[_menuDepth] = top;
            _menuReturnQuiet[_menuDepth] = !switched && _quietFocus;
            _menuReturn[_menuDepth++] = switched ? title : _focused;
            if (_nodes[top].SelectPart == SelectPart.List) SelectOpened(top);
            else if (_nodes[top].Part == ControlPart.FieldPopup) FieldOpened(top);
            else if (_nodes[top].Modal)
            {
                int d = FieldIn(top);
                if (d < 0) d = DefaultIn(top);
                if (d >= 0) SetFocus(d);
                else MenuEdge(top, last: false);
            }
            else if (_pressKeptFocus && !switched)
            {
                // Opened by a press in a toolbar: its first item takes the keys, without the ring; closing it gives the
                // focus back to the editor.
                _pressKeptFocus = false;
                if (MenuEdge(top, last: false) && _focused >= 0) { _quietFocus = true; SyncPaint(_focused, interaction: true); }
            }
            else if (_focused >= 0 && !_pressFocus || switched) MenuEdge(top, last: false); // a press's quiet focus isn't a keyboard open
        }
    }

    private bool MenuEdge(int menu, bool last)
    {
        int target = -1;
        int end = NextOutside(menu);
        for (int n = _nodes[menu].FirstChild; n >= 0 && n != end; n = NextPreOrder(n))
        {
            if (!IsFocusable(n)) continue;
            target = n;
            if (!last) break;
        }
        if (target < 0) return false;
        SetFocus(target);
        return true;
    }

    // The first node after n's subtree in pre-order, or -1.
    private int NextOutside(int n)
    {
        for (; n >= 0; n = _nodes[n].Parent)
            if (_nodes[n].NextSibling >= 0) return _nodes[n].NextSibling;
        return -1;
    }

    /// <summary>
    /// Keys while a dismissible popup is open: Up/Down move focus to the previous/next item (wrapping),
    /// Home/End to the first/last, Tab/Shift+Tab cycle without leaving the popup. Returns false for
    /// other keys and when no such popup is open.
    /// </summary>
    public bool MenuKey(int key, bool shift, double now)
    {
        int menu = TopDismissible();
        if (menu < 0 || _nodes[menu].Part == ControlPart.FieldPopup) return false; // a calendar's or picker's keys are its own
        _now = now;
        LastCommands = 0;
        bool inside = _focused >= 0 && IsInside(_focused, menu);
        switch (key)
        {
            case Keys.Home: return MenuEdge(menu, last: false);
            case Keys.End: return MenuEdge(menu, last: true);
            case Keys.Up:
            case Keys.Down:
            case Keys.Tab:
            {
                bool backward = key == Keys.Up || (key == Keys.Tab && shift);
                if (!inside) return MenuEdge(menu, last: backward);
                int end = NextOutside(menu), prev = -1, first = -1, last = -1, next = -1;
                bool passed = false;
                for (int n = _nodes[menu].FirstChild; n >= 0 && n != end; n = NextPreOrder(n))
                {
                    if (n == _focused) { passed = true; continue; }
                    if (!IsFocusable(n)) continue;
                    if (first < 0) first = n;
                    last = n;
                    if (!passed) prev = n;
                    else if (next < 0) next = n;
                }
                int target = backward ? (prev >= 0 ? prev : last) : (next >= 0 ? next : first);
                if (target >= 0) SetFocus(target);
                return true;
            }
            case >= 'a' and <= 'z' or >= '0' and <= '9' when _nodes[menu].MenuPart == MenuPart.Menu:
                return MenuTypeAhead(menu, (char)key);
            default:
                return false;
        }
    }

    // A letter or digit in a menu: focus moves to the next item after the focused one whose label starts with it.
    private bool MenuTypeAhead(int menu, char c)
    {
        int end = NextOutside(menu), first = -1, next = -1;
        bool passed = _focused < 0 || !IsInside(_focused, menu);
        for (int n = _nodes[menu].FirstChild; n >= 0 && n != end; n = NextPreOrder(n))
        {
            if (n == _focused) { passed = true; continue; }
            if (_nodes[n].Overlay) { n = LastInSubtree(n); continue; } // not into a submenu
            if (!IsFocusable(n) || char.ToLowerInvariant(FirstLetter(n)) != c) continue;
            if (first < 0) first = n;
            if (passed && next < 0) next = n;
        }
        int target = next >= 0 ? next : first;
        if (target >= 0) SetFocus(target);
        return true;
    }

    private int LastInSubtree(int n)
    {
        while (_nodes[n].FirstChild >= 0)
        {
            int c = _nodes[n].FirstChild;
            while (_nodes[c].NextSibling >= 0) c = _nodes[c].NextSibling;
            n = c;
        }
        return n;
    }

    // The first non-space character of the first text in n's subtree, or '\0'.
    private char FirstLetter(int n)
    {
        int end = NextOutside(n);
        for (int c = n; c >= 0 && c != end; c = NextPreOrder(c))
        {
            if (!_nodes[c].HasText || _texts[c] is not { } layout) continue;
            foreach (char ch in layout.Text)
                if (!char.IsWhiteSpace(ch)) return ch;
            return '\0';
        }
        return '\0';
    }

    // Menu bars ---------------------------------------------------------------------------------------

    // The title an open menu hangs from, through any submenus: the parent of the outermost menu holding n, if that
    // is a menu bar's title.
    private int TitleOf(int n)
    {
        int title = -1;
        for (int a = n; a >= 0; a = _nodes[a].Parent)
            if (_nodes[a].Overlay && _nodes[a].MenuPart == MenuPart.Menu)
                title = _nodes[a].Parent;
        return title >= 0 && _nodes[title].MenuPart == MenuPart.Title ? title : -1;
    }

    // The menu (popup) holding n nearest it, or -1.
    private int MenuOf(int n)
    {
        for (int a = n; a >= 0; a = _nodes[a].Parent)
            if (_nodes[a].Overlay && _nodes[a].MenuPart == MenuPart.Menu) return a;
        return -1;
    }

    // The title next to t in its bar (wrapping), or the first or last with edge; skips disabled ones.
    private int NeighbourTitle(int t, bool forward, bool edge)
    {
        int prev = -1, next = -1, first = -1, last = -1;
        bool passed = false;
        for (int c = _nodes[_nodes[t].Parent].FirstChild; c >= 0; c = _nodes[c].NextSibling)
        {
            if (c == t) passed = true;
            if (_nodes[c].MenuPart != MenuPart.Title || !IsFocusable(c)) continue;
            if (first < 0) first = c;
            last = c;
            if (c == t) continue;
            if (!passed) prev = c;
            else if (next < 0) next = c;
        }
        if (edge) return forward ? last : first;
        return forward ? (next >= 0 ? next : first) : (prev >= 0 ? prev : last);
    }

    /// <summary>
    /// Keys for menu bars, before <see cref="MenuKey"/>. On a focused title: Left and Right (Home, End) move along
    /// the bar, Down opens it (its message). In an open menu: Right on a submenu item opens it, Left in a submenu
    /// closes it, and otherwise Left and Right open the neighbouring title's menu. <paramref name="send"/> says
    /// whether <paramref name="message"/> is to be sent.
    /// </summary>
    public bool MenuBarKey(int key, KeyModifiers modifiers, double now, out bool send, out TMsg message)
    {
        send = false;
        message = default;
        if ((modifiers & (KeyModifiers.Ctrl | KeyModifiers.Alt | KeyModifiers.Meta | KeyModifiers.Shift)) != 0) return false;
        if (key is not (Keys.Left or Keys.Right or Keys.Home or Keys.End or Keys.Down)) return false;
        _now = now;
        LastCommands = 0;
        int top = TopDismissible();
        if (top >= 0)
        {
            if (_nodes[top].MenuPart != MenuPart.Menu || key is not (Keys.Left or Keys.Right)) return false;
            bool inside = _focused >= 0 && IsInside(_focused, top);
            if (key == Keys.Right && inside && _nodes[_focused].MenuPart == MenuPart.Sub && IsFocusable(_focused))
            {
                if (_nodes[_focused].Expanded)
                {
                    int sub = OpenMenuUnder(_focused);
                    if (sub >= 0) MenuEdge(sub, last: false);
                    return true;
                }
                send = true;
                message = _clicks[_focused];
                return true;
            }
            int parentMenu = _nodes[top].Parent >= 0 ? MenuOf(_nodes[top].Parent) : -1;
            if (key == Keys.Left && parentMenu >= 0 && _nodes[top].HasDismiss)
            {
                send = true;
                message = _dismiss[top];
                return true;
            }
            int title = TitleOf(top);
            if (title < 0) return false;
            int to = NeighbourTitle(title, key == Keys.Right, edge: false);
            if (to < 0 || to == title) return true;
            _menuSwitch = true;
            send = true;
            message = _clicks[to];
            return true;
        }
        if (_focused < 0 || _nodes[_focused].MenuPart != MenuPart.Title) return false;
        if (key == Keys.Down)
        {
            if (!IsFocusable(_focused)) return false;
            send = true;
            message = _clicks[_focused];
            return true;
        }
        int target = NeighbourTitle(_focused, key is Keys.Right or Keys.End, edge: key is Keys.Home or Keys.End);
        if (target >= 0) SetFocus(target);
        return true;
    }

    private int OpenMenuUnder(int item)
    {
        int end = NextOutside(item);
        for (int n = _nodes[item].FirstChild; n >= 0 && n != end; n = NextPreOrder(n))
            if (_nodes[n].Overlay && _nodes[n].MenuPart == MenuPart.Menu) return n;
        return -1;
    }

    /// <summary>F10: focuses the first title of the window's first menu bar. False if it has none.</summary>
    public bool FocusMenuBar(double now)
    {
        if (_highWater == 0 || TopDismissible() >= 0) return false;
        for (int n = 0; n >= 0; n = NextPreOrder(n))
        {
            if (_nodes[n].MenuPart != MenuPart.Bar) continue;
            for (int c = _nodes[n].FirstChild; c >= 0; c = _nodes[c].NextSibling)
            {
                if (_nodes[c].MenuPart != MenuPart.Title || !IsFocusable(c)) continue;
                _now = now;
                LastCommands = 0;
                SetFocus(c);
                return true;
            }
            return false;
        }
        return false;
    }

    /// <summary>
    /// What the pointer resting where it is asks of open menus. Over a title of a bar whose menu is open (another
    /// title's): that title's message, at once (<paramref name="delayed"/> false). Over a closed submenu item: its
    /// message; over another item of a menu with an open submenu: that submenu's dismiss message; both after a
    /// rest (<paramref name="delayed"/> true). False when nothing is asked. When the message closes another submenu
    /// and the pointer is over a closed submenu item, <see cref="MenuHoverOpensNext"/> is true: ask again once the
    /// window is described without the closed one, for the message that opens this one.
    /// </summary>
    public bool MenuHover(out TMsg message, out bool delayed)
    {
        message = default;
        delayed = false;
        MenuHoverOpensNext = false;
        int h = _hovered;
        if (h < 0 || !_nodes[h].Alive || _nodes[h].Disabled) return false;
        if (_nodes[h].MenuPart == MenuPart.Title)
        {
            if (_nodes[h].Expanded) return false;
            for (int c = _nodes[_nodes[h].Parent].FirstChild; c >= 0; c = _nodes[c].NextSibling)
            {
                if (c == h || _nodes[c].MenuPart != MenuPart.Title || !_nodes[c].Expanded) continue;
                message = _clicks[h];
                return true;
            }
            return false;
        }
        int menu = MenuOf(h);
        if (menu < 0) return false;
        delayed = true;
        // A submenu open under this menu, from another item: close it (the outermost one, which takes the rest).
        int top = TopDismissible();
        if (top >= 0 && top != menu && IsInside(top, menu) && !IsInside(top, h))
        {
            int close = top;
            for (int a = _nodes[top].Parent; a >= 0 && a != menu; a = _nodes[a].Parent)
                if (_nodes[a].Overlay && _nodes[a].HasDismiss) close = a;
            if (!_nodes[close].HasDismiss) return false;
            message = _dismiss[close];
            MenuHoverOpensNext = _nodes[h].MenuPart == MenuPart.Sub && !_nodes[h].Expanded;
            return true;
        }
        if (_nodes[h].MenuPart == MenuPart.Sub && !_nodes[h].Expanded && top == menu)
        {
            message = _clicks[h];
            return true;
        }
        return false;
    }

    /// <summary>Whether the last <see cref="MenuHover"/> closes a submenu on the way to opening the hovered one.</summary>
    public bool MenuHoverOpensNext { get; private set; }

    /// <summary>Visual id of the element the pointer is over for <see cref="MenuHover"/>, or -1.</summary>
    public int MenuHoverVisualId => _hovered >= 0 && MenuOf(_hovered) >= 0 ? _hovered + 1 : -1;

    // Tooltips -------------------------------------------------------------------------------------

    private int _tooltipOwner = -1;

    private int TooltipAbove(int n)
    {
        for (; n >= 0; n = _nodes[n].Parent)
            if (_tooltips[n] != null) return n;
        return -1;
    }

    /// <summary>
    /// Visual id of the element under the pointer whose tooltip applies (nearest ancestor-or-self with one),
    /// or -1. While a dismissible popup (a menu) is open, only elements inside it have tooltips: a tooltip
    /// for the button that opened it would cover the menu.
    /// </summary>
    public int TooltipOwnerVisualId => ActiveTooltipOwner() is int n && n >= 0 ? n + 1 : -1;

    /// <summary>Tooltip text of <see cref="TooltipOwnerVisualId"/>, or null.</summary>
    public string? TooltipText => ActiveTooltipOwner() is int n && n >= 0 ? _tooltips[n] : null;

    private int ActiveTooltipOwner()
    {
        int owner = _tooltipOwner;
        if (owner < 0) return -1;
        int o = TopDismissible();
        if (o < 0) return owner;
        for (int n = owner; n >= 0; n = _nodes[n].Parent)
            if (n == o) return owner;
        return -1;
    }

    // Held handles --------------------------------------------------------------------------------

    private int _sliding = -1; // a held column edge or colour square (sliders and dividers hold through OnDrag)

    /// <summary>True while a slider's knob, a divider, a column edge or the colour square is held.</summary>
    public bool DraggingSlider => _sliding >= 0 || _held >= 0;

    // The column edge or colour square at or above n.
    private int HandleAbove(int n)
    {
        for (; n >= 0; n = _nodes[n].Parent)
        {
            if (_nodes[n].Disabled) return -1;
            if (IsHandle(n)) return n;
            if (_nodes[n].HasInput && _inputs[n].Drag != null) return -1; // an element's own drag comes first
        }
        return -1;
    }

    private bool IsHandle(int n) => _nodes[n].Part is ControlPart.ColumnEdge or ControlPart.ColorPad && _controls[n] != null;

    // A held column edge keeps its leading edge under the pointer; the colour square follows it.
    private bool DragHandle(int n, float x, float y, bool press)
    {
        RectF rect = PresentedRect(n);
        if (_controls[n] is ColorState color)
            return rect.Width > 0 && rect.Height > 0 && color.SetSv((x - rect.X) / rect.Width, 1 - (y - rect.Y) / rect.Height);
        return DragColumnEdge(n, x, rect, press);
    }

    /// <summary>
    /// Pointer pressed over a slider (or another element with <c>OnDrag</c>), a column edge or the colour square: focuses
    /// it and holds it. Returns true if one took the press; <paramref name="changed"/> and its message if it moved.
    /// </summary>
    public bool SliderPointerDown(int hitVisualId, float x, double now, out bool changed, out TMsg message) =>
        SliderPointerDown(hitVisualId, x, float.NaN, now, out changed, out message);

    /// <summary>As <see cref="SliderPointerDown(int, float, double, out bool, out TMsg)"/>, with the pointer's y.</summary>
    public bool SliderPointerDown(int hitVisualId, float x, float y, double now, out bool changed, out TMsg message)
    {
        int n = HandleAbove(NodeOf(hitVisualId));
        if (n < 0)
        {
            if (float.IsNaN(y)) y = MiddleY(HandlerAbove(NodeOf(hitVisualId), InputKind.Drag));
            return ElementPointerDown(hitVisualId, x, y, 1, KeyModifiers.None, now, out changed, out message);
        }
        _now = now;
        LastCommands = 0;
        SetFocus(n);
        _sliding = n;
        changed = DragHandle(n, x, y, press: true);
        message = _clicks[n];
        return true;
    }

    private float MiddleY(int n)
    {
        if (n < 0) return 0;
        RectF r = PresentedRect(n);
        return r.Y + r.Height / 2;
    }

    /// <summary>While a slider (or a handle) is held, moves it to the pointer. Returns true while one is held.</summary>
    public bool SliderPointerMove(float x, out bool changed, out TMsg message) => SliderPointerMove(x, float.NaN, out changed, out message);

    /// <summary>As <see cref="SliderPointerMove(float, out bool, out TMsg)"/>, with the pointer's y.</summary>
    public bool SliderPointerMove(float x, float y, out bool changed, out TMsg message)
    {
        changed = false;
        message = default;
        int n = _sliding;
        if (n < 0)
        {
            if (float.IsNaN(y)) y = MiddleY(_held);
            return ElementPointerMove(x, y, out changed, out message);
        }
        if (!_nodes[n].Alive || !IsHandle(n)) { _sliding = -1; return false; }
        changed = DragHandle(n, x, y, press: false);
        message = _clicks[n];
        return true;
    }

    /// <summary>
    /// The pointer's shape over <paramref name="hitVisualId"/>: an element's own <c>Cursor</c>, resize arrows over a
    /// column edge, an I-beam over a text field, <paramref name="clickCursor"/> over anything else that acts on a
    /// click; while something is held, its shape.
    /// </summary>
    public PointerCursor CursorAt(int hitVisualId, PointerCursor clickCursor = PointerCursor.Default)
    {
        int n = _held >= 0 ? _held : _sliding >= 0 ? _sliding : NodeOf(hitVisualId);
        for (; n >= 0; n = _nodes[n].Parent)
        {
            ref Node node = ref _nodes[n];
            if (node.Disabled) return PointerCursor.Default;
            if (node.HasInput && _inputs[n].HasCursor) return _inputs[n].Cursor;
            if (node.Part == ControlPart.ColumnEdge) return PointerCursor.ResizeHorizontal;
            if (_editors[n] != null || node.Part == ControlPart.RichText) return PointerCursor.Text;
            if (node.HasClick) return clickCursor;
            if (node.Overlay) return PointerCursor.Default;
        }
        return PointerCursor.Default;
    }

    /// <summary>Releases a held slider or handle. Returns true if one was held.</summary>
    public bool SliderPointerUp()
    {
        if (_sliding >= 0)
        {
            _sliding = -1;
            return true;
        }
        return ElementPointerUp(float.NaN, float.NaN, cancelled: false, out _, out _);
    }

    /// <summary>
    /// Arrow, Page and Home/End keys on a focused slider. Returns true if a slider is focused and the
    /// key is one of those; <paramref name="changed"/> and its message if the value moved.
    /// </summary>
    public bool SliderKey(int key, out bool changed, out TMsg message) => SliderKey(key, KeyModifiers.None, out changed, out message);

    /// <summary>
    /// As <see cref="SliderKey(int, out bool, out TMsg)"/>, with modifiers: the focused element's step keys (a slider,
    /// a splitter divider, anything with <c>OnStep</c>), and the colour square's arrows.
    /// </summary>
    public bool SliderKey(int key, KeyModifiers modifiers, out bool changed, out TMsg message)
    {
        changed = false;
        message = default;
        if (_focused >= 0 && _nodes[_focused].Part == ControlPart.ColorPad && _controls[_focused] is ColorState pad)
            return ColorPadKey(pad, key, modifiers, out changed, out message);
        if (_focused < 0 || !_nodes[_focused].HasInput || _inputs[_focused].Step == null) return false;
        if ((modifiers & ~KeyModifiers.Shift) != 0) return false;
        if (StepOf(key, _inputs[_focused].StepAxis, out bool toStart, out bool toEnd) == 0 && !toStart && !toEnd) return false;
        int cursor = (_focused << 1) | 1; // straight to its steps, past its OnKey
        return NextKeyHandler(key, modifiers, false, ref cursor, out changed, out message, out KeyState? _);
    }

    // Keyboard focus -----------------------------------------------------------------------------

    /// <summary>Visual id of the keyboard-focused element, or -1.</summary>
    /// <summary>The focused text field's <c>OnChange</c> message, after the user edited it.</summary>
    public bool TryFocusedChange(out TMsg message)
    {
        message = default!;
        if (_focused < 0 || !_nodes[_focused].Alive || !_nodes[_focused].HasChange) return false;
        message = _changes[_focused];
        return true;
    }

    public int FocusedVisualId => _focused < 0 ? -1 : _focused + 1;

    /// <summary>
    /// The focused element shows the focus ring: it was reached with a key, not given the focus by a press, as a
    /// browser's <c>:focus-visible</c>.
    /// </summary>
    public bool FocusRingShown => _focused >= 0 && !_quietFocus && !_nodes[_focused].NoFocusRing;

    private bool IsFocusable(int n) => _nodes[n].Alive && !_nodes[n].Disabled
        && (_nodes[n].HasClick || _editors[n] != null || _nodes[n].Part is ControlPart.ColorPad or ControlPart.RichText || TakesFocus(n)
            || (IsListContainer(n) && RowNode(n, 0) < 0 && _nodes[n].FirstChild < 0)); // an empty list is a stop of its own

    private int NextPreOrder(int n)
    {
        if (_nodes[n].FirstChild >= 0) return _nodes[n].FirstChild;
        for (; n >= 0; n = _nodes[n].Parent)
            if (_nodes[n].NextSibling >= 0) return _nodes[n].NextSibling;
        return -1;
    }

    /// <summary>
    /// Moves focus to the next (or previous) clickable element in tree order, wrapping around. A radio group or
    /// tab list is one stop: Tab lands on its selected item (or its first) and the next Tab leaves it.
    /// </summary>
    public bool FocusNext(bool backward, double now)
    {
        _now = now;
        LastCommands = 0;
        return FocusNextWithin(0, -1, backward);
    }

    // Tab order over the nodes from root up to end (exclusive; -1 for the whole tree). Stops with a positive TabIndex
    // come first, lowest first, then the rest in document order; a negative TabIndex is never a stop.
    private bool FocusNextWithin(int root, int end, bool backward)
    {
        int currentGroup = _focused < 0 ? -1 : IsListContainer(_focused) ? _focused : RovingGroupOf(_focused);
        // Pass 0 finds where the focus is in the order; pass 1 picks the stop before or after it.
        long current = -1;
        int target = -1, wrap = -1;
        long targetOrder = 0, wrapOrder = 0;
        for (int pass = 0; pass < 2; pass++)
        {
            int lastGroup = -1, position = 0;
            for (int n = root; n >= 0 && n != end; n = NextPreOrder(n))
            {
                position++;
                if (!IsFocusable(n)) continue;
                int tab = TabIndexOf(n);
                long order = tab > 0 ? ((long)tab << 32) | (uint)position : (1L << 62) | (uint)position;
                if (tab < 0 || _nodes[n].MenuPart == MenuPart.Title || _nodes[n].Part is ControlPart.Header or ControlPart.Reveal or ControlPart.ChipRemove or ControlPart.ComboOption)
                {
                    // Menu titles aren't tab stops (F10 reaches the bar), nor column titles. Tab from one goes on after it.
                    if (n == _focused) current = order;
                    continue;
                }
                int g = RovingGroupOf(n);
                if (g >= 0)
                {
                    if (g == lastGroup) continue; // a group's other items: it was one stop
                    lastGroup = g;
                }
                if (n == _focused || (g >= 0 && g == currentGroup))
                {
                    current = order;
                    continue;
                }
                if (pass == 0) continue;
                int stop = g >= 0 ? RovingEntry(g) : n;
                // The wrap target: the first stop (going forward) or the last (going back).
                if (wrap < 0 || (backward ? order > wrapOrder : order < wrapOrder)) { wrap = stop; wrapOrder = order; }
                if (current < 0) continue;
                if (backward ? order < current && (target < 0 || order > targetOrder) : order > current && (target < 0 || order < targetOrder))
                {
                    target = stop;
                    targetOrder = order;
                }
            }
        }
        if (target < 0) target = wrap;
        if (target < 0) return false;
        SetFocus(target);
        return true;
    }

    // Selects ------------------------------------------------------------------------------------

    private bool _renderRequested;

    /// <summary>
    /// True once after the tree changed state the description depends on without an app message (a select's
    /// list opened or closed): the host should render again.
    /// </summary>
    public bool TakeRenderRequest()
    {
        bool r = _renderRequested;
        _renderRequested = false;
        return r;
    }

    // A click on a select's button toggles its list; on an option, picks it. Returns the select's message only
    // when the value changed.
    private bool SelectClick(int n, out TMsg message)
    {
        message = _clicks[n];
        SelectState s = _selects[n]!;
        switch (_nodes[n].SelectPart)
        {
            case SelectPart.Button:
                s.IsOpen = !s.IsOpen;
                s.OpenedByKey = false;
                _renderRequested = true;
                return false;
            case SelectPart.Option:
                return Pick(s, _nodes[n].OptionIndex);
            default:
                return false;
        }
    }

    private bool Pick(SelectState s, int index)
    {
        s.IsOpen = false;
        _renderRequested = true;
        if (s.Selected == index) return false;
        s.Selected = index;
        return true;
    }

    // The open select list on top, or -1.
    private int OpenSelectList()
    {
        int top = TopDismissible();
        return top >= 0 && _nodes[top].SelectPart == SelectPart.List && _selects[top] != null ? top : -1;
    }

    /// <summary>Escape: closes the open select list (focus goes back to its button). False if none is open.</summary>
    public bool CloseSelect()
    {
        int list = OpenSelectList();
        if (list < 0) return false;
        _selects[list]!.IsOpen = false;
        _renderRequested = true;
        FocusButtonFrom(list);
        return true;
    }

    // A list closing with focus inside it (the keyboard was used in it) hands focus to its select's button, even
    // when the pointer opened it and nothing had focus before.
    private void FocusButtonFrom(int list)
    {
        if (_focused < 0 || !IsInside(_focused, list)) return;
        for (int n = _nodes[list].Parent; n >= 0; n = _nodes[n].Parent)
            if (_nodes[n].SelectPart == SelectPart.Button) { SetFocus(n); return; }
    }

    /// <summary>
    /// A press on <paramref name="hitVisualId"/> while a select's list is open: outside the list (its button
    /// included) it closes the list, and the press goes no further.
    /// </summary>
    public bool CloseSelectOutside(int hitVisualId)
    {
        CloseComboOutside(hitVisualId);
        if (CloseFieldOutside(hitVisualId)) return true;
        int list = OpenSelectList();
        if (list < 0) return false;
        for (int n = NodeOf(hitVisualId); n >= 0; n = _nodes[n].Parent)
            if (n == list) return false;
        _selects[list]!.IsOpen = false;
        _renderRequested = true;
        return true;
    }

    // A list just opened: the selected option is brought into view, and focused when the keyboard opened it.
    private void SelectOpened(int list)
    {
        SelectState s = _selects[list]!;
        int option = FindOption(list, s.Selected);
        if (option < 0 || !IsFocusable(option)) option = MenuFirst(list);
        if (option < 0) return;
        if (s.OpenedByKey) SetFocus(option);
        else RevealInScroller(option);
    }

    private int MenuFirst(int menu)
    {
        int end = NextOutside(menu);
        for (int n = _nodes[menu].FirstChild; n >= 0 && n != end; n = NextPreOrder(n))
            if (IsFocusable(n)) return n;
        return -1;
    }

    private int FindOption(int list, int index)
    {
        int end = NextOutside(list);
        for (int n = _nodes[list].FirstChild; n >= 0 && n != end; n = NextPreOrder(n))
            if (_nodes[n].SelectPart == SelectPart.Option && _nodes[n].OptionIndex == index) return n;
        return -1;
    }

    /// <summary>
    /// Keys for selects. On a closed select's button: Space, Enter, Alt+Down or Alt+Up open its list; Up, Down,
    /// Home and End change the value (<paramref name="picked"/> and the select's message). While a list is open:
    /// Enter or Space picks the focused option, Alt+Up closes, and typing the start of a label moves to it; the
    /// arrows, Home and End are the menu keys. Returns true when the key was used.
    /// </summary>
    public bool SelectKey(int key, KeyModifiers modifiers, double now, out bool picked, out TMsg message)
    {
        picked = false;
        message = default;
        _now = now;
        bool alt = (modifiers & KeyModifiers.Alt) != 0;
        bool plain = (modifiers & (KeyModifiers.Ctrl | KeyModifiers.Alt | KeyModifiers.Meta)) == 0;
        int list = OpenSelectList();
        if (list >= 0)
        {
            LastCommands = 0;
            SelectState s = _selects[list]!;
            bool onOption = _focused >= 0 && IsInside(_focused, list) && _nodes[_focused].SelectPart == SelectPart.Option;
            if (key is Keys.Enter or Keys.Space && plain)
            {
                if (!onOption) return CloseSelect();
                TMsg changed = _clicks[_focused];
                picked = Pick(s, _nodes[_focused].OptionIndex);
                message = changed;
                FocusButtonFrom(list);
                return true;
            }
            if (key == Keys.Up && alt) return CloseSelect();
            // Opened with the mouse, nothing in the list has focus yet: Up and Down move from the value, as they
            // would had it been opened with the keyboard.
            if (!onOption && plain && key is Keys.Down or Keys.Up)
            {
                int to = NextEnabled(s.Options, s.Selected, key == Keys.Down ? +1 : -1);
                int n = FindOption(list, to >= 0 ? to : s.Selected);
                if (n >= 0) SetFocus(n);
                return true;
            }
            if (plain && key is > 0x20 and < 0x7F) return TypeAhead(list, s, (char)key, now); // printable keys are ASCII codes
            return false;
        }
        if (_focused < 0 || _selects[_focused] is not { } state || _nodes[_focused].SelectPart != SelectPart.Button || _nodes[_focused].Disabled) return false;
        LastCommands = 0;
        if ((key is Keys.Enter or Keys.Space && plain) || (alt && key is Keys.Down or Keys.Up))
        {
            state.IsOpen = true;
            state.OpenedByKey = true;
            _renderRequested = true;
            return true;
        }
        if (!plain) return false;
        SelectOption[] options = state.Options;
        int target;
        switch (key)
        {
            case Keys.Down: target = NextEnabled(options, state.Selected, +1); break;
            case Keys.Up: target = NextEnabled(options, state.Selected, -1); break;
            case Keys.Home: target = NextEnabled(options, -1, +1); break;
            case Keys.End: target = NextEnabled(options, options.Length, -1); break;
            default: return false;
        }
        if (target < 0 || target == state.Selected) return true;
        state.Selected = target;
        picked = true;
        message = _clicks[_focused];
        return true;
    }

    private static int NextEnabled(SelectOption[] options, int from, int step)
    {
        for (int i = from + step; i >= 0 && i < options.Length; i += step)
            if (!options[i].Disabled) return i;
        return -1;
    }

    // Typing in an open list moves to the next option whose label starts with what was typed in the last second.
    // The same letter again cycles through the options starting with it.
    private bool TypeAhead(int list, SelectState s, char c, double now)
    {
        if (now - s.TypedAt > 1 || s.TypedLength == s.Typed.Length) s.TypedLength = 0;
        s.TypedAt = now;
        s.Typed[s.TypedLength++] = c;
        ReadOnlySpan<char> typed = s.Typed.AsSpan(0, s.TypedLength);
        bool repeated = true;
        for (int i = 1; i < typed.Length; i++) repeated &= char.ToLowerInvariant(typed[i]) == char.ToLowerInvariant(typed[0]);
        if (repeated) typed = typed[..1];
        SelectOption[] options = s.Options;
        int current = _focused >= 0 && IsInside(_focused, list) && _nodes[_focused].SelectPart == SelectPart.Option ? _nodes[_focused].OptionIndex : s.Selected;
        int start = repeated ? current + 1 : current;
        for (int k = 0; k < options.Length; k++)
        {
            int i = ((start + k) % options.Length + options.Length) % options.Length;
            if (options[i].Disabled || !options[i].Label.AsSpan().StartsWith(typed, StringComparison.OrdinalIgnoreCase)) continue;
            int n = FindOption(list, i);
            if (n >= 0) SetFocus(n);
            break;
        }
        return true;
    }

    // Roving groups (radio groups, tab lists) ----------------------------------------------------

    /// <summary>The radio group or tab list <paramref name="n"/> is an item of, or -1.</summary>
    private int RovingGroupOf(int n)
    {
        for (int a = _nodes[n].Parent; a >= 0; a = _nodes[a].Parent)
            if (_nodes[a].Roving != Roving.None) return a;
        return -1;
    }

    // Where Tab enters a group: its selected item, else its first.
    private int RovingEntry(int g)
    {
        if (_nodes[g].Roving == Roving.Grid)
        {
            int day = CalendarFocusCell(g);
            if (day >= 0) return day;
        }
        if (_nodes[g].Roving == Roving.List)
        {
            int current = RowNode(g, CurrentRow(g));
            if (current >= 0) return current;
        }
        int end = NextOutside(g), first = -1;
        for (int n = _nodes[g].FirstChild; n >= 0 && n != end; n = NextPreOrder(n))
        {
            if (!IsFocusable(n)) continue;
            if (_nodes[n].Checked) return n;
            if (first < 0) first = n;
        }
        return first;
    }

    // The group's enabled items before and after `from` (wrapping round), and its first and last.
    private void RovingNeighbours(int g, int from, out int prev, out int next, out int first, out int last)
    {
        int end = NextOutside(g);
        prev = next = first = last = -1;
        bool passed = false;
        for (int n = _nodes[g].FirstChild; n >= 0 && n != end; n = NextPreOrder(n))
        {
            if (n == from) passed = true;
            if (!IsFocusable(n)) continue;
            if (first < 0) first = n;
            last = n;
            if (n == from) continue;
            if (!passed) prev = n;
            else if (next < 0) next = n;
        }
        if (prev < 0) prev = last;
        if (next < 0) next = first;
    }

    /// <summary>
    /// Arrow keys on an item of a radio group (Up, Down, Left, Right), tab list (Left, Right, Home, End) or list box
    /// (Up, Down, Home, End, stopping at its ends): moves focus to the next enabled item, wrapping, and returns its
    /// click message (selection follows focus).
    /// Ctrl+Tab and Ctrl+Shift+Tab select the next or previous tab of the tab list nearest the focus, wherever
    /// the focus is (true with <paramref name="moved"/> false when there is nothing to move to).
    /// </summary>
    public bool RovingKey(int key, KeyModifiers modifiers, double now, out bool moved, out TMsg message)
    {
        moved = false;
        message = default;
        bool ctrlTab = key == Keys.Tab && (modifiers & KeyModifiers.Ctrl) != 0;
        int g, from;
        if (ctrlTab)
        {
            g = NearestTabList();
            if (g < 0) return false;
            from = SelectedItem(g);
        }
        else
        {
            if (_focused < 0 || (modifiers & (KeyModifiers.Ctrl | KeyModifiers.Alt | KeyModifiers.Meta)) != 0) return false;
            g = RovingGroupOf(_focused);
            if (g < 0 || _nodes[g].Roving is Roving.List or Roving.Grid) return false;
            from = _focused;
        }
        Roving kind = _nodes[g].Roving;
        bool forward;
        bool edge = false;
        switch (key)
        {
            case Keys.Tab when ctrlTab: forward = (modifiers & KeyModifiers.Shift) == 0; break;
            case Keys.Right or Keys.Left when kind == Roving.Options: return false;
            case Keys.Down when kind == Roving.Tabs && _nodes[g].Layout.Direction == Axis.Column: forward = true; break;
            case Keys.Up when kind == Roving.Tabs && _nodes[g].Layout.Direction == Axis.Column: forward = false; break;
            case Keys.Right: forward = true; break;
            case Keys.Left: forward = false; break;
            case Keys.Down when kind is Roving.Radio or Roving.Options: forward = true; break;
            case Keys.Up when kind is Roving.Radio or Roving.Options: forward = false; break;
            case Keys.Home when kind != Roving.Radio: forward = false; edge = true; break;
            case Keys.End when kind != Roving.Radio: forward = true; edge = true; break;
            default: return false;
        }
        _now = now;
        LastCommands = 0;
        RovingNeighbours(g, from, out int prev, out int next, out int first, out int last);
        // A list box stops at its ends rather than wrapping round, as a list does.
        if (kind == Roving.Options && !edge && from == (forward ? last : first)) return true;
        // Home or End in a long virtual list box: its end row isn't realised, so scroll it in and move once it is.
        if (kind == Roving.Options && edge && _nodes[g].Virtual)
        {
            int row = forward ? _nodes[g].VCount - 1 : 0;
            if (row >= 0 && (row < _nodes[g].VFirst || row >= _nodes[g].VEnd))
            {
                RevealRowOf(g, row, now);
                _edgeGroup = g;
                _edgeForward = forward;
                _edgeUntil = now + 1;
                return true;
            }
        }
        int target = edge ? (forward ? last : first) : (forward ? next : prev);
        if (target < 0 || target == from && _nodes[target].Checked) return true;
        if (!ctrlTab || RovingGroupOf(_focused < 0 ? 0 : _focused) == g) SetFocus(target);
        moved = true;
        message = _clicks[target];
        return true;
    }

    // The focused element went with its subtree (a layout dropping it at a narrow width, a step of a form): the
    // identity paths of what held it, nearest first, so after the update focus goes to the nearest that's still
    // there rather than nowhere, where Tab would start again from the top of the window.
    private readonly long[] _orphanPaths = new long[16];
    private int _orphanCount;
    private bool _orphanQuiet; // the focus that went was placed by a press, so where it goes shows no ring either

    private void OrphanFocus(int n)
    {
        _orphanCount = 0;
        _orphanQuiet = _quietFocus;
        for (int a = _nodes[n].Parent; a >= 0 && _orphanCount < _orphanPaths.Length; a = _nodes[a].Parent)
            if (_nodes[a].Alive) _orphanPaths[_orphanCount++] = _nodes[a].Path;
    }

    private void ApplyOrphanFocus()
    {
        int count = _orphanCount;
        if (count == 0) return;
        _orphanCount = 0;
        if (_focused >= 0) return; // something placed it already: a dialog shutting gives it back to its opener
        for (int i = 0; i < count; i++)
        {
            long path = _orphanPaths[i];
            for (int a = 0; a < _highWater; a++)
            {
                if (!_nodes[a].Alive || _nodes[a].Path != path) continue;
                int end = NextOutside(a);
                for (int c = _nodes[a].FirstChild; c >= 0 && c != end; c = NextPreOrder(c))
                {
                    if (!IsFocusable(c) || OverlayAbove(c) != OverlayAbove(a)) continue; // not into a popup that's open
                    int g = RovingGroupOf(c);
                    SetFocus(g >= 0 && IsInside(g, a) && RovingEntry(g) is var entry and >= 0 ? entry : c);
                    if (_orphanQuiet)
                    {
                        _quietFocus = true;
                        SyncPaint(RingOwner(_focused), interaction: true);
                    }
                    return;
                }
                break;
            }
        }
    }

    private int OverlayAbove(int n)
    {
        for (int a = n; a >= 0; a = _nodes[a].Parent)
            if (_nodes[a].Overlay) return a;
        return -1;
    }

    private int _edgeGroup = -1;     // a virtual list box scrolling to an end row for Home or End
    private bool _edgeForward;
    private double _edgeUntil;

    // After a render: if the end row Home or End scrolled to is realised now, focus and select it.
    private void ApplyPendingEdge()
    {
        int g = _edgeGroup;
        if (g < 0) return;
        if (!_nodes[g].Alive || !_nodes[g].Virtual || _now > _edgeUntil) { _edgeGroup = -1; return; }
        int row = _edgeForward ? _nodes[g].VCount - 1 : 0;
        if (row < _nodes[g].VFirst || row >= _nodes[g].VEnd) return;
        _edgeGroup = -1;
        RovingNeighbours(g, -1, out _, out _, out int first, out int last);
        int target = _edgeForward ? last : first;
        if (target < 0) return;
        SetFocus(target);
        if (!_nodes[target].Checked) QueueMessage(_clicks[target]);
    }

    private int SelectedItem(int g)
    {
        int end = NextOutside(g);
        for (int n = _nodes[g].FirstChild; n >= 0 && n != end; n = NextPreOrder(n))
            if (_nodes[n].HasClick && _nodes[n].Checked) return n;
        return -1;
    }

    // The tab list Ctrl+Tab works on: the one holding the focus, else the first beside the focus or one of its
    // ancestors (a tab list next to its panel), else the window's first.
    private int NearestTabList()
    {
        for (int a = _focused; a >= 0; a = _nodes[a].Parent)
        {
            if (_nodes[a].Roving == Roving.Tabs) return a;
            int p = _nodes[a].Parent;
            if (p < 0) break;
            for (int c = _nodes[p].FirstChild; c >= 0; c = _nodes[c].NextSibling)
                if (_nodes[c].Alive && _nodes[c].Roving == Roving.Tabs) return c;
        }
        for (int n = 0; n >= 0; n = NextPreOrder(n))
            if (_nodes[n].Roving == Roving.Tabs) return n;
        return -1;
    }

    /// <summary>Focuses the element with this visual id (-1 clears focus).</summary>
    public void Focus(int visualId, double now)
    {
        _now = now;
        LastCommands = 0;
        int n = NodeOf(visualId);
        SetFocus(n >= 0 && IsFocusable(n) ? n : -1);
    }

    // Inside a dismissible popup that isn't a dialog: a menu or a context menu.
    private bool InPopup(int n)
    {
        for (int a = n; a >= 0; a = _nodes[a].Parent)
            if (_nodes[a].Overlay) return _nodes[a].HasDismiss && !_nodes[a].Modal;
        return false;
    }

    private int _parkedSelection = -1; // a text whose selection still shows while a menu has the focus

    // The focus left the menu for somewhere other than the parked text: its selection goes.
    private void UnparkSelection()
    {
        int p = _parkedSelection;
        _parkedSelection = -1;
        if (!_nodes[p].Alive) return;
        if (_nodes[p].Part == ControlPart.RichText) RichBlurred(p);
        else Send(CompositorCommand.ClearDecorations(p + 1, _now));
    }

    private void SetFocus(int n)
    {
        int old = _focused;
        if (old == n) return;
        _focused = n;
        _quietFocus = false;
        _pressFocus = false;
        // Focus going into or out of a row shows or hides the row's ShowOnHover elements.
        int leftGroup = old >= 0 && _nodes[old].Alive ? RevealGroupAt(old) : -1, enteredGroup = RevealGroupAt(n);
        if (leftGroup != enteredGroup)
        {
            if (leftGroup >= 0) SyncReveals(leftGroup);
            if (enteredGroup >= 0) SyncReveals(enteredGroup);
        }
        _semanticChanges++;
        SyncToasts();
        _stickyX = float.NaN;
        // Focus going into a menu or a context menu leaves a text's selection showing, as Qt and GTK do: only the
        // caret goes. The selection goes once the focus lands anywhere else.
        bool toMenu = n >= 0 && InPopup(n);
        if (_parkedSelection >= 0 && !toMenu && _parkedSelection != n) UnparkSelection();
        if (_parkedSelection == n) _parkedSelection = -1;
        if (old >= 0 && _nodes[old].Alive)
        {
            SyncPaint(old, interaction: true);
            if (RingOwner(old) != old) SyncPaint(RingOwner(old), interaction: true);
            FieldBlurred(old);
            bool park = toMenu && (_editors[old] is { HasSelection: true } || (_nodes[old].Part == ControlPart.RichText && Rich(old).HasSelection));
            if (park)
            {
                _parkedSelection = old;
                if (_nodes[old].Part == ControlPart.RichText) RichParked(old);
                else if (_nodes[old].HasSentCaret) Send(CompositorCommand.Caret(old + 1, 0, 0, 0, _now));
                _nodes[old].HasSentCaret = false; // all of it is sent again if the focus comes back
            }
            else
            {
                if (_nodes[old].Part == ControlPart.RichText) RichBlurred(old);
                if (_nodes[old].HasSentCaret)
                {
                    Send(CompositorCommand.Caret(old + 1, 0, 0, 0, _now));
                    Send(CompositorCommand.ClearDecorations(old + 1, _now));
                    _nodes[old].HasSentCaret = false;
                }
            }
        }
        if (n < 0) return;
        SyncPaint(n, interaction: true);
        if (RingOwner(n) != n) SyncPaint(RingOwner(n), interaction: true);
        if (_editors[n] != null) SyncEditor(n);
        else if (_nodes[n].Part == ControlPart.RichText) SyncRich(n);
        RevealInScroller(n);
    }

    // Brings n into view inside the nearest scroll container.
    private void RevealInScroller(int n)
    {
        for (int s = _nodes[n].Parent; s >= 0; s = _nodes[s].Parent)
        {
            if (_nodes[s].Layout.Scroll == ScrollMode.None) continue;
            RectF r = _nodes[n].Rect, origin = _nodes[s].Rect;
            const float Margin = 8;
            Send(CompositorCommand.Reveal(s + 1, new RectF(r.X - origin.X - Margin, r.Y - origin.Y - Margin, r.Width + 2 * Margin, r.Height + 2 * Margin), _now));
            break;
        }
    }

    /// <summary>Enter/Space on the focused element: returns its click message.</summary>
    public bool TryActivateFocused(out TMsg message)
    {
        if (_focused >= 0 && _nodes[_focused].Alive && _nodes[_focused].HasClick && !_nodes[_focused].Disabled)
        {
            PrepareHeaderClick(_focused);
            message = Click(_focused);
            return true;
        }
        message = default;
        return false;
    }

    // Window parts ---------------------------------------------------------------------------------

    private WindowPart _windowAction;

    // A click's message, noting a caption button's part for the host (TakeWindowAction).
    private TMsg Click(int n)
    {
        WindowPart part = _nodes[n].WindowPart;
        _windowAction = part > WindowPart.TitleBar ? part : WindowPart.None;
        return _clicks[n];
    }

    /// <summary>
    /// The caption button (minimize, maximize, close) the click just delivered was, once: the host does it in place of
    /// the click's message. None for any other click.
    /// </summary>
    public WindowPart TakeWindowAction()
    {
        WindowPart part = _windowAction;
        _windowAction = WindowPart.None;
        return part;
    }

    /// <summary>
    /// <see cref="WindowPart.TitleBar"/> when a press at <paramref name="hitVisualId"/> belongs to the window's title bar:
    /// the nearest element at or above it marked <c>WindowDrag()</c>, with nothing between that takes the press itself
    /// (a click, focus, a drag, a context menu, text). None otherwise.
    /// </summary>
    public WindowPart WindowPartAt(int hitVisualId)
    {
        for (int n = NodeOf(hitVisualId); n >= 0; n = _nodes[n].Parent)
        {
            ref Node node = ref _nodes[n];
            if (node.WindowPart != WindowPart.None) return node.WindowPart == WindowPart.TitleBar ? WindowPart.TitleBar : WindowPart.None;
            if (node.HasClick || node.Draggable || node.HasInput || node.HasContextMenu || node.Selectable || node.Part != ControlPart.None
                || _editors[n] != null || IsFocusable(n))
                return WindowPart.None;
        }
        return WindowPart.None;
    }

    // An element's hover or press changed: repaint it and the SharesHover elements that follow it.
    private void SyncInteraction(int n)
    {
        SyncPaint(n, interaction: true);
        if (_nodes[n].HasSharers) SyncSharers(n);
    }

    private void SyncSharers(int owner)
    {
        for (int c = _nodes[owner].FirstChild; c >= 0; c = _nodes[c].NextSibling)
        {
            ref Node x = ref _nodes[c];
            if (x.Paint.SharesHover && x.HasSentPaint) SyncPaint(c, interaction: true);
            if (!x.HasClick && !x.Paint.HasHoverFill || x.Paint.SharesHover) SyncSharers(c); // below another owner: its own
        }
    }

    // ShowOnHover --------------------------------------------------------------------------------

    // The nearest element at or above n that shows ShowOnHover elements, or -1.
    private int RevealGroupAt(int n)
    {
        for (; n >= 0; n = _nodes[n].Parent)
            if (_nodes[n].RevealGroup) return _nodes[n].Disabled ? -1 : n;
        return -1;
    }

    // Shows the group's ShowOnHover elements and hides the last group's; true if it changed.
    private bool Reveal(int group)
    {
        if (group == _revealGroup) return false;
        int old = _revealGroup;
        _revealGroup = group;
        _revealHandover = old >= 0 && group >= 0;
        if (old >= 0 && _nodes[old].Alive) SyncReveals(old);
        if (group >= 0) SyncReveals(group);
        return true;
    }

    // Repaints the ShowOnHover elements below a group, down to the next group.
    private void SyncReveals(int group)
    {
        for (int c = _nodes[group].FirstChild; c >= 0; c = _nodes[c].NextSibling)
        {
            if ((_nodes[c].Paint.ShowOnHover || _nodes[c].Paint.HideOnHover) && _nodes[c].HasSentPaint)
                SyncPaint(c, interaction: true);
            if (!_nodes[c].RevealGroup) SyncReveals(c);
        }
    }

    // A ShowOnHover element shows while its group is under the pointer or holds the focus, unless a press gave the
    // focus: a clicked action keeps it, quietly, and hides with its row once the pointer leaves.
    private bool Revealed(int n)
    {
        int group = FindUp(_nodes[n].Parent, pressable: false);
        return group >= 0 && (group == _revealGroup || _focused >= 0 && !_pressFocus && IsInside(_focused, group));
    }

    // Nearest ancestor-or-self that reacts to hover (pressable: false) or to a press (true). No
    // delegate: even a cached static lambda allocates its delegate on first use.
    private int FindUp(int n, bool pressable)
    {
        for (; n >= 0; n = _nodes[n].Parent)
        {
            ref Node x = ref _nodes[n];
            if (x.Disabled) return -1;
            if (x.Paint.SharesHover) continue; // it follows the one above
            if (x.HasClick || (pressable ? x.Paint.HasPressedFill || x.Draggable : x.Paint.HasHoverFill)) return n;
            // An edge to drag or double-click is hovered as a button is: its showOnHover line comes up.
            if (!pressable && x.HasInput && (_inputs[n].Drag != null || _inputs[n].HasDoubleClick)) return n;
        }
        return -1;
    }

    private int NodeOf(int visualId)
    {
        int n = visualId - 1;
        return n >= 0 && n < _highWater && _nodes[n].Alive ? n : -1;
    }

    // Inspection (tests, tooling) ----------------------------------------------------------------

    /// <summary>Visual id of the child of <paramref name="parentVisualId"/> with explicit int key <paramref name="key"/>, or -1.</summary>
    public int FindChild(int parentVisualId, int key) =>
        _byKey.TryGetValue(new NodeKey(parentVisualId - 1, (1L << 62) | (uint)key), out int n) ? n + 1 : -1;

    /// <summary>Visual id of the <paramref name="index"/>-th child of <paramref name="parentVisualId"/>, or -1.</summary>
    public int ChildAt(int parentVisualId, int index)
    {
        int p = NodeOf(parentVisualId);
        if (p < 0) return -1;
        for (int c = _nodes[p].FirstChild; c >= 0; c = _nodes[c].NextSibling, index--)
            if (index == 0) return c + 1;
        return -1;
    }

    /// <summary>
    /// The layout rectangle of the first element that is <paramref name="part"/> (a caption button, <c>Ui.WindowButtons</c>),
    /// in logical px; false when there is none. Walks the tree without allocating.
    /// </summary>
    public bool TryGetWindowPartRect(WindowPart part, out RectF rect)
    {
        rect = default;
        if (NodeCount == 0) return false;
        for (int n = 0; n >= 0;)
        {
            if (_nodes[n].WindowPart == part) { rect = _nodes[n].Rect; return true; }
            if (_nodes[n].FirstChild >= 0) { n = _nodes[n].FirstChild; continue; }
            while (n >= 0 && _nodes[n].NextSibling < 0) n = _nodes[n].Parent;
            if (n >= 0) n = _nodes[n].NextSibling;
        }
        return false;
    }

    /// <summary>Target layout rectangle (not the animated, presented one).</summary>
    public RectF LayoutRect(int visualId)
    {
        int n = NodeOf(visualId);
        return n < 0 ? default : _nodes[n].Rect;
    }
}
