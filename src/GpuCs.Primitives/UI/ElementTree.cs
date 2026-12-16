using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using GpuCs.Compositing;
using GpuCs.Imaging;
using GpuCs.Motion;
using GpuCs.Platform;
using GpuCs.Text;

namespace GpuCs.UI;

/// <summary>
/// What a text-field input did: nothing (not for the field), handled, or changed the text (re-render).
/// </summary>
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

    /// <summary>
    /// <see cref="FeedbackSoft"/> for opacity, shorter for the reason <see cref="FeedbackFadeOpacity"/> is.
    /// </summary>
    public static readonly SpringSpec FeedbackSoftOpacity = SpringSpec.Decay(0.025);

    /// <summary>
    /// Every colour, the window's own included, moves to a new theme together on this, with no bounce.
    /// </summary>
    public static readonly SpringSpec ThemeFade = new(0.3, 0);

    /// <summary>
    /// <see cref="MotionMode.Full"/> (the default): every change to an element's bounds or paint springs, on the
    /// theme's spring or an <c>Animate</c> one, what comes into a parent on screen fades in, what goes fades out
    /// where it was (growing into or shrinking out of its place when something after it moves), and a theme change
    /// fades; an element inherits this from its parent, <c>Snap</c> turning it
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
        public uint Made;               // which node made in this tree it is: a visual id's slot is used again
        public bool Alive;
        public bool IsNew;
        public int MorphFrom;           // 1 + index in _morphFrom this update when it starts from a morph source
        public int ReplacedBy;          // 1 + the node that took its key this update (a button that became a spinner)
        public bool ReplacerLoops;      //   and whether that one loops
        public uint MorphGeneration;    // == _generation: this update it (or an ancestor) morphs, its contents
        public Vector2 MorphShift;      //   start shifted by this (the source's corner less its own)
        public SpringSpec MorphSpec;
        public RectF MorphSource;       //   the rect it morphs from, when it is the element that replaces another
        public uint JumpGeneration;     // == _generation: this update it moved at once, and its contents go with it
        public uint SpringGeneration;   // == _generation: this update it moves on a spring, and what keeps its place
                                        //   in it goes on that spring
        public Vector2 Jump;            // how far it moved this update
        public int RowIndex;            // a virtual list's row: its index when last described
        // == _generation: it comes into a list whose rows move, from EnterShift off its place
        public uint EnterGeneration;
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
        public bool HasExtras;         // the last render gave it some of PaintExtras: in _extras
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
        public Vector2 Gutter;          // Scrollbars(gutter: true): the strip kept for the bars, right and bottom
        public Vector2 SentGutter;
        public long Path;               // identity path, as the builder computes it
        public bool Virtual;            // a Virtualize() list: children are rows VFirst.. at a fixed stride
        public int VCount;
        public float VRowHeight;
        public int[]? VHeaders;         // VirtualHeaders(): the tree's own copy, ascending
        public int VHeaderCount;
        public float VHeaderHeight;
        public int VFirst, VEnd;        // the window the last description realised
        public bool IsSection;          // RowsNearView: rows SectionFirst.. of its keys described (Sections)
        public long SectionPath;        // what the render asks for it by
        public int SectionFirst, SectionEnd;
        public float SectionAbove;      // the padding it was given for the rows above them
        // Virtualize(rows, edges): rows of their own heights, measured as they're laid out
        public ListRows? VRows;
        public int VRowsVersion;        // its Version as last laid out
        public long ShiftedUntil;       // a snapshot frame: offsets presented before it may not have the last shift yet
        public bool SentStick;          // StickToEnd() as last sent with the extent
        public bool RevealGroup;        // has ShowOnHover elements below it that it shows while hovered
        public bool HasSharers;         // has SharesHover elements below it that follow its hover and press
        // another ListRows took the list over (another chat): put it back where it was read
        public bool VRowsSwapped;
        // A list of measured rows taller than BandLength is laid out from an origin near the view, in the document's
        // pixels: its rows, its extent and the offset the compositor keeps are from there, so they stay where a float
        // counts whole pixels however long the document is.
        public double VOrigin;
        public double SentOrigin, SentDocExtent; // as last sent with SetScrollRange; 0 for none
        public float ScrollY;           // presented scroll offset, from the snapshot
        public bool ShowsPlaceholder;   // a text field showing its placeholder (dimmed, caret at 0)
        public bool Spellcheck;         // a text field or rich editor whose words are checked
        public IReadOnlyList<StyledRun>? ColorRuns; // TextColors(): a field's coloured stretches
        public ColorF[]? Inks;          // and their colours, InkCount of them
        public int InkCount;
        public int InkHash;             // what the runs and colours came to, and the hash they were last sent with
        public int SentInkHash;
        public float NumberGutter;      // LineNumbers(): the gutter's width, in the padding at the left
        public int SentCaretLine;       // the line whose number was sent in the accent colour
        public int SentPinned;          // the numbers last sent held still across its scroll, after its text
        public bool Banded;             // a long field sends the lines near what's shown, BandTop to BandBottom
        public bool BandStale;          // scrolled past them: sent again at the next layout
        public float BandTop, BandBottom;
        public int SpellHash;           // the squiggles sent on this text's visual (0: none)
        public IReadOnlyList<TextMark>? TextMarks; // a field's marks, drawn as squiggles in their kinds' colours
        public IReadOnlyList<TextMatch>? TextMatches; // a field's find matches, highlighted behind its text
        public int CurrentMatch;                      // the one the find is on, drawn twice; -1 for none
        public int MarkHash, SentMarkHash; // the marks and their colours, and those sent (0: none)
        public int MatchHash;           // the find highlights sent on this text's visual (0: none)
        public int FindKey;             // a rich editor: the matches and blocks its highlights were last sent for
        // a rich editor: the current match last scrolled into view (its find version and start)
        public long FindShown;
        public bool FindRoot;           // a rich editor listed in _findRoots
        public int FindPass;            // the find pass that last visited this root (drops a root listed twice)
        public int SpellKey;            // a spellchecked root: the state its marks were last brought up to
        public int SpellPass;           // the spelling pass that last visited this root (drops a root listed twice)
        public float EditScrollX;       // a single-line field's horizontal scroll, keeping the caret in view
        public float WrapAt;            // a wrapping container: the line length it was last arranged to, if WrapKnown
        public bool WrapKnown;          // arranged once: a line of 0, a box narrower than its padding, is a length too
        public float WrapCross;         // and the depth of its lines measured at that length
        public bool HasSentCaret;       // caret + decorations sent for the current focus
        public Vector3 SentCaret;
        public bool SentCaretHidden;    // sent with no caret drawn, as the field was read-only
        public Vector3 SentInputAnchor; // where the IME's candidates go: the composition's start, else the caret
        public bool HasRichLink;       // a rich-text editor given a link message
        public int SentEditVersion, SentEditTextVersion;
        public Vector4 SentEditBox;
        public bool Overlay;            // a popup: placed against its anchor after layout, ordered last, unclipped
        public bool InWindow;           // OverWindow(): its pin places it in the window
        public float WindowMargin;
        public PopupPlacement Placement;
        public bool MatchAnchorWidth;
        public int AnchorNode;          // explicit anchor node (-1 = the parent)
        public bool HasDismiss;
        public bool SentUnclipped;
        public bool SentPassThrough;
        public bool NoHit;              // it or a box round it is HitTest(false): sent with its clip
        // visual id of the scroller this one's children follow sideways (a table's header)
        public int SentScrollFollow;
        public ScrollFollowMode SentPin;   // a table's cell: held at the start or end, or scrolling under those
        public Vector2 SentPinLimits;
        public bool Sticky;             // held at its scroller's top (Sticky()); drawn after the scroller's content
        public float StickyTop;         // how far below the top it's held
        public int SentStickTo;         // the scroller it was last told to stick to (visual id), 0 for none
        public Vector2 SentStickLimits;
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
        // arrange scratch: its share would pass its max (or fall short of its min), so it takes CappedAt and the rest
        // share what is left
        public bool GrowCapped;
        public float CappedAt;
        public MenuPart MenuPart;
        public bool IsDefault;          // the button Enter presses in its dialog
        public bool Invalid;            // a field whose value is wrong (Error, Field)
        public bool Busy;               // what it holds is still loading
        public bool Scrim;              // a dialog's scrim: placed over the whole window
        public bool Modal;              // a dialog: centred in the window; holds the keyboard and the pointer
        public bool DismissOnScrim;     // a press outside the dialog sends its dismiss message
        public float DialogTop;         // a dialog placed this far from the window's top; 0 in the middle
        public Vector4 SentLoop;        // the looping motion last sent (SetLoop)
        public bool HasProgress;
        public float Progress;          // 0..1, or -1: indeterminate
        public bool OwnDisabled;        // Disabled() on this element (dimmed)
        public bool Disabled;           // effective: its own or an ancestor's
        // inside a shut expander (or another Inert element): no input, not in the semantic tree
        public bool Inert;
        // ReadOnly(), its own or an ancestor's, and not turned off otherwise: no input, as Disabled, but read as
        // read-only
        public bool ReadOnly;
        public int SentImageId;
        public ImageFit SentFit;
        public ImageState SentImageState;
        public int SentPathId;
        public VectorPath? IconPath;    // the icon's path, held while shown: the registry holds paths only weakly
        public int SentPlotId, SentPlotVersion; // a Plot's series and its version when last sent
        public float SentPlotWidth, SentPlotArea;
        public Vector2 PathSize;        // an Icon's view box size: its natural size in logical px
        // the width an image or icon with an auto height was last given: its height follows it
        public float AspectAt;
        public bool HasHandlers;       // the last render gave it some message: one of the Has... below, or a control's
        public bool HasScrolled;
        public bool HasContextMenu;
        public bool HasMiddleClick;
        public Vector2 ReportedScroll;  // an OnScroll scroller's offset when its message was last sent
        public bool HasChange;
        public KeyChord Shortcut;
        public bool HasPoint;           // a popup at Point (window px) instead of beside its anchor
        public Vector2 Point;
        public bool Follow;             // a drag preview: at Point, clamped without flipping, never hit
        public bool HasPointer;         // a tooltip: by Pointer, where the pointer rested (window logical px)
        public Vector2 Pointer;
        public bool Draggable;
        public WindowPart WindowPart;   // WindowDrag() or a caption button
        public DragAxis DragAxis;
        public bool DropGap;
        public bool MainPart;           // what it's in is focused and scrolled through it
        public bool NamesParent;        // its words name what it's in
        public bool HasInput;           // _inputs[n] holds handlers or screen-reader values
        public long Payload;
        public bool HasDrop;
        public bool HasResize;
        public bool HasMoved;           // a list of measured rows that says when its top row changes
        public Vector2 ReportedSize; // the size last sent with OnResize
        public Vector4 WidthAsks;    // the widths the last render's Below asked about on it, and the width it answered
        public int WidthAskCount;    // from: where a layout crosses one, the window is described again
        public float WidthAnswered;
        public bool HasFileDrop;
        public bool IsParagraph;        // its children are spans: their text is laid out as its own
        public long KeptSpansVersion;   // a StyledText paragraph's text and looks when it last took its spans
        public int KeptChildClip;       // and the clip its spans had then
        // a run of its parent paragraph: gets that paragraph's glyphs for its characters
        public bool IsSpan;
        public int SpanStart, SpanEnd;  // a span's characters in its paragraph's text
        public TextDecoration Decoration;
        public bool Selectable;
        public bool HasSelectAll, HasCopy; // OnSelectAll(), OnCopy() on a Selectable() element
        public int SelA, SelB;          // the part of the text selection in this text node
        public bool SelMore;            // the selection runs on past its end (a sliver shows the break)
        public uint SelStamp;
        public int GridColumns, GridRows;  // a grid's tracks as described (in _gridTracks: columns, then rows)
        public int GridColumnsN, GridRowsN; // and as placed, with the implicit ones its children needed
        public int CellColumn, CellRow;     // a grid child's cell, 0-based, as placed
        public ControlPart Part;            // a splitter, tree or table part (its state is in _controls)
        public byte Level;                  // a heading's level, 1 to 6; 0 for none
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
    public int DuplicateIds { get; private set; }

    // An element the app made without a Key() is known by the line that made it, and among elements from that line by
    // which one it is: one shown or hidden above it (an error, a bar) doesn't move it to another's place. A control's
    // own parts, which have no line, go by position. Ui.IdentityOf works out the same key for a query.
    private void CallSiteKeys(ElementDesc<TMsg>[] items, int first)
    {
        if (_callSiteKeys.Length < items.Length)
        {
            Array.Resize(ref _callSiteKeys, Math.Max(items.Length, _callSiteKeys.Length * 2));
        }

        int sites = 0;
        for (int item = first; item >= 0; item = items[item].NextSibling)
        {
            if (items[item].HasKey || items[item].SourceFile is not { } file)
            {
                continue;
            }

            long site = ElementPath.Site(file, items[item].SourceLine);
            int seen = 0;
            while (seen < sites && _sites[seen] != site)
            {
                seen++;
            }

            if (seen == sites)
            {
                if (sites == _sites.Length)
                {
                    Array.Resize(ref _sites, sites * 2);
                    Array.Resize(ref _siteCounts, sites * 2);
                }

                _sites[sites] = site;
                _siteCounts[sites++] = 0;
            }

            _callSiteKeys[item] = ElementPath.FromSite(site, _siteCounts[seen]++);
        }
    }
    private long[] _callSiteKeys = new long[256];

    /// <summary>
    /// How many elements the tree has made and removed, counted up: an update that changes it may have put another
    /// element under the pointer, which a hit test finds only once that frame is shown.
    /// </summary>
    public long ElementsMadeOrRemoved { get; private set; }
    private long[] _sites = new long[16];
    private int[] _siteCounts = new int[16];

    private long ResolveDuplicateKey(int parent, long key)
    {
        if (DuplicateIds++ == 0)
        {
            Console.Error.WriteLine(
                $"gpu-cs: duplicate element key {key} among siblings (parent visual {parent + 1}); later ones get "
                + "derived keys and lose state when the order changes. Give siblings distinct Key()s.");
        }

        for (long attempt = 1; ; attempt++)
        {
            long candidate = ElementPath.Mix(key, unchecked((long)0x9E3779B97F4A7C15UL * attempt));
            if (!_byKey.TryGetValue(new NodeKey(parent, candidate), out int other)
                || _nodes[other].Generation != _generation)
            {
                return candidate;
            }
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
    private uint _nodesMade;
    private double _now;
    private bool _animateLayout;
    private bool _orderDirty;
    private int _hovered = -1;
    private int _pointerHit = -1;       // the element under the pointer, hoverable or not
    private int _pressed = -1;
    private int _focused = -1;
    private int _shortcutContext = -1; // where the last press landed: where shortcuts are looked for unfocused
    // the last hover or reveal change went from one element straight to another
    private bool _hoverHandover, _revealHandover;
    private int _revealGroup = -1;      // the element under the pointer that shows its ShowOnHover elements
    private TextLayout?[] _texts = new TextLayout?[256];
    // Layouts of removed elements, for the next label: a slot that only ever held boxes would otherwise
    // allocate one the first time it holds text, which a long-running list does for a long time.
    private TextLayout[] _spareTexts = new TextLayout[16];
    private int _spareTextCount;
    private TextEditor?[] _editors = new TextEditor?[256];
    private TMsg[] _dismiss = new TMsg[256];
    private TMsg[] _contextMenus = new TMsg[256];
    private TMsg[] _middleClicks = new TMsg[256];
    private TMsg[] _scrolled = new TMsg[256];
    private readonly List<int> _scrollWatchers = []; // scrollers with OnScroll, as of the last render
    // What went from a parent on screen, and the parent: it goes once the whole tree is matched (Disappears).
    private readonly List<(int Node, int Parent)> _leaving = [];
    private readonly List<int> _stickies = [];       // Sticky() elements, as of the last render
    private readonly List<int> _stickyOrder = [];    // stickies waiting to be ordered after their scroller's content
    private TMsg[] _selectAlls = new TMsg[256];
    private TMsg[] _copies = new TMsg[256];
    private TMsg[] _changes = new TMsg[256];
    private TMsg[] _drops = new TMsg[256];
    private TMsg[] _resizes = new TMsg[256];
    private TMsg[] _moves = new TMsg[256];
    private TMsg[] _fileDrops = new TMsg[256];
    private string?[] _tooltips = new string?[256];
    private ImageSource?[] _tooltipImages = new ImageSource?[256];
    private float[] _tooltipImageSizes = new float[256];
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
    private Track[] _renderTracks = [];
    private InputDesc<TMsg>[] _renderInputs = [];
    private HandlerDesc<TMsg>[] _renderHandlers = [];
    private PaintExtras[] _renderExtras = [];
    private PaintExtras[] _extras = new PaintExtras[256]; // what Node.Paint says the element has of them
    private readonly HandlerDesc<TMsg>[] _noHandlers = new HandlerDesc<TMsg>[1];
    private KeyBinding<TMsg>[] _renderKeyBindings = [];
    // custom controls' handlers and values (Node.HasInput)
    private InputDesc<TMsg>[] _inputs = new InputDesc<TMsg>[256];
    private Track[]?[] _gridTracks = new Track[]?[256]; // a grid's tracks (kept with the slot, reused)
    private float[]?[] _gridSizes = new float[]?[256];  // a grid's base track sizes, then column and row offsets
    private bool[] _occupied = new bool[64];             // grid placement scratch

    // The theme of the last Update (ui.Theme): the focus ring, disabled opacity, and the window's own colours.
    private Theme _theme = Theme.Dark;
    private bool _themeSent;
    private bool _snapPaint, _themeFade, _typed;
    private bool _themeChanged; // this update has a theme other than the last one's
    // Paragraphs that took their spans of a StyledText, told to the next render (Ui.StyledSpans).
    private readonly HashSet<int> _spanKeepers = [];
    private readonly List<int> _spanKeepersGone = [];

    // Versions a paragraph left out spans of and couldn't keep: the next render gives them to every paragraph of that
    // version, or another paragraph keeping it would have the page leave them out again, and again.
    private readonly HashSet<long> _spansRefused = [];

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

    /// <summary>
    /// Nodes re-measured / re-arranged and commands sent by the last operation (for tests and profiling).
    /// </summary>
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
    /// false (e.g. window resize) every change snaps regardless of <c>Animate()</c>, as it does while a split's
    /// divider is dragged: what's in its panes stays with the divider, not springing after it.
    /// </summary>
    private readonly List<int> _revealNew = [];

    public void Update(Ui<TMsg> ui, double now, bool animate = true)
    {
        ui.Finish();
        _now = now;
        _animateLayout = animate && !ui.Resizing;
        LastCommands = LastMeasured = LastArranged = 0;
        _generation++;
        _nodes[0].Generation = _generation;
        _chars = ui.Chars;
        _sectionKeyBuffer = ui.SectionKeyArray;
        _renderTracks = ui.Tracks;
        _renderInks = ui.Inks;
        _renderInputs = ui.Inputs;
        _renderHandlers = ui.Handlers;
        _renderExtras = ui.Extras;
        _renderKeyBindings = ui.KeyBindings;
        _overlayCount = 0;
        _ownControls.Clear();
        _focusAreas.Clear();
        bool firstTheme = !_themeSent;
        bool themeChanged = firstTheme || !ReferenceEquals(ui.Theme, _theme);
        _themeChanged = themeChanged;
        // A new theme fades every colour together on one timing (or switches in one frame without motion).
        _themeFade = themeChanged && !firstTheme && Motion == MotionMode.Full && animate;
        _snapPaint = themeChanged && !_themeFade;
        if (themeChanged)
        {
            SendTheme(ui.Theme);
        }

        // What the pointer drags follows it: the default spring would lag behind.
        // What the pointer drags and what typing reflows follow the hand at once.
        bool defaultMotion = Motion == MotionMode.Full && !PointerHolds && !_typed;
        _scrollWatchers.Clear();
        _stickies.Clear();
        Reconcile(
            ui.Items,
            0,
            0,
            parentAnimated: defaultMotion,
            parentOwn: false,
            parentSpring: ui.Theme.Spring,
            clipAncestor: -1,
            parentDisabled: false,
            parentInert: false);
        Leave();
        if (_morphFromCount > 0 || _morphToCount > 0)
        {
            ResolveMorphs();
        }

        DropDisabledInteraction();
        CheckHeld();
        RestoreListFocus();
        RingChosenCell();
        ControlsRendered();
        if (themeChanged)
        {
            RepaintAll();
        }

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
            if (!_layoutAgain)
            {
                break;
            }

            LayoutPasses++;
        }

        MeasureSections();
        StickHeaders();
        if (_orderDirty)
        {
            AssignOrder();
        }

        foreach (int revealed in _revealNew)
        {
            if (_nodes[revealed].Alive)
            {
                RevealInScroller(revealed);
            }
        }

        _revealNew.Clear();
        AskForMoreRows();
        TrackMenus();
        ApplyPendingDay();
        ApplyPendingEdge();
        ApplyOrphanFocus();
        CollectNoHit();
        if (_focused >= 0 && _editors[_focused] != null)
        {
            SyncEditor(_focused);
        }

        _richGeneration++;
        if (_focused >= 0 && _nodes[_focused].Part == ControlPart.RichText)
        {
            SyncRich(_focused);
        }

        SyncSpelling(typed, force: true);
        SyncFind();
        ValidateSelection();
        _semanticChanges++;
        FinishReplacements();
        _morphFromCount = 0;
        TellKeptSpans(ui);
    }

    // The next render can leave out the spans of a paragraph that keeps them (Ui.StyledSpans).
    private void TellKeptSpans(Ui<TMsg> ui)
    {
        ui.KeptSpanVersions.Clear();
        ui.KeptSpansTheme = _theme;
        foreach (int paragraph in _spanKeepers)
        {
            ref Node node = ref _nodes[paragraph];
            if (node.Alive && node.IsParagraph && node.KeptSpansVersion != 0)
            {
                ui.KeptSpanVersions.Add(node.KeptSpansVersion);
            }
            else
            {
                _spanKeepersGone.Add(paragraph);
            }
        }

        foreach (int paragraph in _spanKeepersGone)
        {
            _spanKeepers.Remove(paragraph);
        }

        _spanKeepersGone.Clear();
        foreach (long refused in _spansRefused)
        {
            ui.KeptSpanVersions.Remove(refused);
        }

        _spansRefused.Clear();
    }

    // Pairs elements that went with those that came under the same morph key. Runs after reconciling, when
    // every removal of this update is known, and before layout places the new ones (SyncBounds starts them
    // at their source). A source's contents fade out as a ghost; its box is hidden, the new element draws it.
    private void ResolveMorphs()
    {
        for (int target = 0; target < _morphToCount; target++)
        {
            int index = _morphTo[target];
            ref Node node = ref _nodes[index];
            if (!node.Alive)
            {
                continue;
            }

            int found = -1;
            for (int source = 0; source < _morphFromCount; source++)
            {
                if (!_morphFrom[source].Matched && _morphFrom[source].Key == node.Paint.Morph)
                {
                    found = source;
                    break;
                }
            }

            if (found < 0)
            {
                continue;
            }

            ref MorphSource src = ref _morphFrom[found];
            src.Matched = true;
            if (node.Transition.Kind != TransitionKind.Morph)
            {
                src.Transitioned = true;
                src.By = node.Transition;
                Enter(index, node.Transition, src.Rect);
                continue;
            }

            node.MorphFrom = found + 1;
            SpringSpec spec = node.OwnSpring ? node.Spring : MorphSpring;
            Send(CompositorCommand.Set(index + 1, VisualProperty.Fill, src.Fill.ToVector4(), _now));
            Send(CompositorCommand.Animate(index + 1, VisualProperty.Fill, node.SentFill.ToVector4(), spec, _now));
            Send(CompositorCommand.Set(index + 1, VisualProperty.CornerRadius, new Vector4(src.Radius, 0, 0, 0), _now));
            var radius = new Vector4(node.SentRadius, 0, 0, 0);
            Send(CompositorCommand.Animate(index + 1, VisualProperty.CornerRadius, radius, spec, _now));
            if (node.HasSentTextColor)
            {
                FadeIn(index, VisualProperty.TextColor, node.SentTextColor.ToVector4());
            }

            for (int child = node.FirstChild; child >= 0; child = _nodes[child].NextSibling)
            {
                if (_nodes[child].HasSentPaint)
                {
                    FadeIn(child, VisualProperty.Opacity, new Vector4(_nodes[child].SentOpacity, 0, 0, 0));
                }
            }
        }

        _morphToCount = 0;
        for (int source = 0; source < _morphFromCount; source++)
        {
            int index = _morphFrom[source].Node;
            if (_morphFrom[source].Replacer != 0)
            {
                continue; // after layout, when its replacement's place is known
            }

            if (_morphFrom[source].Transitioned)
            {
                Leave(index, _morphFrom[source].By, _morphFrom[source].Rect);
            }
            else if (_morphFrom[source].Matched)
            {
                Send(CompositorCommand.Set(index + 1, VisualProperty.Fill, default, _now));
                Send(CompositorCommand.Set(index + 1, VisualProperty.BorderWidth, default, _now));
                Send(CompositorCommand.Set(index + 1, VisualProperty.ShadowColor, default, _now));
                Send(CompositorCommand.Set(index + 1, VisualProperty.GradientColor, default, _now));
                if (_nodes[index].SentIsGlass)
                {
                    Send(CompositorCommand.Set(index + 1, VisualProperty.GlassLook, default, _now));
                }

                RetireSubtree(index); // the removals below then miss
            }

            RemoveSubtree(index);
        }
    }

    // A transition: the element that came starts offset, scaled or clear, and springs to its place; the one that
    // went (with all it places, as its subtree is a group) leaves the other way under a ghost id.
    private void Enter(int node, in Transition transition, RectF rect)
    {
        if (transition.Kind == TransitionKind.None)
        {
            return;
        }

        SpringSpec spec = transition.SpringOrDefault;
        Vector4 from = TransitionPose(transition, rect, entering: true);
        if (from != IdentityPose)
        {
            Send(CompositorCommand.Set(node + 1, VisualProperty.Transform, from, _now));
            Send(CompositorCommand.Animate(node + 1, VisualProperty.Transform, new Vector4(0, 0, 1, 1), spec, _now));
        }

        if (transition.Kind != TransitionKind.Push)
        {
            Send(CompositorCommand.Set(node + 1, VisualProperty.Opacity, default, _now));
            var opacity = new Vector4(_nodes[node].SentOpacity, 0, 0, 0);
            Send(CompositorCommand.Animate(node + 1, VisualProperty.Opacity, opacity, spec, _now));
        }
    }

    private void Leave(int node, in Transition transition, RectF rect)
    {
        SpringSpec spec = transition.SpringOrDefault;
        if (transition.Kind != TransitionKind.None)
        {
            Vector4 to = TransitionPose(transition, rect, entering: false);
            if (to != IdentityPose)
            {
                Send(CompositorCommand.Animate(node + 1, VisualProperty.Transform, to, spec, _now));
            }
        }
        // The old one fades quicker than the new one comes, so the two aren't half there together for long.
        SpringSpec fade = transition.Kind == TransitionKind.None
            ? default
            : new SpringSpec(spec.Duration * LeaveFade, 0);
        Send(CompositorCommand.Retire(node + 1, _now, fade, fadeOut: transition.Kind != TransitionKind.Push));
        for (int child = _nodes[node].FirstChild; child >= 0; child = _nodes[child].NextSibling)
        {
            RetireSubtree(child); // any it doesn't place
        }
    }

    private static readonly Vector4 IdentityPose = new(0, 0, 1, 1);

    /// <summary>
    /// The share of its spring a row leaving a list fades out over: quickly, as it draws above the row it tucks under.
    /// </summary>
    public const double RowLeaveFade = 0.4;

    /// <summary>The share of a transition's spring the element that leaves fades out over.</summary>
    public const double LeaveFade = 0.6;

    // Where an element entering starts, or one leaving ends: translate x, y and scale x, y.
    private static Vector4 TransitionPose(in Transition transition, RectF rect, bool entering)
    {
        float sign = entering ? 1 : -1;
        switch (transition.Kind)
        {
            case TransitionKind.Slide:
            case TransitionKind.Push:
                float distance = transition.Kind switch
                {
                    TransitionKind.Slide when transition.Distance > 0 => transition.Distance,
                    TransitionKind.Slide => Transition.SlideDistance,
                    _ => 0,
                };
                bool push = transition.Kind == TransitionKind.Push;
                float dx = push ? rect.Width : distance;
                float dy = push ? rect.Height : distance;
                return transition.From switch
                {
                    TransitionEdge.Right => new Vector4(sign * dx, 0, 1, 1),
                    TransitionEdge.Left => new Vector4(-sign * dx, 0, 1, 1),
                    TransitionEdge.Bottom => new Vector4(0, sign * dy, 1, 1),
                    _ => new Vector4(0, -sign * dy, 1, 1),
                };
            case TransitionKind.Zoom:
                // Inward: the new one grows from smaller, the old one grows on past its size; outward, both shrink.
                float scale = 1 + ((transition.Inward ? -sign : sign) * Transition.ZoomScale);
                return new Vector4(0, 0, scale, scale);
            default:
                return new Vector4(0, 0, 1, 1);
        }
    }

    // A row coming into a list whose rows move. After a row that stayed, it is carried in as far as that row moves
    // (rows realised at the window's end as the rows above close); otherwise it was inserted, and starts tucked under
    // the row before its run and fades in.
    private void EnterRow(int list, int child, int row, ref float carried, ref int run)
    {
        ref Node rowNode = ref _nodes[child];
        if (!rowNode.IsNew)
        {
            carried = rowNode.HasSentRect
                ? RowTop(ref _nodes[list], rowNode.RowIndex) - RowTop(ref _nodes[list], row)
                : 0;
            run = -1;
            return;
        }

        rowNode.EnterGeneration = _generation;
        if (carried != 0)
        {
            rowNode.EnterShift = carried;
            rowNode.EnterFades = false;
            return;
        }

        if (run < 0)
        {
            run = row;
        }

        float stride = _nodes[list].VRowHeight + _nodes[list].Layout.Gap;
        rowNode.EnterShift = RowTop(ref _nodes[list], run) - stride - RowTop(ref _nodes[list], row);
        rowNode.EnterFades = true;
    }

    // A row going from a list whose rows move: it and all it places slide by dy and fade out under ghost ids.
    private void LeaveRow(int index, float dy, in SpringSpec spring)
    {
        ref Node node = ref _nodes[index];
        if (node.HasSentRect)
        {
            RectF rect = node.SentRect;
            var slid = new Vector4(rect.X, rect.Y + dy, rect.Width, rect.Height);
            Send(CompositorCommand.Animate(index + 1, VisualProperty.Bounds, slid, spring, _now));
        }

        var fade = new SpringSpec(spring.Duration * RowLeaveFade, 0);
        Send(CompositorCommand.Retire(index + 1, _now, fade, fadeOut: true));
        for (int child = node.FirstChild; child >= 0; child = _nodes[child].NextSibling)
        {
            LeaveRow(child, dy, spring);
        }
    }

    // What goes from a parent still on screen fades out where it was, as what appears fades in (Appears), when it
    // and its parent move: not a popup (its own fade), a virtual list's row (LeaveRow) or what typing or a hold took.
    private bool Disappears(int index, int parent)
    {
        ref Node node = ref _nodes[index];
        return node.Animated && _animateLayout && node.HasSentRect && node.HasSentPaint && !node.Overlay
            && _nodes[parent].Animated && _nodes[parent].HasSentRect && !_nodes[parent].Virtual;
    }

    // Whether something on screen comes after it, and so moves when it comes or goes: in its own row or column, or
    // after the container it's last in (a section's text opened under its heading, the reply below the section),
    // up to the nearest scroller or what is placed out of the flow, past which nothing moves. One element put in
    // another's place, with nothing after it, fades in place: nothing moves to make room.
    private bool Followed(int index, int parent)
    {
        for (int at = index; at >= 0; at = parent, parent = at >= 0 ? _nodes[at].Parent : -1)
        {
            ref Node node = ref _nodes[at];
            if (node.Layout.Absolute || node.Overlay)
            {
                return false;
            }

            // What went keeps the siblings it had; one of them that went too still counts, as it moves when it goes.
            for (int next = node.NextSibling; next >= 0; next = _nodes[next].NextSibling)
            {
                if (_nodes[next].Alive && _nodes[next].HasSentRect && !_nodes[next].Layout.Absolute
                    && !_nodes[next].Overlay)
                {
                    return true;
                }
            }

            if (parent >= 0 && (_nodes[parent].Layout.Scroll & ScrollMode.Vertical) != 0)
            {
                return false;
            }
        }

        return false;
    }

    private void Leave()
    {
        foreach ((int old, int parent) in _leaving)
        {
            ShrinkOut(old, parent);
            FadeOutSubtree(old, new SpringSpec(_nodes[old].Spring.Duration * RowLeaveFade, 0));
            RemoveSubtree(old);
        }

        _leaving.Clear();
    }

    // What goes from a row or column shrinks out of its place along that axis as what follows it moves up into the
    // room, on the same spring, cut to its shrinking box, so it's never drawn under what takes its place.
    private void ShrinkOut(int index, int parent)
    {
        ref Node node = ref _nodes[index];
        if (!Followed(index, parent))
        {
            return;
        }

        RectF rect = node.SentRect;
        bool across = _nodes[parent].Layout.Direction == Axis.Row;
        Vector4 closed = across
            ? new Vector4(rect.X, rect.Y, 0, rect.Height)
            : new Vector4(rect.X, rect.Y, rect.Width, 0);
        Send(CompositorCommand.Animate(index + 1, VisualProperty.Bounds, closed, node.Spring, _now));
        Send(CompositorCommand.Set(index + 1, VisualProperty.Reveal, new Vector4(1, 0, 0, 0), _now));
    }

    private void FadeOutSubtree(int node, in SpringSpec fade)
    {
        Send(CompositorCommand.Retire(node + 1, _now, fade, fadeOut: true));
        for (int child = _nodes[node].FirstChild; child >= 0; child = _nodes[child].NextSibling)
        {
            FadeOutSubtree(child, fade);
        }
    }

    // Each visual fades out under a ghost id (a retire takes along only what the visual clips, so each is sent).
    private void RetireSubtree(int node)
    {
        Send(CompositorCommand.Retire(node + 1, _now));
        for (int child = _nodes[node].FirstChild; child >= 0; child = _nodes[child].NextSibling)
        {
            RetireSubtree(child);
        }
    }

    // From clear to the value: a fade, at once with the morph.
    private void FadeIn(int node, VisualProperty property, Vector4 value)
    {
        Vector4 from = property == VisualProperty.Opacity ? default : value with { W = 0 };
        Send(CompositorCommand.Set(node + 1, property, from, _now));
        Send(CompositorCommand.Animate(node + 1, property, value, MorphFade, _now));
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
        ColorF barHover = theme.ScrollbarHover.A > 0 ? theme.ScrollbarHover : theme.Scrollbar;
        Send(CompositorCommand.Chrome(ChromeColor.ScrollbarHover, barHover, _now, fade));
        ColorF spellError = theme.SpellError.A > 0 ? theme.SpellError : theme.Error;
        Send(CompositorCommand.Chrome(ChromeColor.SpellError, spellError, _now, fade));
        ColorF match = theme.Match.A > 0 ? theme.Match : theme.Warning with { A = 0.3f };
        Send(CompositorCommand.Chrome(ChromeColor.Match, match, _now, fade));
        Send(CompositorCommand.Chrome(ChromeColor.WindowText, theme.Text, _now, fade));
    }

    // After a theme switch: the focus ring and disabled opacity are the tree's, not the description's, so every
    // painted node is checked (SyncPaint sends only what differs). Runs once per switch.
    private void RepaintAll()
    {
        for (int node = 0; node < _nodes.Length; node++)
        {
            if (_nodes[node].Alive && _nodes[node].HasSentPaint)
            {
                SyncPaint(node, interaction: false);
            }
        }
    }

    // Reconciliation -----------------------------------------------------------------------------

    private static bool ClipsChildren(in ElementDesc<TMsg> desc) =>
        desc.Overlay || desc.Layout.Clip || desc.Layout.Scroll != ScrollMode.None;

    private void Reconcile(
        ElementDesc<TMsg>[] items,
        int item,
        int index,
        bool parentAnimated,
        bool parentOwn,
        SpringSpec parentSpring,
        int clipAncestor,
        bool parentDisabled,
        bool parentInert,
        bool parentNoHit = false,
        bool parentReadOnly = false)
    {
        ref ElementDesc<TMsg> desc = ref items[item];
        bool inert = desc.Inert || parentInert;
        bool noHit = desc.NoHit || parentNoHit;
        // inert and read-only take no input, as disabled does, but aren't dimmed
        bool turnedOff = desc.Disabled || parentDisabled || inert;
        bool readOnly = !turnedOff && (desc.ReadOnly || parentReadOnly);
        // A read-only text field still takes the pointer and keys: it is selected, scrolled and copied from, and its
        // editor refuses the edits.
        bool disabled = turnedOff || (readOnly && desc.Editor == null);
        // A drag preview follows the pointer, so it and what's in it are placed at once, as Snap does.
        bool snap = desc.Snap || desc.Follow;
        bool own = desc.Animated || (parentOwn && !snap);
        bool animated = own || (parentAnimated && !snap);
        SpringSpec spring = desc.Animated ? desc.Spring : parentSpring;
        bool rowMotion = false;
        int countChange = 0;
        // A paragraph whose spans are the same StyledText and looks it had, in the same place in the tree,
        // keeps them as they are: a highlighted file is thousands of spans, each costing every render.
        bool keepsSpans = KeepsSpans(
            index, ref desc, animated, own, spring, disabled, inert, readOnly, noHit, clipAncestor);
        if (desc.IsParagraph)
        {
            _nodes[index].Decoration = desc.Decoration;
        }

        bool spansLeftOut = desc.SpansKept && desc.FirstChild < 0;
        {
            ref Node node = ref _nodes[index];
            if (desc.Layout.ScrollbarGutter && !desc.GutterTaken)
            {
                // Taken into the padding once: a description met again keeps the padding it was given.
                node.Gutter = AddScrollbarGutter(ref desc.Layout);
                desc.GutterTaken = true;
            }
            else if (!desc.Layout.ScrollbarGutter)
            {
                // Given up, though the padding may be what it was with the strip in it: the clip goes too.
                node.Gutter = default;
            }

            TakeNumberGutter(index, ref desc);

            if (node.IsNew || !SameBits(in node.Layout, in desc.Layout))
            {
                node.Layout = desc.Layout;
                MarkDirty(index);
            }

            node.Animated = animated;
            node.OwnSpring = own;
            node.Spring = spring;
            // What comes into a parent already on screen fades in, as what moves springs, unless something else
            // brings it: a popup, a morph or transition, a virtual list's rows (EnterRow).
            if (node.IsNew)
            {
                node.Appears = animated
                    && _animateLayout
                    && node.Parent >= 0
                    && _nodes[node.Parent].HasSentRect
                    && !_nodes[node.Parent].Virtual
                    && !desc.Overlay
                    && desc.Paint.Morph == 0
                    && desc.Transition.Kind == TransitionKind.Morph;
            }

            if (desc.Handlers > 0 || node.HasHandlers || node.IsNew)
            {
                TakeHandlers(index, desc.Handlers);
            }

            if (desc.Input > 0)
            {
                _inputs[index] = _renderInputs[desc.Input - 1];
                node.HasInput = true;
                if (_inputs[index].Control != null)
                {
                    _ownControls.Add(index);
                }

                if (!_inputs[index].FocusKey.IsNone)
                {
                    _focusAreas.Add(index);
                }
            }
            else if (node.HasInput)
            {
                _inputs[index] = default;
                node.HasInput = false;
            }

            _tooltips[index] = desc.Tooltip;
            _tooltipImages[index] = desc.TooltipImage;
            _tooltipImageSizes[index] = desc.TooltipImageSize;
            _selects[index] = desc.Select;
            _controls[index] = desc.Control;
            node.Part = desc.Part;
            node.MainPart = desc.MainPart;
            node.NamesParent = desc.NamesParent;
            node.Level = desc.Level;
            if (desc.Part == ControlPart.RichText)
            {
                ReconcileRich(index, ref desc);
            }

            node.Masked = desc.Masked;
            if (node.SplitPosition != desc.SplitPosition)
            {
                node.SplitPosition = desc.SplitPosition;
                MarkDirty(index);
            }

            node.SelectPart = desc.SelectPart;
            if (!desc.TabIndicator)
            {
                node.OptionIndex = desc.OptionIndex; // an underline keeps the tab it was under
            }

            if (desc.Label == null && desc.LabelLength > 0)
            {
                // A name formatted this render: a string only when it changed.
                ReadOnlySpan<char> label = _chars.AsSpan(desc.LabelStart, desc.LabelLength);
                if (!label.SequenceEqual(_labels[index]))
                {
                    _labels[index] = new string(label);
                }
            }
            else
            {
                _labels[index] = desc.Label;
            }

            _sources[index] = new SourceRef(desc.SourceFile, desc.SourceLine, desc.SourceMember);
            _a11y[index] = new A11y
            {
                LabelledBy = desc.LabelledBy,
                DescribedBy = desc.DescribedBy,
                Description = desc.Description,
                LabelIsFallback = desc.LabelIsFallback,
            };
            node.Role = desc.Role;
            // A tab list's underline follows its selected tab: a selection change re-lays out the list.
            if (node.Checked != desc.Checked
                && node.Parent >= 0
                && _nodes[node.Parent].Roving is Roving.Tabs or Roving.Segments)
            {
                MarkDirty(node.Parent);
            }

            node.Checked = desc.Checked;
            node.Roving = desc.Roving;
            node.TabIndicator = desc.TabIndicator;
            if (node.Droplet != desc.Droplet)
            {
                MarkDirty(index);
            }

            node.Droplet = desc.Droplet;
            node.RingsFocus = desc.RingsFocus;
            node.NoFocusRing = desc.NoFocusRing;
            node.Transition = desc.Transition;
            node.MenuPart = desc.MenuPart;
            node.IsDefault = desc.IsDefault;
            node.Invalid = desc.Invalid;
            node.Busy = desc.Busy;
            // An error that comes under a field already shown is scrolled to: it may be below the window's edge.
            if (node.IsNew && desc.RevealOnAppear && node.Parent >= 0 && _nodes[node.Parent].HasSentRect)
            {
                _revealNew.Add(index);
            }

            node.Scrim = desc.Scrim;
            node.Modal = desc.Modal;
            node.DismissOnScrim = desc.DismissOnScrim;
            node.DialogTop = desc.DialogTop;
            node.Disabled = disabled;
            node.Inert = inert;
            node.ReadOnly = readOnly;
            if (node.Sticky != desc.Sticky)
            {
                _orderDirty = true;
            }

            node.Sticky = desc.Sticky;
            node.StickyTop = desc.StickyTop;
            if (desc.Sticky || node.SentStickTo != 0)
            {
                _stickies.Add(index);
            }

            node.Shortcut = desc.Shortcut;
            node.Draggable = desc.Draggable;
            node.WindowPart = desc.WindowPart;
            node.Payload = desc.Payload;
            node.DragAxis = desc.DragAxis;
            node.DropGap = desc.DropGap;
            SyncWidthAsks(index, ref desc);
            SyncImage(index, ref desc);
            SyncGridTracks(index, ref desc);
            bool pathToggled = SyncPath(index, ref desc); // an icon is drawn in the text colour
            pathToggled |= SyncPlot(index, ref desc); // and so is a plot
            if (desc.Loop != node.SentLoop)
            {
                node.SentLoop = desc.Loop;
                Send(CompositorCommand.Loop(
                    index + 1, (LoopKind)desc.Loop.X, desc.Loop.Y, _now, desc.Loop.Z, desc.Loop.W));
            }

            node.HasProgress = desc.HasProgress;
            node.Progress = desc.Progress;
            bool overlay = desc.Overlay;
            bool placementChanged = node.InWindow != desc.InWindow
                || node.WindowMargin != desc.WindowMargin
                || node.Placement != desc.Placement
                || node.MatchAnchorWidth != desc.MatchAnchorWidth
                || node.HasPoint != desc.HasPoint
                || node.Point != desc.Point
                || node.Follow != desc.Follow
                || node.HasPointer != desc.HasPointer
                || node.Pointer != desc.Pointer;
            if (overlay != node.Overlay || (overlay && placementChanged))
            {
                node.Overlay = overlay;
                node.InWindow = desc.InWindow;
                node.WindowMargin = desc.WindowMargin;
                node.Placement = desc.Placement;
                node.MatchAnchorWidth = desc.MatchAnchorWidth;
                node.HasPoint = desc.HasPoint;
                node.Point = desc.Point;
                node.Follow = desc.Follow;
                node.HasPointer = desc.HasPointer;
                node.Pointer = desc.Pointer;
                node.ArrangeDirty = true;
                _orderDirty = true;
            }

            if (overlay)
            {
                node.AnchorNode = desc.AnchorVisual > 0 ? NodeOf(desc.AnchorVisual) : -1;
                if (_overlayCount == _overlays.Length)
                {
                    Array.Resize(ref _overlays, _overlayCount * 2);
                }

                _overlays[_overlayCount++] = index;
            }
            // A popup keeps its clip ancestor for the scroll offset it moves with, but isn't clipped by it.
            // Opacity other than 1 makes the node a group for good (an animation ending at 1 doesn't re-place
            // the subtree); a group that doesn't clip passes opacity through without clipping.
            if (desc.Paint.Opacity != 1
                || desc.Disabled
                || desc.Paint.ShowOnHover
                || desc.Paint.HideOnHover
                || node.Appears)
            {
                node.AlphaGroup = true;
            }
            // A loop moves its subtree too, and so does a transition, and so does a sticky element held where it's
            // held: what it holds (a search row's field) moves with it, not with the scroller.
            bool moves = !desc.Paint.Transform.IsIdentity
                || desc.Loop.X != 0
                || desc.Transition.Kind != TransitionKind.Morph
                || desc.Sticky;
            if (moves)
            {
                node.TransformGroup = true;
            }
            // A drag preview doesn't clip what it holds: a card scaled up as it lifts keeps its edges.
            bool passThrough = (node.AlphaGroup || node.TransformGroup) && !ClipsChildren(in desc) || desc.Follow;
            if (node.SentClip != clipAncestor
                || node.SentUnclipped != overlay
                || node.SentPassThrough != passThrough
                || node.NoHit != noHit)
            {
                node.SentClip = clipAncestor;
                node.SentUnclipped = overlay;
                node.SentPassThrough = passThrough;
                node.NoHit = noHit;
                Send(CompositorCommand.Clip(
                    index + 1, clipAncestor + 1, _now, unclipped: overlay, passThrough: passThrough, noHit: noHit));
            }

            TakeSection(index, ref node, ref desc);
            if (desc.Virtual)
            {
                // An animated list whose row count changed (a node opened or closed): its rows, keyed by the app's
                // ids, move to their new places; those that come are tucked under the row before them, those that go
                // tuck away. A scroll changes no count, so rows realised by scrolling just appear.
                countChange = desc.VirtualCount - node.VCount;
                var rows = desc.Control as ListRows;
                // Rows of their own heights don't slide by a stride; a new message can bring its own transition.
                // By default (no Animate of its own) only when the window stayed where it was: a filter that drops a
                // list scrolled deep to a few rows jumps to the new end at once.
                rowMotion = node.Virtual
                    && (own || (animated && desc.VirtualFirst == node.VFirst))
                    && _animateLayout
                    && node.HasSentRect
                    && countChange != 0
                    && rows == null;
                if (!node.Virtual)
                {
                    _virtualByPath[node.Path] = index;
                }

                if (!node.Virtual
                    || node.VCount != desc.VirtualCount
                    || node.VRowHeight != desc.RowHeight
                    || node.VFirst != desc.VirtualFirst
                    || !ReferenceEquals(node.VRows, rows)
                    || (rows != null && (rows.Version != node.VRowsVersion || rows.WantRow >= 0)))
                {
                    MarkDirty(index);
                }

                if (!ReferenceEquals(node.VRows, rows) && rows is { Fresh: false })
                {
                    node.VRowsSwapped = true;
                }

                node.VRows = rows;
                node.VRowsVersion = rows?.Version ?? 0;
                if (TakeHeaders(ref node, in desc))
                {
                    MarkDirty(index);
                }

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
                node.VOrigin = 0;
                MarkDirty(index);
            }

            bool textToggled = node.HasText != desc.HasText || node.ShowsPlaceholder != desc.ShowsPlaceholder;
            _editors[index] = desc.Editor;
            if (desc.Editor != null)
            {
                desc.Editor.ReadOnly = readOnly;
            }

            node.ShowsPlaceholder = desc.ShowsPlaceholder;
            SetTextColors(index, ref desc);
            SetTextMarks(index, ref desc);
            bool spell = desc.Spellcheck && !desc.Masked && (desc.Editor != null || desc.Part == ControlPart.RichText);
            if (spell != node.Spellcheck)
            {
                // on: checked from now; off: its marks go
                node.Spellcheck = spell;
                AddSpellRoot(index);
            }

            if (desc.Part == ControlPart.RichText && !node.FindRoot)
            {
                node.FindRoot = true;
                AddFindRoot(index);
            }

            bool spansClipped = ClipsChildren(in desc) || node.AlphaGroup || node.TransformGroup;
            keepsSpans &= node.KeptChildClip == (spansClipped ? index : clipAncestor);
            if (spansLeftOut && !keepsSpans)
            {
                // The page left out spans it was told were kept, but something they take from the paragraph changed
                // (or it is new): what it has stays for this update, and the page renders again to give them.
                _renderRequested = true;
                _spansRefused.Add(desc.SpansVersion);
                keepsSpans = !node.IsNew && node.IsParagraph && node.HasText && _texts[index] != null;
                node.KeptSpansVersion = 0;
            }

            if (desc.IsSpan)
            {
                ReconcileSpan(index, ref desc);
            }
            else if (keepsSpans)
            {
                // its text and its spans are what they were
            }
            else if (desc.HasText)
            {
                ReconcileText(index, items, ref desc);
            }
            else if (node.HasText)
            {
                ClearText(index);
            }

            if (!desc.IsSpan && node.IsSpan)
            {
                ClearSpan(index);
            }

            node.Selectable = desc.Selectable;
            bool disabledToggled = node.OwnDisabled != desc.Disabled;
            node.HasExtras = desc.Extras > 0;
            bool extrasChanged = desc.Extras > 0 && TakeExtras(index, desc.Extras);
            if (node.IsNew || textToggled || pathToggled || disabledToggled || extrasChanged
                || !SameBits(in node.Paint, in desc.Paint))
            {
                bool isNew = node.IsNew;
                node.Paint = desc.Paint;
                node.OwnDisabled = desc.Disabled;
                if ((node.Paint.ShowOnHover || node.Paint.HideOnHover) && node.Parent >= 0
                    && FindUp(node.Parent, pressable: false) is >= 0 and int group)
                {
                    _nodes[group].RevealGroup = true;
                }

                if (node.Paint.SharesHover
                    && node.Parent >= 0
                    && FindUp(node.Parent, pressable: false) is >= 0 and int owner)
                {
                    _nodes[owner].HasSharers = true;
                }

                SyncPaint(index, interaction: disabledToggled && !isNew);
                if (isNew && node.Paint.Morph != 0 && _animateLayout)
                {
                    AddMorphTarget(index);
                }
            }
            // A child of a liquid group is one of its shapes.
            int liquidGroup = node.Parent >= 0 && _nodes[node.Parent].Paint.LiquidBlend > 0 ? node.Parent + 1 : 0;
            if (node.SentLiquidBlend != node.Paint.LiquidBlend || node.SentLiquidGroup != liquidGroup)
            {
                Send(CompositorCommand.Set(index + 1, VisualProperty.Liquid,
                    new Vector4(node.Paint.LiquidBlend, BitConverter.Int32BitsToSingle(liquidGroup), 0, 0), _now));
                node.SentLiquidBlend = node.Paint.LiquidBlend;
                node.SentLiquidGroup = liquidGroup;
            }
        }

        bool clipsChildren = ClipsChildren(in desc) || _nodes[index].AlphaGroup || _nodes[index].TransformGroup;
        int childClip = clipsChildren ? index : clipAncestor;
        if (keepsSpans)
        {
            return;
        }

        _nodes[index].KeptSpansVersion = desc.IsParagraph && !spansLeftOut ? desc.SpansVersion : 0;
        _nodes[index].KeptChildClip = childClip;
        if (_nodes[index].KeptSpansVersion != 0)
        {
            _spanKeepers.Add(index);
        }

        // Remember the previous child order, then rebuild the child list from the description.
        int oldStart = _scratchTop;
        for (int child = _nodes[index].FirstChild; child >= 0; child = _nodes[child].NextSibling)
        {
            PushScratch(child);
        }

        int oldEnd = _scratchTop;

        int cursor = oldStart;
        bool orderChanged = false;
        int prev = -1;
        int position = 0;
        float carried = 0; // how far the last row that stayed moves: one that comes after it is carried in with it
        int run = -1;      // the first row of the run being inserted
        CallSiteKeys(items, desc.FirstChild);
        for (int childItem = desc.FirstChild; childItem >= 0; childItem = items[childItem].NextSibling, position++)
        {
            long key;
            if (items[childItem].HasKey)
            {
                key = items[childItem].Key;
            }
            else if (items[childItem].SourceFile != null)
            {
                key = _callSiteKeys[childItem];
            }
            else
            {
                key = position;
            }

            bool found = _byKey.TryGetValue(new NodeKey(index, key), out int existing);
            if (found && _nodes[existing].Generation == _generation)
            {
                // A key already used by an earlier sibling this update (or a Key() equal to an unkeyed
                // sibling's position). Don't fail the frame: the first keeps the key and this one gets a
                // derived key, stable across updates as long as the sibling order is.
                key = ResolveDuplicateKey(index, key);
                found = _byKey.TryGetValue(new NodeKey(index, key), out existing);
            }
            // An element that starts or stops looping under the same key, a button that becomes a spinner, is a new
            // element: kept, the spinner sprang from the button's box and drew its fill, turned by the spin, a tall
            // tilted pill. The old one shrinks into the new one's box as it fades, and the new one comes in where it
            // is (FinishReplacements). Role alone isn't the test: a password field shown and hidden changes role and
            // keeps its focus.
            int replaced = -1;
            if (found && !_nodes[existing].IsNew && _nodes[existing].SentLoop.X != items[childItem].Loop.X)
            {
                _byKey.Remove(new NodeKey(index, key));
                found = false;
                replaced = existing;
            }

            // So is one placed over the window where an element in the flow was, or the other way: a palette's scrim,
            // made on the line of the empty box the palette leaves while shut, took the box's node and, in a page
            // that springs, grew across the window out of the box's place rather than fading in over all of it.
            if (found && !_nodes[existing].IsNew && _nodes[existing].Overlay != items[childItem].Overlay)
            {
                _byKey.Remove(new NodeKey(index, key));
                found = false;
            }

            if (!found)
            {
                existing = CreateNode(index, key);
                orderChanged = true;
                if (replaced >= 0)
                {
                    _nodes[replaced].ReplacedBy = existing + 1;
                    _nodes[replaced].ReplacerLoops = items[childItem].Loop.X != 0;
                }
            }

            if (!orderChanged)
            {
                if (cursor < oldEnd && _scratch[cursor] == existing)
                {
                    cursor++;
                }
                else
                {
                    orderChanged = true;
                }
            }

            _nodes[existing].Generation = _generation;
            if (_nodes[existing].IsNew)
            {
                _nodes[existing].Path = ElementPath.Mix(_nodes[index].Path, key);
            }

            if (prev < 0)
            {
                _nodes[index].FirstChild = existing;
            }
            else
            {
                _nodes[prev].NextSibling = existing;
            }

            _nodes[existing].NextSibling = -1;
            prev = existing;
            if (desc.Virtual)
            {
                int row = desc.VirtualFirst + position;
                if (rowMotion)
                {
                    EnterRow(index, existing, row, ref carried, ref run);
                }

                _nodes[existing].RowIndex = row;
            }

            // A virtualised list's rows may be matched by slot, so a scroll would slide each one to another row's
            // place: they move by default only when rows came or went (rowMotion), which a scroll never does.
            bool childAnimated = desc.Virtual ? own || rowMotion : animated;
            Reconcile(
                items, childItem, existing, childAnimated, own, spring, childClip, turnedOff, inert, noHit, readOnly);
        }

        if (prev < 0)
        {
            _nodes[index].FirstChild = -1;
        }

        if (cursor != oldEnd)
        {
            orderChanged = true;
        }

        int gone = int.MinValue, goneRun = 0; // the last row that went, and the first of its run
        for (int i = oldStart; i < oldEnd; i++)
        {
            int old = _scratch[i];
            if (!_nodes[old].Alive || _nodes[old].Generation == _generation)
            {
                continue;
            }

            NoteGoneSide(old, i, oldStart, oldEnd);

            if (rowMotion && _nodes[old].HasSentRect)
            {
                // Rows pushed past the window's end go down with the rest; closed rows tuck under the row before them.
                int row = _nodes[old].RowIndex;
                if (row != gone + 1)
                {
                    goneRun = row;
                }

                gone = row;
                float stride = _nodes[index].VRowHeight + _nodes[index].Layout.Gap;
                float dy = countChange > 0
                    ? countChange * stride
                    : RowTop(ref _nodes[index], goneRun) - stride - RowTop(ref _nodes[index], row);
                LeaveRow(old, dy, _nodes[old].Spring);
                RemoveSubtree(old);
                continue;
            }

            if (_nodes[old].HasSentRect
                && _nodes[old].HasSentPaint
                && _animateLayout
                && (_nodes[old].Paint.Morph != 0 || _nodes[old].ReplacedBy != 0))
            {
                AddMorphSource(old);
            }
            else
            {
                if (Disappears(old, index))
                {
                    // Once all is matched: whether something comes after it is known only when what follows its
                    // parent has been matched too.
                    _leaving.Add((old, index));
                    continue;
                }

                RemoveSubtree(old);
            }
        }

        _goneSide = EndSide.Unknown;
        _scratchTop = oldStart;

        if (orderChanged)
        {
            MarkDirty(index);
            _orderDirty = true;
        }
    }

    // Whether a paragraph of a StyledText keeps the spans it has: the version is the one its spans were taken at,
    // and nothing they take from it or the update has changed, its text style, colour and decoration, the theme, what
    // it inherits. (A paragraph's node keeps its decoration, as a span's does, for this.)
    private bool KeepsSpans(
        int index,
        ref ElementDesc<TMsg> desc,
        bool animated,
        bool own,
        SpringSpec spring,
        bool disabled,
        bool inert,
        bool readOnly,
        bool noHit,
        int clipAncestor)
    {
        ref Node node = ref _nodes[index];
        return desc.IsParagraph
            && desc.SpansVersion != 0
            && node.KeptSpansVersion == desc.SpansVersion
            && !node.IsNew
            && node.IsParagraph
            && node.HasText
            && !_themeChanged
            && _texts[index] is { } layout
            && layout.Style == desc.Text
            && node.Paint.TextColor == desc.Paint.TextColor
            && node.Decoration == desc.Decoration
            && node.Animated == animated
            && node.OwnSpring == own
            && node.Spring == spring
            && node.Disabled == disabled
            && node.Inert == inert
            && node.ReadOnly == readOnly
            && node.NoHit == noHit
            && node.SentClip == clipAncestor;
    }

    // Removal of an element with a morph key waits until the update has reconciled everything (ResolveMorphs).
    // It is already out of its parent's children; its slot isn't freed, so no new node can take it meanwhile.
    private void AddMorphSource(int index)
    {
        if (_morphFromCount == _morphFrom.Length)
        {
            Array.Resize(ref _morphFrom, _morphFromCount * 2);
        }

        ref Node node = ref _nodes[index];
        // Replaced, it is no morph source for others: it goes into what took its key.
        int replacer = node.ReplacedBy;
        _morphFrom[_morphFromCount++] = new MorphSource
        {
            Key = replacer != 0 ? 0 : node.Paint.Morph,
            Node = index,
            Rect = node.SentRect,
            Fill = node.SentFill,
            Radius = node.SentRadius,
            Matched = replacer != 0,
            Replacer = replacer,
        };
        // What stopped looping (a spinner that becomes a button again) grows from its box, as a morph does.
        if (replacer != 0 && !node.ReplacerLoops)
        {
            _nodes[replacer - 1].MorphFrom = _morphFromCount;
        }
    }

    // An element that started or stopped looping under another's key (Reconcile): now that layout has placed the new
    // one, the old one, its box and contents, shrinks or grows into the new one's box and fades as it goes; the new
    // one fades in, a spinner growing from half its size where it turns (the button's own size, turned by its spin,
    // was the tilted pill). A button that comes back has grown from the spinner's box (SyncBounds).
    private void FinishReplacements()
    {
        for (int source = 0; source < _morphFromCount; source++)
        {
            if (_morphFrom[source].Replacer == 0)
            {
                continue;
            }

            int old = _morphFrom[source].Node, replacement = _morphFrom[source].Replacer - 1;
            RectF from = _morphFrom[source].Rect;
            if (_nodes[replacement].Alive && _nodes[replacement].HasSentRect)
            {
                RectF to = _nodes[replacement].SentRect;
                SpringSpec spec = _nodes[replacement].OwnSpring ? _nodes[replacement].Spring : MorphSpring;
                // Centre to centre, and the scale from the old box's size to the new one's.
                var pose = new Vector4(
                    to.X + (to.Width / 2) - (from.X + (from.Width / 2)),
                    to.Y + (to.Height / 2) - (from.Y + (from.Height / 2)),
                    from.Width > 0 ? to.Width / from.Width : 1,
                    from.Height > 0 ? to.Height / from.Height : 1);
                Send(CompositorCommand.Animate(old + 1, VisualProperty.Transform, pose, spec, _now));
                var fade = new SpringSpec(spec.Duration * LeaveFade, 0);
                Send(CompositorCommand.Retire(old + 1, _now, fade, fadeOut: true));
                for (int child = _nodes[old].FirstChild; child >= 0; child = _nodes[child].NextSibling)
                {
                    RetireSubtree(child);
                }

                if (_nodes[replacement].HasSentPaint)
                {
                    FadeIn(replacement, VisualProperty.Opacity, new Vector4(_nodes[replacement].SentOpacity, 0, 0, 0));
                    if (_nodes[replacement].SentLoop.X != 0)
                    {
                        var halfSize = new Vector4(0, 0, 0.5f, 0.5f);
                        int visual = replacement + 1;
                        Send(CompositorCommand.Set(visual, VisualProperty.Transform, halfSize, _now));
                        Send(CompositorCommand.Animate(visual, VisualProperty.Transform, IdentityPose, spec, _now));
                    }
                }
            }

            RemoveSubtree(old);
        }
    }

    private void AddMorphTarget(int node)
    {
        if (_morphToCount == _morphTo.Length)
        {
            Array.Resize(ref _morphTo, _morphToCount * 2);
        }

        _morphTo[_morphToCount++] = node;
    }

    // Every array kept by node index, made the same length: grown as a node is made past the end, shrunk by Trim.
    private void ResizeNodes(int size)
    {
        Array.Resize(ref _nodes, size);
        Array.Resize(ref _clicks, size);
        Array.Resize(ref _extras, size);
        Array.Resize(ref _texts, size);
        Array.Resize(ref _editors, size);
        Array.Resize(ref _richShapes, size);
        Array.Resize(ref _richLinks, size);
        Array.Resize(ref _dismiss, size);
        Array.Resize(ref _contextMenus, size);
        Array.Resize(ref _middleClicks, size);
        Array.Resize(ref _scrolled, size);
        Array.Resize(ref _selectAlls, size);
        Array.Resize(ref _copies, size);
        Array.Resize(ref _changes, size);
        Array.Resize(ref _drops, size);
        Array.Resize(ref _resizes, size);
        Array.Resize(ref _moves, size);
        Array.Resize(ref _fileDrops, size);
        Array.Resize(ref _tooltips, size);
        Array.Resize(ref _tooltipImages, size);
        Array.Resize(ref _tooltipImageSizes, size);
        Array.Resize(ref _inputs, size);
        Array.Resize(ref _selects, size);
        Array.Resize(ref _controls, size);
        Array.Resize(ref _labels, size);
        Array.Resize(ref _sources, size);
        Array.Resize(ref _a11y, size);
        Array.Resize(ref _images, size);
        Array.Resize(ref _gridTracks, size);
        Array.Resize(ref _gridSizes, size);
    }

    private int CreateNode(int parent, long key)
    {
        int index;
        if (_freeCount > 0)
        {
            index = _free[--_freeCount];
        }
        else
        {
            index = _highWater++;
            if (index == _nodes.Length)
            {
                ResizeNodes(index * 2);
            }
        }

        ElementsMadeOrRemoved++;
        ref Node node = ref _nodes[index];
        node = default;
        node.Key = key;
        node.Parent = parent;
        node.FirstChild = node.NextSibling = -1;
        node.SentOrder = -1;
        node.SentClip = -1;
        node.AnchorNode = -1;
        _editors[index] = null;
        _tooltips[index] = null;
        _tooltipImages[index] = null;
        _inputs[index] = default;
        _selects[index] = null;
        _controls[index] = null;
        _labels[index] = null;
        _sources[index] = default;
        _a11y[index] = default;
        _images[index] = null;
        node.Alive = node.IsNew = node.MeasureDirty = node.ArrangeDirty = true;
        node.Made = ++_nodesMade;
        if (parent >= 0)
        {
            _byKey.Add(new NodeKey(parent, key), index);
        }

        NodeCount++;
        Send(CompositorCommand.Create(index + 1, _now));
        return index;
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
        // 1 + the element that took its key and started or stopped looping (FinishReplacements)
        public int Replacer;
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
    private void SyncGridTracks(int index, ref ElementDesc<TMsg> desc)
    {
        ref Node node = ref _nodes[index];
        int columns = desc.Layout.Grid ? desc.ColumnCount : 0;
        int rows = desc.Layout.Grid ? desc.RowCount : 0;
        ReadOnlySpan<Track> columnTracks = _renderTracks.AsSpan(desc.ColumnStart, columns);
        ReadOnlySpan<Track> rowTracks = _renderTracks.AsSpan(desc.RowStart, rows);
        Track[]? held = _gridTracks[index];
        if (node.GridColumns == columns
            && node.GridRows == rows
            && (columns + rows == 0
                || (columnTracks.SequenceEqual(held.AsSpan(0, columns))
                    && rowTracks.SequenceEqual(held.AsSpan(columns, rows)))))
        {
            return;
        }

        if (columns + rows > (held?.Length ?? 0))
        {
            _gridTracks[index] = held = new Track[Math.Max(8, columns + rows)];
        }

        columnTracks.CopyTo(held.AsSpan());
        rowTracks.CopyTo(held.AsSpan(columns));
        node.GridColumns = columns;
        node.GridRows = rows;
        MarkDirty(index);
    }

    private void SyncImage(int index, ref ElementDesc<TMsg> desc)
    {
        ref Node node = ref _nodes[index];
        ImageSource? image = desc.Image;
        _images[index] = image;
        int id = image?.Id ?? 0;
        ImageState state = image?.State ?? ImageState.Loading;
        bool changed = id != node.SentImageId || state != node.SentImageState;
        if (!changed && (id == 0 || desc.Fit == node.SentFit))
        {
            return;
        }

        if (changed)
        {
            MarkDirty(index);
        }

        node.SentImageId = id;
        node.SentImageState = state;
        node.SentFit = desc.Fit;
        Send(CompositorCommand.Image(index + 1, id, desc.Fit, (int)state, _now));
    }

    /// <summary>Sends the icon's path when it changed; a new view box size lays out again.</summary>
    /// <returns>Whether it became or stopped being an icon.</returns>
    private bool SyncPath(int index, ref ElementDesc<TMsg> desc)
    {
        ref Node node = ref _nodes[index];
        VectorPath? path = desc.IconPath;
        int id = path?.Id ?? 0;
        if (id == node.SentPathId)
        {
            return false;
        }

        bool toggled = id == 0 != (node.SentPathId == 0);
        Vector2 size = path == null ? default : new Vector2(path.ViewBox.Width, path.ViewBox.Height);
        if (size != node.PathSize)
        {
            MarkDirty(index);
        }

        node.PathSize = size;
        node.SentPathId = id;
        node.IconPath = path;
        Send(CompositorCommand.Path(index + 1, id, _now));
        return toggled;
    }

    /// <summary>Sends a plot's points when its series, its version or its style changed.</summary>
    /// <returns>Whether it became or stopped being a plot.</returns>
    private bool SyncPlot(int index, ref ElementDesc<TMsg> desc)
    {
        ref Node node = ref _nodes[index];
        PlotSeries? series = desc.Plot;
        int id = series?.Id ?? 0;
        if (id == 0 && node.SentPlotId == 0)
        {
            return false;
        }

        if (id == node.SentPlotId && series!.Version == node.SentPlotVersion && desc.PlotWidth == node.SentPlotWidth
            && desc.PlotArea == node.SentPlotArea)
        {
            return false;
        }

        bool toggled = id == 0 != (node.SentPlotId == 0);
        node.SentPlotId = id;
        if (series == null)
        {
            Send(CompositorCommand.Rects(index + 1, 0, _now));
            return toggled;
        }

        node.SentPlotVersion = series.Version;
        node.SentPlotWidth = desc.PlotWidth;
        node.SentPlotArea = desc.PlotArea;
        ReadOnlySpan<float> values = series.Values;
        Send(CompositorCommand.Rects(index + 1, values.Length + 1, _now));
        Send(CompositorCommand.Rect(index + 1, CommandKind.PlotStyle, desc.PlotWidth, desc.PlotArea, 0, 0, _now));
        for (int i = 0; i < values.Length; i++)
        {
            Send(CompositorCommand.Rect(
                index + 1, CommandKind.PlotPoint, series.XOf(i), series.YOf(values[i]), 0, 0, _now));
        }

        return toggled;
    }

    /// <summary>After an update: a disabled element loses hover, press, focus and any drag in progress.</summary>
    private void DropDisabledInteraction()
    {
        if (_focused >= 0 && _nodes[_focused].Disabled)
        {
            SetFocus(-1);
        }

        if (_hovered >= 0 && _nodes[_hovered].Disabled)
        {
            int hovered = _hovered;
            _hovered = -1;
            SyncInteraction(hovered);
            SyncHoverAround(hovered);
        }

        if (_pressed >= 0 && _nodes[_pressed].Disabled)
        {
            int pressed = _pressed;
            _pressed = -1;
            SyncInteraction(pressed);
        }

        if (_sliding >= 0 && _nodes[_sliding].Disabled)
        {
            _sliding = -1;
        }

        if (_held >= 0 && _nodes[_held].Disabled)
        {
            GiveUpHeld();
        }

        if (_selecting >= 0 && _nodes[_selecting].Disabled)
        {
            _selecting = -1;
        }
    }

    private void RemoveSubtree(int index)
    {
        if (_selRoot >= 0)
        {
            LeaveSelectionEnd(index);
        }

        // A presented popup fades out under ghost ids in the compositor; the removals below then miss.
        if (_nodes[index].Overlay && _nodes[index].HasSentPaint && PopupTransitions)
        {
            Send(CompositorCommand.Retire(index + 1, _now));
        }

        for (int child = _nodes[index].FirstChild; child >= 0;)
        {
            int next = _nodes[child].NextSibling;
            RemoveSubtree(child);
            child = next;
        }

        ref Node node = ref _nodes[index];
        // Only when the key is still this node's: a morph source is removed late, after its parent may have gone
        // and its slot (and so this key) been taken by another node.
        var nodeKey = new NodeKey(node.Parent, node.Key);
        if (_byKey.TryGetValue(nodeKey, out int owner) && owner == index)
        {
            _byKey.Remove(nodeKey);
        }

        if (node.Virtual)
        {
            _virtualByPath.Remove(node.Path);
        }

        if (node.IsSection)
        {
            DropSection(index, ref node);
        }

        if (node.WidthAskCount > 0)
        {
            _askedByPath.Remove(node.Path);
            node.WidthAskCount = 0;
        }

        node.Virtual = false;
        node.Alive = false;
        node.FirstChild = node.NextSibling = -1;
        if (_hovered == index)
        {
            _hovered = -1;
        }

        // A thumb held on a pane that goes lets go: a pane made after in its slot isn't the one held.
        if (_dragScroller == index)
        {
            _dragScroller = -1;
            _dragPending = false;
        }

        if (_hoverHeldIn == index)
        {
            _hoverHeldIn = -1;
        }

        if (_pointerHit == index)
        {
            _pointerHit = -1;
        }

        if (_revealGroup == index)
        {
            _revealGroup = -1;
        }

        node.RevealGroup = false;
        node.HasSharers = false;
        if (_pressed == index)
        {
            _pressed = -1;
        }

        if (_shortcutContext == index)
        {
            _shortcutContext = node.Parent >= 0 && _nodes[node.Parent].Alive ? node.Parent : -1;
        }

        if (_focused == index)
        {
            // the list holds it while the row is away
            _focused = IsListRow(index) && node.Parent >= 0 && _nodes[node.Parent].Alive ? node.Parent : -1;
            // A row of a virtual list scrolled out of its window isn't gone: focusing another would scroll back.
            if (_focused < 0 && !(node.Parent >= 0 && _nodes[node.Parent].Virtual))
            {
                OrphanFocus(index);
            }
        }

        for (int i = 0; i < _menuDepth; i++)
        {
            if (_menuReturn[i] == index)
            {
                _menuReturn[i] = -1;
            }

            if (_menuPopup[i] == index)
            {
                _menuPopup[i] = -1;
            }
        }

        if (_selecting == index)
        {
            _selecting = -1;
        }

        if (_parkedSelection == index)
        {
            _parkedSelection = -1;
        }

        if (_sliding == index)
        {
            _sliding = -1;
        }

        if (_held == index)
        {
            GiveUpHeld();
        }

        if (_moveOwner == index)
        {
            _moveOwner = -1;
        }

        if (_tooltipOwner == index)
        {
            _tooltipOwner = -1;
        }

        if (_dragCandidate == index)
        {
            _dragCandidate = -1;
        }

        if (_dragTarget == index)
        {
            _dragTarget = -1;
        }

        if (_autoScroll == index)
        {
            _autoScroll = -1;
        }

        _editors[index] = null;
        _tooltips[index] = null;
        _tooltipImages[index] = null;
        if (node.HasInput)
        {
            _inputs[index] = default;
            node.HasInput = false;
        }

        _selects[index] = null;
        _controls[index] = null;
        _images[index] = null;
        // what a removed element held goes with it, not when its slot is next taken
        node.IconPath = null;
        node.ColorRuns = null;
        node.TextMarks = null;
        ReleaseText(index);
        node.Overlay = false;
        if (_freeCount == _free.Length)
        {
            Array.Resize(ref _free, _free.Length * 2);
        }

        _free[_freeCount++] = index;
        NodeCount--;
        ElementsMadeOrRemoved++;
        Send(CompositorCommand.Remove(index + 1, _now));
    }

    private void ReleaseText(int node)
    {
        if (_texts[node] is not { } spare)
        {
            return;
        }

        if (_spareTextCount == _spareTexts.Length)
        {
            Array.Resize(ref _spareTexts, _spareTextCount * 2);
        }

        _spareTexts[_spareTextCount++] = spare;
        _texts[node] = null;
    }

    // Best fit among the newest spares: the smallest that holds the text, else the largest. Taking
    // just the top hands a date to a layout that held "Folder", so rows scrolling in grew one recycled
    // layout after another for many passes; matched by size, each kind of text keeps finding a layout
    // that already fits it.
    private TextLayout SpareText(int length)
    {
        if (_spareTextCount == 0)
        {
            return new TextLayout();
        }

        int best = _spareTextCount - 1, stop = Math.Max(0, _spareTextCount - 32);
        int bestCap = _spareTexts[best].Capacity;
        for (int i = best - 1; i >= stop && bestCap != length; i--)
        {
            int cap = _spareTexts[i].Capacity;
            bool fits = cap >= length, bestFits = bestCap >= length;
            if (fits ? !bestFits || cap < bestCap : !bestFits && cap > bestCap)
            {
                best = i;
                bestCap = cap;
            }
        }
        // None of those fits: look through the older ones before growing one.
        for (int i = stop - 1; i >= 0 && bestCap < length; i--)
        {
            if (_spareTexts[i].Capacity >= length)
            {
                best = i;
                bestCap = _spareTexts[i].Capacity;
            }
        }

        TextLayout layout = _spareTexts[best];
        _spareTexts[best] = _spareTexts[--_spareTextCount];
        _spareTexts[_spareTextCount] = null!;
        return layout;
    }

    // A text that outgrows its layout trades it for a spare that holds it, if there is one, and only
    // grows a layout when none does. Best fit hands a short label the smallest spare that holds it; a
    // table cell laid out for a short client name and then given a longer one grew that layout, one cell
    // each time a filter brought the rows back, while larger spares sat unused.
    private bool TradeText(int node, ref TextLayout layout, int length)
    {
        if (layout.Capacity >= length || _spareTextCount == 0)
        {
            return false;
        }

        TextLayout spare = SpareText(length);
        if (spare.Capacity < length)
        {
            _spareTexts[_spareTextCount++] = spare; // there was room: it just came out
            return false;
        }

        _spareTexts[_spareTextCount++] = layout;
        _texts[node] = layout = spare;
        return true;
    }

    private void MarkDirty(int node)
    {
        // Invariant: a dirty node's ancestors are dirty, so the walk can stop at the first dirty one.
        while (node >= 0 && !_nodes[node].MeasureDirty)
        {
            _nodes[node].MeasureDirty = true;
            _nodes[node].ArrangeDirty = true;
            node = _nodes[node].Parent;
        }

        if (node >= 0)
        {
            _nodes[node].ArrangeDirty = true;
        }
    }

    // Text ---------------------------------------------------------------------------------------

    private static float WrapWidth(in LayoutStyle layout)
    {
        if (layout.Width.Kind == SizeKind.Fixed)
        {
            return MathF.Max(0, layout.Width.Value - layout.Padding.Horizontal);
        }

        if (layout.MaxWidth > 0)
        {
            return MathF.Max(0, layout.MaxWidth - layout.Padding.Horizontal);
        }

        return 0;
    }

    /// <summary>
    /// A span has no layout of its own: its paragraph shapes it with the others. A new span, or one whose lines
    /// change, has the paragraph send its glyphs again (a changed run of text re-lays the paragraph out anyway).
    /// </summary>
    private void ReconcileSpan(int index, ref ElementDesc<TMsg> desc)
    {
        ref Node node = ref _nodes[index];
        if (node.HasText)
        {
            ClearText(index);
        }

        bool changed = node.IsNew || !node.IsSpan || node.Decoration != desc.Decoration;
        node.IsSpan = true;
        node.Decoration = desc.Decoration;
        int parent = node.Parent;
        int start = desc.TextStart - _paragraphStart;
        if (node.SpanStart != start || node.SpanEnd != start + desc.TextLength)
        {
            changed = true;
        }

        node.SpanStart = start;
        node.SpanEnd = start + desc.TextLength;
        if (changed && parent >= 0)
        {
            _nodes[parent].TextVersion++;
            MarkDirty(parent);
        }
    }

    private void ClearSpan(int index)
    {
        ref Node node = ref _nodes[index];
        node.IsSpan = false;
        if (node.HasSentText)
        {
            Send(CompositorCommand.Text(index + 1, 0, 0, 0, _now));
        }

        if (node.HasSentText)
        {
            Send(CompositorCommand.Rects(index + 1, 0, _now));
        }

        node.HasSentText = false;
        node.HasSentTextColor = false;
        MarkDirty(index);
    }

    // Whether a style is the one a node has, bit for bit: a record struct's Equals takes the other by value, a copy of
    // 512 bytes for a paint, and compares field by field, both for each element on each update. Only 0 and -0 differ
    // from it, and then the style is sent again.
    private static bool SameBits<T>(in T kept, in T given)
        where T : unmanaged =>
        MemoryMarshal.AsBytes(new ReadOnlySpan<T>(in kept)).SequenceEqual(
            MemoryMarshal.AsBytes(new ReadOnlySpan<T>(in given)));

    // Stores the rarer paint an element has, and says whether it changed. One with none left keeps what it had, which
    // its paint's flags then say isn't there.
    private bool TakeExtras(int index, int slot)
    {
        ref PaintExtras given = ref _renderExtras[slot - 1];
        if (SameBits(in _extras[index], in given))
        {
            return false;
        }

        _extras[index] = given;
        return true;
    }

    // Stores the messages an element delivers, from its slot in the render's, or clears them where it had some and has
    // none now (slot 0). Most elements have none and never come here; a new node does, as its place may hold what the
    // node that had it before left.
    private void TakeHandlers(int index, int slot)
    {
        ref HandlerDesc<TMsg> given = ref slot > 0 ? ref _renderHandlers[slot - 1] : ref _noHandlers[0];
        ref Node node = ref _nodes[index];
        bool isNew = node.IsNew;
        node.HasHandlers = slot > 0;
        // Stored without asking: a control's own message and a list's edges come with no flag.
        node.HasClick = given.HasClick;
        _clicks[index] = given.Click;
        node.HasChange = given.HasChange;
        _changes[index] = given.Change;
        KeepHandler(_contextMenus, index, given.ContextMenu, given.HasContextMenu, ref node.HasContextMenu, isNew);
        KeepHandler(_middleClicks, index, given.MiddleClick, given.HasMiddleClick, ref node.HasMiddleClick, isNew);
        KeepHandler(_dismiss, index, given.Dismiss, given.HasDismiss, ref node.HasDismiss, isNew);
        KeepHandler(_drops, index, given.Drop, given.HasDrop, ref node.HasDrop, isNew);
        KeepHandler(_fileDrops, index, given.FileDrop, given.HasFileDrop, ref node.HasFileDrop, isNew);
        KeepHandler(_resizes, index, given.Resize, given.HasResize, ref node.HasResize, isNew);
        KeepHandler(_moves, index, given.Moved, given.HasMoved, ref node.HasMoved, isNew);
        KeepHandler(_selectAlls, index, given.SelectAll, given.HasSelectAll, ref node.HasSelectAll, isNew);
        KeepHandler(_copies, index, given.Copy, given.HasCopy, ref node.HasCopy, isNew);
        KeepHandler(_richLinks, index, given.RichLink, given.HasRichLink, ref node.HasRichLink, isNew);
        KeepHandler(_scrolled, index, given.Scrolled, given.HasScrolled, ref node.HasScrolled, isNew);
        if (given.HasScrolled)
        {
            _scrollWatchers.Add(index);
        }
    }

    // Stores the message of one kind, where the element has one or had one to clear, and whether it has one.
    private static void KeepHandler(TMsg[] handlers, int index, in TMsg handler, bool has, ref bool had, bool isNew)
    {
        if (has || had || isNew)
        {
            handlers[index] = handler;
        }

        had = has;
    }

    private void ReconcileText(int index, ElementDesc<TMsg>[] items, ref ElementDesc<TMsg> desc)
    {
        ref Node node = ref _nodes[index];
        if (desc.IsParagraph || node.IsParagraph)
        {
            node.IsParagraph = desc.IsParagraph;
            _paragraphStart = desc.TextStart;
            if (desc.IsParagraph)
            {
                ReconcileParagraph(index, items, ref desc);
                return;
            }
        }

        node.HasText = true;
        ReadOnlySpan<char> text = _chars.AsSpan(desc.TextStart, desc.TextLength);
        bool fresh = _texts[index] == null; // new, or text again after none: a spare knows nothing of this node
        TextLayout layout = _texts[index] ??= SpareText(text.Length); // per node slot, reused when the slot is
        // Once arranged, the wrap width is the arranged content width (kept by Arrange); before
        // that, the best guess is a fixed or maximum width.
        float wrap = 0;
        if (desc.Text.Wrap)
        {
            wrap = fresh || node.IsNew || !node.HasRect ? WrapWidth(desc.Layout) : layout.WrapWidth;
        }

        fresh |= TradeText(index, ref layout, text.Length);
        // Unchanged label: one span compare and a struct compare, no allocation.
        if (Shaper == null)
        {
            layout.KeepText(text); // no fonts: nothing is shaped, but the semantic tree still has the text
            return;
        }

        if (!(node.IsNew || fresh || layout.NeedsLayout(text, desc.Text, wrap)))
        {
            return;
        }

        layout.Layout(Shaper, text, desc.Text, wrap);
        node.TextVersion++;
        MarkDirty(index);
        node.ArrangeDirty = true;
    }

    // A superscript or subscript span's size, and how far it is lifted or lowered, as shares of its own size: about
    // where a browser puts sup and sub.
    private const float ScriptScale = 0.75f;
    private const float SuperscriptRise = 1 / 3f;
    private const float SubscriptDrop = 1 / 5f;

    /// <summary>A paragraph is laid out like a label, with one style run per span.</summary>
    private void ReconcileParagraph(int index, ElementDesc<TMsg>[] items, ref ElementDesc<TMsg> desc)
    {
        ref Node node = ref _nodes[index];
        node.HasText = true;
        ReadOnlySpan<char> text = _chars.AsSpan(desc.TextStart, desc.TextLength);
        bool fresh = _texts[index] == null;
        TextLayout layout = _texts[index] ??= SpareText(text.Length);
        int runs = 0;
        for (int child = desc.FirstChild; child >= 0; child = items[child].NextSibling)
        {
            if (runs == _runScratch.Length)
            {
                Array.Resize(ref _runScratch, runs * 2);
            }

            ref ElementDesc<TMsg> span = ref items[child];
            (float size, float rise) = span.Script switch
            {
                > 0 => (span.Text.Size * ScriptScale, span.Text.Size * SuperscriptRise),
                < 0 => (span.Text.Size * ScriptScale, -span.Text.Size * SubscriptDrop),
                _ => (span.Text.Size, 0f),
            };
            _runScratch[runs++] = new TextRun(
                span.TextStart + span.TextLength - desc.TextStart,
                span.Text.Font,
                size,
                span.Layout.Padding.Left,
                span.Layout.Padding.Right,
                rise);
        }

        if (runs == 0)
        {
            if (_runScratch.Length == 0)
            {
                Array.Resize(ref _runScratch, 4);
            }

            _runScratch[runs++] = new TextRun(0, desc.Text.Font, desc.Text.Size);
        }

        ReadOnlySpan<TextRun> runSpan = _runScratch.AsSpan(0, runs);
        float wrap = 0;
        if (desc.Text.Wrap)
        {
            wrap = fresh || node.IsNew || !node.HasRect ? WrapWidth(desc.Layout) : layout.WrapWidth;
        }

        fresh |= TradeText(index, ref layout, text.Length);
        if (Shaper == null)
        {
            layout.KeepText(text);
            return;
        }

        if (!(node.IsNew || fresh || layout.NeedsLayout(text, desc.Text, wrap, runSpan)))
        {
            return;
        }

        layout.Layout(Shaper, text, desc.Text, wrap, runSpan);
        node.TextVersion++;
        MarkDirty(index);
        node.ArrangeDirty = true;
    }

    // A node that no longer shows text gives its layout back, so a long one isn't kept by a box.
    private void ClearText(int index)
    {
        ref Node node = ref _nodes[index];
        node.HasText = false;
        ReleaseText(index);
        MarkDirty(index);
        if (node.HasSentText && HasRects(in node))
        {
            Send(CompositorCommand.Rects(index + 1, 0, _now));
        }

        node.SpellHash = 0;
        node.SentMarkHash = 0;
        node.MatchHash = 0;
        node.SelA = node.SelB = 0;
        node.SelMore = false;
        if (node.HasSentText)
        {
            Send(CompositorCommand.Text(index + 1, 0, 0, 0, _now));
        }

        node.HasSentText = false;
        node.HasSentTextColor = false;
    }

    /// <summary>Places shaped glyphs in the arranged content box and sends them if anything changed.</summary>
    private void SyncText(int index)
    {
        ref Node node = ref _nodes[index];
        TextLayout? layout = _texts[index];
        if (!node.HasText || layout == null || Shaper == null)
        {
            return;
        }

        ref LayoutStyle nodeLayout = ref node.Layout;
        var box = new Vector4(
            node.Rect.X + nodeLayout.Padding.Left - node.SentRect.X - node.EditScrollX,
            node.Rect.Y + nodeLayout.Padding.Top - node.SentRect.Y,
            MathF.Max(0, node.Rect.Width - nodeLayout.Padding.Horizontal),
            MathF.Max(0, node.Rect.Height - nodeLayout.Padding.Vertical));
        int caretLine = NumberedCaretLine(index, layout);
        if (node.HasSentText
            && node.SentTextVersion == node.TextVersion
            && node.SentTextBox == box
            && node.SentInkHash == node.InkHash
            && node.SentCaretLine == caretLine
            && node.SentMarkHash == node.MarkHash
            && !node.BandStale)
        {
            return;
        }

        node.BandStale = false;
        node.SentInkHash = node.InkHash;
        node.SentCaretLine = caretLine;

        if (node.IsParagraph)
        {
            SyncParagraph(index, layout, box);
            node.HasSentText = true;
            node.SentTextVersion = node.TextVersion;
            node.SentTextBox = box;
            if (HasRects(in node))
            {
                SendSelectRects(index);
            }

            return;
        }

        int count = layout.Place(Shaper, box.Z, box.W, ref _placed, ref _lineEnds);
        TextStyle style = layout.Style;
        bool clip = _editors[index] != null;
        (int firstLine, int endLine) = FieldBand(index, layout);
        int from = firstLine == 0 ? 0 : _lineEnds![firstLine - 1];
        int to = endLine == 0 ? 0 : _lineEnds![endLine - 1];
        if (endLine == layout.LineCount)
        {
            to = count;
        }

        int numbers = node.NumberGutter > 0 ? NumberGlyphCount(layout, firstLine, endLine) : 0;
        Send(CompositorCommand.Text(index + 1, to - from + numbers, style.Font.Value, style.Size, _now, clip: clip));
        SendFieldGlyphs(index, layout, count, box, caretLine, firstLine, endLine);

        node.HasSentText = true;
        node.SentTextVersion = node.TextVersion;
        node.SentTextBox = box;
        if (HasRects(in node))
        {
            SendSelectRects(index);
        }
    }

    // Whether a text has rectangles sent on it or to send: a selection, squiggles, find highlights or marks.
    private static bool HasRects(in Node node) =>
        node.SelB > node.SelA || node.SelMore || node.SpellHash != 0 || node.MatchHash != 0
        || node.MarkHash != 0 || node.SentMarkHash != 0;

    /// <summary>
    /// Sends a paragraph's glyphs to its spans, each with its own font and size, and each span's pieces of each
    /// line as its box (fill, border, hit area) with its underline and strikethrough. Glyphs that belong to no span
    /// (an ellipsis) stay on the paragraph's own visual. Spans share the paragraph's bounds, so positions are the same.
    /// </summary>
    private void SyncParagraph(int node, TextLayout layout, Vector4 box)
    {
        int count = layout.Place(Shaper!, box.Z, box.W, ref _placed, ref _lineEnds);
        int runs = layout.Runs.Length;
        if (_runCounts.Length < runs + 1)
        {
            Array.Resize(ref _runCounts, Math.Max(_runCounts.Length * 2, runs + 1));
        }

        if (_runOrder.Length < count)
        {
            Array.Resize(ref _runOrder, Math.Max(_runOrder.Length * 2, count));
        }

        if (_glyphRun.Length < count)
        {
            Array.Resize(ref _glyphRun, Math.Max(_glyphRun.Length * 2, count));
        }
        // Bucket the placed glyphs by run (the last bucket: no run), keeping their order.
        Array.Clear(_runCounts, 0, runs + 1);
        for (int i = 0; i < count; i++)
        {
            int glyphRun = _placed[i].Cluster < 0 ? runs : layout.RunOf(_placed[i].Cluster);
            _glyphRun[i] = glyphRun;
            _runCounts[glyphRun]++;
        }

        int sum = 0;
        for (int runNumber = 0; runNumber <= runs; runNumber++)
        {
            int glyphs = _runCounts[runNumber];
            _runCounts[runNumber] = sum;
            sum += glyphs;
        }

        for (int i = 0; i < count; i++)
        {
            _runOrder[_runCounts[_glyphRun[i]]++] = i;
        }
        // _runCounts[run] is now the end of that run's glyphs in _runOrder.

        float dy = layout.PlaceOffsetY(box.W);
        ReadOnlySpan<TextLine> lines = layout.Lines;
        int runIndex = 0;
        for (int child = _nodes[node].FirstChild; child >= 0; child = _nodes[child].NextSibling, runIndex++)
        {
            ref Node span = ref _nodes[child];
            if (!span.IsSpan)
            {
                continue;
            }

            int from = runIndex == 0 ? 0 : _runCounts[runIndex - 1];
            int to = runIndex < runs ? _runCounts[runIndex] : from;
            if (runIndex >= runs)
            {
                from = to;
            }

            TextRun run = runIndex < runs ? layout.Runs[runIndex] : default;
            Send(CompositorCommand.Text(child + 1, to - from, run.Font.Value, run.Size, _now));
            for (int j = from; j < to; j++)
            {
                ref LayoutGlyph glyph = ref _placed[_runOrder[j]];
                Send(CompositorCommand.Glyph(child + 1, glyph.Glyph, box.X + glyph.X, box.Y + glyph.Y, _now));
            }

            SendSpanRects(child, runIndex, run, from, to, lines, box, dy);
            span.HasSentText = true;
        }

        int own = runs == 0 ? 0 : _runCounts[runs - 1];
        int ownCount = count - own;
        Send(CompositorCommand.Text(node + 1, ownCount, layout.Style.Font.Value, layout.Style.Size, _now));
        for (int j = own; j < count; j++)
        {
            ref LayoutGlyph glyph = ref _placed[_runOrder[j]];
            Send(CompositorCommand.Glyph(node + 1, glyph.Glyph, box.X + glyph.X, box.Y + glyph.Y, _now));
        }
    }

    /// <summary>
    /// A span's pieces: on each line, each stretch of consecutive glyphs from its run (right-to-left text inside
    /// left-to-right text can split it) covering the line's height, plus a line under or through each piece. Only the
    /// glyphs from the run's first to its last are looked at (<paramref name="from"/> to <paramref name="to"/> in
    /// _runOrder), from the line holding the first: a highlighted file is thousands of spans, and each looking at every
    /// glyph made laying it out grow with the square of its length.
    /// </summary>
    private void SendSpanRects(
        int span, int run, TextRun style, int from, int to, ReadOnlySpan<TextLine> lines, Vector4 box, float dy)
    {
        int first = from < to ? _runOrder[from] : 0;
        int last = from < to ? _runOrder[to - 1] + 1 : 0;
        int firstLine = LineHolding(first, lines.Length);
        TextDecoration deco = _nodes[span].Decoration;
        DecorationMetrics metrics = deco != TextDecoration.None
            ? Shaper!.GetDecorationMetrics(style.Font, style.Size)
            : default;
        int underlines = (deco & TextDecoration.Underline) != 0 ? 1 : 0;
        int strikes = (deco & TextDecoration.Strikethrough) != 0 ? 1 : 0;
        int perPiece = 1 + underlines + strikes;
        // Count first: the compositor reserves the rectangles up front.
        int pieces = 0;
        for (int lineIndex = firstLine, i = first; lineIndex < lines.Length && i < last; lineIndex++)
        {
            int end = Math.Min(_lineEnds![lineIndex], last);
            bool inPiece = false;
            for (; i < end; i++)
            {
                bool mine = InPiece(i, run, in lines[lineIndex]);
                if (mine && !inPiece)
                {
                    pieces++;
                }

                inPiece = mine;
            }
        }

        Send(CompositorCommand.Rects(span + 1, pieces * perPiece, _now));
        if (pieces == 0)
        {
            return;
        }
        // A padded span is an inline box, as CSS draws one: its fill covers its font's height and its padding, not
        // the line's.
        Edges pad = _nodes[span].Layout.Padding;
        bool inline = pad != default;
        float boxAbove = 0, boxHeight = 0;
        if (inline)
        {
            FontMetrics font = Shaper!.GetMetrics(style.Font, style.Size);
            boxAbove = font.Ascent + pad.Top;
            boxHeight = font.Ascent + font.Descent + pad.Top + pad.Bottom;
        }

        for (int lineIndex = firstLine, i = first; lineIndex < lines.Length && i < last; lineIndex++)
        {
            int end = Math.Min(_lineEnds![lineIndex], last);
            ref readonly TextLine line = ref lines[lineIndex];
            float top = box.Y + dy + line.Top, baseline = box.Y + dy + line.Baseline;
            while (i < end)
            {
                if (!InPiece(i, run, in line))
                {
                    i++;
                    continue;
                }
                // A piece that starts the run starts at its padding, which is before its first glyph.
                bool startsRun = i == 0 || _glyphRun[i - 1] != run;
                float x0 = _placed[i].X - (startsRun ? style.PadStart : 0), x1 = x0 + _placed[i].Advance;
                for (i++; i < end && InPiece(i, run, in line); i++)
                {
                    x0 = MathF.Min(x0, _placed[i].X);
                    x1 = MathF.Max(x1, _placed[i].X + _placed[i].Advance);
                }

                float x = box.X + x0, width = x1 - x0;
                if (inline)
                {
                    Send(CompositorCommand.Rect(
                        span + 1, CommandKind.BoxRect, x, baseline - boxAbove, width, boxHeight, _now));
                }
                else
                {
                    Send(CompositorCommand.Rect(span + 1, CommandKind.BoxRect, x, top, width, line.Height, _now));
                }

                if ((deco & TextDecoration.Underline) != 0)
                {
                    float underlineTop = baseline + metrics.UnderlineOffset - (metrics.UnderlineThickness * 0.5f);
                    Send(CompositorCommand.Rect(
                        span + 1, CommandKind.LineRect, x, underlineTop, width, metrics.UnderlineThickness, _now));
                }

                if ((deco & TextDecoration.Strikethrough) != 0)
                {
                    float strikeTop = baseline + metrics.StrikeOffset;
                    Send(CompositorCommand.Rect(
                        span + 1, CommandKind.LineRect, x, strikeTop, width, metrics.StrikeThickness, _now));
                }
            }
        }
    }

    // The line whose placed glyphs include this one: the first whose end is past it.
    private int LineHolding(int glyph, int lineCount)
    {
        int low = 0, high = lineCount;
        while (low < high)
        {
            int middle = (low + high) >>> 1;
            if (_lineEnds![middle] <= glyph)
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

    // A placed glyph of this run that isn't the space a line wrapped at (which hangs past the line's end).
    private bool InPiece(int glyph, int run, in TextLine line) =>
        _glyphRun[glyph] == run && _placed[glyph].Cluster < line.CharEnd;

    /// <summary>Shaped layout of a text element (tests, tooling); null if none.</summary>
    public TextLayout? GetTextLayout(int visualId)
    {
        int node = NodeOf(visualId);
        return node >= 0 && _nodes[node].HasText ? _texts[node] : null;
    }

    private void PushScratch(int value)
    {
        if (_scratchTop == _scratch.Length)
        {
            Array.Resize(ref _scratch, _scratch.Length * 2);
        }

        _scratch[_scratchTop++] = value;
    }

    // Layout (flexbox subset) --------------------------------------------------------------------

    private Vector2 Measure(int index)
    {
        ref Node node = ref _nodes[index];
        if (!node.MeasureDirty)
        {
            return node.Measured;
        }

        LastMeasured++;

        ref LayoutStyle layout = ref node.Layout;
        bool row = layout.Direction == Axis.Row;
        float main = 0, cross = 0;
        int flow = 0;
        for (int child = node.FirstChild; child >= 0; child = _nodes[child].NextSibling)
        {
            Vector2 measured = Measure(child);
            if (_nodes[child].Layout.Absolute || _nodes[child].IsSpan)
            {
                continue;
            }

            Edges margin = _nodes[child].Layout.Margin;
            main += row ? measured.X + margin.Horizontal : measured.Y + margin.Vertical;
            cross = MathF.Max(cross, row ? measured.Y + margin.Vertical : measured.X + margin.Horizontal);
            flow++;
        }

        if (flow > 1)
        {
            main += layout.Gap * (flow - 1);
        }

        // A wrapping container asks for one line's length, and is as deep as its lines were at the length it was
        // last arranged to (Arrange lays out again if that changes).
        if (layout.Wrap && !layout.Grid && flow > 0)
        {
            if (node.WrapKnown)
            {
                cross = WrappedCross(index, row, node.WrapAt);
            }

            node.WrapCross = cross;
        }

        float contentW = row ? main : cross;
        float contentH = row ? cross : main;
        if (layout.Grid)
        {
            PlaceGrid(index);
            contentW = SizeGridTracks(index, columns: true);
            contentH = SizeGridTracks(index, columns: false);
        }

        if (node.HasText && _texts[index] is { } text && Shaper != null)
        {
            // Round up so the arranged box never truncates the line it was measured for.
            // Wrapping text asks for its unwrapped width; Arrange re-breaks it at whatever it gets.
            contentW = MathF.Max(contentW, MathF.Ceiling(text.MaxContentWidth * PixelScale) / PixelScale);
            contentH = MathF.Max(contentH, text.Height);
        }
        // Content along a scroll axis scrolls instead of sizing the container, unless the container has a max
        // size there: then it fits its content up to that size and scrolls beyond it (a select's list). A dialog or
        // a popup fits its content too: placing it in the window bounds it. So does a scroller that shrinks along its
        // parent's line, as CSS's flex: its content's size until the line runs out of room, then less.
        bool shrinksAcross = false, shrinksDown = false;
        if (layout.Shrink && layout.Grow <= 0 && node.Parent >= 0)
        {
            bool parentIsRow = _nodes[node.Parent].Layout.Direction == Axis.Row;
            shrinksAcross = parentIsRow;
            shrinksDown = !parentIsRow;
        }

        // A max, in pixels or as a share of the parent, bounds a scroller, which is then its content's size up to it.
        if ((layout.Scroll & ScrollMode.Horizontal) != 0
            && layout.MaxWidth <= 0
            && layout.MaxWidthOfParent <= 0
            && !shrinksAcross)
        {
            contentW = 0;
        }

        // A multi-line field scrolls its own text, but grows with it until something bounds its height.
        if ((layout.Scroll & ScrollMode.Vertical) != 0
            && layout.MaxHeight <= 0
            && layout.MaxHeightOfParent <= 0
            && !node.Overlay
            && !shrinksDown
            && _editors[index] == null)
        {
            contentH = 0;
        }

        float width = layout.Width.Kind == SizeKind.Fixed ? layout.Width.Value : contentW + layout.Padding.Horizontal;
        float height = layout.Height.Kind == SizeKind.Fixed ? layout.Height.Value : contentH + layout.Padding.Vertical;
        if (_images[index] is { State: ImageState.Ready } image)
        {
            (width, height) = ImageSize(in layout, image.Size, width, height, node.AspectAt);
        }
        else if (node.PathSize.X > 0)
        {
            (width, height) = ImageSize(in layout, node.PathSize, width, height, node.AspectAt);
        }

        node.Measured = new Vector2(
            Clamp(width, layout.MinWidth, layout.MaxWidth),
            Clamp(height, layout.MinHeight, layout.MaxHeight));
        node.MeasureDirty = false;
        return node.Measured;
    }

    /// <summary>
    /// An image element's size: the natural size, scaled down (aspect kept) to its max width and height; with
    /// one side fixed, the other from the aspect ratio. Both fixed: as given. Never smaller than its content. With an
    /// auto height, once laid out at a width (<paramref name="at"/>: stretched, grown or shrunk), as tall as the
    /// aspect ratio makes that width, as a browser sizes an image with <c>width: 100%</c>.
    /// </summary>
    private static (float W, float H) ImageSize(
        in LayoutStyle layout, Vector2 natural, float width, float height, float at)
    {
        if (natural.X <= 0 || natural.Y <= 0)
        {
            return (width, height);
        }

        bool fixedW = layout.Width.Kind == SizeKind.Fixed, fixedH = layout.Height.Kind == SizeKind.Fixed;
        if (fixedW && fixedH)
        {
            return (width, height);
        }

        if (fixedW)
        {
            return (width, MathF.Max(height, width * natural.Y / natural.X));
        }

        if (!fixedH && layout.Height.Kind == SizeKind.Auto && at > 0)
        {
            float fitScale = 1;
            if (layout.MaxWidth > 0)
            {
                fitScale = MathF.Min(fitScale, layout.MaxWidth / natural.X);
            }

            if (layout.MaxHeight > 0)
            {
                fitScale = MathF.Min(fitScale, layout.MaxHeight / natural.Y);
            }

            float aspectHeight = MathF.Max(0, at - layout.Padding.Horizontal) * natural.Y / natural.X;
            return (MathF.Max(width, natural.X * fitScale), aspectHeight + layout.Padding.Vertical);
        }

        if (fixedH)
        {
            return (MathF.Max(width, height * natural.X / natural.Y), height);
        }

        float scale = 1;
        if (layout.MaxWidth > 0)
        {
            scale = MathF.Min(scale, layout.MaxWidth / natural.X);
        }

        if (layout.MaxHeight > 0)
        {
            scale = MathF.Min(scale, layout.MaxHeight / natural.Y);
        }

        return (MathF.Max(width, natural.X * scale), MathF.Max(height, natural.Y * scale));
    }

    private void Arrange(int index, RectF rect)
    {
        ref Node node = ref _nodes[index];
        if (!node.ArrangeDirty && node.HasRect && node.Rect == rect)
        {
            return;
        }

        LastArranged++;
        node.Rect = rect;
        node.HasRect = true;
        node.ArrangeDirty = false;
        SyncBounds(index);
        if (node.HasResize && (rect.Width != node.ReportedSize.X || rect.Height != node.ReportedSize.Y))
        {
            node.ReportedSize = new Vector2(rect.Width, rect.Height);
            QueueMessage(_resizes[index]);
        }

        if (node.Layout.Height.Kind == SizeKind.Auto
            && node.Layout.Width.Kind != SizeKind.Fixed
            && rect.Width != node.AspectAt
            && (_images[index] is { State: ImageState.Ready } || node.PathSize.X > 0))
        {
            // An image's height follows the width it was given: measure again at it.
            node.AspectAt = rect.Width;
            float natural = _images[index] is { State: ImageState.Ready } ready
                ? ready.Size.Y / ready.Size.X
                : node.PathSize.Y / node.PathSize.X;
            float aspectHeight = ((rect.Width - node.Layout.Padding.Horizontal) * natural)
                + node.Layout.Padding.Vertical;
            if (MathF.Abs(aspectHeight - rect.Height) > 0.25f)
            {
                MarkDirty(index);
                _layoutAgain = true;
            }
        }

        if (node.HasText && !RewrapText(index))
        {
            if (_editors[index] != null)
            {
                SyncEditor(index);
            }
            else
            {
                SyncText(index);
            }
        }

        ref LayoutStyle layout = ref node.Layout;
        bool row = layout.Direction == Axis.Row;
        var inner = new RectF(rect.X + layout.Padding.Left, rect.Y + layout.Padding.Top,
            MathF.Max(0, rect.Width - layout.Padding.Horizontal), MathF.Max(0, rect.Height - layout.Padding.Vertical));
        float innerMain = row ? inner.Width : inner.Height;
        float innerCross = row ? inner.Height : inner.Width;

        if (node.Virtual)
        {
            ArrangeRows(index, inner);
            return;
        }

        if (node.Part == ControlPart.Split && _controls[index] is SplitState split)
        {
            ArrangeSplit(index, inner, row, split);
            return;
        }

        if (layout.Grid)
        {
            ArrangeGrid(index, rect, inner);
            return;
        }

        if (layout.Wrap)
        {
            ArrangeWrapped(index, rect, inner, row);
            SyncScroll(index);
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
            for (int childIndex = node.FirstChild; childIndex >= 0; childIndex = _nodes[childIndex].NextSibling)
            {
                ref Node child = ref _nodes[childIndex];
                if (child.Layout.Absolute || child.IsSpan || child.Overlay || child.TabIndicator)
                {
                    continue;
                }

                need += child.Measured.Y + child.Layout.Margin.Vertical;
                count++;
            }

            if (count > 1)
            {
                need += layout.Gap * (count - 1);
            }

            byContent = innerMain <= need + 0.5f;
        }

        float baseTotal = 0, growTotal = 0, shrinkTotal = 0;
        int flow = 0;
        for (int childIndex = node.FirstChild; childIndex >= 0; childIndex = _nodes[childIndex].NextSibling)
        {
            ref Node child = ref _nodes[childIndex];
            if (child.Layout.Absolute || child.IsSpan)
            {
                continue;
            }

            float basis = Basis(childIndex, row, byContent);
            Edges margin = child.Layout.Margin;
            baseTotal += basis + (row ? margin.Horizontal : margin.Vertical);
            float weight = GrowWeight(ref child.Layout, row);
            growTotal += weight;
            if (Shrinks(childIndex, weight, row))
            {
                // growable children, wrapping and ellipsised text shrink, in proportion to their size
                shrinkTotal += basis;
            }

            flow++;
        }

        if (flow > 1)
        {
            baseTotal += layout.Gap * (flow - 1);
        }

        float free = innerMain - baseTotal;
        // Overflow along a scrolling axis scrolls; otherwise growable children give the space back.
        bool scrollsMain = (layout.Scroll & (row ? ScrollMode.Horizontal : ScrollMode.Vertical)) != 0;
        float shrink = !scrollsMain && free < 0 && shrinkTotal > 0
            ? ShrinkFactor(index, row, -free, shrinkTotal, byContent)
            : 0;

        // A growing child that reaches its max size keeps it, and the others share what it couldn't take, as in CSS.
        bool capping = growTotal > 0 && free > 0;
        if (capping)
        {
            free = CapGrowth(index, row, free, ref growTotal, byContent);
        }

        float lead = 0, between = layout.Gap;
        if (growTotal <= 0 && free > 0)
        {
            switch (layout.Justify)
            {
                case Justify.Center:
                    lead = free * 0.5f;
                    break;
                case Justify.End:
                    lead = free;
                    break;
                case Justify.SpaceBetween:
                    if (flow > 1)
                    {
                        between += free / (flow - 1);
                    }

                    break;
                case Justify.SpaceAround:
                    lead = free / flow * 0.5f;
                    between += free / flow;
                    break;
            }
        }

        float pos = (row ? inner.X : inner.Y) + lead;
        for (int childIndex = node.FirstChild; childIndex >= 0; childIndex = _nodes[childIndex].NextSibling)
        {
            ref Node child = ref _nodes[childIndex];
            ref LayoutStyle childLayout = ref child.Layout;
            if (child.Overlay || child.TabIndicator)
            {
                continue; // popups: ArrangeOverlays; a tab underline: below
            }

            if (child.IsSpan)
            {
                // a span shares its paragraph's bounds; its glyphs and pieces came with the paragraph's
                Arrange(childIndex, rect);
                continue;
            }

            if (childLayout.Absolute)
            {
                Arrange(childIndex, AbsoluteRect(ref child, inner));
                continue;
            }

            Edges margin = childLayout.Margin;
            pos += row ? margin.Left : margin.Top;
            float size = Basis(childIndex, row, byContent);
            bool capped = capping && child.GrowCapped;
            float grow = capped ? 0 : GrowWeight(ref childLayout, row);
            if (capped)
            {
                size = child.CappedAt;
            }
            else if (grow > 0 && free > 0)
            {
                size += free * grow / growTotal;
            }
            else if (shrink > 0 && Shrinks(childIndex, grow, row))
            {
                size -= size * shrink;
            }

            size = row
                ? Clamp(size, childLayout.MinWidth, MaxAlong(childIndex, width: true))
                : Clamp(size, childLayout.MinHeight, MaxAlong(childIndex, width: false));

            Length crossLength = row ? childLayout.Height : childLayout.Width;
            Align align = CrossAlign(childLayout, layout.AlignItems, row);
            bool stretch = crossLength.Kind == SizeKind.Fill
                || (crossLength.Kind == SizeKind.Auto && align == Align.Stretch);
            bool placesItself = childLayout.AlignSelf.HasValue || align != layout.AlignItems;
            // The child's line across is the parent's less its margins there.
            float crossStart = row ? margin.Top : margin.Left;
            float lineCross = MathF.Max(0, innerCross - (row ? margin.Vertical : margin.Horizontal));
            float measuredCross = row ? child.Measured.Y : child.Measured.X;
            float crossSize = stretch ? lineCross : measuredCross;
            // In a box that scrolls across, a child stretched by default is at least as wide as its content (a code
            // block's long line), so the box scrolls to the end of it rather than cutting it off.
            bool scrollsCross = (layout.Scroll & (row ? ScrollMode.Vertical : ScrollMode.Horizontal)) != 0;
            if (stretch && scrollsCross && crossLength.Kind == SizeKind.Auto)
            {
                crossSize = MathF.Max(crossSize, measuredCross);
            }
            // Wrapping text not stretched across a column fits the column instead of overflowing it, as does a
            // child placing itself (AlignSelf) with its size from its content.
            if (!stretch
                && (WrapsAlong(childIndex, !row)
                    || (placesItself && crossLength.Kind == SizeKind.Auto))
                && (layout.Scroll & (row ? ScrollMode.Vertical : ScrollMode.Horizontal)) == 0)
            {
                crossSize = MathF.Min(crossSize, lineCross);
            }

            crossSize = row
                ? Clamp(crossSize, childLayout.MinHeight, MaxAlong(childIndex, width: false))
                : Clamp(crossSize, childLayout.MinWidth, MaxAlong(childIndex, width: true));
            float crossOffset = crossStart + align switch
            {
                Align.Center => (lineCross - crossSize) * 0.5f,
                Align.End => lineCross - crossSize,
                _ => 0,
            };

            Arrange(childIndex, row
                ? new RectF(pos, inner.Y + crossOffset, size, crossSize)
                : new RectF(inner.X + crossOffset, pos, crossSize, size));
            pos += size + (row ? margin.Right : margin.Bottom) + between;
        }

        int tab = _nodes[index].Roving is Roving.Tabs or Roving.Segments ? PlaceTabIndicator(index, inner) : -1;
        SyncScroll(index);
        if (_nodes[index].Part is ControlPart.TableRow or ControlPart.ColumnTitles)
        {
            PinTableRow(index);
        }

        if (tab >= 0)
        {
            RevealInScroller(tab);
        }
    }

    // Where a child's size along the main axis starts before growing: its measured size, or a fixed size it grows
    // from (CSS's flex-basis), which its min doesn't raise until the space is shared (Width(0).Grow() shares by
    // weight).
    private float Basis(int childIndex, bool row, bool byContent = false)
    {
        ref Node child = ref _nodes[childIndex];
        Length main = row ? child.Layout.Width : child.Layout.Height;
        if (child.Layout.GrowFromZero && child.Layout.Grow > 0 && !byContent)
        {
            return 0;
        }

        if (main.Kind == SizeKind.Fixed && child.Layout.Grow > 0)
        {
            return main.Value;
        }

        float measured = row ? child.Measured.X : child.Measured.Y;
        float max = MaxAlong(childIndex, width: row);
        return max > 0 ? MathF.Min(measured, max) : measured;
    }

    // A child's max width or height: its own, or a share of its parent's content box (maxHeightOfParent: 0.55f, CSS's
    // max-height: 55%), whichever is less, 0 for none. The parent's box is known only once it's placed, so a share
    // holds where the parent arranges the child, not in what the child measures.
    private float MaxAlong(int childIndex, bool width)
    {
        ref Node child = ref _nodes[childIndex];
        float max = width ? child.Layout.MaxWidth : child.Layout.MaxHeight;
        float share = width ? child.Layout.MaxWidthOfParent : child.Layout.MaxHeightOfParent;
        if (share <= 0 || child.Parent < 0)
        {
            return max;
        }

        ref Node parent = ref _nodes[child.Parent];
        float inner = width
            ? parent.Rect.Width - parent.Layout.Padding.Horizontal
            : parent.Rect.Height - parent.Layout.Padding.Vertical;
        float ofParent = MathF.Max(0, inner) * share;
        return max > 0 ? MathF.Min(max, ofParent) : MathF.Max(ofParent, 0.01f);
    }

    // Marks the growing children whose share would take them past their max size, which then take only that, and
    // returns the space left for the rest, with growTotal less the capped ones' weight. Each capped child gives more to
    // the rest, so it repeats until no share passes a max (at most once per child).
    private float CapGrowth(int node, bool row, float free, ref float growTotal, bool byContent)
    {
        for (int childIndex = _nodes[node].FirstChild; childIndex >= 0; childIndex = _nodes[childIndex].NextSibling)
        {
            _nodes[childIndex].GrowCapped = false;
        }

        bool capped = true;
        while (capped && growTotal > 0)
        {
            capped = false;
            for (int childIndex = _nodes[node].FirstChild; childIndex >= 0; childIndex = _nodes[childIndex].NextSibling)
            {
                ref Node child = ref _nodes[childIndex];
                if (child.GrowCapped || child.Layout.Absolute || child.IsSpan || child.Overlay || child.TabIndicator)
                {
                    continue;
                }

                float grow = GrowWeight(ref child.Layout, row);
                float max = MaxAlong(childIndex, width: row);
                float min = row ? child.Layout.MinWidth : child.Layout.MinHeight;
                if (grow <= 0)
                {
                    continue;
                }

                float basis = Basis(childIndex, row, byContent), share = basis + (free * grow / growTotal);
                if (max > 0 && share > max + 0.01f)
                {
                    child.CappedAt = max;
                }
                else if (min > 0 && share < min - 0.01f)
                {
                    child.CappedAt = min;
                }
                else
                {
                    continue;
                }

                child.GrowCapped = true;
                free -= child.CappedAt - basis;
                growTotal -= grow;
                capped = true;
            }
        }

        return MathF.Max(0, free);
    }

    // A tab list's underline goes under its selected tab (zero width with none), a segmented control's pill behind its
    // selected segment; Animate() slides it there.
    // Returns the selected tab when it changed, to bring it into view.
    private int PlaceTabIndicator(int node, RectF inner)
    {
        int indicator = -1, selected = -1;
        for (int child = _nodes[node].FirstChild; child >= 0; child = _nodes[child].NextSibling)
        {
            if (_nodes[child].TabIndicator)
            {
                indicator = child;
            }
            else if (_nodes[child].Checked && selected < 0)
            {
                selected = child;
            }
        }

        if (indicator < 0)
        {
            return -1;
        }

        ref Node line = ref _nodes[indicator];
        float height = line.Measured.Y;
        // With no tab selected the line stays where it was, collapsed to nothing.
        float lineX = line.HasRect ? line.Rect.X : inner.X;
        RectF rect;
        if (_nodes[node].Roving == Roving.Segments || _nodes[node].Droplet)
        {
            rect = selected >= 0
                ? _nodes[selected].Rect
                : new RectF(lineX, inner.Y, 0, inner.Height);
        }
        else
        {
            rect = selected >= 0
                ? new RectF(_nodes[selected].Rect.X, inner.Bottom - height, _nodes[selected].Rect.Width, height)
                : new RectF(lineX, inner.Bottom - height, 0, height);
        }

        int changed = selected >= 0 && line.OptionIndex != selected + 1 ? selected : -1;
        line.OptionIndex = selected + 1; // remembered: the tab it was last placed under
        Arrange(indicator, rect);
        return changed;
    }

    // Grids ---------------------------------------------------------------------------------------

    // A child laid out in its grid's cells (not taken out of flow, a popup or a text run).
    private bool InGrid(int child) => !_nodes[child].Layout.Absolute && !_nodes[child].Overlay && !_nodes[child].IsSpan;

    private static int SpanOf(short span) => span < 1 ? 1 : span;

    private Track TrackAt(int index, bool columns, int track)
    {
        ref Node node = ref _nodes[index];
        if (columns)
        {
            return track < node.GridColumns ? _gridTracks[index]![track] : Track.Auto;
        }

        return track < node.GridRows ? _gridTracks[index]![node.GridColumns + track] : Track.Auto;
    }

    /// <summary>
    /// Puts each child of a grid in its cells: those with a <c>Cell</c> first, then the rest in the next free cells
    /// that fit them, row by row, never going back (CSS's sparse auto-placement). Adds the columns a cell reaches past
    /// the last track and the rows the children need.
    /// </summary>
    private void PlaceGrid(int index)
    {
        ref Node node = ref _nodes[index];
        int cols = Math.Max(1, node.GridColumns), rows = node.GridRows;
        for (int childIndex = node.FirstChild; childIndex >= 0; childIndex = _nodes[childIndex].NextSibling)
        {
            ref LayoutStyle childLayout = ref _nodes[childIndex].Layout;
            if (InGrid(childIndex) && childLayout.Column > 0)
            {
                cols = Math.Max(cols, childLayout.Column - 1 + SpanOf(childLayout.ColumnSpan));
            }
        }

        int occupiedRows = 0;
        for (int childIndex = node.FirstChild; childIndex >= 0; childIndex = _nodes[childIndex].NextSibling)
        {
            ref Node child = ref _nodes[childIndex];
            if (!InGrid(childIndex) || (child.Layout.Column == 0 && child.Layout.Row == 0))
            {
                continue;
            }

            int firstRow = Math.Max(0, child.Layout.Row - 1), firstColumn = Math.Max(0, child.Layout.Column - 1);
            int rowSpan = SpanOf(child.Layout.RowSpan), columnSpan = SpanOf(child.Layout.ColumnSpan);
            Occupy(firstRow, firstColumn, rowSpan, columnSpan, cols, ref occupiedRows);
            child.CellRow = firstRow;
            child.CellColumn = firstColumn;
            rows = Math.Max(rows, firstRow + rowSpan);
        }

        int freeRow = 0, freeColumn = 0;
        for (int childIndex = node.FirstChild; childIndex >= 0; childIndex = _nodes[childIndex].NextSibling)
        {
            ref Node child = ref _nodes[childIndex];
            if (!InGrid(childIndex) || child.Layout.Column != 0 || child.Layout.Row != 0)
            {
                continue;
            }

            int rowSpan = SpanOf(child.Layout.RowSpan), columnSpan = Math.Min(cols, SpanOf(child.Layout.ColumnSpan));
            while (true)
            {
                if (freeColumn + columnSpan > cols)
                {
                    freeColumn = 0;
                    freeRow++;
                    continue;
                }

                if (Free(freeRow, freeColumn, rowSpan, columnSpan, cols, ref occupiedRows))
                {
                    break;
                }

                freeColumn++;
            }

            Occupy(freeRow, freeColumn, rowSpan, columnSpan, cols, ref occupiedRows);
            child.CellRow = freeRow;
            child.CellColumn = freeColumn;
            rows = Math.Max(rows, freeRow + rowSpan);
            freeColumn += columnSpan;
        }

        node.GridColumnsN = cols;
        node.GridRowsN = rows;
    }

    private bool Free(int firstRow, int firstColumn, int rowSpan, int columnSpan, int cols, ref int occupiedRows)
    {
        EnsureOccupied(firstRow + rowSpan, cols, ref occupiedRows);
        for (int row = firstRow; row < firstRow + rowSpan; row++)
        {
            for (int column = firstColumn; column < firstColumn + columnSpan; column++)
            {
                if (_occupied[(row * cols) + column])
                {
                    return false;
                }
            }
        }

        return true;
    }

    private void Occupy(int firstRow, int firstColumn, int rowSpan, int columnSpan, int cols, ref int occupiedRows)
    {
        EnsureOccupied(firstRow + rowSpan, cols, ref occupiedRows);
        for (int row = firstRow; row < firstRow + rowSpan; row++)
        {
            for (int column = firstColumn; column < Math.Min(cols, firstColumn + columnSpan); column++)
            {
                _occupied[(row * cols) + column] = true;
            }
        }
    }

    // Grows the placement grid to cover rows, clearing the rows it adds (it is reused from grid to grid).
    private void EnsureOccupied(int rows, int cols, ref int occupiedRows)
    {
        if (rows <= occupiedRows)
        {
            return;
        }

        if (rows * cols > _occupied.Length)
        {
            Array.Resize(ref _occupied, Math.Max(_occupied.Length * 2, rows * cols));
        }

        Array.Clear(_occupied, occupiedRows * cols, (rows - occupiedRows) * cols);
        occupiedRows = rows;
    }

    private float[] GridSizes(int index)
    {
        ref Node node = ref _nodes[index];
        int need = (2 * (node.GridColumnsN + node.GridRowsN)) + 2;
        float[]? sizes = _gridSizes[index];
        if (sizes == null || sizes.Length < need)
        {
            _gridSizes[index] = sizes = new float[Math.Max(16, need)];
        }

        return sizes;
    }

    /// <summary>
    /// A grid's tracks along one axis at their content size: fixed tracks as given; auto tracks fit the children
    /// in them (a spanning child's excess shared between the auto tracks it spans); fractional tracks at the
    /// smallest size per fraction that fits their children, spanning ones included. Stores the base sizes and
    /// returns their total with the gaps.
    /// </summary>
    private float SizeGridTracks(int index, bool columns)
    {
        ref Node node = ref _nodes[index];
        float[] sizes = GridSizes(index);
        int count = columns ? node.GridColumnsN : node.GridRowsN;
        int firstTrack = columns ? 0 : node.GridColumnsN;
        float gap = columns ? node.Layout.Gap : node.Layout.RowGap;
        Span<float> size = sizes.AsSpan(firstTrack, count);
        for (int track = 0; track < count; track++)
        {
            Track sizing = TrackAt(index, columns, track);
            size[track] = sizing.Kind == TrackKind.Px ? sizing.Value : 0;
        }

        float unit = 0;
        // Children in one track.
        for (int childIndex = node.FirstChild; childIndex >= 0; childIndex = _nodes[childIndex].NextSibling)
        {
            if (!InGrid(childIndex))
            {
                continue;
            }

            ref Node child = ref _nodes[childIndex];
            int start = columns ? child.CellColumn : child.CellRow;
            int span = Math.Min(count - start, SpanOf(columns ? child.Layout.ColumnSpan : child.Layout.RowSpan));
            if (span != 1)
            {
                continue;
            }

            float item = columns ? child.Measured.X : child.Measured.Y;
            Track sizing = TrackAt(index, columns, start);
            if (sizing.Kind == TrackKind.Auto)
            {
                size[start] = MathF.Max(size[start], item);
            }
            else if (sizing.Kind == TrackKind.Fr && sizing.Value > 0)
            {
                unit = MathF.Max(unit, item / sizing.Value);
            }
        }
        // Spanning children: over auto tracks only, the excess is shared between them; over fractional tracks, it
        // raises the size per fraction.
        for (int pass = 0; pass < 2; pass++)
        {
            for (int childIndex = node.FirstChild; childIndex >= 0; childIndex = _nodes[childIndex].NextSibling)
            {
                if (!InGrid(childIndex))
                {
                    continue;
                }

                ref Node child = ref _nodes[childIndex];
                int start = columns ? child.CellColumn : child.CellRow;
                int span = Math.Min(count - start, SpanOf(columns ? child.Layout.ColumnSpan : child.Layout.RowSpan));
                if (span < 2)
                {
                    continue;
                }

                float item = columns ? child.Measured.X : child.Measured.Y;
                float fixedPart = gap * (span - 1), fractions = 0;
                int autos = 0;
                for (int track = start; track < start + span; track++)
                {
                    Track sizing = TrackAt(index, columns, track);
                    if (sizing.Kind == TrackKind.Fr)
                    {
                        fractions += sizing.Value;
                    }
                    else
                    {
                        fixedPart += size[track];
                    }

                    if (sizing.Kind == TrackKind.Auto)
                    {
                        autos++;
                    }
                }

                if (pass == 0 && fractions == 0 && autos > 0 && item > fixedPart)
                {
                    float each = (item - fixedPart) / autos;
                    for (int track = start; track < start + span; track++)
                    {
                        if (TrackAt(index, columns, track).Kind == TrackKind.Auto)
                        {
                            size[track] += each;
                        }
                    }
                }
                else if (pass == 1 && fractions > 0)
                {
                    unit = MathF.Max(unit, (item - fixedPart) / fractions);
                }
            }
        }

        float total = count > 1 ? gap * (count - 1) : 0;
        for (int track = 0; track < count; track++)
        {
            Track sizing = TrackAt(index, columns, track);
            if (sizing.Kind == TrackKind.Fr)
            {
                size[track] = unit * sizing.Value;
            }

            total += size[track];
        }

        return total;
    }

    /// <summary>
    /// Where a grid's tracks start along one axis in <paramref name="available"/> space: fixed and auto tracks at their
    /// base size, fractional tracks sharing what is left by their fraction (none if nothing is: they can end smaller
    /// than their children); with no fractional tracks, the auto tracks share it equally. Along a scrolling axis
    /// every track keeps its content size.
    /// </summary>
    private void PlaceGridTracks(int index, bool columns, float origin, float available, bool scrolls)
    {
        ref Node node = ref _nodes[index];
        float[] sizes = _gridSizes[index]!;
        int cols = node.GridColumnsN, rows = node.GridRowsN;
        int count = columns ? cols : rows;
        int firstTrack = columns ? 0 : cols;
        int at = cols + rows + (columns ? 0 : cols + 1);
        float gap = columns ? node.Layout.Gap : node.Layout.RowGap;
        float rest = available - (count > 1 ? gap * (count - 1) : 0), fractionTotal = 0;
        for (int track = 0; track < count; track++)
        {
            Track sizing = TrackAt(index, columns, track);
            if (sizing.Kind == TrackKind.Fr)
            {
                fractionTotal += sizing.Value;
            }
            else
            {
                rest -= sizes[firstTrack + track];
            }
        }

        float unit = fractionTotal > 0 ? MathF.Max(0, rest) / fractionTotal : 0;
        // With no fractional tracks, auto tracks share what is left (as CSS stretches them).
        int autos = 0;
        if (fractionTotal == 0 && rest > 0 && !scrolls)
        {
            for (int track = 0; track < count; track++)
            {
                if (TrackAt(index, columns, track).Kind == TrackKind.Auto)
                {
                    autos++;
                }
            }
        }

        float extra = autos > 0 ? rest / autos : 0;
        float pos = origin;
        for (int track = 0; track < count; track++)
        {
            sizes[at + track] = pos;
            Track sizing = TrackAt(index, columns, track);
            pos += sizing.Kind switch
            {
                TrackKind.Fr when !scrolls => unit * sizing.Value,
                TrackKind.Auto => sizes[firstTrack + track] + extra,
                _ => sizes[firstTrack + track],
            } + gap;
        }

        sizes[at + count] = pos;
    }

    private void ArrangeGrid(int index, RectF rect, RectF inner)
    {
        ref Node node = ref _nodes[index];
        ref LayoutStyle layout = ref node.Layout;
        int cols = node.GridColumnsN, rows = node.GridRowsN;
        PlaceGridTracks(index, columns: true, inner.X, inner.Width, (layout.Scroll & ScrollMode.Horizontal) != 0);
        PlaceGridTracks(index, columns: false, inner.Y, inner.Height, (layout.Scroll & ScrollMode.Vertical) != 0);
        float[] at = _gridSizes[index]!;
        int x0 = cols + rows, y0 = x0 + cols + 1;
        for (int childIndex = node.FirstChild; childIndex >= 0; childIndex = _nodes[childIndex].NextSibling)
        {
            ref Node child = ref _nodes[childIndex];
            ref LayoutStyle childLayout = ref child.Layout;
            if (child.Overlay)
            {
                continue; // placed against its anchor by ArrangeOverlays
            }

            if (child.IsSpan)
            {
                Arrange(childIndex, rect);
                continue;
            }

            if (childLayout.Absolute)
            {
                Arrange(childIndex, AbsoluteRect(ref child, inner));
                continue;
            }

            // The cell's columns and rows end where the next track after its span starts, less the gap.
            int columnEnd = Math.Min(cols, child.CellColumn + SpanOf(childLayout.ColumnSpan));
            int rowEnd = Math.Min(rows, child.CellRow + SpanOf(childLayout.RowSpan));
            float cellX = at[x0 + child.CellColumn];
            float cellWidth = MathF.Max(0, at[x0 + columnEnd] - layout.Gap - cellX);
            float cellY = at[y0 + child.CellRow];
            float cellHeight = MathF.Max(0, at[y0 + rowEnd] - layout.RowGap - cellY);
            bool wraps = WrapsAlong(childIndex, true);
            (float x, float width) = CellAxis(
                childLayout.Width,
                child.Measured.X,
                cellX,
                cellWidth,
                layout.AlignItems,
                wraps,
                childLayout.MinWidth,
                childLayout.MaxWidth);
            (float y, float height) = CellAxis(
                childLayout.Height,
                child.Measured.Y,
                cellY,
                cellHeight,
                layout.AlignItems,
                wraps: false,
                childLayout.MinHeight,
                childLayout.MaxHeight);
            Arrange(childIndex, new RectF(x, y, width, height));
        }

        SyncScroll(index);
    }

    // A child's place across its parent: its own, else the parent's, but a child keeping its natural width (a
    // button) isn't stretched across a column by the parent's: it sits at the start.
    private static Align CrossAlign(in LayoutStyle child, Align parentAlign, bool row)
    {
        if (child.AlignSelf is { } own)
        {
            return own;
        }

        if (parentAlign == Align.Stretch && child.NaturalWidth && !row)
        {
            return Align.Start;
        }

        return parentAlign;
    }

    // A grid child's place along one axis of its cell: stretched (auto size, Stretch) or filling it, else at its
    // own size aligned by the grid's AlignItems (wrapping text no wider than the cell).
    private static (float Pos, float Size) CellAxis(
        Length length, float measured, float start, float cell, Align align, bool wraps, float min, float max)
    {
        bool stretch = length.Kind == SizeKind.Fill || (length.Kind == SizeKind.Auto && align == Align.Stretch);
        float size;
        if (stretch)
        {
            size = cell;
        }
        else if (wraps)
        {
            size = MathF.Min(measured, cell);
        }
        else
        {
            size = measured;
        }

        size = Clamp(size, min, max);
        float pos = align switch
        {
            Align.Center => start + ((cell - size) * 0.5f),
            Align.End => start + cell - size,
            _ => start,
        };
        return (pos, size);
    }

    // Splitters ------------------------------------------------------------------------------------

    /// <summary>
    /// The first pane at the split's position (kept between the minimums), the divider, then the second pane.
    /// </summary>
    private void ArrangeSplit(int node, RectF inner, bool row, SplitState state)
    {
        int first = -1, divider = -1, second = -1;
        for (int childIndex = _nodes[node].FirstChild; childIndex >= 0; childIndex = _nodes[childIndex].NextSibling)
        {
            ref Node child = ref _nodes[childIndex];
            if (child.Overlay)
            {
                continue;
            }

            if (child.Layout.Absolute)
            {
                Arrange(childIndex, AbsoluteRect(ref child, inner));
                continue;
            }

            if (child.Part == ControlPart.Divider)
            {
                divider = childIndex;
            }
            else if (first < 0)
            {
                first = childIndex;
            }
            else if (second < 0)
            {
                second = childIndex;
            }
            else
            {
                Arrange(childIndex, new RectF(inner.X, inner.Y, 0, 0)); // a third pane has no room
            }
        }

        float avail = row ? inner.Width : inner.Height;
        float size = divider >= 0 ? Ui<TMsg>.DividerSize : 0;
        float pos = state.Place(avail - size);
        if (second < 0 && divider < 0)
        {
            pos = avail;
            state.Shown = pos;
        }

        float rest = MathF.Max(0, avail - pos - size);
        if (row)
        {
            if (first >= 0)
            {
                Arrange(first, new RectF(inner.X, inner.Y, pos, inner.Height));
            }

            if (divider >= 0)
            {
                Arrange(divider, new RectF(inner.X + pos, inner.Y, size, inner.Height));
            }

            if (second >= 0)
            {
                Arrange(second, new RectF(inner.X + pos + size, inner.Y, rest, inner.Height));
            }
        }
        else
        {
            if (first >= 0)
            {
                Arrange(first, new RectF(inner.X, inner.Y, inner.Width, pos));
            }

            if (divider >= 0)
            {
                Arrange(divider, new RectF(inner.X, inner.Y + pos, inner.Width, size));
            }

            if (second >= 0)
            {
                Arrange(second, new RectF(inner.X, inner.Y + pos + size, inner.Width, rest));
            }
        }
    }

    // Virtualised lists ---------------------------------------------------------------------------

    /// <summary>Rows of a virtual list sit at their index's slot; each is one row tall and fills the width.</summary>
    private void ArrangeRows(int list, RectF inner)
    {
        if (_nodes[list].VRows != null)
        {
            Rebase(list);
        }

        ref Node node = ref _nodes[list];
        float stride = node.VRowHeight + node.Layout.Gap;
        int index = node.VFirst;
        for (int childIndex = node.FirstChild; childIndex >= 0; childIndex = _nodes[childIndex].NextSibling)
        {
            ref Node child = ref _nodes[childIndex];
            ref LayoutStyle childLayout = ref child.Layout;
            if (child.Overlay)
            {
                continue; // placed against its anchor by ArrangeOverlays
            }

            if (childLayout.Absolute)
            {
                Arrange(childIndex, AbsoluteRect(ref child, inner));
                continue;
            }

            Align align = CrossAlign(childLayout, node.Layout.AlignItems, row: false);
            bool stretch = childLayout.Width.Kind == SizeKind.Fill
                || (childLayout.Width.Kind == SizeKind.Auto && align == Align.Stretch);
            float width = Clamp(stretch ? inner.Width : child.Measured.X, childLayout.MinWidth, childLayout.MaxWidth);
            // A row narrower than the list sits where the list's ItemsCenter or ItemsEnd, or its own SelfCenter, puts
            // it, as a column's child does.
            float x = align switch
            {
                Align.Center => inner.X + ((inner.Width - width) / 2),
                Align.End => inner.X + inner.Width - width,
                _ => inner.X,
            };
            // A row of its own height is as tall as it measures; the rows after it follow from there.
            node.VRows?.Measure(index, child.Measured.Y);
            Arrange(childIndex, new RectF(x, inner.Y + RowTop(ref node, index), width, RowSlot(ref node, index)));
            index++;
        }

        SyncScrollExtent(list);
        if (node.VRows != null)
        {
            HoldPlace(list);
        }
    }

    /// <summary>
    /// After a list of measured rows is laid out: the first time, it starts at its end if it sticks to it; after that,
    /// the row that was at the top of the view goes back there, so rows inserted or resized above it don't move what
    /// is being read. At the end of a list that sticks to it, the compositor follows the end instead.
    /// </summary>
    private void HoldPlace(int index)
    {
        ref Node node = ref _nodes[index];
        ListRows rows = node.VRows!;
        float max = MathF.Max(0, node.SentExtent.Y - node.Rect.Height);
        if (rows.WantRow >= 0)
        {
            // ShowAtTop: the row asked for at the top, as far into it as asked, or as near as the end allows.
            int asked = Math.Min(rows.WantRow, Math.Max(0, rows.Count - 1));
            rows.Fresh = false;
            node.VRowsSwapped = false;
            rows.AnchorRow = rows.Count == 0 ? -1 : asked;
            rows.AnchorWithin = rows.WantWithin;
            rows.WantRow = -1;
            Jump(index, MathF.Min(max, node.Layout.Padding.Top + RowTop(ref node, asked) + rows.AnchorWithin));
            Edges(index);
            return;
        }

        if (rows.Fresh)
        {
            // Shown for the first time: at its end if it sticks to it, else at its start, wherever the list's last rows
            // were.
            rows.Fresh = false;
            node.VRowsSwapped = false;
            Jump(index, node.Layout.StickToEnd ? max : 0);
            Anchor(index);
            return;
        }

        if (node.VRowsSwapped)
        {
            // Back to rows read before: at the end if they were left there, else with the same row at the top.
            node.VRowsSwapped = false;
            int anchor = rows.AnchorRow;
            Jump(index, node.Layout.StickToEnd && rows.AtEnd || (uint)anchor >= (uint)rows.Count ? max
                : MathF.Min(max, node.Layout.Padding.Top + RowTop(ref node, anchor) + rows.AnchorWithin));
            Edges(index);
            return;
        }

        if (node.Layout.StickToEnd && rows.AtEnd)
        {
            return;
        }

        int anchorRow = rows.AnchorRow;
        if (anchorRow < 0 || anchorRow >= rows.Count)
        {
            return;
        }

        float want = node.Layout.Padding.Top + RowTop(ref node, anchorRow) + rows.AnchorWithin;
        float delta = MathF.Min(want, max) - node.ScrollY;
        if (MathF.Abs(delta) < 0.01f)
        {
            return;
        }

        Send(CompositorCommand.ScrollShift(index + 1, 0, delta, _now));
        node.ScrollY += delta;
        Shifted(index);
        // The anchor stays as it was (the offset may be clamped short of it); the edges move with the offset.
        Edges(index);
    }

    // Puts the list at y at once.
    private void Jump(int index, float y)
    {
        ref Node node = ref _nodes[index];
        if (MathF.Abs(node.ScrollY - y) < 0.01f)
        {
            return;
        }

        Send(CompositorCommand.ScrollTo(index + 1, float.NaN, y, ScrollToMode.Snap, _now));
        node.ScrollY = y;
        Shifted(index);
    }

    // The offset was just moved here: snapshots taken before the render thread applies it would put it back.
    private void Shifted(int node) => _nodes[node].ShiftedUntil = (Snapshot?.Frame ?? 0) + 2;

    // The row at the top of the view at the list's offset, and the edges it is near; the edges message when they
    // change.
    private void Anchor(int index)
    {
        ref Node node = ref _nodes[index];
        ListRows rows = node.VRows!;
        double y = Math.Max(0, node.VOrigin + node.ScrollY - node.Layout.Padding.Top);
        int anchor = rows.RowAt(y, node.Layout.Gap), was = rows.AnchorRow;
        rows.AnchorRow = rows.Count == 0 ? -1 : anchor;
        rows.AnchorWithin = (float)(y - DocumentTop(ref node, anchor));
        if (node.HasMoved && rows.AnchorRow != was)
        {
            QueueMessage(_moves[index]);
        }

        Edges(index);
    }

    // Whether the list is at its end and near its start at its offset; the edges message when either changes.
    private void Edges(int index)
    {
        ref Node node = ref _nodes[index];
        ListRows rows = node.VRows!;
        float view = node.Rect.Height;
        // In the whole document: a list laid out from an origin is at its band's end long before the document's.
        double extent = node.SentDocExtent > 0 ? node.SentDocExtent : node.SentExtent.Y;
        double offset = node.VOrigin + node.ScrollY, max = Math.Max(0, extent - view);
        // A third of a screen of slack: a list following its end is a little short of it while it springs there.
        bool atEnd = offset >= max - MathF.Max(2, view / 3), nearStart = offset <= view;
        if (atEnd == rows.AtEnd && nearStart == rows.NearStart)
        {
            return;
        }

        rows.AtEnd = atEnd;
        rows.NearStart = nearStart;
        QueueMessage(_changes[index]);
    }

    // Rows with headers (VirtualHeaders) ----------------------------------------------------------

    // Copies the description's header rows when they differ from the node's; true when they did.
    private static bool TakeHeaders(ref Node node, in ElementDesc<TMsg> desc)
    {
        int count = desc.HeaderRows is null ? 0 : desc.HeaderCount;
        float height = count > 0 ? desc.HeaderHeight : 0;
        if (count == node.VHeaderCount && height == node.VHeaderHeight
            && (count == 0 || desc.HeaderRows.AsSpan(0, count).SequenceEqual(node.VHeaders.AsSpan(0, count))))
        {
            return false;
        }

        if (count > 0)
        {
            if (node.VHeaders is null || node.VHeaders.Length < count)
            {
                node.VHeaders = new int[Math.Max(count, 2 * (node.VHeaders?.Length ?? 0))];
            }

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
            if (rows[mid] < row)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }

        return lo;
    }

    private static bool HasHeader(ref Node node, int row)
    {
        if (node.VHeaderCount == 0)
        {
            return false;
        }

        int headers = HeadersBefore(ref node, row);
        return headers < node.VHeaderCount && node.VHeaders![headers] == row;
    }

    /// <summary>Row's top, from the list's padding edge.</summary>
    private static float RowTop(ref Node node, int row)
    {
        if (node.VRows is { } rows)
        {
            return (float)(DocumentTop(ref node, row) - node.VOrigin);
        }

        float top = row * (node.VRowHeight + node.Layout.Gap);
        return node.VHeaderCount == 0 ? top : top + (node.VHeaderHeight * HeadersBefore(ref node, row));
    }

    /// <summary>
    /// How tall a part of a list of measured rows is laid out at a time, from <see cref="Node.VOrigin"/>: 2,097,152 px,
    /// where a float still counts a quarter of a pixel. A list no taller is laid out from 0, as any other.
    /// </summary>
    internal const double BandLength = 1 << 21;

    // Row's top in the whole document of a list of measured rows, from its padding edge, gaps counted.
    private static double DocumentTop(ref Node node, int row) =>
        node.VRows!.TopOf(row) + ((double)Math.Clamp(row, 0, node.VRows.Count) * node.Layout.Gap);

    // The document's height: every row and the gaps between them, and the padding.
    private static double DocumentHeight(ref Node node)
    {
        int count = Math.Min(node.VRows!.Count, node.VCount);
        double rows = DocumentTop(ref node, count) - (count > 0 ? node.Layout.Gap : 0);
        return rows + node.Layout.Padding.Vertical;
    }

    /// <summary>
    /// Before a list of measured rows is laid out: where the view will be is kept in the middle half of the band laid
    /// out, moving the band's origin when it isn't, and the offset with it so nothing in view moves.
    /// </summary>
    private void Rebase(int index)
    {
        ref Node node = ref _nodes[index];
        ListRows rows = node.VRows!;
        int count = Math.Min(rows.Count, node.VCount);
        double document = DocumentTop(ref node, count);
        double origin = node.VOrigin;
        if (document <= BandLength)
        {
            origin = 0;
        }
        else
        {
            double target = ViewTarget(ref node, count, document);
            const double Step = 64; // whole pixels at any scale, so the shift is exact
            double last = Math.Ceiling((document - BandLength) / Step) * Step;
            bool inside = target >= origin + (BandLength / 4) && target <= origin + (3 * BandLength / 4);
            if (!inside || origin > last)
            {
                origin = Math.Clamp(Math.Floor((target - (BandLength / 2)) / Step) * Step, 0, last);
            }
        }

        double shift = node.VOrigin - origin;
        if (shift == 0)
        {
            return;
        }

        node.VOrigin = origin;
        if (node.HasSentExtent)
        {
            Send(CompositorCommand.ScrollShift(index + 1, 0, (float)shift, _now));
            node.ScrollY += (float)shift;
            Shifted(index);
        }
    }

    // Where in the document the top of the view will be after this layout, as HoldPlace will put it.
    private static double ViewTarget(ref Node node, int count, double document)
    {
        ListRows rows = node.VRows!;
        if (rows.WantRow >= 0)
        {
            return DocumentTop(ref node, Math.Min(rows.WantRow, Math.Max(0, count - 1))) + rows.WantWithin;
        }

        bool atEnd = node.Layout.StickToEnd && (rows.Fresh || rows.AtEnd);
        if (atEnd || (node.VRowsSwapped && (uint)rows.AnchorRow >= (uint)count))
        {
            return document;
        }

        if (rows.Fresh)
        {
            return 0;
        }

        if (node.VRowsSwapped || (uint)rows.AnchorRow < (uint)count)
        {
            return (uint)rows.AnchorRow < (uint)count ? DocumentTop(ref node, rows.AnchorRow) + rows.AnchorWithin : 0;
        }

        return node.VOrigin + node.ScrollY - node.Layout.Padding.Top;
    }

    /// <summary>Row's height: one row, and its header's room when it has one.</summary>
    private static float RowSlot(ref Node node, int row)
    {
        if (node.VRows is { } rows)
        {
            return rows.HeightOf(row);
        }

        return HasHeader(ref node, row) ? node.VRowHeight + node.VHeaderHeight : node.VRowHeight;
    }

    // The first count rows' height with their gaps (each row's gap after it).
    private static float RowsHeight(ref Node node, int count, float stride)
    {
        if (node.VRows != null)
        {
            // What is laid out: up to the band's end, where the document is longer than the band.
            return (float)(Math.Min(DocumentTop(ref node, count), node.VOrigin + BandLength) - node.VOrigin);
        }

        float headers = node.VHeaderCount == 0 ? 0 : node.VHeaderHeight * HeadersBefore(ref node, count);
        return (count * stride) + headers;
    }

    // The last row whose top is at or above y.
    private static int RowAt(ref Node node, float y, float stride)
    {
        int lo = 0, hi = Math.Max(0, node.VCount - 1);
        while (lo < hi)
        {
            int mid = (lo + hi + 1) >>> 1;
            if ((mid * stride) + (node.VHeaderHeight * HeadersBefore(ref node, mid)) <= y)
            {
                lo = mid;
            }
            else
            {
                hi = mid - 1;
            }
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
    // A table whose rows on screen, as laid out now, come near its last asks the app for more (TableState.MoreToLoad).
    private void AskForMoreRows()
    {
        foreach (KeyValuePair<long, int> entry in _virtualByPath)
        {
            int index = entry.Value;
            ref Node node = ref _nodes[index];
            if (node.Part != ControlPart.TableBody || !node.HasRect || _controls[index] is not TableState table)
            {
                continue;
            }

            // As much of the body as the panes round it show: none, for a table as tall as its rows scrolled out of
            // a page's sight, which asks for nothing until the page shows it.
            float shownBottom = ShownBottom(index);
            float top = node.Rect.Y + node.Layout.Padding.Top;
            if (shownBottom <= node.Rect.Y)
            {
                continue;
            }

            float stride = node.VRowHeight + node.Layout.Gap;
            float inside = MathF.Min(node.Rect.Height - node.Layout.Padding.Vertical, shownBottom - top);
            float viewport = MathF.Max(stride, inside);
            float offset = MathF.Max(0, node.ScrollY - node.Layout.Padding.Top);
            int lastShown = (int)MathF.Ceiling((offset + viewport) / stride);
            if (table.AsksForMore(lastShown))
            {
                QueueMessage(_clicks[index]);
            }
        }
    }

    // The bottom of what the panes and clips above the element leave of it on screen, in its own layout's terms, or
    // its top if they leave nothing, above and below or to either side: each scroller above moves it by its offset,
    // each clip cuts it, and each element moved, scaled or turned (Translate) moves it as it's drawn.
    private float ShownBottom(int index)
    {
        ref Node node = ref _nodes[index];

        // What's shown, carried up to the window: through each pane's scroll, clip and move (Translate, Scale,
        // Rotate), and the way from the table to where it's drawn with it, to bring what's shown back.
        RectF shown = node.Rect;
        Matrix3x2 toWindow = Matrix3x2.Identity;
        for (int at = index; at >= 0; at = _nodes[at].Parent)
        {
            ref Node above = ref _nodes[at];
            if (at != index)
            {
                if (above.Layout.Scroll != ScrollMode.None)
                {
                    Vector2 scrolled = ScrollOffset(at);
                    shown = new RectF(shown.X - scrolled.X, shown.Y - scrolled.Y, shown.Width, shown.Height);
                    toWindow *= Matrix3x2.CreateTranslation(-scrolled);
                }

                bool clips = above.Layout.Clip || above.Layout.Scroll != ScrollMode.None || above.Parent < 0;
                if (clips && above.HasRect)
                {
                    shown = shown.Intersect(above.Rect);
                }
            }

            if (!above.SentTransform.IsIdentity)
            {
                Matrix3x2 moved = TransformMatrix(above.SentTransform, above.Rect);
                shown = PresentationSnapshot.TransformBounds(moved, shown);
                toWindow *= moved;
            }
        }

        if (shown.Width <= 0 || shown.Height <= 0 || !Matrix3x2.Invert(toWindow, out Matrix3x2 fromWindow))
        {
            return node.Rect.Y;
        }

        return PresentationSnapshot.TransformBounds(fromWindow, shown).Bottom;
    }

    // An element's transform as the compositor draws it: scaled and turned about its origin, then moved.
    private static Matrix3x2 TransformMatrix(in Transform2D transform, RectF rect)
    {
        var origin = new Vector2(
            rect.X + (rect.Width * transform.OriginX),
            rect.Y + (rect.Height * transform.OriginY));
        Matrix3x2 matrix = Matrix3x2.CreateTranslation(-origin)
            * Matrix3x2.CreateScale(transform.ScaleX, transform.ScaleY)
            * Matrix3x2.CreateRotation(transform.Rotate * (MathF.PI / 180))
            * Matrix3x2.CreateTranslation(origin + new Vector2(transform.TranslateX, transform.TranslateY));
        return matrix;
    }

    // How far a pane is scrolled: what was last presented, and a list's own offset down it.
    private Vector2 ScrollOffset(int index)
    {
        Vector2 offset = Vector2.Zero;
        if (Snapshot != null && Snapshot.TryGetScrollOffset(index + 1, out Vector2 presented))
        {
            offset = presented;
        }

        if (_nodes[index].Virtual)
        {
            offset.Y = _nodes[index].ScrollY;
        }

        return offset;
    }

    private VirtualWindow DesiredWindow(int index, int count, float stride)
    {
        ref Node node = ref _nodes[index];
        if (node.VRows is { } rows)
        {
            return MeasuredWindow(ref node, rows);
        }

        float viewport = MathF.Max(stride, node.Rect.Height - node.Layout.Padding.Vertical);
        int page = Math.Max(1, (int)MathF.Ceiling(viewport / stride));
        // Clamped to the current extent: after the row count drops (a filter), the last presented offset
        // can lie past the end, which would otherwise ask for an empty window below the last row.
        float maxOffset = MathF.Max(0, RowsHeight(ref node, count, stride) - viewport);
        float offset = Math.Clamp(node.ScrollY - node.Layout.Padding.Top, 0, maxOffset);
        int at = (node.VHeaderCount > 0 ? RowAt(ref node, offset, stride) : (int)(offset / stride)) / page;
        int end = Math.Min(count, (at + 3) * page);
        int first = Math.Min(end, Math.Max(0, (at - 1) * page));
        return new VirtualWindow(first, end, offset, viewport);
    }

    // Rows of their own heights: the screens around the one holding the top of the view, by pixels.
    private static VirtualWindow MeasuredWindow(ref Node node, ListRows rows)
    {
        int count = Math.Min(rows.Count, node.VCount);
        if (count == 0)
        {
            return default;
        }

        double gap = node.Layout.Gap;
        double viewport = MathF.Max(rows.Estimate, node.Rect.Height - node.Layout.Padding.Vertical);
        double total = rows.TopOf(count) + (count * gap);
        int want = Math.Min(rows.WantRow, count - 1);
        double top = want >= 0
            ? rows.TopOf(want) + (want * gap) + rows.WantWithin
            : node.VOrigin + node.ScrollY - node.Layout.Padding.Top;
        double offset = Math.Clamp(top, 0, Math.Max(0, total - viewport));
        long at = (long)(offset / viewport);
        int first = at < 1 ? 0 : rows.RowAt((at - 1) * viewport, gap);
        int end = Math.Min(count, rows.RowAt((at + 3) * viewport, gap) + 1);
        return new VirtualWindow(Math.Min(first, end), end, (float)offset, (float)viewport);
    }

    private static VirtualWindow ReturnWindow(ListRows rows, float viewport)
    {
        int count = rows.Count;
        // The gap isn't known here; a window of four screens is wide enough without it.
        bool atEnd = rows.AtEnd || (uint)rows.AnchorRow >= (uint)count;
        double top = atEnd ? rows.Total - viewport : rows.TopOf(rows.AnchorRow);
        int first = rows.RowAt(Math.Max(0, top - viewport));
        int end = Math.Min(count, rows.RowAt(top + (3 * viewport)) + 1);
        return new VirtualWindow(Math.Min(first, end), end, (float)Math.Max(0, top), viewport);
    }

    VirtualWindow IVirtualWindows.WindowFor(long path, int count, float stride, float viewportGuess)
    {
        if (_virtualByPath.TryGetValue(path, out int node) && _nodes[node].HasRect)
        {
            return DesiredWindow(node, count, stride);
        }

        return new VirtualWindow(0, Math.Min(count, (int)MathF.Ceiling(viewportGuess / stride) * 2));
    }

    VirtualWindow IVirtualWindows.WindowFor(object control, int count, float stride, float viewportGuess)
    {
        foreach (KeyValuePair<long, int> entry in _virtualByPath)
        {
            if (ReferenceEquals(_controls[entry.Value], control) && _nodes[entry.Value].HasRect)
            {
                return DesiredWindow(entry.Value, count, stride);
            }
        }
        // Rows read before in a list that shows other rows now (another chat): the window where they were left.
        if (control is ListRows { Fresh: false, Count: > 0 } rows)
        {
            return ReturnWindow(rows, viewportGuess);
        }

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
            for (int node = 0; node < _highWater; node++)
            {
                if (_images[node] is { } image && image.State != _nodes[node].SentImageState)
                {
                    return true;
                }
            }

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
                if (!node.HasRect)
                {
                    continue;
                }

                VirtualWindow window = DesiredWindow(entry.Value, node.VCount, node.VRowHeight + node.Layout.Gap);
                if (window.First != node.VFirst || window.End != node.VEnd)
                {
                    return true;
                }
            }

            return SectionsStale || FieldBandsStale;
        }
    }

    /// <summary>Takes the presented scroll offsets of virtualised lists from the render thread's snapshot.</summary>
    public void SyncScrollOffsets(PresentationSnapshot snapshot)
    {
        // A held thumb owns its list's offset; the snapshot lags it (see ScrollbarPointerMove).
        foreach (KeyValuePair<long, int> entry in _virtualByPath)
        {
            int index = entry.Value;
            ref Node node = ref _nodes[index];
            // Until the render thread has the last shift, what it presents is from before it.
            if (node.VRows != null && snapshot.Frame < node.ShiftedUntil)
            {
                continue;
            }

            if (index == _dragScroller || !snapshot.TryGetScrollOffset(index + 1, out Vector2 offset))
            {
                continue;
            }

            node.ScrollY = offset.Y;
            if (node.VRows != null && node.HasRect && !node.VRows.Fresh && node.VRows.WantRow < 0)
            {
                Anchor(index);
            }
        }

        // A table scrolled near its end within the rows it has (no new window, so no layout) asks for more here.
        AskForMoreRows();
        CheckFieldBands();
        foreach (int watcher in _scrollWatchers)
        {
            ref Node node = ref _nodes[watcher];
            if (!node.Alive || !snapshot.TryGetScrollOffset(watcher + 1, out Vector2 offset))
            {
                continue;
            }

            offset.Y += (float)node.VOrigin;
            if (offset != node.ReportedScroll)
            {
                node.ReportedScroll = offset;
                QueueMessage(_scrolled[watcher]);
            }
        }
    }

    /// <summary>Rows realised by the virtualised list with this visual id: [First, End).</summary>
    public VirtualWindow RealisedRows(int visualId)
    {
        int node = NodeOf(visualId);
        return node >= 0 && _nodes[node].Virtual ? new VirtualWindow(_nodes[node].VFirst, _nodes[node].VEnd) : default;
    }

    // Whether a child gives up room when its line is short: growable children and text that wraps or ellipsises do, in
    // proportion to their size. Growable text that does neither keeps its width, as a CSS flex item never shrinks below
    // its content: shrunk, it drew under the value beside it ("Estimated cost" over "$1,831.70"), where kept, it runs
    // past the line, which a clip or ElementChecks' text-fit shows.
    // How far shrinking children give way, as a share of their size, to take up a deficit along the main axis. One
    // that reaches its min size keeps it, and the others give what it couldn't, as in CSS: a table's columns at their
    // MinWidth leave the rest of the shortfall to the columns that can still give.
    private float ShrinkFactor(int parent, bool row, float deficit, float shrinkTotal, bool byContent)
    {
        float factor = MathF.Min(1, deficit / shrinkTotal);
        for (int pass = 0; pass < 64 && factor < 1; pass++)
        {
            float pinnedGive = 0, freeBasis = 0;
            for (int child = _nodes[parent].FirstChild; child >= 0; child = _nodes[child].NextSibling)
            {
                ref Node node = ref _nodes[child];
                if (node.Layout.Absolute || node.IsSpan || !Shrinks(child, GrowWeight(ref node.Layout, row), row))
                {
                    continue;
                }

                float basis = Basis(child, row, byContent);
                float least = row ? node.Layout.MinWidth : node.Layout.MinHeight;
                if (basis * (1 - factor) < least)
                {
                    pinnedGive += MathF.Max(0, basis - least);
                }
                else
                {
                    freeBasis += basis;
                }
            }

            float next = freeBasis > 0 ? MathF.Min(1, (deficit - pinnedGive) / freeBasis) : factor;
            if (next <= factor + 1e-6f)
            {
                break;
            }

            factor = next;
        }

        return factor;
    }

    private bool Shrinks(int child, float grow, bool row)
    {
        ref Node node = ref _nodes[child];
        if (node.Layout.KeepsSize)
        {
            return false;
        }

        if (node.Layout.Shrink || ShrinksAlong(child, row))
        {
            return true;
        }

        // A min given below the content's size says how far it may give way, as CSS's min-width: 0.
        bool minGiven = row ? node.Layout.MinWidthGiven : node.Layout.MinHeightGiven;
        float min = row ? node.Layout.MinWidth : node.Layout.MinHeight;
        if (minGiven && min < (row ? node.Measured.X : node.Measured.Y) - 0.01f)
        {
            return true;
        }

        Length along = row ? node.Layout.Width : node.Layout.Height;
        return grow > 0 && !(node.HasText && along.Kind == SizeKind.Auto);
    }

    // True for an auto-width wrapping text node when its width runs along the given axis (row = horizontal).
    // Can be narrower than it measured: text that wraps, or text that ends in an ellipsis when cut (as CSS shrinks a
    // flex item whose min-content is nothing).
    private bool ShrinksAlong(int child, bool row) =>
        WrapsAlong(child, row)
        || (row
            && _nodes[child].Layout.Width.Kind == SizeKind.Auto
            && _nodes[child].HasText
            && _texts[child] is { Style.Ellipsis: true });

    private bool WrapsAlong(int child, bool row) =>
        row
        && _nodes[child].Layout.Width.Kind == SizeKind.Auto
        && ((_nodes[child].HasText && _texts[child] is { Style.Wrap: true })
            || _nodes[child].Layout is { Wrap: true, Direction: Axis.Row, Grid: false });

    // Wrapping containers -----------------------------------------------------------------------------

    // Laid out in a wrapping container's lines (not taken out of flow, a popup or a text run).
    private bool InLine(int child) =>
        !_nodes[child].Layout.Absolute
        && !_nodes[child].Overlay
        && !_nodes[child].IsSpan
        && !_nodes[child].TabIndicator;

    private float MainOf(int child, bool row) => row ? _nodes[child].Measured.X : _nodes[child].Measured.Y;

    private float CrossOf(int child, bool row) => row ? _nodes[child].Measured.Y : _nodes[child].Measured.X;

    // The first child of the next line after the line starting at `first`, a line being at most `limit` long.
    private int LineEnd(int first, bool row, float limit, float gap, out float length, out float depth, out float grow)
    {
        length = depth = grow = 0;
        int count = 0, child = first;
        for (; child >= 0; child = _nodes[child].NextSibling)
        {
            if (!InLine(child))
            {
                continue;
            }

            float main = MainOf(child, row);
            if (count > 0 && length + gap + main > limit + 0.01f)
            {
                break;
            }

            length += (count > 0 ? gap : 0) + main;
            depth = MathF.Max(depth, CrossOf(child, row));
            grow += GrowWeight(ref _nodes[child].Layout, row);
            count++;
        }

        return child;
    }

    // How many lines a wrapping container's children take at a line length of `limit`.
    private int LinesAt(int node, bool row, float limit)
    {
        int lines = 0;
        for (int lineStart = _nodes[node].FirstChild; lineStart >= 0;)
        {
            int next = LineEnd(lineStart, row, limit, _nodes[node].Layout.Gap, out _, out _, out _);
            if (next == lineStart)
            {
                break;
            }

            lines++;
            lineStart = next;
        }

        return lines;
    }

    // The line length a balanced wrapping container breaks at: the shortest that takes no more lines than `limit`
    // does, found by halving to a tenth of a px.
    private float BalancedLimit(int node, bool row, float limit)
    {
        if (!_nodes[node].Layout.Balance)
        {
            return limit;
        }

        int lines = LinesAt(node, row, limit);
        if (lines <= 1)
        {
            return limit;
        }

        float lo = 0;
        for (int child = _nodes[node].FirstChild; child >= 0; child = _nodes[child].NextSibling)
        {
            if (InLine(child))
            {
                lo = MathF.Max(lo, MainOf(child, row));
            }
        }

        float hi = limit;
        if (lo >= hi)
        {
            return limit;
        }

        while (hi - lo > 0.1f)
        {
            float mid = (lo + hi) * 0.5f;
            if (LinesAt(node, row, mid) <= lines)
            {
                hi = mid;
            }
            else
            {
                lo = mid;
            }
        }

        return hi;
    }

    // How deep a wrapping container's lines are at a line length of `limit`.
    private float WrappedCross(int node, bool row, float limit)
    {
        ref LayoutStyle layout = ref _nodes[node].Layout;
        limit = BalancedLimit(node, row, limit);
        float total = 0;
        int lines = 0;
        for (int lineStart = _nodes[node].FirstChild; lineStart >= 0;)
        {
            int next = LineEnd(lineStart, row, limit, layout.Gap, out _, out float depth, out _);
            if (next == lineStart)
            {
                break;
            }

            total += depth;
            lines++;
            lineStart = next;
        }

        return lines > 1 ? total + (layout.RowGap * (lines - 1)) : total;
    }

    // Children in lines no longer than the inner length, each line as deep as its deepest child; growable children
    // share what is left of their line. Lays out again if the lines' depth isn't what was measured.
    private void ArrangeWrapped(int node, RectF rect, RectF inner, bool row)
    {
        ref LayoutStyle layout = ref _nodes[node].Layout;
        // Narrower than its padding, the line has no length: each child on a line of its own, as at 0.
        float limit = MathF.Max(0, row ? inner.Width : inner.Height);
        if (!_nodes[node].WrapKnown || _nodes[node].WrapAt != limit)
        {
            _nodes[node].WrapKnown = true;
            _nodes[node].WrapAt = limit;
            if (WrappedCross(node, row, limit) != _nodes[node].WrapCross)
            {
                MarkDirty(node);
                _layoutAgain = true;
            }
        }

        for (int childIndex = _nodes[node].FirstChild; childIndex >= 0; childIndex = _nodes[childIndex].NextSibling)
        {
            ref Node child = ref _nodes[childIndex];
            if (child.IsSpan)
            {
                Arrange(childIndex, rect);
            }
            else if (child.Layout.Absolute && !child.Overlay)
            {
                Arrange(childIndex, AbsoluteRect(ref child, inner));
            }
        }

        float crossPos = row ? inner.Y : inner.X;
        float breakAt = BalancedLimit(node, row, limit); // growable children still share up to the whole line
        for (int first = _nodes[node].FirstChild; first >= 0;)
        {
            int next = LineEnd(first, row, breakAt, layout.Gap, out float length, out float depth, out float growTotal);
            if (next == first)
            {
                break;
            }

            float free = limit - length;
            // What the line leaves goes before, between or around its children by the justify, as in CSS.
            float used = 0;
            int flow = 0;
            for (int childIndex = first; childIndex != next; childIndex = _nodes[childIndex].NextSibling)
            {
                if (InLine(childIndex))
                {
                    used += WrappedLength(childIndex, row, free, growTotal, limit) + (flow > 0 ? layout.Gap : 0);
                    flow++;
                }
            }

            float left = limit - used, lead = 0, between = layout.Gap;
            if (growTotal <= 0 && left > 0)
            {
                switch (layout.Justify)
                {
                    case Justify.Center:
                        lead = left * 0.5f;
                        break;
                    case Justify.End:
                        lead = left;
                        break;
                    case Justify.SpaceBetween:
                        if (flow > 1)
                        {
                            between += left / (flow - 1);
                        }

                        break;
                    case Justify.SpaceAround:
                        lead = left / flow * 0.5f;
                        between += left / flow;
                        break;
                }
            }

            float pos = (row ? inner.X : inner.Y) + lead;
            for (int childIndex = first; childIndex != next; childIndex = _nodes[childIndex].NextSibling)
            {
                if (!InLine(childIndex))
                {
                    continue;
                }

                ref LayoutStyle childLayout = ref _nodes[childIndex].Layout;
                float size = WrappedLength(childIndex, row, free, growTotal, limit);
                Length crossLength = row ? childLayout.Height : childLayout.Width;
                Align align = CrossAlign(childLayout, layout.AlignItems, row);
                bool stretch = crossLength.Kind == SizeKind.Fill
                    || (crossLength.Kind == SizeKind.Auto && align == Align.Stretch);
                // A stretched child still keeps its own least and most size across, as in CSS.
                float crossSize;
                if (!stretch)
                {
                    crossSize = CrossOf(childIndex, row);
                }
                else if (row)
                {
                    crossSize = Clamp(depth, childLayout.MinHeight, MaxAlong(childIndex, width: false));
                }
                else
                {
                    crossSize = Clamp(depth, childLayout.MinWidth, MaxAlong(childIndex, width: true));
                }

                float crossOffset = align switch
                {
                    Align.Center => (depth - crossSize) * 0.5f,
                    Align.End => depth - crossSize,
                    _ => 0,
                };
                Arrange(childIndex, row
                    ? new RectF(pos, crossPos + crossOffset, size, crossSize)
                    : new RectF(crossPos + crossOffset, pos, crossSize, size));
                pos += size + between;
            }

            crossPos += depth + layout.RowGap;
            first = next;
        }
    }

    // A child's length along a wrapped line: its own and its share of what the line leaves, held to its least and most.
    private float WrappedLength(int childIndex, bool row, float free, float growTotal, float limit)
    {
        ref LayoutStyle childLayout = ref _nodes[childIndex].Layout;
        float size = MainOf(childIndex, row), grow = GrowWeight(ref childLayout, row);
        if (grow > 0 && free > 0)
        {
            size += free * grow / growTotal;
        }

        // A max as a share of the parent (an image as wide as the text at most) holds here too.
        size = row
            ? Clamp(size, childLayout.MinWidth, MaxAlong(childIndex, width: true))
            : Clamp(size, childLayout.MinHeight, MaxAlong(childIndex, width: false));
        if (size > limit && (grow > 0 || WrapsAlong(childIndex, row)))
        {
            size = MathF.Max(0, limit);
        }

        return size;
    }

    /// <summary>
    /// Re-breaks wrapping text at the arranged content width. Returns true if its height changed,
    /// in which case the ancestors are re-measured in another pass and the glyphs are sent then.
    /// </summary>
    private bool RewrapText(int index)
    {
        ref Node node = ref _nodes[index];
        TextLayout? layout = _texts[index];
        if (layout == null || !layout.Style.Wrap || Shaper == null)
        {
            return false;
        }

        float height = layout.Height;
        if (!layout.Rebreak(MathF.Max(0, node.Rect.Width - node.Layout.Padding.Horizontal)))
        {
            return false;
        }

        node.TextVersion++;
        if (layout.Height == height)
        {
            return false;
        }

        MarkDirty(index);
        _layoutAgain = true;
        return true;
    }

    // Every layout that can scroll ends here: a box that scrolls sends its extent, and one that has stopped (or now
    // scrolls itself) has its offset, bars and gutter taken away, whichever way it lays out its children.
    private void SyncScroll(int index)
    {
        if (_nodes[index].Layout.Scroll != ScrollMode.None)
        {
            SyncScrollExtent(index);
        }
        else if (_nodes[index].HasSentExtent)
        {
            StopScrolling(index);
        }
    }

    private void SyncScrollExtent(int index)
    {
        ref Node node = ref _nodes[index];
        if (node.Part == ControlPart.TableBody)
        {
            FollowTableBody(index);
        }

        float right = node.Rect.X, bottom = node.Rect.Y;
        for (int child = node.FirstChild; child >= 0; child = _nodes[child].NextSibling)
        {
            Edges margin = _nodes[child].Layout.Margin;
            right = MathF.Max(right, _nodes[child].Rect.Right + margin.Right);
            bottom = MathF.Max(bottom, _nodes[child].Rect.Bottom + margin.Bottom);
        }

        if (_editors[index] != null && _texts[index] is { } text) // a multi-line field: its own text is what scrolls
        {
            bottom = MathF.Max(bottom, node.Rect.Y + node.Layout.Padding.Top + text.Height);
            // Not wrapped, as wide as its longest line, and the caret after it.
            right = MathF.Max(right, node.Rect.X + node.Layout.Padding.Left + text.Width + (1 / PixelScale));
        }

        if (node.Virtual && node.VCount > 0) // every row counts, realised or not
        {
            float rowsHeight = RowsHeight(ref node, node.VCount, node.VRowHeight + node.Layout.Gap);
            bottom = node.Rect.Y + node.Layout.Padding.Top + rowsHeight - node.Layout.Gap;
        }
        // Snapped edge by edge, as the bounds are: content that just fits is exactly as wide as the snapped box, and a
        // box at half a pixel gets no bar from a whole-size rounding that the box's own edges didn't make.
        RectF snapped = SnapToPixels(new RectF(node.Rect.X, node.Rect.Y,
            right + node.Layout.Padding.Right - node.Rect.X, bottom + node.Layout.Padding.Bottom - node.Rect.Y));
        // An axis it doesn't scroll has nothing to scroll, however wide the content: no bar is drawn or pressed there,
        // and nothing pages it along (a vertical list's track clicked sideways moved it 180 px). Its extent is 0, not
        // the box's size, which a box still widening to it (its presented size short of it) would overflow.
        float width = (node.Layout.Scroll & ScrollMode.Horizontal) != 0 ? snapped.Width : 0;
        float height = (node.Layout.Scroll & ScrollMode.Vertical) != 0 ? snapped.Height : 0;
        var extent = new Vector2(width, height);
        float bar = node.Layout.Scrollbar;
        bool stick = node.Layout.StickToEnd;
        if (node.Gutter != node.SentGutter)
        {
            // The content is clipped short of the strip kept for the bars, so a long line stops before them.
            node.SentGutter = node.Gutter;
            var strip = new Vector4(node.Gutter.X, node.Gutter.Y, 0, 0);
            Send(CompositorCommand.Set(index + 1, VisualProperty.ScrollGutter, strip, _now));
        }

        if (node.HasSentExtent && node.SentExtent == extent && node.SentScrollbar == bar && node.SentStick == stick)
        {
            // The band laid out is as long as it was, but the document it's part of, or where it starts in it, may
            // not be: rows measured or added past the band, or the band moved along.
            SyncScrollRange(index);
            return;
        }

        bool first = !node.HasSentExtent;
        node.HasSentExtent = true;
        node.SentExtent = extent;
        node.SentScrollbar = bar;
        node.SentStick = stick;
        Send(CompositorCommand.ScrollExtent(index + 1, extent.X, extent.Y, _now, bar, stick));
        SyncScrollRange(index);
        // A scrolled box that keeps to its end (a chat's messages, a log) opens at its end, as a list of measured
        // rows does in HoldPlace; from then on the compositor follows the end while it's there.
        if (first && stick && node.VRows == null)
        {
            Jump(index, MathF.Max(0, extent.Y - node.Rect.Height));
        }
    }

    // A scroller that no longer scrolls, or now scrolls itself: its offset, bars and gutter are taken away with it,
    // or its content stayed where it was scrolled to and clipped short of the gutter.
    private void StopScrolling(int index)
    {
        ref Node node = ref _nodes[index];
        node.HasSentExtent = false;
        node.SentExtent = default;
        node.SentGutter = default;
        node.Gutter = default;
        node.ScrollY = 0;
        Send(CompositorCommand.NoScroll(index + 1, _now));
    }

    // A list of measured rows longer than its band tells the compositor where the band starts in the document, and
    // how long the document is, for its scrollbar.
    private void SyncScrollRange(int index)
    {
        ref Node node = ref _nodes[index];
        bool banded = node.VRows != null && node.Virtual && DocumentTop(ref node, node.VCount) > BandLength;
        double document = banded ? SnapToPixels(new RectF(0, 0, 0, (float)DocumentHeight(ref node))).Height : 0;
        double origin = banded ? node.VOrigin : 0;
        if (document == node.SentDocExtent && origin == node.SentOrigin)
        {
            return;
        }

        node.SentDocExtent = document;
        node.SentOrigin = origin;
        Send(CompositorCommand.ScrollRange(index + 1, origin, document, _now));
    }

    // A table's header moves sideways with its body, on the render thread, so the titles stay over their columns.
    private void FollowTableBody(int body)
    {
        int table = _nodes[body].Parent;
        if (table < 0)
        {
            return;
        }

        for (int header = _nodes[table].FirstChild; header >= 0; header = _nodes[header].NextSibling)
        {
            if (_nodes[header].Part != ControlPart.TableHeader)
            {
                continue;
            }

            int source = _nodes[body].Layout.Scroll == ScrollMode.Both ? body + 1 : 0;
            if (_nodes[header].SentScrollFollow == source)
            {
                break;
            }

            _nodes[header].SentScrollFollow = source;
            Send(CompositorCommand.ScrollFollow(header + 1, source, _now));
            break;
        }

        if (_controls[body] is TableState state)
        {
            PinTableColumns(table, body, state);
        }
    }

    // A table's pinned columns stay put as its rows scroll sideways and the rest are clipped between them: the cells
    // of each row and the titles each told which they are.
    private void PinTableColumns(int table, int body, TableState state)
    {
        int start = state.PinsAtStart, end = state.PinsAtEnd;
        int scroller = start + end > 0 && _nodes[body].Layout.Scroll == ScrollMode.Both ? body + 1 : 0;
        for (int part = _nodes[table].FirstChild; part >= 0; part = _nodes[part].NextSibling)
        {
            if (_nodes[part].Part != ControlPart.TableHeader)
            {
                continue;
            }

            for (int titles = _nodes[part].FirstChild; titles >= 0; titles = _nodes[titles].NextSibling)
            {
                if (_nodes[titles].Part == ControlPart.ColumnTitles)
                {
                    PinCells(titles, scroller, start, end, state.Widths.Length);
                }
            }
        }

        PinRows(body, scroller, start, end, state.Widths.Length, depth: 0);
    }

    // A table's row or its titles laid out on their own (a title dropped, a row scrolled in): their cells are told
    // whether they're pinned, as the body tells them all when it is laid out.
    private void PinTableRow(int row)
    {
        if (_controls[row] is not TableState state)
        {
            return;
        }

        int body = -1;
        if (_nodes[row].Part == ControlPart.TableRow)
        {
            body = _nodes[row].Parent;
            while (body >= 0 && _nodes[body].Part != ControlPart.TableBody)
            {
                body = _nodes[body].Parent;
            }
        }
        else
        {
            int header = _nodes[row].Parent;
            int table = header >= 0 ? _nodes[header].Parent : -1;
            for (int part = table >= 0 ? _nodes[table].FirstChild : -1; part >= 0; part = _nodes[part].NextSibling)
            {
                if (_nodes[part].Part == ControlPart.TableBody)
                {
                    body = part;
                }
            }
        }

        if (body < 0)
        {
            return;
        }

        int start = state.PinsAtStart, end = state.PinsAtEnd;
        int scroller = start + end > 0 && _nodes[body].Layout.Scroll == ScrollMode.Both ? body + 1 : 0;
        PinCells(row, scroller, start, end, state.Widths.Length);
    }

    private void PinRows(int parent, int scroller, int start, int end, int columns, int depth)
    {
        for (int child = _nodes[parent].FirstChild; child >= 0; child = _nodes[child].NextSibling)
        {
            if (_nodes[child].Part == ControlPart.TableRow)
            {
                PinCells(child, scroller, start, end, columns);
            }
            else if (depth < 2)
            {
                PinRows(child, scroller, start, end, columns, depth + 1);
            }
        }
    }

    // A row's cells, or the titles, in the order shown: the first start of them held at the start, the last end at
    // the end, and the others clipped to between where those end and begin.
    private void PinCells(int row, int scroller, int start, int end, int columns)
    {
        const float Open = 1e7f; // no column pinned on that side: nothing clipped there
        float startEdge = -Open, endEdge = Open;
        int place = 0;
        for (int cell = _nodes[row].FirstChild; cell >= 0 && place < columns; cell = _nodes[cell].NextSibling)
        {
            if (_nodes[cell].Layout.Absolute)
            {
                continue;
            }

            if (place == start - 1)
            {
                startEdge = _nodes[cell].Rect.Right;
            }

            if (place == columns - end)
            {
                endEdge = _nodes[cell].Rect.X;
            }

            place++;
        }

        place = 0;
        for (int cell = _nodes[row].FirstChild; cell >= 0 && place < columns; cell = _nodes[cell].NextSibling)
        {
            if (_nodes[cell].Layout.Absolute)
            {
                continue;
            }

            ScrollFollowMode mode = ScrollFollowMode.Under;
            if (place < start)
            {
                mode = ScrollFollowMode.PinStart;
            }
            else if (place >= columns - end)
            {
                mode = ScrollFollowMode.PinEnd;
            }

            place++;
            int source = scroller;
            Vector2 limits = mode == ScrollFollowMode.Under ? new Vector2(startEdge, endEdge) : default;
            ref Node node = ref _nodes[cell];
            bool same = node.SentPin == mode && node.SentPinLimits == limits;
            if (node.SentScrollFollow == source && (source == 0 || same))
            {
                continue;
            }

            node.SentScrollFollow = source;
            node.SentPin = mode;
            node.SentPinLimits = limits;
            Send(CompositorCommand.ScrollFollow(cell + 1, source, _now, mode, limits.X, limits.Y));
        }
    }

    private static float GrowWeight(ref LayoutStyle layout, bool row)
    {
        Length main = row ? layout.Width : layout.Height;
        if (main.Kind == SizeKind.Fill)
        {
            return main.Value > 0 ? main.Value : 1;
        }

        return layout.Grow;
    }

    private static float Clamp(float value, float min, float max)
    {
        value = MathF.Max(value, min);
        return max > 0 ? MathF.Min(value, max) : value;
    }

    // Compositor sync ----------------------------------------------------------------------------

    private void SyncBounds(int index)
    {
        ref Node node = ref _nodes[index];
        RectF rect = SnapToPixels(node.Rect);
        if (node.HasSentRect && node.SentRect == rect)
        {
            return;
        }

        var bounds = new Vector4(rect.X, rect.Y, rect.Width, rect.Height);
        bool enters = node.EnterGeneration == _generation;
        bool parentMorphs = node.Parent >= 0 && _nodes[node.Parent].MorphGeneration == _generation;
        if (!node.HasSentRect && (node.MorphFrom != 0 || enters || parentMorphs))
        {
            // A morph: from where the element it replaces was, to its own place. Its contents start shifted by
            // as much as it does, keeping their own size, and travel with its corner.
            RectF from;
            if (node.MorphFrom != 0)
            {
                RectF src = _morphFrom[node.MorphFrom - 1].Rect;
                node.MorphFrom = 0;
                node.MorphShift = new Vector2(src.X - rect.X, src.Y - rect.Y);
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
                from = new RectF(rect.X, rect.Y + node.EnterShift, rect.Width, rect.Height);
            }
            else
            {
                ref Node parent = ref _nodes[node.Parent];
                node.MorphSource = default;
                node.MorphShift = parent.MorphShift;
                node.MorphSpec = parent.MorphSpec;
                from = new RectF(rect.X + node.MorphShift.X, rect.Y + node.MorphShift.Y, rect.Width, rect.Height);
                if (parent.EnterGeneration == _generation)
                {
                    node.EnterGeneration = _generation;
                    node.EnterFades = parent.EnterFades;
                    enters = true;
                }
            }

            node.MorphGeneration = _generation;
            var start = new Vector4(from.X, from.Y, from.Width, from.Height);
            Send(CompositorCommand.Set(index + 1, VisualProperty.Bounds, start, _now));
            Send(CompositorCommand.Animate(index + 1, VisualProperty.Bounds, bounds, node.MorphSpec, _now));
            if (enters && node.EnterFades)
            {
                FadeIn(index, VisualProperty.Opacity, new Vector4(node.SentOpacity, 0, 0, 0));
            }

            node.SentRect = rect;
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
                : new RectF(rect.X + node.MorphShift.X, rect.Y + node.MorphShift.Y, rect.Width, rect.Height);
            var start = new Vector4(from.X, from.Y, from.Width, from.Height);
            Send(CompositorCommand.Set(index + 1, VisualProperty.Bounds, start, _now));
            Send(CompositorCommand.Animate(index + 1, VisualProperty.Bounds, bounds, node.MorphSpec, _now));
            node.SentRect = rect;
            return;
        }

        bool animate = node.Animated && !node.Follow && _animateLayout && node.HasSentRect;
        if (node.TabIndicator)
        {
            // The underline stretches: its leading edge goes on a quick spring, the trailing one catches up.
            SpringSpec lead = new(node.Spring.Duration * StretchLead, node.Spring.Bounce);
            SpringSpec trail = new(node.Spring.Duration * StretchTrail, node.Spring.Bounce);
            Send(animate
                ? CompositorCommand.Animate(index + 1, VisualProperty.BoundsTrail, bounds, trail, _now)
                : CompositorCommand.Set(index + 1, VisualProperty.BoundsTrail, bounds, _now));
            Send(animate
                ? CompositorCommand.Animate(index + 1, VisualProperty.Bounds, bounds, lead, _now)
                : CompositorCommand.Set(index + 1, VisualProperty.Bounds, bounds, _now));
            node.SentRect = rect;
            node.HasSentRect = true;
            return;
        }

        // An element moves with what it's in (a notice pushed it down), whatever it is set to do itself: placed at
        // once in something that springs, it goes on that spring, and animated in something that jumps, it goes at
        // once, springing only a move of its own. Each on its own, a chart's grid lines jumped while its plot
        // sprang, or the chart jumped while the card round it sprang.
        Vector2 moved = node.HasSentRect ? new Vector2(rect.X - node.SentRect.X, rect.Y - node.SentRect.Y) : default;
        int container = node.Parent;
        bool containerJumps = container >= 0 && _nodes[container].JumpGeneration == _generation;
        bool containerSprings = container >= 0 && _nodes[container].SpringGeneration == _generation;
        Vector2 carried = containerJumps ? _nodes[container].Jump : default;
        bool follows = containerSprings
            && node.HasSentRect
            && _animateLayout
            && !node.Follow
            && (!animate || moved == _nodes[container].Jump);
        if (animate && !follows && carried != Vector2.Zero)
        {
            Send(CompositorCommand.BoundsShift(index + 1, carried.X, carried.Y, _now));
        }

        Send(animate
            ? CompositorCommand.Animate(index + 1, VisualProperty.Bounds, bounds, node.Spring, _now)
            : CompositorCommand.Set(index + 1, VisualProperty.Bounds, bounds, _now));
        if (follows)
        {
            RectF led = _nodes[container].SentRect;
            Send(CompositorCommand.BoundsFollow(index + 1, container + 1, rect.X - led.X, rect.Y - led.Y, _now));
        }

        bool springs = follows || (animate && moved != carried);
        node.Jump = moved;
        node.SpringGeneration = springs && moved != Vector2.Zero ? _generation : 0;
        node.JumpGeneration = !springs && moved != Vector2.Zero ? _generation : 0;
        if (!node.HasSentRect && node.Appears && node.HasSentPaint)
        {
            Send(CompositorCommand.Set(index + 1, VisualProperty.Opacity, default, _now));
            var opacity = new Vector4(node.SentOpacity, 0, 0, 0);
            Send(CompositorCommand.Animate(index + 1, VisualProperty.Opacity, opacity, node.Spring, _now));
            if (Followed(index, node.Parent))
            {
                // What follows it in its row or column springs on to make room: it grows into that room along the
                // same axis on the same spring, uncovered as it grows, so it's never drawn under what follows it.
                bool across = _nodes[node.Parent].Layout.Direction == Axis.Row;
                Vector4 closed = across
                    ? new Vector4(bounds.X, bounds.Y, 0, bounds.W)
                    : new Vector4(bounds.X, bounds.Y, bounds.Z, 0);
                Send(CompositorCommand.Set(index + 1, VisualProperty.Bounds, closed, _now));
                Send(CompositorCommand.Animate(index + 1, VisualProperty.Bounds, bounds, node.Spring, _now));
                Send(CompositorCommand.Set(index + 1, VisualProperty.Reveal, new Vector4(1, 0, 0, 0), _now));
            }
        }

        node.Appears = false;
        node.SentRect = rect;
        node.HasSentRect = true;
    }

    // An absolute child's place inside its parent's padding (inner, the content box, not CSS's padding box): pinned to
    // a side or the middle of each axis, then moved by its offset, which may reach back into the padding.
    private static RectF AbsoluteRect(ref Node child, RectF inner)
    {
        ref LayoutStyle childLayout = ref child.Layout;
        float width = childLayout.Width.Kind == SizeKind.Fill ? inner.Width : child.Measured.X;
        float height = childLayout.Height.Kind == SizeKind.Fill ? inner.Height : child.Measured.Y;
        float x = childLayout.PinX switch
        {
            Align.Center => (inner.Width - width) / 2,
            Align.End => inner.Width - width,
            _ => 0,
        };
        float y = childLayout.PinY switch
        {
            Align.Center => (inner.Height - height) / 2,
            Align.End => inner.Height - height,
            _ => 0,
        };
        return new RectF(inner.X + x + childLayout.Offset.X, inner.Y + y + childLayout.Offset.Y, width, height);
    }

    private RectF SnapToPixels(RectF rect)
    {
        float scale = PixelScale;
        float x0 = PixelSnap.Round(rect.X * scale) / scale, y0 = PixelSnap.Round(rect.Y * scale) / scale;
        float x1 = PixelSnap.Round(rect.Right * scale) / scale, y1 = PixelSnap.Round(rect.Bottom * scale) / scale;
        return new RectF(x0, y0, x1 - x0, y1 - y0);
    }

    private void SyncPaint(int index, bool interaction)
    {
        // A table that selects cells rings the chosen cell for its row: the cell's paint goes with the row's focus.
        if (_nodes[index].Part == ControlPart.TableRow && _controls[index] is TableState { CellSelection: true })
        {
            int cell = ActiveCellOf(index);
            if (cell >= 0)
            {
                SyncPaint(cell, interaction);
            }
        }

        ref Node node = ref _nodes[index];
        ref PaintStyle paint = ref node.Paint;
        ref readonly PaintExtras extras = ref _extras[index];
        ColorF fill = paint.Fill;
        int state = index; // whose hover and press this element shows: its own, or with SharesHover its owner's
        if (paint.SharesHover)
        {
            state = node.Parent >= 0 ? FindUp(node.Parent, pressable: false) : -1;
        }

        bool pressed = state >= 0 && state == _pressed;
        bool hovered = state >= 0 && (state == _hovered || state == _pressed || HoversInside(state));
        bool dragOver = index == _dragTarget && _dragTarget >= 0;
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

        BorderLine line = paint.BorderLine;
        if (index == RingOwner(_focused) && !_quietFocus && !IsListContainer(index) && !node.NoFocusRing)
        {
            // A field whose value is wrong keeps saying so while it has the focus, as it often does then: the ring is
            // the error's colour.
            bool invalid = node.Invalid || _nodes[_focused].Invalid;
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

        bool first = !node.HasSentPaint;
        bool animate = !first && !_snapPaint && (_themeFade || node.Animated || interaction);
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
            bool handover = paint.ShowOnHover || paint.HideOnHover ? _revealHandover : _hoverHandover;
            bool on = index == _hovered || ((paint.ShowOnHover || paint.HideOnHover) && opacity > 0);
            if (index == _pressed)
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
            spec = opacitySpec = extras.FeedbackSpring;
        }

        if (first || node.SentFill != fill)
        {
            SendPaint(index, VisualProperty.Fill, fill.ToVector4(), animate, spec);
        }

        if (first || node.SentBorderColor != borderColor)
        {
            SendPaint(index, VisualProperty.BorderColor, borderColor.ToVector4(), animate, spec);
        }

        if (first || node.SentBorderWidth != borderWidth)
        {
            SendPaint(index, VisualProperty.BorderWidth, new Vector4(borderWidth, 0, 0, 0), animate, spec);
        }

        bool sidesChanged = first
            ? sides != default || line != BorderLine.Solid
            : node.SentBorderSides != sides || node.SentBorderLine != line;
        if (sidesChanged)
        {
            SendPaint(index, VisualProperty.BorderSides, sides, false, spec);
            SendPaint(index, VisualProperty.BorderLine, new Vector4((float)line, 0, 0, 0), false, spec);
        }

        if (first || node.SentRadius != paint.Radius)
        {
            SendPaint(index, VisualProperty.CornerRadius, new Vector4(paint.Radius, 0, 0, 0), animate, spec);
        }

        if (first && node.Overlay && PopupTransitions)
        {
            SendPaint(index, VisualProperty.Opacity, default, false, spec);
            SendPaint(index, VisualProperty.Opacity, new Vector4(opacity, 0, 0, 0), true, PopupFadeIn);
        }
        else if (first || node.SentOpacity != opacity)
        {
            SendPaint(index, VisualProperty.Opacity, new Vector4(opacity, 0, 0, 0), animate, opacitySpec);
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

        ref readonly Transform2D paintTransform = ref paint.Transform;
        if (!SameBits(in node.SentTransform, in paintTransform))
        {
            var transform = new Vector4(
                paintTransform.TranslateX,
                paintTransform.TranslateY,
                paintTransform.ScaleX,
                paintTransform.ScaleY);
            SendPaint(index, VisualProperty.Transform, transform, animate, spec);
            var rotation = new Vector4(paintTransform.Rotate, paintTransform.OriginX, paintTransform.OriginY, 0);
            SendPaint(index, VisualProperty.Rotation, rotation, animate, spec);
            node.SentTransform = paintTransform;
        }

        ref readonly BoxShadow shadow = ref paint.Shadow;
        if (first ? !shadow.IsNone : !SameBits(in node.SentShadow, in shadow))
        {
            // Fading a shadow in or out keeps its geometry: only the colour animates from or to transparent.
            BoxShadow geometry = shadow.IsNone && !first ? node.SentShadow : shadow;
            bool animShadow = animate && !node.SentShadow.IsNone;
            var shadowGeometry = new Vector4(geometry.OffsetX, geometry.OffsetY, geometry.Blur, geometry.Spread);
            SendPaint(index, VisualProperty.Shadow, shadowGeometry, animShadow, spec);
            SendPaint(index, VisualProperty.ShadowColor, shadow.Color.ToVector4(), animate, spec);
            node.SentShadow = shadow.IsNone ? default : shadow;
        }

        bool gradientChanged = first
            ? paint.Gradient != GradientKind.None
            : node.SentGradient != paint.Gradient
                || node.SentGradientTo != paint.GradientTo
                || node.SentGradientAngle != paint.GradientAngle
                || node.SentStripeWidth != paint.StripeWidth;
        if (gradientChanged)
        {
            bool sameKind = !first && node.SentGradient == paint.Gradient;
            float radians = paint.GradientAngle * (MathF.PI / 180);
            var gradient = new Vector4(radians, (float)paint.Gradient, paint.StripeWidth, 0);
            SendPaint(index, VisualProperty.Gradient, gradient, animate && sameKind, spec);
            SendPaint(index, VisualProperty.GradientColor, paint.GradientTo.ToVector4(), animate && sameKind, spec);
            node.SentGradient = paint.Gradient;
            node.SentGradientTo = paint.GradientTo;
            node.SentGradientAngle = paint.GradientAngle;
            node.SentStripeWidth = paint.StripeWidth;
        }

        // Compared only for glass: field by field, the look of 108 bytes was most of this for every element.
        if (paint.IsGlass != node.SentIsGlass
            || (paint.IsGlass
                && (!SameBits(in node.SentGlass, in extras.Glass) || node.SentGlassText != extras.GlassText)))
        {
            // The look is set at once; the tint is the fill, which animates.
            ref readonly GlassStyle glass = ref extras.Glass;
            var lens = new Vector4(glass.Blur, glass.Depth, glass.LensWidth, glass.Chroma);
            SendPaint(index, VisualProperty.Glass, lens, false, spec);
            var look = new Vector4(glass.Saturation, glass.MinContrast, paint.IsGlass ? 1 : 0, glass.Magnify);
            SendPaint(index, VisualProperty.GlassLook, look, false, spec);
            SendPaint(index, VisualProperty.GlassText, extras.GlassText.ToVector4(), false, spec);
            SendPaint(index, VisualProperty.GlassRim, glass.Rim.ToVector4(), false, spec);
            var surface = new Vector4(glass.Haze, glass.Texture, glass.TextureScale, glass.Grain);
            SendPaint(index, VisualProperty.GlassSurface, surface, false, spec);
            node.SentIsGlass = paint.IsGlass;
            node.SentGlass = extras.Glass;
            node.SentGlassText = extras.GlassText;
        }

        ColorF ownTextColor = paint.TextColor;
        if (pressed && paint.HasPressedTextColor)
        {
            ownTextColor = extras.PressedTextColor;
        }
        else if (hovered && paint.HasHoverTextColor)
        {
            ownTextColor = extras.HoverTextColor;
        }

        ColorF textColor = node.ShowsPlaceholder
            ? ownTextColor with { A = ownTextColor.A * PlaceholderAlpha }
            : ownTextColor;
        bool drawsText = node.HasText || node.IsSpan || node.SentPathId != 0 || node.SentPlotId != 0;
        if (drawsText && (!node.HasSentTextColor || node.SentTextColor != textColor))
        {
            SendPaint(index, VisualProperty.TextColor, textColor.ToVector4(), animate && node.HasSentTextColor, spec);
            node.SentTextColor = textColor;
            node.HasSentTextColor = true;
        }

        node.SentFill = fill;
        node.SentBorderColor = borderColor;
        node.SentBorderWidth = borderWidth;
        node.SentBorderSides = sides;
        node.SentBorderLine = line;
        node.SentRadius = paint.Radius;
        node.SentOpacity = opacity;
        node.HasSentPaint = true;
        node.IsNew = false;
    }

    private void SendPaint(int node, VisualProperty property, Vector4 value, bool animate, in SpringSpec spec) =>
        Send(animate
            ? CompositorCommand.Animate(node + 1, property, value, spec, _now)
            : CompositorCommand.Set(node + 1, property, value, _now));

    private void AssignOrder()
    {
        _orderDirty = false;
        int order = 0;
        AssignOrder(0, ref order);
        // A sticky element outside any scroller: after the rest.
        for (int i = 0; i < _stickyOrder.Count; i++)
        {
            AssignOrder(_stickyOrder[i], ref order);
        }

        _stickyOrder.Clear();
        // Popups paint after everything else, nested ones after their parents (the list is in tree order).
        for (int i = 0; i < _overlayCount; i++)
        {
            if (_nodes[_overlays[i]].Alive)
            {
                AssignOrder(_overlays[i], ref order);
            }
        }
    }

    private void AssignOrder(int index, ref int order)
    {
        ref Node node = ref _nodes[index];
        if (node.SentOrder != order)
        {
            node.SentOrder = order;
            Send(CompositorCommand.Order(index + 1, order, _now));
        }

        order++;
        // A sticky element paints after the rest of its scroller's content, which scrolls under it.
        int stickiesFrom = _stickyOrder.Count;
        for (int child = node.FirstChild; child >= 0; child = _nodes[child].NextSibling)
        {
            if (_nodes[child].Sticky)
            {
                _stickyOrder.Add(child);
            }
            else if (!_nodes[child].Overlay)
            {
                AssignOrder(child, ref order);
            }
        }

        if ((node.Layout.Scroll & ScrollMode.Vertical) != 0)
        {
            for (int i = stickiesFrom; i < _stickyOrder.Count; i++)
            {
                AssignOrder(_stickyOrder[i], ref order);
            }

            _stickyOrder.RemoveRange(stickiesFrom, _stickyOrder.Count - stickiesFrom);
        }
    }

    // Tells each Sticky() element where it's held: from how far down its scroller's content it's laid out, for as far
    // as its parent goes on below it.
    private void StickHeaders()
    {
        foreach (int index in _stickies)
        {
            ref Node node = ref _nodes[index];
            int scroller = -1;
            if (node.Alive && node.Sticky)
            {
                scroller = node.Parent;
                while (scroller >= 0 && (_nodes[scroller].Layout.Scroll & ScrollMode.Vertical) == 0)
                {
                    scroller = _nodes[scroller].Parent;
                }
            }

            Vector2 limits = default;
            if (scroller >= 0)
            {
                ref Node view = ref _nodes[scroller];
                ref Node parent = ref _nodes[node.Parent];
                // Held from when it reaches the top, or the place below it it's held at; never moved down to it.
                float start = MathF.Max(0, node.Rect.Y - (view.Rect.Y + view.Layout.Padding.Top) - node.StickyTop);
                float sectionEnd = parent.Rect.Bottom - parent.Layout.Padding.Bottom;
                float push = node.Parent == scroller ? StuckForGood : MathF.Max(0, sectionEnd - node.Rect.Bottom);
                limits = new Vector2(start, push);
            }

            int stickTo = scroller + 1;
            if (stickTo == node.SentStickTo && (stickTo == 0 || limits == node.SentStickLimits))
            {
                continue;
            }

            node.SentStickTo = stickTo;
            node.SentStickLimits = limits;
            ScrollFollowMode mode = stickTo == 0 ? ScrollFollowMode.Children : ScrollFollowMode.Sticky;
            Send(CompositorCommand.ScrollFollow(index + 1, stickTo, _now, mode, limits.X, limits.Y));
        }
    }

    // How far a sticky direct child of its scroller may be held: as far as anything scrolls.
    private const float StuckForGood = 1e9f;

    private void Send(in CompositorCommand command)
    {
        _sink.Send(command);
        LastCommands++;
    }

    // Interaction --------------------------------------------------------------------------------

    /// <summary>Node index of the element currently hovered (has hover fill or a click handler), or -1.</summary>
    public int HoveredVisualId => _hovered < 0 ? -1 : _hovered + 1;
    public int PressedVisualId => _pressed < 0 ? -1 : _pressed + 1;

    // The menu or list whose hover a key cleared, as the keyboard moved its focus off what the pointer rests on, or
    // -1: two items lit, one by the pointer and one by the keyboard, would leave which one Enter takes unclear.
    private int _hoverHeldIn = -1;

    // A key moved the focus inside a menu or list: its item under the pointer stops looking hovered until the pointer
    // moves, as GTK, Qt and the web do.
    private void HoldHover(int container)
    {
        if (_hovered < 0 || !IsInside(_hovered, container))
        {
            return;
        }

        int old = _hovered;
        _hovered = -1;
        _hoverHeldIn = container;
        _hoverHandover = false;
        SyncInteraction(old);
        SyncHoverAround(old);
    }

    /// <summary>
    /// Pointer moved; <paramref name="hitVisualId"/> is the top-most presented visual under it (or -1). With
    /// <paramref name="still"/> the pointer hasn't moved but what is under it may have (content scrolled, the window
    /// described again): a hover a key cleared in a menu or list stays cleared while it is over that one still.
    /// </summary>
    public bool PointerMove(int hitVisualId, double now, bool still = false)
    {
        _now = now;
        LastCommands = 0;
        int hit = NodeOf(hitVisualId);
        if (BehindModal(hit, TopModal()))
        {
            hit = -1; // nothing behind a dialog hovers
        }

        _pointerHit = hit;
        _tooltipOwner = TooltipAbove(hit);
        int target = FindUp(hit, pressable: false);
        bool revealed = Reveal(RevealGroupAt(hit));
        if (_hoverHeldIn >= 0)
        {
            if (still && target >= 0 && IsInside(target, _hoverHeldIn))
            {
                target = -1;
            }
            else
            {
                _hoverHeldIn = -1;
            }
        }

        if (target == _hovered)
        {
            return revealed;
        }

        int old = _hovered;
        _hovered = target;
        _hoverHandover = old >= 0 && target >= 0;
        if (old >= 0)
        {
            SyncInteraction(old);
        }

        if (target >= 0)
        {
            SyncInteraction(target);
        }

        SyncHoverAround(old);
        SyncHoverAround(target);

        SyncInsideControls();
        return true;
    }

    public bool PointerLeave(double now) => PointerMove(-1, now);

    /// <summary>
    /// Whether the last input was the pointer's, not a key's: focus that moves after a click, a <c>Focus</c> the app
    /// asks for, a dialog focusing its first control as it opens or giving the focus back as it closes, shows no ring,
    /// as a click's own focus does, until a key is used. The host sets it on each press and clears it on each key. It
    /// starts set: a dialog that opens by itself as the app starts shows no ring until the first key.
    /// </summary>
    public bool PointerLed { get; set; } = true;

    // A pressed button, tab, option or the like takes the focus as it's pressed; a list's rows (their list holds it),
    // a text field (its own press places the caret), a menu and a toolbar inside an editor's reach keep their own ways.
    private bool FocusesOnPress(int node) =>
        IsFocusable(node)
        && _editors[node] == null
        && !IsListRow(node)
        && !IsListContainer(node)
        && _nodes[node].Part == ControlPart.None
        && _nodes[node].MenuPart == MenuPart.None
        && RovingGroupOf(node) is var group
        && (group < 0 || _nodes[group].Roving is not (Roving.List or Roving.Grid));

    private void QuietFocus(int node)
    {
        SetFocus(node);
        if (_focused != node)
        {
            return;
        }

        _quietFocus = true;
        _pressFocus = true;
        SyncPaint(RingOwner(node), interaction: true);
        if (RevealGroupAt(node) is >= 0 and int group)
        {
            SyncReveals(group);
        }
    }

    public bool PointerDown(int hitVisualId, double now)
    {
        _now = now;
        LastCommands = 0;
        int target = FindUp(NodeOf(hitVisualId), pressable: true);
        _pressKeptFocus = false;
        if (KeepsFocusAbove(NodeOf(hitVisualId)))
        {
            _pressKeptFocus = _focused >= 0; // a toolbar: the editor keeps it
        }
        else if (HandlerAbove(NodeOf(hitVisualId), InputKind.Focus) >= 0)
        {
            FocusForPress(NodeOf(hitVisualId)); // a custom control takes the focus, quietly
        }
        else if (target >= 0 && FocusesOnPress(target))
        {
            QuietFocus(target); // as a browser does: Tab goes on from here, Escape from a dialog it opened comes back
        }
        else if (_focused >= 0)
        {
            SetFocus(-1); // pointer interaction hides the keyboard focus ring
        }

        PointerLed = true;
        _pressed = target;
        _shortcutContext = NodeOf(hitVisualId);
        if (target >= 0)
        {
            SyncInteraction(target);
        }

        return target >= 0;
    }

    /// <summary>Returns true and the element's message if the release completes a click.</summary>
    public bool PointerUp(int hitVisualId, double now, out TMsg message)
    {
        _now = now;
        LastCommands = 0;
        message = default;
        int pressed = _pressed;
        if (pressed < 0)
        {
            return false;
        }

        _pressed = -1;
        SyncInteraction(pressed);
        int over = NodeOf(hitVisualId);
        for (int node = over; node >= 0; node = _nodes[node].Parent)
        {
            if (node != pressed)
            {
                continue;
            }

            if (!_nodes[pressed].HasClick)
            {
                return false;
            }

            if (IsFieldClick(pressed))
            {
                return FieldClick(pressed, out message);
            }

            if (_selects[pressed] != null)
            {
                return SelectClick(pressed, out message);
            }

            PrepareClick(pressed);
            message = Click(pressed);
            return true;
        }

        return false;
    }

    /// <summary>How long the wheel rests before its next event starts a new run (<see cref="Wheel"/>), in seconds.
    /// </summary>
    public const double WheelLatchRest = 0.5;

    // The scroller the wheel's run began on, and when its last event came; -1 for none.
    private int _wheelLatch = -1;
    private long _wheelLatchKey;
    private double _wheelLast = double.NegativeInfinity;

    /// <summary>
    /// Scrolls the scroll containers at and above <paramref name="hitVisualId"/>: each takes the part of the delta
    /// along the axes it scrolls, nearest first, and the rest goes on to the ones around it. A touchpad's scroll down
    /// over a code block that scrolls sideways moves the page, and only its sideways part moves the block. A run of
    /// events less than <see cref="WheelLatchRest"/> apart stays on the scroller its first one moved while the
    /// pointer is in it, so a fling down a page isn't caught by a list inside it that comes under the pointer. Only
    /// sends commands: the render thread animates the offsets.
    /// </summary>
    public bool Wheel(int hitVisualId, float dx, float dy, double now)
    {
        _now = now;
        LastCommands = 0;
        int start = NodeOf(hitVisualId);
        bool latched = LatchedWheel(start, now, out int latch);
        _wheelLast = now;
        if (latched)
        {
            start = latch;
        }
        else
        {
            _wheelLatch = -1;
        }

        bool scrolled = false;
        for (int node = start; node >= 0 && (dx != 0 || dy != 0); node = _nodes[node].Parent)
        {
            // A disabled pane takes no input: the wheel goes on to what's around it.
            bool takesInput = !_nodes[node].Disabled && !_nodes[node].Inert;
            ScrollMode mode = takesInput ? _nodes[node].Layout.Scroll : ScrollMode.None;
            float scrollX = (mode & ScrollMode.Horizontal) != 0 ? dx : 0;
            float scrollY = (mode & ScrollMode.Vertical) != 0 ? dy : 0;
            // A plain wheel scrolls a sideways-only row (tabs) when nothing around it scrolls down.
            bool turnsSideways = mode == ScrollMode.Horizontal && dx == 0 && !ScrollsDownAbove(node);
            if (turnsSideways)
            {
                scrollX = dy;
            }

            // A popup (a menu, a dialog) is made in the page that opened it but isn't part of it: the wheel over
            // it stops at its edge rather than scrolling the page under it, and the popup away with the page.
            bool lastInPopup = _nodes[node].Overlay;
            if (scrollX == 0 && scrollY == 0)
            {
                if (lastInPopup)
                {
                    break;
                }

                continue;
            }

            Send(CompositorCommand.Scroll(node + 1, scrollX, scrollY, now));
            if (!scrolled && !latched)
            {
                _wheelLatch = node;
                _wheelLatchKey = _nodes[node].Key;
            }

            scrolled = true;
            if (turnsSideways || lastInPopup)
            {
                break;
            }

            if (scrollX != 0)
            {
                dx = 0;
            }

            if (scrollY != 0)
            {
                dy = 0;
            }
        }

        return scrolled;
    }

    // The scroller this event's run is latched to: its run hasn't rested, the scroller is still there (not a removed
    // one's slot taken by another element) and the pointer is still in it.
    private bool LatchedWheel(int hit, double now, out int latch)
    {
        latch = _wheelLatch;
        return latch >= 0
            && now - _wheelLast < WheelLatchRest
            && latch < _highWater
            && _nodes[latch].Alive
            && _nodes[latch].Key == _wheelLatchKey
            && _nodes[latch].Layout.Scroll != ScrollMode.None
            && hit >= 0
            && InsideOutOfNoPopup(hit, latch);
    }

    // Whether the element is the ancestor or inside it without leaving a popup on the way: a popup (a menu, a dialog)
    // made in a page is drawn over it and isn't part of it for the wheel.
    private bool InsideOutOfNoPopup(int node, int ancestor)
    {
        for (int index = node; index >= 0; index = _nodes[index].Parent)
        {
            if (index == ancestor)
            {
                return true;
            }

            if (_nodes[index].Overlay)
            {
                return false;
            }
        }

        return false;
    }

    // Whether a pane round the element scrolls down, within the popup it's in: the wheel stops at a popup's edge, so
    // the page that made it doesn't count.
    private bool ScrollsDownAbove(int node)
    {
        for (int at = node; at >= 0 && !_nodes[at].Overlay;)
        {
            at = _nodes[at].Parent;
            if (at >= 0 && (_nodes[at].Layout.Scroll & ScrollMode.Vertical) != 0)
            {
                return true;
            }
        }

        return false;
    }

    // Scrollbars and scrolling keys -------------------------------------------------------------

    private int _dragScroller = -1, _dragAxis;
    private float _dragGrab;          // pointer position minus the thumb's leading edge at grab time
    // Recorded and last sent drag offsets, in the document: a list laid out from an origin takes its own from them.
    private double _dragOffset, _dragSentOffset;
    private bool _dragPending;        // _dragOffset not sent yet
    private RectF _dragRect;          // the container's presented rect when the drag began
    private Matrix3x2 _dragToLocal = Matrix3x2.Identity; // window to the container's own space (its transforms)

    // What a scroller's bars stand for: its extent, or a list laid out from an origin's whole document.
    private static Vector2 DocumentExtent(ref Node node) =>
        node.SentDocExtent > 0 ? new Vector2(node.SentExtent.X, (float)node.SentDocExtent) : node.SentExtent;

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
        if (!FindBar(hitVisualId, x, y, snapshot, out BarHit bar))
        {
            return false;
        }

        int index = bar.Node;
        int axis = bar.Axis;
        RectF rect = bar.Rect;
        bool vertical = axis == 1;
        double scrolled = axis == 0 ? bar.Offset.X : _nodes[index].VOrigin + bar.Offset.Y;
        Scrollbars.Thumb(rect, bar.Extent, _nodes[index].Layout.Scrollbar, axis, scrolled, out RectF thumb);
        float pointer = vertical ? bar.At.Y : bar.At.X;
        float start = vertical ? thumb.Y : thumb.X;
        float length = vertical ? thumb.Height : thumb.Width;
        if (pointer >= start && pointer < start + length)
        {
            _dragScroller = index;
            _dragPending = false;
            _dragSentOffset = scrolled;
            _dragAxis = axis;
            _dragGrab = pointer - start;
            _dragRect = rect;
            _dragToLocal = bar.ToLocal;
            Send(CompositorCommand.ScrollTo(index + 1, float.NaN, float.NaN, ScrollToMode.Snap, now, dragging: true));
        }
        else
        {
            float page = (vertical ? rect.Height : rect.Width) * PageFraction;
            float delta = pointer < start ? -page : page;
            float byX = axis == 0 ? delta : float.NaN;
            float byY = axis == 1 ? delta : float.NaN;
            Send(CompositorCommand.ScrollTo(index + 1, byX, byY, ScrollToMode.AnimateBy, now));
        }

        return true;
    }

    // A scroller with Scrollbars(gutter: true) keeps its content out from under its bars: the widest a bar is drawn,
    // and the gap either side of it, goes on the padding of each scroll axis's bar side.
    private Vector2 AddScrollbarGutter(ref LayoutStyle layout)
    {
        if (layout.Scrollbar <= 0)
        {
            return default;
        }

        float widest = MathF.Max(layout.Scrollbar, _theme?.ScrollbarHoverThickness ?? 0);
        float gutter = widest + (2 * Scrollbars.Inset);
        float right = (layout.Scroll & ScrollMode.Vertical) != 0 ? gutter : 0;
        float bottom = (layout.Scroll & ScrollMode.Horizontal) != 0 ? gutter : 0;
        Edges padding = layout.Padding;
        layout.Padding = padding with { Right = padding.Right + right, Bottom = padding.Bottom + bottom };
        return new Vector2(right, bottom);
    }

    /// <summary>How the thumb widens and lights with the pointer over its bar, when the theme asks it to.</summary>
    public static readonly SpringSpec ScrollbarHoverSpring = new(0.18, 0);

    private int _barHovered = -1; // the scroller whose bar the pointer is over, -1 for none

    /// <summary>
    /// The scroller whose bar the pointer is over (its node), or -1; followed only when the theme widens or lights one.
    /// </summary>
    public int ScrollbarHovered => _barHovered;

    /// <summary>
    /// Whether the window point is on a scrollbar, where a press would take the bar rather than what's under it: the
    /// arrow shows there, not the I-beam of a text field or the hand of a link.
    /// </summary>
    public bool OverScrollbar(int hitVisualId, float x, float y, PresentationSnapshot snapshot) =>
        _dragScroller >= 0 || FindBar(hitVisualId, x, y, snapshot, out _);

    private bool BarHoverShows =>
        _theme is { } theme && (theme.ScrollbarHoverThickness > 0 || theme.ScrollbarHover.A > 0);

    /// <summary>
    /// Pointer moved, no thumb held: widens and lights the bar it's over, and lets go of the one it left, when the
    /// theme sets <see cref="Theme.ScrollbarHoverThickness"/> or <see cref="Theme.ScrollbarHover"/>. A held thumb
    /// stays lit until it's let go and the pointer moves off it.
    /// </summary>
    public void ScrollbarHover(int hitVisualId, float x, float y, PresentationSnapshot snapshot, double now)
    {
        if (!BarHoverShows || _dragScroller >= 0)
        {
            return;
        }

        int over = FindBar(hitVisualId, x, y, snapshot, out BarHit bar) ? bar.Node : -1;
        SetBarHovered(over, now);
    }

    /// <summary>The pointer left the window: the bar it was over goes back to rest.</summary>
    public void ScrollbarHoverLeave(double now)
    {
        if (_dragScroller < 0)
        {
            SetBarHovered(-1, now);
        }
    }

    private void SetBarHovered(int node, double now)
    {
        if (node == _barHovered)
        {
            return;
        }

        _now = now;
        float thickness = _theme?.ScrollbarHoverThickness ?? 0;
        if (_barHovered >= 0 && _barHovered < _nodes.Length)
        {
            var rest = new Vector4(0, thickness, 0, 0);
            int left = _barHovered + 1;
            Send(CompositorCommand.Animate(left, VisualProperty.ScrollbarHover, rest, ScrollbarHoverSpring, now));
        }

        _barHovered = node;
        if (node >= 0)
        {
            var over = new Vector4(1, thickness, 0, 0);
            Send(CompositorCommand.Animate(node + 1, VisualProperty.ScrollbarHover, over, ScrollbarHoverSpring, now));
        }
    }

    private struct BarHit
    {
        public int Node;
        public int Axis;
        public RectF Rect;
        public Vector2 Extent;
        public Vector2 At;
        public Vector2 Offset;
        public Matrix3x2 ToLocal;
    }

    // The bar under a window point: the innermost scroller showing one there, in its own coordinates. A bar takes the
    // pointer ScrollbarHitSlop either side of it, and as far in as the theme widens it on hover.
    private bool FindBar(int hitVisualId, float x, float y, PresentationSnapshot snapshot, out BarHit bar)
    {
        bar = default;
        float hoverThickness = _theme?.ScrollbarHoverThickness ?? 0;
        for (int index = NodeOf(hitVisualId); index >= 0; index = _nodes[index].Parent)
        {
            ref Node node = ref _nodes[index];
            bool takesInput = !node.Disabled && !node.Inert;
            bool scrolls = node.Layout.Scroll != ScrollMode.None && node.HasSentExtent;
            if (node.Layout.Scrollbar <= 0 || !scrolls || !takesInput)
            {
                continue;
            }

            if (!snapshot.TryGetBounds(index + 1, out RectF rect))
            {
                continue;
            }

            snapshot.TryGetScrollOffset(index + 1, out Vector2 offset);
            snapshot.TryGetToLocal(index + 1, out Matrix3x2 toLocal);
            Vector2 extent = DocumentExtent(ref node);
            // Each scroller converts the window point itself, through every transform above it.
            var at = Vector2.Transform(new Vector2(x, y), toLocal);
            bool bars = false;
            for (int axis = 1; axis >= 0; axis--)
            {
                if (!Scrollbars.Track(rect, extent, node.Layout.Scrollbar, axis, out RectF track))
                {
                    continue;
                }

                bars = true;
                // Widened on hover, the bar reaches further into the content, and so does where it takes the pointer.
                float grow = MathF.Max(0, hoverThickness - node.Layout.Scrollbar);
                float reach = grow + ScrollbarHitSlop;
                float across = reach + ScrollbarHitSlop;
                RectF hit = axis == 1
                    ? new RectF(track.X - reach, track.Y, track.Width + across, track.Height)
                    : new RectF(track.X, track.Y - reach, track.Width, track.Height + across);
                if (!hit.Contains(at.X, at.Y))
                {
                    continue;
                }

                bar = new BarHit
                {
                    Node = index,
                    Axis = axis,
                    Rect = rect,
                    Extent = extent,
                    At = at,
                    Offset = offset,
                    ToLocal = toLocal,
                };
                return true;
            }

            // The innermost container showing a bar owns the press; one with nothing to scroll shows none, and an
            // outer list's bar over it still takes the press.
            if (bars)
            {
                return false;
            }
        }

        return false;
    }

    /// <summary>
    /// Pointer moved: if a thumb is held, scrolls so the thumb follows the pointer. Returns true while dragging.
    /// </summary>
    public bool ScrollbarPointerMove(float x, float y, double now)
    {
        if (!ScrollbarDragTo(x, y))
        {
            return false;
        }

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
        if (_dragScroller < 0)
        {
            return false;
        }

        int node = _dragScroller;
        int modal = TopModal();
        bool underModal = modal >= 0 && !IsInside(node, modal);
        if (!_nodes[node].Alive || _nodes[node].Disabled || _nodes[node].Inert || underModal)
        {
            // Gone, turned off or under a modal opened while held: it takes no more of the drag, as it would take no
            // press.
            LetGoOfThumb(node);
            return false;
        }

        var at = Vector2.Transform(new Vector2(x, y), _dragToLocal);
        float pointer = (_dragAxis == 1 ? at.Y : at.X) - _dragGrab;
        double offset = Scrollbars.OffsetForThumb(
            _dragRect, DocumentExtent(ref _nodes[node]), _nodes[node].Layout.Scrollbar, _dragAxis, pointer);
        if (offset == _dragSentOffset)
        {
            return true;
        }

        _dragOffset = offset;
        _dragPending = true;
        // The app sets this offset, so it knows it before the compositor presents it. A virtualised list
        // takes it at once: if the drag crossed a page, VirtualWindowsStale turns true and the caller
        // re-renders the new rows before flushing, so the rows and the scroll land in one batch.
        // Waiting for the presented offset would show the jump a frame or more before the rows.
        if (_dragAxis == 1 && _nodes[node].Virtual)
        {
            _nodes[node].ScrollY = (float)(offset - _nodes[node].VOrigin);
            if (_nodes[node].VRows != null)
            {
                // Rows of their own heights are laid out around the row at the top: the row there now, which may be
                // out of the part laid out, or past the rows realised, is where the next layout puts them.
                Anchor(node);
            }
        }

        return true;
    }

    // The held thumb lets go where it is, its pane (if still there) left at the offset last sent.
    private void LetGoOfThumb(int node)
    {
        _dragScroller = -1;
        _dragPending = false;
        if (_nodes[node].Alive)
        {
            Send(CompositorCommand.ScrollTo(node + 1, float.NaN, float.NaN, ScrollToMode.Snap, _now));
        }
    }

    /// <summary>True if a thumb drag has moved since it was last flushed.</summary>
    public bool ScrollbarDragPending => _dragPending && _dragScroller >= 0;

    /// <summary>Sends the recorded thumb-drag offset to the compositor.</summary>
    public void FlushScrollbarDrag(double now)
    {
        _now = now;
        if (!_dragPending || _dragScroller < 0)
        {
            return;
        }

        _dragPending = false;
        int node = _dragScroller;
        _dragSentOffset = _dragOffset;
        // From the list's origin as it is now, which the rows sent with this may have just moved.
        float offsetX = _dragAxis == 0 ? (float)_dragOffset : float.NaN;
        float offsetY = _dragAxis == 1 ? (float)(_dragOffset - _nodes[node].VOrigin) : float.NaN;
        Send(CompositorCommand.ScrollTo(node + 1, offsetX, offsetY, ScrollToMode.Snap, now, dragging: true));
    }

    /// <summary>
    /// Stops the scroll containers at and above <paramref name="hitVisualId"/> where they're drawn now, their
    /// springs and any overscroll let go: a touch on a list still moving from a fling holds it there.
    /// </summary>
    public void HoldScroll(int hitVisualId, double now)
    {
        _now = now;
        LastCommands = 0;
        for (int node = NodeOf(hitVisualId); node >= 0; node = _nodes[node].Parent)
        {
            if (_nodes[node].Layout.Scroll != ScrollMode.None)
            {
                Send(CompositorCommand.ScrollTo(node + 1, 0, 0, ScrollToMode.Hold, now));
            }
        }
    }

    /// <summary>Ends a thumb drag. Returns true if one was in progress.</summary>
    public bool ScrollbarPointerUp(double now)
    {
        if (_dragScroller < 0)
        {
            return false;
        }

        _now = now;
        LastCommands = 0;
        FlushScrollbarDrag(now); // the last recorded position, if it was not sent yet
        int node = _dragScroller;
        _dragScroller = -1;
        if (_nodes[node].Alive)
        {
            Send(CompositorCommand.ScrollTo(node + 1, float.NaN, float.NaN, ScrollToMode.Snap, now));
        }

        return true;
    }

    /// <summary>
    /// PageUp/PageDown and track clicks move by this fraction of the viewport, keeping a little context.
    /// </summary>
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
        if (key is not (Keys.PageUp or Keys.PageDown or Keys.Home or Keys.End or Keys.Up or Keys.Down))
        {
            return false;
        }

        _now = now;
        LastCommands = 0;
        int scroller = ScrollerAbove(_focused);
        if (scroller < 0)
        {
            scroller = ScrollerAbove(NodeOf(hitVisualId));
        }

        if (scroller < 0)
        {
            for (int index = 0; index >= 0 && index < _highWater; index = NextPreOrder(index))
            {
                if (_nodes[index].Alive && (_nodes[index].Layout.Scroll & ScrollMode.Vertical) != 0)
                {
                    scroller = index;
                    break;
                }
            }
        }

        if (scroller < 0)
        {
            return false;
        }

        ref Node node = ref _nodes[scroller];
        if (key is Keys.Home or Keys.End && node.VRows is { Count: > 0 } rows && node.SentDocExtent > 0)
        {
            // The start or end of a document longer than the part laid out may be out of it: the next layout moves it.
            bool outside = key == Keys.Home ? node.VOrigin > 0 : node.VOrigin + node.SentExtent.Y < node.SentDocExtent;
            if (outside)
            {
                rows.ShowAtTop(key == Keys.Home ? 0 : rows.Count - 1);
                return true;
            }
        }

        float page = MathF.Max(LineStep, node.Rect.Height * PageFraction);
        int id = scroller + 1;
        switch (key)
        {
            case Keys.PageUp:
                Send(CompositorCommand.ScrollTo(id, float.NaN, -page, ScrollToMode.AnimateBy, now));
                break;
            case Keys.PageDown:
                Send(CompositorCommand.ScrollTo(id, float.NaN, page, ScrollToMode.AnimateBy, now));
                break;
            case Keys.Up:
                Send(CompositorCommand.ScrollTo(id, float.NaN, -LineStep, ScrollToMode.AnimateBy, now));
                break;
            case Keys.Down:
                Send(CompositorCommand.ScrollTo(id, float.NaN, LineStep, ScrollToMode.AnimateBy, now));
                break;
            case Keys.Home:
                Send(CompositorCommand.ScrollTo(id, float.NaN, 0, ScrollToMode.Animate, now));
                break;
            case Keys.End:
                Send(CompositorCommand.ScrollTo(id, float.NaN, float.MaxValue, ScrollToMode.Animate, now));
                break;
        }

        return true;
    }

    // Nearest vertically scrolling ancestor-or-self of node, or -1.
    private int ScrollerAbove(int node)
    {
        for (; node >= 0; node = _nodes[node].Parent)
        {
            if ((_nodes[node].Layout.Scroll & ScrollMode.Vertical) != 0)
            {
                return node;
            }
        }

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
        if (FocusedEditor != null)
        {
            SyncEditor(_focused);
        }
        else if (FocusedRich != null)
        {
            SyncRich(_focused);
        }
    }

    // Display text = text[..caret] + preedit + text[caret..] (see Ui.TextField); indices map across it.
    private static int ToDisplay(TextEditor editor, int index) =>
        editor.Preedit.IsEmpty || index <= editor.Caret ? index : index + editor.Preedit.Length;

    private static int FromDisplay(TextEditor editor, int index)
    {
        int preedit = editor.Preedit.Length;
        if (preedit == 0 || index <= editor.Caret)
        {
            return index;
        }

        return index <= editor.Caret + preedit ? editor.Caret : index - preedit;
    }

    private int DisplayCaret(int node)
    {
        TextEditor editor = _editors[node]!;
        if (_nodes[node].ShowsPlaceholder)
        {
            return 0;
        }

        return editor.Caret + (editor.Preedit.IsEmpty ? 0 : editor.PreeditCursor);
    }

    /// <summary>
    /// Keeps a field's caret in view (horizontal scroll of a single-line field), sends its glyphs, and
    /// while focused its caret, selection highlight and composition underline. Sends nothing unless
    /// the editor, its layout or its box changed.
    /// </summary>
    private void SyncEditor(int index)
    {
        ref Node node = ref _nodes[index];
        TextEditor? editor = _editors[index];
        TextLayout? layout = _texts[index];
        if (editor == null || layout == null || Shaper == null || !node.HasRect || !node.HasText)
        {
            SyncText(index);
            return;
        }

        ref LayoutStyle style = ref node.Layout;
        float contentW = MathF.Max(0, node.Rect.Width - style.Padding.Horizontal);
        float contentH = MathF.Max(0, node.Rect.Height - style.Padding.Vertical);
        float dy = layout.PlaceOffsetY(contentH);
        int caret = DisplayCaret(index);
        int line = layout.LineOf(caret);
        float caretX = layout.CaretX(caret, line) + layout.AlignOffset(line, contentW);

        float scroll = 0;
        if (!editor.Multiline)
        {
            scroll = node.EditScrollX;
            float caretW = 1 / PixelScale;
            if (caretX - scroll > contentW - caretW)
            {
                scroll = caretX - contentW + caretW;
            }

            if (caretX < scroll)
            {
                scroll = caretX;
            }

            // trailing spaces count
            scroll = Math.Clamp(scroll, 0, MathF.Max(0, MathF.Max(layout.Width, caretX) + caretW - contentW));
            scroll = PixelSnap.Round(scroll * PixelScale) / PixelScale;
        }

        node.EditScrollX = scroll;
        SyncText(index);
        SyncScroll(index);

        if (index != _focused)
        {
            return;
        }

        float originX = node.Rect.X + style.Padding.Left - node.SentRect.X - scroll;
        float originY = node.Rect.Y + style.Padding.Top - node.SentRect.Y + dy;
        var box = new Vector4(originX, originY, contentW, contentH);
        if (node.HasSentCaret
            && node.SentEditVersion == editor.Version
            && node.SentEditTextVersion == node.TextVersion
            && node.SentEditBox == box
            && node.SentCaretHidden == node.ReadOnly)
        {
            return;
        }

        float lineTop = 0, lineHeight = layout.LineHeight;
        if (line < layout.LineCount)
        {
            lineTop = layout.Lines[line].Top;
            lineHeight = layout.Lines[line].Height;
        }

        var caretRect = new Vector3(originX + caretX, originY + lineTop, lineHeight);
        // Also restarts the blink. A read-only field draws none, as nothing typed goes there: its caret still moves
        // with the keys, scrolling what's shown and ending a Shift selection, as in a browser's read-only field.
        float drawnHeight = node.ReadOnly ? 0 : caretRect.Z;
        Send(CompositorCommand.Caret(index + 1, caretRect.X, caretRect.Y, drawnHeight, _now));
        Send(CompositorCommand.ClearDecorations(index + 1, _now));
        if (!editor.Preedit.IsEmpty)
        {
            int start = editor.Caret;
            int end = start + editor.Preedit.Length;
            AddRanges(index, layout, start, end, originX, originY, contentW, CommandKind.Underline);
        }
        else if (editor.HasSelection && !node.ShowsPlaceholder)
        {
            AddRanges(
                index,
                layout,
                editor.SelectionStart,
                editor.SelectionEnd,
                originX,
                originY,
                contentW,
                CommandKind.Highlight);
        }

        // Keep the caret visible: in the field itself once its height is bounded, else in a scroll container round it.
        if (editor.Multiline && !_holdReveal && (!node.HasSentCaret || node.SentCaret != caretRect))
        {
            for (int scroller = index; scroller >= 0; scroller = _nodes[scroller].Parent)
            {
                if (_nodes[scroller].Layout.Scroll == ScrollMode.None)
                {
                    continue;
                }

                RectF origin = _nodes[scroller].Rect;
                float x = node.SentRect.X + caretRect.X - origin.X, y = node.SentRect.Y + caretRect.Y - origin.Y;
                var shown = new RectF(x - 4, y - 4, 8, lineHeight + 8);
                if (scroller == index)
                {
                    // In the field itself, with its padding round it: not under its line numbers or a bar, and its
                    // first line shown is scrolled to the top.
                    shown = new RectF(
                        x - style.Padding.Left,
                        y - style.Padding.Top,
                        style.Padding.Horizontal,
                        lineHeight + style.Padding.Vertical);
                }

                Send(CompositorCommand.Reveal(scroller + 1, shown, _now));
                break;
            }
        }

        node.HasSentCaret = true;
        node.SentCaret = caretRect;
        node.SentCaretHidden = node.ReadOnly;
        node.SentInputAnchor = caretRect;
        if (!editor.Preedit.IsEmpty)
        {
            node.SentInputAnchor = CaretPlace(layout, editor.Caret, originX, originY, contentW);
        }

        node.SentEditVersion = editor.Version;
        node.SentEditTextVersion = node.TextVersion;
        node.SentEditBox = box;
    }

    // Where display index at sits, from origin: its x and its line's top and height.
    private static Vector3 CaretPlace(TextLayout layout, int at, float originX, float originY, float width)
    {
        int line = layout.LineOf(at);
        float x = layout.CaretX(at, line) + layout.AlignOffset(line, width);
        float top = 0;
        float height = layout.LineHeight;
        if (line < layout.LineCount)
        {
            top = layout.Lines[line].Top;
            height = layout.Lines[line].Height;
        }

        return new Vector3(originX + x, originY + top, height);
    }

    // One rect per visual line that [start, end) (display indices) covers.
    private void AddRanges(
        int node,
        TextLayout layout,
        int start,
        int end,
        float originX,
        float originY,
        float contentW,
        CommandKind kind)
    {
        ReadOnlySpan<TextLine> lines = layout.Lines;
        float pixel = 1 / PixelScale;
        for (int i = 0; i < lines.Length; i++)
        {
            ref readonly TextLine line = ref lines[i];
            float lineHeight = line.Height, top = line.Top;
            if (end < line.CharStart || start > line.CharEnd || (start == end))
            {
                continue;
            }

            if (end == line.CharStart && i > 0)
            {
                continue; // ends at the start of this line: nothing on it
            }

            int pieceStart = Math.Max(start, line.CharStart), pieceEnd = Math.Min(end, line.CharEnd);
            float align = layout.AlignOffset(i, contentW);
            float x0 = layout.CaretX(pieceStart, i) + align, x1 = layout.CaretX(pieceEnd, i) + align;
            if (x1 < x0)
            {
                (x0, x1) = (x1, x0); // right-to-left text runs the other way
            }
            // A selection running past the line's end (its newline or wrap) shows a sliver there.
            if (kind == CommandKind.Highlight && end > line.CharEnd)
            {
                x1 += MathF.Max(4, lineHeight * 0.25f);
            }

            if (x1 <= x0)
            {
                continue;
            }

            RectF rect;
            if (kind == CommandKind.Underline)
            {
                // Two pixels and 8% of the line's height (on whole pixels) above the line's foot.
                float lift = PixelSnap.Round(lineHeight * 0.08f * PixelScale) / PixelScale;
                float underlineTop = originY + top + lineHeight - (2 * pixel) - lift;
                float thickness = MathF.Max(1, MathF.Round(PixelScale)) / PixelScale;
                rect = new RectF(originX + x0, underlineTop, x1 - x0, thickness);
            }
            else
            {
                rect = new RectF(originX + x0, originY + top, x1 - x0, lineHeight);
            }

            Send(CompositorCommand.Decoration(node + 1, kind, rect, _now));
        }
    }

    // Nearest text field at or above node, or -1.
    private int EditorAbove(int node)
    {
        for (; node >= 0; node = _nodes[node].Parent)
        {
            if (_editors[node] != null)
            {
                return _nodes[node].Disabled ? -1 : node;
            }
        }

        return -1;
    }

    // Caret index (editor coordinates) under a window point, using the field's presented position.
    private int EditorIndexAt(int index, float x, float y, PresentationSnapshot? snapshot)
    {
        ref Node node = ref _nodes[index];
        TextEditor editor = _editors[index]!;
        TextLayout? layout = _texts[index];
        if (layout == null || node.ShowsPlaceholder)
        {
            return 0;
        }

        RectF rect = snapshot != null && snapshot.TryGetBounds(index + 1, out RectF presented)
            ? presented
            : node.SentRect;
        if (snapshot != null && snapshot.TryMapToLocal(index + 1, x, y, out Vector2 at))
        {
            (x, y) = (at.X, at.Y);
        }

        ref LayoutStyle style = ref node.Layout;
        float dy = layout.PlaceOffsetY(MathF.Max(0, node.Rect.Height - style.Padding.Vertical));
        float localX = x - rect.X - style.Padding.Left + node.EditScrollX;
        float localY = y - rect.Y - style.Padding.Top - dy;
        if (style.Scroll != ScrollMode.None
            && snapshot != null
            && snapshot.TryGetScrollOffset(index + 1, out Vector2 scrolled))
        {
            localX += scrolled.X;
            localY += scrolled.Y;
        }

        int line = layout.LineAt(localY);
        float contentWidth = MathF.Max(0, node.Rect.Width - style.Padding.Horizontal);
        return FromDisplay(editor, layout.HitTestLine(line, localX - layout.AlignOffset(line, contentWidth)));
    }

    /// <summary>
    /// Pointer pressed over <paramref name="hitVisualId"/>: inside a text field it focuses the field and
    /// places the caret (Shift extends the selection, a double click selects a word, a triple click the line in a
    /// multiline field and everything in a single-line one); holding and dragging then extends the selection, by lines
    /// after a triple click. Returns true if a field took the press.
    /// </summary>
    public bool EditorPointerDown(
        int hitVisualId,
        float x,
        float y,
        int clicks,
        KeyModifiers modifiers,
        PresentationSnapshot? snapshot,
        double now)
    {
        _now = now;
        LastCommands = 0;
        int node = EditorAbove(NodeOf(hitVisualId));
        if (node < 0 && RichPointerDown(NodeOf(hitVisualId), x, y, clicks, modifiers, snapshot))
        {
            return true;
        }

        if (node < 0)
        {
            return SelectionPointerDown(hitVisualId, x, y, clicks, modifiers, snapshot);
        }

        ClearTextSelection();
        TextEditor editor = _editors[node]!;
        // A press is where the pointer is, in view: nothing scrolls to the caret, neither where focus finds it (the
        // end of a document just set) nor where the press puts it (after a line's break, on a line out of view).
        _holdReveal = true;
        SetFocus(node);
        int index = EditorIndexAt(node, x, y, snapshot);
        _selectingLines = false;
        if (clicks >= 3 && editor.Multiline && !_nodes[node].Masked)
        {
            // The line, through its line break, as code editors do; dragging on takes whole lines.
            (int start, int end) = LineAround(editor.Text, index);
            editor.Select(start, end);
            _lineAnchor = (start, end);
            _selectingLines = true;
            _selecting = node;
        }
        else if (clicks >= 3)
        {
            editor.SelectAll();
        }
        else if (clicks == 2)
        {
            if (_nodes[node].Masked)
            {
                editor.SelectAll(); // the dots are one word
            }
            else
            {
                editor.SelectWord(index);
            }
        }
        else
        {
            editor.MoveTo(index, extend: (modifiers & KeyModifiers.Shift) != 0);
            _selecting = node;
        }

        _stickyX = float.NaN;
        SyncEditor(node);
        _holdReveal = false;
        return true;
    }

    // A triple click's drag: it extends by whole lines from the line it began on, (start, end) of it.
    private bool _selectingLines;
    private (int Start, int End) _lineAnchor;

    // The next sync of a field's caret doesn't scroll to it.
    private bool _holdReveal;

    // The line of text round an index: from just after the line break before it to just after the one ending it, or
    // to the text's end on the last line.
    private static (int Start, int End) LineAround(ReadOnlySpan<char> text, int index)
    {
        index = Math.Clamp(index, 0, text.Length);
        int start = index == 0 ? 0 : text[..index].LastIndexOf('\n') + 1;
        int end = text[index..].IndexOf('\n');
        return (start, end < 0 ? text.Length : index + end + 1);
    }

    /// <summary>
    /// While a press that began in a field is held, extends its selection to the pointer. Returns true while selecting.
    /// </summary>
    public bool EditorPointerMove(float x, float y, PresentationSnapshot? snapshot, double now)
    {
        _now = now;
        int node = _selecting;
        if (node < 0 && _richSelecting >= 0)
        {
            return RichPointerMove(x, y, snapshot);
        }

        if (node < 0)
        {
            if (!_selDragging)
            {
                return false;
            }

            LastCommands = 0;
            return SelectionPointerMove(x, y, snapshot);
        }

        if (!_nodes[node].Alive || _editors[node] == null)
        {
            _selecting = -1;
            return false;
        }

        LastCommands = 0;
        TextEditor editor = _editors[node]!;
        int index = EditorIndexAt(node, x, y, snapshot);
        if (_selectingLines)
        {
            // Whole lines: from the first line's start down to the pointer's line's end, or up to its start.
            (int start, int end) = LineAround(editor.Text, index);
            if (start >= _lineAnchor.Start)
            {
                editor.Select(_lineAnchor.Start, end);
            }
            else
            {
                editor.Select(_lineAnchor.End, start);
            }
        }
        else
        {
            editor.MoveTo(index, extend: true);
        }

        SyncEditor(node);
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

        if (_selecting < 0)
        {
            return SelectionPointerUp();
        }

        _selecting = -1;
        return true;
    }

    /// <summary>
    /// A key pressed while a text field has focus: caret movement, selection, deletion, clipboard
    /// (through <paramref name="host"/>), undo/redo; Escape leaves the field. Printable keys are
    /// swallowed (their characters arrive as <see cref="PlatformEventKind.TextInput"/>). Returns
    /// <see cref="EditResult.TextChanged"/> when the field must be re-rendered.
    /// </summary>
    public EditResult EditorKey(in PlatformEvent keyEvent, ITextInputHost? host, double now)
    {
        EditResult result = EditorKeyCore(in keyEvent, host, now);
        if (result == EditResult.TextChanged)
        {
            _typed = true;
        }

        return result;
    }

    private EditResult EditorKeyCore(in PlatformEvent keyEvent, ITextInputHost? host, double now)
    {
        _now = now;
        // A chord with Alt is no edit (a word goes by Ctrl, or Command on a Mac): it goes on to the field's own keys
        // and the window's shortcuts, Alt+Up to the app and not the caret. Ctrl+Alt is AltGr typing on Windows, which
        // comes as text.
        if ((keyEvent.Modifiers & KeyModifiers.Alt) != 0 && (FocusedEditor != null || FocusedRich != null))
        {
            return EditResult.None;
        }

        TextEditor? editor = FocusedEditor;
        if (editor == null && FocusedRich != null)
        {
            return keyEvent.Kind == PlatformEventKind.KeyDown ? RichKey(in keyEvent, host) : EditResult.None;
        }

        if (editor == null)
        {
            if (keyEvent.Kind != PlatformEventKind.KeyDown)
            {
                return EditResult.None;
            }

            LastCommands = 0;
            return SelectionKey(in keyEvent, host);
        }

        LastCommands = 0;
        int node = _focused;
        bool shift = (keyEvent.Modifiers & KeyModifiers.Shift) != 0;
        bool ctrl = (keyEvent.Modifiers & (KeyModifiers.Ctrl | KeyModifiers.Meta)) != 0;
        int textVersion = editor.TextVersion;
        bool vertical = false;
        switch (keyEvent.Key)
        {
            case Keys.Left:
            case Keys.Right:
                {
                    // In a right-to-left paragraph Left moves forward through the text (towards its end).
                    bool forward = keyEvent.Key == Keys.Right;
                    if (_texts[node] is { LineCount: > 0 } bidi && bidi.Lines[bidi.LineOf(DisplayCaret(node))].Rtl)
                    {
                        forward = !forward;
                    }

                    if (ctrl && _nodes[node].Masked)
                    {
                        // words would show through the dots
                        editor.Move(forward ? CaretMove.End : CaretMove.Start, shift);
                    }
                    else
                    {
                        CaretMove move = (forward, ctrl) switch
                        {
                            (true, true) => CaretMove.WordRight,
                            (true, false) => CaretMove.Right,
                            (false, true) => CaretMove.WordLeft,
                            (false, false) => CaretMove.Left,
                        };
                        editor.Move(move, shift);
                    }

                    break;
                }
            case Keys.Home:
            case Keys.End:
                {
                    bool home = keyEvent.Key == Keys.Home;
                    if (ctrl || !editor.Multiline || _texts[node] is not { } layout)
                    {
                        editor.Move(home ? CaretMove.Start : CaretMove.End, shift);
                        break;
                    }

                    TextLine line = layout.Lines[layout.LineOf(DisplayCaret(node))];
                    editor.MoveTo(FromDisplay(editor, home ? line.CharStart : line.CharEnd), shift);
                    break;
                }
            case Keys.Up:
            case Keys.Down:
                {
                    bool up = keyEvent.Key == Keys.Up;
                    // A one-line field with its own OnKey sees Up and Down (a search field moving through its results);
                    // one without takes the caret to the start or end.
                    // So does one offering suggestions, its list moving instead of its caret.
                    if ((!editor.Multiline || editor.Suggesting)
                        && !shift
                        && TakesKey(node, keyEvent.Key))
                    {
                        return EditResult.None;
                    }

                    if (!editor.Multiline || _texts[node] is not { } layout)
                    {
                        editor.Move(up ? CaretMove.Start : CaretMove.End, shift);
                        break;
                    }

                    int caret = DisplayCaret(node), line = layout.LineOf(caret);
                    float width = MathF.Max(0, _nodes[node].Rect.Width - _nodes[node].Layout.Padding.Horizontal);
                    if (float.IsNaN(_stickyX))
                    {
                        _stickyX = layout.CaretX(caret, line) + layout.AlignOffset(line, width);
                    }

                    int target = line + (up ? -1 : 1);
                    if (target < 0)
                    {
                        editor.Move(CaretMove.Start, shift);
                    }
                    else if (target >= layout.LineCount)
                    {
                        editor.Move(CaretMove.End, shift);
                    }
                    else
                    {
                        float lineX = _stickyX - layout.AlignOffset(target, width);
                        editor.MoveTo(FromDisplay(editor, layout.HitTestLine(target, lineX)), shift);
                    }

                    vertical = true;
                    break;
                }
            case Keys.Backspace:
                editor.DeleteBackward(word: ctrl && !_nodes[node].Masked);
                break;
            case Keys.Delete:
                editor.DeleteForward(word: ctrl && !_nodes[node].Masked);
                break;
            case Keys.Enter:
            case Keys.KeypadEnter:
                // The app's to handle: submit, or pick the suggestion.
                if (!editor.Multiline || editor.EnterSends && !shift || editor.Suggesting)
                {
                    return EditResult.None;
                }

                editor.Insert("\n");
                break;
            case Keys.Escape:
                // A field binding Escape runs its command; a search field with text clears it, as an edit the
                // page's OnChange hears; any other leaves the field.
                if (TakesKey(node, Keys.Escape))
                {
                    return EditResult.None;
                }

                if (editor.Text.Length > 0 && _nodes[node].Parent is >= 0 and int box
                    && _nodes[box].Part == ControlPart.SearchBox)
                {
                    editor.SelectAll();
                    editor.DeleteBackward(word: false);
                    break;
                }

                if (InDismissible(node))
                {
                    return EditResult.None; // closes the dialog or popup it is in
                }

                SetFocus(-1);
                return EditResult.Handled;
            case Keys.Tab:
            case Keys.PageUp:
            case Keys.PageDown:
                return EditResult.None;
            case 'a' when ctrl:
                editor.SelectAll();
                break;
            case 'c' when ctrl:
                if (editor.HasSelection && !_nodes[node].Masked)
                {
                    host?.SetClipboardText(editor.SelectedText); // a password isn't copied
                }

                break;
            case 'x' when ctrl:
                if (editor.HasSelection && !_nodes[node].Masked)
                {
                    host?.SetClipboardText(editor.SelectedText);
                    editor.DeleteBackward();
                }

                break;
            case 'v' when ctrl:
                if (host != null)
                {
                    int length = host.GetClipboardText(ref _clipboard);
                    length = TextEditor.NormalizeNewlines(_clipboard.AsSpan(0, length));
                    if (length > 0 && !ChipText(_clipboard.AsSpan(0, length)))
                    {
                        editor.Insert(_clipboard.AsSpan(0, length));
                    }
                }

                break;
            case 'z' when ctrl:
                if (shift)
                {
                    editor.Redo();
                }
                else
                {
                    editor.Undo();
                }

                break;
            case 'y' when ctrl:
                editor.Redo();
                break;
            default:
                // Other shortcuts belong to the app; plain keys type (their text comes separately).
                if (ctrl || (keyEvent.Modifiers & KeyModifiers.Alt) != 0 || (keyEvent.Key & (1 << 30)) != 0)
                {
                    return EditResult.None;
                }

                return EditResult.Handled;
        }

        if (!vertical)
        {
            _stickyX = float.NaN;
        }

        if (editor.TextVersion != textVersion)
        {
            ComboEdited();
            return EditResult.TextChanged;
        }

        SyncEditor(node);
        return EditResult.Handled;
    }

    private char[] _clipboard = new char[256];

    /// <summary>
    /// <see cref="PlatformEventKind.TextInput"/> (committed text: typed over the selection) or
    /// <see cref="PlatformEventKind.TextEditing"/> (the IME's composition) for the focused field.
    /// </summary>
    public EditResult EditorText(in PlatformEvent textEvent, double now)
    {
        EditResult result = EditorTextCore(in textEvent, now);
        if (result == EditResult.TextChanged)
        {
            _typed = true;
        }

        return result;
    }

    private EditResult EditorTextCore(in PlatformEvent textEvent, double now)
    {
        TextEditor? editor = FocusedEditor;
        if (editor == null && FocusedRich != null)
        {
            _now = now;
            LastCommands = 0;
            return RichText(in textEvent);
        }

        if (editor == null)
        {
            return EditResult.None;
        }

        _now = now;
        LastCommands = 0;
        _stickyX = float.NaN;
        if (textEvent.Kind == PlatformEventKind.TextEditing)
        {
            int version = editor.Version;
            editor.SetPreedit(PlatformEvent.GetText(in textEvent), textEvent.EditCursor);
            return editor.Version != version ? EditResult.TextChanged : EditResult.Handled;
        }

        if (textEvent.Kind != PlatformEventKind.TextInput)
        {
            return EditResult.None;
        }

        if (!editor.Preedit.IsEmpty)
        {
            editor.SetPreedit(default, 0);
        }

        if (ChipText(PlatformEvent.GetText(in textEvent)))
        {
            return EditResult.TextChanged;
        }

        editor.Insert(PlatformEvent.GetText(in textEvent));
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
        if (FocusedRich != null)
        {
            return RichInputArea(snapshot, out area, out caretX);
        }

        if (FocusedEditor == null || !_nodes[_focused].HasSentCaret)
        {
            return false;
        }

        ref Node node = ref _nodes[_focused];
        RectF rect = snapshot != null && snapshot.TryGetBounds(_focused + 1, out RectF presented)
            ? presented
            : node.SentRect;
        Vector3 anchor = node.SentInputAnchor;
        area = new RectF(rect.X, rect.Y + anchor.Y, rect.Width, anchor.Z);
        caretX = Math.Clamp(anchor.X, 0, rect.Width);
        return true;
    }

    // Popups ---------------------------------------------------------------------------------------

    /// <summary>Gap between a popup and its anchor, and the least distance it keeps from the window edge.</summary>
    public const float PopupGap = 4;

    // A tooltip on an element taller than this goes just below the pointer, PointerReach under where it rested (a
    // cursor's height, so the bubble doesn't cover what the pointer is on), not under the element's bottom edge.
    internal const float TallTooltipAnchor = 48;
    internal const float PointerReach = 20;

    /// <summary>The least distance a dialog keeps from the window's edge.</summary>
    public const float DialogMargin = 24;

    private void ArrangeOverlays()
    {
        for (int i = 0; i < _overlayCount; i++)
        {
            int overlay = _overlays[i];
            if (_nodes[overlay].Alive)
            {
                Arrange(overlay, PlaceOverlay(overlay));
            }
        }
    }

    // Offset the compositor adds to visuals clipped by node clip: its own presented displacement minus its
    // scroll offset (both from the last presented frame). Zero without a snapshot or a clip ancestor.
    private Vector2 PresentedShift(int clip)
    {
        if (clip < 0 || Snapshot == null || !Snapshot.TryGetBounds(clip + 1, out RectF presented))
        {
            return default;
        }

        Vector2 shift = new(presented.X - _nodes[clip].SentRect.X, presented.Y - _nodes[clip].SentRect.Y);
        if (_nodes[clip].Layout.Scroll != ScrollMode.None && Snapshot.TryGetScrollOffset(clip + 1, out Vector2 scroll))
        {
            shift -= scroll;
        }

        return shift;
    }

    // Window-space placement against the anchor's on-screen rect, converted back into the popup's own
    // scroll context (it moves with its clip ancestor's scrolling, like the anchor does).
    private RectF PlaceOverlay(int overlay)
    {
        ref Node node = ref _nodes[overlay];
        if (node.Scrim || node.Modal)
        {
            // A scrim covers the window; a dialog sits in its middle, kept DialogMargin from the edges.
            RectF screen = _nodes[0].Rect;
            RectF rect = screen;
            if (node.Modal)
            {
                float dialogWidth = MathF.Min(node.Measured.X, MathF.Max(0, screen.Width - (2 * DialogMargin)));
                float dialogHeight = MathF.Min(node.Measured.Y, MathF.Max(0, screen.Height - (2 * DialogMargin)));
                float top = node.DialogTop > 0
                    ? MathF.Min(node.DialogTop, MathF.Max(DialogMargin, screen.Height - DialogMargin - dialogHeight))
                    : (screen.Height - dialogHeight) / 2;
                float left = MathF.Round(screen.X + ((screen.Width - dialogWidth) / 2));
                rect = new RectF(left, MathF.Round(screen.Y + top), dialogWidth, dialogHeight);
            }

            Vector2 at = PresentedShift(node.SentClip);
            return new RectF(rect.X - at.X, rect.Y - at.Y, rect.Width, rect.Height);
        }

        if (node.InWindow)
        {
            // In the window's corner its pin names, moved by the pin's offset: Pin(Align.End, Align.Start, 0, 96) is
            // the top right, under 96 px of title bar and toolbar.
            float margin = node.WindowMargin;
            RectF win0 = _nodes[0].Rect;
            ref LayoutStyle layout = ref node.Layout;
            float roomX = win0.Width - (2 * margin) - MathF.Abs(layout.Offset.X);
            float roomY = win0.Height - (2 * margin) - MathF.Abs(layout.Offset.Y);
            float pinnedWidth = MathF.Min(node.Measured.X, MathF.Max(0, roomX));
            float pinnedHeight = MathF.Min(node.Measured.Y, MathF.Max(0, roomY));
            float left = layout.PinX switch
            {
                Align.Start => win0.X + margin,
                Align.Center => win0.X + ((win0.Width - pinnedWidth) / 2),
                _ => win0.Right - margin - pinnedWidth,
            };
            float top = layout.PinY switch
            {
                Align.Start => win0.Y + margin,
                Align.Center => win0.Y + ((win0.Height - pinnedHeight) / 2),
                _ => win0.Bottom - margin - pinnedHeight,
            };
            Vector2 at = PresentedShift(node.SentClip);
            return new RectF(left + layout.Offset.X - at.X, top + layout.Offset.Y - at.Y, pinnedWidth, pinnedHeight);
        }

        RectF anchorRect;
        float gap = PopupGap;
        const float Margin = PopupGap;
        if (node.HasPoint)
        {
            // already in window space; opens right at the point
            anchorRect = new RectF(node.Point.X, node.Point.Y, 0, 0);
            gap = 0;
        }
        else
        {
            int anchor = node.AnchorNode >= 0 && _nodes[node.AnchorNode].Alive ? node.AnchorNode : node.Parent;
            Vector2 anchorShift = PresentedShift(_nodes[anchor].SentClip);
            anchorRect = _nodes[anchor].Rect;
            anchorRect = new RectF(
                anchorRect.X + anchorShift.X,
                anchorRect.Y + anchorShift.Y,
                anchorRect.Width,
                anchorRect.Height);
        }

        RectF win = _nodes[0].Rect;

        float width = node.Measured.X, height = node.Measured.Y;
        if (node.Follow)
        {
            // A drag preview stays under the pointer: kept inside the window, never flipped to the other side.
            float followX = MathF.Max(win.X, MathF.Min(anchorRect.X, win.Right - width));
            float followY = MathF.Max(win.Y, MathF.Min(anchorRect.Y, win.Bottom - height));
            // On whole device pixels: at a fraction, each line of text and each icon inside snapped to pixels on its
            // own, at different moments, and they stepped a pixel against each other and the card's edges as it moved.
            Vector2 shift = PresentedShift(node.SentClip);
            float pixelScale = PixelScale;
            float snappedX = PixelSnap.Round((followX - shift.X) * pixelScale) / pixelScale;
            float snappedY = PixelSnap.Round((followY - shift.Y) * pixelScale) / pixelScale;
            return new RectF(snappedX, snappedY, width, height);
        }

        if (node.MatchAnchorWidth)
        {
            width = MathF.Max(width, anchorRect.Width);
        }

        if (node.HasPointer && anchorRect.Height > TallTooltipAnchor)
        {
            // A tooltip on a tall element, a card or a pane: below the pointer, as a browser places a title, rather
            // than under the element's bottom edge far from it.
            float bottom = MathF.Min(anchorRect.Bottom, node.Pointer.Y + PointerReach);
            anchorRect = new RectF(anchorRect.X, anchorRect.Y, anchorRect.Width, MathF.Max(0, bottom - anchorRect.Y));
        }

        width = MathF.Min(width, MathF.Max(0, win.Width - (2 * Margin)));
        float x, y;
        float roomBelow = win.Bottom - Margin - anchorRect.Y, roomAbove = anchorRect.Y - (win.Y + Margin);
        if (node.HasPoint && node.Placement is PopupPlacement.Below or PopupPlacement.BelowEnd
            && height > roomBelow && height > roomAbove)
        {
            // Opened at a point, as a context menu, with room for it on neither side: moved up from the point as far
            // as it must to fit, as a desktop's menus are, rather than cut short at the window's bottom.
            height = MathF.Min(height, MathF.Max(0, win.Height - (2 * Margin)));
            y = MathF.Max(win.Y + Margin, win.Bottom - Margin - height);
            float start = node.Placement == PopupPlacement.BelowEnd ? anchorRect.X - width : anchorRect.X;
            x = MathF.Max(win.X + Margin, MathF.Min(start, win.Right - Margin - width));
        }
        else if (node.Placement is PopupPlacement.Below or PopupPlacement.Above or PopupPlacement.BelowEnd
            or PopupPlacement.AboveEnd)
        {
            float below = win.Bottom - Margin - (anchorRect.Bottom + gap);
            float above = anchorRect.Y - gap - (win.Y + Margin);
            bool down = node.Placement is PopupPlacement.Below or PopupPlacement.BelowEnd
                ? height <= below || below >= above
                : !(height <= above || above >= below);
            height = MathF.Min(height, MathF.Max(0, down ? below : above));
            y = down ? anchorRect.Bottom + gap : anchorRect.Y - gap - height;
            // Its start on the anchor's, or its end on the anchor's end; either way kept in the window.
            bool atEnd = node.Placement is PopupPlacement.BelowEnd or PopupPlacement.AboveEnd;
            float start = atEnd ? anchorRect.Right - width : anchorRect.X;
            if (node.HasPointer)
            {
                // A tooltip: its left edge at the pointer where it rests, as a browser's title and the system's
                // tooltips, so a wide row's isn't far off at the row's left edge.
                start = node.Pointer.X;
            }

            x = MathF.Max(win.X + Margin, MathF.Min(start, win.Right - Margin - width));
        }
        else
        {
            height = MathF.Min(height, MathF.Max(0, win.Height - (2 * Margin)));
            float right = win.Right - Margin - (anchorRect.Right + gap), left = anchorRect.X - gap - (win.X + Margin);
            bool toRight = node.Placement == PopupPlacement.Right
                ? width <= right || right >= left
                : !(width <= left || left >= right);
            if (width > right && width > left)
            {
                // Room on neither side, as a submenu of a menu in a narrow window: laid over the anchor against the
                // window's edge on the side with more room, whole, rather than cut to the room on that side.
                x = toRight ? win.Right - Margin - width : win.X + Margin;
                x = MathF.Max(win.X + Margin, x);
            }
            else
            {
                width = MathF.Min(width, MathF.Max(0, toRight ? right : left));
                x = toRight ? anchorRect.Right + gap : anchorRect.X - gap - width;
            }

            y = MathF.Max(win.Y + Margin, MathF.Min(anchorRect.Y, win.Bottom - Margin - height));
        }

        Vector2 own = PresentedShift(node.SentClip);
        return new RectF(x - own.X, y - own.Y, width, height);
    }

    // An open popup that holds the keyboard: one with OnDismiss (a menu), or a dialog.
    private bool HoldsKeys(int overlay) =>
        _nodes[overlay].Alive
        && _nodes[overlay].Overlay
        && (_nodes[overlay].HasDismiss || _nodes[overlay].Modal);

    private int TopDismissible()
    {
        for (int i = _overlayCount - 1; i >= 0; i--)
        {
            int overlay = _overlays[i];
            if (HoldsKeys(overlay))
            {
                return overlay;
            }
        }

        return -1;
    }

    // True when node is in the top dialog or popup: Escape there closes that, not only the field.
    private bool InDismissible(int node)
    {
        int top = TopDismissible();
        return top >= 0 && IsInside(node, top);
    }

    // The top-most open dialog, or -1.
    private int TopModal()
    {
        for (int i = _overlayCount - 1; i >= 0; i--)
        {
            int overlay = _overlays[i];
            if (_nodes[overlay].Alive && _nodes[overlay].Modal)
            {
                return overlay;
            }
        }

        return -1;
    }

    /// <summary>Visual id of the top-most open popup that has <c>OnDismiss</c>, or a dialog; -1 if none.</summary>
    public int TopPopupVisualId
    {
        get
        {
            int overlay = TopDismissible();
            return overlay < 0 ? -1 : overlay + 1;
        }
    }

    /// <summary>
    /// True while a dialog is open and <paramref name="hitVisualId"/> is outside it: the input goes nowhere.
    /// </summary>
    public bool ModalBlocks(int hitVisualId) => BehindModal(NodeOf(hitVisualId), TopModal());

    /// <summary>
    /// True while a dialog is open and <paramref name="hitVisualId"/> is outside it, the window's own parts too: what
    /// the app does there (its menu on its title bar) waits for the dialog.
    /// </summary>
    public bool UnderModal(int hitVisualId)
    {
        int modal = TopModal();
        return modal >= 0 && !IsInside(NodeOf(hitVisualId), modal);
    }

    // Whether a dialog is open and this element is outside it, so input to it goes nowhere. What the app marked as
    // the window's own, a press that moves it or a caption button, still works, as a system frame does over a dialog.
    private bool BehindModal(int node, int modal) => modal >= 0 && !IsInside(node, modal) && !IsWindowControl(node);

    // Whether the element is a caption button (or a part of one), or a press on it moves the window (WindowDrag()).
    private bool IsWindowControl(int node)
    {
        for (int index = node; index >= 0; index = _nodes[index].Parent)
        {
            if (_nodes[index].WindowPart > WindowPart.TitleBar)
            {
                return true;
            }

            if (_nodes[index].WindowPart == WindowPart.TitleBar)
            {
                break;
            }
        }

        return WindowPartOf(node) == WindowPart.TitleBar;
    }

    /// <summary>Whether <paramref name="hitVisualId"/> is an open dialog's scrim.</summary>
    public bool IsScrim(int hitVisualId)
    {
        int node = NodeOf(hitVisualId);
        return node >= 0 && _nodes[node].Scrim;
    }

    /// <summary>
    /// The visual ids of the open dialogs' scrims, into <paramref name="into"/> as far as it holds them: a hit test
    /// skipping them finds what's under a dialog. Returns how many it wrote.
    /// </summary>
    public int ScrimVisuals(Span<int> into)
    {
        int count = 0;
        for (int i = 0; i < _overlayCount && count < into.Length; i++)
        {
            int overlay = _overlays[i];
            if (_nodes[overlay].Alive && _nodes[overlay].Scrim)
            {
                into[count++] = overlay + 1;
            }
        }

        return count;
    }

    /// <summary>
    /// Whether a press at <paramref name="hitVisualId"/> is on something the app marked as the window's own: a caption
    /// button, or a place that moves the window. A press on a dialog's scrim over one goes to it.
    /// </summary>
    public bool IsWindowControlAt(int hitVisualId) => IsWindowControl(NodeOf(hitVisualId));

    /// <summary>
    /// A press on <paramref name="hitVisualId"/>: if it is outside the top-most dismissible popup,
    /// returns that popup's dismiss message. The press should then go no further.
    /// </summary>
    public bool TryDismissOutside(int hitVisualId, out TMsg message) =>
        TryDismissOutside(hitVisualId, out message, out _);

    /// <summary>
    /// As <see cref="TryDismissOutside(int, out TMsg)"/>, closing every open menu the press is outside of at once: the
    /// message is the outermost one's. <paramref name="goesOn"/> is true when the press then goes on to what it hit:
    /// in a menu that stays open (a submenu's parent), or outside a popup placed at a point (a context menu), so a
    /// right click on another row opens that row's menu and a left click selects it, as a file manager's do. A press
    /// outside a popup beside its opener (a menu button's, a menu bar's) only closes it, or the opener would open it
    /// again. A dialog is closed from outside only with <c>DismissOnScrim</c>. With
    /// <paramref name="rightClickGoesOn"/>, a right click outside any menu goes on too, as on Windows: a right click
    /// doesn't open a menu's opener. A <paramref name="wheel"/> outside closes a menu but never a dialog.
    /// </summary>
    public bool TryDismissOutside(
        int hitVisualId, out TMsg message, out bool goesOn, bool rightClickGoesOn = false, bool wheel = false)
    {
        message = default;
        goesOn = false;
        int overlay = TopDismissible();
        if (overlay < 0)
        {
            return false;
        }

        int hit = NodeOf(hitVisualId);
        if (_nodes[overlay].Modal)
        {
            bool closes = !wheel
                && _nodes[overlay].DismissOnScrim
                && _nodes[overlay].HasDismiss
                && !IsInside(hit, overlay);
            message = closes ? _dismiss[overlay] : default;
            return closes;
        }

        if (IsInside(hit, overlay))
        {
            return false;
        }

        int target = overlay;
        for (int ancestor = _nodes[overlay].Parent; ancestor >= 0; ancestor = _nodes[ancestor].Parent)
        {
            if (!_nodes[ancestor].Overlay)
            {
                continue;
            }

            if (_nodes[ancestor].Modal || !_nodes[ancestor].HasDismiss)
            {
                break;
            }

            if (IsInside(hit, ancestor))
            {
                goesOn = _nodes[ancestor].MenuPart == MenuPart.Menu;
                break;
            }

            target = ancestor;
        }

        goesOn |= _nodes[target].HasPoint || (rightClickGoesOn && _nodes[target].MenuPart == MenuPart.Menu);
        message = _dismiss[target];
        return true;
    }

    /// <summary>
    /// Escape: the top-most dismissible popup's dismiss message (none for a dialog without <c>OnDismiss</c>).
    /// </summary>
    public bool TryDismissTop(out TMsg message)
    {
        int overlay = TopDismissible();
        bool has = overlay >= 0 && _nodes[overlay].HasDismiss;
        message = has ? _dismiss[overlay] : default;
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
        if (top >= 0 && !_nodes[top].Modal)
        {
            return false;
        }

        if (_focused >= 0 && _editors[_focused] is { Multiline: true, EnterSends: false })
        {
            return false; // a new line, not the default
        }

        int defaultControl = DefaultIn(top >= 0 ? top : 0);
        if (defaultControl < 0)
        {
            return false;
        }

        message = _clicks[defaultControl];
        return true;
    }

    // A dialog that asks for a line of text opens on its first single-line field; Enter there still presses the
    // default.
    private int FieldIn(int dialog)
    {
        int end = NextOutside(dialog);
        for (int node = _nodes[dialog].FirstChild; node >= 0 && node != end; node = NextPreOrder(node))
        {
            if (_editors[node] is { Multiline: false } && IsFocusable(node))
            {
                return node;
            }
        }

        return -1;
    }

    private int DefaultIn(int dialog)
    {
        int end = NextOutside(dialog);
        for (int node = _nodes[dialog].FirstChild; node >= 0 && node != end; node = NextPreOrder(node))
        {
            if (_nodes[node].IsDefault && _nodes[node].HasClick && !_nodes[node].Disabled)
            {
                return node;
            }
        }

        return -1;
    }

    // Context menus and shortcuts ----------------------------------------------------------------

    /// <summary>
    /// A right-button press on <paramref name="hitVisualId"/>: the context-menu message of the nearest
    /// element at or above it that has one. False if there is none, or the element (or one above it) is disabled.
    /// </summary>
    /// <summary>The middle-click message of the element hit or the nearest one above it with one.</summary>
    public bool TryMiddleClick(int hitVisualId, out TMsg message)
    {
        message = default;
        for (int node = NodeOf(hitVisualId); node >= 0; node = _nodes[node].Parent)
        {
            if (_nodes[node].Disabled)
            {
                return false;
            }

            if (_nodes[node].HasMiddleClick)
            {
                message = _middleClicks[node];
                return true;
            }
        }

        return false;
    }

    public bool TryContextMenu(int hitVisualId, out TMsg message)
    {
        message = default;
        for (int node = NodeOf(hitVisualId); node >= 0; node = _nodes[node].Parent)
        {
            if (_nodes[node].Disabled)
            {
                return false;
            }

            if (!_nodes[node].HasContextMenu)
            {
                continue;
            }

            message = _contextMenus[node];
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
        if (_focused < 0 || !_nodes[_focused].Alive)
        {
            return false;
        }

        if (!TryContextMenu(_focused + 1, out message))
        {
            return false;
        }
        // On screen as a popup anchored to it would be: its layout rect moved with its clip ancestor's scrolling.
        RectF rect = _nodes[_focused].Rect;
        Vector2 shift = PresentedShift(_nodes[_focused].SentClip);
        point = new Vector2(rect.X + shift.X, rect.Bottom + shift.Y);
        return true;
    }

    /// <summary>
    /// A key press: the click message of the live, enabled element whose <c>Shortcut</c> is this chord nearest
    /// where the person is working, so two panes can each bind one chord. The search starts at the focused
    /// element, or with nothing focused at the one the last press landed on, and goes out an ancestor at a time,
    /// each one's elements in tree order, along the focus path; with neither, the whole
    /// tree in order. While a dismissible popup (a menu) is open only elements inside it count, and
    /// <paramref name="menuOpen"/> says so, so window-level shortcuts can be skipped too.
    /// </summary>
    public bool TryShortcut(int key, KeyModifiers modifiers, out TMsg message, out bool menuOpen)
    {
        message = default;
        int top = TopDismissible();
        menuOpen = top >= 0;
        int start = top >= 0 ? top : 0;
        if (_highWater == 0 || !_nodes[start].Alive)
        {
            return false;
        }

        int context = _focused >= 0 ? _focused : _shortcutContext;
        bool reachable = context >= 0 && _nodes[context].Alive && IsInside(context, start);
        int scope = reachable ? context : start;
        int searched = -1;
        while (scope >= 0)
        {
            int found = FindShortcut(scope, searched, key, modifiers);
            if (found >= 0)
            {
                message = _clicks[found];
                return true;
            }

            if (scope == start)
            {
                break;
            }

            searched = scope;
            scope = _nodes[scope].Parent;
        }

        return false;
    }

    // The first element in tree order under scope, itself included and skip's subtree not, with this chord.
    private int FindShortcut(int scope, int skip, int key, KeyModifiers modifiers)
    {
        int end = NextOutside(scope);
        int index = scope;
        while (index >= 0 && index != end)
        {
            if (index == skip)
            {
                index = NextOutside(skip);
                continue;
            }

            ref Node node = ref _nodes[index];
            if (node.HasClick && !node.Disabled && node.Shortcut.Matches(key, modifiers))
            {
                return index;
            }

            index = NextPreOrder(index);
        }

        return -1;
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

    private bool IsInside(int node, int ancestor)
    {
        for (; node >= 0; node = _nodes[node].Parent)
        {
            if (node == ancestor)
            {
                return true;
            }
        }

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
            int popup = _menuPopup[_menuDepth - 1];
            if (popup >= 0 && HoldsKeys(popup))
            {
                break;
            }

            --_menuDepth;
            restore = _menuReturn[_menuDepth];
            restoreQuiet = _menuReturnQuiet[_menuDepth];
            closed = true;
        }

        int top = TopDismissible();
        int inherited = -1; // where focus goes back to when the popup that opens now closes, if not where it is
        if (closed)
        {
            bool focusLost = _focused < 0 || (top >= 0 && !IsInside(_focused, top));
            bool canRestore = restore >= 0 && _nodes[restore].Alive;
            if (focusLost && canRestore && top >= 0 && !IsInside(restore, top))
            {
                // A menu's item opened a dialog: closing the dialog goes back to what opened the menu.
                inherited = restore;
            }

            if (focusLost && canRestore && (top < 0 || IsInside(restore, top)))
            {
                // A button pressed to open the menu, and the menu closed with the pointer (a pick, a press outside):
                // the focus goes back without the ring, as a browser's :focus-visible. A key closing it shows it.
                if (restoreQuiet && PointerLed)
                {
                    QuietFocus(restore);
                }
                else
                {
                    SetFocus(restore);
                }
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
            if (inherited >= 0)
            {
                _menuReturnQuiet[_menuDepth] = restoreQuiet;
                _menuReturn[_menuDepth++] = inherited;
            }
            else
            {
                _menuReturnQuiet[_menuDepth] = !switched && _quietFocus;
                _menuReturn[_menuDepth++] = switched ? title : _focused;
            }

            if (_nodes[top].SelectPart == SelectPart.List)
            {
                SelectOpened(top);
            }
            else if (_nodes[top].Part == ControlPart.FieldPopup)
            {
                FieldOpened(top);
            }
            else if (_nodes[top].Modal)
            {
                int field = FieldIn(top);
                if (field < 0)
                {
                    field = DefaultIn(top);
                }

                if (field >= 0)
                {
                    SetFocus(field);
                }
                else if (!MenuEdge(top, last: false))
                {
                    // Nothing in it to focus: the focus leaves the page under it, which takes no keys while it's open,
                    // and comes back when it closes.
                    SetFocus(-1);
                }
            }
            else if (_pressKeptFocus && !switched)
            {
                // Opened by a press in a toolbar: its first item takes the keys, without the ring; closing it gives the
                // focus back to the editor.
                _pressKeptFocus = false;
                if (MenuEdge(top, last: false) && _focused >= 0)
                {
                    _quietFocus = true;
                    SyncPaint(_focused, interaction: true);
                }
            }
            else if (_focused >= 0 && !_pressFocus || switched)
            {
                MenuEdge(top, last: false); // a press's quiet focus isn't a keyboard open
            }
        }
    }

    private bool MenuEdge(int menu, bool last)
    {
        int target = -1;
        int end = NextOutside(menu);
        for (int node = _nodes[menu].FirstChild; node >= 0 && node != end; node = NextPreOrder(node))
        {
            if (!IsFocusable(node))
            {
                continue;
            }

            target = node;
            if (!last)
            {
                break;
            }
        }

        if (target < 0)
        {
            return false;
        }

        SetFocus(target);
        return true;
    }

    // The first node after node's subtree in pre-order, or -1.
    private int NextOutside(int node)
    {
        for (; node >= 0; node = _nodes[node].Parent)
        {
            if (_nodes[node].NextSibling >= 0)
            {
                return _nodes[node].NextSibling;
            }
        }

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
        if (menu < 0 || _nodes[menu].Part == ControlPart.FieldPopup)
        {
            return false; // a calendar's or picker's keys are its own
        }

        int focused = _focused;
        bool handled = MenuKeyIn(menu, key, shift, now);
        if (_focused != focused)
        {
            HoldHover(menu);
        }

        if (handled)
        {
            Navigated(); // the arrows and Tab in a menu or a dialog, where the focus stays too, a dialog's one control
        }

        return handled;
    }

    private bool MenuKeyIn(int menu, int key, bool shift, double now)
    {
        _now = now;
        LastCommands = 0;
        bool inside = _focused >= 0 && IsInside(_focused, menu);
        switch (key)
        {
            case Keys.Home:
                return MenuEdge(menu, last: false);
            case Keys.End:
                return MenuEdge(menu, last: true);
            case Keys.Up:
            case Keys.Down:
            case Keys.Tab:
                {
                    bool backward = key == Keys.Up || (key == Keys.Tab && shift);
                    if (!inside)
                    {
                        return MenuEdge(menu, last: backward);
                    }

                    int end = NextOutside(menu), prev = -1, first = -1, last = -1, next = -1;
                    bool passed = false;
                    for (int node = _nodes[menu].FirstChild; node >= 0 && node != end; node = NextPreOrder(node))
                    {
                        if (node == _focused)
                        {
                            passed = true;
                            continue;
                        }

                        if (!IsFocusable(node))
                        {
                            continue;
                        }

                        if (first < 0)
                        {
                            first = node;
                        }

                        last = node;
                        if (!passed)
                        {
                            prev = node;
                        }
                        else if (next < 0)
                        {
                            next = node;
                        }
                    }

                    int target;
                    if (backward)
                    {
                        target = prev >= 0 ? prev : last;
                    }
                    else
                    {
                        target = next >= 0 ? next : first;
                    }

                    if (target >= 0)
                    {
                        SetFocus(target);
                    }

                    return true;
                }
            case >= 'a' and <= 'z' or >= '0' and <= '9' when _nodes[menu].MenuPart == MenuPart.Menu:
                return MenuTypeAhead(menu, (char)key);
            default:
                return false;
        }
    }

    // A letter or digit in a menu: focus moves to the next item after the focused one whose label starts with it.
    private bool MenuTypeAhead(int menu, char letter)
    {
        int end = NextOutside(menu), first = -1, next = -1;
        bool passed = _focused < 0 || !IsInside(_focused, menu);
        for (int node = _nodes[menu].FirstChild; node >= 0 && node != end; node = NextPreOrder(node))
        {
            if (node == _focused)
            {
                passed = true;
                continue;
            }

            if (_nodes[node].Overlay)
            { node = LastInSubtree(node); continue; } // not into a submenu

            if (!IsFocusable(node) || char.ToLowerInvariant(FirstLetter(node)) != letter)
            {
                continue;
            }

            if (first < 0)
            {
                first = node;
            }

            if (passed && next < 0)
            {
                next = node;
            }
        }

        int target = next >= 0 ? next : first;
        if (target >= 0)
        {
            SetFocus(target);
        }

        return true;
    }

    private int LastInSubtree(int node)
    {
        while (_nodes[node].FirstChild >= 0)
        {
            int child = _nodes[node].FirstChild;
            while (_nodes[child].NextSibling >= 0)
            {
                child = _nodes[child].NextSibling;
            }

            node = child;
        }

        return node;
    }

    // The first non-space character of the first text in node's subtree, or '\0'.
    private char FirstLetter(int node)
    {
        int end = NextOutside(node);
        for (int descendant = node; descendant >= 0 && descendant != end; descendant = NextPreOrder(descendant))
        {
            if (!_nodes[descendant].HasText || _texts[descendant] is not { } layout)
            {
                continue;
            }

            foreach (char letter in layout.Text)
            {
                if (!char.IsWhiteSpace(letter))
                {
                    return letter;
                }
            }

            return '\0';
        }

        return '\0';
    }

    // Menu bars ---------------------------------------------------------------------------------------

    // The title an open menu hangs from, through any submenus: the parent of the outermost menu holding node, if that
    // is a menu bar's title.
    private int TitleOf(int node)
    {
        int title = -1;
        for (int ancestor = node; ancestor >= 0; ancestor = _nodes[ancestor].Parent)
        {
            if (_nodes[ancestor].Overlay && _nodes[ancestor].MenuPart == MenuPart.Menu)
            {
                title = _nodes[ancestor].Parent;
            }
        }

        return title >= 0 && _nodes[title].MenuPart == MenuPart.Title ? title : -1;
    }

    // The menu (popup) holding node nearest it, or -1.
    private int MenuOf(int node)
    {
        for (int ancestor = node; ancestor >= 0; ancestor = _nodes[ancestor].Parent)
        {
            if (_nodes[ancestor].Overlay && _nodes[ancestor].MenuPart == MenuPart.Menu)
            {
                return ancestor;
            }
        }

        return -1;
    }

    // The title next to title in its bar (wrapping), or the first or last with edge; skips disabled ones.
    private int NeighbourTitle(int title, bool forward, bool edge)
    {
        int prev = -1, next = -1, first = -1, last = -1;
        bool passed = false;
        for (int child = _nodes[_nodes[title].Parent].FirstChild; child >= 0; child = _nodes[child].NextSibling)
        {
            if (child == title)
            {
                passed = true;
            }

            if (_nodes[child].MenuPart != MenuPart.Title || !IsFocusable(child))
            {
                continue;
            }

            if (first < 0)
            {
                first = child;
            }

            last = child;
            if (child == title)
            {
                continue;
            }

            if (!passed)
            {
                prev = child;
            }
            else if (next < 0)
            {
                next = child;
            }
        }

        if (edge)
        {
            return forward ? last : first;
        }

        if (forward)
        {
            return next >= 0 ? next : first;
        }

        return prev >= 0 ? prev : last;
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
        if ((modifiers & (KeyModifiers.Ctrl | KeyModifiers.Alt | KeyModifiers.Meta | KeyModifiers.Shift)) != 0)
        {
            return false;
        }

        if (key is not (Keys.Left or Keys.Right or Keys.Home or Keys.End or Keys.Down))
        {
            return false;
        }

        _now = now;
        LastCommands = 0;
        int top = TopDismissible();
        if (top >= 0)
        {
            if (_nodes[top].MenuPart != MenuPart.Menu || key is not (Keys.Left or Keys.Right))
            {
                return false;
            }

            bool inside = _focused >= 0 && IsInside(_focused, top);
            if (key == Keys.Right && inside && _nodes[_focused].MenuPart == MenuPart.Sub && IsFocusable(_focused))
            {
                if (IsExpanded(_focused))
                {
                    int sub = OpenMenuUnder(_focused);
                    if (sub >= 0)
                    {
                        MenuEdge(sub, last: false);
                    }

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
            if (title < 0)
            {
                return false;
            }

            int to = NeighbourTitle(title, key == Keys.Right, edge: false);
            if (to < 0 || to == title)
            {
                return true;
            }

            _menuSwitch = true;
            send = true;
            message = _clicks[to];
            return true;
        }

        if (_focused < 0 || _nodes[_focused].MenuPart != MenuPart.Title)
        {
            return false;
        }

        if (key == Keys.Down)
        {
            if (!IsFocusable(_focused))
            {
                return false;
            }

            send = true;
            message = _clicks[_focused];
            return true;
        }

        int target = NeighbourTitle(_focused, key is Keys.Right or Keys.End, edge: key is Keys.Home or Keys.End);
        if (target >= 0)
        {
            SetFocus(target);
        }

        return true;
    }

    private int OpenMenuUnder(int item)
    {
        int end = NextOutside(item);
        for (int node = _nodes[item].FirstChild; node >= 0 && node != end; node = NextPreOrder(node))
        {
            if (_nodes[node].Overlay && _nodes[node].MenuPart == MenuPart.Menu)
            {
                return node;
            }
        }

        return -1;
    }

    /// <summary>F10: focuses the first title of the window's first menu bar. False if it has none.</summary>
    public bool FocusMenuBar(double now)
    {
        if (_highWater == 0 || TopDismissible() >= 0)
        {
            return false;
        }

        for (int node = 0; node >= 0; node = NextPreOrder(node))
        {
            if (_nodes[node].MenuPart != MenuPart.Bar)
            {
                continue;
            }

            for (int child = _nodes[node].FirstChild; child >= 0; child = _nodes[child].NextSibling)
            {
                if (_nodes[child].MenuPart != MenuPart.Title || !IsFocusable(child))
                {
                    continue;
                }

                _now = now;
                LastCommands = 0;
                SetFocus(child);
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
        int hovered = _hovered;
        if (hovered < 0 || !_nodes[hovered].Alive || _nodes[hovered].Disabled)
        {
            return false;
        }

        if (_nodes[hovered].MenuPart == MenuPart.Title)
        {
            if (IsExpanded(hovered))
            {
                return false;
            }

            for (int child = _nodes[_nodes[hovered].Parent].FirstChild; child >= 0; child = _nodes[child].NextSibling)
            {
                if (child == hovered || _nodes[child].MenuPart != MenuPart.Title || !IsExpanded(child))
                {
                    continue;
                }

                message = _clicks[hovered];
                return true;
            }

            return false;
        }

        int menu = MenuOf(hovered);
        if (menu < 0)
        {
            return false;
        }

        delayed = true;
        // A submenu open under this menu, from another item: close it (the outermost one, which takes the rest).
        int top = TopDismissible();
        if (top >= 0 && top != menu && IsInside(top, menu) && !IsInside(top, hovered))
        {
            int close = top;
            for (int ancestor = _nodes[top].Parent;
                ancestor >= 0 && ancestor != menu;
                ancestor = _nodes[ancestor].Parent)
            {
                if (_nodes[ancestor].Overlay && _nodes[ancestor].HasDismiss)
                {
                    close = ancestor;
                }
            }

            if (!_nodes[close].HasDismiss)
            {
                return false;
            }

            message = _dismiss[close];
            MenuHoverOpensNext = _nodes[hovered].MenuPart == MenuPart.Sub && !IsExpanded(hovered);
            return true;
        }

        if (_nodes[hovered].MenuPart == MenuPart.Sub && !IsExpanded(hovered) && top == menu)
        {
            message = _clicks[hovered];
            return true;
        }

        return false;
    }

    private bool IsExpanded(int node) => _nodes[node].HasInput && _inputs[node].Expanded == 2;

    /// <summary>
    /// Whether the last <see cref="MenuHover"/> closes a submenu on the way to opening the hovered one.
    /// </summary>
    public bool MenuHoverOpensNext { get; private set; }

    /// <summary>Visual id of the element the pointer is over for <see cref="MenuHover"/>, or -1.</summary>
    public int MenuHoverVisualId => _hovered >= 0 && MenuOf(_hovered) >= 0 ? _hovered + 1 : -1;

    // Tooltips -------------------------------------------------------------------------------------

    private int _tooltipOwner = -1;

    private int TooltipAbove(int node)
    {
        for (; node >= 0; node = _nodes[node].Parent)
        {
            if (_tooltips[node] != null || _tooltipImages[node] != null)
            {
                return node;
            }
        }

        return -1;
    }

    /// <summary>
    /// Visual id of the element under the pointer whose tooltip applies (nearest ancestor-or-self with one),
    /// or -1. While a dismissible popup (a menu) is open, only elements inside it have tooltips: a tooltip
    /// for the button that opened it would cover the menu.
    /// </summary>
    public int TooltipOwnerVisualId => ActiveTooltipOwner() is int owner && owner >= 0 ? owner + 1 : -1;

    /// <summary>Tooltip text of <see cref="TooltipOwnerVisualId"/>, or null.</summary>
    public string? TooltipText => ActiveTooltipOwner() is int owner && owner >= 0 ? _tooltips[owner] : null;

    /// <summary>The picture in the tooltip of <see cref="TooltipOwnerVisualId"/>, or null.</summary>
    public ImageSource? TooltipImage => ActiveTooltipOwner() is int owner && owner >= 0 ? _tooltipImages[owner] : null;

    /// <summary>The square <see cref="TooltipImage"/> is fitted in, in logical px.</summary>
    public float TooltipImageSize =>
        ActiveTooltipOwner() is int owner && owner >= 0 ? _tooltipImageSizes[owner] : 0;

    /// <summary>The keys of the shown tooltip's element's <c>Shortcut</c>, drawn in the bubble.</summary>
    public KeyChord TooltipShortcut =>
        ActiveTooltipOwner() is int owner && owner >= 0 ? _nodes[owner].Shortcut : default;

    private int ActiveTooltipOwner()
    {
        int owner = _tooltipOwner;
        if (owner < 0)
        {
            return -1;
        }

        int overlay = TopDismissible();
        if (overlay < 0)
        {
            return owner;
        }

        for (int node = owner; node >= 0; node = _nodes[node].Parent)
        {
            if (node == overlay)
            {
                return owner;
            }
        }

        return -1;
    }

    // Held handles --------------------------------------------------------------------------------

    private int _sliding = -1; // a held column edge or colour square (sliders and dividers hold through OnDrag)

    /// <summary>True while a slider's knob, a divider, a column edge or the colour square is held.</summary>
    public bool DraggingSlider => _sliding >= 0 || _held >= 0;

    // The column edge or colour square at or above node.
    private int HandleAbove(int node)
    {
        for (; node >= 0; node = _nodes[node].Parent)
        {
            if (_nodes[node].Disabled)
            {
                return -1;
            }

            if (IsHandle(node))
            {
                return node;
            }

            if (_nodes[node].HasInput && _inputs[node].Drag != null)
            {
                return -1; // an element's own drag comes first
            }
        }

        return -1;
    }

    private bool IsHandle(int node) =>
        _nodes[node].Part is ControlPart.ColumnEdge or ControlPart.ColorPad
        && _controls[node] != null;

    // A held column edge keeps its leading edge under the pointer; the colour square follows it.
    private bool DragHandle(int node, float x, float y, bool press)
    {
        RectF rect = PresentedRect(node);
        if (_controls[node] is ColorState color)
        {
            return rect.Width > 0
                && rect.Height > 0
                && color.SetSv((x - rect.X) / rect.Width, 1 - ((y - rect.Y) / rect.Height));
        }

        return DragColumnEdge(node, x, press);
    }

    /// <summary>
    /// Pointer pressed over a slider (or another element with <c>OnDrag</c>), a column edge or the colour square:
    /// focuses it and holds it. Returns true if one took the press; <paramref name="changed"/> and its message if it
    /// moved.
    /// </summary>
    public bool SliderPointerDown(int hitVisualId, float x, double now, out bool changed, out TMsg message) =>
        SliderPointerDown(hitVisualId, x, float.NaN, now, out changed, out message);

    /// <summary>
    /// As <see cref="SliderPointerDown(int, float, double, out bool, out TMsg)"/>, with the pointer's y.
    /// </summary>
    public bool SliderPointerDown(int hitVisualId, float x, float y, double now, out bool changed, out TMsg message)
    {
        int node = HandleAbove(NodeOf(hitVisualId));
        if (node < 0)
        {
            if (float.IsNaN(y))
            {
                y = MiddleY(HandlerAbove(NodeOf(hitVisualId), InputKind.Drag));
            }

            return ElementPointerDown(hitVisualId, x, y, 1, KeyModifiers.None, now, out changed, out message);
        }

        _now = now;
        LastCommands = 0;
        SetFocus(node);
        _sliding = node;
        changed = DragHandle(node, x, y, press: true);
        message = _clicks[node];
        return true;
    }

    private float MiddleY(int node)
    {
        if (node < 0)
        {
            return 0;
        }

        RectF rect = PresentedRect(node);
        return rect.Y + (rect.Height / 2);
    }

    /// <summary>
    /// While a slider (or a handle) is held, moves it to the pointer. Returns true while one is held.
    /// </summary>
    public bool SliderPointerMove(float x, out bool changed, out TMsg message) =>
        SliderPointerMove(x, float.NaN, out changed, out message);

    /// <summary>As <see cref="SliderPointerMove(float, out bool, out TMsg)"/>, with the pointer's y.</summary>
    public bool SliderPointerMove(float x, float y, out bool changed, out TMsg message)
    {
        changed = false;
        message = default;
        int node = _sliding;
        if (node < 0)
        {
            if (float.IsNaN(y))
            {
                y = MiddleY(_held);
            }

            return ElementPointerMove(x, y, out changed, out message);
        }

        if (!_nodes[node].Alive || !IsHandle(node))
        {
            _sliding = -1;
            return false;
        }

        changed = DragHandle(node, x, y, press: false);
        message = _clicks[node];
        return true;
    }

    /// <summary>
    /// The pointer's shape over <paramref name="hitVisualId"/>: an element's own <c>Cursor</c>, resize arrows over a
    /// column edge, an I-beam over a text field, <paramref name="clickCursor"/> over anything else that acts on a
    /// click; while something is held, its shape.
    /// </summary>
    public PointerCursor CursorAt(int hitVisualId, PointerCursor clickCursor = PointerCursor.Default)
    {
        int index;
        if (_held >= 0)
        {
            index = _held;
        }
        else if (_sliding >= 0)
        {
            index = _sliding;
        }
        else
        {
            index = NodeOf(hitVisualId);
        }

        for (; index >= 0; index = _nodes[index].Parent)
        {
            ref Node node = ref _nodes[index];
            if (node.Disabled)
            {
                return PointerCursor.Default;
            }

            if (node.HasInput && _inputs[index].HasCursor)
            {
                return _inputs[index].Cursor;
            }

            if (node.Part == ControlPart.ColumnEdge)
            {
                return PointerCursor.ResizeHorizontal;
            }

            if (_editors[index] != null || node.Part == ControlPart.RichText)
            {
                return PointerCursor.Text;
            }

            if (node.HasClick)
            {
                return clickCursor;
            }

            if (node.Overlay)
            {
                return PointerCursor.Default;
            }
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
    public bool SliderKey(int key, out bool changed, out TMsg message) =>
        SliderKey(key, KeyModifiers.None, out changed, out message);

    /// <summary>
    /// As <see cref="SliderKey(int, out bool, out TMsg)"/>, with modifiers: the focused element's step keys (a slider,
    /// a splitter divider, anything with <c>OnStep</c>), and the colour square's arrows.
    /// </summary>
    public bool SliderKey(int key, KeyModifiers modifiers, out bool changed, out TMsg message)
    {
        changed = false;
        message = default;
        if (_focused >= 0 && _nodes[_focused].Part == ControlPart.ColorPad && _controls[_focused] is ColorState pad)
        {
            return ColorPadKey(pad, key, modifiers, out changed, out message);
        }

        if (_focused < 0 || !_nodes[_focused].HasInput || _inputs[_focused].Step == null)
        {
            return false;
        }

        if ((modifiers & ~KeyModifiers.Shift) != 0)
        {
            return false;
        }

        if (StepOf(key, _inputs[_focused].StepAxis, out bool toStart, out bool toEnd) == 0 && !toStart && !toEnd)
        {
            return false;
        }

        int cursor = (_focused << 1) | 1; // straight to its steps, past its OnKey
        return NextKeyHandler(key, modifiers, false, ref cursor, out changed, out message, out KeyState? _);
    }

    // Keyboard focus -----------------------------------------------------------------------------

    /// <summary>Visual id of the keyboard-focused element, or -1.</summary>
    /// <summary>The focused text field's <c>OnChange</c> message, after the user edited it.</summary>
    public bool TryFocusedChange(out TMsg message)
    {
        message = default;
        if (_focused < 0 || !_nodes[_focused].Alive || !_nodes[_focused].HasChange)
        {
            return false;
        }

        message = _changes[_focused];
        return true;
    }

    public int FocusedVisualId => _focused < 0 ? -1 : _focused + 1;

    /// <summary>
    /// The focused element shows the focus ring: it was reached with a key, not given the focus by a press, as a
    /// browser's <c>:focus-visible</c>.
    /// </summary>
    public bool FocusRingShown => _focused >= 0 && !_quietFocus && !_nodes[_focused].NoFocusRing;

    private bool IsFocusable(int node) => _nodes[node].Alive && !_nodes[node].Disabled
        && !(_nodes[node].HasInput && _inputs[node].Unfocusable)
        && (_nodes[node].HasClick
            || _editors[node] != null
            || _nodes[node].Part is ControlPart.ColorPad or ControlPart.RichText
            || TakesFocus(node)
            // an empty list is a stop of its own
            || (IsListContainer(node) && RowNode(node, 0) < 0 && _nodes[node].FirstChild < 0));

    /// <summary>Each node's place in the walk FocusNextWithin last made, which TabBefore orders by.</summary>
    private int[] _tabPosition = [];

    /// <summary>The tab groups deep a stop's place is worked out through; deeper ones count as none.</summary>
    private const int MaxTabGroupDepth = 16;

    private bool IsTabGroup(int node) => _nodes[node].HasInput && _inputs[node].TabGroup;

    // Whether stop comes before other in tab order. Each is a chain from its outermost tab group down to itself;
    // where the chains first differ, the two elements there are ordered as stops are, positive TabIndex first,
    // lowest first, then by place in the page. A group comes before what's inside it.
    private bool TabBefore(int stop, int other)
    {
        Span<int> chainA = stackalloc int[MaxTabGroupDepth + 1];
        Span<int> chainB = stackalloc int[MaxTabGroupDepth + 1];
        int lengthA = TabChain(stop, chainA), lengthB = TabChain(other, chainB);
        int level = 0;
        while (level < lengthA && level < lengthB && chainA[level] == chainB[level])
        {
            level++;
        }

        if (level == lengthA || level == lengthB)
        {
            return lengthA < lengthB;
        }

        int first = chainA[level], second = chainB[level];
        int tabFirst = Math.Max(0, TabIndexOf(first)), tabSecond = Math.Max(0, TabIndexOf(second));
        if (tabFirst > 0 != tabSecond > 0)
        {
            return tabFirst > 0;
        }

        if (tabFirst != tabSecond)
        {
            return tabFirst < tabSecond;
        }

        return _tabPosition[first] < _tabPosition[second];
    }

    // Fills chain with the node's tab groups, outermost first, then the node; gives the length.
    private int TabChain(int node, Span<int> chain)
    {
        int depth = 0;
        for (int up = _nodes[node].Parent; up >= 0; up = _nodes[up].Parent)
        {
            if (IsTabGroup(up) && depth < MaxTabGroupDepth)
            {
                depth++;
            }
        }

        int length = depth + 1;
        chain[depth] = node;
        int at = depth;
        for (int up = _nodes[node].Parent; up >= 0 && at > 0; up = _nodes[up].Parent)
        {
            if (IsTabGroup(up))
            {
                at--;
                chain[at] = up;
            }
        }

        return length;
    }

    private int NextPreOrder(int node)
    {
        if (_nodes[node].FirstChild >= 0)
        {
            return _nodes[node].FirstChild;
        }

        for (; node >= 0; node = _nodes[node].Parent)
        {
            if (_nodes[node].NextSibling >= 0)
            {
                return _nodes[node].NextSibling;
            }
        }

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
    // come first, lowest first, then the rest in document order; a negative TabIndex is never a stop. Inside a
    // TabGroup the same holds among its own stops, and the group sits in the order around it as one stop (TabBefore).
    private bool FocusNextWithin(int root, int end, bool backward)
    {
        Navigated(); // the ring shows where the focus stays too, a page's one control
        int currentGroup;
        if (_focused < 0)
        {
            currentGroup = -1;
        }
        else if (IsListContainer(_focused))
        {
            currentGroup = _focused;
        }
        else
        {
            currentGroup = RovingGroupOf(_focused);
        }

        if (_tabPosition.Length < _nodes.Length)
        {
            _tabPosition = new int[_nodes.Length];
        }

        // Pass 0 numbers the nodes and finds where the focus is in the order; pass 1 picks the stop before or after
        // it. Each stop is compared by the node that holds its place in the order, a group's first item for a group.
        int current = -1;
        int target = -1, wrap = -1;
        int targetPlace = -1, wrapPlace = -1;
        for (int pass = 0; pass < 2; pass++)
        {
            int lastGroup = -1, position = 0;
            for (int node = root; node >= 0 && node != end; node = NextPreOrder(node))
            {
                position++;
                _tabPosition[node] = position;
                if (!IsFocusable(node))
                {
                    continue;
                }

                int tab = TabIndexOf(node);
                if (tab < 0
                    || _nodes[node].MenuPart == MenuPart.Title
                    || _nodes[node].Part is ControlPart.Header
                        or ControlPart.Reveal
                        or ControlPart.ChipRemove
                        or ControlPart.ComboOption)
                {
                    // Menu titles aren't tab stops (F10 reaches the bar), nor column titles. Tab from one goes on after
                    // it.
                    if (node == _focused)
                    {
                        current = node;
                    }

                    continue;
                }

                int group = RovingGroupOf(node);
                if (group >= 0)
                {
                    if (group == lastGroup)
                    {
                        continue; // a group's other items: it was one stop
                    }

                    lastGroup = group;
                }

                if (node == _focused || (group >= 0 && group == currentGroup))
                {
                    current = node;
                    continue;
                }

                if (pass == 0)
                {
                    continue;
                }

                int stop = group >= 0 ? RovingEntry(group) : node;
                // The wrap target: the first stop (going forward) or the last (going back).
                if (wrap < 0 || (backward ? TabBefore(wrapPlace, node) : TabBefore(node, wrapPlace)))
                {
                    wrap = stop;
                    wrapPlace = node;
                }

                if (current < 0)
                {
                    continue;
                }

                bool nearer = backward
                    ? TabBefore(node, current) && (target < 0 || TabBefore(targetPlace, node))
                    : TabBefore(current, node) && (target < 0 || TabBefore(node, targetPlace));
                if (nearer)
                {
                    target = stop;
                    targetPlace = node;
                }
            }
        }

        if (target < 0)
        {
            target = wrap;
        }

        if (target < 0)
        {
            return false;
        }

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
        bool requested = _renderRequested;
        _renderRequested = false;
        return requested;
    }

    // A click on a select's button toggles its list; on an option, picks it. Returns the select's message only
    // when the value changed.
    private bool SelectClick(int node, out TMsg message)
    {
        message = _clicks[node];
        SelectState state = _selects[node]!;
        switch (_nodes[node].SelectPart)
        {
            case SelectPart.Button:
                state.IsOpen = !state.IsOpen;
                state.OpenedByKey = false;
                _renderRequested = true;
                return false;
            case SelectPart.Option:
                return Pick(state, _nodes[node].OptionIndex);
            default:
                return false;
        }
    }

    private bool Pick(SelectState state, int index)
    {
        state.IsOpen = false;
        _renderRequested = true;
        if (state.Selected == index)
        {
            return false;
        }

        state.Selected = index;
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
        if (list < 0)
        {
            return false;
        }

        _selects[list]!.IsOpen = false;
        _renderRequested = true;
        FocusButtonFrom(list);
        return true;
    }

    // A list closing with focus inside it (the keyboard was used in it) hands focus to its select's button, even
    // when the pointer opened it and nothing had focus before.
    private void FocusButtonFrom(int list)
    {
        if (_focused < 0 || !IsInside(_focused, list))
        {
            return;
        }

        for (int node = _nodes[list].Parent; node >= 0; node = _nodes[node].Parent)
        {
            if (_nodes[node].SelectPart == SelectPart.Button)
            {
                SetFocus(node);
                return;
            }
        }
    }

    /// <summary>
    /// A press on <paramref name="hitVisualId"/> while a select's list is open: outside the list (its button
    /// included) it closes the list, and the press goes no further.
    /// </summary>
    public bool CloseSelectOutside(int hitVisualId)
    {
        CloseComboOutside(hitVisualId);
        if (CloseFieldOutside(hitVisualId))
        {
            return true;
        }

        int list = OpenSelectList();
        if (list < 0)
        {
            return false;
        }

        for (int node = NodeOf(hitVisualId); node >= 0; node = _nodes[node].Parent)
        {
            if (node == list)
            {
                return false;
            }
        }

        _selects[list]!.IsOpen = false;
        _renderRequested = true;
        return true;
    }

    // A list just opened: the selected option is brought into view, and focused when the keyboard opened it.
    private void SelectOpened(int list)
    {
        SelectState state = _selects[list]!;
        int option = FindOption(list, state.Selected);
        if (option < 0 || !IsFocusable(option))
        {
            option = MenuFirst(list);
        }

        if (option < 0)
        {
            return;
        }

        if (state.OpenedByKey)
        {
            SetFocus(option);
        }
        else
        {
            RevealInScroller(option);
        }
    }

    private int MenuFirst(int menu)
    {
        int end = NextOutside(menu);
        for (int node = _nodes[menu].FirstChild; node >= 0 && node != end; node = NextPreOrder(node))
        {
            if (IsFocusable(node))
            {
                return node;
            }
        }

        return -1;
    }

    private int FindOption(int list, int index)
    {
        int end = NextOutside(list);
        for (int node = _nodes[list].FirstChild; node >= 0 && node != end; node = NextPreOrder(node))
        {
            if (_nodes[node].SelectPart == SelectPart.Option && _nodes[node].OptionIndex == index)
            {
                return node;
            }
        }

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
            SelectState selectState = _selects[list]!;
            bool onOption = _focused >= 0
                && IsInside(_focused, list)
                && _nodes[_focused].SelectPart == SelectPart.Option;
            if (key is Keys.Enter or Keys.Space && plain)
            {
                if (!onOption)
                {
                    return CloseSelect();
                }

                TMsg changed = _clicks[_focused];
                picked = Pick(selectState, _nodes[_focused].OptionIndex);
                message = changed;
                FocusButtonFrom(list);
                return true;
            }

            if (key == Keys.Up && alt)
            {
                return CloseSelect();
            }
            // Opened with the mouse, nothing in the list has focus yet: Up and Down move from the value, as they
            // would had it been opened with the keyboard.
            if (!onOption && plain && key is Keys.Down or Keys.Up)
            {
                int to = NextEnabled(selectState.Options, selectState.Selected, key == Keys.Down ? +1 : -1);
                int node = FindOption(list, to >= 0 ? to : selectState.Selected);
                if (node >= 0)
                {
                    SetFocus(node);
                }

                return true;
            }

            if (plain && key is > 0x20 and < 0x7F)
            {
                return TypeAhead(list, selectState, (char)key, now); // printable keys are ASCII codes
            }

            return false;
        }

        if (_focused < 0
            || _selects[_focused] is not { } state
            || _nodes[_focused].SelectPart != SelectPart.Button
            || _nodes[_focused].Disabled)
        {
            return false;
        }

        LastCommands = 0;
        if ((key is Keys.Enter or Keys.Space && plain) || (alt && key is Keys.Down or Keys.Up))
        {
            state.IsOpen = true;
            state.OpenedByKey = true;
            _renderRequested = true;
            return true;
        }

        if (!plain)
        {
            return false;
        }

        SelectOption[] options = state.Options;
        int target;
        switch (key)
        {
            case Keys.Down:
                target = NextEnabled(options, state.Selected, +1);
                break;
            case Keys.Up:
                target = NextEnabled(options, state.Selected, -1);
                break;
            case Keys.Home:
                target = NextEnabled(options, -1, +1);
                break;
            case Keys.End:
                target = NextEnabled(options, options.Length, -1);
                break;
            default:
                return false;
        }

        if (target < 0 || target == state.Selected)
        {
            return true;
        }

        state.Selected = target;
        picked = true;
        message = _clicks[_focused];
        return true;
    }

    private static int NextEnabled(SelectOption[] options, int from, int step)
    {
        for (int i = from + step; i >= 0 && i < options.Length; i += step)
        {
            if (!options[i].Disabled)
            {
                return i;
            }
        }

        return -1;
    }

    // Typing in an open list moves to the next option whose label starts with what was typed in the last second.
    // The same letter again cycles through the options starting with it.
    private bool TypeAhead(int list, SelectState state, char letter, double now)
    {
        if (now - state.TypedAt > 1 || state.TypedLength == state.Typed.Length)
        {
            state.TypedLength = 0;
        }

        state.TypedAt = now;
        state.Typed[state.TypedLength++] = letter;
        ReadOnlySpan<char> typed = state.Typed.AsSpan(0, state.TypedLength);
        bool repeated = true;
        for (int i = 1; i < typed.Length; i++)
        {
            repeated &= char.ToLowerInvariant(typed[i]) == char.ToLowerInvariant(typed[0]);
        }

        if (repeated)
        {
            typed = typed[..1];
        }

        SelectOption[] options = state.Options;
        bool onOption = _focused >= 0
            && IsInside(_focused, list)
            && _nodes[_focused].SelectPart == SelectPart.Option;
        int current = onOption ? _nodes[_focused].OptionIndex : state.Selected;
        int start = repeated ? current + 1 : current;
        for (int step = 0; step < options.Length; step++)
        {
            int option = (((start + step) % options.Length) + options.Length) % options.Length;
            if (options[option].Disabled
                || !options[option].Label.AsSpan().StartsWith(typed, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            int node = FindOption(list, option);
            if (node >= 0)
            {
                SetFocus(node);
            }

            break;
        }

        return true;
    }

    // Roving groups (radio groups, tab lists) ----------------------------------------------------

    /// <summary>The radio group or tab list <paramref name="node"/> is an item of, or -1.</summary>
    private int RovingGroupOf(int node)
    {
        for (int ancestor = _nodes[node].Parent; ancestor >= 0; ancestor = _nodes[ancestor].Parent)
        {
            if (_nodes[ancestor].Roving != Roving.None)
            {
                return ancestor;
            }
        }

        return -1;
    }

    // Where Tab enters a group: its selected item, else its first.
    private int RovingEntry(int group)
    {
        if (_nodes[group].Roving == Roving.Grid)
        {
            int day = CalendarFocusCell(group);
            if (day >= 0)
            {
                return day;
            }
        }

        if (_nodes[group].Roving == Roving.List)
        {
            int current = RowNode(group, CurrentRow(group));
            if (current >= 0)
            {
                return current;
            }
        }

        int end = NextOutside(group), first = -1;
        for (int node = _nodes[group].FirstChild; node >= 0 && node != end; node = NextPreOrder(node))
        {
            if (!IsFocusable(node))
            {
                continue;
            }

            if (_nodes[node].Checked)
            {
                return node;
            }

            if (first < 0)
            {
                first = node;
            }
        }

        return first;
    }

    // The group's enabled items before and after `from` (wrapping round), and its first and last.
    private void RovingNeighbours(int group, int from, out int prev, out int next, out int first, out int last)
    {
        int end = NextOutside(group);
        prev = next = first = last = -1;
        bool passed = false;
        for (int node = _nodes[group].FirstChild; node >= 0 && node != end; node = NextPreOrder(node))
        {
            if (node == from)
            {
                passed = true;
            }

            if (!IsFocusable(node))
            {
                continue;
            }

            if (first < 0)
            {
                first = node;
            }

            last = node;
            if (node == from)
            {
                continue;
            }

            if (!passed)
            {
                prev = node;
            }
            else if (next < 0)
            {
                next = node;
            }
        }

        if (prev < 0)
        {
            prev = last;
        }

        if (next < 0)
        {
            next = first;
        }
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
        int group, from;
        if (ctrlTab)
        {
            group = NearestTabList();
            if (group < 0)
            {
                return false;
            }

            from = SelectedItem(group);
        }
        else
        {
            if (_focused < 0 || (modifiers & (KeyModifiers.Ctrl | KeyModifiers.Alt | KeyModifiers.Meta)) != 0)
            {
                return false;
            }

            group = RovingGroupOf(_focused);
            if (group < 0 || _nodes[group].Roving is Roving.List or Roving.Grid)
            {
                return false;
            }

            from = _focused;
        }

        Roving kind = _nodes[group].Roving;
        bool forward;
        bool edge = false;
        switch (key)
        {
            case Keys.Tab when ctrlTab:
                forward = (modifiers & KeyModifiers.Shift) == 0;
                break;
            case Keys.Right or Keys.Left when kind == Roving.Options:
                return false;
            case Keys.Down when kind == Roving.Tabs && _nodes[group].Layout.Direction == Axis.Column:
                forward = true;
                break;
            case Keys.Up when kind == Roving.Tabs && _nodes[group].Layout.Direction == Axis.Column:
                forward = false;
                break;
            case Keys.Right:
                forward = true;
                break;
            case Keys.Left:
                forward = false;
                break;
            case Keys.Down when kind is Roving.Radio or Roving.Options:
                forward = true;
                break;
            case Keys.Up when kind is Roving.Radio or Roving.Options:
                forward = false;
                break;
            case Keys.Home when kind != Roving.Radio:
                forward = false;
                edge = true;
                break;
            case Keys.End when kind != Roving.Radio:
                forward = true;
                edge = true;
                break;
            default:
                return false;
        }

        _now = now;
        LastCommands = 0;
        RovingNeighbours(group, from, out int prev, out int next, out int first, out int last);
        // A list box stops at its ends rather than wrapping round, as a list does.
        if (kind == Roving.Options && !edge && from == (forward ? last : first))
        {
            return true;
        }
        // Home or End in a long virtual list box: its end row isn't realised, so scroll it in and move once it is.
        if (kind == Roving.Options && edge && _nodes[group].Virtual)
        {
            int row = forward ? _nodes[group].VCount - 1 : 0;
            if (row >= 0 && (row < _nodes[group].VFirst || row >= _nodes[group].VEnd))
            {
                RevealRowOf(group, row, now);
                _edgeGroup = group;
                _edgeForward = forward;
                _edgeUntil = now + 1;
                return true;
            }
        }

        int target = (edge, forward) switch
        {
            (true, true) => last,
            (true, false) => first,
            (false, true) => next,
            (false, false) => prev,
        };
        if (target < 0 || (target == from && _nodes[target].Checked))
        {
            return true;
        }

        if (!ctrlTab || RovingGroupOf(_focused < 0 ? 0 : _focused) == group)
        {
            SetFocus(target);
        }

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

    private void OrphanFocus(int node)
    {
        _orphanCount = 0;
        _orphanQuiet = _quietFocus;
        for (int ancestor = _nodes[node].Parent;
            ancestor >= 0 && _orphanCount < _orphanPaths.Length;
            ancestor = _nodes[ancestor].Parent)
        {
            if (_nodes[ancestor].Alive)
            {
                _orphanPaths[_orphanCount++] = _nodes[ancestor].Path;
            }
        }
    }

    private void ApplyOrphanFocus()
    {
        int count = _orphanCount;
        if (count == 0)
        {
            return;
        }

        _orphanCount = 0;
        if (_focused >= 0)
        {
            return; // something placed it already: a dialog shutting gives it back to its opener
        }

        for (int i = 0; i < count; i++)
        {
            long path = _orphanPaths[i];
            for (int match = 0; match < _highWater; match++)
            {
                if (!_nodes[match].Alive || _nodes[match].Path != path)
                {
                    continue;
                }

                int end = NextOutside(match);
                for (int descendant = _nodes[match].FirstChild;
                    descendant >= 0 && descendant != end;
                    descendant = NextPreOrder(descendant))
                {
                    if (!IsFocusable(descendant) || OverlayAbove(descendant) != OverlayAbove(match))
                    {
                        continue; // not into a popup that's open
                    }

                    int group = RovingGroupOf(descendant);
                    int entry = group >= 0 && IsInside(group, match) ? RovingEntry(group) : -1;
                    SetFocus(entry >= 0 ? entry : descendant);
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

    private int OverlayAbove(int node)
    {
        for (int ancestor = node; ancestor >= 0; ancestor = _nodes[ancestor].Parent)
        {
            if (_nodes[ancestor].Overlay)
            {
                return ancestor;
            }
        }

        return -1;
    }

    private int _edgeGroup = -1;     // a virtual list box scrolling to an end row for Home or End
    private bool _edgeForward;
    private double _edgeUntil;

    // After a render: if the end row Home or End scrolled to is realised now, focus and select it.
    private void ApplyPendingEdge()
    {
        int group = _edgeGroup;
        if (group < 0)
        {
            return;
        }

        if (!_nodes[group].Alive || !_nodes[group].Virtual || _now > _edgeUntil)
        {
            _edgeGroup = -1;
            return;
        }

        int row = _edgeForward ? _nodes[group].VCount - 1 : 0;
        if (row < _nodes[group].VFirst || row >= _nodes[group].VEnd)
        {
            return;
        }

        _edgeGroup = -1;
        RovingNeighbours(group, -1, out _, out _, out int first, out int last);
        int target = _edgeForward ? last : first;
        if (target < 0)
        {
            return;
        }

        SetFocus(target);
        if (!_nodes[target].Checked)
        {
            QueueMessage(_clicks[target]);
        }
    }

    private int SelectedItem(int group)
    {
        int end = NextOutside(group);
        for (int node = _nodes[group].FirstChild; node >= 0 && node != end; node = NextPreOrder(node))
        {
            if (_nodes[node].HasClick && _nodes[node].Checked)
            {
                return node;
            }
        }

        return -1;
    }

    // The tab list Ctrl+Tab works on: the one holding the focus, else the first beside the focus or one of its
    // ancestors (a tab list next to its panel), else the window's first.
    private int NearestTabList()
    {
        for (int ancestor = _focused; ancestor >= 0; ancestor = _nodes[ancestor].Parent)
        {
            if (_nodes[ancestor].Roving == Roving.Tabs)
            {
                return ancestor;
            }

            int parent = _nodes[ancestor].Parent;
            if (parent < 0)
            {
                break;
            }

            for (int child = _nodes[parent].FirstChild; child >= 0; child = _nodes[child].NextSibling)
            {
                if (_nodes[child].Alive && _nodes[child].Roving == Roving.Tabs)
                {
                    return child;
                }
            }
        }

        for (int node = 0; node >= 0; node = NextPreOrder(node))
        {
            if (_nodes[node].Roving == Roving.Tabs)
            {
                return node;
            }
        }

        return -1;
    }

    /// <summary>Focuses the element with this visual id (-1 clears focus).</summary>
    public void Focus(int visualId, double now)
    {
        _now = now;
        LastCommands = 0;
        int node = NodeOf(visualId);
        SetFocus(node >= 0 && IsFocusable(node) ? node : -1);
    }

    // Inside a dismissible popup that isn't a dialog: a menu or a context menu.
    private bool InPopup(int node)
    {
        for (int ancestor = node; ancestor >= 0; ancestor = _nodes[ancestor].Parent)
        {
            if (_nodes[ancestor].Overlay)
            {
                return _nodes[ancestor].HasDismiss && !_nodes[ancestor].Modal;
            }
        }

        return false;
    }

    private int _parkedSelection = -1; // a text whose selection still shows while a menu has the focus

    // The focus left the menu for somewhere other than the parked text: its selection goes.
    private void UnparkSelection()
    {
        int parked = _parkedSelection;
        _parkedSelection = -1;
        if (!_nodes[parked].Alive)
        {
            return;
        }

        if (_nodes[parked].Part == ControlPart.RichText)
        {
            RichBlurred(parked);
        }
        else
        {
            Send(CompositorCommand.ClearDecorations(parked + 1, _now));
            FieldFocusChanged(parked);
        }
    }

    private void SetFocus(int node)
    {
        int old = _focused;
        if (old == node)
        {
            return;
        }

        _focused = node;
        _quietFocus = PointerLed; // after a press, focus the app or a dialog moves shows no ring until a key is used
        _pressFocus = false;
        // Focus going into or out of a row shows or hides the row's ShowOnHover elements.
        int leftGroup = old >= 0 && _nodes[old].Alive ? RevealGroupAt(old) : -1, enteredGroup = RevealGroupAt(node);
        if (leftGroup != enteredGroup)
        {
            if (leftGroup >= 0)
            {
                SyncReveals(leftGroup);
            }

            if (enteredGroup >= 0)
            {
                SyncReveals(enteredGroup);
            }
        }

        _semanticChanges++;
        SyncInsideControls();
        _stickyX = float.NaN;
        // Focus going into a menu or a context menu leaves a text's selection showing, as Qt and GTK do: only the
        // caret goes. The selection goes once the focus lands anywhere else.
        bool toMenu = node >= 0 && InPopup(node);
        if (_parkedSelection >= 0 && !toMenu && _parkedSelection != node)
        {
            UnparkSelection();
        }

        if (_parkedSelection == node)
        {
            _parkedSelection = -1;
        }

        if (old >= 0 && _nodes[old].Alive)
        {
            SyncPaint(old, interaction: true);
            if (RingOwner(old) != old)
            {
                SyncPaint(RingOwner(old), interaction: true);
            }

            FieldBlurred(old);
            bool park = toMenu
                && (_editors[old] is { HasSelection: true }
                    || (_nodes[old].Part == ControlPart.RichText && Rich(old).HasSelection));
            if (park)
            {
                _parkedSelection = old;
                if (_nodes[old].Part == ControlPart.RichText)
                {
                    RichParked(old);
                }
                else if (_nodes[old].HasSentCaret)
                {
                    Send(CompositorCommand.Caret(old + 1, 0, 0, 0, _now));
                }

                _nodes[old].HasSentCaret = false; // all of it is sent again if the focus comes back
            }
            else
            {
                if (_nodes[old].Part == ControlPart.RichText)
                {
                    RichBlurred(old);
                }

                if (_nodes[old].HasSentCaret)
                {
                    Send(CompositorCommand.Caret(old + 1, 0, 0, 0, _now));
                    Send(CompositorCommand.ClearDecorations(old + 1, _now));
                    _nodes[old].HasSentCaret = false;
                }
            }

            // Its selection stays, paler, while the focus is elsewhere.
            FieldFocusChanged(old);
        }

        if (node < 0)
        {
            return;
        }

        FieldFocusChanged(node);
        SyncPaint(node, interaction: true);
        if (RingOwner(node) != node)
        {
            SyncPaint(RingOwner(node), interaction: true);
        }

        if (_editors[node] != null)
        {
            SyncEditor(node);
        }
        else if (_nodes[node].Part == ControlPart.RichText)
        {
            SyncRich(node);
        }

        RevealInScroller(node);
    }

    // Brings node into view inside the nearest scroll container.
    private void RevealInScroller(int node, bool centred = false)
    {
        for (int scroller = _nodes[node].Parent; scroller >= 0; scroller = _nodes[scroller].Parent)
        {
            if (_nodes[scroller].Layout.Scroll == ScrollMode.None)
            {
                continue;
            }

            RectF rect = _nodes[node].Rect, origin = _nodes[scroller].Rect;
            const float Margin = 8;
            var contentRect = new RectF(
                rect.X - origin.X - Margin,
                rect.Y - origin.Y - Margin,
                rect.Width + (2 * Margin),
                rect.Height + (2 * Margin));
            Send(CompositorCommand.Reveal(scroller + 1, contentRect, _now, centred));
            break;
        }
    }

    /// <summary>Enter/Space on the focused element: returns its click message.</summary>
    /// <summary>
    /// Presses the focused element with <paramref name="key"/>: Space presses anything clickable, Enter anything but a
    /// checkbox or a radio button, which leave Enter to the dialog's <c>Default()</c> button as a browser's form does.
    /// </summary>
    public bool TryActivateFocused(out TMsg message, int key = Keys.Space)
    {
        bool enter = key is Keys.Enter or Keys.KeypadEnter;
        if (_focused >= 0
            && _nodes[_focused].Alive
            && _nodes[_focused].HasClick
            && !_nodes[_focused].Disabled
            && !(enter && _nodes[_focused].Role is Role.Checkbox or Role.RadioButton))
        {
            PrepareClick(_focused);
            message = Click(_focused);
            return true;
        }

        message = default;
        return false;
    }

    // Window parts ---------------------------------------------------------------------------------

    private WindowPart _windowAction;

    // A click's message, noting a caption button's part for the host (TakeWindowAction).
    private TMsg Click(int node)
    {
        if (_nodes[node].Part == ControlPart.RichLink && _controls[node] is RichTextState rich)
        {
            rich.LinkClickedAt(_nodes[node].OptionIndex);
        }

        WindowPart part = _nodes[node].WindowPart;
        _windowAction = part > WindowPart.TitleBar ? part : WindowPart.None;
        return _clicks[node];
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
    /// <see cref="WindowPart.TitleBar"/> when a press at <paramref name="hitVisualId"/> belongs to the window's title
    /// bar: the nearest element at or above it marked <c>WindowDrag()</c>, with nothing between that takes the press
    /// itself (a click, focus, a drag, a context menu, text). None otherwise.
    /// </summary>
    public WindowPart WindowPartAt(int hitVisualId) => WindowPartOf(NodeOf(hitVisualId));

    private WindowPart WindowPartOf(int hit)
    {
        for (int index = hit; index >= 0; index = _nodes[index].Parent)
        {
            ref Node node = ref _nodes[index];
            if (node.WindowPart != WindowPart.None)
            {
                return node.WindowPart == WindowPart.TitleBar ? WindowPart.TitleBar : WindowPart.None;
            }

            if (node.HasClick
                || node.Draggable
                || node.HasInput
                || node.HasContextMenu
                || node.HasMiddleClick
                || node.Selectable
                || node.Part != ControlPart.None
                || _editors[index] != null
                || IsFocusable(index))
            {
                return WindowPart.None;
            }
        }

        return WindowPart.None;
    }

    // An element's hover or press changed: repaint it and the SharesHover elements that follow it.
    // The pointer is on something inside this element that takes input of its own (a row's cell that drags): the
    // element shows its hover too, as CSS's :hover holds for every element the pointer is inside. Not while dragging,
    // where the hovered element is the drop target.
    private bool HoversInside(int node) => _hovered >= 0 && _dragTarget < 0 && IsInside(_hovered, node);

    // The hover moved to or from this element: those around it showing a hover of their own follow (HoversInside).
    private void SyncHoverAround(int node)
    {
        if (node < 0)
        {
            return;
        }

        for (int ancestor = _nodes[node].Parent; ancestor >= 0; ancestor = _nodes[ancestor].Parent)
        {
            if (_nodes[ancestor].Paint.HasHoverPaint)
            {
                SyncInteraction(ancestor);
            }
        }
    }

    private void SyncInteraction(int node)
    {
        SyncPaint(node, interaction: true);
        if (_nodes[node].HasSharers)
        {
            SyncSharers(node);
        }
    }

    private void SyncSharers(int owner)
    {
        for (int child = _nodes[owner].FirstChild; child >= 0; child = _nodes[child].NextSibling)
        {
            ref Node sharer = ref _nodes[child];
            if (sharer.Paint.SharesHover && sharer.HasSentPaint)
            {
                SyncPaint(child, interaction: true);
            }

            if (!sharer.HasClick && !sharer.Paint.HasHoverPaint || sharer.Paint.SharesHover)
            {
                SyncSharers(child); // below another owner: its own
            }
        }
    }

    // ShowOnHover --------------------------------------------------------------------------------

    // The nearest element at or above node that shows ShowOnHover elements, or -1.
    private int RevealGroupAt(int node)
    {
        for (; node >= 0; node = _nodes[node].Parent)
        {
            if (_nodes[node].RevealGroup)
            {
                return _nodes[node].Disabled ? -1 : node;
            }
        }

        return -1;
    }

    // Shows the group's ShowOnHover elements and hides the last group's; true if it changed.
    private bool Reveal(int group)
    {
        if (group == _revealGroup)
        {
            return false;
        }

        int old = _revealGroup;
        _revealGroup = group;
        _revealHandover = old >= 0 && group >= 0;
        if (old >= 0 && _nodes[old].Alive)
        {
            SyncReveals(old);
        }

        if (group >= 0)
        {
            SyncReveals(group);
        }

        return true;
    }

    // Repaints the ShowOnHover elements below a group, down to the next group.
    private void SyncReveals(int group)
    {
        for (int child = _nodes[group].FirstChild; child >= 0; child = _nodes[child].NextSibling)
        {
            if ((_nodes[child].Paint.ShowOnHover || _nodes[child].Paint.HideOnHover) && _nodes[child].HasSentPaint)
            {
                SyncPaint(child, interaction: true);
            }

            if (!_nodes[child].RevealGroup)
            {
                SyncReveals(child);
            }
        }
    }

    // A ShowOnHover element shows while its group is under the pointer or holds the focus, unless a press gave the
    // focus: a clicked action keeps it, quietly, and hides with its row once the pointer leaves.
    private bool Revealed(int node)
    {
        int group = FindUp(_nodes[node].Parent, pressable: false);
        return group >= 0 && (group == _revealGroup || _focused >= 0 && !_pressFocus && IsInside(_focused, group));
    }

    // Nearest ancestor-or-self that reacts to hover (pressable: false) or to a press (true). No
    // delegate: even a cached static lambda allocates its delegate on first use.
    private int FindUp(int node, bool pressable)
    {
        for (; node >= 0; node = _nodes[node].Parent)
        {
            ref Node current = ref _nodes[node];
            if (current.Disabled)
            {
                return -1;
            }

            if (current.Paint.SharesHover)
            {
                continue; // it follows the one above
            }

            bool lights = pressable ? current.Paint.HasPressedPaint || current.Draggable : current.Paint.HasHoverPaint;
            if (current.HasClick || lights)
            {
                return node;
            }
            // An edge to drag or double-click is hovered as a button is: its showOnHover line comes up.
            if (!pressable && current.HasInput && (_inputs[node].Drag != null || _inputs[node].HasDoubleClick))
            {
                return node;
            }
        }

        return -1;
    }

    private int NodeOf(int visualId)
    {
        int node = visualId - 1;
        return node >= 0 && node < _highWater && _nodes[node].Alive ? node : -1;
    }

    /// <summary>
    /// Which element made in this tree a visual id is, 0 if none is alive there: an id is used again once its element
    /// is gone, so two elements at one id, one after the other, have different numbers.
    /// </summary>
    public uint Identity(int visualId)
    {
        int node = NodeOf(visualId);
        return node >= 0 ? _nodes[node].Made : 0;
    }

    // Inspection (tests, tooling) ----------------------------------------------------------------

    /// <summary>
    /// Visual id of the child of <paramref name="parentVisualId"/> with explicit int key <paramref name="key"/>, or -1.
    /// </summary>
    public int FindChild(int parentVisualId, int key) =>
        _byKey.TryGetValue(new NodeKey(parentVisualId - 1, (1L << 62) | (uint)key), out int node) ? node + 1 : -1;

    /// <summary>
    /// Visual id of the <paramref name="index"/>-th child of <paramref name="parentVisualId"/>, or -1.
    /// </summary>
    public int ChildAt(int parentVisualId, int index)
    {
        int parent = NodeOf(parentVisualId);
        if (parent < 0)
        {
            return -1;
        }

        for (int child = _nodes[parent].FirstChild; child >= 0; child = _nodes[child].NextSibling, index--)
        {
            if (index == 0)
            {
                return child + 1;
            }
        }

        return -1;
    }

    /// <summary>
    /// The layout rectangle of the first element that is <paramref name="part"/> (a caption button,
    /// <c>Ui.WindowButtons</c>), in logical px; false when there is none. Walks the tree without allocating.
    /// </summary>
    public bool TryGetWindowPartRect(WindowPart part, out RectF rect)
    {
        rect = default;
        if (NodeCount == 0)
        {
            return false;
        }

        for (int node = 0; node >= 0;)
        {
            if (_nodes[node].WindowPart == part)
            {
                rect = _nodes[node].Rect;
                return true;
            }

            if (_nodes[node].FirstChild >= 0)
            {
                node = _nodes[node].FirstChild;
                continue;
            }

            while (node >= 0 && _nodes[node].NextSibling < 0)
            {
                node = _nodes[node].Parent;
            }

            if (node >= 0)
            {
                node = _nodes[node].NextSibling;
            }
        }

        return false;
    }

    /// <summary>Target layout rectangle (not the animated, presented one).</summary>
    public RectF LayoutRect(int visualId)
    {
        int node = NodeOf(visualId);
        return node < 0 ? default : _nodes[node].Rect;
    }
}
