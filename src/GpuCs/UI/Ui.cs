using System.Numerics;
using System.Runtime.CompilerServices;
using GpuCs.Imaging;
using GpuCs.Motion;
using GpuCs.Platform;
using GpuCs.Text;

namespace GpuCs.UI;

/// <summary>
/// Short-lived description of one element, written into <see cref="Ui{TMsg}"/>'s reusable arena
/// during a render pass. Never retained: the <see cref="ElementTree{TMsg}"/> copies what it needs.
/// </summary>
internal struct ElementDesc<TMsg> where TMsg : struct
{
    public long Key;
    public bool HasKey;
    public bool KeepsSelection; // a selected table row or list item: a fill the app gives it is for when it isn't
    public int KeyTo;           // 1 + the element a Key() on this one names: a control's outer element, when it
                                // hands back its body
    public int TextTo;          // 1 + the label a text setting on this one goes to: an icon button's, a row of no text
    public int IconTo;          // 1 + the icon that takes its text colour too
    public string? SourceFile;  // the app's line that described it (CallerFilePath), null for a control's inner parts
    public int SourceLine;
    public string? SourceMember; // the app's method it was described in (CallerMemberName)
    public int FirstChild;
    public int LastChild;
    public int NextSibling;
    public LayoutStyle Layout;
    public PaintStyle Paint;
    public SpringSpec Spring;
    public bool Animated;
    public bool Snap;
    public bool HasClick;
    public TMsg Click;
    public bool HasText;
    public int TextStart;
    public int TextLength;
    public TextStyle Text;
    public int Position;            // index among siblings (identity of elements with no id)
    public int ChildCount;
    public long Path;               // identity path (set when a query asks, OpenPath)
    public Vector4 WidthAsks;       // the widths Below asked about on this element this pass, up to four
    public int WidthAskCount;
    public float WidthAnswered;     // the width those answers were given from
    public bool Virtual;
    public int VirtualCount;
    public float RowHeight;
    public int[]? HeaderRows;       // VirtualHeaders(): rows with a header above them, ascending
    public int HeaderCount;
    public float HeaderHeight;
    public int VirtualFirst;
    public int VirtualEnd;
    public TextEditor? Editor;      // a TextField: the app's editor (text, caret, selection, composition)
    public bool ShowsPlaceholder;   // a TextField whose text is empty, showing its placeholder
    public bool Masked;             // a password's text: shown as dots, not copied
    public bool Spellcheck;         // a TextField or RichTextEditor whose words are checked
    public bool Overlay;            // a Popup: laid out against its anchor, painted above everything, unclipped
    public PopupPlacement Placement;
    public bool MatchAnchorWidth;
    public int AnchorVisual;        // explicit anchor (visual id); 0 = the parent
    public bool HasDismiss;
    public TMsg Dismiss;
    public string? Tooltip;
    public SelectState? Select;     // a Select's button, list or option (SelectPart says which); Click holds its
                                    // message
    public SelectPart SelectPart;
    public int OptionIndex;
    public Role Role;               // explicit or set by a control builder; None = worked out by the tree
    public bool Checked;            // a checkbox or switch that is on, a radio or tab that is selected
    public Roving Roving;           // a radio group or tab list: one Tab stop, arrows move within it
    public bool TabIndicator;       // a tab list's underline, placed by layout under the selected tab
    public bool Droplet;            // a tab list whose indicator is a droplet over the whole tab, not an underline
    public bool AccentPill;         // a segmented control whose active pill uses AccentFill and OnAccent text
    public bool RingsFocus;         // draws the focus ring of a text field directly inside it
    public bool NoFocusRing;        // shows its focus some other way (a caret): no ring
    public Transition Transition;   // how it replaces the element with the same morph key
    public MenuPart MenuPart;       // a menu bar, title, menu, item or submenu item
    public bool MenuIcon;           // a menu item that shows an icon before its label
    public bool Expanded;           // a menu title or submenu item whose menu is open
    public bool IsDefault;          // Default(): the button Enter presses in its dialog
    public bool Invalid;            // Error(): a field whose value is wrong
    public bool Busy;               // Busy(): what it holds is still loading
    public bool RevealOnAppear;     // scrolled into view when it comes into a window already shown: a field's error
    public string? FieldLabel, FieldError, FieldHint; // a Field(): what it puts round the app's control as it closes
    public bool Scrim;              // a dialog's scrim: an overlay over the whole window
    public bool Modal;              // a dialog: an overlay centred in the window, holding the keyboard and pointer
    public float DialogTop;         // DialogTop(): a dialog this far from the window's top rather than in its middle
    public Vector4 Loop;            // looping motion run by the compositor: LoopKind, period (s), slide from, slide
                                    // span
    public bool HasProgress;        // a progress bar or spinner: Progress is 0..1, or -1 when indeterminate
    public float Progress;
    public string? Label;           // accessible name (Label(), or a text field's placeholder)
    public int LabelStart, LabelLength; // Label(span): the name in this render's chars, when Label is null
    public bool LabelIsFallback;    // Label is the placeholder: LabelledBy beats it
    public long LabelledBy;         // key of the element whose words name this one (0 = none)
    public long DescribedBy;        // key of the element whose words describe this one (0 = none)
    public string? Description;
    public ImageSource? Image;      // an Image: drawn in the element's box
    public ImageFit Fit;
    public VectorPath? IconPath; // an Icon: drawn in the text colour, fitted into the element's box
    public PlotSeries? Plot; // a Plot: its line drawn in the text colour
    public float PlotWidth, PlotArea;
    public bool Disabled;           // Disabled(): this element and its subtree take no input and are dimmed
    public bool Inert;              // a shut expander's body: no input, not dimmed, left out of the semantic tree
    public bool NoHit;              // HitTest(false): the pointer goes through it and its subtree to what's under
    public bool HasChange;
    public TMsg Change;             // OnChange(): a text field's text edited by the user
    public bool HasContextMenu;
    public TMsg ContextMenu;        // OnContextMenu(): right click, Menu key, Shift+F10
    public KeyChord Shortcut;       // Shortcut(): sends Click when pressed anywhere in the window
    public bool HasPoint;           // a Popup placed at Point (window logical px) instead of beside its anchor
    public Vector2 Point;
    public bool Follow;             // a DragPreview: at Point, kept in the window without flipping, never hit
    public bool HasPointer;         // a tooltip: by Pointer, where the pointer rested (window logical px)
    public Vector2 Pointer;
    public bool Draggable;          // Draggable(): a drag source carrying Payload
    public WindowPart WindowPart;   // WindowDrag() or a caption button: the host moves, maximizes or closes the window
    public DragAxis DragAxis;       // Draggable(payload, axis): the drag moves only along this axis
    public bool DropGap;            // DropGap(): the place a dragged item would land, left out of Drag.Slot
    public long Payload;
    public bool HasDrop;
    public TMsg Drop;               // OnDrop(): an in-app drag released over it
    public bool HasResize;
    public TMsg Resize;             // OnResize(): its laid-out size changed
    public bool HasMoved;
    public TMsg Moved;              // Virtualize(rows, edges, moved): the row at the top of its view changed
    public bool HasFileDrop;
    public TMsg FileDrop;           // OnFileDrop(): files or text dropped from another app
    public bool IsParagraph;        // Paragraph(): its text is its spans' text, shaped and broken as one
    public long SpansVersion;       // Paragraph(StyledText, looks): the same text and looks as last render, which
    public bool SpansKept;          // the paragraph keeps the spans of, so none were given
    public bool GutterTaken;        // Scrollbars(gutter: true) is in the padding: met again, it isn't added twice
    public bool IsSpan;             // Span(): a styled run of the enclosing paragraph
    public TextDecoration Decoration;
    public int ColumnStart, ColumnCount; // a Grid's column tracks in the pass's track arena
    public int RowStart, RowCount;       // and its row tracks
    public bool Selectable;         // Selectable(): the text inside it can be selected and copied
    public bool HasSelectAll, HasCopy;
    public TMsg SelectAll, Copy;    // OnSelectAll(), OnCopy(): Ctrl+A and Ctrl+C there go to the app
    public ControlPart Part;        // a splitter, tree or table part; OptionIndex holds its row or column
    public byte Level;              // a heading's level, 1 to 6; 0 for none
    public object? Control;         // that control's state (SplitState, TreeState, TableState); Click holds its message
    public float SplitPosition;     // a Split: the position it was described with (a change re-lays it out)
    public int Input;               // its handlers and screen-reader values: index + 1 in Ui.Inputs (0 = none)
    public long RichShape;          // a rich-text editor: what its blocks were described from
                                    // (RichTextState.ShapeVersion)
    public bool HasRichLink;
    public TMsg RichLink;           // and the message Ctrl+K or Ctrl+click on a link delivers
}

/// <summary>A keyboard shortcut bound with <see cref="Ui{TMsg}.Shortcut"/>, not tied to an element.</summary>
internal struct WindowShortcut<TMsg> where TMsg : struct
{
    public KeyChord Chord;
    public TMsg Message;
}

/// <summary>
/// Where a <see cref="Ui{TMsg}.Popup"/> opens relative to its anchor. It flips to the other side when it doesn't fit.
/// </summary>
public enum PopupPlacement : byte
{
    /// <summary>Under the anchor, its left edge on the anchor's.</summary>
    Below,

    /// <summary>Over the anchor, its left edge on the anchor's.</summary>
    Above,

    /// <summary>To the right of the anchor, its top on the anchor's.</summary>
    Right,

    /// <summary>To the left of the anchor, its top on the anchor's.</summary>
    Left,

    /// <summary>Under the anchor, its right edge on the anchor's: a menu for a button at the end of a bar.</summary>
    BelowEnd,

    /// <summary>Over the anchor, its right edge on the anchor's.</summary>
    AboveEnd,
}

/// <summary>
/// Rows of a virtualised list to describe in this pass: indices [First, End), with the list's current pixel
/// <see cref="ScrollOffset"/> and <see cref="ViewportSize"/> for syncing overlays.
/// </summary>
public readonly record struct VirtualWindow(int First, int End, float ScrollOffset = 0, float ViewportSize = 0);

/// <summary>Identity paths shared by the builder and the tree: (parent path, sibling key) mixed into 64 bits.</summary>
internal static class ElementPath
{
    public const long Root = 0x5A17_C0DE_0000_0001;

    public static long Mix(long parent, long key)
    {
        ulong hash = (ulong)parent ^ ((ulong)key + 0x9E3779B97F4A7C15UL + ((ulong)parent << 6) + ((ulong)parent >> 2));
        hash ^= hash >> 31;
        hash *= 0xBF58476D1CE4E5B9UL;
        hash ^= hash >> 27;
        return (long)hash;
    }

    // The line an element with no id came from, which with how many earlier siblings came from it is its key.
    public static long Site(string file, int line) => ((long)RuntimeHelpers.GetHashCode(file) << 24) ^ line;

    // A key from a line has bit 61 set and the top two clear, so it meets neither a position nor a Key().
    public static long FromSite(long site, int earlier)
    {
        long mixed = Mix(site, earlier);
        return (1L << 61) | (mixed & ((1L << 61) - 1));
    }
}

/// <summary>
/// What the last layout said that a render asks about: the realised row window of each virtualised list, the width of
/// an element asked <see cref="Element{TMsg}.Below"/> (the element tree, between passes).
/// </summary>
internal interface IVirtualWindows
{
    VirtualWindow WindowFor(long path, int count, float stride, float viewportGuess);

    // The width the element with this path was last laid out at, or NaN before it was asked about and laid out.
    float LaidOutWidth(long path);

    // A tree's or table's list, found by its state: it describes its rows before the app keys it.
    VirtualWindow WindowFor(object control, int count, float stride, float viewportGuess);
}

/// <summary>
/// Immediate-mode builder for a UI description. Each render pass rewrites the arena from scratch;
/// building allocates nothing once the arena has grown to the tree's size.
/// </summary>
/// <example>
/// <code>
/// using (ui.Row().Gap(8).Padding(12).Begin())
/// {
///     ui.Box().Size(24, 24).Fill(accent).Radius(6);
///     ui.Box().Grow().Height(24).Fill(track).OnClick(Msg.Toggle);
/// }
/// </code>
/// </example>
public sealed partial class Ui<TMsg> where TMsg : struct
{
    internal ElementDesc<TMsg>[] Items = new ElementDesc<TMsg>[256];
    internal int Count;
    private int[] _stack = new int[32];
    private int _depth;
    internal IVirtualWindows? Windows;
    internal char[] Chars = new char[1024];
    internal int CharCount;
    internal Track[] Tracks = new Track[64];
    internal int TrackCount;
    internal WindowShortcut<TMsg>[] Shortcuts = new WindowShortcut<TMsg>[8];
    internal int ShortcutCount;
    internal InputDesc<TMsg>[] Inputs = new InputDesc<TMsg>[16];
    internal int InputCount;

    // The element's input slot, made on first use.
    internal ref InputDesc<TMsg> InputOf(int index)
    {
        ref ElementDesc<TMsg> desc = ref Items[index];
        if (desc.Input == 0)
        {
            if (InputCount == Inputs.Length)
            {
                Array.Resize(ref Inputs, InputCount * 2);
            }

            Inputs[InputCount] = default;
            desc.Input = ++InputCount;
        }

        return ref Inputs[desc.Input - 1];
    }

    /// <summary>
    /// Where the last context menu was asked for, in window logical px: the pointer for a right click, the
    /// focused element's bottom-left corner for the Menu key or Shift+F10. <see cref="ContextMenu"/> opens there.
    /// </summary>
    public Vector2 ContextPoint { get; internal set; }

    /// <summary>The drag in progress, if any (see <see cref="DragState"/>). The host keeps it current.</summary>
    public DragState Drag { get; } = new();

    /// <summary>
    /// The window's clock, in seconds, as this render began: <c>UiContext.Now</c> as <c>Update</c> sees it, for what
    /// a render shows by time (an age, a countdown). Ask for a later render with <c>NextTick</c> as usual.
    /// </summary>
    public double Now { get; internal set; }

    internal bool HasFileDrag;
    internal TMsg FileDragEnter, FileDragLeave;

    /// <summary>
    /// Messages for a drag from another app (files or text) coming into the window and going: <paramref name="enter"/>
    /// as it arrives, <paramref name="leave"/> when it leaves or is dropped, after the drop's own message. Described
    /// each render it should hold, as a window shortcut is; the last description in a render wins.
    /// </summary>
    public void OnFileDrag(TMsg enter, TMsg leave)
    {
        HasFileDrag = true;
        FileDragEnter = enter;
        FileDragLeave = leave;
    }

    internal bool HasDragTarget;
    internal TMsg DragTarget;

    /// <summary>
    /// True while a drag is over the drop target whose <c>OnDrop</c> (or <c>OnFileDrop</c>) message is
    /// <paramref name="dropMessage"/>: highlight it, or draw an insertion line from
    /// <see cref="DragState.TargetPoint"/>.
    /// </summary>
    public bool IsDragOver(TMsg dropMessage) =>
        Drag.Active && HasDragTarget && EqualityComparer<TMsg>.Default.Equals(DragTarget, dropMessage);

    /// <summary>
    /// Where a list reordered by drag shows its gap: <see cref="DragState.Slot"/> while the drag is over the
    /// target whose drop message is <paramref name="dropMessage"/>, else <paramref name="home"/> (where the dragged
    /// item came from, or -1 for no gap).
    /// </summary>
    public int DropSlot(TMsg dropMessage, int home) => IsDragOver(dropMessage) ? Drag.Slot : home;

    /// <summary>
    /// The gap in a list where a dragged item would land: the dragged item's size, tinted in the accent with a
    /// soft accent edge. Put it among the target's children at <see cref="DropSlot"/>, with the dragged item left
    /// out, and give the target <c>Animate</c> so the others slide aside. Restyle it as any element.
    /// </summary>
    private Element<TMsg> DropGapCore(
        [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        Element<TMsg> element = BoxCore();
        ref ElementDesc<TMsg> desc = ref Items[element.Index];
        desc.DropGap = true;
        desc.Role = Role.Decoration;
        Theme theme = Theme;
        return element.Size(Drag.SourceSize.X, Drag.SourceSize.Y).Radius(8)
            .Fill(theme.Accent.WithAlpha(theme.IsDark ? 0.09f : 0.07f)).Border(1.5f, theme.Accent.WithAlpha(0.35f));
    }

    /// <summary>
    /// An overlay that follows the pointer during a drag, at <c>Drag.Point - Drag.Grab</c>, kept inside the window.
    /// Describe it (with whatever the preview should look like) while <c>Drag.Active</c>. It is never hit by the
    /// pointer, so targets under it still see the drag, and it is left out of the semantic tree.
    /// </summary>
    private Element<TMsg> DragPreviewCore(
        [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        Element<TMsg> element = BoxCore();
        ref ElementDesc<TMsg> desc = ref Items[element.Index];
        desc.Overlay = true;
        desc.Follow = true;
        desc.HasPoint = true;
        desc.Point = Drag.Point - Drag.Grab;
        desc.Layout.Absolute = true;
        desc.Role = Role.Decoration;
        return element;
    }

    /// <summary>
    /// What the built-in controls draw with, and what the app's own elements can read their colours from. Set by the
    /// host before each pass (<c>UiApp.Theme</c>, resolved against the OS for <see cref="Theme.System"/>).
    /// </summary>
    public Theme Theme { get; internal set; } = Theme.Dark;

    // The versions of the StyledTexts, with their looks, that the tree's paragraphs keep the spans of, and the theme
    // they were taken in (ElementTree.Update).
    internal readonly HashSet<long> KeptSpanVersions = [];
    internal Theme? KeptSpansTheme;

    /// <summary>
    /// Reduced transparency: <c>.Glass()</c> draws the theme's solid <see cref="Theme.Surface"/> instead. Set by the
    /// host before each pass (<c>UiApp.ReducedTransparency</c>).
    /// </summary>
    public bool ReducedTransparency { get; internal set; }

    /// <summary>
    /// The text size the OS asks for, as a multiple: every text's size is this times what the page gives it, the
    /// theme's <see cref="Theme.FontSize"/> or <c>FontSize(n)</c>, so 1.25 makes 14 px text 17.5 px. Set by the host
    /// before each pass from <c>UiContext.TextScale</c>.
    /// </summary>
    public float TextScale { get; internal set; } = 1;

    /// <summary>Viewport size in logical pixels for this pass.</summary>
    public float Width { get; private set; }
    public float Height { get; private set; }

    /// <summary>
    /// Whether the window is narrower than <paramref name="width"/> logical px, for a layout that changes with the
    /// window: <c>Columns(ui.Below(1200) ? 2 : 4)</c>. The width is remembered (<see cref="Breakpoints"/>), so the
    /// headless script's <c>sweep</c> checks the page just under it and at it.
    /// </summary>
    public bool Below(float width)
    {
        Remember(width);
        return Width < width;
    }

    /// <summary>
    /// <paramref name="narrow"/> when the window is narrower than <paramref name="at"/> (<see cref="Below"/>), else
    /// <paramref name="wide"/>.
    /// </summary>
    public T ByWidth<T>(float at, T narrow, T wide) => Below(at) ? narrow : wide;

    /// <summary>
    /// Three sizes: <paramref name="narrow"/> under <paramref name="at"/>, <paramref name="medium"/> under
    /// <paramref name="at2"/>, else <paramref name="wide"/>.
    /// </summary>
    public T ByWidth<T>(float at, T narrow, float at2, T medium, T wide)
    {
        if (Below(at))
        {
            return narrow;
        }

        return Below(at2) ? medium : wide;
    }

    /// <summary>
    /// The widths <see cref="Below"/> has been asked about since the window opened (up to 8), smallest first.
    /// </summary>
    public ReadOnlySpan<float> Breakpoints => _breakpoints.AsSpan(0, _breakpointCount);
    private readonly float[] _breakpoints = new float[8];
    private int _breakpointCount;

    private void Remember(float width)
    {
        int position = 0;
        while (position < _breakpointCount && _breakpoints[position] < width)
        {
            position++;
        }

        if (position < _breakpointCount && _breakpoints[position] == width || _breakpointCount == _breakpoints.Length)
        {
            return;
        }

        Array.Copy(_breakpoints, position, _breakpoints, position + 1, _breakpointCount - position);
        _breakpoints[position] = width;
        _breakpointCount++;
    }

    // Starts a new description pass (UiApp does this). The root is sized to the viewport.
    internal void Reset(float width, float height)
    {
        Width = width;
        Height = height;
        Count = 0;
        CharCount = 0;
        TrackCount = 0;
        ShortcutCount = 0;
        ContainerAnswers = 0;
        ContainerQueries = 0;
        HasFileDrag = false;
        WindowTitleText = null;
        InputCount = 0;
        _depth = 0;
        _pendingParagraph = -1;
        _pendingText = null;
        int root = Add();
        ref ElementDesc<TMsg> rootDesc = ref Items[root];
        rootDesc.Layout.Width = Length.Px(width);
        rootDesc.Layout.Height = Length.Px(height);
        rootDesc.Path = ElementPath.Root;
        _stack[_depth++] = root;
    }

    internal string? WindowTitleText;

    /// <summary>
    /// Names the window, in its title bar, the task switcher and the window list, and for screen readers: the folder
    /// in view, the document open. Call it each render, with a string kept while it doesn't change; a render that
    /// doesn't call it gives the window back its own title (<c>DesktopOptions.Title</c>). Set only when it changes.
    /// </summary>
    public void WindowTitle(string title)
    {
        ArgumentNullException.ThrowIfNull(title);
        WindowTitleText = title;
    }

    internal void Finish()
    {
        FlushStyledSpans();
        if (_depth != 1)
        {
            throw new InvalidOperationException($"Unbalanced Begin()/Dispose(): {_depth - 1} element(s) left open.");
        }

        ReadableText(_stack[0], Theme.Background);
    }

    /// <summary>
    /// Text made readable on the fills under it, once the frame is described, so a fill the app sets after a control
    /// built its children (<c>ui.RichTextEditor(...).Fill(...)</c>) counts: muted text and a badge's tone on a selected
    /// row, a label on a tinted track. A colour that reads already is kept, so a page that passes check draws as it
    /// did; one under 4.5:1 (3:1 from 24 px) is moved lighter or darker until it reads. Left alone: disabled text,
    /// which is faint on purpose, text with a translucent colour, and text over glass, a gradient or an image, whose
    /// backdrop isn't one colour. Also left alone: an element placed absolutely over siblings in the flow that
    /// paint, a title over a banner, as which of them is under it isn't known until layout (check judges it then); a
    /// popup or a dialog, which is drawn above everything, is made readable on its own fills.
    /// </summary>
    private void ReadableText(int index, ColorF behind)
    {
        ref ElementDesc<TMsg> desc = ref Items[index];
        if (desc.Disabled || desc.Paint.IsGlass || desc.Paint.Gradient != GradientKind.None || desc.Image != null)
        {
            return;
        }

        if (desc.Paint.Fill.A > 0)
        {
            behind = ColorF.Over(behind, desc.Paint.Fill);
        }

        if (desc.FirstChild < 0)
        {
            if (desc.HasText && desc.Editor == null && desc.Paint.TextColor.A >= 0.99f && index != 0)
            {
                desc.Paint.TextColor = desc.Paint.TextColor.ReadableOn(behind, desc.Text.Size >= 24 ? 3f : 4.5f);
            }

            return;
        }

        bool painted = false;
        for (int childIndex = desc.FirstChild; childIndex >= 0; childIndex = Items[childIndex].NextSibling)
        {
            ref ElementDesc<TMsg> child = ref Items[childIndex];
            // A popup or a dialog is drawn above everything on its own fill: what it holds is on that, not unknown.
            if (!(child.Layout.Absolute && painted) || child.Overlay)
            {
                ReadableText(childIndex, behind);
            }

            // Only a sibling in the flow counts: decorations placed absolutely don't span what's over them.
            bool fills = child.Paint.Fill.A > 0 || child.Paint.Gradient != GradientKind.None || child.Image != null;
            painted |= fills && !child.Layout.Absolute;
        }
    }

    /// <summary>The root element (fills the window). Style it like any other element.</summary>
    public Element<TMsg> Root => new(this, 0);

    /// <summary>
    /// Adds a child to the currently open element. Defaults: column, auto size, stretch, transparent.
    /// </summary>
    private Element<TMsg> BoxCore(
        [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        return new(this, AddChild());
    }

    /// <summary>A 1 px horizontal decorative divider filled with <see cref="Theme.Border"/>.</summary>
    private Element<TMsg> DividerCore(
        [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        return BoxCore().Decorative().FillWidth().Height(1).Fill(Theme.Border);
    }

    /// <summary>A 1 px vertical decorative divider filled with <see cref="Theme.Border"/>.</summary>
    private Element<TMsg> VDividerCore(
        [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        return BoxCore().Decorative().Width(1).FillHeight().Fill(Theme.Border);
    }

    private Element<TMsg> RowCore(
        [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        return BoxCore().Direction(Axis.Row);
    }

    private Element<TMsg> ColumnCore(
        [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        return BoxCore().Direction(Axis.Column);
    }

    /// <summary>A liquid group laid out as a row: see <see cref="Element{TMsg}.Liquid"/>.</summary>
    public Element<TMsg> Liquid(
        float blend = 24, [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        return RowCore().Liquid(blend);
    }

    /// <summary>
    /// A grid: give it <c>Columns(...)</c> and <c>Rows(...)</c> tracks; children go in the next free cell row by
    /// row, or where <c>Cell(column, row)</c> puts them. Rows past the last one given are added as needed,
    /// sized <see cref="Track.Auto"/>. Children stretch to their cell unless they set a size and the grid an
    /// <c>AlignItems</c>. <c>Gap(g)</c> spaces rows and columns, <c>Gap(column, row)</c> each.
    /// </summary>
    /// <example><code>
    /// using (ui.Grid().Columns(Track.Px(120), Track.Fr(1)).Gap(8).Begin())
    /// {
    ///     ui.Text("Name"); ui.TextField(name, Msg.Name);
    ///     ui.Text("Notes"); ui.TextField(notes, Msg.Notes);
    /// }
    /// </code></example>
    private Element<TMsg> GridCore(
        [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        Element<TMsg> element = BoxCore();
        Items[element.Index].Layout.Grid = true;
        return element;
    }

    internal int AppendTracks(ReadOnlySpan<Track> tracks)
    {
        if (TrackCount + tracks.Length > Tracks.Length)
        {
            Array.Resize(ref Tracks, Math.Max(Tracks.Length * 2, TrackCount + tracks.Length));
        }

        int start = TrackCount;
        tracks.CopyTo(Tracks.AsSpan(start));
        TrackCount += tracks.Length;
        return start;
    }

    internal void AppendTracks(int count, Track track)
    {
        if (TrackCount + count > Tracks.Length)
        {
            Array.Resize(ref Tracks, Math.Max(Tracks.Length * 2, TrackCount + count));
        }

        Tracks.AsSpan(TrackCount, count).Fill(track);
        TrackCount += count;
    }

    /// <summary>A flexible, invisible gap that takes remaining space along the parent's main axis.</summary>
    private Element<TMsg> SpacerCore(
        float weight = 1, [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        return BoxCore().Grow(weight);
    }

    /// <summary>A text element. Its characters are copied into the pass's arena (no allocation once warm).</summary>
    private Element<TMsg> TextCore(
        string text, [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        return Text(text.AsSpan());
    }

    private Element<TMsg> TextCore(
        ReadOnlySpan<char> text, [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        int start = CharCount;
        AppendChars(text);
        return NewText(start);
    }

    /// <summary>
    /// An image (<paramref name="source"/> is app state: create it once, not in Render). Its natural size is the
    /// image's size in logical px; with only a width or a height set, the other follows the aspect ratio.
    /// Drawn in the element's whole box (padding doesn't inset it) by <c>Fit</c> (default
    /// <see cref="ImageFit.Contain"/>), clipped to <c>Radius</c>. Nothing is drawn while it loads or if it
    /// failed; it lays out again when it finishes. Give it a <c>Label</c>, or <c>Role(Role.Decoration)</c> if it
    /// says nothing.
    /// </summary>
    private Element<TMsg> ImageCore(
        ImageSource source, [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        ArgumentNullException.ThrowIfNull(source);
        Element<TMsg> element = BoxCore();
        Items[element.Index].Image = source;
        return element;
    }

    /// <summary>
    /// A vector icon drawn in the text colour (<c>TextColor</c>, the theme's Text unless set, animated like text), its
    /// view box fitted into the element's box (aspect kept, centred). Its natural size is the view box size in logical
    /// px; with only a width or a height set, the other follows the aspect ratio. Rasterized once per size on the
    /// render thread, so it is sharp at any scale. Give it a <c>Label</c>, or <c>Role(Role.Decoration)</c> if it says
    /// nothing.
    /// </summary>
    private Element<TMsg> IconCore(
        VectorPath path, [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        ArgumentNullException.ThrowIfNull(path);
        Element<TMsg> element = BoxCore();
        Items[element.Index].IconPath = path.ForTheme(Theme); // a themed icon in this theme's colours
        Items[element.Index].Paint.TextColor = Theme.Text; // drawn in the text colour, which a box has none of
        return element;
    }

    /// <summary>
    /// A line chart of <paramref name="series"/> (app state: changed in place, the same instance every render), drawn
    /// on the GPU across the element's box: <paramref name="lineWidth"/> logical px wide in the text colour
    /// (<c>TextColor</c>, animated like text), and under it the same colour at <paramref name="area"/> opacity fading
    /// to nothing at the bottom edge. The points are sent again only when the series changes. Give it a size, and a
    /// <c>Label</c> that says what it shows.
    /// </summary>
    private Element<TMsg> PlotCore(
        PlotSeries series, float lineWidth = 2, float area = 0, [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0, [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        ArgumentNullException.ThrowIfNull(series);
        Element<TMsg> element = BoxCore();
        ref ElementDesc<TMsg> desc = ref Items[element.Index];
        desc.Plot = series;
        desc.PlotWidth = lineWidth;
        desc.PlotArea = area;
        desc.Role = Role.Image;
        return element;
    }

    /// <summary>
    /// An editable text field showing <paramref name="editor"/> (app state: the same instance every
    /// render). Clicking focuses it; while focused it takes typing, IME composition, caret and
    /// selection keys, clipboard and undo. Caret moves and selection need no re-render; text changes
    /// re-render, re-shaping only this field. Single-line unless <see cref="TextEditor.Multiline"/>,
    /// which also wraps. Give it a width (or <c>Grow</c>): an auto-width field sizes to its text. A single-line
    /// field clips its text and may shrink below it in a row short of room (its least width is 0, as an
    /// <c>&lt;input&gt;</c>'s is), so a long text scrolls in the field rather than widening it.
    /// </summary>
    private Element<TMsg> TextFieldCore(
        TextEditor editor, string? placeholder = null, [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0, [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        return TextField(editor, placeholder, masked: false);
    }

    private Element<TMsg> TextField(TextEditor editor, string? placeholder, bool masked)
    {
        int start = CharCount;
        ReadOnlySpan<char> text = editor.Text, preedit = editor.Preedit;
        bool showPlaceholder = text.IsEmpty && preedit.IsEmpty && !string.IsNullOrEmpty(placeholder);
        if (showPlaceholder)
        {
            AppendChars(placeholder);
        }
        else if (masked)
        {
            // A dot for each UTF-16 unit, so caret and selection indices are the same in the dots as in the text.
            int count = text.Length + preedit.Length;
            EnsureChars(count);
            FreeChars[..count].Fill('\u2022');
            CharCount += count;
        }
        else if (preedit.IsEmpty)
        {
            AppendChars(text);
        }
        else
        {
            // The composition is shown inline at the caret until the IME commits it.
            AppendChars(text[..editor.Caret]);
            AppendChars(preedit);
            AppendChars(text[editor.Caret..]);
        }

        Element<TMsg> element = NewText(start);
        ref ElementDesc<TMsg> desc = ref Items[element.Index];
        desc.Editor = editor;
        desc.Masked = masked;
        desc.ShowsPlaceholder = showPlaceholder;
        desc.Role = Role.TextField;
        desc.Label = placeholder; // the name until Label() or LabelledBy() gives a better one
        desc.LabelIsFallback = true;
        desc.Text.Wrap = editor.Multiline;
        desc.Text.Top = editor.Multiline;
        if (editor.Multiline)
        {
            // It grows with its text; given a height or a max, it scrolls the rest, with a bar as any scroller has.
            desc.Layout.Scroll = ScrollMode.Vertical;
            desc.Layout.Scrollbar = 6;
        }
        else
        {
            // As an <input>: what it holds neither widens it past the room it is given, nor is drawn past its
            // edges as it scrolls to the caret.
            desc.Layout.MinWidth = 0;
            desc.Layout.MinWidthGiven = true;
            desc.Layout.Clip = true;
        }

        desc.Layout.Padding = Edges.Symmetric(8, 6);
        desc.Paint.Fill = Theme.Field;
        desc.Paint.BorderWidth = 1;
        desc.Paint.BorderColor = Theme.FieldBorder;
        desc.Paint.Radius = Theme.Radius;
        return element;
    }

    // Controls -----------------------------------------------------------------------------------

    /// <summary>Diameter of a slider's knob (logical px).</summary>
    public const float SliderKnob = 16;

    // A knob lifts off a light track with a small shadow; the dark theme has none.
    // Whether what is being described sits on glass: a control there shows its selection as a droplet.
    private bool OnGlass()
    {
        for (int i = _depth - 1; i >= 0; i--)
        {
            if (Items[_stack[i]].Paint.IsGlass)
            {
                return true;
            }
        }

        return false;
    }

    // A selection indicator of glass: a lens over the control that slides, stretching, to the selected part and
    // lands with a wobble. Placed by layout like the underline; with reduced transparency it is a raised pill.
    // Room each end of a droplet tab list leaves for the droplet to overshoot (logical px).
    private const float DropletRoom = 10;

    private Element<TMsg> DropletIndicator(float radius)
    {
        Element<TMsg> drop = BoxCore().Absolute(0, 0).Radius(radius)
            .Animate(new SpringSpec(Theme.Spring.Duration, Math.Max(Theme.Spring.Bounce, 0.28))).Role(Role.Decoration);
        if (ReducedTransparency)
        {
            return drop.Fill(Theme.IsDark ? Theme.Track : Theme.RaisedSurface);
        }

        GlassStyle look = Theme.Glass.Clear();
        // Lit a little over what it is on, so it reads as a lens on dark glass as on light.
        var tint = new ColorF(1, 1, 1, Theme.IsDark ? 0.10f : 0.45f);
        return drop.Glass(look with { Tint = tint });
    }

    /// <summary>How much a held knob swells as it turns into a droplet, across and up.</summary>
    public static readonly Vector2 DropletSwell = new(1.9f, 1.45f);

    // A knob is glass under its solid fill: held, the fill clears and it swells into a droplet the track shows through,
    // bent at its rim, and let go it settles back with a wobble. Opaque, it draws as a plain fill and costs no
    // backdrop.
    private Element<TMsg> Droplet(Element<TMsg> knob, bool held)
    {
        if (ReducedTransparency)
        {
            return knob;
        }

        GlassStyle look = Theme.Glass.Clear();
        BoxShadow shadow = Items[knob.Index].Paint.Shadow; // the knob's own, not glass's
        knob.Glass(look);
        Items[knob.Index].Paint.Shadow = shadow;
        knob.Fill(held ? look.Tint : Theme.Knob).PaintSpring(DropletSpring);
        return held ? knob.Scale(DropletSwell.X, DropletSwell.Y) : knob;
    }

    /// <summary>The spring a knob turns into a droplet and back on: quick, with a wobble.</summary>
    public static readonly SpringSpec DropletSpring = new(0.42, 0.32);

    private Element<TMsg> Knob(Element<TMsg> knob)
        => Theme.KnobShadow.A > 0 ? knob.Shadow(0, 1, 2.5f, Theme.KnobShadow) : knob;

    /// <summary>
    /// A button: its label on the theme's raised surface (<see cref="ButtonKind.Standard"/>), in the accent colour
    /// (<see cref="ButtonKind.Primary"/>), in the error colour (<see cref="ButtonKind.Destructive"/>) or as a link
    /// (<see cref="ButtonKind.Link"/>, accent text readable on the page with no fill until hovered, still a button).
    /// Clicking it, or Space/Enter while focused, delivers <paramref name="click"/>. Padding, size and the rest can be
    /// set after.
    /// </summary>
    private Element<TMsg> ButtonCore(
        TMsg click, ReadOnlySpan<char> label, ButtonKind kind = ButtonKind.Standard,
        [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        Element<TMsg> button = Text(label).Padding(14, 7).Radius(Theme.Radius).TextAlign(TextAlign.Center)
            .OnClick(click).Role(Role.Button);
        if (kind == ButtonKind.Link)
        {
            return button.Padding(6, 4).TextColor(Theme.AccentText).HoverFill(Theme.Hover).PressedFill(Theme.Pressed);
        }

        if (kind == ButtonKind.Ghost)
        {
            return button.Padding(8, 6).TextColor(Theme.Text).HoverFill(Theme.Hover).PressedFill(Theme.Pressed);
        }

        ColorF fill = kind switch
        {
            ButtonKind.Primary => Theme.AccentFill,
            ButtonKind.Destructive => Theme.ErrorFill,
            _ => Theme.RaisedSurface,
        };
        // Hover and pressed darken or lighten the button's own colour (the theme's are translucent overlays).
        button.Fill(fill).HoverFill(Over(fill, Theme.Hover)).PressedFill(Over(fill, Theme.Pressed))
            .TextColor(kind == ButtonKind.Standard ? Theme.Text : Theme.OnAccent);
        if (kind == ButtonKind.Standard)
        {
            button.Border(1, Theme.Border);
        }

        return button;
    }

    /// <summary>
    /// A button with an icon before its label (a back chevron and "Orders", a plus and "New"), looking as
    /// <see cref="Button(TMsg, ReadOnlySpan{char}, ButtonKind, string, int, string)"/> does. With no label it is an
    /// icon button: give it a <c>Label</c>, which names it for a screen reader and a script. <see cref="Icons"/> has
    /// the stock ones.
    /// </summary>
    private Element<TMsg> ButtonCore(
        TMsg click, VectorPath icon, ReadOnlySpan<char> label = default, ButtonKind kind = ButtonKind.Standard,
        [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        ArgumentNullException.ThrowIfNull(icon);
        bool bare = label.IsEmpty;
        Element<TMsg> button = RowCore().Gap(6).AlignItems(Align.Center).Padding(bare ? 7 : 10, 7).Radius(Theme.Radius)
            .OnClick(click).Role(Role.Button);
        ColorF text = Theme.Text;
        if (kind == ButtonKind.Link)
        {
            button.Padding(bare ? 4 : 6, 4).HoverFill(Theme.Hover).PressedFill(Theme.Pressed);
            text = Theme.AccentText;
        }
        else if (kind == ButtonKind.Ghost)
        {
            button.Padding(bare ? 6 : 8, 6).HoverFill(Theme.Hover).PressedFill(Theme.Pressed);
        }
        else
        {
            ColorF fill = kind switch
            {
                ButtonKind.Primary => Theme.AccentFill,
                ButtonKind.Destructive => Theme.ErrorFill,
                _ => Theme.RaisedSurface,
            };
            button.Fill(fill).HoverFill(Over(fill, Theme.Hover)).PressedFill(Over(fill, Theme.Pressed));
            if (kind == ButtonKind.Standard)
            {
                button.Border(1, Theme.Border);
            }
            else
            {
                text = Theme.OnAccent;
            }
        }

        using (button.Begin())
        {
            Element<TMsg> mark = Icon(icon).Size(16, 16).TextColor(text).Role(Role.Decoration);
            Items[button.Index].IconTo = mark.Index + 1;
            if (!bare)
            {
                Element<TMsg> words = Text(label).TextColor(text);
                Items[button.Index].TextTo = words.Index + 1;
            }
        }

        return button;
    }

    private static ColorF Over(ColorF under, ColorF top) => ColorF.Over(under, top);

    /// <summary>
    /// A checkbox with an optional label. Clicking it, or Space/Enter while focused, delivers
    /// <paramref name="toggle"/>; the app flips its state and the box animates to the new look.
    /// </summary>
    private Element<TMsg> CheckboxCore(
        bool isChecked, TMsg toggle, ReadOnlySpan<char> label = default, [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0, [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        Element<TMsg> row = RowCore().Gap(8).AlignItems(Align.Center).Padding(4, 3).Radius(6)
            .HoverFill(Theme.Hover).OnClick(toggle).Role(Role.Checkbox, isChecked);
        using (row.Begin())
        {
            // Checked: an accent square with a drawn check mark (a path, not a glyph, so it looks the same whatever
            // fonts the system has); unchecked: an empty field-coloured box.
            using (BoxCore().Size(18, 18).Radius(5).Animate(Theme.Spring)
                .Fill(isChecked ? Theme.Accent : Theme.Field)
                .Border(isChecked ? 0 : 1.5f, isChecked ? Theme.Accent : Theme.FieldBorder)
                .Justify(Justify.Center).AlignItems(Align.Center).Begin())
            {
                // Always present (clear when unchecked), so toggling only animates and creates no visuals.
                Icon(CheckBoxTick).Size(14, 14).TextColor(isChecked ? Theme.OnAccent : ColorF.Transparent)
                    .Role(Role.Decoration);
            }

            if (!label.IsEmpty)
            {
                Text(label);
            }
        }

        return row;
    }

    /// <summary>
    /// A column of <see cref="Radio"/> options, one of which is selected. It is one Tab stop: Tab lands on the
    /// selected option (or the first), and the arrow keys move to the next enabled option and select it. Name it
    /// with <c>Label</c>. Use <c>using (ui.RadioGroup().Label("Size").Begin()) { ui.Radio(...); ... }</c>.
    /// </summary>
    private Element<TMsg> RadioGroupCore(
        [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        Element<TMsg> group = ColumnCore().Gap(2);
        ref ElementDesc<TMsg> desc = ref Items[group.Index];
        desc.Role = Role.RadioGroup;
        desc.Roving = Roving.Radio;
        return group;
    }

    /// <summary>
    /// One option of a <see cref="RadioGroup"/>: a circle with an animated dot when <paramref name="selected"/>,
    /// and a label. Clicking it, or moving to it with the arrow keys, delivers <paramref name="select"/>.
    /// Like every control: its state, then the message it sends, then its label.
    /// </summary>
    private Element<TMsg> RadioCore(
        bool selected, TMsg select, ReadOnlySpan<char> label = default, [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0, [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        Element<TMsg> row = RowCore().Gap(8).AlignItems(Align.Center).Padding(4, 3).Radius(Theme.Radius)
            .HoverFill(Theme.Hover).OnClick(select).Role(Role.RadioButton, selected);
        using (row.Begin())
        {
            using (BoxCore().Size(18, 18).Radius(9).Animate(Theme.Spring)
                .Fill(selected ? Theme.Accent : Theme.Field)
                .Border(selected ? 0 : 1.5f, selected ? Theme.Accent : Theme.FieldBorder)
                .Justify(Justify.Center).AlignItems(Align.Center).Begin())
            {
                // Always present, so selecting only animates: the dot grows from the centre.
                BoxCore().Size(8, 8).Radius(4).Fill(Theme.OnAccent).Scale(selected ? 1 : 0).Animate(Theme.Spring)
                    .Role(Role.Decoration);
            }

            if (!label.IsEmpty)
            {
                Text(label);
            }
        }

        return row;
    }

    /// <summary>
    /// A column of <see cref="ListItem"/>s the user picks one of, as an inbox, a file list or a master-detail
    /// list does. It is one Tab stop: Tab lands on the selected item (or the first); Up and Down move and select,
    /// stopping at the ends, Home and End jump to them, and the item moved to scrolls into view. Name it with
    /// <c>Label</c>; chain <c>.Virtualize(count, rowHeight)</c> and <c>.Scrollbars()</c> for a long one, and
    /// <c>ScrollToRow(key, row)</c> from <c>Update</c> brings a row the app picked into view.
    /// Use <c>using (ui.ListBox(label: "Orders")) { ui.ListItem(...); ... }</c>.
    /// </summary>
    private Element<TMsg> ListBoxCore(
        [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        Element<TMsg> list = ColumnCore().Gap(2);
        ref ElementDesc<TMsg> desc = ref Items[list.Index];
        desc.Role = Role.ListBox;
        desc.Roving = Roving.Options;
        return list;
    }

    /// <summary>
    /// One item of a <see cref="ListBox"/>: a row filled with <see cref="Theme.Selection"/> when
    /// <paramref name="selected"/>, its text kept readable on it; a fill given it is for when it isn't selected.
    /// Clicking it, or moving to it with the arrow keys, delivers <paramref name="select"/>. Put its content inside:
    /// <c>using (ui.ListItem(i == sel, new Pick(i), id: id))</c>; it is named by its text, or by <c>Label</c>.
    /// </summary>
    private Element<TMsg> ListItemCore(
        bool selected, TMsg select, [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        Element<TMsg> item = RowCore().Gap(8).AlignItems(Align.Center).Padding(8, 6).Radius(Theme.Radius)
            .Fill(selected ? Theme.Selection : ColorF.Transparent).HoverFill(selected ? Theme.Selection : Theme.Hover)
            .OnClick(select).Role(Role.Option, selected);
        Items[item.Index].KeepsSelection = selected;
        return item;
    }

    /// <summary>
    /// A row of <see cref="Tab"/>s with an underline that slides to the selected one. It is one Tab stop: Tab
    /// lands on the selected tab; Left and Right move and select, Home and End jump to the ends, and Ctrl+Tab and
    /// Ctrl+Shift+Tab cycle from anywhere in the window. When the tabs don't fit, the row scrolls sideways (wheel
    /// or drag of the trackpad) and keeps the selected tab in view. Put the selected tab's content in a
    /// <see cref="TabPanel"/> below it. Use <c>using (ui.Tabs().Label("Sections").Begin()) { ui.Tab(...); ... }</c>.
    /// </summary>
    private Element<TMsg> TabsCore(
        TabLook look = TabLook.Underline, [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0, [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        Element<TMsg> list = look == TabLook.Sidebar
            ? ColumnCore().Gap(2)
            : RowCore().Gap(2).Scroll(ScrollMode.Horizontal);
        ref ElementDesc<TMsg> desc = ref Items[list.Index];
        desc.Role = Role.TabList;
        desc.Roving = Roving.Tabs;
        desc.Droplet = look == TabLook.Droplet;
        if (look == TabLook.Droplet)
        {
            // The list clips what scrolls, and the droplet's spring and stretch carry it past the first and last tab.
            list.Padding(DropletRoom, 0);
        }

        return list;
    }

    /// <summary>
    /// One tab of <see cref="Tabs"/>: its label, in the text colour when <paramref name="selected"/> and muted
    /// otherwise. Clicking it, or moving to it with the arrow keys, delivers <paramref name="select"/>.
    /// </summary>
    private Element<TMsg> TabCore(
        bool selected, TMsg select, ReadOnlySpan<char> label, VectorPath? icon = null,
        [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        ref ElementDesc<TMsg> parent = ref Items[_stack[_depth - 1]];
        if (parent.Roving == Roving.Tabs && parent.Layout.Direction == Axis.Column)
        {
            return SidebarTab(selected, select, label, icon);
        }

        // The list's underline is its first child, added with its first tab (Tabs() can't add children: it isn't open
        // yet).
        bool droplet = parent.Droplet;
        if (parent.Roving == Roving.Tabs && parent.ChildCount == 0)
        {
            Element<TMsg> line = droplet ? DropletIndicator(999)
                : BoxCore().Absolute(0, 0).Size(0, 2).Radius(1).Fill(Theme.Accent).Animate(Theme.Spring)
                    .Role(Role.Decoration);
            Items[line.Index].TabIndicator = true;
        }

        Element<TMsg> tab = BoxCore().Padding(droplet ? 16 : 12, 8).Radius(droplet ? 999 : Theme.Radius)
            .HoverFill(Theme.Hover).OnClick(select).Role(Role.Tab, selected);
        using (tab.Begin())
        {
            Text(label).TextColor(selected ? Theme.Text : Theme.MutedText).Animate(Theme.Spring);
        }

        return tab;
    }

    // A tab of a sidebar (Tabs(TabLook.Sidebar)): a row with its icon, filled with a tint of the accent when selected.
    private Element<TMsg> SidebarTab(bool selected, TMsg select, ReadOnlySpan<char> label, VectorPath? icon)
    {
        float tint = Theme.IsDark ? 0.20f : 0.12f;
        ColorF fill = selected ? Theme.Accent.WithAlpha(tint) : ColorF.Transparent;
        Element<TMsg> tab = RowCore().Gap(10).Padding(10, 9).AlignItems(Align.Center).Radius(Theme.Radius)
            .Fill(fill).HoverFill(selected ? fill : Theme.Hover).PressedFill(Theme.Pressed).OnClick(select)
            .Role(Role.Tab, selected);
        using (tab.Begin())
        {
            if (icon != null)
            {
                Icon(icon).Size(16, 16).TextColor(selected ? Theme.AccentText : Theme.MutedText).Role(Role.Decoration);
            }

            Text(label).Bold(selected);
        }

        return tab;
    }

    /// <summary>
    /// A card: a surface with the theme's border, corners (<see cref="Theme.CardRadius"/>) and shadow, clipping what's
    /// in it. Its children go in a column, or a row with <c>Card(Axis.Row)</c>.
    /// </summary>
    private Element<TMsg> CardCore(
        Axis direction = Axis.Column, [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        return BoxCore().Direction(direction).Radius(Theme.CardRadius).Fill(Theme.Surface).Border(1, Theme.Border)
            .Clip().Shadow(Theme.CardShadow);
    }

    /// <summary>
    /// A bar of actions along an edge of what it's in, sliding in from that edge when it appears and out when it
    /// goes: a row, its items centred, on the raised surface with a border on its inner side. The bar that offers to
    /// save changes: <c>if (changed) using (ui.ActionBar().Label("Unsaved changes").Begin()) { ... }</c>.
    /// </summary>
    private Element<TMsg> ActionBarCore(
        TransitionEdge edge = TransitionEdge.Bottom, [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0, [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        Edges border = edge switch
        {
            TransitionEdge.Top => new Edges(0, 0, 0, 1),
            TransitionEdge.Left => new Edges(0, 0, 1, 0),
            TransitionEdge.Right => new Edges(1, 0, 0, 0),
            _ => new Edges(0, 1, 0, 0),
        };
        bool across = edge is TransitionEdge.Top or TransitionEdge.Bottom;
        Element<TMsg> bar = RowCore().Gap(10).Padding(new Edges(24, 12, 16, 12)).AlignItems(Align.Center)
            .Fill(Theme.RaisedSurface).Border(border, Theme.Border).Transition(Transition.Slide(edge)).Role(Role.Group);
        return across ? bar.FillWidth() : bar.FillHeight();
    }

    /// <summary>
    /// A segmented control: a row of <see cref="Segment"/>s on a track, with a raised pill behind the selected one
    /// that slides and stretches to it. For picking one of a few views or modes. It is one Tab stop: Left and Right
    /// move and select, Home and End jump to the ends. Read as a radio group; name it with <c>Label</c>. Give the
    /// segments <c>Grow(1)</c> and the control a width for equal segments.
    /// Use <c>using (ui.Segmented().Label("View").Begin()) { ui.Segment(...); ... }</c>.
    /// </summary>
    private Element<TMsg> SegmentedCore(
        [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        // On glass the track is a shade over what shows through, so the droplet has something to bend.
        Element<TMsg> track = RowCore().Gap(2).Padding(2).Radius(Theme.Radius + 2)
            .Fill(OnGlass() && !ReducedTransparency ? Theme.Pressed : Over(Theme.Background, Theme.Pressed));
        ref ElementDesc<TMsg> desc = ref Items[track.Index];
        desc.Role = Role.RadioGroup;
        desc.Roving = Roving.Segments;
        return track;
    }

    /// <summary>
    /// One segment of <see cref="Segmented"/>: its label, in the text colour when <paramref name="selected"/> and
    /// muted otherwise. Clicking it, or moving to it with the arrow keys, delivers <paramref name="select"/>.
    /// </summary>
    private Element<TMsg> SegmentCore(
        bool selected, TMsg select, ReadOnlySpan<char> label, [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0, [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        // The pill is the track's first child, added with its first segment, like the tab underline.
        ref ElementDesc<TMsg> parent = ref Items[_stack[_depth - 1]];
        bool glass = OnGlass() && !ReducedTransparency;
        if (parent.Roving == Roving.Segments && parent.ChildCount == 0 && glass)
        {
            Items[DropletIndicator(Theme.Radius).Index].TabIndicator = true;
        }
        else if (parent.Roving == Roving.Segments && parent.ChildCount == 0)
        {
            ColorF pillFill = parent.AccentPill
                ? Theme.AccentFill
                : (Theme.IsDark ? Theme.Track : Theme.RaisedSurface);
            Element<TMsg> pill = BoxCore().Absolute(0, 0).Radius(Theme.Radius)
                .Fill(pillFill).Animate(Theme.Spring).Role(Role.Decoration);
            if (!parent.AccentPill && Theme.KnobShadow.A > 0)
            {
                pill.Shadow(0, 1, 2.5f, Theme.KnobShadow);
            }

            Items[pill.Index].TabIndicator = true;
        }

        Element<TMsg> segment = BoxCore().Padding(12, 5).Radius(Theme.Radius).HoverFill(Theme.Hover).OnClick(select)
            .AlignItems(Align.Center).Role(Role.RadioButton, selected);
        // On glass the droplet shows which is selected, and muted text over the shaded track fell under 4.5:1.
        ColorF labelColor = selected
            ? (parent.AccentPill && !glass ? Theme.OnAccent : Theme.Text)
            : (glass ? Theme.Text : Theme.MutedText);
        using (segment.Begin())
        {
            Text(label).TextColor(labelColor).Animate(Theme.Spring);
        }

        return segment;
    }

    // Menu bars ------------------------------------------------------------------------------------

    /// <summary>
    /// A row of <see cref="MenuTitle"/>s across the top of a window. Open menus are the app's state, like popups:
    /// describe a title's <see cref="Menu"/> inside it while it is open. While one is open, moving the pointer over
    /// another title sends that title's message, and Left and Right move between them. F10 focuses the first title.
    /// </summary>
    /// <example>
    /// <code>
    /// using (ui.MenuBar().Begin())
    /// {
    ///     using (ui.MenuTitle(open == 0, new Msg(Act.Open, 0), "File").Begin())
    ///         if (open == 0)
    ///             using (ui.Menu().OnDismiss(new Msg(Act.Close)).Begin())
    ///             {
    ///                 ui.MenuItem(new Msg(Act.Save), "Save", new KeyChord(Keys.S, KeyModifiers.Ctrl));
    ///                 ui.MenuSeparator();
    ///                 ui.MenuItem(new Msg(Act.Quit), "Quit");
    ///             }
    ///     ...
    /// }
    /// </code>
    /// </example>
    private Element<TMsg> MenuBarCore(
        [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        Element<TMsg> bar = RowCore().Gap(2).Padding(4, 3).Fill(Theme.Surface).AlignItems(Align.Center);
        ref ElementDesc<TMsg> desc = ref Items[bar.Index];
        desc.Role = Role.MenuBar;
        desc.MenuPart = MenuPart.Bar;
        return bar;
    }

    /// <summary>
    /// A title in a <see cref="MenuBar"/>: shaded while <paramref name="open"/>. A press sends
    /// <paramref name="toggle"/>; so do Down, Enter and Space with it focused, and moving onto it while another
    /// title of the bar is open. Open its <see cref="Menu"/> with <c>Begin()</c> on the title.
    /// </summary>
    private Element<TMsg> MenuTitleCore(
        bool open, TMsg toggle, ReadOnlySpan<char> label, [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0, [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        Element<TMsg> title = BoxCore().Padding(10, 4).Radius(Theme.Radius).OnClick(toggle).Role(Role.MenuItem)
            .Fill(open ? Theme.Pressed : ColorF.Transparent).HoverFill(open ? Theme.Pressed : Theme.Hover);
        ref ElementDesc<TMsg> desc = ref Items[title.Index];
        desc.MenuPart = MenuPart.Title;
        desc.Expanded = open;
        using (title.Begin())
        {
            Text(label);
        }

        return title;
    }

    /// <summary>
    /// A menu: a popup of <see cref="MenuItem"/>s, <see cref="MenuCheck"/>s, <see cref="MenuSeparator"/>s and
    /// <see cref="SubMenu"/>s, described inside its title or submenu item while it is open, with <c>OnDismiss</c>.
    /// Up and Down move through its items, typing a letter moves to the next item starting with it, Escape closes
    /// it. A submenu's menu opens to the right (<see cref="PopupPlacement.Right"/>), flipping at the window's edge.
    /// </summary>
    private Element<TMsg> MenuCore(
        PopupPlacement placement = PopupPlacement.Below, [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0, [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        Element<TMsg> menu = PopupCore(placement).MinWidth(200)
            .Shadow(0, 6, 18, new ColorF(0, 0, 0, Theme.IsDark ? 0.45f : 0.18f));
        ref ElementDesc<TMsg> desc = ref Items[menu.Index];
        desc.MatchAnchorWidth = false;
        desc.MenuPart = MenuPart.Menu;
        desc.Role = Role.Menu;
        return menu;
    }

    private Element<TMsg> MenuRow(TMsg click) =>
        RowCore().Gap(MenuRowGap).Padding(10, 5).Radius(Theme.Radius - 2).HoverFill(Theme.Hover)
            .AlignItems(Align.Center).OnClick(click);

    /// <summary>
    /// A menu item: <paramref name="icon"/> if given, its label, and <paramref name="shortcut"/>'s name at the right
    /// ("Ctrl+S"). The chord works while the menu is open; bind it with <see cref="Shortcut"/> too for when it is
    /// closed. In a menu where any item has an icon, the labels of the items without one line up with the rest.
    /// </summary>
    private Element<TMsg> MenuItemCore(
        TMsg click, ReadOnlySpan<char> label, KeyChord shortcut = default, VectorPath? icon = null,
        [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        Element<TMsg> item = MenuRow(click).Role(Role.MenuItem).Shortcut(shortcut);
        Items[item.Index].MenuPart = MenuPart.Item;
        using (item.Begin())
        {
            MenuLabel(item.Index, label, icon);
            MenuChord(shortcut);
        }

        return item;
    }

    /// <summary>
    /// A menu item that is checked or not, with a check mark at the right while <paramref name="isChecked"/>.
    /// </summary>
    private Element<TMsg> MenuCheckCore(
        bool isChecked, TMsg toggle, ReadOnlySpan<char> label, KeyChord shortcut = default, VectorPath? icon = null,
        [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        Element<TMsg> item = MenuRow(toggle).Role(Role.CheckMenuItem, isChecked).Shortcut(shortcut);
        Items[item.Index].MenuPart = MenuPart.Item;
        using (item.Begin())
        {
            MenuLabel(item.Index, label, icon);
            MenuChord(shortcut);
            // Always present (clear when unchecked), so checking only fades it in.
            Icon(MenuTick).Size(MenuCheckWidth, MenuCheckWidth).TextColor(isChecked ? Theme.Accent : ColorF.Transparent)
                .Animate(Theme.Spring).Role(Role.Decoration);
        }

        return item;
    }

    // Check marks are drawn, not glyphs: the bundled fonts lack U+2714, and a system font's differs by system.
    private static readonly VectorPath CheckBoxTick =
        VectorPath.Parse("M1.6 6.7l3.2 3.2 5.8-7.6", 12).WithStroke(2.3f, LineCap.Round, LineJoin.Round);
    private static readonly VectorPath MenuTick =
        VectorPath.Parse("M1.6 7.4l3.8 3.8 7.2-9.2", 14).WithStroke(2.7f, LineCap.Round, LineJoin.Round);

    // Menu icons are this size, this far from their label; a check mark is this wide, this far from the shortcut.
    private const float MenuIconSize = 16, MenuIconGap = 10, MenuCheckWidth = 14, MenuRowGap = 24;

    private void MenuLabel(int item, ReadOnlySpan<char> label, VectorPath? icon)
    {
        if (icon == null)
        {
            Text(label).Grow(1);
            return;
        }

        Items[item].MenuIcon = true;
        using (RowCore().Grow(1).Gap(MenuIconGap).AlignItems(Align.Center).Begin())
        {
            Icon(icon).Size(MenuIconSize, MenuIconSize).TextColor(Theme.MutedText).Role(Role.Decoration);
            Text(label).Grow(1);
        }
    }

    // Lines a menu's items up. When any item has an icon, the items without one move their labels over; when any item
    // is a check item, the plain items keep the check mark's room at the right, so every shortcut ends at one edge.
    private void AlignMenu(int menu)
    {
        bool icons = false, checks = false;
        for (int item = Items[menu].FirstChild; item >= 0; item = Items[item].NextSibling)
        {
            icons |= Items[item].MenuIcon;
            checks |= Items[item].MenuPart == MenuPart.Item && Items[item].Role == Role.CheckMenuItem;
        }

        if (!icons && !checks)
        {
            return;
        }

        for (int item = Items[menu].FirstChild; item >= 0; item = Items[item].NextSibling)
        {
            ref ElementDesc<TMsg> itemDesc = ref Items[item];
            if (itemDesc.MenuPart is not (MenuPart.Item or MenuPart.Sub or MenuPart.Heading))
            {
                continue;
            }

            Edges padding = itemDesc.Layout.Padding;
            if (icons && !itemDesc.MenuIcon)
            {
                padding = padding with { Left = padding.Left + MenuIconSize + MenuIconGap };
            }

            if (checks && itemDesc.MenuPart == MenuPart.Item && itemDesc.Role != Role.CheckMenuItem)
            {
                padding = padding with { Right = padding.Right + MenuCheckWidth + MenuRowGap };
            }

            itemDesc.Layout.Padding = padding;
        }
    }

    private void MenuChord(KeyChord shortcut)
    {
        if (shortcut.IsNone)
        {
            return;
        }

        Span<char> name = stackalloc char[32];
        // the item says its shortcut already
        Text(name[..shortcut.Format(name)]).TextColor(Theme.MutedText).Role(Role.Decoration);
    }

    /// <summary>
    /// A heading over a group of menu items, "Sort by" or "Theme": muted and small, its text lined up with the items'
    /// labels. It isn't an item: the keys and the pointer pass it by.
    /// </summary>
    private Element<TMsg> MenuHeadingCore(
        ReadOnlySpan<char> heading, [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        Element<TMsg> text = Text(heading).Padding(10, 5).FontSize(Theme.FontSize - 2).Bold()
            .TextColor(Theme.MutedText).Role(Role.Heading);
        Items[text.Index].MenuPart = MenuPart.Heading;
        return text;
    }

    /// <summary>A line between groups of menu items.</summary>
    private Element<TMsg> MenuSeparatorCore(
        [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        Element<TMsg> gap = BoxCore().Padding(6, 4).Role(Role.Decoration);
        using (gap.Begin())
        {
            BoxCore().Height(1).Fill(Theme.Border);
        }

        return gap;
    }

    /// <summary>
    /// A menu item that opens a menu of its own, with a chevron at the right; shaded while <paramref name="open"/>.
    /// A press, Right or Enter sends <paramref name="toggle"/>, and so does resting the pointer on it; resting on
    /// another item of its menu sends the submenu's <c>OnDismiss</c>, as does Left in it. Describe its
    /// <see cref="Menu"/>(<see cref="PopupPlacement.Right"/>) inside it with <c>Begin()</c>.
    /// </summary>
    private Element<TMsg> SubMenuCore(
        bool open, TMsg toggle, ReadOnlySpan<char> label, VectorPath? icon = null,
        [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        Element<TMsg> item = MenuRow(toggle).Role(Role.MenuItem);
        if (open)
        {
            item.Fill(Theme.Hover);
        }

        ref ElementDesc<TMsg> desc = ref Items[item.Index];
        desc.MenuPart = MenuPart.Sub;
        desc.Expanded = open;
        using (item.Begin())
        {
            MenuLabel(item.Index, label, icon);
            Text("›").TextColor(Theme.MutedText).Role(Role.Decoration);
        }

        return item;
    }

    // Dialogs --------------------------------------------------------------------------------------

    /// <summary>
    /// A dialog: a card centred in the window over a scrim that covers the rest. It is modal: presses on the scrim
    /// go nowhere, and the keyboard stays inside it. Escape sends its <c>OnDismiss</c>. Opening it focuses its first
    /// single-line text field, or else its <c>Default()</c> button, or else its first focusable element; Enter presses
    /// the default button; closing it gives the focus back. A <c>DialogTitle</c> inside it names it, or else a
    /// <c>Label</c> or <c>LabelledBy</c>.
    /// Describe it while it is open, anywhere:
    /// <c>using (ui.Dialog().OnDismiss(Msg.Cancel).Label("Rename").Begin()) { ... }</c>.
    /// </summary>
    private Element<TMsg> DialogCore(
        [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        // The scrim comes first, a sibling, so the card is drawn and hit above it.
        Element<TMsg> scrim = BoxCore().Fill(Theme.Scrim).Role(Role.Decoration);
        ref ElementDesc<TMsg> scrimDesc = ref Items[scrim.Index];
        scrimDesc.Overlay = true;
        scrimDesc.Scrim = true;
        scrimDesc.Layout.Absolute = true;

        Element<TMsg> card = ColumnCore().Gap(12).Padding(20).MinWidth(320).MaxWidth(480).Radius(12)
            .Fill(Theme.RaisedSurface).Border(1, Theme.Border)
            .Shadow(0, 12, 32, new ColorF(0, 0, 0, Theme.IsDark ? 0.5f : 0.22f));
        ref ElementDesc<TMsg> cardDesc = ref Items[card.Index];
        cardDesc.Overlay = true;
        cardDesc.Modal = true;
        cardDesc.Layout.Absolute = true;
        cardDesc.Layout.Scroll = ScrollMode.Vertical; // in a window too short for it, its contents scroll
        cardDesc.Layout.Clip = true;
        cardDesc.Role = Role.Dialog;
        return card;
    }

    internal const string DialogTitleKey = "gpu-cs.dialog.title", DialogTextKey = "gpu-cs.dialog.text";

    /// <summary>
    /// A dialog's title: larger and bold. Names the <see cref="Dialog"/> it is in when that has no label.
    /// </summary>
    private Element<TMsg> DialogTitleCore(
        ReadOnlySpan<char> title, [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        return Text(title).Id(DialogTitleKey).FontSize(Theme.FontSize + 3).Bold().Wrap();
    }

    /// <summary>
    /// A message box: <paramref name="title"/>, <paramref name="text"/> and an OK button that sends
    /// <paramref name="ok"/> (as does Escape).
    /// </summary>
    private Element<TMsg> MessageBoxCore(
        ReadOnlySpan<char> title, ReadOnlySpan<char> text, TMsg ok, [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0, [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        Element<TMsg> dialog = DialogCore().OnDismiss(ok).Role(Role.Alert).LabelledBy(DialogTitleKey)
            .DescribedBy(DialogTextKey);
        using (dialog.Begin())
        {
            DialogTitle(title);
            Text(text).Id(DialogTextKey).Wrap().TextColor(Theme.MutedText);
            using (RowCore().Id("gpu-cs.dialog.buttons").Gap(8).Justify(Justify.End).Begin())
            {
                Button("OK", ok, ButtonKind.Primary).Id(1).Default().MinWidth(80);
            }
        }

        return dialog;
    }

    /// <summary>
    /// A dialog that asks: <paramref name="title"/>, <paramref name="text"/>, a Cancel button sending
    /// <paramref name="cancel"/> (as does Escape) and a <paramref name="confirmLabel"/> button sending
    /// <paramref name="confirm"/>, drawn as <paramref name="kind"/>. Enter presses the confirm button, except for a
    /// destructive one, where it presses Cancel.
    /// </summary>
    private Element<TMsg> ConfirmCore(
        ReadOnlySpan<char> title, ReadOnlySpan<char> text, ReadOnlySpan<char> confirmLabel, TMsg confirm, TMsg cancel,
        ButtonKind kind = ButtonKind.Primary, [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0, [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        Element<TMsg> dialog = DialogCore().OnDismiss(cancel).Role(Role.Alert).LabelledBy(DialogTitleKey)
            .DescribedBy(DialogTextKey);
        bool destructive = kind == ButtonKind.Destructive;
        using (dialog.Begin())
        {
            DialogTitle(title);
            Text(text).Id(DialogTextKey).Wrap().TextColor(Theme.MutedText);
            using (RowCore().Id("gpu-cs.dialog.buttons").Gap(8).Justify(Justify.End).Begin())
            {
                Button("Cancel", cancel).Id(1).Default(destructive).MinWidth(80);
                Button(confirmLabel, confirm, kind).Id(2).Default(!destructive).MinWidth(80);
            }
        }

        return dialog;
    }

    /// <summary>
    /// The content of the selected <see cref="Tab"/>: a column, read out by screen readers as a tab panel.
    /// </summary>
    private Element<TMsg> TabPanelCore(
        [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        return ColumnCore().Role(Role.TabPanel);
    }

    /// <summary>
    /// A progress bar, filled to <paramref name="fraction"/> (0 to 1) in the accent colour. Each new value springs
    /// in. It fills the width it is given; set one with <c>Width</c> in a row.
    /// </summary>
    private Element<TMsg> ProgressCore(
        float fraction, [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        float clamped = float.IsNaN(fraction) ? 0 : Math.Clamp(fraction, 0, 1);
        Element<TMsg> track = ProgressTrack(clamped);
        using (track.Begin())
        {
            // Grow weights rather than a scale, so the rounded ends stay round at every value.
            BoxCore().Id(1).Grow(clamped).Radius(3).Fill(Theme.Accent).Animate(Theme.Spring).Role(Role.Decoration);
            BoxCore().Id(2).Grow(1 - clamped).Role(Role.Decoration);
        }

        return track;
    }

    /// <summary>
    /// A progress bar for work of unknown length: a segment sliding across the track, run by the compositor. It
    /// draws frames only while it is on screen: not once removed, scrolled out, at opacity 0, or in a hidden or
    /// minimised window.
    /// </summary>
    private Element<TMsg> ProgressCore(
        [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        Element<TMsg> track = ProgressTrack(-1);
        using (track.Begin())
        {
            Element<TMsg> slider = RowCore().Id(3).Absolute(0, 0).FillWidth().FillHeight().Role(Role.Decoration);
            // From fully off the left (-0.4 of the width) to fully off the right (+1.0).
            Items[slider.Index].Loop = new Vector4((float)Compositing.LoopKind.Slide, 1.6f, -0.4f, 1.4f);
            using (slider.Begin())
            {
                BoxCore().Grow(0.4f).Radius(3).Fill(Theme.Accent);
                BoxCore().Grow(0.6f);
            }
        }

        return track;
    }

    private Element<TMsg> ProgressTrack(float value)
    {
        Element<TMsg> track = RowCore().Height(6).MinWidth(40).Radius(3).Fill(Theme.Track).Clip();
        ref ElementDesc<TMsg> desc = ref Items[track.Index];
        desc.Role = Role.ProgressBar;
        desc.HasProgress = true;
        desc.Progress = value;
        return track;
    }

    /// <summary>Default width and height of a <see cref="ProgressRing"/>, logical px.</summary>
    public const float ProgressRingSize = 96;

    /// <summary>
    /// A ring filled clockwise from 12 o'clock to <paramref name="fraction"/> (0 to 1), <paramref name="thickness"/>
    /// px wide, over a track in the theme's track colour. The arc goes from <paramref name="from"/> to
    /// <paramref name="to"/> along it (both the accent colour when not given), and each new value springs in. It is a
    /// column with its content centred, 96 x 96 by default (<c>Size</c> changes it; keep it square), for a figure
    /// and a word under it: <c>using (ui.ProgressRing(0.6f, label: "Estimate")) { ui.Text("60 %"); }</c>.
    /// </summary>
    private Element<TMsg> ProgressRingCore(
        float fraction, float thickness = 10, ColorF? from = null, ColorF? to = null,
        [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        float clamped = float.IsNaN(fraction) ? 0 : Math.Clamp(fraction, 0, 1);
        ColorF start = from ?? Theme.Accent;
        Element<TMsg> ring = ColumnCore().Size(ProgressRingSize, ProgressRingSize).Center();
        ref ElementDesc<TMsg> desc = ref Items[ring.Index];
        // A round border is the track; the arc is drawn over it (GradientKind.Ring), its angle springing.
        desc.Paint.Radius = ProgressRingSize * 100;
        desc.Paint.BorderWidth = thickness;
        desc.Paint.BorderColor = Theme.Track;
        desc.Paint.Fill = start;
        desc.Paint.Gradient = GradientKind.Ring;
        desc.Paint.GradientTo = to ?? start;
        desc.Paint.GradientAngle = clamped * 360;
        desc.Paint.StripeWidth = thickness;
        desc.Role = Role.ProgressBar;
        desc.HasProgress = true;
        desc.Progress = clamped;
        return ring;
    }

    private static readonly VectorPath SpinnerArc =
        VectorPath.Parse("M12 3a9 9 0 1 1-9 9").WithStroke(2.5f, LineCap.Round, LineJoin.Round);

    /// <summary>
    /// A turning arc in the accent colour (20 x 20; <c>Size</c> changes it), for waits of unknown length. Like
    /// <see cref="Progress()"/>, it draws frames only while it is on screen.
    /// </summary>
    private Element<TMsg> SpinnerCore(
        [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        Element<TMsg> spinner = Icon(SpinnerArc).Size(20, 20).TextColor(Theme.Accent);
        ref ElementDesc<TMsg> desc = ref Items[spinner.Index];
        desc.Loop = new Vector4((float)Compositing.LoopKind.Spin, 0.9f, 0, 0);
        desc.Role = Role.ProgressBar;
        desc.HasProgress = true;
        desc.Progress = -1;
        return spinner;
    }

    /// <summary>How long a skeleton's light waits between crossings of the window, in seconds.</summary>
    public const float SkeletonRest = 0.5f;

    /// <summary>
    /// A block standing in for content still loading: a line of text 14 px tall by default, or with <c>Size</c>
    /// and <c>Radius</c> a picture or an avatar. A soft light sweeps across every skeleton in the window at
    /// once, run by the compositor: the app doesn't render while it waits, and the light draws frames only while
    /// a skeleton is on screen. It is a decoration; name what is loading on what holds it (<c>busy: true</c> on a
    /// container makes a screen reader say it's loading).
    /// </summary>
    private Element<TMsg> SkeletonCore(
        [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        Element<TMsg> block = BoxCore().Height(14).Radius(6).Fill(Theme.Track).Clip().Role(Role.Decoration);
        ColorF light = Theme.IsDark ? new ColorF(1, 1, 1, 0.08f) : new ColorF(1, 1, 1, 0.6f);
        ColorF none = light.WithAlpha(0);
        using (block.Begin())
        {
            Element<TMsg> band = RowCore().Id(1).Absolute(0, 0).Width(SkeletonBand).FillHeight().Role(Role.Decoration);
            Items[band.Index].Loop = new Vector4((float)Compositing.LoopKind.Sweep, SkeletonRest, 0, 0);
            using (band.Begin())
            {
                BoxCore().Id(1).Grow().FillHeight().Gradient(GradientFill.Linear(none, light, 90));
                BoxCore().Id(2).Grow().FillHeight().Gradient(GradientFill.Linear(light, none, 90));
            }
        }

        return block;
    }

    // How wide a skeleton's light is, in px.
    private const float SkeletonBand = 280;

    private static readonly VectorPath ChevronDownIcon =
        VectorPath.Parse("M7 10l5 5 5-5").WithStroke(2, LineCap.Round, LineJoin.Round);

    /// <summary>
    /// A dropdown: a button showing the selected option and a chevron, opening a list below it (above when there
    /// is no room) at least as wide. Space, Enter or Alt+Down open it; Up, Down, Home, End and typing the start of
    /// a label move; Enter or a click picks; Escape or a click outside closes. Up and Down on the closed button
    /// change the value. Picking another option sets <see cref="SelectState.Selected"/> and delivers
    /// <paramref name="changed"/>. <paramref name="options"/> is the app's array (kept, not copied).
    /// </summary>
    private Element<TMsg> SelectCore(
        SelectState state, SelectOption[] options, TMsg changed, [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0, [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(options);
        state.Options = options;
        int selected = state.Selected;
        Element<TMsg> button = RowCore().MinHeight(30).Padding(10, 4).Gap(8).AlignItems(Align.Center)
            .Radius(Theme.Radius).Fill(Theme.Field).Border(1, Theme.FieldBorder).OnClick(changed);
        ref ElementDesc<TMsg> desc = ref Items[button.Index];
        desc.Select = state;
        desc.SelectPart = SelectPart.Button;
        desc.Role = Role.ComboBox;
        using (button.Begin())
        {
            Text((uint)selected < (uint)options.Length ? options[selected].Label : "").Id(1).Grow().Ellipsis();
            Icon(ChevronDownIcon).Id(2).Size(16, 16).TextColor(Theme.MutedText).Role(Role.Decoration);
            if (state.IsOpen)
            {
                Element<TMsg> popup = PopupCore().Id(3).Padding(0);
                ref ElementDesc<TMsg> popupDesc = ref Items[popup.Index];
                popupDesc.Select = state;
                popupDesc.SelectPart = SelectPart.List;
                popupDesc.HasDismiss = true;
                popupDesc.Role = Role.ListBox;
                using (popup.Begin())
                using (ColumnCore().Id(1).Padding(4).Gap(1).MaxHeight(280).Scroll().Scrollbars().Begin())
                {
                    for (int i = 0; i < options.Length; i++)
                    {
                        SelectRow(state, options[i], i, i == selected, changed);
                    }
                }
            }
        }

        return button;
    }

    private void SelectRow(SelectState state, in SelectOption option, int index, bool selected, TMsg changed)
    {
        Element<TMsg> row = RowCore().Id(index + 1).Padding(8, 5).Gap(8).AlignItems(Align.Center)
            .Radius(MathF.Max(0, Theme.Radius - 2)).Fill(selected ? Theme.Pressed : ColorF.Transparent)
            .HoverFill(selected ? Theme.Pressed : Theme.Hover).OnClick(changed).Role(Role.Option, selected);
        ref ElementDesc<TMsg> desc = ref Items[row.Index];
        desc.Select = state;
        desc.SelectPart = SelectPart.Option;
        desc.OptionIndex = index;
        if (option.Disabled)
        {
            row.Disabled();
        }

        using (row.Begin())
        {
            if (option.Icon is { } icon)
            {
                Icon(icon).Id(1).Size(16, 16).Role(Role.Decoration);
            }

            if (option.Secondary is { } secondary)
            {
                using (ColumnCore().Id(2).Begin())
                {
                    Text(option.Label);
                    Text(secondary).FontSize(Theme.FontSize - 2).TextColor(Theme.MutedText);
                }
            }
            else
            {
                Text(option.Label).Id(3);
            }
        }

        if (option.Secondary != null)
        {
            row.Label(option.Label); // a screen reader says the label alone
        }
    }

    /// <summary>
    /// An on/off switch with an optional label; the knob slides when <paramref name="on"/> changes. A
    /// <paramref name="style"/> gives the track and knob sizes and colours other than the theme's.
    /// </summary>
    private Element<TMsg> SwitchCore(
        bool on, TMsg toggle, ReadOnlySpan<char> label = default, SwitchStyle? style = null,
        [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        float width = style?.Width ?? 36;
        float height = style?.Height ?? 20;
        float knob = style?.Knob ?? 16;
        float inset = style?.Inset ?? 2;
        ColorF track = on ? Or(style?.On, Theme.Accent) : Or(style?.Off, Theme.Track);
        ColorF knobFill = on ? Or(style?.KnobOn, Theme.Knob) : Or(style?.KnobOff, Theme.Knob);
        ColorF hover = style is null ? Theme.Hover : style.HoverFill;
        // A track under 24 px still takes clicks over 24: the row round it makes up the difference.
        float padX = MathF.Max(style is null ? 4 : 0, (24 - width) / 2);
        float padY = MathF.Max(style is null ? 3 : 0, (24 - height) / 2);
        Element<TMsg> row = RowCore().Gap(8).AlignItems(Align.Center).Padding(padX, padY).Radius(6)
            .HoverFill(hover).OnClick(toggle).Role(Role.Switch, on);
        using (row.Begin())
        {
            float knobX = on ? width - inset - knob : inset;
            float knobY = (height - knob) / 2;
            using (BoxCore().Size(width, height).Radius(height / 2).Fill(track).Animate(Theme.Spring).Begin())
            {
                Knob(BoxCore().Absolute(knobX, knobY).Size(knob, knob).Radius(knob / 2).Fill(knobFill)
                    .Animate(Theme.Spring));
            }

            if (!label.IsEmpty)
            {
                Text(label);
            }
        }

        return row;
    }

    private static ColorF Or(ColorF? given, ColorF fallback) =>
        given is { } colour && colour != default ? colour : fallback;

    /// <summary>
    /// A horizontal slider over <paramref name="state"/> (app state: the same instance every render).
    /// Dragging, clicking the track, or the arrow, Page and Home/End keys while focused set
    /// <see cref="SliderState.Value"/> and deliver <paramref name="changed"/>, at most once per presented frame.
    /// Give it a width (or <c>Grow</c>).
    /// </summary>
    private Element<TMsg> SliderCore(
        SliderState state, TMsg changed, [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        float fraction = state.Fraction;
        Element<TMsg> row = RowCore().Height(SliderKnob + 4).MinWidth(SliderKnob * 4).AlignItems(Align.Center)
            .Radius(10).OnDrag(state.Drag, changed).OnStep(state.Steps, changed)
            .Value(state.Value, state.Min, state.Max, state.KeyStep);
        using (row.Begin())
        {
            BoxCore().Grow(fraction).Height(4).Radius(2).Fill(Theme.Accent);
            Droplet(Knob(BoxCore().Size(SliderKnob, SliderKnob).Radius(SliderKnob / 2).Fill(Theme.Knob)), state.Held);
            BoxCore().Grow(1 - fraction).Height(4).Radius(2).Fill(Theme.Track);
        }

        return row;
    }

    /// <summary>
    /// Thickness of a <see cref="Split"/>'s divider along the split, in logical px (a 1 px line in the middle).
    /// </summary>
    public const float DividerSize = 6;

    /// <summary>
    /// Two panes side by side (or, with <c>.Direction(Axis.Column)</c>, one above the other) and a divider between
    /// them that the user drags, or focuses and moves with the arrow keys (Shift: 1 px), Home and End. Describe the
    /// two panes inside it; the divider is added between them. The pane <see cref="SplitState.Sized"/> names (the
    /// first unless the state says the second) is <see cref="SplitState.Position"/> long, the other takes the rest;
    /// each stays between its minimum and maximum. Moving the divider sets the position and
    /// delivers <paramref name="changed"/>, at most once per presented frame. Fills its parent.
    /// </summary>
    /// <example><code>
    /// using (ui.Split(split, Msg.Resized).Begin())
    /// {
    ///     using (ui.Column().Begin()) Folders();
    ///     using (ui.Column().Begin()) Files();
    /// }
    /// </code></example>
    private Element<TMsg> SplitCore(
        SplitState state, TMsg changed, [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        ArgumentNullException.ThrowIfNull(state);
        Element<TMsg> element = RowCore().FillWidth().FillHeight().AlignItems(Align.Stretch);
        ref ElementDesc<TMsg> desc = ref Items[element.Index];
        desc.Part = ControlPart.Split;
        desc.Control = state;
        desc.Click = changed;
        desc.SplitPosition = state.Position;
        return element;
    }

    // Closing a Split: its divider goes in after the first pane.
    private void AddDivider(int split)
    {
        ref ElementDesc<TMsg> splitDesc = ref Items[split];
        int first = splitDesc.FirstChild;
        if (first < 0)
        {
            return;
        }

        bool row = splitDesc.Layout.Direction == Axis.Row;
        var state = (SplitState)splitDesc.Control!;
        state.Row = row;
        TMsg changed = splitDesc.Click;
        Element<TMsg> divider = BoxCore().Id("gpu-cs.split.divider").Direction(row ? Axis.Row : Axis.Column)
            .Justify(Justify.Center).AlignItems(Align.Stretch).HoverFill(Theme.Hover).PressedFill(Theme.Pressed)
            .OnDrag(state.DividerDrag, changed).OnStep(state.DividerSteps, changed, row ? Axis.Row : Axis.Column)
            .Cursor(row ? PointerCursor.ResizeHorizontal : PointerCursor.ResizeVertical).Role(Role.Separator);
        if (row)
        {
            divider.Width(DividerSize);
        }
        else
        {
            divider.Height(DividerSize);
        }

        int index = divider.Index;
        ref ElementDesc<TMsg> desc = ref Items[index];
        desc.Part = ControlPart.Divider; // laid out by the split
        desc.Control = state;
        using (divider.Begin())
        {
            Element<TMsg> line = BoxCore().Fill(Theme.Border).Role(Role.Decoration);
            if (row)
            {
                line.Width(1);
            }
            else
            {
                line.Height(1);
            }
        }

        // Move it from the end of the list to after the first pane (paths are by key, so order doesn't change
        // identity). Taken again: adding elements since may have grown the arena.
        splitDesc = ref Items[split];
        if (splitDesc.FirstChild == index)
        {
            return;
        }

        int before = splitDesc.FirstChild;
        while (Items[before].NextSibling != index)
        {
            before = Items[before].NextSibling;
        }

        Items[before].NextSibling = -1;
        splitDesc.LastChild = before;
        Items[index].NextSibling = Items[first].NextSibling;
        Items[first].NextSibling = index;
        if (splitDesc.LastChild == first)
        {
            splitDesc.LastChild = index;
        }
    }

    /// <summary>
    /// A popup anchored to the element it is described in (its parent): painted above everything,
    /// not clipped by scroll containers, opened beside the anchor on <paramref name="placement"/>'s
    /// side and flipped or shifted to stay in the window. Above/below popups are at least as wide as
    /// the anchor. Describe it only while it is open; add <c>OnDismiss</c> to have a press outside it,
    /// or Escape, close it.
    /// </summary>
    /// <example>
    /// <code>
    /// using (ui.Box().Padding(8).OnClick(Msg.Open).Begin())
    /// {
    ///     ui.Text(choices[selected]);
    ///     if (open)
    ///         using (ui.Popup().OnDismiss(Msg.Close).Begin())
    ///             for (int i = 0; i &lt; choices.Length; i++) ui.Text(choices[i]).Id(i).OnClick(new Msg(i));
    /// }
    /// </code>
    /// </example>
    private Element<TMsg> PopupCore(
        PopupPlacement placement = PopupPlacement.Below, [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0, [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        Element<TMsg> element = BoxCore();
        ref ElementDesc<TMsg> desc = ref Items[element.Index];
        desc.Overlay = true;
        desc.Placement = placement;
        desc.MatchAnchorWidth = placement is PopupPlacement.Below or PopupPlacement.Above or PopupPlacement.BelowEnd
            or PopupPlacement.AboveEnd;
        desc.Layout.Absolute = true;
        desc.Layout.Clip = true;
        desc.Layout.Padding = Edges.All(4);
        desc.Paint.Fill = Theme.RaisedSurface;
        desc.Paint.BorderWidth = 1;
        desc.Paint.BorderColor = Theme.Border;
        desc.Paint.Radius = 8;
        return element;
    }

    /// <summary>
    /// A tooltip bubble below the element with visual id <paramref name="anchorVisualId"/>, centred under the
    /// pointer where it rested, <paramref name="pointer"/>, but starting no further left than the element; on a tall
    /// element, just below the pointer. <c>UiApp</c> adds it at the root after <c>Render</c> when a <c>Tooltip</c>
    /// is due.
    /// </summary>
    internal void TooltipBubble(string text, int anchorVisualId, Vector2 pointer)
    {
        Element<TMsg> element = PopupCore(PopupPlacement.Below).Id(TooltipKey).MaxWidth(320).Padding(8, 5).Radius(6)
            .Fill(Theme.Tooltip).Border(0, default);
        ref ElementDesc<TMsg> desc = ref Items[element.Index];
        desc.AnchorVisual = anchorVisualId;
        desc.MatchAnchorWidth = false;
        desc.HasPointer = true;
        desc.Pointer = pointer;
        desc.Role = Role.Tooltip;
        using (element.Begin())
        {
            Text(text).FontSize(Theme.FontSize - 1).TextColor(Theme.TooltipText).Wrap();
        }
    }

    internal const string TooltipKey = "gpu-cs.tooltip";

    /// <summary>
    /// A popup opened at <see cref="ContextPoint"/>, where the context menu was asked for: describe it while the
    /// menu is open, with <c>OnDismiss</c>, in the element whose <c>OnContextMenu</c> opened it (or anywhere).
    /// It opens below and to the right of the point and flips to stay in the window.
    /// </summary>
    /// <example>
    /// <code>
    /// using (ui.Row().Id(id).OnClick(new Msg(Act.Open, id)).OnContextMenu(new Msg(Act.Menu, id)).Begin())
    /// {
    ///     ui.Text(subject);
    ///     if (menuFor == id)
    ///         using (ui.ContextMenu().OnDismiss(new Msg(Act.CloseMenu)).Begin())
    ///         {
    ///             ui.Text("Archive").OnClick(new Msg(Act.Archive, id)).Shortcut(Keys.E);
    ///             ui.Text("Delete").OnClick(new Msg(Act.Delete, id)).Shortcut(Keys.Delete);
    ///         }
    /// }
    /// </code>
    /// </example>
    private Element<TMsg> ContextMenuCore(
        [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        Element<TMsg> menu = PopupCore().At(ContextPoint.X, ContextPoint.Y).MinWidth(160);
        ref ElementDesc<TMsg> desc = ref Items[menu.Index];
        desc.MenuPart = MenuPart.Menu; // its items, headings and icons line up as a menu's do
        desc.Role = Role.Menu;
        return menu;
    }

    /// <summary>
    /// A keyboard shortcut with no element: <paramref name="message"/> is sent when the chord is pressed anywhere in
    /// the window, after element shortcuts. Bound for as long as it is described, like an element.
    /// </summary>
    public void Shortcut(int key, KeyModifiers modifiers, TMsg message)
    {
        if (ShortcutCount == Shortcuts.Length)
        {
            Array.Resize(ref Shortcuts, ShortcutCount * 2);
        }

        Shortcuts[ShortcutCount++] = new WindowShortcut<TMsg>
        {
            Chord = new KeyChord(key, modifiers),
            Message = message,
        };
    }

    /// <summary>
    /// The message of the first window shortcut (<see cref="Shortcut"/>) bound to this chord in the last pass (hosts).
    /// </summary>
    public bool TryShortcut(int key, KeyModifiers modifiers, out TMsg message)
    {
        for (int i = 0; i < ShortcutCount; i++)
        {
            if (!Shortcuts[i].Chord.Matches(key, modifiers))
            {
                continue;
            }

            message = Shortcuts[i].Message;
            return true;
        }

        message = default;
        return false;
    }

    /// <summary>
    /// Formats an interpolated string into this render's text, as
    /// <see cref="Text(ref UiTextHandler{TMsg}, string, int, string)"/>
    /// does, for a call that takes <see cref="ReadOnlySpan{T}"/> of char:
    /// <c>ui.MenuItem(add, ui.Format($"Add “{word}”"))</c>
    /// allocates nothing where <c>$"..."</c> alone makes a string every render. The span holds until the next render.
    /// </summary>
    public ReadOnlySpan<char> Format([InterpolatedStringHandlerArgument("")] ref UiTextHandler<TMsg> text)
        => Chars.AsSpan(text.Start, CharCount - text.Start);

    /// <summary>
    /// Formats an interpolated string straight into the arena: <c>ui.Text($"{count} items")</c> allocates nothing.
    /// </summary>
    private Element<TMsg> TextCore(
        [InterpolatedStringHandlerArgument("")] ref UiTextHandler<TMsg> text, [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0, [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        return NewText(text.Start);
    }

    /// <summary>
    /// <see cref="Text(ref UiTextHandler{TMsg}, string, int, string)"/> with numbers and dates formatted for a culture
    /// of the app's own: <c>ui.Text(culture, $"{date:dddd d MMMM}")</c>, where <c>{date.ToString(format, culture)}</c>
    /// in a hole makes a string every render.
    /// </summary>
    private Element<TMsg> TextCore(
        IFormatProvider? provider, [InterpolatedStringHandlerArgument("", "provider")] ref UiTextHandler<TMsg> text,
        [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        return NewText(text.Start);
    }

    /// <summary><see cref="Format(ref UiTextHandler{TMsg})"/> for a culture of the app's own.</summary>
    public ReadOnlySpan<char> Format(
        IFormatProvider? provider, [InterpolatedStringHandlerArgument("", "provider")] ref UiTextHandler<TMsg> text)
        => Chars.AsSpan(text.Start, CharCount - text.Start);

    /// <summary>
    /// A paragraph of styled runs: open it with <c>Begin()</c> and describe its text as <see cref="Span(string)"/>s.
    /// The spans are shaped, ordered and broken into lines as one text, with their baselines lined up; each is its own
    /// element, so its colour animates and, with <c>OnClick</c>, it is an inline link. Spans start with the paragraph's
    /// font, size and colour.
    /// </summary>
    /// <example>
    /// <code>
    /// using (ui.Paragraph().Wrap().Begin())
    /// {
    ///     ui.Span("Read the ");
    ///     ui.Span("release notes").Underline().TextColor(link).OnClick(Msg.OpenNotes);
    ///     ui.Span(" before you ");
    ///     ui.Span("upgrade").Bold();
    /// }
    /// </code>
    /// </example>
    private Element<TMsg> ParagraphCore(
        [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        Element<TMsg> element = NewText(CharCount);
        Items[element.Index].IsParagraph = true;
        return element;
    }

    /// <summary>
    /// A paragraph of a <see cref="StyledText"/>, its runs drawn with <paramref name="looks"/>: highlighted code, a
    /// log. It isn't opened; its spans are the text's. Given the same text and looks as the last render, it keeps the
    /// spans it has, so a render costs nothing for them however many there are; a new text, a look changed or the
    /// theme changing takes them again.
    /// </summary>
    /// <param name="text">The text and its runs, made when the text or its highlighting changes.</param>
    /// <param name="looks">How each run looks, by its <see cref="StyledRun.Look"/>, read from the theme.</param>
    private Element<TMsg> ParagraphCore(
        StyledText text, ReadOnlySpan<SpanLook> looks, [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0, [CallerMemberName] string callerMember = "")
    {
        ArgumentNullException.ThrowIfNull(text);
        Source(callerFile, callerLine, callerMember);
        Element<TMsg> element = NewText(CharCount);
        Items[element.Index].IsParagraph = true;
        return element;
    }

    // A styled paragraph's spans start from its settings, including those chained after the call
    // (.Font(FontId.Monospace)), so they're made once the chain is done: when the next element comes, a container
    // closes or the render ends (FlushStyledSpans). Their characters go in now, as the call's own: by the time the
    // spans are made, the next element may have started writing its text. None are made where the paragraph keeps
    // the ones it has.
    private Element<TMsg> StyledSpans(Element<TMsg> paragraph, StyledText text, ReadOnlySpan<SpanLook> looks)
    {
        FlushStyledSpans();
        long version = StyledVersion(text, looks);
        bool kept = ReferenceEquals(Theme, KeptSpansTheme) && KeptSpanVersions.Contains(version);
        Items[paragraph.Index].SpansVersion = version;
        Items[paragraph.Index].SpansKept = kept;
        if (kept)
        {
            return paragraph;
        }

        if (_pendingLooks.Length < looks.Length)
        {
            _pendingLooks = new SpanLook[Math.Max(looks.Length, _pendingLooks.Length * 2)];
        }

        looks.CopyTo(_pendingLooks);
        _pendingLookCount = looks.Length;
        _pendingText = text;
        _pendingTextStart = CharCount;
        AppendChars(text.Text);
        _pendingParagraph = paragraph.Index;
        return paragraph;
    }

    private int _pendingParagraph = -1;
    private int _pendingTextStart;
    private StyledText? _pendingText;
    private SpanLook[] _pendingLooks = new SpanLook[8];
    private int _pendingLookCount;

    // Makes the spans of the styled paragraph described last, now its settings are all chained.
    internal void FlushStyledSpans()
    {
        if (_pendingParagraph < 0)
        {
            return;
        }

        int paragraph = _pendingParagraph;
        StyledText text = _pendingText!;
        ReadOnlySpan<SpanLook> looks = _pendingLooks.AsSpan(0, _pendingLookCount);
        int textStart = _pendingTextStart;
        _pendingParagraph = -1;
        _pendingText = null;
        // The line set for the element coming next is its own: the spans take none.
        string? sourceFile = _sourceFile;
        _sourceFile = null;
        Push(paragraph);
        int length = text.Text.Length;
        int at = 0;
        int key = 0;
        foreach (StyledRun run in text.Runs)
        {
            if (run.Start > at)
            {
                SpanOver(textStart + at, run.Start - at, key++);
            }

            Element<TMsg> span = SpanOver(textStart + run.Start, run.Length, key++);
            if ((uint)run.Look < (uint)looks.Length)
            {
                Restyle(span, looks[run.Look]);
            }

            at = run.Start + run.Length;
        }

        if (at < length)
        {
            SpanOver(textStart + at, length - at, key);
        }

        Pop();
        _sourceFile = sourceFile;
    }

    // A span of characters already in the arena.
    private Element<TMsg> SpanOver(int start, int length, int key)
    {
        Element<TMsg> span = NewSpan(start).Id(key);
        Items[span.Index].TextLength = length;
        return span;
    }

    private static void Restyle(Element<TMsg> span, SpanLook look)
    {
        if (look.TextColor is { } color)
        {
            span.TextColor(color);
        }

        if (look.Bold)
        {
            span.Bold();
        }

        if (look.Italic)
        {
            span.Italic();
        }

        if (look.Underline)
        {
            span.Underline();
        }

        if (look.Strikethrough)
        {
            span.Strikethrough();
        }
    }

    // The text and its looks as one number, never 0: the same text with the same looks is the same spans.
    private static long StyledVersion(StyledText text, ReadOnlySpan<SpanLook> looks)
    {
        const ulong Prime = 1099511628211;
        ulong hash = (14695981039346656037 ^ (ulong)text.Id) * Prime;
        foreach (SpanLook look in looks)
        {
            ColorF color = look.TextColor ?? default;
            uint flags = (look.TextColor.HasValue ? 1u : 0)
                | (look.Bold ? 2u : 0)
                | (look.Italic ? 4u : 0)
                | (look.Underline ? 8u : 0)
                | (look.Strikethrough ? 16u : 0);
            hash = (hash ^ BitConverter.SingleToUInt32Bits(color.R)) * Prime;
            hash = (hash ^ BitConverter.SingleToUInt32Bits(color.G)) * Prime;
            hash = (hash ^ BitConverter.SingleToUInt32Bits(color.B)) * Prime;
            hash = (hash ^ BitConverter.SingleToUInt32Bits(color.A)) * Prime;
            hash = (hash ^ flags) * Prime;
        }

        return hash == 0 ? 1 : (long)hash;
    }

    /// <summary>A styled run of the enclosing <see cref="Paragraph"/>.</summary>
    private Element<TMsg> SpanCore(
        string text, [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        return Span(text.AsSpan());
    }

    private Element<TMsg> SpanCore(
        ReadOnlySpan<char> text, [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        int start = CharCount;
        AppendChars(text);
        return NewSpan(start);
    }

    /// <summary>Formats an interpolated string straight into the paragraph's text.</summary>
    private Element<TMsg> SpanCore(
        [InterpolatedStringHandlerArgument("")] ref UiTextHandler<TMsg> text, [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0, [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        return NewSpan(text.Start);
    }

    private Element<TMsg> NewSpan(int start)
    {
        int parent = _stack[_depth - 1];
        if (!Items[parent].IsParagraph)
        {
            throw new InvalidOperationException("Span() is only allowed directly inside a Paragraph().");
        }

        var element = new Element<TMsg>(this, AddChild());
        ref ElementDesc<TMsg> desc = ref Items[element.Index];
        ref ElementDesc<TMsg> parentDesc = ref Items[parent];
        desc.HasText = true;
        desc.IsSpan = true;
        desc.TextStart = start;
        desc.TextLength = CharCount - start;
        desc.Text = parentDesc.Text;
        desc.Decoration = parentDesc.Decoration;
        desc.Paint.TextColor = parentDesc.Paint.TextColor;
        return element;
    }

    private Element<TMsg> NewText(int start)
    {
        var element = new Element<TMsg>(this, AddChild());
        ref ElementDesc<TMsg> desc = ref Items[element.Index];
        desc.HasText = true;
        desc.TextStart = start;
        desc.TextLength = CharCount - start;
        desc.Text.Size = Theme.FontSize * TextScale;
        desc.Text.Direction = Theme.TextDirection;
        desc.Paint.TextColor = Theme.Text;
        return element;
    }

    internal Span<char> FreeChars => Chars.AsSpan(CharCount);

    internal void EnsureChars(int extra)
    {
        if (CharCount + extra <= Chars.Length)
        {
            return;
        }

        int size = Chars.Length * 2;
        while (size < CharCount + extra)
        {
            size *= 2;
        }

        Array.Resize(ref Chars, size);
    }

    internal void GrowChars() => EnsureChars(Chars.Length);

    internal void AppendChars(ReadOnlySpan<char> text)
    {
        EnsureChars(text.Length);
        text.CopyTo(Chars.AsSpan(CharCount));
        CharCount += text.Length;
    }

    private int AddChild()
    {
        FlushStyledSpans();
        int parent = _stack[_depth - 1];
        int index = Add();
        ref ElementDesc<TMsg> parentDesc = ref Items[parent];
        if (parentDesc.LastChild < 0)
        {
            parentDesc.FirstChild = index;
        }
        else
        {
            Items[parentDesc.LastChild].NextSibling = index;
        }

        parentDesc.LastChild = index;
        ref ElementDesc<TMsg> desc = ref Items[index];
        desc.Position = parentDesc.ChildCount++;
        desc.SourceFile = _sourceFile;
        desc.SourceLine = _sourceLine;
        desc.SourceMember = _sourceMember;
        _sourceFile = null;
        return index;
    }

    // The line the next element was described at, set by the public builder the app called. A builder the framework
    // calls inside another (Row in Button) leaves it, so the outer one's line stays and a control's parts get none.
    private string? _sourceFile;
    private int _sourceLine;
    private string? _sourceMember;

    private void Source(string file, int line, string member)
    {
        if (file.Length == 0 || file.StartsWith(FrameworkSource, StringComparison.Ordinal))
        {
            return;
        }

        _sourceFile = file;
        _sourceLine = line;
        _sourceMember = member;
    }

    /// <summary>
    /// Where the framework's own sources are (its <c>src</c> folder, as the compiler saw it): elements described from
    /// files under it take no line of their own. <see cref="SourceRoot"/> is the folder above it.
    /// </summary>
    internal static readonly string FrameworkSource = FrameworkFolder();

    /// <summary>
    /// The folder above the framework's <c>src</c>, which source lines are shown relative to when they're under it.
    /// </summary>
    internal static string SourceRoot
    {
        get
        {
            if (FrameworkSource.Length == 0)
            {
                return "";
            }

            // FrameworkSource ends in a separator: the one before it ends the folder above.
            int parentEnd = FrameworkSource.LastIndexOfAny(['/', '\\'], FrameworkSource.Length - 2) + 1;
            return FrameworkSource[..parentEnd];
        }
    }

    private static string FrameworkFolder([CallerFilePath] string file = "")
    {
        // .../src/GpuCs/UI/Ui.cs: three folders up, with the separator the compiler used.
        int end = file.Length;
        for (int i = 0; i < 3 && end > 0; i++)
        {
            end = file.LastIndexOfAny(['/', '\\'], end - 1);
        }

        return end <= 0 ? "" : file[..(end + 1)];
    }

    private int Add()
    {
        if (Count == Items.Length)
        {
            Array.Resize(ref Items, Items.Length * 2);
        }

        int index = Count++;
        ref ElementDesc<TMsg> desc = ref Items[index];
        desc = default;
        desc.FirstChild = desc.LastChild = desc.NextSibling = -1;
        desc.Paint.Opacity = 1;
        desc.Paint.Transform = Transform2D.Identity;
        return index;
    }

    internal VirtualWindow Push(int index)
    {
        FlushStyledSpans();
        ref ElementDesc<TMsg> desc = ref Items[index];
        // A container opens as it's made (Open); Begin() on it after its settings were chained takes the key and the
        // virtual rows set since, as long as nothing was added to it yet.
        bool open = _depth > 1 && _stack[_depth - 1] == index;
        if (open && desc.ChildCount > 0)
        {
            return desc.Virtual ? AppRows(ref desc, new VirtualWindow(desc.VirtualFirst, desc.VirtualEnd)) : default;
        }

        if (!open)
        {
            if (_depth == _stack.Length)
            {
                Array.Resize(ref _stack, _stack.Length * 2);
            }

            _stack[_depth++] = index;
        }

        if (!desc.Virtual)
        {
            return default;
        }

        float stride = desc.RowHeight + desc.Layout.Gap;
        if (desc.Control is ListRows { Fresh: true } fresh && desc.Layout.StickToEnd)
        {
            // Not laid out yet and starting at its end: the rows a window's height or two above the end.
            int from = fresh.RowAt(
                Math.Max(
                    0, fresh.TopOf(fresh.Count) + (fresh.Count * desc.Layout.Gap) - (2 * Height)), desc.Layout.Gap);
            desc.VirtualFirst = Math.Min(from, fresh.Count);
            desc.VirtualEnd = fresh.Count;
            return new VirtualWindow(desc.VirtualFirst, desc.VirtualEnd);
        }

        VirtualWindow? found = null;
        if (Windows != null)
        {
            desc.Path = OpenPath();
            found = desc.Control != null
                ? Windows.WindowFor(desc.Control, desc.VirtualCount, stride, Height)
                : Windows.WindowFor(desc.Path, desc.VirtualCount, stride, Height);
        }

        VirtualWindow window = found
            ?? new VirtualWindow(0, Math.Min(desc.VirtualCount, (int)MathF.Ceiling(Height / stride) * 2));
        desc.VirtualFirst = window.First;
        desc.VirtualEnd = window.End;
        return AppRows(ref desc, window);
    }

    // The rows the app describes: a loading table's last row is its own (LoadingRow), added as the body closes.
    private static VirtualWindow AppRows(ref ElementDesc<TMsg> desc, VirtualWindow window)
    {
        if (desc.Part != ControlPart.TableBody || desc.Control is not TableState { Loading: true } loading)
        {
            return window;
        }

        int end = Math.Min(window.End, loading.Count);
        return new VirtualWindow(Math.Min(window.First, end), end, window.ScrollOffset, window.ViewportSize);
    }

    // The rows on screen of a virtual list that is the open element: worked out as Begin() does, with the key and the
    // rows chained since it opened.
    internal VirtualWindow RowsOnScreen(int index)
    {
        if (_depth <= 1 || _stack[_depth - 1] != index || Items[index].ChildCount > 0)
        {
            throw new InvalidOperationException(
                "RowsOnScreen is for a list open as it's made (a Row, Column or Table in a using): ask for it "
                + "inside its using, before anything else goes in it.");
        }

        return Push(index);
    }

    // The path the tree will know the open element by, worked out now from the open elements down from the root, as
    // the tree works it out: an id chained on one after it opened counts, and one with none goes by its line.
    internal long OpenPath()
    {
        long path = ElementPath.Root;
        for (int level = 1; level < _depth; level++)
        {
            path = ElementPath.Mix(path, IdentityOf(_stack[level], _stack[level - 1]));
        }

        return path;
    }

    // An element's key among its siblings as the tree takes it (ElementTree.CallSiteKeys).
    private long IdentityOf(int index, int parent)
    {
        ref ElementDesc<TMsg> desc = ref Items[index];
        if (desc.HasKey)
        {
            return desc.Key;
        }

        if (desc.SourceFile is not { } file)
        {
            return desc.Position;
        }

        long site = ElementPath.Site(file, desc.SourceLine);
        int earlier = 0;
        for (int sibling = Items[parent].FirstChild; sibling != index; sibling = Items[sibling].NextSibling)
        {
            ref ElementDesc<TMsg> before = ref Items[sibling];
            if (!before.HasKey && before.SourceFile is { } beforeFile
                && ElementPath.Site(beforeFile, before.SourceLine) == site)
            {
                earlier++;
            }
        }

        return ElementPath.FromSite(site, earlier);
    }

    // A container: open as it's made, so what follows goes in it until its using ends.
    private Element<TMsg> Open(Element<TMsg> element)
    {
        Push(element.Index);
        return element;
    }

    // The end of a using round an element: closes it, which must be the one open.
    internal void Close(int index)
    {
        if (_depth > 1 && _stack[_depth - 1] != index && !IsOpen(index))
        {
            // A using round an element that never opened (a Box): its children went in its parent. Name it, not the
            // parent left open after it.
            ref ElementDesc<TMsg> shut = ref Items[index];
            string where = shut.SourceFile == null ? "" : $" at {Path.GetFileName(shut.SourceFile)}:{shut.SourceLine}";
            throw new InvalidOperationException(
                $"The element{where} is in a using but doesn't open, so what's in the using went in its parent: " +
                "make it a Row or Column, which open as they're made, or take the using away.");
        }

        if (_depth > 1 && _stack[_depth - 1] != index)
        {
            ref ElementDesc<TMsg> open = ref Items[_stack[_depth - 1]];
            string where = open.SourceFile == null ? "" : $" at {Path.GetFileName(open.SourceFile)}:{open.SourceLine}";
            throw new InvalidOperationException(
                $"An element{where} is still open: a Row, Column or other container holds what follows it until " +
                "its using ends. Put it in a using, or make an empty one a Box.");
        }

        Pop();
    }

    private bool IsOpen(int index)
    {
        for (int i = 1; i < _depth; i++)
        {
            if (_stack[i] == index)
            {
                return true;
            }
        }

        return false;
    }

    internal void Pop()
    {
        FlushStyledSpans();
        if (_depth <= 1)
        {
            throw new InvalidOperationException("Scope disposed more times than opened.");
        }

        ControlPart part = Items[_stack[_depth - 1]].Part;
        if (part == ControlPart.Split)
        {
            AddDivider(_stack[_depth - 1]); // while it is still open
        }
        else if (part == ControlPart.Banner)
        {
            CloseLast(_stack[_depth - 1]); // the app's actions go before its close button
        }
        else if (part == ControlPart.TableRow)
        {
            SizeCells(_stack[_depth - 1]);
        }
        else if (part == ControlPart.Field)
        {
            CloseField(_stack[_depth - 1]);
        }
        else if (part == ControlPart.TableBody)
        {
            ref ElementDesc<TMsg> body = ref Items[_stack[_depth - 1]];
            if (body.Control is TableState { Loading: true } loading && body.Virtual && body.VirtualEnd > loading.Count)
            {
                LoadingRow(loading); // after the app's rows, in the row the body keeps for it
            }
        }
        else if (Items[_stack[_depth - 1]].MenuPart == MenuPart.Menu)
        {
            AlignMenu(_stack[_depth - 1]);
        }

        _depth--;
        if (part == ControlPart.ExpanderBody && _depth > 2)
        {
            _depth -= 2; // the clip and the expander, opened by Expander()
        }

        if (part == ControlPart.TableBody && _depth > 1)
        {
            // The table around it, which takes the name the app gave the body (what Table() returned).
            ref ElementDesc<TMsg> body = ref Items[_stack[_depth]];
            ref ElementDesc<TMsg> table = ref Items[_stack[_depth - 1]];
            if ((body.Label != null || body.LabelLength > 0) && table.Label == null && table.LabelLength == 0)
            {
                table.Label = body.Label;
                (table.LabelStart, table.LabelLength) = (body.LabelStart, body.LabelLength);
                table.LabelIsFallback = body.LabelIsFallback;
                body.Label = null;
                body.LabelLength = 0;
            }

            if (table.Control is TableState { BoxShown: true } boxed)
            {
                // The selection box, over the rows it spans, where the pointer is drawing it.
                RectF box = boxed.Box;
                BoxCore().Id("gpu-cs.table.box").Role(Role.Decoration).HitTest(false)
                    .Absolute(box.X, box.Y).Size(box.Width, box.Height)
                    .Radius(2).Fill(Theme.Accent.WithAlpha(0.15f)).Border(1, Theme.Accent).Snap();
            }

            if (table.Control is TableState { TypedShown: true } typing)
            {
                // What was typed for type-ahead, at the table's corner until a second after the last letter.
                TextCore(typing.Typed).Id("gpu-cs.table.typed").Role(Role.Status)
                    .Pin(Align.End, Align.End, -16, -12).Padding(10, 5).Radius(6)
                    .Fill(Theme.RaisedSurface).Border(1, Theme.Border).Shadow(Theme.CardShadow);
            }

            _depth--; // the table, opened by Table()
        }

        ref ElementDesc<TMsg> desc = ref Items[_stack[_depth]];
        if (desc.IsParagraph)
        {
            // Its text is the spans' text, which they appended one after another: up to the last span's end, not the
            // arena's, which may hold the next element's text already (a styled paragraph's spans are made late).
            int end = desc.TextStart;
            for (int span = desc.FirstChild; span >= 0; span = Items[span].NextSibling)
            {
                if (!Items[span].IsSpan)
                {
                    throw new InvalidOperationException("A Paragraph() holds only Span()s.");
                }

                end = Items[span].TextStart + Items[span].TextLength;
            }

            desc.TextLength = end - desc.TextStart;
        }
    }
}

/// <summary>Disposing closes the element opened by <see cref="Element{TMsg}.Begin"/>.</summary>
public readonly struct ChildScope<TMsg> : IDisposable where TMsg : struct
{
    private readonly Ui<TMsg> _ui;
    private readonly int _index;

    internal ChildScope(Ui<TMsg> ui, int index, VirtualWindow window)
    {
        _ui = ui;
        _index = index;
        First = window.First;
        End = window.End;
    }

    /// <summary>For a <see cref="Element{TMsg}.Virtualize"/> list: the first row index to describe.</summary>
    public int First { get; }

    /// <summary>For a virtualised list: one past the last row index to describe.</summary>
    public int End { get; }

    public void Dispose() => _ui.Close(_index);
}

/// <summary>
/// An element being described this render. A container (<c>ui.Row(...)</c>, <c>ui.Card(...)</c>) is open as it's
/// made: what follows goes in it until the <c>using</c> round it ends, <c>using (ui.Row(gap: 8)) { ... }</c>.
/// </summary>
public readonly partial struct Element<TMsg> : IDisposable where TMsg : struct
{
    private readonly Ui<TMsg> _ui;

    internal Element(Ui<TMsg> ui, int index)
    {
        _ui = ui;
        Index = index;
    }

    private ref ElementDesc<TMsg> Desc => ref _ui.Items[Index];
    internal int Index { get; }

    /// <summary>Opens this element so subsequent elements become its children, until the scope is disposed.</summary>
    public ChildScope<TMsg> Begin() => new(_ui, Index, _ui.Push(Index));

    /// <summary>Closes this container, opened as it was made: the end of the <c>using</c> round it.</summary>
    public void Dispose() => _ui.Close(Index);

    /// <summary>
    /// Whether this container, open as it was made, is narrower than <paramref name="width"/> logical px, for a part
    /// of a page that lays out by the room it's given rather than the window's (a container query):
    /// <code>
    /// using (Element&lt;Msg&gt; detail = ui.Card(id: "detail", grow: true))
    /// {
    ///     bool stacked = detail.Below(480);
    ///     using (stacked ? ui.Column(gap: 12) : ui.Row(gap: 12)) { ... }
    /// }
    /// </code>
    /// The answer is from the width it was last laid out at (before its first layout, the window's); where the layout
    /// that follows crosses the width, the window is described again before it's shown. Ask inside its <c>using</c>,
    /// once its key is set, up to four widths an element. The headless script's <c>sweep</c> finds the window widths
    /// where an answer changes and checks the page each side of them.
    /// </summary>
    public bool Below(float width) => _ui.ElementBelow(Index, width);

    /// <summary>
    /// <paramref name="narrow"/> when this container is narrower than <paramref name="at"/> (<see cref="Below"/>),
    /// else <paramref name="wide"/>.
    /// </summary>
    public T ByWidth<T>(float at, T narrow, T wide) => Below(at) ? narrow : wide;

    /// <summary>
    /// Three sizes of this container: <paramref name="narrow"/> under <paramref name="at"/>,
    /// <paramref name="medium"/> under <paramref name="at2"/>, else <paramref name="wide"/>.
    /// </summary>
    public T ByWidth<T>(float at, T narrow, float at2, T medium, T wide)
    {
        if (Below(at))
        {
            return narrow;
        }

        return Below(at2) ? medium : wide;
    }

    /// <summary>
    /// For a <see cref="Virtualize(int, float)"/> list open as it was made: the rows on screen, to describe from
    /// <c>First</c> to <c>End - 1</c>. Ask inside its <c>using</c>, once its settings are chained:
    /// <code>
    /// using (Element&lt;Msg&gt; list = ui.Column(label: "People", fillWidth: true).Virtualize(count, 32))
    /// {
    ///     VirtualWindow rows = list.RowsOnScreen;
    ///     for (int i = rows.First; i &lt; rows.End; i++)
    ///         PersonRow(ui, i);
    /// }
    /// </code>
    /// </summary>
    public VirtualWindow RowsOnScreen => _ui.RowsOnScreen(Index);

    // Identity -------------------------------------------------------------------------------

    /// <summary>
    /// Which one this element is among its siblings, kept from render to render: a list row's item, or a name to
    /// find it by (<c>Focus</c>, <c>LabelledBy</c>). Ids are per parent, so <c>Id(1)</c> in each row doesn't clash.
    /// Without one, an element is known by the line that made it, and among elements from that line (a loop) by
    /// which one it is, so one shown or hidden above it doesn't move it. On a control that hands back its body to fill
    /// (<c>Expander</c>, <c>Table</c>), it names the whole control.
    /// </summary>
    public Element<TMsg> Id(int id) => SetId(ElementIds.Of(id));

    /// <inheritdoc cref="Id(int)"/>
    public Element<TMsg> Id(string id) => SetId(ElementIds.Of(id));

    /// <summary>An id from a 62-bit number, a database row's: never the same as an int or a string id.</summary>
    public Element<TMsg> Id(long id) => SetId(ElementIds.Of(id));

    internal Element<TMsg> SetId(long key)
    {
        int to = Desc.KeyTo;
        ref ElementDesc<TMsg> desc = ref to != 0 ? ref _ui.Items[to - 1] : ref Desc;
        desc.Key = key;
        desc.HasKey = true;
        return this;
    }

    // Layout ---------------------------------------------------------------------------------

    /// <summary>
    /// The element's width. A fixed width below a control's own minimum (a select's or a field's) lowers it, so the
    /// width asked for is the one drawn; a minWidth given with it still holds.
    /// </summary>
    public Element<TMsg> Width(Length width)
    {
        Desc.Layout.Width = width;
        if (width.Kind == SizeKind.Fixed && Desc.Layout.MinWidth > width.Value)
        {
            Desc.Layout.MinWidth = width.Value;
        }

        return this;
    }

    /// <summary>
    /// The element's height. A fixed height below a control's own minimum (a select's 30 px) lowers it, so the
    /// height asked for is the one drawn; a minHeight given with it still holds.
    /// </summary>
    public Element<TMsg> Height(Length height)
    {
        Desc.Layout.Height = height;
        if (height.Kind == SizeKind.Fixed && Desc.Layout.MinHeight > height.Value)
        {
            Desc.Layout.MinHeight = height.Value;
        }

        return this;
    }

    public Element<TMsg> Size(Length width, Length height)
    {
        Desc.Layout.Width = width;
        Desc.Layout.Height = height;
        return this;
    }

    /// <summary>The same width and height, a square.</summary>
    public Element<TMsg> Size(Length side) => Size(side, side);

    /// <summary>
    /// The element's least width. Below the width its content gives it, it also lets the element shrink to it in a
    /// row short of room, as CSS's min-width: 0 does a flex item, without shrink: true.
    /// </summary>
    public Element<TMsg> MinWidth(float width)
    {
        Desc.Layout.MinWidth = width;
        Desc.Layout.MinWidthGiven = true;
        return this;
    }

    /// <summary>The element's least height, which it may shrink to in a column short of room, as MinWidth.</summary>
    public Element<TMsg> MinHeight(float height)
    {
        Desc.Layout.MinHeight = height;
        Desc.Layout.MinHeightGiven = true;
        return this;
    }

    public Element<TMsg> MaxWidth(float width)
    {
        Desc.Layout.MaxWidth = width;
        return this;
    }

    public Element<TMsg> MaxHeight(float height)
    {
        Desc.Layout.MaxHeight = height;
        return this;
    }

    /// <summary>The most of its parent's content width this takes, 0.55 for CSS's max-width: 55%.</summary>
    public Element<TMsg> MaxWidthOfParent(float share)
    {
        Desc.Layout.MaxWidthOfParent = share;
        return this;
    }

    /// <summary>The most of its parent's content height this takes, 0.55 for CSS's max-height: 55%.</summary>
    public Element<TMsg> MaxHeightOfParent(float share)
    {
        Desc.Layout.MaxHeightOfParent = share;
        return this;
    }

    public Element<TMsg> FillWidth()
    {
        Desc.Layout.Width = Length.Fill();
        return this;
    }

    public Element<TMsg> FillHeight()
    {
        Desc.Layout.Height = Length.Fill();
        return this;
    }

    public Element<TMsg> Grow(float weight = 1)
    {
        Desc.Layout.Grow = weight;
        return this;
    }

    /// <summary>
    /// Takes a share of its row's (or column's) room by <paramref name="weight"/> alone, whatever its content: three
    /// cards with <c>Share()</c> are a third each, and <c>Share(2)</c> beside <c>Share()</c> two thirds.
    /// <see cref="Grow"/>
    /// and <see cref="FillWidth"/> start from the content's size and share only what is left, so a card with more text
    /// gets more. This is CSS's <c>flex: 1</c>, and what <c>Width(1).Grow()</c> was written for. In a column no taller
    /// than its children need, as columns stacked when narrow by <c>Direction(Axis.Column)</c>, each keeps its own
    /// height, there being no room to share.
    /// </summary>
    public Element<TMsg> Share(float weight = 1)
    {
        Desc.Layout.Grow = weight;
        Desc.Layout.GrowFromZero = true;
        return this;
    }

    /// <summary>
    /// Lets this element give way when its row (or column) is short of room, in proportion to its size and down to its
    /// <see cref="MinWidth"/> (or <see cref="MinHeight"/>), as CSS's flex-shrink. Its <see cref="Width(float)"/> is
    /// then where it starts: <c>.Width(200).Shrink().MinWidth(120)</c> is 200 where it fits and narrower where it
    /// doesn't.
    /// </summary>
    public Element<TMsg> Shrink(bool shrink = true)
    {
        // False is said, not left out: what shrinks by default (an ellipsised or wrapping text, a growing child)
        // keeps its size.
        Desc.Layout.Shrink = shrink;
        Desc.Layout.KeepsSize = !shrink;
        return this;
    }

    public Element<TMsg> Padding(float all)
    {
        Desc.Layout.Padding = Edges.All(all);
        return this;
    }

    public Element<TMsg> Padding(float horizontal, float vertical)
    {
        Desc.Layout.Padding = Edges.Symmetric(horizontal, vertical);
        return this;
    }

    public Element<TMsg> Padding(Edges padding)
    {
        Desc.Layout.Padding = padding;
        return this;
    }

    /// <summary>
    /// Room kept round the element in its row or column, on top of the parent's gap: a gap above one child of a column
    /// without a spacer. See <see cref="LayoutStyle.Margin"/>.
    /// </summary>
    public Element<TMsg> Margin(Edges margin)
    {
        Desc.Layout.Margin = margin;
        return this;
    }

    /// <summary>Padding on each side, left first as <see cref="Edges"/> takes them (not CSS's top first).</summary>
    public Element<TMsg> Padding(float left, float top, float right, float bottom)
    {
        Desc.Layout.Padding = new Edges(left, top, right, bottom);
        return this;
    }

    public Element<TMsg> Gap(float gap)
    {
        Desc.Layout.Gap = gap;
        Desc.Layout.RowGap = gap;
        return this;
    }

    /// <summary>
    /// Children that don't fit flow onto more lines: a row's onto rows below, a column's into columns beside, spaced by
    /// <c>Gap(along, between)</c>. Growable children share what is left of their line. It asks for one line's length
    /// and shrinks to fit like wrapping text. With <paramref name="balance"/> the lines are filled evenly, as CSS's
    /// <c>text-wrap: balance</c> does for words: in as few lines, each as short as it can be, so seven tiles that fit
    /// six to a line go four and three, not six and one alone. Good for tiles and cards; chips and tags read fine
    /// filled line by line.
    /// </summary>
    public Element<TMsg> WrapItems(bool wrap = true, bool balance = false)
    {
        Desc.Layout.Wrap = wrap;
        Desc.Layout.Balance = balance;
        return this;
    }

    /// <summary>
    /// A grid's gaps between columns and between rows; a wrapping row's between items and between lines.
    /// </summary>
    public Element<TMsg> Gap(float column, float row)
    {
        Desc.Layout.Gap = column;
        Desc.Layout.RowGap = row;
        return this;
    }

    /// <summary>A grid's column tracks, left to right.</summary>
    public Element<TMsg> Columns(params ReadOnlySpan<Track> tracks)
    {
        int start = _ui.AppendTracks(tracks);
        Desc.ColumnStart = start;
        Desc.ColumnCount = tracks.Length;
        return this;
    }

    /// <summary>A grid of <paramref name="count"/> equal columns (<c>Track.Fr(1)</c> each).</summary>
    public Element<TMsg> Columns(int count)
    {
        count = Math.Max(1, count);
        Desc.ColumnStart = _ui.TrackCount;
        _ui.AppendTracks(count, Track.Fr(1));
        Desc.ColumnCount = count;
        return this;
    }

    /// <summary>A grid's row tracks, top to bottom; rows needed past these are <see cref="Track.Auto"/>.</summary>
    public Element<TMsg> Rows(params ReadOnlySpan<Track> tracks)
    {
        int start = _ui.AppendTracks(tracks);
        Desc.RowStart = start;
        Desc.RowCount = tracks.Length;
        return this;
    }

    /// <summary>
    /// Puts this child of a grid in a cell (0-based column and row), spanning columns and rows to its right and below.
    /// </summary>
    public Element<TMsg> Cell(int column, int row, int columnSpan = 1, int rowSpan = 1)
    {
        Desc.Layout.Column = (short)Math.Clamp(column + 1, 1, short.MaxValue);
        Desc.Layout.Row = (short)Math.Clamp(row + 1, 1, short.MaxValue);
        return CellSpan(columnSpan, rowSpan);
    }

    /// <summary>Makes this child of a grid span columns and rows, in the next free cells that fit it.</summary>
    public Element<TMsg> CellSpan(int columnSpan, int rowSpan = 1)
    {
        Desc.Layout.ColumnSpan = (short)Math.Clamp(columnSpan, 1, short.MaxValue);
        Desc.Layout.RowSpan = (short)Math.Clamp(rowSpan, 1, short.MaxValue);
        return this;
    }

    public Element<TMsg> Direction(Axis axis)
    {
        Desc.Layout.Direction = axis;
        return this;
    }

    public Element<TMsg> AlignItems(Align align)
    {
        Desc.Layout.AlignItems = align;
        return this;
    }

    public Element<TMsg> Justify(Justify justify)
    {
        Desc.Layout.Justify = justify;
        return this;
    }

    /// <summary>
    /// Places this element across its parent's main axis itself, over the parent's <c>AlignItems</c>: a block
    /// centred in a column, say. Not stretched and sized by its content, it is no wider than the parent.
    /// </summary>
    public Element<TMsg> AlignSelf(Align align)
    {
        Desc.Layout.AlignSelf = align;
        return this;
    }

    public Element<TMsg> Center()
    {
        Desc.Layout.AlignItems = Align.Center;
        Desc.Layout.Justify = UI.Justify.Center;
        return this;
    }

    /// <summary>Removes the element from flow and places it at (x, y) within the parent's padding box.</summary>
    public Element<TMsg> Absolute(float x, float y)
    {
        Desc.Layout.Absolute = true;
        Desc.Layout.Offset = new Vector2(x, y);
        return this;
    }

    /// <summary>
    /// Removes the element from flow and pins it inside its parent's padding (its content box): <paramref name="x"/>
    /// and <paramref name="y"/> say where along each axis (<c>Start</c>, <c>Center</c> or <c>End</c>), then
    /// <paramref name="dx"/> and <paramref name="dy"/> move it from there, a negative one back into the padding. A
    /// "jump to latest" button over the bottom of a list is <c>Pin(Align.Center, Align.End, 0, -14)</c>. It stays
    /// pinned as the parent changes size.
    /// </summary>
    public Element<TMsg> Pin(Align x, Align y, float dx = 0, float dy = 0)
    {
        ref LayoutStyle layout = ref Desc.Layout;
        layout.Absolute = true;
        layout.PinX = x;
        layout.PinY = y;
        layout.Offset = new Vector2(dx, dy);
        return this;
    }

    /// <summary>Pins the element where <paramref name="pin"/> says.</summary>
    public Element<TMsg> Pin(PinPosition pin) => Pin(pin.X, pin.Y, pin.Dx, pin.Dy);

    // Paint ----------------------------------------------------------------------------------

    public Element<TMsg> Fill(ColorF color)
    {
        if (Desc.KeepsSelection)
        {
            return this;
        }

        Desc.Paint.Fill = color;
        return this;
    }

    public Element<TMsg> Radius(float radius)
    {
        Desc.Paint.Radius = radius;
        return this;
    }

    public Element<TMsg> Border(float width, ColorF color)
    {
        Desc.Paint.BorderWidth = width;
        Desc.Paint.BorderColor = color;
        Desc.Paint.BorderSides = default;
        return this;
    }

    /// <summary>
    /// A border with its own width on each side, in one colour, as CSS's border-top and the rest: zero leaves a side
    /// out. <c>Border(new Edges(0, 0, 0, 1), color)</c> is a line along the bottom. The widths animate together.
    /// </summary>
    public Element<TMsg> Border(Edges widths, ColorF color)
    {
        ref PaintStyle paint = ref Desc.Paint;
        paint.BorderWidth = Widest(widths);
        paint.BorderColor = color;
        paint.BorderSides = SidesOf(widths);
        return this;
    }

    // The widest side, which the border's width is, and each side's share of it (top, right, bottom, left); all
    // zero when every side is the same.
    private static float Widest(Edges widths) =>
        MathF.Max(0, MathF.Max(MathF.Max(widths.Left, widths.Top), MathF.Max(widths.Right, widths.Bottom)));

    private static Vector4 SidesOf(Edges widths)
    {
        float max = Widest(widths);
        if (max <= 0)
        {
            return default;
        }

        var sides = new Vector4(
            MathF.Max(0, widths.Top) / max,
            MathF.Max(0, widths.Right) / max,
            MathF.Max(0, widths.Bottom) / max,
            MathF.Max(0, widths.Left) / max);
        return sides == Vector4.One ? default : sides;
    }

    /// <summary>The border an <see cref="Outline"/> holds, its widths and colour.</summary>
    public Element<TMsg> Border(Outline outline) => Border(outline.Widths, outline.Color);

    /// <summary>The border's line: solid (the default), dashed or dotted.</summary>
    public Element<TMsg> BorderLine(BorderLine line)
    {
        Desc.Paint.BorderLine = line;
        return this;
    }

    public Element<TMsg> Opacity(float opacity)
    {
        Desc.Paint.Opacity = opacity;
        return this;
    }

    /// <summary>
    /// Shows this element only while the pointer is over the row it belongs to (the nearest element above it with a
    /// hover fill, a click, a drag or a double click), or the focus is inside that row: the actions on a chat message
    /// or a mail row, the line down a sidebar's edge. It fades in and out, stays in the accessibility tree and can
    /// still be reached with Tab.
    /// </summary>
    public Element<TMsg> ShowOnHover()
    {
        Desc.Paint.ShowOnHover = true;
        return this;
    }

    /// <summary>
    /// Hides this element while the pointer is over its row or the focus is inside it, the other way round from
    /// <see cref="ShowOnHover"/>: a row's time that its actions take the place of. It fades as they do.
    /// </summary>
    public Element<TMsg> HideOnHover()
    {
        Desc.Paint.HideOnHover = true;
        return this;
    }

    /// <summary>
    /// Takes its hover and press from the nearest element above it that reacts to them (a button, a clickable row):
    /// its <see cref="HoverFill"/> and <see cref="PressedFill"/> show while that one is hovered or pressed, and the
    /// pointer over it is over that one. For a part of a control that changes with it, such as the circle inside a
    /// caption button that is smaller than the button's box.
    /// </summary>
    public Element<TMsg> SharesHover()
    {
        Desc.Paint.SharesHover = true;
        return this;
    }

    /// <summary>
    /// Hover and press feedback on this element changes in one frame, not on gpu-cs's feedback curves.
    /// </summary>
    public Element<TMsg> InstantFeedback()
    {
        Desc.Paint.Feedback = FeedbackMotion.Instant;
        return this;
    }

    /// <summary>
    /// Changes to this element's paint (fill, colours, opacity), hover and press included, move on
    /// <paramref name="spring"/> rather than gpu-cs's own curves; its layout doesn't. For a native control's own
    /// transition, as libadwaita's 200 ms on a window control's circle.
    /// </summary>
    public Element<TMsg> PaintSpring(SpringSpec spring)
    {
        Desc.Paint.Feedback = FeedbackMotion.Spring;
        Desc.Paint.FeedbackSpring = spring;
        return this;
    }

    // Transforms: drawn only, never laid out. The element and everything inside it move, scale and turn
    // together; hit testing, sliders, text fields and selection follow. They animate with the element's spring.

    /// <summary>Moves the element by (x, y) logical px after layout.</summary>
    public Element<TMsg> Translate(float x, float y)
    {
        Desc.Paint.Transform = Desc.Paint.Transform with { TranslateX = x, TranslateY = y };
        return this;
    }

    /// <summary>Scales the element about its transform origin (the centre by default).</summary>
    public Element<TMsg> Scale(float scale)
    {
        Desc.Paint.Transform = Desc.Paint.Transform with { ScaleX = scale, ScaleY = scale };
        return this;
    }

    public Element<TMsg> Scale(float scaleX, float scaleY)
    {
        Desc.Paint.Transform = Desc.Paint.Transform with { ScaleX = scaleX, ScaleY = scaleY };
        return this;
    }

    /// <summary>Rotates the element clockwise by <paramref name="degrees"/> about its transform origin.</summary>
    public Element<TMsg> Rotate(float degrees)
    {
        Desc.Paint.Transform = Desc.Paint.Transform with { Rotate = degrees };
        return this;
    }

    /// <summary>
    /// Turns the element and what is in it a full turn every <paramref name="secondsPerTurn"/>, run by the compositor
    /// (the app is not woken). Like <see cref="Ui{TMsg}.Spinner"/>, it draws frames only while it is on screen.
    /// With <paramref name="turning"/> false it stops where it is and draws nothing more, and turning again goes on
    /// from there, as a change of speed does: a picture that turns while music plays. Starting or stopping a spin
    /// with <c>Spin</c> and no <c>Spin</c> instead makes it a new element, as a button becoming a spinner is.
    /// </summary>
    public Element<TMsg> Spin(float secondsPerTurn, bool turning = true)
    {
        Desc.Loop = new Vector4((float)Compositing.LoopKind.Spin, MathF.Max(0.05f, secondsPerTurn), turning ? 0 : 1, 0);
        return this;
    }

    /// <summary>
    /// Lifts the element by <paramref name="height"/> of its own height and sets it down again once every
    /// <paramref name="period"/> seconds, <paramref name="delay"/> of a period late (typing dots take turns with
    /// delays 0, 0.15 and 0.3). Run by the compositor, like <see cref="Spin"/>: the app is not woken.
    /// </summary>
    public Element<TMsg> Bounce(float period, float height = 0.8f, float delay = 0)
    {
        Desc.Loop = new Vector4((float)Compositing.LoopKind.Bounce, MathF.Max(0.05f, period), delay, height);
        return this;
    }

    /// <summary>
    /// The point scaling and rotation are about, as fractions of the element's size: (0, 0) top left, (0.5, 0.5) the
    /// centre (default).
    /// </summary>
    public Element<TMsg> TransformOrigin(float x, float y)
    {
        Desc.Paint.Transform = Desc.Paint.Transform with { OriginX = x, OriginY = y };
        return this;
    }

    public Element<TMsg> Transform(in Transform2D transform)
    {
        Desc.Paint.Transform = transform;
        return this;
    }

    public Element<TMsg> HoverFill(ColorF color)
    {
        if (Desc.KeepsSelection)
        {
            return this;
        }

        Desc.Paint.HoverFill = color;
        Desc.Paint.HasHoverFill = true;
        return this;
    }

    public Element<TMsg> PressedFill(ColorF color)
    {
        Desc.Paint.PressedFill = color;
        Desc.Paint.HasPressedFill = true;
        return this;
    }

    /// <summary>
    /// The text's colour while the pointer is over the element, as CSS's <c>:hover { color }</c>: a muted icon
    /// button that comes up to the text's colour, a link that darkens. Drawn by the compositor, with no render. A
    /// part of a row that changes with the row takes <see cref="SharesHover"/> too.
    /// </summary>
    public Element<TMsg> HoverTextColor(ColorF color)
    {
        Desc.Paint.HoverTextColor = color;
        Desc.Paint.HasHoverTextColor = true;
        // An icon button's label and icon change with the button, the pointer over either being over it.
        foreach (int part in (ReadOnlySpan<int>)[Desc.TextTo, Desc.IconTo])
        {
            if (part != 0)
            {
                ref PaintStyle paint = ref _ui.Items[part - 1].Paint;
                paint.HoverTextColor = color;
                paint.HasHoverTextColor = true;
                paint.SharesHover = true;
            }
        }

        return this;
    }

    /// <summary>The text's colour while the element is pressed, in place of <see cref="HoverTextColor"/>.</summary>
    public Element<TMsg> PressedTextColor(ColorF color)
    {
        Desc.Paint.PressedTextColor = color;
        Desc.Paint.HasPressedTextColor = true;
        foreach (int part in (ReadOnlySpan<int>)[Desc.TextTo, Desc.IconTo])
        {
            if (part != 0)
            {
                ref PaintStyle paint = ref _ui.Items[part - 1].Paint;
                paint.PressedTextColor = color;
                paint.HasPressedTextColor = true;
                paint.SharesHover = true;
            }
        }

        return this;
    }

    /// <summary>
    /// The border's colour while the pointer is over the element, at the width <see cref="Border(float, ColorF)"/>
    /// gave: a field or card whose edge comes up on hover. The focus ring still wins while it has the focus.
    /// </summary>
    public Element<TMsg> HoverBorder(ColorF color) => HoverBorder(-1, color);

    /// <summary>The border while the pointer is over the element, its width and colour.</summary>
    public Element<TMsg> HoverBorder(float width, ColorF color)
    {
        Desc.Paint.HoverBorderColor = color;
        Desc.Paint.HoverBorderWidth = width;
        Desc.Paint.HasHoverBorder = true;
        Desc.Paint.HasHoverBorderSides = false;
        return this;
    }

    /// <summary>
    /// The fill while a drag inside the app is over this drop target (<see cref="OnDrop"/>), in place of working out
    /// <c>ui.IsDragOver(drop)</c> in the render: the target under the drag lights up and the one it left goes back.
    /// Give it only while the drag is one the target takes, <c>.DragOverFill(takesFiles ? lit : null)</c>.
    /// </summary>
    public Element<TMsg> DragOverFill(ColorF color)
    {
        Desc.Paint.DragOverFill = color;
        Desc.Paint.HasDragOverFill = true;
        return this;
    }

    /// <summary>The border's colour while a drag is over this drop target, at the width it has.</summary>
    public Element<TMsg> DragOverBorder(ColorF color) => DragOverBorder(-1, color);

    /// <summary>
    /// The border while a drag is over this drop target, as an <see cref="Outline"/>: <c>(2, t.Accent)</c>.
    /// </summary>
    public Element<TMsg> DragOverBorder(Outline outline)
    {
        DragOverBorder(Widest(outline.Widths), outline.Color);
        Desc.Paint.DragOverBorderSides = SidesOf(outline.Widths);
        Desc.Paint.HasDragOverBorderSides = true;
        return this;
    }

    /// <summary>
    /// The border while the pointer is over the element, as an <see cref="Outline"/>: each side at its own width,
    /// <c>(new Edges(0, 0, 0, 2), t.Accent)</c> a line along the bottom.
    /// </summary>
    public Element<TMsg> HoverBorder(Outline outline)
    {
        HoverBorder(Widest(outline.Widths), outline.Color);
        Desc.Paint.HoverBorderSides = SidesOf(outline.Widths);
        Desc.Paint.HasHoverBorderSides = true;
        return this;
    }

    /// <summary>The border while a drag is over this drop target, its width and colour.</summary>
    public Element<TMsg> DragOverBorder(float width, ColorF color)
    {
        Desc.Paint.DragOverBorderColor = color;
        Desc.Paint.DragOverBorderWidth = width;
        Desc.Paint.HasDragOverBorder = true;
        Desc.Paint.HasDragOverBorderSides = false;
        return this;
    }

    /// <summary>
    /// A drop shadow (CSS box-shadow): offset, blur radius and colour in logical px, and a spread that grows the shape.
    /// It follows the corner radius, animates with the element's spring, and isn't drawn under the element.
    /// </summary>
    public Element<TMsg> Shadow(float offsetX, float offsetY, float blur, ColorF color, float spread = 0)
    {
        Desc.Paint.Shadow = new BoxShadow(offsetX, offsetY, blur, color, spread);
        return this;
    }

    public Element<TMsg> Shadow(in BoxShadow shadow)
    {
        Desc.Paint.Shadow = shadow;
        return this;
    }

    /// <summary>
    /// The look of something picked up, for what a <c>DragPreview</c> holds: a little larger, edged in the accent,
    /// on a soft shadow. Flat: tilting makes edges and text jagged.
    /// </summary>
    public Element<TMsg> Lifted()
    {
        Theme theme = _ui.Theme;
        return Scale(1.03f).Border(1, theme.Accent.WithAlpha(0.45f))
            .Shadow(0, 14, 30, new ColorF(0, 0, 0, theme.IsDark ? 0.5f : 0.16f));
    }

    /// <summary>
    /// Makes the element a liquid group: its children's boxes (the first
    /// <see cref="Compositing.Compositor.MaxLiquidShapes"/>) are drawn as one shape. Where two come within
    /// <paramref name="blend"/> logical px of each other they grow a neck and run together, and they come apart the
    /// same way as they move away; each keeps its own springs. The shape is filled with the children's fills, shading
    /// from one to the next across a neck, or drawn as glass when the group has <c>Glass()</c> (then the children's
    /// fills are its tint). The group draws no box of its own, and the children's shadows and borders are not drawn;
    /// their contents are, over the shape.
    /// </summary>
    public Element<TMsg> Liquid(float blend = 24)
    {
        Desc.Paint.LiquidBlend = MathF.Max(0.01f, blend);
        return this;
    }

    /// <summary>
    /// Draws the element as glass in the theme's look (<see cref="Theme.Glass"/>): what is behind it shows through,
    /// blurred and bent at the edge. Its fill is the tint (a later <c>Fill</c> or <c>HoverFill</c> changes it), and
    /// the theme's glass shadow applies unless the element sets one. With reduced transparency it is the theme's
    /// solid surface instead.
    /// </summary>
    public Element<TMsg> Glass() => Glass(_ui.Theme.Glass);

    /// <summary>
    /// Gives the element a morph key. When an element with a morph key goes and another with the same key comes in
    /// the same update, the new one starts at the old one's place, size, corner radius and fill and springs to its
    /// own (on its <c>Animate</c> spring, or <see cref="ElementTree{TMsg}.MorphSpring"/>); the old one's contents
    /// fade out over it and the new one's fade in. The two can be anywhere in the tree. Without a match, the
    /// element just comes or goes.
    /// </summary>
    public Element<TMsg> Morph(int key)
    {
        Desc.Paint.Morph = ElementIds.Of(key);
        return this;
    }

    /// <inheritdoc cref="Morph(int)"/>
    public Element<TMsg> Morph(string key)
    {
        Desc.Paint.Morph = ElementIds.Of(key);
        return this;
    }

    /// <summary>
    /// On a <see cref="Ui{TMsg}.Segmented"/> control: fills the sliding active pill with <see cref="Theme.AccentFill"/>
    /// and its label with <see cref="Theme.OnAccent"/> instead of the neutral surface pill.
    /// </summary>
    public Element<TMsg> Accent(bool accent = true)
    {
        Desc.AccentPill = accent;
        return this;
    }

    internal Element<TMsg> SetMorph(long key)
    {
        Desc.Paint.Morph = key;
        return this;
    }

    /// <summary>
    /// How the element replaces the one with the same morph key (see <see cref="Morph(int)"/>), in place of the
    /// default morph: the old one leaves with all it holds as the new one comes, by a fade, a slide, a push or a zoom.
    /// Give it to both (the new one's decides) and give their parent <c>Clip</c>, so neither moves over what is
    /// beside them. With reduced motion, or when nothing animates, the new one is there at once.
    /// </summary>
    public Element<TMsg> Transition(in Transition transition)
    {
        Desc.Transition = transition;
        return this;
    }

    /// <summary>Draws the element as glass with its own look (see <see cref="Glass()"/>).</summary>
    public Element<TMsg> Glass(in GlassStyle style)
    {
        if (_ui.ReducedTransparency)
        {
            Desc.Paint.Fill = _ui.Theme.Surface;
            Desc.Paint.IsGlass = false;
        }
        else
        {
            Desc.Paint.Fill = style.Tint;
            Desc.Paint.IsGlass = true;
            Desc.Paint.Glass = style;
            Desc.Paint.GlassText = _ui.Theme.Text;
        }

        if (Desc.Paint.Shadow.IsNone)
        {
            Desc.Paint.Shadow = style.Shadow;
        }

        return this;
    }

    /// <summary>
    /// Fills with a linear gradient from <paramref name="from"/> to <paramref name="to"/>. The angle is in degrees as
    /// in CSS: 0 runs bottom to top, 90 left to right, 180 (the default) top to bottom; the ends reach the corners.
    /// </summary>
    public Element<TMsg> LinearGradient(ColorF from, ColorF to, float angleDegrees = 180)
    {
        Desc.Paint.Fill = from;
        Desc.Paint.Gradient = GradientKind.Linear;
        Desc.Paint.GradientTo = to;
        Desc.Paint.GradientAngle = angleDegrees;
        return this;
    }

    /// <summary>Fills with a gradient or stripes: <c>.Gradient(GradientFill.Linear(from, to, 90))</c>.</summary>
    public Element<TMsg> Gradient(GradientFill gradient)
    {
        Desc.Paint.Fill = gradient.From;
        Desc.Paint.Gradient = gradient.Kind;
        Desc.Paint.GradientTo = gradient.To;
        Desc.Paint.GradientAngle = gradient.Angle;
        Desc.Paint.StripeWidth = gradient.Width;
        return this;
    }

    /// <summary>
    /// Fills with a radial gradient from <paramref name="inner"/> at the centre to <paramref name="outer"/> at the
    /// corners, or at the edges when <paramref name="toEdges"/> (a glow on a round element then fades out with no rim).
    /// </summary>
    public Element<TMsg> RadialGradient(ColorF inner, ColorF outer, bool toEdges = false)
    {
        Desc.Paint.Fill = inner;
        Desc.Paint.Gradient = toEdges ? GradientKind.RadialToEdges : GradientKind.Radial;
        Desc.Paint.GradientTo = outer;
        Desc.Paint.GradientAngle = 0;
        return this;
    }

    /// <summary>
    /// Fills with stripes: bands <paramref name="width"/> px wide, <paramref name="first"/> then
    /// <paramref name="second"/> in turn, counted from the start edge along the angle (as in
    /// <see cref="LinearGradient"/>: 180, the default, runs top to bottom, so the bands lie across). A CSS
    /// repeating-linear-gradient with hard stops, as a diff's deleted-line bar is drawn.
    /// </summary>
    public Element<TMsg> Stripes(ColorF first, ColorF second, float width, float angleDegrees = 180)
    {
        Desc.Paint.Fill = first;
        Desc.Paint.Gradient = GradientKind.Stripes;
        Desc.Paint.GradientTo = second;
        Desc.Paint.GradientAngle = angleDegrees;
        Desc.Paint.StripeWidth = width;
        return this;
    }

    /// <summary>Clips descendants to this element's bounds.</summary>
    public Element<TMsg> Clip()
    {
        Desc.Layout.Clip = true;
        return this;
    }

    /// <summary>
    /// Makes this a scroll container. Wheel/trackpad scrolling runs on the render thread (the app is
    /// not called per scroll frame); content along the scroll axes doesn't size the element, so give
    /// it a fixed size or let it grow.
    /// </summary>
    public Element<TMsg> Scroll(ScrollMode mode = ScrollMode.Vertical)
    {
        Desc.Layout.Scroll = mode;
        Desc.Layout.Clip = mode != ScrollMode.None || Desc.Layout.Clip;
        return this;
    }

    /// <summary>
    /// Says the app scrolls this box's content itself along <paramref name="axes"/>, as a reader moving its rows by
    /// line with its own OnWheel and OnKey: the box clips, check doesn't call what runs past it along them cut off, and
    /// nothing scrolls it natively, so a key its OnKey leaves isn't scrolled by a scroll area of its own.
    /// </summary>
    public Element<TMsg> ScrollsItself(ScrollMode axes = ScrollMode.Vertical)
    {
        Desc.Layout.ScrollsItself = axes;
        Desc.Layout.Clip = axes != ScrollMode.None || Desc.Layout.Clip;
        return this;
    }

    /// <summary>
    /// Shows overlay scrollbars on the axes whose content overflows. The compositor draws the thumb
    /// from the presented offset every frame; dragging it, or clicking the track to page, needs no re-render.
    /// The bars lie over the content; with <paramref name="gutter"/> the content keeps out from under them (code, a
    /// document), with a strip as wide as a bar, widened on hover (<see cref="Theme.ScrollbarHoverThickness"/>), and
    /// the gap either side of it added to the padding on the bars' sides.
    /// </summary>
    public Element<TMsg> Scrollbars(float thickness = 6, bool gutter = false)
    {
        Desc.Layout.Scrollbar = MathF.Max(0, thickness);
        Desc.Layout.ScrollbarGutter = gutter;
        return this;
    }

    /// <summary>
    /// Makes this a vertically scrolling list of <paramref name="count"/> rows, each
    /// <paramref name="rowHeight"/> tall (plus <c>Gap</c>). Only rows near the visible range are
    /// described: open it with <c>Begin()</c> and describe rows <c>scope.First</c> to <c>scope.End - 1</c>,
    /// in order, keyed by index. Scrolling stays on the render thread; the app re-renders only when the
    /// realised window moves by a page.
    /// </summary>
    /// <example>
    /// <code>
    /// using (var rows = ui.Column().Grow().Virtualize(items.Length, 40).Begin())
    ///     for (int i = rows.First; i &lt; rows.End; i++)
    ///         ui.Text(items[i]).Id(i);
    /// </code>
    /// </example>
    public Element<TMsg> Virtualize(int count, float rowHeight)
    {
        ref ElementDesc<TMsg> desc = ref Desc;
        desc.Virtual = true;
        desc.VirtualCount = Math.Max(0, count);
        desc.RowHeight = MathF.Max(1, rowHeight);
        desc.Layout.Scroll = ScrollMode.Vertical;
        desc.Layout.Clip = true;
        desc.Layout.Direction = Axis.Column;
        return this;
    }

    /// <summary>
    /// Makes this a vertically scrolling list of <paramref name="rows"/>, each as tall as it lays out: chat messages, a
    /// feed. Open it with <c>Begin()</c> and describe rows <c>scope.First</c> to <c>scope.End - 1</c>, in order, each
    /// keyed by the app's id for it. Rows taller than they were estimated, or inserted above the view, leave what is in
    /// view where it is. <paramref name="edges"/> comes when <see cref="ListRows.AtEnd"/> or
    /// <see cref="ListRows.NearStart"/> changes: show "jump to latest", load older rows. Add <c>StickToEnd()</c> for a
    /// list that starts at its end and follows rows added there.
    /// </summary>
    /// <example>
    /// <code>
    /// using (var rows = ui.Column().Grow().Gap(4).Virtualize(_rows, new Msg(Act.Edges)).StickToEnd().Begin())
    ///     for (int i = rows.First; i &lt; rows.End; i++)
    ///         Message(ui, _messages[i]).Id(_messages[i].Id);
    /// </code>
    /// </example>
    public Element<TMsg> Virtualize(ListRows rows, TMsg edges)
    {
        ArgumentNullException.ThrowIfNull(rows);
        Virtualize(rows.Count, rows.Estimate);
        ref ElementDesc<TMsg> desc = ref Desc;
        desc.Control = rows;
        desc.Change = edges;
        return this;
    }

    /// <summary>
    /// As <see cref="Virtualize(ListRows, TMsg)"/>, and <paramref name="moved"/> comes when the row at the top of the
    /// view (<see cref="ListRows.TopRow"/>) changes as it scrolls: a reader's "Line 1,234 of 5,196", a hex viewer's
    /// offset. <see cref="ListRows.ShowAtTop"/> puts a row there from a command.
    /// </summary>
    public Element<TMsg> Virtualize(ListRows rows, TMsg edges, TMsg moved)
    {
        Virtualize(rows, edges);
        ref ElementDesc<TMsg> desc = ref Desc;
        desc.HasMoved = true;
        desc.Moved = moved;
        return this;
    }

    /// <summary>
    /// Scrolled to its end, this scroll container stays there as its content grows, scrolling on to each new end: a
    /// chat, a log, a terminal. Scrolled up to read, it stays where it is. A <see cref="Virtualize(ListRows, TMsg)"/>
    /// list also starts at its end.
    /// </summary>
    [SetsNothingForNone]
    public Element<TMsg> StickToEnd(bool on = true)
    {
        Desc.Layout.StickToEnd = on;
        return this;
    }

    /// <summary>
    /// For a <see cref="Virtualize"/> list: rows that start a group (a month, a letter) get
    /// <paramref name="headerHeight"/> more room above them for a heading. <paramref name="rows"/> holds their indices
    /// in ascending order, the first <paramref name="count"/> of it; the list keeps a copy. Each of those rows is
    /// arranged <c>rowHeight + headerHeight</c> tall: describe the heading at its top and the row under it. Finding a
    /// row's place costs a binary search, so a long list with many groups scrolls as a plain one does.
    /// </summary>
    public Element<TMsg> VirtualHeaders(int[] rows, int count, float headerHeight)
    {
        ref ElementDesc<TMsg> desc = ref Desc;
        desc.HeaderRows = rows;
        desc.HeaderCount = Math.Clamp(count, 0, rows.Length);
        desc.HeaderHeight = MathF.Max(0, headerHeight);
        return this;
    }

    // Text -----------------------------------------------------------------------------------

    /// <summary>The text's size in logical px, times the OS's text size (<see cref="Ui{TMsg}.TextScale"/>).</summary>
    public Element<TMsg> FontSize(float size)
    {
        TextDesc.Text.Size = size * _ui.TextScale;
        return this;
    }

    public Element<TMsg> Font(FontId font)
    {
        TextDesc.Text.Font = font;
        return this;
    }

    // Where a text setting goes: the element, or the label of an icon button, a row with no text of its own.
    private ref ElementDesc<TMsg> TextDesc
    {
        get
        {
            int to = Desc.TextTo;
            return ref to != 0 ? ref _ui.Items[to - 1] : ref Desc;
        }
    }

    /// <summary>The bold face of the element's font (bold italic if it is italic).</summary>
    /// <summary>Bold text; <c>Bold(false)</c> leaves it as it is, for text that is bold only sometimes.</summary>
    [SetsNothingForNone]
    public Element<TMsg> Bold(bool on = true)
    {
        if (on)
        {
            ref ElementDesc<TMsg> desc = ref TextDesc;
            desc.Text.Font = desc.Text.Font.WithBold();
        }

        return this;
    }

    /// <summary>The italic face of the element's font (bold italic if it is bold).</summary>
    public Element<TMsg> Italic()
    {
        ref ElementDesc<TMsg> desc = ref TextDesc;
        desc.Text.Font = desc.Text.Font.WithItalic();
        return this;
    }

    /// <summary>Underlines a <c>ui.Span</c>'s text, in its colour, at the font's underline position and thickness. Only
    /// spans draw it so far: on a <c>ui.Text</c> it does nothing yet, so put the words in a <c>ui.Paragraph</c> with a
    /// <c>ui.Span</c>.</summary>
    public Element<TMsg> Underline(bool on = true)
    {
        ref ElementDesc<TMsg> desc = ref TextDesc;
        desc.Decoration = on ? desc.Decoration | TextDecoration.Underline : desc.Decoration & ~TextDecoration.Underline;
        return this;
    }

    /// <summary>Strikes the text through, in its colour, at the font's strikeout position and thickness.</summary>
    public Element<TMsg> Strikethrough(bool on = true)
    {
        ref ElementDesc<TMsg> desc = ref TextDesc;
        desc.Decoration = on
            ? desc.Decoration | TextDecoration.Strikethrough
            : desc.Decoration & ~TextDecoration.Strikethrough;
        return this;
    }

    /// <summary>
    /// Makes the text inside this element selectable: drag, double-click a word, triple-click a paragraph, Shift+click
    /// and Shift+arrows; Ctrl+A selects all of it and Ctrl+C copies. One selection can run across its labels and
    /// paragraphs. <see cref="OnSelectAll"/> and <see cref="OnCopy"/> give those two keys to the app instead.
    /// </summary>
    public Element<TMsg> Selectable(bool on = true)
    {
        Desc.Selectable = on;
        return this;
    }

    /// <summary>
    /// Sends <paramref name="message"/> for Ctrl+A (Cmd+A) in this <see cref="Selectable"/> element's text, in place
    /// of selecting all the text it shows: for a document that shows only the part on screen (a virtual list of
    /// lines), whose all is more than the tree has. The selection is left as it was.
    /// </summary>
    public Element<TMsg> OnSelectAll(TMsg message)
    {
        Desc.SelectAll = message;
        Desc.HasSelectAll = true;
        return this;
    }

    /// <summary>
    /// Sends <paramref name="message"/> for Ctrl+C (Cmd+C) in this <see cref="Selectable"/> element's text, in place
    /// of copying the selection, whether or not any of its text is selected: the app copies what it holds selected,
    /// which may be more than is on screen. <c>ElementTree.GetSelectedText</c> has the part the tree selected.
    /// </summary>
    public Element<TMsg> OnCopy(TMsg message)
    {
        Desc.Copy = message;
        Desc.HasCopy = true;
        return this;
    }

    /// <summary>
    /// A box around a text field and what goes with it (a search icon, a hint, a clear button): when the field directly
    /// inside it has focus, the box draws the focus ring instead of the field. Give the field no border of its own.
    /// </summary>
    public Element<TMsg> RingsFocus(bool on = true)
    {
        Desc.RingsFocus = on;
        return this;
    }

    /// <summary>
    /// With false, the element draws no focus ring when it has the focus, as CSS's <c>outline-none</c>: a text field
    /// set in a larger box, a chat app's message box, whose caret already shows where typing goes. Keep the ring on
    /// anything without a caret, or a keyboard user can't tell where the focus is.
    /// </summary>
    public Element<TMsg> FocusRing(bool shown = true)
    {
        Desc.NoFocusRing = !shown;
        return this;
    }

    public Element<TMsg> TextColor(ColorF color)
    {
        Desc.Paint.TextColor = color;
        if (Desc.TextTo != 0)
        {
            _ui.Items[Desc.TextTo - 1].Paint.TextColor = color;
        }

        if (Desc.IconTo != 0)
        {
            _ui.Items[Desc.IconTo - 1].Paint.TextColor = color;
        }

        // A checkbox, radio button or switch is a row of its mark and its label: the colour is the label's. Set as the
        // control is made, its label, when it has one, is the last of its four elements.
        bool toggle = Desc.Role is GpuCs.UI.Role.Checkbox or GpuCs.UI.Role.RadioButton or GpuCs.UI.Role.Switch;
        if (toggle && _ui.Count == Index + 4)
        {
            _ui.Items[Index + 3].Paint.TextColor = color;
        }

        return this;
    }

    public Element<TMsg> TextAlign(TextAlign align)
    {
        TextDesc.Text.Align = align;
        return this;
    }

    /// <summary>
    /// Text wraps at spaces to the element's width or max width. On a row or column, which has no text of its own, its
    /// items wrap onto more lines, as <see cref="WrapItems"/>: <c>ui.Row().Gap(8).Wrap()</c> is a row of chips that
    /// wraps.
    /// </summary>
    public Element<TMsg> Wrap(bool wrap = true)
    {
        ref ElementDesc<TMsg> desc = ref TextDesc;
        if (desc.HasText || desc.IsParagraph)
        {
            desc.Text.Wrap = wrap;
        }
        else
        {
            desc.Layout.Wrap = wrap;
        }

        return this;
    }

    /// <summary>Truncates lines that don't fit the arranged width with "…".</summary>
    public Element<TMsg> Ellipsis(bool ellipsis = true)
    {
        TextDesc.Text.Ellipsis = ellipsis;
        return this;
    }

    /// <summary>
    /// Truncates lines that don't fit with "…" at <paramref name="at"/>: a path keeps its end with
    /// <see cref="EllipsisAt.Start"/>, as CSS's <c>direction: rtl</c> with <c>text-overflow: ellipsis</c>.
    /// </summary>
    public Element<TMsg> Ellipsis(EllipsisAt at)
    {
        ref ElementDesc<TMsg> desc = ref TextDesc;
        desc.Text.Ellipsis = true;
        desc.Text.EllipsisAt = at;
        return this;
    }

    /// <summary>
    /// How many spaces apart a tab's stops are, as CSS's <c>tab-size</c> (8 unless set): code and a text viewer often
    /// want 4.
    /// </summary>
    public Element<TMsg> TabSize(int spaces)
    {
        TextDesc.Text.TabSize = (byte)Math.Clamp(spaces, 1, 255);
        return this;
    }

    /// <summary>
    /// Which way the text's paragraphs run, as CSS's <c>direction</c>: the theme's (<c>Theme.TextDirection</c>, left
    /// to right unless set) unless set here. Text that may be in any language, a message's body, sets
    /// <see cref="GpuCs.Text.TextDirection.Auto"/> to take each paragraph's way from its first strong letter, as
    /// HTML's <c>dir="auto"</c>.
    /// </summary>
    public Element<TMsg> TextDirection(TextDirection direction)
    {
        TextDesc.Text.Direction = direction;
        return this;
    }

    /// <summary>Line height as a multiple of the font size (0 = the font's own).</summary>
    public Element<TMsg> LineHeight(float multiple)
    {
        TextDesc.Text.LineHeight = multiple;
        return this;
    }

    /// <summary>Logical px added after each character, as CSS's <c>letter-spacing</c> (negative tightens).</summary>
    public Element<TMsg> LetterSpacing(float px)
    {
        TextDesc.Text.LetterSpacing = px;
        return this;
    }

    // Behaviour ------------------------------------------------------------------------------

    /// <summary>
    /// Changes to this element's bounds and paint (from re-render or re-layout) spring to their new values on
    /// <paramref name="spring"/>, and so do its descendants'. Every element already moves on the theme's spring
    /// (see <see cref="ElementTree{TMsg}.Motion"/>); this picks another spring, or brings motion back inside a
    /// <see cref="Snap"/>. It also holds while the pointer drags, which otherwise snaps what moves.
    /// </summary>
    public Element<TMsg> Animate(in SpringSpec spring)
    {
        Desc.Spring = spring;
        Desc.Animated = true;
        Desc.Snap = false;
        return this;
    }

    /// <summary>
    /// Whether the pointer finds this element and what's in it (true by default). <c>HitTest(false)</c> lets a
    /// click, a hover and the wheel through to what's under it, as a shade, a badge or a glow drawn over a control
    /// should: the element is still drawn and still read by a screen reader, and a key still reaches it.
    /// </summary>
    public Element<TMsg> HitTest(bool hit = true)
    {
        Desc.NoHit = !hit;
        return this;
    }

    /// <summary>
    /// Changes to this element's bounds and paint, and its descendants', take effect at once instead of
    /// springing. For content that follows something live (a ticking value, a chart fed every frame). An
    /// <see cref="Animate"/> inside brings motion back for that part.
    /// </summary>
    public Element<TMsg> Snap()
    {
        Desc.Snap = true;
        Desc.Animated = false;
        return this;
    }

    /// <summary>
    /// Message delivered to the app's Update when this element is clicked (pressed and released over it).
    /// </summary>
    public Element<TMsg> OnClick(TMsg message)
    {
        Desc.Click = message;
        Desc.HasClick = true;
        return this;
    }

    /// <summary>For a <c>TextField</c>: delivered after each edit the user makes to its text (typing, deleting,
    /// pasting, undo), not when the app sets the text. A search box reads the new text here to filter as it is
    /// typed.</summary>
    public Element<TMsg> OnChange(TMsg message)
    {
        // A password field is a box round its text: the text is what is edited, so it takes the message.
        int edited = Desc.Part == ControlPart.PasswordBox ? Index + 1 : Index;
        ref ElementDesc<TMsg> desc = ref _ui.Items[edited];
        desc.Change = message;
        desc.HasChange = true;
        return this;
    }

    /// <summary>
    /// For a <see cref="Ui{TMsg}.Popup"/>: message delivered when the user presses outside it or presses Escape.
    /// </summary>
    public Element<TMsg> OnDismiss(TMsg message)
    {
        Desc.Dismiss = message;
        Desc.HasDismiss = true;
        return this;
    }

    /// <summary>
    /// The button Enter presses in its <c>Dialog</c>, wherever the focus is (unless on another button). It has the
    /// focus when the dialog opens. Outside a dialog, Enter presses it while no dialog or popup is open: the OK of a
    /// window used as a dialog.
    /// </summary>
    public Element<TMsg> Default(bool isDefault = true)
    {
        Desc.IsDefault = isDefault;
        return this;
    }

    /// <summary>
    /// Marks a field's value as wrong: its border turns <see cref="Theme.Error"/>, and its focus ring too while it has
    /// the focus, a screen reader hears it as invalid
    /// with <paramref name="message"/> as its description, and <c>check</c> and <c>find</c> say invalid. Null clears
    /// it.
    /// <see cref="Ui{TMsg}.Field"/> does this and shows the message under the field.
    /// </summary>
    public Element<TMsg> Error(string? message)
    {
        ref ElementDesc<TMsg> desc = ref Desc;
        desc.Invalid = message != null;
        if (message == null)
        {
            return this;
        }

        desc.Paint.BorderColor = _ui.Theme.Error;
        desc.Paint.BorderWidth = MathF.Max(1, desc.Paint.BorderWidth);
        if (message.Length > 0)
        {
            desc.Description = message;
        }

        // A password field draws the border round its text, which is what a screen reader meets: the text says it.
        if (desc.Part == ControlPart.PasswordBox)
        {
            ref ElementDesc<TMsg> text = ref _ui.Items[Index + 1];
            text.Invalid = true;
            text.Description = desc.Description;
        }

        return this;
    }

    /// <summary>
    /// Message delivered for a right-button press on this element (or anything in it that has no menu of its own),
    /// and for the Menu key or Shift+F10 while it or something in it has keyboard focus. Open a
    /// <see cref="Ui{TMsg}.ContextMenu"/> in response: <see cref="Ui{TMsg}.ContextPoint"/> is set first.
    /// </summary>
    public Element<TMsg> OnContextMenu(TMsg message)
    {
        Desc.ContextMenu = message;
        Desc.HasContextMenu = true;
        return this;
    }

    // Custom controls: focus, keys, pointer, steps and what a screen reader reads ----------------------------

    private ref InputDesc<TMsg> In => ref _ui.InputOf(Index);

    /// <summary>
    /// Makes the element a Tab stop that a press focuses, with the focus ring shown for the keyboard. <c>OnStep</c>
    /// does this too; <c>OnKey</c> doesn't (a container can take the keys of what is focused inside it).
    /// <c>Focusable(false)</c> keeps it out of the focus, a box with <c>OnClick</c> too: no Tab stop, and a press on it
    /// focuses nothing of it, as a click handler on a web page's nav (a crumb bar's room between its crumbs).
    /// </summary>
    public Element<TMsg> Focusable(bool focusable = true)
    {
        In.Focusable = focusable;
        In.Unfocusable = !focusable;
        return this;
    }

    /// <summary>
    /// A press on this element, or on anything inside it, leaves the focus where it was: a formatting toolbar's
    /// buttons act on the editor's selection without taking the caret away. A menu opened from here gives the focus
    /// back when it closes. Keyboard users still reach the buttons with Tab.
    /// </summary>
    public Element<TMsg> KeepsFocus(bool keeps = true)
    {
        In.KeepsFocus = keeps;
        return this;
    }

    /// <summary>
    /// For a <c>TextField</c> or <c>RichTextEditor</c>: misspelled words get a wavy line, checked with the app's
    /// <c>Spelling</c> checker. Only the words an edit touches are checked again, and the word being typed is left
    /// alone until the caret leaves it. Never for a password field. <c>SpellingAt</c> on the editor gives the
    /// word under a point with its suggestions, for the field's context menu.
    /// </summary>
    public Element<TMsg> Spellcheck(bool on = true)
    {
        Desc.Spellcheck = on;
        return this;
    }

    /// <summary>
    /// Tab order: elements with a positive index come first, lowest first, then the rest in document order. A
    /// negative index takes the focus from a press (or a screen reader) but Tab skips it. Makes the element focusable.
    /// </summary>
    public Element<TMsg> TabIndex(int index)
    {
        ref InputDesc<TMsg> input = ref In;
        input.TabIndex = index;
        input.Focusable = true;
        return this;
    }

    /// <summary>
    /// Makes this container a tab group: the tab indices inside it order its own stops, among themselves, and the
    /// group as a whole takes its place in the order around it as one element with <paramref name="index"/> would,
    /// so a panel's <c>TabIndex(1)</c> goes first in the panel, not first on the page. Doesn't make it focusable.
    /// </summary>
    public Element<TMsg> TabGroup(int index = 0)
    {
        ref InputDesc<TMsg> input = ref In;
        input.TabGroup = true;
        input.TabIndex = index;
        return this;
    }

    /// <summary>
    /// Delivers <paramref name="message"/> for each key pressed while this element, or anything inside it, has the
    /// focus, with <paramref name="key"/> filled in. Keys that type go to a focused text field first. Set
    /// <see cref="KeyState.Handled"/> to false in <c>Update</c> to pass a key on to the elements around this one,
    /// then shortcuts and <c>OnKeyDown</c>. Add <c>Focusable</c> for a control that takes the focus itself. On a
    /// single-line text field it also gets Escape, which otherwise leaves the field, and Up, Down and Enter, which
    /// a search field uses to move through its results and pick one.
    /// </summary>
    public Element<TMsg> OnKey(KeyState key, TMsg message)
    {
        ArgumentNullException.ThrowIfNull(key);
        ref InputDesc<TMsg> input = ref In;
        input.Key = key;
        input.KeyMessage = message;
        return this;
    }

    /// <summary>
    /// Delivers <paramref name="message"/> with the text a key (or an input method) types while this element, or
    /// anything inside it that isn't a text field, has the focus, <paramref name="text"/> filled in. Text input runs
    /// while it's focused, as it does for a field: a terminal takes its typing this way, and its other keys (Enter,
    /// the arrows, Ctrl and a letter) with <see cref="OnKey"/>, passing on the keys that type. Add
    /// <c>Focusable</c> for the element to take the focus itself.
    /// </summary>
    public Element<TMsg> OnText(TextState text, TMsg message)
    {
        ArgumentNullException.ThrowIfNull(text);
        ref InputDesc<TMsg> input = ref In;
        input.Text = text;
        input.TextMessage = message;
        return this;
    }

    /// <summary>
    /// Delivers <paramref name="message"/> when the element is pressed, as the pointer moves while held (at most once a
    /// frame) and when it is released or the drag is given up, with <paramref name="drag"/> filled in. The element
    /// holds the pointer meanwhile. The press also focuses it if it is focusable.
    /// </summary>
    public Element<TMsg> OnDrag(PointerDrag drag, TMsg message)
    {
        ArgumentNullException.ThrowIfNull(drag);
        ref InputDesc<TMsg> input = ref In;
        input.Drag = drag;
        input.DragMessage = message;
        return this;
    }

    /// <summary>
    /// Turns the arrow keys (one step), Page Up and Page Down (ten) and Home and End into <paramref name="step"/> and
    /// delivers <paramref name="message"/>; a screen reader's increment, decrement and set value come the same way.
    /// <paramref name="axis"/> limits the arrows to Left and Right (<see cref="Axis.Row"/>) or Up and Down
    /// (<see cref="Axis.Column"/>, where Down moves forward); by default Right and Up move forward. The element becomes
    /// focusable and reads as a slider unless it has another role. Give it a <c>Value</c> for the screen reader.
    /// </summary>
    public Element<TMsg> OnStep(StepState step, TMsg message, Axis? axis = null)
    {
        ArgumentNullException.ThrowIfNull(step);
        ref InputDesc<TMsg> input = ref In;
        input.Step = step;
        input.StepMessage = message;
        input.StepAxis = axis switch { Axis.Row => 1, Axis.Column => 2, _ => 0 };
        return this;
    }

    /// <summary>
    /// Delivers <paramref name="message"/> as the pointer moves over the element (at most once a frame), and once when
    /// it leaves.
    /// </summary>
    public Element<TMsg> OnPointerMove(PointerState pointer, TMsg message)
    {
        ArgumentNullException.ThrowIfNull(pointer);
        ref InputDesc<TMsg> input = ref In;
        input.Move = pointer;
        input.MoveMessage = message;
        return this;
    }

    /// <summary>
    /// Delivers <paramref name="message"/> for a wheel or touchpad scroll over the element, instead of scrolling what
    /// is around it.
    /// </summary>
    public Element<TMsg> OnWheel(WheelState wheel, TMsg message)
    {
        ArgumentNullException.ThrowIfNull(wheel);
        ref InputDesc<TMsg> input = ref In;
        input.Wheel = wheel;
        input.WheelMessage = message;
        return this;
    }

    /// <summary>
    /// Delivers <paramref name="message"/> on the second press of a double click (the first press is a press as usual).
    /// </summary>
    public Element<TMsg> OnDoubleClick(TMsg message)
    {
        ref InputDesc<TMsg> input = ref In;
        input.HasDoubleClick = true;
        input.DoubleClick = message;
        return this;
    }

    /// <summary>
    /// Delivers <paramref name="message"/> when the focus comes into this element or anything inside it from outside,
    /// and when it leaves for somewhere outside (or nowhere), as a web page's <c>focusin</c> and <c>focusout</c>:
    /// <c>FocusIsIn(key)</c> in the command says which. A path field that closes back to its crumbs on a click
    /// elsewhere takes it. A move between two things inside it sends nothing.
    /// </summary>
    public Element<TMsg> OnFocusChange(TMsg message)
    {
        ref InputDesc<TMsg> input = ref In;
        input.HasFocusChange = true;
        input.FocusChange = message;
        return this;
    }

    /// <summary>
    /// The pointer's shape over this element and its children (unless one sets its own), and while it is dragged.
    /// </summary>
    public Element<TMsg> Cursor(PointerCursor cursor)
    {
        ref InputDesc<TMsg> input = ref In;
        input.HasCursor = true;
        input.Cursor = cursor;
        return this;
    }

    /// <summary>
    /// The value a screen reader reads, between <paramref name="min"/> and <paramref name="max"/>, moving by
    /// <paramref name="step"/> (0: a hundredth of the range). It reads as a number unless <c>ValueText</c> says it.
    /// </summary>
    public Element<TMsg> Value(double value, double min, double max, double step = 0)
    {
        ref InputDesc<TMsg> input = ref In;
        input.HasValue = true;
        input.Value = value;
        input.Min = min;
        input.Max = max;
        input.ValueStep = step > 0 ? step : (max - min) / 100;
        return this;
    }

    /// <summary>
    /// The value as words, such as "3 of 5 stars". Keep the string in app state; don't build it here.
    /// </summary>
    public Element<TMsg> ValueText(string? text)
    {
        In.ValueText = text;
        return this;
    }

    /// <summary>Read as checked, unchecked, or (null) mixed.</summary>
    public Element<TMsg> Checked(bool? isChecked)
    {
        In.Checked = isChecked switch { true => 2, false => 1, null => 3 };
        return this;
    }

    /// <summary>
    /// Read as expanded or collapsed. A screen reader's expand or collapse is a click on the element when it is in the
    /// other state.
    /// </summary>
    public Element<TMsg> Expanded(bool expanded)
    {
        In.Expanded = expanded ? (byte)2 : (byte)1;
        return this;
    }

    /// <summary>Read as selected or not (an option, a row, a star).</summary>
    public Element<TMsg> Selected(bool selected)
    {
        In.Selected = selected ? (byte)2 : (byte)1;
        return this;
    }

    /// <summary>
    /// Sends this element's <c>OnClick</c> message when <paramref name="key"/> with exactly
    /// <paramref name="modifiers"/>
    /// is pressed anywhere in the window (not on key repeat, not while the element is disabled). While a text field
    /// has focus only chords with Ctrl, Alt or Super, or a function key, are shortcuts; while a menu is open only
    /// the menu's own shortcuts work. Reported to screen readers as the element's key binding.
    /// </summary>
    public Element<TMsg> Shortcut(int key, KeyModifiers modifiers = KeyModifiers.None)
    {
        Desc.Shortcut = new KeyChord(key, modifiers);
        return this;
    }

    /// <inheritdoc cref="Shortcut(int, KeyModifiers)"/>
    public Element<TMsg> Shortcut(KeyChord chord)
    {
        Desc.Shortcut = chord;
        return this;
    }

    /// <summary>
    /// In a window with a custom frame (<c>WindowFrame.Custom</c>), the element moves the window as the system's title
    /// bar does: dragging it moves the window, a double click maximizes or restores it, a right click opens the
    /// window menu. What inside it takes a click, focus or a drag of its own keeps it. <see cref="Ui{TMsg}.TitleBar"/>
    /// is a row with it; use it for a bar of another shape, a sidebar's top or a tab strip's empty end.
    /// </summary>
    public Element<TMsg> WindowDrag()
    {
        Desc.WindowPart = WindowPart.TitleBar;
        return this;
    }

    /// <summary>
    /// Places a dialog this far from the window's top, centred across it, rather than in the window's middle: a
    /// command palette's place, which stays put as its results come and go. Kept <c>DialogMargin</c> from the
    /// bottom; in a window too short for it, it moves up.
    /// </summary>
    public Element<TMsg> DialogTop(float top)
    {
        Desc.DialogTop = top;
        return this;
    }

    /// <summary>
    /// The look of a dialog's scrim, the cover over the rest of the window: its colour, and how much what's under it
    /// is blurred (the sigma, as CSS's <c>backdrop-filter: blur()</c> takes it; 0: none). With reduced transparency
    /// there's no blur.
    /// </summary>
    public Element<TMsg> Scrim(ColorF fill, float blur = 0)
    {
        if (Index == 0 || !_ui.Items[Index - 1].Scrim)
        {
            throw new InvalidOperationException("Scrim() is for a dialog, whose scrim comes just before it.");
        }

        ref ElementDesc<TMsg> scrim = ref _ui.Items[Index - 1];
        scrim.Paint.Fill = fill;
        if (blur > 0 && !_ui.ReducedTransparency)
        {
            scrim.Paint.IsGlass = true;
            scrim.Paint.Glass = new GlassStyle { Tint = fill, Blur = blur, Saturation = 1 };
            scrim.Paint.GlassText = _ui.Theme.Text;
        }

        return this;
    }

    /// <summary>
    /// Makes the element a drag source: pressing on it and moving the pointer 4 px starts a drag that carries
    /// <paramref name="payload"/> (an id of the app's choosing, read back from <see cref="DragState.Payload"/>).
    /// A press that doesn't move still clicks. Not while disabled. With <paramref name="axis"/> the drag moves only
    /// that way, inside the source's parent: a tab slides along its strip, a row up and down its list.
    /// <see cref="DragState.Point"/> is then the pointer held on that line, so the preview, the target under it
    /// and the drop all follow the line, wherever the pointer goes.
    /// </summary>
    public Element<TMsg> Draggable(long payload, DragAxis axis = DragAxis.Both)
    {
        Desc.Draggable = true;
        Desc.Payload = payload;
        Desc.DragAxis = axis;
        return this;
    }

    /// <summary>
    /// Makes the element a drop target for drags inside the app: releasing a drag over it (or over anything in it
    /// that isn't a target itself) sends <paramref name="message"/>, with <see cref="Ui{TMsg}.Drag"/> describing
    /// the drop while <c>Update</c> runs. Not while disabled.
    /// </summary>
    public Element<TMsg> OnDrop(TMsg message)
    {
        Desc.Drop = message;
        Desc.HasDrop = true;
        return this;
    }

    /// <summary>
    /// <paramref name="message"/> is sent after a layout gives this element a size other than the one last reported
    /// (its first layout included): read it with <c>Tree.TryGetLaidOutBounds</c> to fit the content to it, as a toolbar
    /// putting what doesn't fit under More (<c>TryGetBounds</c> still gives the size on screen from before). The app
    /// describes again after it, before the frame is shown.
    /// </summary>
    public Element<TMsg> OnResize(TMsg message)
    {
        Desc.Resize = message;
        Desc.HasResize = true;
        return this;
    }

    /// <summary>
    /// Makes the element a target for files or text dragged in from another app: <paramref name="message"/> is sent
    /// on the drop, with <see cref="DragState.Files"/> or <see cref="DragState.Text"/> holding what was dropped. On a
    /// <see cref="Ui{TMsg}.Dialog"/>, its scrim takes them too: files let go of anywhere in the window go to it.
    /// </summary>
    public Element<TMsg> OnFileDrop(TMsg message)
    {
        Desc.FileDrop = message;
        Desc.HasFileDrop = true;
        if (Index > 0 && Desc.Modal && _ui.Items[Index - 1].Scrim)
        {
            ref ElementDesc<TMsg> scrim = ref _ui.Items[Index - 1];
            scrim.FileDrop = message;
            scrim.HasFileDrop = true;
        }

        return this;
    }

    /// <summary>
    /// For a <see cref="Ui{TMsg}.Popup"/>: opens at this window point (logical px) rather than beside its anchor.
    /// </summary>
    public Element<TMsg> At(float x, float y)
    {
        Desc.HasPoint = true;
        Desc.Point = new Vector2(x, y);
        Desc.MatchAnchorWidth = false;
        return this;
    }

    /// <summary>
    /// Turns the element and everything in it off: clicks, hover, presses, drags, typing and assistive
    /// actions are ignored, Tab skips it, it loses focus, and it is dimmed by the theme's
    /// <see cref="Theme.DisabledOpacity"/>. Tooltips still show. Reported as disabled in the semantic tree.
    /// </summary>
    [SetsNothingForNone]
    public Element<TMsg> Disabled(bool disabled = true)
    {
        Desc.Disabled = disabled;
        return this;
    }

    /// <summary>What this element holds is still loading (skeletons stand in for it): a screen reader says so, as
    /// for <c>aria-busy</c>.</summary>
    [SetsNothingForNone]
    public Element<TMsg> Busy(bool busy = true)
    {
        Desc.Busy = busy;
        return this;
    }

    /// <summary>For an <see cref="Ui{TMsg}.Image"/>: how the image is fitted into the element's box.</summary>
    public Element<TMsg> Fit(ImageFit fit)
    {
        Desc.Fit = fit;
        return this;
    }

    /// <summary>
    /// Text shown in a bubble below this element after the pointer rests on it for <c>UiApp.TooltipDelay</c>; null
    /// for none, so one only some sizes need reads <c>.Tooltip(narrow ? name : null)</c>.
    /// </summary>
    public Element<TMsg> Tooltip(string? text)
    {
        Desc.Tooltip = text;
        return this;
    }

    // Semantics ------------------------------------------------------------------------------

    /// <summary>
    /// Sets what the element is for accessibility and tools, overriding the role worked out from how it was
    /// built. <paramref name="isChecked"/> is the state of a checkbox or switch. <see cref="Role.Decoration"/>
    /// leaves the element and its subtree out of the semantic tree.
    /// </summary>
    public Element<TMsg> Role(Role role, bool isChecked = false)
    {
        Desc.Role = role;
        Desc.Checked = isChecked;
        return this;
    }

    /// <summary>
    /// The element's accessible name, used instead of its text: for icon-only buttons, or a field described by
    /// a label elsewhere. Pass a string the app keeps (a literal or a field): it is stored, not copied.
    /// </summary>
    public Element<TMsg> Label(string label)
    {
        Desc.Label = label;
        Desc.LabelLength = 0;
        Desc.LabelIsFallback = false;
        return this;
    }

    /// <summary>
    /// The accessible name from a span, copied into this render: a name with a value in it, one per row,
    /// <c>.Label(ui.Format($"Remove {name}"))</c>, allocates nothing while it stays the same.
    /// </summary>
    public Element<TMsg> Label(ReadOnlySpan<char> label)
    {
        int start = _ui.CharCount;
        _ui.AppendChars(label);
        ref ElementDesc<TMsg> desc = ref Desc;
        desc.Label = null;
        desc.LabelStart = start;
        desc.LabelLength = label.Length;
        desc.LabelIsFallback = false;
        if (label.IsEmpty)
        {
            desc.Label = "";
        }

        return this;
    }

    /// <summary>
    /// Named by another element's text (ARIA <c>aria-labelledby</c>): a setting's title for its slider or
    /// switch. The nearest element with that id counts: the first inside this one's parent, else inside its
    /// grandparent, and so on, so each copy of a component finds its own. <see cref="Label"/> wins.
    /// </summary>
    public Element<TMsg> LabelledBy(int id)
    {
        Desc.LabelledBy = ElementIds.Of(id);
        return this;
    }

    /// <inheritdoc cref="LabelledBy(int)"/>
    public Element<TMsg> LabelledBy(string id)
    {
        Desc.LabelledBy = ElementIds.Of(id);
        return this;
    }

    /// <summary>
    /// Described by another element's text (ARIA <c>aria-describedby</c>): the hint under a field, the
    /// explanation beside a switch. Found as <see cref="LabelledBy(int)"/> finds its element.
    /// </summary>
    public Element<TMsg> DescribedBy(int id)
    {
        Desc.DescribedBy = ElementIds.Of(id);
        return this;
    }

    /// <inheritdoc cref="DescribedBy(int)"/>
    public Element<TMsg> DescribedBy(string id)
    {
        Desc.DescribedBy = ElementIds.Of(id);
        return this;
    }

    /// <summary>
    /// What a screen reader says after the name and role, for a hint that isn't on screen. Beats
    /// <see cref="DescribedBy(int)"/>; without either, a tooltip describes the element.
    /// </summary>
    public Element<TMsg> Description(string description)
    {
        Desc.Description = description;
        return this;
    }
}

/// <summary>
/// How element ids are stored: an int id and a string id never collide with each other or with positions.
/// </summary>
internal static class ElementIds
{
    public static long Of(int id) => (1L << 62) | (uint)id;

    public static long Of(long id) => (long)((3UL << 62) | ((ulong)id & 0x3FFF_FFFF_FFFF_FFFFUL));

    public static long Of(string id)
    {
        ulong hash = 14695981039346656037UL; // FNV-1a 64
        foreach (char character in id)
        { hash ^= character; hash *= 1099511628211UL; }

        return (long)((2UL << 62) | (hash & 0x3FFF_FFFF_FFFF_FFFFUL));
    }
}

/// <summary>Formats <c>ui.Text($"...")</c> directly into the <see cref="Ui{TMsg}"/> character arena.</summary>
[InterpolatedStringHandler]
public readonly ref struct UiTextHandler<TMsg> where TMsg : struct
{
    private readonly Ui<TMsg> _ui;
    private readonly IFormatProvider? _provider;
    internal readonly int Start;

    public UiTextHandler(int literalLength, int formattedCount, Ui<TMsg> ui)
    {
        _ui = ui;
        Start = ui.CharCount;
        ui.EnsureChars(literalLength + (formattedCount * 8));
    }

    public UiTextHandler(int literalLength, int formattedCount, Ui<TMsg> ui, IFormatProvider? provider)
        : this(literalLength, formattedCount, ui)
    {
        _provider = provider;
    }

    public UiTextHandler(int literalLength, int formattedCount, IUiHost<TMsg> host)
        : this(literalLength, formattedCount, host.CurrentUi)
    {
    }

    public UiTextHandler(int literalLength, int formattedCount, IUiHost<TMsg> host, IFormatProvider? provider)
        : this(literalLength, formattedCount, host.CurrentUi, provider)
    {
    }

    public readonly void AppendLiteral(string value) => _ui.AppendChars(value);
    public readonly void AppendFormatted(string? value) => _ui.AppendChars(value);
    public readonly void AppendFormatted(ReadOnlySpan<char> value) => _ui.AppendChars(value);
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public void AppendFormatted<T>(T value) => AppendFormatted(value, null);

    // AggressiveOptimization: the box-free `is ISpanFormattable` pattern relies on the optimising
    // compiler; tier-0 JIT code would box every value type (24 bytes each). NativeAOT is unaffected.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public readonly void AppendFormatted<T>(T value, string? format)
    {
        // Value types implementing ISpanFormattable (numbers, dates, ...) format without boxing.
        if (value is ISpanFormattable)
        {
            while (true)
            {
                if (((ISpanFormattable)value).TryFormat(_ui.FreeChars, out int written, format, _provider))
                {
                    _ui.CharCount += written;
                    return;
                }

                _ui.GrowChars();
            }
        }

        _ui.AppendChars(
            value is IFormattable formattable ? formattable.ToString(format, _provider) : value?.ToString());
    }
}
