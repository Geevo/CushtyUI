using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using CushtyUI.Compositing;
using CushtyUI.Imaging;
using CushtyUI.Motion;
using CushtyUI.Platform;
using CushtyUI.Text;

namespace CushtyUI;

/// <summary>
/// What a text-field input did: nothing (not for the field), handled, or changed the text (re-render).
/// </summary>
internal enum EditResult : byte { None, Handled, TextChanged }

/// <summary>
/// The persistent element tree. Each <see cref="Update"/> reconciles a fresh <see cref="Ui{TMsg}"/>
/// description against the retained nodes by (parent, key), re-lays out only dirty subtrees, and sends
/// the compositor commands for what actually changed. Steady-state passes allocate nothing.
/// </summary>
/// <remarks>Application-thread only. One compositor visual per node; visual id = node index + 1.</remarks>
internal sealed partial class ElementTree<TMsg> : IVirtualWindows, ISemanticTree, ILayoutHost where TMsg : struct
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

    private readonly Sender _sender;

    /// <summary>
    /// Sibling elements seen with a key an earlier sibling already used, since the tree was created. They
    /// are kept (with a derived key) rather than failing the update; the first is reported once on stderr.
    /// </summary>
    public int DuplicateIds { get; private set; }

    // The elements of the last update given an id an earlier sibling had, with that id: for ElementChecks.
    private readonly List<(int Element, long Key)> _sharedIds = [];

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
                $"CushtyUI: duplicate element key {key} among siblings (parent visual {parent + 1}); later ones get "
                + "derived keys and lose state when the order changes. Give siblings distinct Key()s.");
        }

        for (long attempt = 1; ; attempt++)
        {
            long candidate = ElementPath.Mix(key, unchecked((long)0x9E3779B97F4A7C15UL * attempt));
            int other = _nodes.Find(parent, candidate);
            if (other < 0 || _nodes[other].Generation != _generation)
            {
                return candidate;
            }
        }
    }
    private readonly Dictionary<long, int> _virtualByPath = new(4);
    private readonly Nodes _nodes = new();
    private readonly NodeStore<TMsg> _clicks = new();
    private int[] _scratch = new int[256];
    private int _scratchTop;
    private uint _generation;
    // The time of the update or input being handled.
    private double Now { get => _sender.Now; set => _sender.Now = value; }
    private bool _animateLayout;
    private bool _orderDirty;
    // Layouts of removed elements, for the next label: a slot that only ever held boxes would otherwise
    // allocate one the first time it holds text, which a long-running list does for a long time.
    private readonly SpareTexts _spareTexts = new();
    private readonly NodeStore<TMsg> _dismiss = new();
    private readonly NodeStore<TMsg> _contextMenus = new();
    private readonly NodeStore<TMsg> _middleClicks = new();
    private readonly NodeStore<TMsg> _scrolled = new();
    private readonly List<int> _scrollWatchers = []; // scrollers with OnScroll, as of the last render
    // What went from a parent on screen, and the parent: it goes once the whole tree is matched (Disappears).
    private readonly List<(int Node, int Parent)> _leaving = [];
    private readonly List<int> _stickyOrder = [];    // stickies waiting to be ordered after their scroller's content
    private readonly NodeStore<TMsg> _selectAlls = new();
    private readonly NodeStore<TMsg> _copies = new();
    private readonly NodeStore<TMsg> _changes = new();
    private readonly NodeStore<TMsg> _drops = new();
    private readonly NodeStore<TMsg> _resizes = new();
    private readonly NodeStore<TMsg> _moves = new();
    private readonly NodeStore<TMsg> _fileDrops = new();
    private string?[] _tooltips = new string?[256];
    private ImageSource?[] _tooltipImages = new ImageSource?[256];
    private float[] _tooltipImageSizes = new float[256];
    private object?[] _tags = new object?[256]; // what Tag put on each, or a document's state
    // Each element's name: the app's string, or one formatted in a render, kept as characters in _labelChars (as
    // many as _labelLengths) and made a string only when a screen reader or a check reads it, so a name that
    // changes each render (a count, a time) allocates nothing; the string made is kept until the name changes.
    private string?[] _labels = new string?[256];
    private char[]?[] _labelChars = new char[]?[256];
    private int[] _labelLengths = new int[256];
    private SourceRef[] _sources = new SourceRef[256]; // the app's line that described each element (for the inspector)
    private ImageSource?[] _images = new ImageSource?[256];
    private A11y[] _a11y = new A11y[256]; // relations and description: read only when semantics are built

    private struct A11y
    {
        public long LabelledBy, DescribedBy;
        public string? Description;
        public string? Language;
        public bool LabelIsFallback;
    }
    private LayoutGlyph[] _placed = new LayoutGlyph[256];
    private int[]? _lineEnds = new int[16];
    private int[] _runCounts = new int[16], _runOrder = new int[256], _glyphRun = new int[256];
    private TextRun[] _runScratch = new TextRun[16];
    private int _paragraphStart;    // the paragraph being reconciled: its text's start in the description's chars
    private char[] _chars = [];
    private Track[] _renderTracks = [];
    private Ui<TMsg> _render = null!; // the last Update's description, for its elements' parts
    private readonly NodeStore<PaintExtras> _extras = new(); // what Node.Paint says the element has of them
    private readonly NodeStore<SentEffects> _sentEffects = new(); // for those with Node.HasSentEffects, or in a liquid
    private readonly NodeStore<OwnMotion> _ownMotions = new(); // for those with Node.HasOwnMotion
    private readonly NodeStore<SentPicture> _pictures = new(); // for those with Node.HasPicture
    private readonly NodeStore<Arrival> _arrivals = new();

    /// <summary>How many elements have paint, a picture or motion few do (tests: none once they are gone).</summary>
    internal int RareParts =>
        _extras.Count + _sentEffects.Count + _ownMotions.Count + _pictures.Count + _arrivals.Count;

    private KeyBinding<TMsg>[] _renderKeyBindings = [];
    // custom controls' handlers and values (Node.HasInput)
    private readonly NodeStore<InputDesc<TMsg>> _inputs = new();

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
    public PresentationSnapshot? Snapshot
    {
        get => _onScreen.Snapshot;
        set => _onScreen.Snapshot = value;
    }

    private readonly OnScreen _onScreen;

    /// <summary>Shapes text elements; without one they measure as empty.</summary>
    public ITextShaper? Shaper
    {
        get => _marks.Shaper;
        set => _marks.Shaper = value;
    }

    public ElementTree(ICompositorSink sink)
    {
        _sender = new Sender(sink);
        _onScreen = new OnScreen(_nodes, _sentEffects);
        _marks = new Marks(_nodes, _sender);
        _scrollers = new Scrollers(_nodes, _sender);
        _fields = new Fields(_nodes, _sender, _marks, _scrollers);
        _fieldDrawing = new FieldDrawing(_nodes, _sender, _fields, _onScreen.ShownOfText);
        _pageSelection = new PageSelection(_nodes, _marks);
        _focus = new KeyboardFocus(_nodes, HearsFocus);
        _pointer = new Pointer(_nodes);
        _sections = new Sections(_nodes, _sender, _onScreen);
        _documents = new Documents(_nodes, _sender, _marks, _scrollers, _sections);
        _matches = new Matches(_nodes, _marks, _scrollers, _documents);
        _misspellings = new Misspellings(_nodes, _marks, _documents);
        _popups = new Popups(_nodes);
        _popupBounds = new PopupBounds(_nodes, _onScreen, this);
        _menus = new OpenMenus(_nodes, _popups);
        _wheel = new WheelScroll(_nodes, _sender);
        _listPlace = new ListPlace(_nodes, _sender, _onScreen, TopRowChanged, list => QueueMessage(_changes[list]));
        _scrollbars = new ScrollbarInput(_nodes, _sender, _popups, _listPlace.Anchor);
        _drag = new DragDrop(_nodes, _onScreen, _popups);
        _dragScroll = new DragScroll(_nodes, _sender, _scrollers, _onScreen, _popups);
        _groups = new RovingGroups(_nodes, this);
        _tabOrder = new TabOrder(_nodes, _groups, this);
        _parts = new ControlParts(_nodes, this, this);
        _controls = new Controls(_nodes, _sender, _pointer, _focus, _popups, this, _parts, this);
        _focusAreas = new FocusAreas(_nodes, _focus, this);
        _heldDrag = new HeldDrag(_onScreen);
        _layout = new ElementLayout(
            _nodes, _sender, _fields, _popups, _popupBounds, _listPlace, _pictures, this);
        _stickies = new StickyElements(_nodes, _sender);
        CreateNode(parent: -1, key: 0); // root = node 0
        _nodes[0].Path = ElementPath.Root;
    }

    /// <summary>Lets <paramref name="ui"/> ask this tree which rows of each virtualised list to describe.</summary>
    public void Attach(Ui<TMsg> ui)
    {
        ui.Windows = this;
        _ui = ui;
        _drag.State = ui.Drag;
    }

    private Ui<TMsg>? _ui;

    /// <summary>Device pixels per logical pixel; bounds are snapped to this grid for crisp edges.</summary>
    public float PixelScale
    {
        get => _sender.PixelScale;
        set => _sender.PixelScale = value;
    }

    public int NodeCount => _nodes.Count;

    /// <summary>
    /// Nodes re-measured / re-arranged and commands sent by the last operation (for tests and profiling).
    /// </summary>
    public int LastMeasured => _layout.Measured;
    public int LastArranged => _layout.Arranged;
    public int LastCommands { get => _sender.Count; private set => _sender.Count = value; }

    public const int RootVisualId = 1;

    private readonly ElementLayout _layout;

    /// <summary>How big the window's content is, as last laid out (<see cref="ElementLayout.ContentSize"/>).</summary>
    internal System.Numerics.Vector2 ContentSize => _layout.ContentSize();
    private readonly StickyElements _stickies;
    private readonly ListPlace _listPlace;


    /// <summary>Extra layout passes caused by text re-wrapping (total since creation; tests and profiling).</summary>
    public int LayoutPasses => _layout.ExtraPasses;

    private readonly List<int> _revealNew = []; // elements to scroll into view once they are laid out
    private bool _controlsRendering;

    /// <summary>
    /// Reconciles <paramref name="ui"/> into the tree and lays it out. With <paramref name="animate"/>
    /// false (e.g. window resize) every change snaps regardless of <c>Animate()</c>, as it does while a split's
    /// divider is dragged: what's in its panes stays with the divider, not springing after it.
    /// </summary>
    public void Update(Ui<TMsg> ui, double now, bool animate = true)
    {
        ui.Finish();
        Now = now;
        _animateLayout = animate && !ui.Resizing;
        LastCommands = 0;
        _generation++;
        _sharedIds.Clear();
        _nodes[0].Generation = _generation;
        _focus.NotePlace();
        _menus.NotePlaces();
        _chars = ui.Chars;
        _renderTracks = ui.Tracks;
        _render = ui;
        _renderKeyBindings = ui.KeyBindings;
        _popups.Open.Clear();
        _controls.Clear();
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

        // What the pointer drags and what typing reflows follow the hand at once.
        bool defaultMotion = Motion == MotionMode.Full && !PointerHolds && !_typed;
        _scrollWatchers.Clear();
        _stickies.Clear();
        var window = new Inherited { Animated = defaultMotion, Spring = ui.Theme.Spring, Clip = -1 };
        if (_nodes.Expect(ui.Count))
        {
            Send(CompositorCommand.Expect(ui.Count));
        }

        Reconcile(ui.Items, 0, 0, in window);
        TakeLeavingMorphs();
        Leave();
        if (_morphFromCount > 0 || _morphToCount > 0)
        {
            ResolveMorphs();
        }

        DropDisabledInteraction();
        HoverAgain();
        CheckHeld();
        RestoreListFocus();
        RingChosenCell();
        // A control told it was rendered lays out nothing yet: what it brings into view is, once laid out.
        _controlsRendering = true;
        _controls.Rendered();
        _controlsRendering = false;
        CloseChosenMenu();
        if (themeChanged)
        {
            RepaintAll();
        }

        bool typed = _typed;
        _snapPaint = _themeFade = _typed = false;

        LayOut(typed);
        FinishReplacements();
        _morphFromCount = 0;
        TellKeptSpans(ui);
    }

    /// <summary>
    /// Lays the elements there are out in a window of another size, everything in its place at once: what
    /// <see cref="Update"/> does for a description that is the same but for the size.
    /// </summary>
    internal void Resize(float width, float height, double now)
    {
        Now = now;
        _animateLayout = false;
        LastCommands = 0;
        ref LayoutStyle window = ref _nodes[0].Layout;
        window.Width = Length.Px(width);
        window.Height = Length.Px(height);
        _nodes.MarkDirty(0);
        LayOut(typed: false);
    }

    // Places the elements, then what goes by where they are.
    private void LayOut(bool typed)
    {
        _layout.Run();
        _sections.Measure();
        _stickies.Sync();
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
        TellRowsShown();
        TrackMenus();
        FocusPendingPart();
        ApplyPendingEdge();
        FindFocusAHome();
        _drag.FindPreviews();
        if (_focus.Node >= 0 && _fields.At(_focus.Node) != null)
        {
            SyncEditor(_focus.Node);
        }

        _documents.Updated();
        if (_focus.Node >= 0 && _nodes[_focus.Node].Part == DocumentPart.Document)
        {
            _documents.Sync(_focus.Node, focused: true);
        }

        _misspellings.Sync(_focus.Node, typed, force: true);
        _matches.Sync();
        _pageSelection.Refresh();
        _semanticChanges++;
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
            PassFadeAround(index);
            node.Appears = false;
            ref readonly Transition transition = ref _ownMotions[index].Transition;
            if (transition.Kind != TransitionKind.Morph)
            {
                src.Transitioned = true;
                src.By = transition;
                Enter(index, in transition, src.Rect);
                continue;
            }

            _arrivals.Of(index).MorphFrom = found + 1;
            SpringSpec spec = node.OwnSpring ? node.Spring : MorphSpring;
            Send(CompositorCommand.Set(index + 1, VisualProperty.Fill, src.Fill.ToVector4(), Now));
            Send(CompositorCommand.Animate(index + 1, VisualProperty.Fill, node.SentFill.ToVector4(), spec, Now));
            Send(CompositorCommand.Set(index + 1, VisualProperty.CornerRadius, new Vector4(src.Radius, 0, 0, 0), Now));
            var radius = new Vector4(node.SentRadius, 0, 0, 0);
            Send(CompositorCommand.Animate(index + 1, VisualProperty.CornerRadius, radius, spec, Now));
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
                Send(CompositorCommand.Set(index + 1, VisualProperty.Fill, default, Now));
                Send(CompositorCommand.Set(index + 1, VisualProperty.BorderWidth, default, Now));
                Send(CompositorCommand.Set(index + 1, VisualProperty.ShadowColor, default, Now));
                Send(CompositorCommand.Set(index + 1, VisualProperty.GradientColor, default, Now));
                if (_sentEffects[index].IsGlass)
                {
                    Send(CompositorCommand.Set(index + 1, VisualProperty.GlassLook, default, Now));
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
            Send(CompositorCommand.Set(node + 1, VisualProperty.Transform, from, Now));
            Send(CompositorCommand.Animate(node + 1, VisualProperty.Transform, new Vector4(0, 0, 1, 1), spec, Now));
        }

        if (transition.Kind != TransitionKind.Push)
        {
            Send(CompositorCommand.Set(node + 1, VisualProperty.Opacity, default, Now));
            var opacity = new Vector4(_nodes[node].SentOpacity, 0, 0, 0);
            Send(CompositorCommand.Animate(node + 1, VisualProperty.Opacity, opacity, spec, Now));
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
                Send(CompositorCommand.Animate(node + 1, VisualProperty.Transform, to, spec, Now));
            }
        }
        // The old one fades quicker than the new one comes, so the two aren't half there together for long.
        SpringSpec fade = transition.Kind == TransitionKind.None
            ? default
            : new SpringSpec(spec.Duration * LeaveFade, 0);
        Send(CompositorCommand.Retire(node + 1, Now, fade, fadeOut: transition.Kind != TransitionKind.Push));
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
                float endward = AppLanguage.IsRightToLeft ? -dx : dx; // the end is the left right to left
                return transition.From switch
                {
                    TransitionEdge.End => new Vector4(sign * endward, 0, 1, 1),
                    TransitionEdge.Start => new Vector4(-sign * endward, 0, 1, 1),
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
                ? RowPlaces.TopOf(ref _nodes[list], rowNode.RowIndex) - RowPlaces.TopOf(ref _nodes[list], row)
                : 0;
            run = -1;
            return;
        }

        ref Arrival arrival = ref _arrivals.Of(child);
        arrival.EnterGeneration = _generation;
        if (carried != 0)
        {
            arrival.EnterShift = carried;
            arrival.EnterFades = false;
            return;
        }

        if (run < 0)
        {
            run = row;
        }

        float stride = _nodes[list].VRowHeight + _nodes[list].Layout.Gap;
        arrival.EnterShift = RowPlaces.TopOf(ref _nodes[list], run) - stride - RowPlaces.TopOf(ref _nodes[list], row);
        arrival.EnterFades = true;
    }

    // A row going from a list whose rows move: it and all it places slide by dy and fade out under ghost ids.
    private void LeaveRow(int index, float dy, in SpringSpec spring)
    {
        ref Node node = ref _nodes[index];
        if (node.HasSentRect)
        {
            RectF rect = node.SentRect;
            var slid = new Vector4(rect.X, rect.Y + dy, rect.Width, rect.Height);
            Send(CompositorCommand.Animate(index + 1, VisualProperty.Bounds, slid, spring, Now));
        }

        var fade = new SpringSpec(spring.Duration * RowLeaveFade, 0);
        Send(CompositorCommand.Retire(index + 1, Now, fade, fadeOut: true));
        for (int child = node.FirstChild; child >= 0; child = _nodes[child].NextSibling)
        {
            LeaveRow(child, dy, spring);
        }
    }

    // What goes from a parent still on screen fades out where it was, as what appears fades in (Appears), when it
    // moves, by its own Animate in a parent that doesn't too: not a popup (its own fade), a virtual list's row
    // (LeaveRow) or what typing or a hold took.
    private bool Disappears(int index, int parent)
    {
        ref Node node = ref _nodes[index];
        return node.Animated && _animateLayout && node.HasSentRect && node.HasSentPaint && !node.Overlay
            && _nodes[parent].HasSentRect && !_nodes[parent].Virtual;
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
            RectF area = _onScreen.MayShowIn(parent);
            // In a parent that doesn't move, what follows takes its place at once: fading there, it would be under it.
            bool covered = !_nodes[parent].Animated && Followed(old, parent);
            if (covered || !_onScreen.MayShow(old, in area))
            {
                RemoveSubtree(old);
                continue;
            }

            RemoveUnseen(old, in area);
            ShrinkOut(old, parent);
            FadeOutSubtree(old, new SpringSpec(_nodes[old].Spring.Duration * RowLeaveFade, 0));
            RemoveSubtree(old);
        }

        _leaving.Clear();
    }

    // What is in an element that fades out but can't be seen goes at once: a page of thousands of rows left fades
    // the few on screen, not a spring for every element of it.
    private void RemoveUnseen(int index, in RectF area)
    {
        int kept = -1;
        RectF within = _onScreen.AreaIn(index, in area);
        for (int child = _nodes[index].FirstChild; child >= 0;)
        {
            int next = _nodes[child].NextSibling;
            if (_onScreen.MayShow(child, in within))
            {
                RemoveUnseen(child, in within);
                kept = child;
            }
            else
            {
                RemoveSubtree(child);
                if (kept < 0)
                {
                    _nodes[index].FirstChild = next;
                }
                else
                {
                    _nodes[kept].NextSibling = next;
                }
            }

            child = next;
        }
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
        Send(CompositorCommand.Animate(index + 1, VisualProperty.Bounds, closed, node.Spring, Now));
        Send(CompositorCommand.Set(index + 1, VisualProperty.Reveal, new Vector4(1, 0, 0, 0), Now));
    }

    private void FadeOutSubtree(int node, in SpringSpec fade)
    {
        Send(CompositorCommand.Retire(node + 1, Now, fade, fadeOut: true));
        for (int child = _nodes[node].FirstChild; child >= 0; child = _nodes[child].NextSibling)
        {
            FadeOutSubtree(child, fade);
        }
    }

    // Each visual fades out under a ghost id (a retire takes along only what the visual clips, so each is sent).
    private void RetireSubtree(int node)
    {
        Send(CompositorCommand.Retire(node + 1, Now));
        for (int child = _nodes[node].FirstChild; child >= 0; child = _nodes[child].NextSibling)
        {
            RetireSubtree(child);
        }
    }

    // From clear to the value: a fade, at once with the morph.
    private void FadeIn(int node, VisualProperty property, Vector4 value)
    {
        Vector4 from = property == VisualProperty.Opacity ? default : value with { W = 0 };
        Send(CompositorCommand.Set(node + 1, property, from, Now));
        Send(CompositorCommand.Animate(node + 1, property, value, MorphFade, Now));
    }

    // The window's background, selection and scrollbar colours come from the theme, sent on the first update and
    // whenever it changes (an app that calls SetBackground itself should do so after that).
    private void SendTheme(Theme theme)
    {
        _theme = theme;
        _themeSent = true;
        SpringSpec fade = _themeFade ? ThemeFade : default;
        Send(CompositorCommand.Background(theme.Background, Now, fade));
        Send(CompositorCommand.Chrome(ChromeColor.Selection, theme.Selection, Now, fade));
        Send(CompositorCommand.Chrome(ChromeColor.Scrollbar, theme.Scrollbar, Now, fade));
        Send(CompositorCommand.Chrome(ChromeColor.ScrollbarActive, theme.ScrollbarActive, Now, fade));
        ColorF barHover = theme.ScrollbarHover.A > 0 ? theme.ScrollbarHover : theme.Scrollbar;
        Send(CompositorCommand.Chrome(ChromeColor.ScrollbarHover, barHover, Now, fade));
        ColorF spellError = theme.SpellError.A > 0 ? theme.SpellError : theme.Error;
        Send(CompositorCommand.Chrome(ChromeColor.SpellError, spellError, Now, fade));
        ColorF match = theme.Match.A > 0 ? theme.Match : theme.Warning with { A = 0.3f };
        Send(CompositorCommand.Chrome(ChromeColor.Match, match, Now, fade));
        Send(CompositorCommand.Chrome(ChromeColor.WindowText, theme.Text, Now, fade));
        ColorF tint = theme.Background with { A = Math.Clamp(theme.DesktopTint, 0, 1) };
        Send(CompositorCommand.Chrome(ChromeColor.DesktopTint, tint, Now, fade));
    }

    // After a theme switch: the focus ring and disabled opacity are the tree's, not the description's, so every
    // painted node is checked (SyncPaint sends only what differs). Runs once per switch.
    private void RepaintAll()
    {
        for (int node = 0; node < _nodes.Capacity; node++)
        {
            if (_nodes[node].Alive && _nodes[node].HasSentPaint)
            {
                SyncPaint(node, interaction: false);
            }
        }
    }

    // What grows from another is there from the start, so a page it comes with doesn't fade in as one: what is
    // beside it does, at each level down to it.
    private void PassFadeAround(int index)
    {
        int parent = _nodes[index].Parent;
        if (parent < 0 || _nodes[parent].HasSentRect)
        {
            return;
        }

        PassFadeAround(parent);
        ref Node container = ref _nodes[parent];
        if (!container.Appears)
        {
            return;
        }

        container.Appears = false;
        if (container.SentFill.A > 0)
        {
            FadeIn(parent, VisualProperty.Fill, container.SentFill.ToVector4());
        }

        for (int child = container.FirstChild; child >= 0; child = _nodes[child].NextSibling)
        {
            _nodes[child].Appears = !_nodes[child].Overlay;
        }
    }

    // A page that goes takes along the tile the page that comes grows from: once what came is known, each element it
    // wants is taken out of what goes, to be paired as one that went by itself is.
    private void TakeLeavingMorphs()
    {
        if (_morphToCount == 0)
        {
            return;
        }

        foreach ((int old, int _) in _leaving)
        {
            TakeMorphsIn(old);
        }
    }

    private void TakeMorphsIn(int index)
    {
        int kept = -1;
        for (int child = _nodes[index].FirstChild; child >= 0;)
        {
            int next = _nodes[child].NextSibling;
            if (_nodes[child].HasSentRect && _nodes[child].HasSentPaint && IsMorphWanted(_nodes[child].Paint.Morph))
            {
                AddMorphSource(child);
                if (kept < 0)
                {
                    _nodes[index].FirstChild = next;
                }
                else
                {
                    _nodes[kept].NextSibling = next;
                }
            }
            else
            {
                TakeMorphsIn(child);
                kept = child;
            }

            child = next;
        }
    }

    private bool IsMorphWanted(long key)
    {
        if (key == 0)
        {
            return false;
        }

        for (int target = 0; target < _morphToCount; target++)
        {
            ref Node node = ref _nodes[_morphTo[target]];
            if (node.Alive && node.Paint.Morph == key)
            {
                return true;
            }
        }

        return false;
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
        int replacer = _arrivals[index].ReplacedBy;
        _morphFrom[_morphFromCount++] = new MorphSource
        {
            Key = replacer != 0 ? 0 : node.Paint.Morph,
            Node = index,
            Rect = node.SentRect,
            InWindow = _onScreen.ToWindow(index, node.SentRect),
            Fill = node.SentFill,
            Radius = node.SentRadius,
            Matched = replacer != 0,
            Replacer = replacer,
        };
        // What stopped looping (a spinner that becomes a button again) grows from its box, as a morph does.
        if (replacer != 0 && !_arrivals[index].ReplacerLoops)
        {
            _arrivals.Of(replacer - 1).MorphFrom = _morphFromCount;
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
                Send(CompositorCommand.Animate(old + 1, VisualProperty.Transform, pose, spec, Now));
                var fade = new SpringSpec(spec.Duration * LeaveFade, 0);
                Send(CompositorCommand.Retire(old + 1, Now, fade, fadeOut: true));
                for (int child = _nodes[old].FirstChild; child >= 0; child = _nodes[child].NextSibling)
                {
                    RetireSubtree(child);
                }

                if (_nodes[replacement].HasSentPaint)
                {
                    FadeIn(replacement, VisualProperty.Opacity, new Vector4(_nodes[replacement].SentOpacity, 0, 0, 0));
                    if (_ownMotions[replacement].SentLoop.X != 0)
                    {
                        var halfSize = new Vector4(0, 0, 0.5f, 0.5f);
                        int visual = replacement + 1;
                        Send(CompositorCommand.Set(visual, VisualProperty.Transform, halfSize, Now));
                        Send(CompositorCommand.Animate(visual, VisualProperty.Transform, IdentityPose, spec, Now));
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
    private void ResizeBeside(int size)
    {
        _clicks.Resize(size);
        _extras.Resize(size);
        _sentEffects.Resize(size);
        _ownMotions.Resize(size);
        _pictures.Resize(size);
        _arrivals.Resize(size);
        _linkMessages.Resize(size);
        _dismiss.Resize(size);
        _contextMenus.Resize(size);
        _middleClicks.Resize(size);
        _scrolled.Resize(size);
        _selectAlls.Resize(size);
        _copies.Resize(size);
        _changes.Resize(size);
        _drops.Resize(size);
        _resizes.Resize(size);
        _moves.Resize(size);
        _fileDrops.Resize(size);
        Array.Resize(ref _tooltips, size);
        Array.Resize(ref _tooltipImages, size);
        Array.Resize(ref _tooltipImageSizes, size);
        _inputs.Resize(size);
        Array.Resize(ref _tags, size);
        Array.Resize(ref _labels, size);
        Array.Resize(ref _labelChars, size);
        Array.Resize(ref _labelLengths, size);
        Array.Resize(ref _sources, size);
        Array.Resize(ref _a11y, size);
        Array.Resize(ref _images, size);
        _layout.Grids.Resize(size);
    }

    private int CreateNode(int parent, long key)
    {
        int index = _nodes.Add(parent, key);
        if (_labels.Length != _nodes.Capacity)
        {
            ResizeBeside(_nodes.Capacity);
        }

        ElementsMadeOrRemoved++;
        ref Node node = ref _nodes[index];
        node.SentOrder = -1;
        node.SentClip = -1;
        node.SentOpacity = 1; // a new visual's, which has no fill, border or radius: only what differs is sent
        node.AnchorNode = -1;
        node.Parts = Features.All;
        _tooltips[index] = null;
        _tooltipImages[index] = null;
        DropInput(index);
        _tags[index] = null;
        _labels[index] = null;
        _labelLengths[index] = 0;
        _sources[index] = default;
        _a11y[index] = default;
        _images[index] = null;
        node.IsNew = node.MeasureDirty = node.ArrangeDirty = true;
        Send(CompositorCommand.Create(index + 1, Now));
        return index;
    }

    /// <summary>Popups fade in when they open and out when they close, where their motion is on.</summary>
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
        public RectF InWindow;          // the same where it was seen: scrolled, moved and scaled by what it was in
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

    private void SyncGridTracks(int index, ref ElementDesc<TMsg> desc)
    {
        GridDesc grid = desc.Layout.Grid ? _render.Grids[desc.Grid] : default;
        ReadOnlySpan<Track> columns = _renderTracks.AsSpan(grid.ColumnStart, grid.ColumnCount);
        ReadOnlySpan<Track> rows = _renderTracks.AsSpan(grid.RowStart, grid.RowCount);
        if (_layout.Grids.SetTracks(index, columns, rows))
        {
            _nodes.MarkDirty(index);
        }
    }

    // What it shows as last sent, to change; made for the first it shows.
    private ref SentPicture PictureOf(ref Node node, int index)
    {
        node.HasPicture = true;
        return ref _pictures.Of(index);
    }

    // Whether it draws an icon or a plot, in its text's colour.
    private bool DrawsShape(int index) =>
        _nodes[index].HasPicture && (_pictures[index].PathId != 0 || _pictures[index].PlotId != 0);

    private void SyncImage(ref Node node, int index, ref ElementDesc<TMsg> desc)
    {
        ref readonly PictureDesc picture = ref _render.Pictures[desc.Picture];
        if (!picture.Surface.Same(_pictures[index].Surface))
        {
            PictureOf(ref node, index).Surface = picture.Surface;
            _sender.Surface(index + 1, picture.Surface);
        }

        ImageSource? image = picture.Image;
        _images[index] = image;
        if (image == null && !node.HasPicture)
        {
            return;
        }

        ref SentPicture sent = ref PictureOf(ref node, index);
        int id = image?.Id ?? 0;
        ImageState state = image?.State ?? ImageState.Loading;
        bool hasPixels = image?.HasPixels ?? false;
        bool changed = id != sent.ImageId || state != sent.ImageState || hasPixels != sent.HasImagePixels;
        if (!changed && (id == 0 || (picture.Fit == sent.Fit && picture.Pixelated == sent.Pixelated)))
        {
            return;
        }

        if (changed)
        {
            _nodes.MarkDirty(index);
        }

        if (image is { State: ImageState.Ready })
        {
            sent.Size = image.Size;
        }
        else if (sent.ImageState == ImageState.Ready)
        {
            sent.Size = default;
        }

        sent.ImageId = id;
        sent.ImageState = state;
        sent.HasImagePixels = hasPixels;
        sent.Fit = picture.Fit;
        sent.Pixelated = picture.Pixelated;
        Send(CompositorCommand.Image(index + 1, id, picture.Fit, (int)state, Now, picture.Pixelated));
    }

    /// <summary>Sends the icon's path when it changed; a new view box size lays out again.</summary>
    /// <returns>Whether it became or stopped being an icon.</returns>
    private bool SyncPath(ref Node node, int index, ref ElementDesc<TMsg> desc)
    {
        VectorPath? path = _render.Pictures[desc.Picture].IconPath;
        int id = path?.Id ?? 0;
        if (id == _pictures[index].PathId)
        {
            return false;
        }

        ref SentPicture sent = ref PictureOf(ref node, index);
        bool toggled = id == 0 != (sent.PathId == 0);
        Vector2 size = path == null ? default : new Vector2(path.ViewBox.Width, path.ViewBox.Height);
        if (size != sent.Size)
        {
            _nodes.MarkDirty(index);
        }

        sent.Size = size;
        sent.PathId = id;
        sent.IconPath = path;
        Send(CompositorCommand.Path(index + 1, id, Now));
        return toggled;
    }

    /// <summary>Sends a plot's points when its series, its version or its style changed.</summary>
    /// <returns>Whether it became or stopped being a plot.</returns>
    private bool SyncPlot(ref Node node, int index, ref ElementDesc<TMsg> desc)
    {
        ref readonly PictureDesc picture = ref _render.Pictures[desc.Picture];
        PlotSeries? series = picture.Plot;
        int id = series?.Id ?? 0;
        if (id == 0 && _pictures[index].PlotId == 0)
        {
            return false;
        }

        ref SentPicture sent = ref PictureOf(ref node, index);
        if (id == sent.PlotId && series!.Version == sent.PlotVersion && picture.PlotWidth == sent.PlotWidth
            && picture.PlotArea == sent.PlotArea && picture.PlotEven == sent.PlotEven)
        {
            return false;
        }

        bool toggled = id == 0 != (sent.PlotId == 0);
        sent.PlotId = id;
        if (series == null)
        {
            Send(CompositorCommand.Rects(index + 1, 0, Now));
            return toggled;
        }

        sent.PlotVersion = series.Version;
        sent.PlotWidth = picture.PlotWidth;
        sent.PlotArea = picture.PlotArea;
        sent.PlotEven = picture.PlotEven;
        ReadOnlySpan<float> values = series.Values;
        Send(CompositorCommand.Rects(index + 1, values.Length + 1, Now));
        float even = picture.PlotEven ? 1 : 0;
        Send(CompositorCommand.Rect(
            index + 1, CommandKind.PlotStyle, picture.PlotWidth, picture.PlotArea, even, 0, Now));
        for (int i = 0; i < values.Length; i++)
        {
            Send(CompositorCommand.Rect(
                index + 1, CommandKind.PlotPoint, series.XOf(i), series.YOf(values[i]), 0, 0, Now));
        }

        return toggled;
    }

    /// <summary>After an update: a disabled element loses hover, press, focus and any drag in progress.</summary>
    private void DropDisabledInteraction()
    {
        if (_focus.Node >= 0 && _nodes[_focus.Node].Disabled)
        {
            SetFocus(-1);
        }

        if (_pointer.Hovered >= 0 && _nodes[_pointer.Hovered].Disabled)
        {
            int hovered = _pointer.Hover(-1);
            SyncInteraction(hovered);
            SyncHoverAround(hovered);
        }

        if (_pointer.Pressed >= 0 && _nodes[_pointer.Pressed].Disabled)
        {
            SyncInteraction(_pointer.Release());
        }

        if (_heldDrag.Node >= 0 && _nodes[_heldDrag.Node].Disabled)
        {
            GiveUpHeld();
        }

        if (_fields.Dragged >= 0 && _nodes[_fields.Dragged].Disabled)
        {
            _fields.Release();
        }
    }

    // A button enabled under a pointer at rest lights as it is, and a row shows its actions: nothing may move on the
    // screen for it, and the hover is otherwise looked at again only when something does.
    private void HoverAgain()
    {
        if (_pointer.Hit >= 0 && !DragActive)
        {
            HoverOver(_pointer.Hit, still: true);
        }
    }

    // Whether it's in a row of a virtual list that is out of the rows the list now makes: scrolled away, not deleted.
    private bool IsInRowScrolledOut(int index)
    {
        for (int row = index, list = _nodes[index].Parent; list >= 0; row = list, list = _nodes[list].Parent)
        {
            if (_nodes[list].Virtual)
            {
                int place = _nodes[row].RowIndex;
                return _nodes[list].Alive && (place < _nodes[list].VFirst || place >= _nodes[list].VEnd);
            }
        }

        return false;
    }

    private void RemoveSubtree(int index)
    {
        _pageSelection.Leave(index);

        // A presented popup fades out under ghost ids in the compositor; the removals below then miss. With its motion
        // off (MotionMode.Off, Snap) it goes at once, as it came.
        if (_nodes[index].Overlay && _nodes[index].HasSentPaint && PopupTransitions && _nodes[index].Animated)
        {
            Send(CompositorCommand.Retire(index + 1, Now));
        }

        for (int child = _nodes[index].FirstChild; child >= 0;)
        {
            int next = _nodes[child].NextSibling;
            RemoveSubtree(child);
            child = next;
        }

        ref Node node = ref _nodes[index];
        _nodes.Remove(index);
        if (node.Virtual)
        {
            _virtualByPath.Remove(node.Path);
        }

        _sections.Drop(index);
        if (node.WidthAskCount > 0)
        {
            _askedByPath.Remove(node.Path);
            node.WidthAskCount = 0;
        }

        node.Virtual = false;
        _pointer.Forget(index);
        _scrollbars.Forget(index);

        node.HasReveals = false;
        node.HasSharers = false;
        node.HasFollower = node.PinnedCells = false;
        if (_focus.Node == index)
        {
            // the list holds it while the row is away
            bool rowLeft = IsListRow(index) && _nodes[node.Parent].Alive;
            _focus.Leave(list: rowLeft ? node.Parent : -1, scrolledOut: IsInRowScrolledOut(index));
        }

        _focus.Forget(index);
        bool rowGoes = _menus.GoesBackTo(index)
            && IsListRow(index)
            && _nodes[node.Parent].Alive
            && RowsAt(node.Parent)!.RowNow >= 0;
        _menus.Forget(index, list: rowGoes ? node.Parent : -1);
        if (_heldDrag.Node == index)
        {
            GiveUpHeld();
        }

        if (_moveOwner == index)
        {
            _moveOwner = -1;
        }

        _drag.Forget(index);
        if (_dropRow == index)
        {
            _dropRow = -1;
        }

        _dragScroll.Forget(index);
        _tooltips[index] = null;
        _tooltipImages[index] = null;
        if (node.HasInput)
        {
            DropInput(index);
            node.HasInput = false;
        }

        LetGo(index, ref node);
        node.Overlay = false;
        ElementsMadeOrRemoved++;
        Send(CompositorCommand.Remove(index + 1, Now));
    }

    // What a removed element held goes with it, not when its place is next taken.
    private void LetGo(int index, ref Node node)
    {
        if ((node.Parts & Features.Handlers) != 0)
        {
            TakeHandlers(ref node, index, 0);
        }

        _tags[index] = null;
        _images[index] = null;
        _labels[index] = null;
        _labelLengths[index] = 0;
        _a11y[index] = default;
        _extras.Drop(index);
        _sentEffects.Drop(index);
        _ownMotions.Drop(index);
        _pictures.Drop(index);
        _arrivals.Drop(index);
        _marks.Forget(index);
        _fields.Drop(index);
        _fieldDrawing.Drop(index);
        _documents.Drop(index);
        _matches.Drop(index);
        _misspellings.Drop(index);
        VirtualList.LetGo(ref node.List);
        ReleaseText(index);
    }

    private void ReleaseText(int node)
    {
        if (_nodes[node].TextLayout is not { } spare)
        {
            return;
        }

        _spareTexts.Add(spare);
        _nodes[node].TextLayout = null;
    }

    private TextLayout SpareText(int length) =>
        _spareTexts.TakeFitting(length) ?? _spareTexts.TakeLargest(length) ?? new TextLayout();

    // A new element's text finds the spare that held it last, shaped and broken as it was: a page come back to.
    private bool TakeSameText(int index, ReadOnlySpan<char> text, in TextStyle style)
    {
        if (_nodes[index].TextLayout != null || _spareTexts.TakeSame(text, in style) is not { } same)
        {
            return false;
        }

        _nodes[index].TextLayout = same;
        return true;
    }

    // A text that outgrows its layout trades it for a spare that holds it, if there is one, and only
    // grows a layout when none does. Best fit hands a short label the smallest spare that holds it; a
    // table cell laid out for a short client name and then given a longer one grew that layout, one cell
    // each time a filter brought the rows back, while larger spares sat unused.
    private bool TradeText(int node, ref TextLayout layout, int length)
    {
        if (layout.Capacity >= length || _spareTexts.TakeFitting(length) is not { } spare)
        {
            return false;
        }

        _spareTexts.Add(layout);
        _nodes[node].TextLayout = layout = spare;
        return true;
    }

    // Text ---------------------------------------------------------------------------------------

    // Where a text not arranged yet is broken: at the width its element is given, else where it was before.
    private static float FirstWrap(in LayoutStyle layout, float before)
    {
        float given = WrapWidth(in layout);
        return given > 0 ? given : before;
    }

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
    private void ReconcileSpan(ref Node node, int index, ref ElementDesc<TMsg> desc)
    {
        if (node.HasText)
        {
            ClearText(ref node, index);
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
            _nodes.MarkDirty(parent);
        }
    }

    private void ClearSpan(ref Node node, int index)
    {
        node.IsSpan = false;
        if (node.HasSentText)
        {
            Send(CompositorCommand.Text(index + 1, 0, 0, 0, Now));
        }

        if (node.HasSentText)
        {
            Send(CompositorCommand.Rects(index + 1, 0, Now));
        }

        node.HasSentText = false;
        node.HasSentTextColor = false;
        _nodes.MarkDirty(index);
    }

    // Whether a style is the one a node has, bit for bit: a record struct's Equals takes the other by value, a copy of
    // 512 bytes for a paint, and compares field by field, both for each element on each update. Only 0 and -0 differ
    // from it, and then the style is sent again.
    private static bool SameBits<T>(in T kept, in T given)
        where T : unmanaged =>
        MemoryMarshal.AsBytes(new ReadOnlySpan<T>(in kept)).SequenceEqual(
            MemoryMarshal.AsBytes(new ReadOnlySpan<T>(in given)));

    // Stores the rarer paint an element has, and says whether it changed. One with none left drops what it had: its
    // paint's flags, changed too, say so.
    private bool TakeExtras(int index, int slot)
    {
        if (slot == 0)
        {
            _extras.Drop(index);
            return false;
        }

        ref readonly PaintExtras given = ref _render.Extras[slot];
        if (SameBits(in _extras[index], in given))
        {
            return false;
        }

        _extras.Set(index, given);
        return true;
    }

    // Stores the messages an element delivers, from its slot in the render's, or clears them where it had some and has
    // none now (slot 0). Most elements have none and never come here; a new node does, as its place may hold what the
    // node that had it before left.
    private void TakeHandlers(ref Node node, int index, int slot)
    {
        ref readonly HandlerDesc<TMsg> given = ref _render.Handlers[slot];
        bool isNew = node.IsNew;
        // Stored without asking: a control's own message and a list's edges come with no flag.
        node.HasClick = given.HasClick;
        node.HasChange = given.HasChange;
        if (slot == 0)
        {
            _clicks.Drop(index);
            _changes.Drop(index);
        }
        else
        {
            _clicks.Set(index, given.Click);
            _changes.Set(index, given.Change);
        }

        KeepHandler(_contextMenus, index, given.ContextMenu, given.HasContextMenu, ref node.HasContextMenu, isNew);
        KeepHandler(_middleClicks, index, given.MiddleClick, given.HasMiddleClick, ref node.HasMiddleClick, isNew);
        KeepHandler(_dismiss, index, given.Dismiss, given.HasDismiss, ref node.HasDismiss, isNew);
        KeepHandler(_drops, index, given.Drop, given.HasDrop, ref node.HasDrop, isNew);
        KeepHandler(_fileDrops, index, given.FileDrop, given.HasFileDrop, ref node.HasFileDrop, isNew);
        KeepHandler(_resizes, index, given.Resize, given.HasResize, ref node.HasResize, isNew);
        KeepHandler(_moves, index, given.Moved, given.HasMoved, ref node.HasMoved, isNew);
        KeepHandler(_selectAlls, index, given.SelectAll, given.HasSelectAll, ref node.HasSelectAll, isNew);
        KeepHandler(_copies, index, given.Copy, given.HasCopy, ref node.HasCopy, isNew);
        KeepHandler(_linkMessages, index, given.LinkMessage, given.HasLinkMessage, ref node.HasLinkMessage, isNew);
        KeepHandler(_scrolled, index, given.Scrolled, given.HasScrolled, ref node.HasScrolled, isNew);
        if (given.HasScrolled)
        {
            _scrollWatchers.Add(index);
        }
    }

    // Stores the message of one kind, where the element has one or had one to clear, and whether it has one.
    private static void KeepHandler(
        NodeStore<TMsg> handlers, int index, in TMsg handler, bool has, ref bool had, bool isNew)
    {
        if (has)
        {
            handlers.Set(index, handler);
        }
        else if (had || isNew)
        {
            handlers.Drop(index);
        }

        had = has;
    }

    private void ReconcileText(ref Node node, int index, ElementDesc<TMsg>[] items, ref ElementDesc<TMsg> desc)
    {
        ref readonly SpanDesc span = ref _render.Spans[desc.Span];
        if (span.IsParagraph || node.IsParagraph)
        {
            node.IsParagraph = span.IsParagraph;
            _paragraphStart = desc.TextStart;
            if (span.IsParagraph)
            {
                ReconcileParagraph(ref node, index, items, ref desc);
                return;
            }
        }

        node.HasText = true;
        ref readonly FieldDesc field = ref _render.Fields[desc.Field];
        TextEditor? editor = field.ReadsEditor ? field.Editor : null;
        ReadOnlySpan<char> text = editor != null ? editor.Text : _chars.AsSpan(desc.TextStart, desc.TextLength);
        // New, or text again after none: a spare knows nothing of this node.
        bool same = editor == null && TakeSameText(index, text, in desc.Text);
        bool fresh = !same && _nodes[index].TextLayout == null;
        TextLayout layout = _nodes[index].TextLayout ??= SpareText(text.Length);
        TextLine firstLine = fresh || same || layout.LineCount == 0 ? default : layout.Lines[0];
        // Once arranged, the wrap width is the arranged content width (kept by Arrange); before
        // that, the best guess is a fixed or maximum width, or where the text was broken when last shown.
        float wrap = 0;
        if (desc.Text.Wrap)
        {
            bool arranged = !fresh && !node.IsNew && node.HasRect;
            wrap = arranged ? layout.WrapWidth : FirstWrap(in desc.Layout, same ? layout.WrapWidth : 0);
        }

        node.NewWords = editor == null && node.HasSentText && !fresh && !same && !text.SequenceEqual(layout.Text);
        fresh |= TradeText(index, ref layout, text.Length);
        // Unchanged label: one span compare and a struct compare, no allocation.
        if (Shaper == null)
        {
            layout.KeepText(text); // no fonts: nothing is shaped, but the semantic tree still has the text
            return;
        }

        bool needsLayout = fresh
            || (node.IsNew && !same)
            || (editor != null
                ? layout.NeedsLayout(editor, desc.Text, wrap)
                : layout.NeedsLayout(text, desc.Text, wrap));
        if (!needsLayout && !same)
        {
            return;
        }

        if (editor != null)
        {
            layout.Layout(Shaper, editor, desc.Text, wrap);
        }
        else if (needsLayout)
        {
            layout.Layout(Shaper, text, desc.Text, wrap);
        }

        node.TextVersion++;
        if (!_layout.KeepsPlace(index, in firstLine))
        {
            _nodes.MarkDirty(index);
            node.ArrangeDirty = true;
        }
    }

    // A superscript or subscript span's size, and how far it is lifted or lowered, as shares of its own size: about
    // where a browser puts sup and sub.
    private const float ScriptScale = 0.75f;
    private const float SuperscriptRise = 1 / 3f;
    private const float SubscriptDrop = 1 / 5f;

    /// <summary>A paragraph is laid out like a label, with one style run per span.</summary>
    private void ReconcileParagraph(ref Node node, int index, ElementDesc<TMsg>[] items, ref ElementDesc<TMsg> desc)
    {
        node.HasText = true;
        ReadOnlySpan<char> text = _chars.AsSpan(desc.TextStart, desc.TextLength);
        bool same = TakeSameText(index, text, in desc.Text);
        bool fresh = !same && _nodes[index].TextLayout == null;
        TextLayout layout = _nodes[index].TextLayout ??= SpareText(text.Length);
        int runs = 0;
        for (int child = desc.FirstChild; child >= 0; child = items[child].NextSibling)
        {
            if (runs == _runScratch.Length)
            {
                Array.Resize(ref _runScratch, runs * 2);
            }

            ref ElementDesc<TMsg> span = ref items[child];
            (float size, float rise) = _render.Spans[span.Span].Script switch
            {
                > 0 => (span.Text.Size * ScriptScale, span.Text.Size * SuperscriptRise),
                < 0 => (span.Text.Size * ScriptScale, -span.Text.Size * SubscriptDrop),
                _ => (span.Text.Size, 0f),
            };
            _runScratch[runs++] = new TextRun(
                span.TextStart + span.TextLength - desc.TextStart,
                span.Text.Font,
                size,
                span.Layout.Padding.Start,
                span.Layout.Padding.End,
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
            bool arranged = !fresh && !node.IsNew && node.HasRect;
            wrap = arranged ? layout.WrapWidth : FirstWrap(in desc.Layout, same ? layout.WrapWidth : 0);
        }

        fresh |= TradeText(index, ref layout, text.Length);
        if (Shaper == null)
        {
            layout.KeepText(text);
            return;
        }

        bool needsLayout = fresh || (node.IsNew && !same) || layout.NeedsLayout(text, desc.Text, wrap, runSpan);
        if (!needsLayout && !same)
        {
            return;
        }

        if (needsLayout)
        {
            layout.Layout(Shaper, text, desc.Text, wrap, runSpan);
        }

        node.TextVersion++;
        _nodes.MarkDirty(index);
        node.ArrangeDirty = true;
    }

    // A node that no longer shows text gives its layout back, so a long one isn't kept by a box.
    private void ClearText(ref Node node, int index)
    {
        node.HasText = false;
        ReleaseText(index);
        _nodes.MarkDirty(index);
        _marks.Clear(index);
        if (node.HasSentText)
        {
            Send(CompositorCommand.Text(index + 1, 0, 0, 0, Now));
        }

        node.HasSentText = false;
        node.HasSentTextColor = false;
    }

    /// <summary>Places shaped glyphs in the arranged content box and sends them if anything changed.</summary>
    private void SyncText(int index)
    {
        ref Node node = ref _nodes[index];
        TextLayout? layout = _nodes[index].TextLayout;
        if (!node.HasText || layout == null || Shaper == null)
        {
            return;
        }

        ref LayoutStyle nodeLayout = ref node.Layout;
        var box = new Vector4(
            node.Rect.X + nodeLayout.Padding.LeftOnScreen(node.Mirrors) - node.SentRect.X - (node.Field?.ScrollX ?? 0),
            node.Rect.Y + nodeLayout.Padding.Top - node.SentRect.Y,
            MathF.Max(0, node.Rect.Width - nodeLayout.Padding.Horizontal),
            MathF.Max(0, node.Rect.Height - nodeLayout.Padding.Vertical));
        if (node.HasSentText
            && node.SentTextVersion == node.TextVersion
            && (node.SentTextBox == box || PlacesAlike(in node, layout, box))
            && node.Marks is not { Stale: true }
            && !_fieldDrawing.HasChanged(index, layout))
        {
            node.SentTextBox = box;
            return;
        }

        (node.FirstSentLine, node.EndSentLine) = (0, layout.LineCount);
        if (node.IsParagraph)
        {
            layout.ForgetPlaced();
            SyncParagraph(index, layout, layout.Place(Shaper, box.Z, box.W, ref _placed, ref _lineEnds), box);
        }
        else if (node.Field != null)
        {
            // A long document places the lines near what's shown, not all of them.
            layout.ForgetPlaced();
            _fieldDrawing.Send(index, layout, ref _placed, ref _lineEnds, box, Shaper, _theme);
        }
        else
        {
            SendText(in node, index, layout, box);
        }

        node.HasSentText = true;
        node.SentTextVersion = node.TextVersion;
        node.NewWords = false;
        node.SentTextBox = box;
        _marks.Send(index);
    }

    // A paragraph broken again sends only the lines from the first that changed: those above it are there already.
    private void SendText(in Node node, int index, TextLayout layout, Vector4 box)
    {
        var size = new Vector2(box.Z, box.W);
        bool stays = node.HasSentText && (node.SentTextBox.X, node.SentTextBox.Y) == (box.X, box.Y);
        int kept = stays ? layout.LinesAsPlaced(size) : 0;
        int count = layout.Place(Shaper!, box.Z, box.W, ref _placed, ref _lineEnds, kept, layout.LineCount);
        Send(kept > 0
            ? CompositorCommand.TextFrom(index + 1, layout.GlyphCount - count, Now)
            : CompositorCommand.Text(index + 1, count, layout.Style.Font.Value, layout.Style.Size, Now));
        _sender.Glyphs(index + 1, _placed.AsSpan(0, count), box.X, box.Y);
        layout.NotePlaced(size);
    }

    // Whether text sent for one box is where another would have it: a label at the start of a box given another width.
    // A field's caret, selection and scrolling go by its box too, so it's sent again.
    private static bool PlacesAlike(in Node node, TextLayout layout, Vector4 box)
    {
        Vector4 sent = node.SentTextBox;
        return node.Field == null
            && (sent.X, sent.Y) == (box.X, box.Y)
            && layout.PlacesAlike(new Vector2(sent.Z, sent.W), new Vector2(box.Z, box.W));
    }

    /// <summary>
    /// Sends a paragraph's glyphs to its spans, each with its own font and size, and each span's pieces of each
    /// line as its box (fill, border, hit area) with its underline and strikethrough. Glyphs that belong to no span
    /// (an ellipsis) stay on the paragraph's own visual. Spans share the paragraph's bounds, so positions are the same.
    /// </summary>
    private void SyncParagraph(int node, TextLayout layout, int count, Vector4 box)
    {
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
            Send(CompositorCommand.Text(child + 1, to - from, run.Font.Value, run.Size, Now));
            _sender.Glyphs(child + 1, _placed, _runOrder.AsSpan(from, to - from), box.X, box.Y);
            SendSpanRects(child, runIndex, run, from, to, lines, box, dy);
            span.HasSentText = true;
        }

        int own = runs == 0 ? 0 : _runCounts[runs - 1];
        int ownCount = count - own;
        Send(CompositorCommand.Text(node + 1, ownCount, layout.Style.Font.Value, layout.Style.Size, Now));
        _sender.Glyphs(node + 1, _placed, _runOrder.AsSpan(own, ownCount), box.X, box.Y);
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

        Send(CompositorCommand.Rects(span + 1, pieces * perPiece, Now));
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
                        span + 1, CommandKind.BoxRect, x, baseline - boxAbove, width, boxHeight, Now));
                }
                else
                {
                    Send(CompositorCommand.Rect(span + 1, CommandKind.BoxRect, x, top, width, line.Height, Now));
                }

                if ((deco & TextDecoration.Underline) != 0)
                {
                    float underlineTop = baseline + metrics.UnderlineOffset - (metrics.UnderlineThickness * 0.5f);
                    Send(CompositorCommand.Rect(
                        span + 1, CommandKind.LineRect, x, underlineTop, width, metrics.UnderlineThickness, Now));
                }

                if ((deco & TextDecoration.Strikethrough) != 0)
                {
                    float strikeTop = baseline + metrics.StrikeOffset;
                    Send(CompositorCommand.Rect(
                        span + 1, CommandKind.LineRect, x, strikeTop, width, metrics.StrikeThickness, Now));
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
        int node = _nodes.OfVisual(visualId);
        return node >= 0 && _nodes[node].HasText ? _nodes[node].TextLayout : null;
    }

    private void PushScratch(int value)
    {
        if (_scratchTop == _scratch.Length)
        {
            Array.Resize(ref _scratch, _scratch.Length * 2);
        }

        _scratch[_scratchTop++] = value;
    }

    /// <summary>
    /// True if an image this tree shows has finished loading (or failed) since it was last described: re-render, so it
    /// lays out at its natural size and is drawn. An image finishing in another window, or nowhere on screen, is false.
    /// </summary>
    public bool ImagesChanged
    {
        get
        {
            for (int node = 0; node < _nodes.HighWater; node++)
            {
                // A ready DDS can finish decoding for an atlas after its dimensions are known.
                if (_images[node] is { } image && (image.State != _pictures[node].ImageState ||
                    image.HasPixels != _pictures[node].HasImagePixels))
                {
                    return true;
                }
            }

            return false;
        }
    }

    // What the layout asks and tells (ILayoutHost) -------------------------------------------------

    LayoutState? ILayoutHost.OwnLayoutOf(int node) => _inputs[node].Layout;

    void ILayoutHost.Placed(int node)
    {
        SyncBounds(node);
        ref Node placed = ref _nodes[node];
        var size = new Vector2(placed.Rect.Width, placed.Rect.Height);
        if (placed.HasResize && size != placed.ReportedSize)
        {
            placed.ReportedSize = size;
            QueueMessage(_resizes[node]);
        }
    }

    // A border on its start side alone goes to the other side.
    void ILayoutHost.Turned(int node)
    {
        if (_nodes[node].HasSentPaint)
        {
            SyncPaint(node, interaction: false);
        }
    }

    void ILayoutHost.TextPlaced(int node)
    {
        if (_nodes[node].Field != null)
        {
            SyncEditor(node);
        }
        else
        {
            SyncText(node);
        }
    }

    void ILayoutHost.TabChosen(int tab)
    {
        int strip = _nodes[tab].Parent;
        int scroller = _scrollers.Above(strip);
        // In a strip that scrolls, or what scrolls sideways round one: a page it's on stays where it is.
        bool isOwn = scroller == strip || _nodes[strip].Layout.Direction == Axis.Column;
        if (scroller >= 0 && (isOwn || _nodes[scroller].Layout.Scroll == ScrollMode.Horizontal))
        {
            RevealInScroller(tab);
        }
    }

    // Compositor sync ----------------------------------------------------------------------------

    private void SyncBounds(int index)
    {
        ref Node node = ref _nodes[index];
        RectF rect = node.Layout.OffGrid ? node.Rect : _sender.Snap(node.Rect);
        if (node.HasSentRect && node.SentRect == rect)
        {
            return;
        }

        var bounds = new Vector4(rect.X, rect.Y, rect.Width, rect.Height);
        bool enters = _arrivals[index].EnterGeneration == _generation;
        bool parentMorphs = node.Parent >= 0 && _arrivals[node.Parent].MorphGeneration == _generation;
        bool animate = node.Animated && !node.Follow && _animateLayout && node.HasSentRect;
        if (!node.HasSentRect && (_arrivals[index].MorphFrom != 0 || enters || parentMorphs))
        {
            StartMorph(index, ref node, rect, bounds, enters);
        }
        else if (_arrivals[index].MorphGeneration == _generation)
        {
            RestartMorph(index, ref node, rect, bounds);
        }
        else
        {
            MoveWithContainer(index, ref node, rect, bounds, animate);
            Appear(index, ref node, bounds);
            node.Appears = false;
            node.SentRect = rect;
            node.HasSentRect = true;
        }
    }

    // A morph: from where the element it replaces was, to its own place. Its contents start shifted by as much as it
    // does, keeping their own size, and travel with its corner.
    private void StartMorph(int index, ref Node node, RectF rect, Vector4 bounds, bool enters)
    {
        RectF from;
        ref Arrival arrival = ref _arrivals.Of(index);
        if (arrival.MorphFrom != 0)
        {
            // Where it was in the window, as what this is in lays it out: the two may be in different scrollers, or on
            // pages moved or scaled apart.
            RectF src = _onScreen.FromWindow(index, _morphFrom[arrival.MorphFrom - 1].InWindow);
            arrival.MorphFrom = 0;
            arrival.MorphShift = new Vector2(src.X - rect.X, src.Y - rect.Y);
            arrival.MorphSpec = node.OwnSpring ? node.Spring : MorphSpring;
            arrival.MorphSource = src;
            from = src;
        }
        else if (enters)
        {
            // A row coming into a list whose rows move: from EnterShift above or below, with its contents.
            arrival.MorphSource = default;
            arrival.MorphShift = new Vector2(0, arrival.EnterShift);
            arrival.MorphSpec = node.Spring;
            from = new RectF(rect.X, rect.Y + arrival.EnterShift, rect.Width, rect.Height);
        }
        else
        {
            ref readonly Arrival parent = ref _arrivals[node.Parent];
            arrival.MorphSource = default;
            arrival.MorphShift = parent.MorphShift;
            arrival.MorphSpec = parent.MorphSpec;
            from = new RectF(rect.X + arrival.MorphShift.X, rect.Y + arrival.MorphShift.Y, rect.Width, rect.Height);
            if (parent.EnterGeneration == _generation)
            {
                arrival.EnterGeneration = _generation;
                arrival.EnterFades = parent.EnterFades;
                enters = true;
            }
        }

        arrival.MorphGeneration = _generation;
        var start = new Vector4(from.X, from.Y, from.Width, from.Height);
        Send(CompositorCommand.Set(index + 1, VisualProperty.Bounds, start, Now));
        Send(CompositorCommand.Animate(index + 1, VisualProperty.Bounds, bounds, arrival.MorphSpec, Now));
        if (enters && arrival.EnterFades)
        {
            FadeIn(index, VisualProperty.Opacity, new Vector4(node.SentOpacity, 0, 0, 0));
        }

        node.SentRect = rect;
        node.HasSentRect = true;
    }

    // Placed again in the update its morph began (text re-wrapped): the morph starts over from the new place, so the
    // element still travels with the rest. Retargeting the first spring instead left it growing into its size, its
    // text drawn at that size already and what follows it sliding past.
    private void RestartMorph(int index, ref Node node, RectF rect, Vector4 bounds)
    {
        ref readonly Arrival arrival = ref _arrivals[index];
        RectF from = arrival.MorphSource.Width > 0 || arrival.MorphSource.Height > 0
            ? arrival.MorphSource
            : new RectF(rect.X + arrival.MorphShift.X, rect.Y + arrival.MorphShift.Y, rect.Width, rect.Height);
        var start = new Vector4(from.X, from.Y, from.Width, from.Height);
        Send(CompositorCommand.Set(index + 1, VisualProperty.Bounds, start, Now));
        Send(CompositorCommand.Animate(index + 1, VisualProperty.Bounds, bounds, arrival.MorphSpec, Now));
        node.SentRect = rect;
    }

    // Whether this marks the tab or segment it marked before, one that doesn't spring on its own.
    private bool StaysOnItsTab(ref readonly Node node)
    {
        int tab = node.TabIndicator && node.HasSentRect ? node.OptionIndex - 1 : -1;
        return tab >= 0 && _nodes[tab].Parent == node.Parent && _nodes[tab].Checked && !_nodes[tab].Animated;
    }

    // Bare text that takes more or less room where it stands, a number gaining a digit or the label beside it. Its
    // new words are drawn at once, so there is nothing to see in gliding to their width, and a page of numbers that
    // change many times a second would never rest. What it pushes along still glides.
    private static bool GrowsInPlace(ref readonly Node node, RectF rect)
    {
        RectF sent = node.SentRect;
        if (!node.HasText || node.Field != null || node.OwnSpring || !node.HasSentRect || !IsBare(in node)
            || rect.Y != sent.Y || rect.Height != sent.Height)
        {
            return false;
        }

        // Snapping to the pixel grid leaves the edge it keeps a rounding error away.
        const float Rounding = 0.01f;
        bool grew = rect.X <= sent.X + Rounding && rect.Right >= sent.Right - Rounding;
        bool shrank = rect.X >= sent.X - Rounding && rect.Right <= sent.Right + Rounding;
        return rect.X == sent.X || (node.NewWords && (grew || shrank));
    }

    // Nothing drawn round it, now or under the pointer, that would show its width.
    private static bool IsBare(ref readonly Node node) =>
        node.Paint.Fill.A == 0
        && node.Paint.BorderWidth == 0
        && !node.Paint.HasHoverFill
        && !node.Paint.HasPressedFill
        && !node.HasSentEffects;

    // What marks the selected tab or segment stretches: its leading edge goes on a quick spring, the trailing one
    // catches up. Sends the trailing one, and gives the spring for the leading one.
    private SpringSpec StretchTabIndicator(int index, ref Node node, Vector4 bounds, bool animate)
    {
        SpringSpec trail = new(node.Spring.Duration * StretchTrail, node.Spring.Bounce);
        Send(animate
            ? CompositorCommand.Animate(index + 1, VisualProperty.BoundsTrail, bounds, trail, Now)
            : CompositorCommand.Set(index + 1, VisualProperty.BoundsTrail, bounds, Now));
        return new SpringSpec(node.Spring.Duration * StretchLead, node.Spring.Bounce);
    }

    // An element moves with what it's in (a notice pushed it down), whatever it is set to do itself: placed at
    // once in something that springs, it goes on that spring, and animated in something that jumps, it goes at
    // once, springing only a move of its own. Each on its own, a chart's grid lines jumped while its plot
    // sprang, or the chart jumped while the card round it sprang.
    private void MoveWithContainer(int index, ref Node node, RectF rect, Vector4 bounds, bool animate)
    {
        Vector2 moved = node.HasSentRect ? new Vector2(rect.X - node.SentRect.X, rect.Y - node.SentRect.Y) : default;
        int container = node.Parent;
        bool containerJumps = container >= 0 && _nodes[container].JumpGeneration == _generation;
        bool containerSprings = container >= 0 && _nodes[container].SpringGeneration == _generation;
        Vector2 carried = containerJumps ? _nodes[container].Jump : default;
        Vector2 resized = node.TabIndicator && node.HasSentRect
            ? new Vector2(rect.Width - node.SentRect.Width, rect.Height - node.SentRect.Height)
            : default;
        // Its tab was moved or resized at once, and it with it: it slides only to another tab.
        bool stays = StaysOnItsTab(in node);
        Vector2 widened = default;
        if (stays)
        {
            carried = moved;
            widened = resized;
        }
        else if (!containerSprings && GrowsInPlace(in node, rect))
        {
            stays = true;
            carried = moved;
            widened = new Vector2(rect.Width - node.SentRect.Width, 0);
        }

        // Out of sight it is just put there: a row added at the top of a long page moves all below it, and a spring
        // each for the thousands past the window is more than the page itself takes.
        bool unseen = (animate || containerSprings) && _onScreen.MovesUnseen(index, in rect);
        animate &= !unseen;
        bool follows = containerSprings
            && !unseen
            && node.HasSentRect
            && _animateLayout
            && !node.Follow
            && (!animate || stays || (moved == _nodes[container].Jump && resized == Vector2.Zero));
        if (animate && (stays || !follows) && (carried != Vector2.Zero || widened != Vector2.Zero))
        {
            Send(CompositorCommand.BoundsShift(index + 1, carried, widened, Now));
        }

        SpringSpec spring = node.TabIndicator ? StretchTabIndicator(index, ref node, bounds, animate) : node.Spring;
        Send(animate
            ? CompositorCommand.Animate(index + 1, VisualProperty.Bounds, bounds, spring, Now)
            : CompositorCommand.Set(index + 1, VisualProperty.Bounds, bounds, Now));
        if (follows)
        {
            RectF led = _nodes[container].SentRect;
            Send(CompositorCommand.BoundsFollow(index + 1, container + 1, rect.X - led.X, rect.Y - led.Y, Now));
        }

        bool springs = follows || (animate && moved != carried);
        node.Jump = moved;
        node.SpringGeneration = springs && moved != Vector2.Zero ? _generation : 0;
        node.JumpGeneration = !springs && moved != Vector2.Zero ? _generation : 0;
    }

    // An element appearing fades in; with what follows it in its row or column springing on to make room, it grows
    // into that room.
    private void Appear(int index, ref Node node, Vector4 bounds)
    {
        if (!node.HasSentRect && node.Appears && node.HasSentPaint)
        {
            Send(CompositorCommand.Set(index + 1, VisualProperty.Opacity, default, Now));
            var opacity = new Vector4(node.SentOpacity, 0, 0, 0);
            Send(CompositorCommand.Animate(index + 1, VisualProperty.Opacity, opacity, node.Spring, Now));
            if (Followed(index, node.Parent))
            {
                // What follows it in its row or column springs on to make room: it grows into that room along the
                // same axis on the same spring, uncovered as it grows, so it's never drawn under what follows it.
                bool across = _nodes[node.Parent].Layout.Direction == Axis.Row;
                Vector4 closed = across
                    ? new Vector4(bounds.X, bounds.Y, 0, bounds.W)
                    : new Vector4(bounds.X, bounds.Y, bounds.Z, 0);
                Send(CompositorCommand.Set(index + 1, VisualProperty.Bounds, closed, Now));
                Send(CompositorCommand.Animate(index + 1, VisualProperty.Bounds, bounds, node.Spring, Now));
                Send(CompositorCommand.Set(index + 1, VisualProperty.Reveal, new Vector4(1, 0, 0, 0), Now));
            }
        }
    }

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
        foreach (int popup in _popups.Open)
        {
            if (_nodes[popup].Alive)
            {
                AssignOrder(popup, ref order);
            }
        }
    }

    private void AssignOrder(int index, ref int order)
    {
        ref Node node = ref _nodes[index];
        if (node.SentOrder != order)
        {
            node.SentOrder = order;
            Send(CompositorCommand.Order(index + 1, order, Now));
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

    private void Send(in CompositorCommand command)
    {
        _sender.Send(command);
    }

    // Text fields ---------------------------------------------------------------------------------

    private readonly Fields _fields;
    private readonly FieldDrawing _fieldDrawing;
    private bool _holdReveal; // the next sync of a field's caret doesn't scroll to it
    private char[] _clipboard = new char[256];

    /// <summary>The focused text field's editor, or null (start/stop platform text input on change).</summary>
    public TextEditor? FocusedEditor => _focus.IsLive ? _fields.At(_focus.Node) : null;

    /// <summary>
    /// Re-sends the focused field's caret, selection and composition after the app changed its editor
    /// without re-rendering (caret moves and selection never need a re-render).
    /// </summary>
    public void SyncFocusedEditor(double now)
    {
        Now = now;
        LastCommands = 0;
        if (FocusedEditor != null)
        {
            SyncEditor(_focus.Node);
        }
        else if (FocusedDocument != null)
        {
            _documents.Sync(_focus.Node, focused: true);
        }

        PlaceAtCaret();
    }

    /// <summary>
    /// Keeps a field's caret in view (horizontal scroll of a single-line field), sends its glyphs, and
    /// while focused its caret, selection highlight and composition underline. Sends nothing unless
    /// the editor, its layout or its box changed.
    /// </summary>
    private void SyncEditor(int index)
    {
        ref Node node = ref _nodes[index];
        bool laidOut = node.TextLayout != null && Shaper != null && node.HasRect && node.HasText;
        if (node.Field == null || !laidOut)
        {
            SyncText(index);
            return;
        }

        _fields.FollowCaret(index, PixelScale);
        SyncText(index);
        _layout.ScrollChanged(index);
        if (index == _focus.Node)
        {
            _fields.ShowCaret(index, reveal: !_holdReveal);
        }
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
        Now = now;
        LastCommands = 0;
        int node = _fields.Above(_nodes.OfVisual(hitVisualId));
        if (node < 0 && DocumentPointerDown(_nodes.OfVisual(hitVisualId), x, y, clicks, modifiers, snapshot))
        {
            return true;
        }

        if (node < 0)
        {
            return SelectionPointerDown(hitVisualId, x, y, clicks, modifiers, snapshot);
        }

        _pageSelection.Clear();
        // A press is where the pointer is, in view: nothing scrolls to the caret, neither where focus finds it (the
        // end of a document just set) nor where the press puts it (after a line's break, on a line out of view).
        _holdReveal = true;
        SetFocus(node, reveal: false);
        _fields.Press(node, x, y, clicks, modifiers, snapshot);
        CaretMoved(node);
        _holdReveal = false;
        return true;
    }

    /// <summary>
    /// While a press that began in a field is held, extends its selection to the pointer. Returns true while selecting.
    /// </summary>
    public bool EditorPointerMove(float x, float y, PresentationSnapshot? snapshot, double now)
    {
        Now = now;
        int node = _fields.Dragged;
        if (node < 0 && _documents.Dragged >= 0)
        {
            return DocumentPointerMove(x, y, snapshot);
        }

        if (node < 0 && !_pageSelection.Dragging)
        {
            return false;
        }

        LastCommands = 0;
        if (node < 0)
        {
            return _pageSelection.Drag(x, y, snapshot);
        }

        _fields.Drag(x, y, snapshot);
        CaretMoved(node);
        return true;
    }

    /// <summary>Ends a selection drag. Returns true if one was in progress.</summary>
    public bool EditorPointerUp()
    {
        if (_documents.Dragged >= 0)
        {
            _documents.Release();
            return true;
        }

        if (_fields.Dragged < 0)
        {
            return _pageSelection.Release(Snapshot);
        }

        _fields.Release();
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
        Now = now;
        // A chord with Alt is no edit (a word goes by Ctrl, or Command on a Mac): it goes on to the field's own keys
        // and the window's shortcuts, Alt+Up to the app and not the caret. Ctrl+Alt is AltGr typing on Windows, which
        // comes as text.
        if ((keyEvent.Modifiers & KeyModifiers.Alt) != 0 && (FocusedEditor != null || FocusedDocument != null))
        {
            return EditResult.None;
        }

        TextEditor? editor = FocusedEditor;
        if (editor == null && FocusedDocument != null)
        {
            return keyEvent.Kind == PlatformEventKind.KeyDown ? DocumentKey(in keyEvent, host) : EditResult.None;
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
        int field = _focus.Node;
        if (keyEvent.Key == 'v' && (keyEvent.Modifiers & (KeyModifiers.Ctrl | KeyModifiers.Meta)) != 0)
        {
            int length = host?.GetClipboardText(ref _clipboard) ?? 0;
            if (length == 0)
            {
                return EditResult.None; // files or a picture, say: the page's own paste may take them
            }

            return PutIn(field, _clipboard.AsSpan(0, length));
        }

        // A chord the page binds on the field itself is the page's, Ctrl+Enter to send or Ctrl+Delete, though the
        // field has a use for it.
        if (keyEvent.Kind == PlatformEventKind.KeyDown
            && (keyEvent.Modifiers & (KeyModifiers.Ctrl | KeyModifiers.Meta)) != 0
            && BindsChord(field, keyEvent.Key, keyEvent.Modifiers))
        {
            return EditResult.None;
        }

        // The app's command on a key that a field uses too: it may come first.
        bool bound = keyEvent.Key is Keys.Up or Keys.Down or Keys.Escape && TakesKey(field, keyEvent.Key);
        EditResult result = _fields.Key(field, in keyEvent, host, bound, out bool leaves);
        bool closesPopup = _popups.IsInTop(field) || (_popups.Top is >= 0 and int popup && Suggests(popup));
        if (leaves && !closesPopup)
        {
            if (BindsAround(field, keyEvent.Key, keyEvent.Modifiers))
            {
                return EditResult.None; // the command of a pane the field is in
            }

            SetFocus(-1);
            return EditResult.Handled;
        }

        if (result == EditResult.TextChanged)
        {
            ControlEdited(field);
        }
        else if (result == EditResult.Handled)
        {
            CaretMoved(field);
        }

        return result; // None for Escape in a dialog or a popup, or with suggestions open, which it closes
    }

    // Pastes text into a field, at its caret: the control round it may deal with it instead.
    private EditResult PutIn(int field, Span<char> text)
    {
        TextEditor editor = _fields.At(field)!;
        int version = editor.TextVersion;
        text = text[..TextEditor.NormalizeNewlines(text)];
        if (!text.IsEmpty && !ControlTyping(field, text))
        {
            _fields.Insert(field, text);
        }

        if (editor.TextVersion != version)
        {
            ControlEdited(field);
            return EditResult.TextChanged;
        }

        SyncEditor(field);
        return EditResult.Handled;
    }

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
        if (editor == null && FocusedDocument != null)
        {
            Now = now;
            LastCommands = 0;
            return DocumentText(in textEvent);
        }

        if (editor == null)
        {
            return EditResult.None;
        }

        Now = now;
        LastCommands = 0;
        int field = _focus.Node;
        if (textEvent.Kind == PlatformEventKind.TextEditing)
        {
            int before = editor.TextVersion;
            EditResult composed = _fields.Compose(field, in textEvent);
            if (editor.TextVersion != before)
            {
                ControlEdited(field); // the selection's text went
            }

            return composed;
        }

        if (textEvent.Kind != PlatformEventKind.TextInput)
        {
            return EditResult.None;
        }

        _fields.EndComposition(field);
        ReadOnlySpan<char> text = PlatformEvent.GetText(in textEvent);
        int version = editor.TextVersion;
        if (!ControlTyping(field, text))
        {
            _fields.Insert(field, text);
            if (editor.TextVersion != version)
            {
                ControlEdited(field);
            }
        }

        if (editor.TextVersion != version)
        {
            return EditResult.TextChanged;
        }

        // Nothing went in: the field is read-only or full, or a control took the text and at most moved the caret.
        SyncEditor(field);
        return EditResult.Handled;
    }

    /// <summary>
    /// Where the IME should put its candidate window: the focused field's caret line, in window
    /// logical px (using its presented position), and the caret's x within it.
    /// </summary>
    public bool TryGetTextInputArea(PresentationSnapshot? snapshot, out RectF area, out float caretX)
    {
        area = default;
        caretX = 0;
        if (FocusedDocument != null)
        {
            return _documents.InputArea(_focus.Node, snapshot, out area, out caretX);
        }

        return FocusedEditor != null && _fields.InputArea(_focus.Node, snapshot, out area, out caretX);
    }

    // Context menus and shortcuts ----------------------------------------------------------------

    /// <summary>The middle-click message of the element hit or the nearest one above it with one.</summary>
    public bool TryMiddleClick(int hitVisualId, out TMsg message)
    {
        message = default;
        for (int node = _nodes.OfVisual(hitVisualId); node >= 0; node = _nodes[node].Parent)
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

    /// <summary>
    /// A right-button press on <paramref name="hitVisualId"/>: the context-menu message of the nearest
    /// element at or above it that has one. False if there is none, or the element (or one above it) is disabled.
    /// </summary>
    public bool TryContextMenu(int hitVisualId, out TMsg message)
    {
        message = default;
        for (int node = _nodes.OfVisual(hitVisualId); node >= 0; node = _nodes[node].Parent)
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
            if (RowsOf(node) is { } rows)
            {
                int row = RowIn(node, _nodes.OfVisual(hitVisualId));
                rows.MenuRow = row >= 0 ? RowOf(row) : -1;
            }

            return true;
        }

        return false;
    }

    /// <summary>
    /// A right press asked for the menu of what it hit: the nearest focusable element, no further out than the one with
    /// the menu, has the focus when a dialog opened from that closes, if nothing had it before.
    /// </summary>
    public void MenuAskedOn(int hitVisualId)
    {
        for (int node = _nodes.OfVisual(hitVisualId); node >= 0; node = _nodes[node].Parent)
        {
            if (IsFocusable(node))
            {
                _menus.AskedOn(node);
                return;
            }

            if (_nodes[node].HasContextMenu)
            {
                return;
            }
        }
    }

    /// <summary>
    /// The Menu key or Shift+F10: the context-menu message of the focused element or the nearest element above it
    /// with one, and where to open it (the focused element's presented bottom-left corner, window px).
    /// </summary>
    public bool TryContextMenuFocused(out TMsg message, out Vector2 point)
    {
        message = default;
        point = default;
        if (!_focus.IsLive)
        {
            return false;
        }

        if (!TryContextMenu(_focus.Node + 1, out message))
        {
            return false;
        }

        point = CornerUnder(_focus.Node);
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
        int top = _popups.Top;
        menuOpen = top >= 0;
        int start = top >= 0 ? top : 0;
        if (_nodes.HighWater == 0 || !_nodes[start].Alive)
        {
            return false;
        }

        int context = _focus.Node >= 0 ? _focus.Node : _pointer.LastPress;
        bool reachable = context >= 0 && _nodes[context].Alive && _nodes.IsInside(context, start);
        int scope = reachable ? context : start;
        int searched = -1;
        while (scope >= 0)
        {
            int found = FindShortcut(scope, searched, key, modifiers);
            if (found >= 0)
            {
                message = _clicks[found];
                NoteMenuItem(found);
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
        int end = _nodes.NextOutside(scope);
        int index = scope;
        while (index >= 0 && index != end)
        {
            if (index == skip)
            {
                index = _nodes.NextOutside(skip);
                continue;
            }

            ref Node node = ref _nodes[index];
            if (node.HasClick && !node.Disabled && node.Shortcut.Matches(key, modifiers))
            {
                return index;
            }

            index = _nodes.Next(index);
        }

        return -1;
    }

    // The first non-space character of the first text in node's subtree, or '\0'.
    private char FirstLetter(int node)
    {
        int end = _nodes.NextOutside(node);
        for (int descendant = node; descendant >= 0 && descendant != end; descendant = _nodes.Next(descendant))
        {
            if (!_nodes[descendant].HasText || _nodes[descendant].TextLayout is not { } layout)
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

    // Held handles --------------------------------------------------------------------------------

    /// <summary>True while a slider's knob, a divider or another element with <c>OnDrag</c> is held.</summary>
    public bool DraggingSlider => _heldDrag.Node >= 0;

    /// <summary>
    /// Pointer pressed over a slider (or another element with <c>OnDrag</c>): focuses it and holds it. Returns true if
    /// one took the press; <paramref name="changed"/> and its message if it moved.
    /// </summary>
    public bool SliderPointerDown(int hitVisualId, float x, double now, out bool changed, out TMsg message) =>
        SliderPointerDown(hitVisualId, x, float.NaN, now, out changed, out message);

    /// <summary>
    /// As <see cref="SliderPointerDown(int, float, double, out bool, out TMsg)"/>, with the pointer's y.
    /// </summary>
    public bool SliderPointerDown(int hitVisualId, float x, float y, double now, out bool changed, out TMsg message)
    {
        if (float.IsNaN(y))
        {
            y = MiddleY(DragAbove(_nodes.OfVisual(hitVisualId), PointerButton.Left));
        }

        var press = new PlatformEvent { X = x, Y = y, Button = PointerButton.Left, Clicks = 1 };
        return ElementPointerDown(hitVisualId, in press, now, out changed, out message);
    }

    private float MiddleY(int node)
    {
        if (node < 0)
        {
            return 0;
        }

        RectF rect = _onScreen.BoundsOf(node);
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
        if (float.IsNaN(y))
        {
            y = MiddleY(_heldDrag.Node);
        }

        return ElementPointerMove(x, y, out changed, out message);
    }

    /// <summary>
    /// The pointer's shape over <paramref name="hitVisualId"/>: an element's own <c>Cursor</c>, an I-beam over a text
    /// field, <paramref name="clickCursor"/> over anything else that acts on a click; while something is held, its
    /// shape.
    /// </summary>
    public PointerCursor CursorAt(int hitVisualId, PointerCursor clickCursor = PointerCursor.Default)
    {
        int index;
        if (_heldDrag.Node >= 0)
        {
            index = _heldDrag.Node;
        }
        else
        {
            index = _nodes.OfVisual(hitVisualId);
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

            if (_fields.At(index) != null || node.Part == DocumentPart.Document)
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
    /// a splitter divider, anything with <c>OnStep</c>).
    /// </summary>
    public bool SliderKey(int key, KeyModifiers modifiers, out bool changed, out TMsg message)
    {
        changed = false;
        message = default;
        if (_focus.Node < 0 || !_nodes[_focus.Node].HasInput || _inputs[_focus.Node].Step == null)
        {
            return false;
        }

        if ((modifiers & ~KeyModifiers.Shift) != 0)
        {
            return false;
        }

        int turned = TurnedRound(_focus.Node, key);
        if (StepOf(turned, StepAxisOf(_focus.Node), out bool toStart, out bool toEnd) == 0 && !toStart && !toEnd)
        {
            return false;
        }

        int cursor = (_focus.Node << 1) | 1; // straight to its steps, past its OnKey
        return NextKeyHandler(key, modifiers, false, ref cursor, out changed, out message, out KeyState? _);
    }

    // Window parts ---------------------------------------------------------------------------------

    private WindowPart _windowAction;

    /// <summary>
    /// Whether the click just made sends its message: not one only its control hears (<c>OnClick()</c> with none).
    /// </summary>
    public bool ClickSends { get; private set; }

    // The element last clicked, for the menu it may open.
    private int _clicked = -1;

    /// <summary>
    /// Where a menu opened by the click just delivered goes when a key made it: the bottom-left corner of what was
    /// clicked. False for a click on a menu's own item, which leaves the menu, and one opened from it, where it is.
    /// </summary>
    public bool TryMenuPointOfClick(out Vector2 corner)
    {
        corner = default;
        for (int node = _clicked; node >= 0; node = _nodes[node].Parent)
        {
            if (!_nodes[node].Alive || _nodes[node].Role == Role.Menu)
            {
                return false;
            }
        }

        if (_clicked < 0)
        {
            return false;
        }

        corner = CornerUnder(_clicked);
        return true;
    }

    // An element's bottom-left corner on screen, where a popup anchored to it would be: its layout rect moved with its
    // clip ancestor's scrolling.
    private Vector2 CornerUnder(int node)
    {
        RectF rect = _nodes[node].Rect;
        Vector2 shift = _onScreen.ShiftIn(_nodes[node].SentClip);
        return new Vector2(rect.X + shift.X, rect.Bottom + shift.Y);
    }

    // A click's message, noting a caption button's part for the host (TakeWindowAction).
    private TMsg Click(int node)
    {
        _clicked = node;
        ClickSends = !(_nodes[node].HasInput && _inputs[node].ClickIsQuiet);
        if (ClickSends)
        {
            NoteMenuItem(node);
        }

        if (_nodes[node].TellsClick && _tags[node] is IClickTarget target)
        {
            target.Clicked(_nodes[node].OptionIndex);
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
    /// itself (a click, focus, a drag, a context menu, text); a resize part for one marked <c>WindowResize(edge)</c>.
    /// None otherwise.
    /// </summary>
    public WindowPart WindowPartAt(int hitVisualId) => WindowPartOf(_nodes.OfVisual(hitVisualId));

    private WindowPart WindowPartOf(int hit)
    {
        for (int index = hit; index >= 0; index = _nodes[index].Parent)
        {
            ref Node node = ref _nodes[index];
            if (node.WindowPart != WindowPart.None)
            {
                bool movesOrResizes = node.WindowPart is WindowPart.TitleBar or >= WindowPart.ResizeTopLeft;
                return movesOrResizes ? node.WindowPart : WindowPart.None;
            }

            if (node.HasClick
                || node.Draggable
                || node.HasInput
                || node.HasContextMenu
                || node.HasMiddleClick
                || node.Selectable
                || node.Part != DocumentPart.None
                || _fields.At(index) != null
                || FramesText(index)
                || IsFocusable(index))
            {
                return WindowPart.None;
            }
        }

        return WindowPart.None;
    }

    /// <summary>
    /// Which element made in this tree a visual id is, 0 if none is alive there: an id is used again once its element
    /// is gone, so two elements at one id, one after the other, have different numbers.
    /// </summary>
    public uint Identity(int visualId)
    {
        int node = _nodes.OfVisual(visualId);
        return node >= 0 ? _nodes[node].Made : 0;
    }

    // Inspection (tests, tooling) ----------------------------------------------------------------

    /// <summary>
    /// Visual id of the child of <paramref name="parentVisualId"/> with explicit int key <paramref name="key"/>, or -1.
    /// </summary>
    public int FindChild(int parentVisualId, int key) =>
        _nodes.Find(parentVisualId - 1, (1L << 62) | (uint)key) is >= 0 and int node ? node + 1 : -1;

    /// <summary>
    /// Visual id of the <paramref name="index"/>-th child of <paramref name="parentVisualId"/>, or -1.
    /// </summary>
    public int ChildAt(int parentVisualId, int index)
    {
        int parent = _nodes.OfVisual(parentVisualId);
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
        int node = _nodes.OfVisual(visualId);
        return node < 0 ? default : _nodes[node].Rect;
    }
}
