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
    public bool HasHeldFill, HasHeldHoverFill; // the app's fills while KeepsSelection, given if it's turned off
    public ColorF HeldFill, HeldHoverFill;
    public int KeyTo;           // 1 + the element a Key() on this one names: a control's outer element, when it
                                // hands back its body
    public int LabelTo;         // 1 + the element that receives this element's accessible label on close
    public int CloseOuter;      // 1 + the outermost ancestor scope owned by this element and popped when it closes
    public Action<Ui<TMsg>, Element<TMsg>>? OnClose; // static finalizer invoked while this scope is still open
    public Action<Ui<TMsg>, Element<TMsg>>? OnCloseToo; // a second one, the page's on a control with its own: first
    public bool MainPart;       // MainPart(): stands for what it's in when that is focused or scrolled by its id
    public bool NamesParent;    // NamesParent(): its words name what it's in
    public bool NamedByParent;  // NamedByParent(): it has the name of what it's in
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
    public int Extras;              // the paint few elements have: index + 1 in Ui.Extras (0 = none)
    public SpringSpec Spring;
    public bool Animated;
    public bool Snap;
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
    public int VirtualDataCount;
    public float RowHeight;
    public int[]? HeaderRows;       // VirtualHeaders(): rows with a header above them, ascending
    public int HeaderCount;
    public float HeaderHeight;
    public int VirtualFirst;
    public int VirtualEnd;
    public bool Section;            // RowsNearView: its rows are keyed, described only near the view
    public long SectionPath;        // what the tree knows it by
    public int SectionStart, SectionCount; // its keys in Ui.SectionKeys
    public int SectionFirst, SectionEnd; // the rows described
    public float SectionAbove;      // the padding added for the rows above them
    public TextEditor? Editor;      // a TextField: the app's editor (text, caret, selection, composition)
    public bool ShowsPlaceholder;   // a TextField whose text is empty, showing its placeholder
    public bool Masked;             // a password's text: shown as dots, not copied
    public bool EscapeClears;       // a text field: Escape empties it before it leaves it
    public bool Spellcheck;         // a TextField or RichTextEditor whose words are checked
    public IReadOnlyList<StyledRun>? ColorRuns; // TextColors(): a field's coloured stretches
    public IReadOnlyList<TextMark>? TextMarks;  // TextMarks(): a field's stretches with a wavy line under them
    public IReadOnlyList<TextMatch>? TextMatches; // TextMatches(): what a search found in a field, highlighted
    public int CurrentMatch;                      // and which of them is the current one, -1 for none
    public int InkStart, InkCount;  // and their colours, in the pass's ink arena
    public bool LineNumbers;        // LineNumbers(): a multiline field numbers its lines in a gutter
    public bool NumbersTaken;       // the gutter is in the padding: met again, it isn't added twice
    public bool Overlay;            // a Popup: laid out against its anchor, painted above everything, unclipped
    public bool InWindow;           // OverWindow(): an overlay its pin places in the window, not beside an anchor
    public float WindowMargin;      // and how far from the window's edges
    public PopupPlacement Placement;
    public bool MatchAnchorWidth;
    public int AnchorVisual;        // explicit anchor (visual id); 0 = the parent
    public string? Tooltip;
    public ImageSource? TooltipImage;
    public float TooltipImageSize;
    public int OptionIndex;
    public Role Role;               // explicit or set by a control builder; None = worked out by the tree
    public bool Checked;            // a checkbox or switch that is on, a radio or tab that is selected
    public Roving Roving;           // a radio group or tab list: one Tab stop, arrows move within it
    public bool TabIndicator;       // a tab list's underline, placed by layout under the selected tab
    public bool Droplet;            // a tab list whose indicator is a droplet over the whole tab, not an underline
    public TabLook TabLook;         // a tab list's look, which its tabs take
    public bool AccentPill;         // a segmented control whose active pill uses AccentFill and OnAccent text
    public bool RingsFocus;         // draws the focus ring of a text field directly inside it
    public bool NoFocusRing;        // shows its focus some other way (a caret): no ring
    public Transition Transition;   // how it replaces the element with the same morph key
    public bool PressGoesOn;        // a press that closes a popup open over this one goes on to what it hit
    public bool IsDefault;          // Default(): the button Enter presses in its dialog
    public bool Invalid;            // Error(): a field whose value is wrong
    public bool Busy;               // Busy(): what it holds is still loading
    public bool RevealOnAppear;     // scrolled into view when it comes into a window already shown: a field's error
    public bool Scrim;              // a dialog's scrim: an overlay over the whole window
    public bool Modal;              // a dialog: an overlay centred in the window, holding the keyboard and pointer
    public float DialogTop;         // DialogTop(): a dialog this far from the window's top rather than in its middle
    public bool ControlPopup;       // ControlPopup(): the control round it opens and closes it
    public bool RingsForParent;     // RingsForParent(): shows the focus ring of the row it's in
    public bool RovingStart;        // RovingStart(): where Tab enters the group it's in
    public bool DismissOnScrim;     // DismissOnScrim(): a press on a dialog's scrim sends its OnDismiss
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
    public bool ReadOnly;           // ReadOnly(): no input, not dimmed, read as read-only
    public bool NoHit;              // HitTest(false): the pointer goes through it and its subtree to what's under
    public bool Sticky;             // Sticky(): held at its scroller's top while its parent shows
    public float StickyTop;         // Sticky(top:): held this far below the top, under another held element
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
    public bool IsParagraph;        // Paragraph(): its text is its spans' text, shaped and broken as one
    public long SpansVersion;       // Paragraph(StyledText, looks): the same text and looks as last render, which
    public bool SpansKept;          // the paragraph keeps the spans of, so none were given
    public bool GutterTaken;        // Scrollbars(gutter: true) is in the padding: met again, it isn't added twice
    public bool IsSpan;             // Span(): a styled run of the enclosing paragraph
    public TextDecoration Decoration;
    public sbyte Script;            // Superscript() 1, Subscript() -1: a span lifted or lowered, and smaller
    public int ColumnStart, ColumnCount; // a Grid's column tracks in the pass's track arena
    public int RowStart, RowCount;       // and its row tracks
    public bool Selectable;         // Selectable(): the text inside it can be selected and copied
    public DocumentPart Part;       // a text of several paragraphs (Control), or one of them (OptionIndex)
    public bool TellsClick;         // a click tells Control, an IClickTarget, OptionIndex before its message
    public byte Level;              // how deep it is, from 1: a heading, 1 to 6, a tree's row; 0 for none
    public object? Control;         // that control's state, or a Tag; Click holds its message
    public int LayoutVersion;       // Layout(): the state's as it was described with (a change re-lays it out)
    public int Handlers;            // its clicks, drops and other messages: index + 1 in Ui.Handlers (0 = none)
    public int Input;               // its input states and screen-reader values: index + 1 in Ui.Inputs (0 = none)
    public long DocumentShape;      // a document: what its blocks were described from (DocumentState.ShapeVersion)
}

/// <summary>
/// The messages an element delivers. Most elements have none, and these are 520 bytes of commands, so they're kept out
/// of <see cref="ElementDesc{TMsg}"/>, which is cleared and read for every element on every render.
/// </summary>
internal struct HandlerDesc<TMsg> where TMsg : struct
{
    public bool HasClick;           // OnClick(): not set for a control's own message, which Click holds too
    public bool HasDismiss;
    public bool HasChange;          // OnChange(): not set for a list's edges message, which Change holds too
    public bool HasContextMenu;
    public bool HasMiddleClick;
    public bool HasScrolled;
    public bool HasDrop;
    public bool HasResize;
    public bool HasMoved;
    public bool HasFileDrop;
    public bool HasSelectAll, HasCopy;
    public bool HasLinkMessage;
    public TMsg Click;
    public TMsg Dismiss;            // OnDismiss(): a popup's Escape or press outside
    public TMsg Change;             // OnChange(): a text field's text edited by the user
    public TMsg ContextMenu;        // OnContextMenu(): right click, Menu key, Shift+F10
    public TMsg MiddleClick;        // OnMiddleClick(): a press of the middle button
    public TMsg Scrolled;           // OnScroll(): a scroller's offset changed, however it moved
    public TMsg Drop;               // OnDrop(): an in-app drag released over it
    public TMsg Resize;             // OnResize(): its laid-out size changed
    public TMsg Moved;              // Virtualize(rows, edges, moved): the row at the top of its view changed
    public TMsg FileDrop;           // OnFileDrop(): files or text dropped from another app
    public TMsg SelectAll, Copy;    // OnSelectAll(), OnCopy(): Ctrl+A and Ctrl+C there go to the app
    public TMsg LinkMessage;        // a document's OnLink: Ctrl+K or Ctrl+click on a link
}

/// <summary>A keyboard shortcut bound with <see cref="Ui{TMsg}.Shortcut"/>, not tied to an element.</summary>
internal struct WindowShortcut<TMsg> where TMsg : struct
{
    public KeyChord Chord;
    public TMsg Message;
}

// A key an element binds with OnKey(key, message), and the element's next one (its index + 1; 0 for none).
internal struct KeyBinding<TMsg> where TMsg : struct
{
    public KeyChord Chord;
    public TMsg Message;
    public int Next;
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
/// <see cref="ScrollOffset"/> and <see cref="ViewportSize"/> for syncing overlays. A <c>foreach</c> walks them, and
/// allocates nothing: <c>foreach (int row in list.RowsOnScreen) { ... }</c>.
/// </summary>
public readonly record struct VirtualWindow(int First, int End, float ScrollOffset = 0, float ViewportSize = 0)
{
    /// <summary>The rows from <see cref="First"/> to <see cref="End"/> - 1, for a <c>foreach</c>.</summary>
    public Rows GetEnumerator() => new(First, End);

    /// <summary>Walks a <see cref="VirtualWindow"/>'s rows in order; a struct, so a <c>foreach</c> allocates nothing.
    /// </summary>
    public struct Rows
    {
        private readonly int _end;
        private int _row;

        internal Rows(int first, int end)
        {
            _row = first - 1;
            _end = end;
        }

        /// <summary>The row the walk is on.</summary>
        public readonly int Current => _row;

        /// <summary>Moves to the next row, false past the last.</summary>
        public bool MoveNext() => ++_row < _end;
    }
}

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

    // The rows near the view of a section with this path and these row keys, and how tall those above and below are.
    VirtualWindow SectionRows(long path, ReadOnlySpan<long> keys, float gap, float viewportGuess, out float above,
        out float below);
}

/// <summary>
/// Immediate-mode builder for a UI description. Each render pass rewrites the arena from scratch;
/// building allocates nothing once the arena has grown to the tree's size.
/// </summary>
/// <example>
/// <code>
/// using (ui.Row().Gap(8).Pad(12))
/// {
///     ui.Box().Size(24, 24).Fill(accent).Radius(6);
///     ui.Box().Grow().Height(24).Fill(track).OnClick(Msg.Toggle);
/// }
/// </code>
/// </example>
public sealed partial class Ui<TMsg> where TMsg : struct
{
    internal ElementDesc<TMsg>[] Items = new ElementDesc<TMsg>[256];
    private int _reached; // the most slots a pass has filled since they were last cleared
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
    internal KeyBinding<TMsg>[] KeyBindings = new KeyBinding<TMsg>[16];
    internal int KeyBindingCount;
    internal InputDesc<TMsg>[] Inputs = new InputDesc<TMsg>[16];
    internal int InputCount;
    internal HandlerDesc<TMsg>[] Handlers = new HandlerDesc<TMsg>[16];
    internal int HandlerCount;
    private int _reachedHandlers; // the most handler slots filled since they were last cleared

    // The element's messages, a slot made on first use. Hold the reference no longer than the setting of them: another
    // element's first may move the slots.
    internal ref HandlerDesc<TMsg> HandlersOf(int index)
    {
        ref ElementDesc<TMsg> desc = ref Items[index];
        if (desc.Handlers == 0)
        {
            if (HandlerCount == Handlers.Length)
            {
                Array.Resize(ref Handlers, HandlerCount * 2);
            }

            Handlers[HandlerCount] = default;
            desc.Handlers = ++HandlerCount;
        }

        return ref Handlers[desc.Handlers - 1];
    }

    internal PaintExtras[] Extras = new PaintExtras[16];
    internal int ExtrasCount;

    // A text field made in its open box (MainPart) takes what the box was given for it before there was a field: an
    // error, an OnChange. What the box is given later goes to the field as it is set.
    internal void TakeFromBox(int field)
    {
        int box = _stack[_depth - 1];
        if (Items[box].Invalid)
        {
            Items[field].Invalid = true;
            Items[field].Description = Items[box].Description;
        }

        if (Items[box].Handlers > 0 && HandlersOf(box) is { HasChange: true, Change: var change })
        {
            ref HandlerDesc<TMsg> handlers = ref HandlersOf(field);
            handlers.Change = change;
            handlers.HasChange = true;
        }
    }

    // The element's rarer paint, a slot made on first use: held no longer than HandlersOf's.
    internal ref PaintExtras ExtrasOf(int index)
    {
        ref ElementDesc<TMsg> desc = ref Items[index];
        if (desc.Extras == 0)
        {
            if (ExtrasCount == Extras.Length)
            {
                Array.Resize(ref Extras, ExtrasCount * 2);
            }

            Extras[ExtrasCount] = default;
            desc.Extras = ++ExtrasCount;
        }

        return ref Extras[desc.Extras - 1];
    }

    // The message of the element's click, or of the control it is, without making it a slot.
    private TMsg ClickOf(int index)
    {
        int slot = Items[index].Handlers;
        return slot > 0 ? Handlers[slot - 1].Click : default;
    }

    // The element's input slot, made on first use.
    // The next part of the nearest control open, for ClickPart().
    internal int NextPartNumber()
    {
        for (int i = _depth - 1; i >= 0; i--)
        {
            int around = _stack[i];
            if (Items[around].Input == 0)
            {
                continue;
            }

            ref InputDesc<TMsg> input = ref InputOf(around);
            if (input.Control != null || input.ControlKind != null)
            {
                return input.PartsMade++;
            }
        }

        throw new InvalidOperationException("ClickPart() numbers the parts of a control: it goes in a Control.");
    }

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
    // PlaceAtOnce(): panes change size under the pointer, as a window's edge dragged does.
    internal bool Resizing;

    /// <summary>
    /// What this render moves or resizes is there at once, with no springs: for a layout that follows the pointer, as
    /// panes do while the divider between them is dragged.
    /// </summary>
    public void PlaceAtOnce() => Resizing = true;

    internal void Reset(float width, float height)
    {
        Width = width;
        Height = height;
        Resizing = false;
        // Slots the last pass didn't reach still hold what a longer one before it described (an icon's path, a
        // text, an editor): cleared, so what's no longer shown can be collected.
        // (a trim at rest may have made the slots fewer since)
        int reached = Math.Min(_reached, Items.Length);
        if (reached > Count)
        {
            Array.Clear(Items, Count, reached - Count);
        }

        _reached = Count;
        Count = 0;
        CharCount = 0;
        InkCount = 0;
        TrackCount = 0;
        ShortcutCount = 0;
        KeyBindingCount = 0;
        ContainerAnswers = 0;
        ContainerQueries = 0;
        _sectionKeyCount = 0;
        HasFileDrag = false;
        WindowTitleText = null;
        ResetTimers();
        InputCount = 0;
        ExtrasCount = 0;
        _reachedHandlers = Math.Max(_reachedHandlers, HandlerCount);
        HandlerCount = 0;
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
            throw new InvalidOperationException($"Unbalanced Open/Dispose: {_depth - 1} element(s) left open.");
        }

        ReadableText(_stack[0], Theme.Background);
        // Slots the last render filled past this one's hold commands, and what those were made on: cleared, so what's
        // no longer shown can be collected.
        if (_reachedHandlers > HandlerCount)
        {
            Array.Clear(Handlers, HandlerCount, _reachedHandlers - HandlerCount);
        }

        _reachedHandlers = HandlerCount;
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
    /// <remarks>Use a <c>Row()</c> or <c>Column()</c> in a <c>using</c> block for a box that holds children.</remarks>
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

    /// <summary>
    /// A shortcut's keys as the theme draws them: "Ctrl+Shift+P" in muted text, or with <see cref="Theme.KeyCaps"/> a
    /// cap each. For a list of an app's shortcuts; menus, the command palette and tooltips draw theirs with it.
    /// </summary>
    private Element<TMsg> ShortcutKeysCore(
        KeyChord chord,
        [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") =>
        ShortcutKeysOf(chord, Theme.MutedText, Theme.Well, callerFile, callerLine, callerMember);

    // The keys in a text colour and, as caps, on a fill: a tooltip's are its own colours.
    private Element<TMsg> ShortcutKeysOf(
        KeyChord chord, ColorF text, ColorF capFill, string callerFile = "", int callerLine = 0,
        string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        Element<TMsg> keys = BoxCore().Direction(Axis.Row).Gap(3).AlignItems(Align.Center).Decorative();
        if (chord.IsNone)
        {
            return keys;
        }

        Span<char> name = stackalloc char[32];
        using (Open(keys))
        {
            if (!Theme.KeyCaps)
            {
                Text(name[..chord.Format(name)]).Id(0).TextColor(text);
                return keys;
            }

            int cap = 0;
            foreach (KeyModifiers modifier in (ReadOnlySpan<KeyModifiers>)
                [KeyModifiers.Ctrl, KeyModifiers.Alt, KeyModifiers.Shift, KeyModifiers.Meta])
            {
                if ((chord.Modifiers & modifier) != 0)
                {
                    KeyCap(ModifierName(modifier), cap++, text, capFill);
                }
            }

            KeyCap(name[..new KeyChord(chord.Key).Format(name)], cap, text, capFill);
        }

        return keys;
    }

    private void KeyCap(ReadOnlySpan<char> key, int cap, ColorF text, ColorF fill)
    {
        using (Open(BoxCore().Id(cap + 1).Height(20).MinWidth(20).PadX(5).Radius(4).Fill(fill)
            .Border(1, Theme.Border.WithAlpha(Theme.Border.A * 0.6f))
            .AlignItems(Align.Center).Justify(Justify.Center)))
        {
            Text(key).FontSize(Theme.CaptionSize).TextColor(text);
        }
    }

    private static string ModifierName(KeyModifiers modifier) => modifier switch
    {
        KeyModifiers.Ctrl => "Ctrl",
        KeyModifiers.Alt => "Alt",
        KeyModifiers.Shift => "Shift",
        _ => "Super",
    };

    /// <summary>A 1 px vertical decorative divider filled with <see cref="Theme.Border"/>.</summary>
    private Element<TMsg> VDividerCore(
        [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        return BoxCore().Decorative().Width(1).FillHeight().Fill(Theme.Border);
    }

    /// <summary>A horizontal container.</summary>
    private Element<TMsg> RowCore(
        [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        return BoxCore().Direction(Axis.Row);
    }

    /// <summary>A vertical container.</summary>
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
    /// using (ui.Grid().Columns(Track.Px(120), Track.Fr(1)).Gap(8))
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

    /// <summary>
    /// Whether what is being described sits on glass: a control there shows its selection as a droplet.
    /// </summary>
    public bool IsOnGlass()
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

    internal void MoveAfter(int moved, int sibling)
    {
        if (moved == sibling || Items[sibling].NextSibling == moved)
        {
            return;
        }

        ref ElementDesc<TMsg> parent = ref Items[_stack[_depth - 1]];
        int before = -1;
        for (int child = parent.FirstChild; child >= 0 && child != moved; child = Items[child].NextSibling)
        {
            before = child;
        }

        if (before < 0 && parent.FirstChild != moved)
        {
            throw new InvalidOperationException("MoveAfter() orders the children of the element that is open.");
        }

        int after = Items[moved].NextSibling;
        if (before >= 0)
        {
            Items[before].NextSibling = after;
        }
        else
        {
            parent.FirstChild = after;
        }

        if (after < 0)
        {
            parent.LastChild = before;
        }

        Items[moved].NextSibling = Items[sibling].NextSibling;
        Items[sibling].NextSibling = moved;
        if (parent.LastChild == sibling)
        {
            parent.LastChild = moved;
        }
    }

    /// <summary>
    /// What the innermost open container is, for a control that adapts to the one it is described in (a tab in a
    /// sidebar, the first segment adding the track's pill).
    /// </summary>
    public OpenContainer Parent
    {
        get
        {
            if (_depth == 0)
            {
                return default;
            }

            ref ElementDesc<TMsg> parent = ref Items[_stack[_depth - 1]];
            float? fixedHeight = parent.Layout.Height.Kind == SizeKind.Fixed ? parent.Layout.Height.Value : null;
            return new OpenContainer(
                parent.Roving, parent.Layout.Direction, parent.ChildCount, parent.TabLook, parent.AccentPill,
                fixedHeight, parent.Control);
        }
    }

    /// <summary>Notification message attached to the innermost open container, if any.</summary>
    public TMsg ParentClick => _depth > 0 ? ClickOf(_stack[_depth - 1]) : default;

    /// <summary>Room each end of a droplet tab list leaves for the droplet to overshoot (logical px).</summary>
    public const float DropletRoom = 10;

    /// <summary>
    /// A selection indicator of glass: a lens over the control that slides, stretching, to the selected part and
    /// lands with a wobble. Placed by layout like a tab underline once marked with
    /// <see cref="Element{TMsg}.SelectionIndicator"/>; with reduced transparency it is a raised pill.
    /// </summary>
    public Element<TMsg> SelectionDroplet(float radius)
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

    /// <summary>
    /// Makes <paramref name="knob"/> glass under its solid fill: held, the fill clears and it swells into a droplet
    /// the track shows through, bent at its rim, and let go it settles back with a wobble. Opaque, it draws as a
    /// plain fill and costs no backdrop. The knob keeps its own shadow.
    /// </summary>
    public Element<TMsg> Droplet(Element<TMsg> knob, bool held)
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

    // Dialogs --------------------------------------------------------------------------------------

    /// <summary>
    /// A dialog: a card centred in the window over a scrim that covers the rest. It is modal: presses on the scrim
    /// go nowhere, and the keyboard stays inside it. Escape sends its <c>OnDismiss</c>. Opening it focuses its first
    /// single-line text field, or else its <c>Default()</c> button, or else its first focusable element; Enter presses
    /// the default button; closing it gives the focus back. A <c>DialogTitle</c> inside it names it, or else a
    /// <c>Label</c> or <c>LabelledBy</c>.
    /// Describe it while it is open, anywhere:
    /// <c>using (ui.Dialog().OnDismiss(Msg.Cancel).Label("Rename")) { ... }</c>.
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

        Element<TMsg> card = ColumnCore().Gap(12).Pad(20).MinWidth(320).MaxWidth(480).Radius(12)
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

    public const string DialogTitleKey = "gpu-cs.dialog.title";
    public const string DialogTextKey = "gpu-cs.dialog.text";

    /// <summary>Alpha multiplier used for placeholder text inside fields and rich editors.</summary>
    public const float PlaceholderAlpha = ElementTree<TMsg>.PlaceholderAlpha;

    private static readonly VectorPath ChevronDownIcon =
        VectorPath.Parse("M7 10l5 5 5-5").WithStroke(2, LineCap.Round, LineJoin.Round);

    /// <summary>
    /// A popup anchored to the element it is described in (its parent): painted above everything,
    /// not clipped by scroll containers, opened beside the anchor on <paramref name="placement"/>'s
    /// side and flipped or shifted to stay in the window. Above/below popups are at least as wide as
    /// the anchor. Describe it only while it is open; add <c>OnDismiss</c> to have a press outside it,
    /// or Escape, close it.
    /// </summary>
    /// <example>
    /// <code>
    /// using (ui.Row().Pad(8).OnClick(Msg.Open))
    /// {
    ///     ui.Text(choices[selected]);
    ///     if (open)
    ///         using (ui.Popup().OnDismiss(Msg.Close))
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
    internal void TooltipBubble(string? text, ImageSource? image, float imageSize, int anchorVisualId, Vector2 pointer,
        KeyChord keys = default)
    {
        Element<TMsg> element = PopupCore(PopupPlacement.Below).Id(TooltipKey).MaxWidth(320).PadX(8).PadY(5).Radius(6)
            .Fill(Theme.Tooltip).Border(0, default);
        ref ElementDesc<TMsg> desc = ref Items[element.Index];
        desc.AnchorVisual = anchorVisualId;
        desc.MatchAnchorWidth = false;
        desc.HasPointer = true;
        desc.Pointer = pointer;
        desc.Role = Role.Tooltip;
        using (Open(element))
        {
            if (image != null)
            {
                TooltipPicture(image, imageSize, text != null);
            }

            // The keys of the element's Shortcut after what it does, as a desktop's tooltips name them.
            if (text != null && keys.IsNone)
            {
                Text(text).FontSize(Theme.FontSize - 1).TextColor(Theme.TooltipText).Wrap();
            }
            else if (text != null)
            {
                using (Open(BoxCore().Direction(Axis.Row).Gap(8).AlignItems(Align.Center)))
                {
                    Text(text).FontSize(Theme.FontSize - 1).TextColor(Theme.TooltipText).Wrap().Shrink();
                    ShortcutKeysOf(keys, Theme.TooltipText, Theme.TooltipText.WithAlpha(0.12f));
                }
            }
        }
    }

    internal const string TooltipKey = "gpu-cs.tooltip";

    // A tooltip's picture, fitted in a square of `size` with its aspect kept (the square itself until it has loaded),
    // over the caption if there is one.
    private void TooltipPicture(ImageSource image, float size, bool captioned)
    {
        Vector2 natural = image.Size;
        float width = size;
        float height = size;
        if (natural.X > 0 && natural.Y > 0)
        {
            float scale = MathF.Min(size / natural.X, size / natural.Y);
            width = MathF.Round(natural.X * scale);
            height = MathF.Round(natural.Y * scale);
        }

        Element<TMsg> picture = ImageCore(image).Size(width, height).Fit(ImageFit.Contain).Radius(4)
            .Role(Role.Decoration);
        if (captioned)
        {
            picture.Margin(new Edges(Top: 3, Bottom: 4));
        }
        else
        {
            picture.Margin(new Edges(Top: 3, Bottom: 3));
        }
    }

    /// <summary>
    /// The mark where the middle button went down to scroll, <paramref name="origin"/>: a disc with arrows along the
    /// axes it scrolls, which the pointer goes through. <c>UiApp</c> adds it at the root after <c>Render</c> while the
    /// middle button scrolls.
    /// </summary>
    internal void MiddleScrollMark(Vector2 origin, ScrollMode axes)
    {
        const float Size = 32;
        VectorPath arrows = axes switch
        {
            ScrollMode.Vertical => MiddleScrollArrows.Vertical,
            ScrollMode.Horizontal => MiddleScrollArrows.Horizontal,
            _ => MiddleScrollArrows.Both,
        };
        Element<TMsg> element = PopupCore().Id(MiddleScrollKey).At(origin.X - (Size / 2), origin.Y - (Size / 2))
            .Size(Size, Size).Pad(4).Radius(Size / 2).Fill(Theme.RaisedSurface).Border(1, Theme.Border).HitTest(false);
        Items[element.Index].Role = Role.Decoration;
        using (Open(element))
        {
            IconCore(arrows).Size(Size - 10, Size - 10).TextColor(Theme.Text).Role(Role.Decoration).HitTest(false);
        }
    }

    internal const string MiddleScrollKey = "gpu-cs.middle-scroll";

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
    /// allocates nothing where <c>$"..."</c> alone makes a string every render. The span holds until the next render,
    /// so a helper can return it: <c>ReadOnlySpan&lt;char&gt; Activity() =&gt; Format($"{shells} shells");</c>
    /// </summary>
    public ReadOnlySpan<char> Format([InterpolatedStringHandlerArgument("")] scoped ref UiTextHandler<TMsg> text)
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
        IFormatProvider? provider,
        [InterpolatedStringHandlerArgument("", "provider")] scoped ref UiTextHandler<TMsg> text)
        => Chars.AsSpan(text.Start, CharCount - text.Start);

    /// <summary>
    /// A paragraph of styled runs, open as it's made: describe its text in its <c>using</c> as
    /// <see cref="Span(string)"/>s.
    /// The spans are shaped, ordered and broken into lines as one text, with their baselines lined up; each is its own
    /// element, so its colour animates and, with <c>OnClick</c>, it is an inline link. Spans start with the paragraph's
    /// font, size and colour.
    /// </summary>
    /// <example>
    /// <code>
    /// using (ui.Paragraph().Wrap())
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

    // TextColors(): the colours of this pass's fields' runs, each field's a stretch of them.
    internal ColorF[] Inks = new ColorF[16];
    internal int InkCount;

    internal void AddInks(ReadOnlySpan<ColorF> colors)
    {
        if (InkCount + colors.Length > Inks.Length)
        {
            Array.Resize(ref Inks, Math.Max(InkCount + colors.Length, Inks.Length * 2));
        }

        colors.CopyTo(Inks.AsSpan(InkCount));
        InkCount += colors.Length;
    }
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
        // A container opens as it's made; Open on it again after its settings were chained takes the key and the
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

    // Caps the caller's virtual window to VirtualDataCount when a composite control reserves trailing virtual rows
    // (such as a loading row added on close).
    private static VirtualWindow AppRows(ref ElementDesc<TMsg> desc, VirtualWindow window)
    {
        if (desc.VirtualDataCount >= desc.VirtualCount)
        {
            return window;
        }

        int end = Math.Min(window.End, desc.VirtualDataCount);
        return new VirtualWindow(Math.Min(window.First, end), end, window.ScrollOffset, window.ViewportSize);
    }

    // The rows on screen of a virtual list that is the open element: worked out as Push does, with the key and the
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

    /// <summary>
    /// Opens <paramref name="element"/>, one that doesn't open as it's made (a button, a part a component built in
    /// steps), so what follows in the <c>using</c> round it goes in it.
    /// </summary>
    [Opens]
    public Container<TMsg> Open(Element<TMsg> element)
    {
        Push(element.Index);
        return new Container<TMsg>(element);
    }

    /// <summary>Closes <paramref name="element"/> after it was explicitly opened with <see cref="Open"/>.</summary>
    public void Close(Element<TMsg> element) => Close(element.Index);

    /// <summary>Replaces characters in-place in an element's copied text buffer without allocating.</summary>
    public void ReplaceTextChars(Element<TMsg> element, char from, char to)
    {
        ref ElementDesc<TMsg> desc = ref Items[element.Index];
        if (desc.TextLength > 0)
        {
            Chars.AsSpan(desc.TextStart, desc.TextLength).Replace(from, to);
        }
    }

    // The end of a using round an element: closes it, which must be the one open.
    internal void Close(int index)
    {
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
        int outer = PopOne();
        if (outer < 0)
        {
            return;
        }

        if (!IsOpen(outer))
        {
            throw new InvalidOperationException("Outer scope declared by ClosesOuter is not open.");
        }

        while (_depth > 1)
        {
            int closed = _stack[_depth - 1];
            PopOne();
            if (closed == outer)
            {
                break;
            }
        }
    }

    private int PopOne()
    {
        FlushStyledSpans();
        if (_depth <= 1)
        {
            throw new InvalidOperationException("Scope disposed more times than opened.");
        }

        int top = _stack[_depth - 1];
        if (Items[top].OnCloseToo is { } onCloseToo)
        {
            onCloseToo(this, new Element<TMsg>(this, top));
        }

        if (Items[top].OnClose is { } onClose)
        {
            onClose(this, new Element<TMsg>(this, top));
        }

        int labelTarget = Items[top].LabelTo - 1;
        if (labelTarget >= 0)
        {
            ref ElementDesc<TMsg> closed = ref Items[top];
            ref ElementDesc<TMsg> outer = ref Items[labelTarget];
            if ((closed.Label != null || closed.LabelLength > 0) && outer.Label == null && outer.LabelLength == 0)
            {
                outer.Label = closed.Label;
                (outer.LabelStart, outer.LabelLength) = (closed.LabelStart, closed.LabelLength);
                outer.LabelIsFallback = closed.LabelIsFallback;
                closed.Label = null;
                closed.LabelLength = 0;
            }
        }

        int closeOuter = Items[top].CloseOuter - 1;
        _depth--;

        ref ElementDesc<TMsg> desc = ref Items[top];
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

        return closeOuter;
    }
}

/// <summary>
/// An element being described this render: a leaf (<c>Text(...)</c>, <c>Button(...)</c>) or a container's settings.
/// A container (<c>Row()</c>, <c>Card()</c>) is a <see cref="Container{TMsg}"/>, open as it's made and closed at the
/// end of the <c>using</c> round it; an element doesn't open, so it goes in no <c>using</c>.
/// </summary>
public readonly partial struct Element<TMsg> where TMsg : struct
{
    private readonly Ui<TMsg> _ui;

    internal Element(Ui<TMsg> ui, int index)
    {
        _ui = ui;
        Index = index;
    }

    private ref ElementDesc<TMsg> Desc => ref _ui.Items[Index];

    private ref HandlerDesc<TMsg> Handlers => ref _ui.HandlersOf(Index);

    private ref PaintExtras Extras => ref _ui.ExtrasOf(Index);
    internal int Index { get; }
    internal Ui<TMsg> Owner => _ui;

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

    /// <summary>Gives the element a stable identity across renders.</summary>
    public Element<TMsg> Id(ElementId id) => SetId(id.Value);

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
        Desc.Layout.GrowFromZero = false;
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

    /// <summary>
    /// Padding on every side; <c>PadX</c>, <c>PadY</c>, <c>PadTop</c> and the rest then change only their own:
    /// <c>.PadX(12).PadY(8)</c>, <c>.Pad(12).PadTop(16)</c>.
    /// </summary>
    public Element<TMsg> Pad(float all)
    {
        Desc.Layout.Padding = Edges.All(all);
        return this;
    }

    /// <summary>Padding on each side as given, one side alone with <c>new Edges(Top: 8)</c>.</summary>
    public Element<TMsg> Pad(Edges padding)
    {
        Desc.Layout.Padding = padding;
        return this;
    }

    /// <summary>
    /// More padding on top of what it has: a control lines up what the page put in it, as it closes (<c>OnClose</c>).
    /// </summary>
    public Element<TMsg> PadMore(Edges more)
    {
        Edges padding = Desc.Layout.Padding;
        Desc.Layout.Padding = new Edges(
            padding.Left + more.Left,
            padding.Top + more.Top,
            padding.Right + more.Right,
            padding.Bottom + more.Bottom);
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

    /// <summary>
    /// Keeps this element at its content's width in a column that stretches its children, at the column's start, as
    /// a button is made; <c>FillWidth()</c> or <c>SelfStretch()</c> stretches it again.
    /// </summary>
    public Element<TMsg> NaturalWidth()
    {
        Desc.Layout.NaturalWidth = true;
        return this;
    }

    /// <summary>
    /// Centres what's inside, both ways: a container's children, or the text of a <c>Text</c>, as
    /// <c>TextAlign(TextAlign.Center)</c>. The element itself stays where its parent puts it; <c>SelfCenter()</c>
    /// centres that.
    /// </summary>
    public Element<TMsg> Center()
    {
        TextDesc.Text.Align = GpuCs.Text.TextAlign.Center;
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
            Desc.HeldFill = color;
            Desc.HasHeldFill = true;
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
        Extras.FeedbackSpring = spring;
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
            Desc.HeldHoverFill = color;
            Desc.HasHeldHoverFill = true;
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
        Extras.HoverTextColor = color;
        Desc.Paint.HasHoverTextColor = true;
        // An icon button's label and icon change with the button, the pointer over either being over it.
        foreach (int part in (ReadOnlySpan<int>)[Desc.TextTo, Desc.IconTo])
        {
            if (part != 0)
            {
                ref PaintStyle paint = ref _ui.Items[part - 1].Paint;
                _ui.ExtrasOf(part - 1).HoverTextColor = color;
                paint.HasHoverTextColor = true;
                paint.SharesHover = true;
            }
        }

        return this;
    }

    /// <summary>The text's colour while the element is pressed, in place of <see cref="HoverTextColor"/>.</summary>
    public Element<TMsg> PressedTextColor(ColorF color)
    {
        Extras.PressedTextColor = color;
        Desc.Paint.HasPressedTextColor = true;
        foreach (int part in (ReadOnlySpan<int>)[Desc.TextTo, Desc.IconTo])
        {
            if (part != 0)
            {
                ref PaintStyle paint = ref _ui.Items[part - 1].Paint;
                _ui.ExtrasOf(part - 1).PressedTextColor = color;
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
        Extras.HoverBorderColor = color;
        Extras.HoverBorderWidth = width;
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
        Extras.DragOverFill = color;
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
        Extras.DragOverBorderSides = SidesOf(outline.Widths);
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
        Extras.HoverBorderSides = SidesOf(outline.Widths);
        Desc.Paint.HasHoverBorderSides = true;
        return this;
    }

    /// <summary>The border while a drag is over this drop target, its width and colour.</summary>
    public Element<TMsg> DragOverBorder(float width, ColorF color)
    {
        Extras.DragOverBorderColor = color;
        Extras.DragOverBorderWidth = width;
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
            Extras.Glass = style;
            Extras.GlassText = _ui.Theme.Text;
        }

        if (Desc.Paint.Shadow.IsNone)
        {
            Desc.Paint.Shadow = style.Shadow;
        }

        return this;
    }

    /// <summary>
    /// Where Tab enters the group of items it's in (<see cref="RovingFocus"/>), in place of the selected item or the
    /// first: the day the keyboard was on in a calendar.
    /// </summary>
    public Element<TMsg> RovingStart(bool starts = true)
    {
        Desc.RovingStart = starts;
        return this;
    }

    /// <summary>Configures roving-tabindex arrow-key navigation across this container's items.</summary>
    public Element<TMsg> RovingFocus(Roving kind)
    {
        Desc.Roving = kind;
        return this;
    }

    /// <summary>
    /// Marks this element as its container's selection indicator: layout places it under (or, on a droplet tab
    /// list or segmented track, over) the selected item and it springs from one to the next. It takes no room
    /// among its siblings. Make it the container's first child.
    /// </summary>
    public Element<TMsg> SelectionIndicator(bool indicator = true)
    {
        Desc.TabIndicator = indicator;
        return this;
    }

    /// <summary>
    /// On a tab list: how it and its tabs look. A droplet's selection indicator covers the whole selected tab, as a
    /// segmented control's pill does, rather than underlining it.
    /// </summary>
    public Element<TMsg> TabList(TabLook look)
    {
        Desc.TabLook = look;
        Desc.Droplet = look == GpuCs.UI.TabLook.Droplet;
        return this;
    }

    /// <summary>Controls whether a popup matches its anchor's width.</summary>
    public Element<TMsg> MatchAnchorWidth(bool match = true)
    {
        Desc.MatchAnchorWidth = match;
        return this;
    }

    /// <summary>Marks a custom-frame caption button's window action (minimize, maximize, close, menu).</summary>
    public Element<TMsg> WindowCaption(WindowPart part)
    {
        Desc.WindowPart = part;
        return this;
    }

    /// <summary>
    /// A click on this tells <paramref name="target"/> <paramref name="part"/> before its message is sent, for a
    /// message that many elements share: which link of a text it was. It takes the place of a <see cref="Tag"/>.
    /// </summary>
    public Element<TMsg> TellsClick(IClickTarget target, int part = 0)
    {
        ref ElementDesc<TMsg> desc = ref Desc;
        desc.TellsClick = true;
        desc.Control = target;
        desc.OptionIndex = part;
        return this;
    }

    /// <summary>
    /// An object a control puts on an element of its own to know it by while the window is described: read back from
    /// the element (<see cref="TagObject"/>) or, by what is made in it, from <see cref="Ui{TMsg}.Parent"/>.
    /// </summary>
    public Element<TMsg> Tag(object? tag)
    {
        Desc.Control = tag;
        return this;
    }

    /// <summary>Whether it has a name of its own: <c>Label</c>, not a field's placeholder.</summary>
    public bool HasLabel => (Desc.Label != null || Desc.LabelLength != 0) && !Desc.LabelIsFallback;

    /// <summary>Whether it has been given a <c>Description</c>.</summary>
    public bool HasDescription => Desc.Description != null;

    /// <summary>
    /// Scrolled into view when it first appears in a window already shown: a message about a field, put under it.
    /// </summary>
    public Element<TMsg> RevealOnAppear()
    {
        Desc.RevealOnAppear = true;
        return this;
    }

    /// <summary>
    /// For a <c>TextField</c>: Escape empties it, an edit its <c>OnChange</c> hears, and leaves it only when there is
    /// nothing to clear. A key the page binds to Escape comes first.
    /// </summary>
    public Element<TMsg> EscapeClears()
    {
        Desc.EscapeClears = true;
        return this;
    }

    /// <summary>
    /// This element stands for the control it is directly in: focusing or scrolling to the control by its id goes to
    /// this, as an expander's header. A <c>TextField</c> that does makes what it's in its box: the box has the focus
    /// ring, its name is the field's, and its <c>OnChange</c>, <c>OnKey</c> and <c>Error</c> are the field's too.
    /// </summary>
    public Element<TMsg> MainPart()
    {
        ref ElementDesc<TMsg> desc = ref Desc;
        desc.MainPart = true;
        if (desc.Editor != null)
        {
            _ui.TakeFromBox(Index);
        }

        return this;
    }

    /// <summary>
    /// The words in this element name the one it is directly in to a screen reader, unless that has a name of its own.
    /// </summary>
    public Element<TMsg> NamesParent()
    {
        Desc.NamesParent = true;
        return this;
    }

    /// <summary>
    /// A screen reader calls this element what it calls the one it is directly in, unless it has a name of its own: the
    /// divider of a named split.
    /// </summary>
    public Element<TMsg> NamedByParent()
    {
        Desc.NamedByParent = true;
        return this;
    }

    /// <summary>Grows as <c>Grow()</c>, unless the element was given a width or a share of the room already.</summary>
    public Element<TMsg> GrowUnlessSized()
    {
        ref LayoutStyle layout = ref Desc.Layout;
        if (layout.Grow == 0 && layout.Width.Kind == SizeKind.Auto)
        {
            layout.Grow = 1;
            layout.Shrink = true;
        }

        return this;
    }

    /// <summary>Masks a text field's characters as dots (for password inputs).</summary>
    public Element<TMsg> Masked(bool masked = true)
    {
        ref ElementDesc<TMsg> desc = ref Desc;
        desc.Masked = masked;
        if (masked && !desc.ShowsPlaceholder && desc.TextLength > 0)
        {
            _ui.Chars.AsSpan(desc.TextStart, desc.TextLength).Fill('\u2022');
        }

        return this;
    }

    /// <summary>
    /// Lays out what the element holds with a layout of the app's own: <paramref name="layout"/> says where each child
    /// goes. Keep one per element.
    /// </summary>
    public Element<TMsg> Layout(LayoutState layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        In.Layout = layout;
        Desc.LayoutVersion = layout.Version;
        return this;
    }

    /// <summary>
    /// How deep the element is in what it belongs to, from 1, as a screen reader says it: a tree's row, a nested
    /// reply. A heading's is its <see cref="HeadingLevel"/>.
    /// </summary>
    public Element<TMsg> Level(int level)
    {
        Desc.Level = (byte)Math.Clamp(level, 1, byte.MaxValue);
        return this;
    }

    /// <summary>
    /// Makes the element a heading at a level, 1 to 6, as HTML's <c>h1</c> to <c>h6</c>: a screen reader names the
    /// level and moves between headings by it. Text with no role of its own becomes <see cref="Role.Heading"/>.
    /// </summary>
    public Element<TMsg> HeadingLevel(byte level)
    {
        Desc.Level = level;
        if (Desc.Role == UI.Role.None)
        {
            Desc.Role = UI.Role.Heading;
        }

        return this;
    }

    /// <summary>Sets underline or strikethrough text decoration on a text or span element.</summary>
    public Element<TMsg> Decoration(TextDecoration decoration)
    {
        Desc.Decoration = decoration;
        return this;
    }

    /// <summary>Marks a text element or paragraph as showing placeholder text.</summary>
    public Element<TMsg> Placeholder(bool showsPlaceholder = true)
    {
        Desc.ShowsPlaceholder = showsPlaceholder;
        return this;
    }

    /// <summary>
    /// Sets a fallback accessible label that an explicit <c>Label</c> or <c>LabelledBy</c> overrides.
    /// </summary>
    public Element<TMsg> FallbackLabel(string? label)
    {
        ref ElementDesc<TMsg> desc = ref Desc;
        desc.Label = label;
        desc.LabelIsFallback = true;
        return this;
    }

    /// <summary>
    /// Edits <paramref name="document"/>, a text of several paragraphs: the column that holds them, each a paragraph
    /// with <see cref="ShowsBlock"/>. <paramref name="changed"/> is sent as the text, the caret or the selection
    /// changes.
    /// </summary>
    public Element<TMsg> Edits(DocumentState document, TMsg changed)
    {
        ref ElementDesc<TMsg> desc = ref Desc;
        desc.Part = DocumentPart.Document;
        desc.Control = document;
        desc.DocumentShape = document.ShapeVersion;
        Handlers.Click = changed;
        return this;
    }

    /// <summary>
    /// For the element that <see cref="Edits"/> a document with links: sent when one is followed (Ctrl+click, or a
    /// screen reader's press), and when the document asks for it, as a key that edits a link does.
    /// </summary>
    public Element<TMsg> OnLink(TMsg link)
    {
        ref HandlerDesc<TMsg> handlers = ref Handlers;
        handlers.LinkMessage = link;
        handlers.HasLinkMessage = true;
        return this;
    }

    /// <summary>
    /// This paragraph shows block <paramref name="block"/> of the document the element around it
    /// <see cref="Edits"/>: its text, with the composition at the caret, or its <see cref="Placeholder"/>.
    /// </summary>
    public Element<TMsg> ShowsBlock(int block)
    {
        ref ElementDesc<TMsg> desc = ref Desc;
        desc.Part = DocumentPart.Block;
        desc.OptionIndex = block;
        return this;
    }

    /// <summary>Excludes this element and its subtree from hit-testing, focus and the semantic tree.</summary>
    public Element<TMsg> Inert(bool inert = true)
    {
        Desc.Inert = inert;
        return this;
    }

    /// <summary>Marks this element as an overlay layered above normal document flow.</summary>
    public Element<TMsg> Overlay(bool overlay = true)
    {
        Desc.Overlay = overlay;
        return this;
    }

    /// <summary>
    /// Lays the element over the whole window's content rather than beside what it's in, where its <c>Pin</c> says:
    /// <c>.OverWindow(16).Pin(Align.End, Align.End)</c> is the bottom right corner, 16 px from both edges. It is kept
    /// inside the window, and what's pressed beside it goes to what is under.
    /// </summary>
    public Element<TMsg> OverWindow(float margin = 0)
    {
        ref ElementDesc<TMsg> desc = ref Desc;
        desc.Overlay = true;
        desc.InWindow = true;
        desc.WindowMargin = margin;
        return this;
    }

    /// <summary>
    /// Forwards <c>Id</c> calls on this element (a control's body) to its <paramref name="outer"/> element.
    /// </summary>
    public Element<TMsg> ForwardKeyTo(Element<TMsg> outer)
    {
        Desc.KeyTo = outer.Index + 1;
        return this;
    }

    /// <summary>
    /// Transfers this element's accessible label to <paramref name="outer"/> when this scope closes, if
    /// <paramref name="outer"/> has no label of its own.
    /// </summary>
    public Element<TMsg> ForwardLabelTo(Element<TMsg> outer)
    {
        Desc.LabelTo = outer.Index + 1;
        return this;
    }

    /// <summary>
    /// Declares that disposing this scope also closes its enclosing wrapper scopes up through
    /// <paramref name="outer"/>.
    /// </summary>
    public Element<TMsg> ClosesOuter(Element<TMsg> outer)
    {
        Desc.CloseOuter = outer.Index + 1;
        return this;
    }

    /// <summary>
    /// Runs <paramref name="finalize"/> while this element's scope is still open, right before it closes: a control
    /// adds to what the page put in it, or puts it in order (<see cref="FirstChild"/>, <see cref="MoveAfter"/>). Pass a
    /// static method group to avoid per-frame allocations. A control's own and one of the page's both run, the page's
    /// first.
    /// </summary>
    public Element<TMsg> OnClose(Action<Ui<TMsg>, Element<TMsg>> finalize)
    {
        ref ElementDesc<TMsg> desc = ref Desc;
        if (desc.OnClose == null)
        {
            desc.OnClose = finalize;
        }
        else
        {
            desc.OnCloseToo = finalize;
        }

        return this;
    }

    /// <summary>What <see cref="Tag"/> put on this element, or null.</summary>
    public object? TagObject => Desc.Control;

    /// <summary>Whether it has been given an <c>Id</c>.</summary>
    public bool HasId => Desc.HasKey;

    /// <summary>Whether it has been given a role, or is an element that has one.</summary>
    public bool HasRole => Desc.Role != UI.Role.None;

    /// <summary>Whether it is a text.</summary>
    public bool HasText => Desc.HasText;

    /// <summary>Whether it has padding on any side.</summary>
    public bool HasPadding => Desc.Layout.Padding != default;

    /// <summary>The first element made in this one so far, or null.</summary>
    public Element<TMsg>? FirstChild => At(Desc.FirstChild);

    /// <summary>The element after this one in what they're in, or null.</summary>
    public Element<TMsg>? NextSibling => At(Desc.NextSibling);

    private Element<TMsg>? At(int index) => index >= 0 ? new Element<TMsg>(_ui, index) : null;

    /// <summary>
    /// Puts this element after <paramref name="sibling"/> in the element they're both in, which is open still: a close
    /// button after the actions a page added. What it is known by stays as it was.
    /// </summary>
    public Element<TMsg> MoveAfter(Element<TMsg> sibling)
    {
        _ui.MoveAfter(Index, sibling.Index);
        return this;
    }

    /// <summary>
    /// Whether this element is virtualised and its visible window extends past <paramref name="count"/>.
    /// </summary>
    public bool IsVirtualPast(int count)
    {
        ref ElementDesc<TMsg> desc = ref Desc;
        return desc.Virtual && desc.VirtualEnd > count;
    }

    /// <summary>
    /// Attaches a notification <paramref name="message"/> for a stateful control without making the element itself
    /// clickable.
    /// </summary>
    public Element<TMsg> ClickMessage(TMsg message)
    {
        Handlers.Click = message;
        return this;
    }

    /// <summary>Forwards icon styling (<c>TextColor</c>, size) from a composite control to its inner icon.</summary>
    public Element<TMsg> ForwardIconTo(Element<TMsg> icon)
    {
        Desc.IconTo = icon.Index + 1;
        return this;
    }

    /// <summary>Forwards text styling (<c>TextColor</c>, <c>FontSize</c>) from a control to its label.</summary>
    public Element<TMsg> ForwardTextTo(Element<TMsg> text)
    {
        Desc.TextTo = text.Index + 1;
        return this;
    }

    /// <summary>
    /// Keeps the selection fill when selected so an explicit fill only applies when unselected. Turned off, a fill set
    /// while it was on applies, before or after this in the chain.
    /// </summary>
    public Element<TMsg> PreserveSelectionFill(bool preserve = true)
    {
        Desc.KeepsSelection = preserve;
        if (!preserve && Desc.HasHeldFill)
        {
            Desc.HasHeldFill = false;
            Fill(Desc.HeldFill);
        }

        if (!preserve && Desc.HasHeldHoverFill)
        {
            Desc.HasHeldHoverFill = false;
            HoverFill(Desc.HeldHoverFill);
        }

        return this;
    }

    /// <summary>
    /// Attaches a compositor-driven looping animation (<see cref="Compositing.LoopKind"/>) that runs on the GPU without
    /// waking the app thread. Only draws frames while the element is on screen. A text's
    /// <c>.Loop(LoopKind.Shimmer, 2)</c> runs a light through its glyphs.
    /// </summary>
    public Element<TMsg> Loop(Compositing.LoopKind kind, float period, float from = 0, float span = 0)
    {
        Desc.Loop = new Vector4((float)kind, period, from, span);
        return this;
    }

    /// <summary>
    /// Sets the semantic progress value (0 to 1, or negative for indeterminate) for screen readers and layout checks.
    /// </summary>
    public Element<TMsg> ProgressValue(float value)
    {
        Desc.Role = UI.Role.ProgressBar;
        Desc.HasProgress = true;
        Desc.Progress = value;
        return this;
    }

    /// <summary>
    /// Draws a circular arc along the inside of the element's largest centred square over a round track border.
    /// </summary>
    public Element<TMsg> RingArc(
        ColorF start, ColorF end, float angleDegrees, float thickness, ColorF track, float radius)
    {
        Desc.Paint.Radius = radius;
        Desc.Paint.BorderWidth = thickness;
        Desc.Paint.BorderColor = track;
        Desc.Paint.Fill = start;
        Desc.Paint.Gradient = GradientKind.Ring;
        Desc.Paint.GradientTo = end;
        Desc.Paint.GradientAngle = angleDegrees;
        Desc.Paint.StripeWidth = thickness;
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
    /// What's in this element goes sideways with the scroller beside it, in what they're both in, as a table's titles
    /// with its rows.
    /// </summary>
    public Element<TMsg> FollowSideways(bool follow = true)
    {
        Desc.Layout.FollowsSideways = follow;
        return this;
    }

    /// <summary>
    /// The first <paramref name="start"/> of this row's children and the last <paramref name="end"/> stay put as the
    /// list it's a row of scrolls sideways, or the scroller that moves what it's in (<see cref="FollowSideways"/>), and
    /// the others go under them: a spreadsheet's frozen columns.
    /// </summary>
    public Element<TMsg> PinCells(int start, int end = 0)
    {
        Desc.Layout.PinnedAtStart = (byte)Math.Clamp(start, 0, byte.MaxValue);
        Desc.Layout.PinnedAtEnd = (byte)Math.Clamp(end, 0, byte.MaxValue);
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
    /// described: in its <c>using</c>, take <c>RowsOnScreen</c> first and describe rows <c>First</c> to <c>End - 1</c>,
    /// in order, keyed by index. Scrolling stays on the render thread; the app re-renders only when the
    /// realised window moves by a page.
    /// </summary>
    /// <example>
    /// <code>
    /// using (Element&lt;Msg&gt; list = ui.Column().Grow().Virtualize(items.Length, 40))
    /// {
    ///     VirtualWindow rows = list.RowsOnScreen;
    ///     for (int i = rows.First; i &lt; rows.End; i++)
    ///         ui.Text(items[i]).Id(i);
    /// }
    /// </code>
    /// </example>
    public Element<TMsg> Virtualize(int count, float rowHeight) => Virtualize(count, rowHeight, count);

    /// <summary>
    /// As <see cref="Virtualize(int, float)"/>, reserving trailing rows past <paramref name="dataCount"/> for the
    /// container itself (such as a loading row added on close) while capping the caller's window to
    /// <paramref name="dataCount"/>.
    /// </summary>
    public Element<TMsg> Virtualize(int count, float rowHeight, int dataCount)
    {
        ref ElementDesc<TMsg> desc = ref Desc;
        int total = Math.Max(0, count);
        desc.Virtual = true;
        desc.VirtualCount = total;
        desc.VirtualDataCount = Math.Clamp(dataCount, 0, total);
        desc.RowHeight = MathF.Max(1, rowHeight);
        desc.Layout.Scroll = ScrollMode.Vertical;
        desc.Layout.Clip = true;
        desc.Layout.Direction = Axis.Column;
        return this;
    }

    /// <summary>
    /// Makes this a vertically scrolling list of <paramref name="rows"/>, each as tall as it lays out: chat messages, a
    /// feed. In its <c>using</c>, take <c>RowsOnScreen</c> first and describe rows <c>First</c> to <c>End - 1</c>, in
    /// order, each keyed by the app's id for it. Rows taller than they were estimated, or inserted above the view,
    /// leave what is in view where it is. <paramref name="edges"/> comes when <see cref="ListRows.AtEnd"/> or <see
    /// cref="ListRows.NearStart"/> changes: show "jump to latest", load older rows. Add <c>StickToEnd()</c> for a list
    /// that starts at its end and follows rows added there.
    /// </summary>
    /// <example>
    /// <code>
    /// using (Element&lt;Msg&gt; list = ui.Column().Grow().Gap(4).Virtualize(_rows, new Msg(Act.Edges)).StickToEnd())
    /// {
    ///     VirtualWindow rows = list.RowsOnScreen;
    ///     for (int i = rows.First; i &lt; rows.End; i++)
    ///         Message(ui, _messages[i]).Id(_messages[i].Id);
    /// }
    /// </code>
    /// </example>
    public Element<TMsg> Virtualize(ListRows rows, TMsg edges)
    {
        ArgumentNullException.ThrowIfNull(rows);
        Virtualize(rows.Count, rows.Estimate);
        Desc.Control = rows;
        Handlers.Change = edges;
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
        ref HandlerDesc<TMsg> handlers = ref Handlers;
        handlers.Moved = moved;
        handlers.HasMoved = true;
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
    /// Holds this element at the top of the scroll container it's in as the content scrolls under it, until the end
    /// of its parent pushes it on: a group's header in a long list, a page's title. Drawn over what scrolls under it.
    /// A direct child of the scroller stays for good. Held with what's inside it, a search row with its field.
    /// <paramref name="top"/> holds it that far below the top, under another held element: a project's header under
    /// a search row 40 px tall takes <c>.Sticky(top: 40)</c>.
    /// </summary>
    public Element<TMsg> Sticky(bool on = true, float top = 0)
    {
        Desc.Sticky = on;
        Desc.StickyTop = top;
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
    /// A span set as a superscript, as HTML's <c>sup</c>: three quarters of its size, lifted a third of it off the
    /// line, as a footnote's number or a power sits. The line makes room for it.
    /// </summary>
    public Element<TMsg> Superscript()
    {
        Desc.Script = 1;
        return this;
    }

    /// <summary>
    /// A span set as a subscript, as HTML's <c>sub</c>: three quarters of its size, lowered a fifth of it, as the 2
    /// in H₂O sits. The line makes room for it.
    /// </summary>
    public Element<TMsg> Subscript()
    {
        Desc.Script = -1;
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
        ref HandlerDesc<TMsg> handlers = ref Handlers;
        handlers.SelectAll = message;
        handlers.HasSelectAll = true;
        return this;
    }

    /// <summary>
    /// Sends <paramref name="message"/> for Ctrl+C (Cmd+C) in this <see cref="Selectable"/> element's text, in place
    /// of copying the selection, whether or not any of its text is selected: the app copies what it holds selected,
    /// which may be more than is on screen. <c>ElementTree.GetSelectedText</c> has the part the tree selected.
    /// </summary>
    public Element<TMsg> OnCopy(TMsg message)
    {
        ref HandlerDesc<TMsg> handlers = ref Handlers;
        handlers.Copy = message;
        handlers.HasCopy = true;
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
    /// Shows the focus ring of the list's row it is in (<see cref="RowsState"/>) in the row's place, as the cell chosen
    /// in a table does.
    /// </summary>
    public Element<TMsg> RingsForParent(bool on = true)
    {
        Desc.RingsForParent = on;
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
    /// wraps. A multiline text field wraps by default; <c>Wrap(false)</c> scrolls its long lines across instead, its
    /// width not widened by them, the caret kept in view and line numbers kept at its left.
    /// </summary>
    public Element<TMsg> Wrap(bool wrap = true)
    {
        ref ElementDesc<TMsg> desc = ref TextDesc;
        if (desc.Editor is { Multiline: true })
        {
            desc.Text.Wrap = wrap;
            desc.Layout.Scroll = wrap ? ScrollMode.Vertical : ScrollMode.Both;
            if (!wrap)
            {
                desc.Layout.MinWidth = 0;
                desc.Layout.MinWidthGiven = true;
            }
        }
        else if (desc.HasText || desc.IsParagraph)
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
        ref HandlerDesc<TMsg> handlers = ref Handlers;
        handlers.Click = message;
        handlers.HasClick = true;
        return this;
    }

    /// <summary>
    /// Can be clicked, and takes the focus as a button does, with no message: the control round it hears which
    /// <see cref="ClickPart"/> it was and says whether to send its own.
    /// </summary>
    public Element<TMsg> OnClick()
    {
        Handlers.HasClick = true;
        In.ClickIsQuiet = true;
        return this;
    }

    // The text field this element is the box of (its MainPart); for any other element, itself.
    private int FieldText
    {
        get
        {
            for (int child = Desc.FirstChild; child >= 0; child = _ui.Items[child].NextSibling)
            {
                if (_ui.Items[child] is { MainPart: true, Editor: not null })
                {
                    return child;
                }
            }

            return Index;
        }
    }

    /// <summary>For a <c>TextField</c>: delivered after each edit the user makes to its text (typing, deleting,
    /// pasting, undo), not when the app sets the text. A search box reads the new text here to filter as it is
    /// typed.</summary>
    public Element<TMsg> OnChange(TMsg message)
    {
        // A box round its text (MainPart): the text is what is edited, so it takes the message.
        ref HandlerDesc<TMsg> handlers = ref _ui.HandlersOf(FieldText);
        handlers.Change = message;
        handlers.HasChange = true;
        return this;
    }

    /// <summary>
    /// For a <see cref="Ui{TMsg}.Popup"/>: message delivered when the user presses outside it or presses Escape.
    /// </summary>
    public Element<TMsg> OnDismiss(TMsg message)
    {
        ref HandlerDesc<TMsg> handlers = ref Handlers;
        handlers.Dismiss = message;
        handlers.HasDismiss = true;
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

        // The box draws the border round its text, which is what a screen reader meets: the text says it.
        if (FieldText != Index)
        {
            ref ElementDesc<TMsg> text = ref _ui.Items[FieldText];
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
        ref HandlerDesc<TMsg> handlers = ref Handlers;
        handlers.ContextMenu = message;
        handlers.HasContextMenu = true;
        return this;
    }

    /// <summary>
    /// Message delivered for a press of the middle button on this element (or anything in it that has none of its own):
    /// a tab closed, a row opened in the background. Over a text field with none, the press pastes the primary
    /// selection as it would.
    /// </summary>
    public Element<TMsg> OnMiddleClick(TMsg message)
    {
        ref HandlerDesc<TMsg> handlers = ref Handlers;
        handlers.MiddleClick = message;
        handlers.HasMiddleClick = true;
        return this;
    }

    /// <summary>
    /// Message delivered when this scroller's offset changes, however it moved: the wheel, its bar, keys, a scroll to
    /// the end following new content. Once a presented frame at most; read where it is with <c>ScrollOffsetOf</c>
    /// and how far it goes with <c>ScrollRangeOf</c>, to show a "jump to latest" button once it's left the end.
    /// </summary>
    public Element<TMsg> OnScroll(TMsg message)
    {
        ref HandlerDesc<TMsg> handlers = ref Handlers;
        handlers.Scrolled = message;
        handlers.HasScrolled = true;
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
    /// Whether a press gives this element the focus, as it does a button. Off, a press leaves nothing with the focus,
    /// and Tab still reaches it: a field whose popup has the keys once it's open.
    /// </summary>
    public Element<TMsg> FocusOnPress(bool takes = true)
    {
        In.NoPressFocus = !takes;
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
    /// Colours stretches of a text field's text, as a highlighter colours code: each run names its colour by number
    /// in <paramref name="colors"/> (a token's kind, its colour read from the theme at render), and text in no run, or
    /// in one past the colours' end, has the field's own. The runs are in the editor's text, in order and not
    /// overlapping. The field colours the glyphs it laid out, so wrapping, scrolling and right-to-left text keep their
    /// colours and nothing is drawn twice. An edit moves text the runs don't follow: give them again for the new text.
    /// </summary>
    public Element<TMsg> TextColors(IReadOnlyList<StyledRun>? runs, ReadOnlySpan<ColorF> colors)
    {
        ref ElementDesc<TMsg> desc = ref Desc;
        desc.ColorRuns = runs;
        desc.InkStart = _ui.InkCount;
        desc.InkCount = colors.Length;
        _ui.AddInks(colors);
        return this;
    }

    /// <summary>
    /// Draws a wavy line under stretches of a text field's text, as an editor marks a compiler's errors and warnings:
    /// each mark in its kind's colour from the theme (an error's, a warning's, the accent for information, success's,
    /// the muted text's for neutral). The marks are in the editor's text, and an edit moves text they don't follow:
    /// give them again for the new text. They're drawn with the field's text, scrolling and wrapping with it.
    /// </summary>
    public Element<TMsg> TextMarks(IReadOnlyList<TextMark>? marks)
    {
        Desc.TextMarks = marks;
        return this;
    }

    /// <summary>
    /// Highlights what a search found in a text field, behind its text in the theme's match colour, as an editor's find
    /// does: <paramref name="current"/>, an index into the matches, the one the find is on, twice as strong. The app
    /// finds them and selects or scrolls to the current one; they're drawn with the field's text, scrolling and
    /// wrapping with it, whether or not the field has the focus. An edit moves text they don't follow: give them again.
    /// </summary>
    public Element<TMsg> TextMatches(IReadOnlyList<TextMatch>? matches, int current = -1)
    {
        Desc.TextMatches = matches;
        Desc.CurrentMatch = current;
        return this;
    }

    /// <summary>
    /// Numbers a multiline text field's lines in a gutter at its left, the caret's line in the accent colour, as a
    /// code editor does. A line is the text between line breaks: one wrapped onto several rows has one number. The
    /// numbers are drawn with the field's text, scrolling with it, and aren't text: not selected, copied or read.
    /// </summary>
    [SetsNothingForNone]
    public Element<TMsg> LineNumbers(bool on = true)
    {
        Desc.LineNumbers = on;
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
    /// Runs <paramref name="command"/> when <paramref name="key"/>, with no modifier, is pressed while this element
    /// or anything inside it has the focus: <c>.OnKey(Keys.Enter, OpenCommand).OnKey(Keys.Escape, CloseCommand)</c>.
    /// A key it doesn't bind goes on to the elements around it, then shortcuts. <see cref="Keys.Enter"/> is the
    /// keypad's Enter too, and a held key repeats. On a single-line text field, Escape, Up, Down and Enter come here
    /// when bound (Escape otherwise leaves the field). Tab and Shift+Tab move the focus past every binding but the
    /// focused element's own: an editor binding <c>OnKey(Keys.Tab, IndentCommand)</c> keeps Tab, a keyboard trap that
    /// needs a way out, a key that unbinds it (<c>OnKey(Keys.Tab, tabMoves ? null : IndentCommand)</c>) as Ctrl+M
    /// does in VS Code. Add <c>Focusable</c> for a control that takes the focus itself; <c>OnKey(KeyState, ...)</c>
    /// sees every key, for a control reading the modifiers or the repeat.
    /// </summary>
    public Element<TMsg> OnKey(int key, TMsg command) => OnKey(key, KeyModifiers.None, command);

    /// <summary>
    /// Runs <paramref name="command"/> when <paramref name="key"/> with exactly <paramref name="modifiers"/> is
    /// pressed while this element or anything inside it has the focus, as <see cref="OnKey(int, TMsg)"/>:
    /// <c>.OnKey(Keys.Up, KeyModifiers.Alt, MoveUpCommand)</c>.
    /// </summary>
    public Element<TMsg> OnKey(int key, KeyModifiers modifiers, TMsg command)
    {
        ref InputDesc<TMsg> input = ref In;
        if (_ui.KeyBindingCount == _ui.KeyBindings.Length)
        {
            Array.Resize(ref _ui.KeyBindings, _ui.KeyBindingCount * 2);
        }

        _ui.KeyBindings[_ui.KeyBindingCount] = new KeyBinding<TMsg>
        {
            Chord = new KeyChord(key, modifiers),
            Message = command,
            Next = input.KeyBindings,
        };
        input.KeyBindings = ++_ui.KeyBindingCount;
        return this;
    }

    /// <summary>
    /// As <see cref="OnKey(int, TMsg)"/> when <paramref name="command"/> has one; null leaves the key unbound, to go
    /// on to the elements around: <c>.OnKey(Keys.Escape, replying ? CancelReplyCommand : null)</c>.
    /// </summary>
    [SetsNothingForNone]
    public Element<TMsg> OnKey(int key, TMsg? command) =>
        command.HasValue ? OnKey(key, KeyModifiers.None, command.Value) : this;

    /// <inheritdoc cref="OnKey(int, TMsg?)"/>
    [SetsNothingForNone]
    public Element<TMsg> OnKey(int key, KeyModifiers modifiers, TMsg? command) =>
        command.HasValue ? OnKey(key, modifiers, command.Value) : this;

    /// <summary>
    /// Delivers <paramref name="message"/> for each key pressed while this element, or anything inside it, has the
    /// focus, with <paramref name="key"/> filled in: for a control that reads the modifiers or the repeat itself (a
    /// game, a terminal, a colour pad). A few keys, each with its command, are <see cref="OnKey(int, TMsg)"/>. Keys
    /// that type go to a focused text field first. Set <see cref="KeyState.Handled"/> to false in <c>Update</c> to
    /// pass a key on to the elements around this one, then shortcuts and <c>OnKeyDown</c>. On a single-line text
    /// field it also gets Escape, which otherwise leaves the field, and Up, Down and Enter.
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
    /// Makes the element a control of the app's own, with what it keeps in <paramref name="state"/>: the element tree
    /// runs its hooks (a timer, the pointer or the focus coming in, a click on one of its parts), and
    /// <paramref name="message"/> is delivered when one of them sends it.
    /// </summary>
    public Element<TMsg> Control(ControlState state, TMsg message)
    {
        ArgumentNullException.ThrowIfNull(state);
        ref InputDesc<TMsg> input = ref In;
        input.Control = state;
        input.ControlMessage = message;
        return this;
    }

    /// <summary>
    /// As <see cref="Control(ControlState, TMsg)"/>, with a <typeparamref name="T"/> that the window makes and keeps
    /// for as long as the element is there: a control with nothing in its state an app would want, as a menu's.
    /// </summary>
    public Element<TMsg> Control<T>() where T : ControlState, new()
    {
        In.ControlKind = ControlKind<T>.Instance;
        return this;
    }

    /// <summary>
    /// As <see cref="ClickPart(int)"/>, numbered from 0 in the order the control's parts are made: a menu's items,
    /// which the page puts in it.
    /// </summary>
    public Element<TMsg> ClickPart()
    {
        In.ClickPart = _ui.NextPartNumber();
        return this;
    }

    /// <summary>
    /// A click on this element tells the control round it which of its parts it was, as
    /// <see cref="ControlState.OnClick"/>'s <paramref name="part"/>, before the <c>OnClick</c> message is delivered: a
    /// list's remove buttons, all with one message and each its row's number.
    /// </summary>
    public Element<TMsg> ClickPart(int part)
    {
        In.ClickPart = part;
        return this;
    }

    /// <summary>
    /// <paramref name="key"/>, pressed anywhere in the window, moves the focus into this element, to the first thing
    /// in it that takes it; with <paramref name="last"/>, to the first in the last of its children that has one (the
    /// newest of a stack). Pressed again it moves on to the next element with the same key, then back where the focus
    /// was: F6, which goes round a window's panes. Something focused that uses the key itself has it first.
    /// </summary>
    public Element<TMsg> FocusKey(KeyChord key, bool last = false)
    {
        ref InputDesc<TMsg> input = ref In;
        input.FocusKey = key;
        input.FocusesLast = last;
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
    /// The value a screen reader reads, taken from <paramref name="source"/> when it asks.
    /// </summary>
    public Element<TMsg> Value(IValueSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        ref InputDesc<TMsg> input = ref In;
        input.HasValue = true;
        input.LiveValue = source;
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
    /// For a <see cref="Ui{TMsg}.Popup"/> that the control round it opens and closes (<see cref="Control"/>): Escape
    /// and a press outside it run the control's <see cref="ControlState.OnDismiss"/>, its opening
    /// <see cref="ControlState.OnOpened"/>, and the keys are the control's while it's open.
    /// </summary>
    public Element<TMsg> ControlPopup()
    {
        Desc.ControlPopup = true;
        Handlers.HasDismiss = true;
        return this;
    }

    /// <summary>
    /// On a <see cref="Ui{TMsg}.Popup"/>: a press that closes a popup opened from this one goes on to what it hit in
    /// this one, so an item is picked though a submenu was open; and so does a right click outside it where the
    /// system's menus let one through (Windows). Otherwise such a press only closes the popup.
    /// </summary>
    public Element<TMsg> PressGoesOn(bool on = true)
    {
        Desc.PressGoesOn = on;
        return this;
    }

    /// <summary>
    /// A press on a dialog's scrim, anywhere outside it, sends its <c>OnDismiss</c>, as a command palette or a picker
    /// closes; the press goes no further. A dialog without it is closed only by Escape or its own buttons.
    /// </summary>
    public Element<TMsg> DismissOnScrim(bool on = true)
    {
        Desc.DismissOnScrim = on;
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
            ref PaintExtras extras = ref _ui.ExtrasOf(Index - 1);
            extras.Glass = new GlassStyle { Tint = fill, Blur = blur, Saturation = 1 };
            extras.GlassText = _ui.Theme.Text;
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
        ref HandlerDesc<TMsg> handlers = ref Handlers;
        handlers.Drop = message;
        handlers.HasDrop = true;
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
        ref HandlerDesc<TMsg> handlers = ref Handlers;
        handlers.Resize = message;
        handlers.HasResize = true;
        return this;
    }

    /// <summary>
    /// Makes the element a target for files or text dragged in from another app: <paramref name="message"/> is sent
    /// on the drop, with <see cref="DragState.Files"/> or <see cref="DragState.Text"/> holding what was dropped. On a
    /// <see cref="Ui{TMsg}.Dialog"/>, its scrim takes them too: files let go of anywhere in the window go to it.
    /// </summary>
    public Element<TMsg> OnFileDrop(TMsg message)
    {
        ref HandlerDesc<TMsg> handlers = ref Handlers;
        handlers.FileDrop = message;
        handlers.HasFileDrop = true;
        if (Index > 0 && Desc.Modal && _ui.Items[Index - 1].Scrim)
        {
            ref HandlerDesc<TMsg> scrim = ref _ui.HandlersOf(Index - 1);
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

    /// <summary>
    /// Shows a value that can't be changed here, as <c>aria-readonly</c>: a checkbox ticked in a document, a switch set
    /// elsewhere. It and everything in it take no input, as <see cref="Disabled"/> does (no click, hover, press, Tab or
    /// assistive action), but keep their full colours, and a screen reader hears it read-only, not unavailable.
    /// </summary>
    [SetsNothingForNone]
    public Element<TMsg> ReadOnly(bool readOnly = true)
    {
        Desc.ReadOnly = readOnly;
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

    /// <summary>
    /// A picture shown in the tooltip bubble, fitted in a <paramref name="size"/> px square with its aspect kept, a
    /// <c>Tooltip</c> text as its caption: an image file's thumbnail, <c>.TooltipImage(_thumb).Tooltip("cat.png")</c>.
    /// It shows, moves and hides as a text tooltip does; null for none. The picture is decoration: the caption, if
    /// any, is the element's description. <paramref name="image"/> is app state, made once and kept.
    /// </summary>
    public Element<TMsg> TooltipImage(ImageSource? image, float size = 160)
    {
        Desc.TooltipImage = image;
        Desc.TooltipImageSize = size;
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
    /// The accessible name from a span, copied into this render: a name chosen between two, one formatted,
    /// <c>.Label(busy ? "Working" : Format($"Remove {name}"))</c>, allocates nothing while it stays the same.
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
    /// The accessible name with values in it, formatted into this render's text as <c>Text($"...")</c> is: an icon
    /// button's <c>.Label($"More options for {provider}")</c>, a row's <c>.Label($"{name}, {count} unread")</c>.
    /// It allocates nothing while it stays the same.
    /// </summary>
    public Element<TMsg> Label([InterpolatedStringHandlerArgument("")] ref UiTextHandler<TMsg> label)
    {
        ref ElementDesc<TMsg> desc = ref Desc;
        desc.LabelStart = label.Start;
        desc.LabelLength = _ui.CharCount - label.Start;
        desc.Label = desc.LabelLength == 0 ? "" : null;
        desc.LabelIsFallback = false;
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

/// <summary>An enum type's names by value, read once: a hole holding one writes its name, not boxing it.</summary>
internal static class EnumNames<T>
{
    private static readonly ulong[] Values = Read(out Names);
    private static readonly string[] Names;

    public static string? Name(T value)
    {
        ulong bits = Bits(value);
        int at = Array.IndexOf(Values, bits);
        return at < 0 ? null : Names[at];
    }

    private static ulong Bits(T value) => Unsafe.SizeOf<T>() switch
    {
        1 => Unsafe.As<T, byte>(ref value),
        2 => Unsafe.As<T, ushort>(ref value),
        4 => Unsafe.As<T, uint>(ref value),
        _ => Unsafe.As<T, ulong>(ref value),
    };

    private static ulong[] Read(out string[] names)
    {
        names = Enum.GetNames(typeof(T));
        Array values = Enum.GetValuesAsUnderlyingType(typeof(T));
        ulong mask = Unsafe.SizeOf<T>() == 8 ? ulong.MaxValue : (1UL << (Unsafe.SizeOf<T>() * 8)) - 1;
        var bits = new ulong[values.Length];
        for (int i = 0; i < bits.Length; i++)
        {
            object number = values.GetValue(i)!;
            bits[i] = number is ulong unsigned ? unsigned : (ulong)Convert.ToInt64(number) & mask;
        }

        return bits;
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

    public UiTextHandler(int literalLength, int formattedCount, Element<TMsg> element)
        : this(literalLength, formattedCount, element.Owner)
    {
    }

    public UiTextHandler(int literalLength, int formattedCount, Container<TMsg> container)
        : this(literalLength, formattedCount, ((Element<TMsg>)container).Owner)
    {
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
        // An enum is ISpanFormattable but boxed to be formatted through it, 24 B a hole: a named value is written
        // from its type's names, kept once. A combination of flags or a number with no name goes on as before.
        if (typeof(T).IsEnum && format == null && EnumNames<T>.Name(value) is string name)
        {
            _ui.AppendChars(name);
            return;
        }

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

// The arrows of the mark a middle press scrolls from, along the axes it scrolls, round a dot where it was pressed.
internal static class MiddleScrollArrows
{
    private const string Dot = "M10 12a2 2 0 1 0 4 0a2 2 0 1 0 -4 0Z";
    private const string UpDown = "M12 2L16.5 7.5H7.5Z M12 22L7.5 16.5H16.5Z";
    private const string LeftRight = "M2 12L7.5 7.5V16.5Z M22 12L16.5 16.5V7.5Z";

    public static readonly VectorPath Vertical = VectorPath.Parse(UpDown + " " + Dot);
    public static readonly VectorPath Horizontal = VectorPath.Parse(LeftRight + " " + Dot);
    public static readonly VectorPath Both = VectorPath.Parse(UpDown + " " + LeftRight + " " + Dot);
}
