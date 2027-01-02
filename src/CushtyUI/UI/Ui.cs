using System.ComponentModel;
using System.Numerics;
using System.Runtime.CompilerServices;
using CushtyUI.Imaging;
using CushtyUI.Platform;
using CushtyUI.Text;

namespace CushtyUI;

/// <summary>
/// Short-lived description of one element, written into <see cref="Ui{TMsg}"/>'s reusable arena
/// during a render pass. Never retained: the <see cref="ElementTree{TMsg}"/> copies what it needs.
/// </summary>
internal struct ElementDesc<TMsg> where TMsg : struct
{
    public long Key;
    public bool HasKey;
    public string? SourceFile;  // the app's line that described it (CallerFilePath), null for a control's inner parts
    public int SourceLine;
    public string? SourceMember; // the app's method it was described in (CallerMemberName)
    public int FirstChild;
    public int LastChild;
    public int NextSibling;
    public LayoutStyle Layout;
    public PaintStyle Paint;
    public bool HasText;
    public int TextStart;
    public int TextLength;
    public TextStyle Text;
    public int Position;            // index among siblings (identity of elements with no id)
    public int ChildCount;
    public long Path;               // identity path (set when a query asks, OpenPath)
    public bool Disabled;           // Disabled(): this element and its subtree take no input and are dimmed
    public bool Inert;              // a shut expander's body: no input, not dimmed, left out of the semantic tree
    public bool Tray;               // TrayIcon(): it and its subtree are in the system's tray, not in the window
    public bool ReadOnly;           // ReadOnly(): no input, not dimmed, read as read-only
    public bool NoHit;              // HitTest(false): the pointer goes through it and its subtree to what's under
    public bool DirectionSet;       // TextDirection() on it or what it's in: its text doesn't take the theme's
    public bool GutterTaken;        // Scrollbars(gutter: true) is in the padding: met again, it isn't added twice
    public TextDecoration Decoration;
    public bool Selectable;         // Selectable(): the text inside it can be selected and copied

    // Its features, each the slot of its part in Ui's store of them (Ui.Parts.cs): 0 for one it hasn't.
    public Features Parts;          // which of these it has
    public int Handlers;
    public int Input;
    public int Extras;
    public int Scope;
    public int Control;
    public int Semantics;
    public int Focus;
    public int Overlay;
    public int Tooltip;
    public int Field;
    public int Span;
    public int List;
    public int Section;
    public int Picture;
    public int Motion;
    public int Drag;
    public int Sticky;
    public int Grid;
    public int Width;
}

/// <summary>A keyboard shortcut bound with <see cref="Ui{TMsg}.Shortcut"/>, not tied to an element.</summary>
internal struct WindowShortcut<TMsg> where TMsg : struct
{
    public KeyChord Chord;
    public TMsg Message;
}

// A key an element binds with OnKey(key, message) or OnKeyUp, and the element's next one (its index + 1; 0 for none).
internal struct KeyBinding<TMsg> where TMsg : struct
{
    public bool Up; // the key let go, whatever modifiers are held
    public KeyChord Chord;
    public TMsg Message;
    public int Next;
}

/// <summary>
/// Where a <see cref="Ui{TMsg}.Popup"/> opens relative to its anchor. It flips to the other side when it doesn't fit.
/// </summary>
public enum PopupPlacement : byte
{
    /// <summary>Under the anchor, its start (left, or right in Arabic) on the anchor's.</summary>
    Below,

    /// <summary>Over the anchor, its start on the anchor's.</summary>
    Above,

    /// <summary>
    /// Beside the anchor at its end, its top on the anchor's: to the right, or the left in a language written right to
    /// left. A submenu opens here.
    /// </summary>
    End,

    /// <summary>Beside the anchor at its start, its top on the anchor's: left, or right right to left.</summary>
    Start,

    /// <summary>Under the anchor, its end on the anchor's: a menu for a button at the end of a bar.</summary>
    BelowEnd,

    /// <summary>Over the anchor, its end on the anchor's.</summary>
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
/// an element asked <c>Below</c> (the element tree, between passes).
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
    // A text field made in its open box (MainPart) takes what the box was given for it before there was a field: an
    // error, an OnChange. What the box is given later goes to the field as it is set.
    internal void TakeFromBox(int field)
    {
        ref ElementDesc<TMsg> box = ref Items[_stack[_depth - 1]];
        ref ElementDesc<TMsg> text = ref Items[field];
        if (Semantics[box.Semantics] is { Invalid: true, Description: var description })
        {
            ref SemanticsDesc semantics = ref Semantics.Of(ref text.Semantics, ref text.Parts);
            semantics.Invalid = true;
            semantics.Description = description;
        }

        if (Handlers[box.Handlers] is { HasChange: true, Change: var change })
        {
            ref HandlerDesc<TMsg> handlers = ref Handlers.Of(ref text.Handlers, ref text.Parts);
            handlers.Change = change;
            handlers.HasChange = true;
        }
    }

    // The message of the element's click, or of the control it is, without making it a slot.
    private TMsg ClickOf(int index)
    {
        return Handlers[Items[index].Handlers].Click;
    }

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

            ref InputDesc<TMsg> input = ref Inputs.Of(ref Items[around].Input, ref Items[around].Parts);
            if (input.Control != null || input.ControlKind != null)
            {
                return input.PartsMade++;
            }
        }

        throw new InvalidOperationException("ClickPart() numbers the parts of a control: it goes in a Control.");
    }

    /// <summary>
    /// Where the last context menu was asked for, in window logical px: the pointer for a right click or
    /// a click, the focused element's bottom-left corner for the Menu key, Shift+F10 or a click made with Enter or
    /// Space. <c>ContextMenu</c> opens there.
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
        Drags.Of(ref desc.Drag, ref desc.Parts).DropGap = true;
        Semantics.Of(ref desc.Semantics, ref desc.Parts).Role = Role.Decoration;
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
        ref OverlayDesc overlay = ref Overlays.Of(ref desc.Overlay, ref desc.Parts);
        overlay.Shown = true;
        overlay.Follow = true;
        overlay.HasPoint = true;
        overlay.Point = Drag.Point - Drag.Grab;
        desc.Layout.Absolute = true;
        Semantics.Of(ref desc.Semantics, ref desc.Parts).Role = Role.Decoration;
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

    /// <summary>What finds a font by its name (<c>.Font("Georgia")</c>); set by the host before each pass.</summary>
    internal ITextShaper? Shaper { get; set; }

    /// <summary>Viewport size in logical pixels for this pass.</summary>
    public float Width
    {
        get
        {
            _sizeRead = true;
            return _width;
        }
    }

    /// <inheritdoc cref="Width"/>
    public float Height
    {
        get
        {
            _sizeRead = true;
            return _height;
        }
    }

    // The size as the framework reads it, which checks what it made of it once it's laid out (VirtualWindowsStale).
    internal (float Width, float Height) Size => (_width, _height);
    private float _width;
    private float _height;

    // What this pass went by of the window's size: the size itself, or only which side of the widths asked Below.
    private bool _sizeRead;
    private float _narrowest;
    private float _widest;

    /// <summary>
    /// Whether the window at another width would be described as it was, going by what the description read of its
    /// size: nothing, or whether it's <see cref="Below"/> widths it's on the same side of.
    /// </summary>
    internal bool DescribedAlikeAt(float width) => !_sizeRead && width >= _narrowest && width < _widest;

    /// <summary>
    /// Whether the window is narrower than <paramref name="width"/> logical px, for a layout that changes with the
    /// window: <c>Columns(ui.Below(1200) ? 2 : 4)</c>. The width is remembered (<see cref="Breakpoints"/>), so the
    /// headless script's <c>sweep</c> checks the page just under it and at it.
    /// </summary>
    public bool Below(float width)
    {
        Remember(width);
        bool below = _width < width;
        if (below)
        {
            _widest = MathF.Min(_widest, width);
        }
        else
        {
            _narrowest = MathF.Max(_narrowest, width);
        }

        return below;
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
        (_width, _height) = (width, height);
        (_sizeRead, _narrowest, _widest) = (false, 0, float.PositiveInfinity);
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
        LabelStart = -1;
        LabelEnd = -1;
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
        foreach (PartStore part in AllParts)
        {
            part.Begin();
        }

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
    /// doesn't call it gives the window back its own title (<c>WindowOptions.Title</c>). Set only when it changes.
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
        foreach (PartStore part in AllParts)
        {
            part.Finish();
        }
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
        if (desc.Disabled
            || desc.Paint.IsGlass
            || desc.Paint.Gradient != GradientKind.None
            || Pictures[desc.Picture].Image != null)
        {
            return;
        }

        if (desc.Paint.Fill.A > 0)
        {
            behind = ColorF.Over(behind, desc.Paint.Fill);
        }

        if (desc.FirstChild < 0)
        {
            if (desc.HasText && Fields[desc.Field].Editor == null && desc.Paint.TextColor.A >= 0.99f && index != 0)
            {
                desc.Paint.TextColor = desc.Paint.TextColor.ReadableOn(behind, desc.Text.Size >= 24 ? 3f : 4.5f);
            }

            return;
        }

        bool painted = false;
        int onPill = CoveredByIndicator(in desc, out ColorF pill);
        for (int childIndex = desc.FirstChild; childIndex >= 0; childIndex = Items[childIndex].NextSibling)
        {
            ref ElementDesc<TMsg> child = ref Items[childIndex];
            // A popup or a dialog is drawn above everything on its own fill: what it holds is on that, not unknown.
            if (!(child.Layout.Absolute && painted) || Overlays[child.Overlay].Shown)
            {
                ReadableText(childIndex, childIndex == onPill ? ColorF.Over(behind, pill) : behind);
            }

            // Only a sibling in the flow counts: decorations placed absolutely don't span what's over them.
            bool fills = child.Paint.Fill.A > 0
                || child.Paint.Gradient != GradientKind.None
                || Pictures[child.Picture].Image != null;
            painted |= fills && !child.Layout.Absolute;
        }
    }

    // The selected item of a segmented control or droplet tab list, which layout puts the pill behind, and the pill's
    // fill: what's in the item is on that, not on the track. -1 with none selected, or a pill of glass.
    private int CoveredByIndicator(in ElementDesc<TMsg> desc, out ColorF pill)
    {
        pill = default;
        if (Controls[desc.Control].Roving != Roving.Segments && !Controls[desc.Control].Droplet)
        {
            return -1;
        }

        int selected = -1;
        for (int childIndex = desc.FirstChild; childIndex >= 0; childIndex = Items[childIndex].NextSibling)
        {
            ref ElementDesc<TMsg> child = ref Items[childIndex];
            if (Controls[child.Control].TabIndicator)
            {
                pill = child.Paint.IsGlass ? default : child.Paint.Fill;
            }
            else if (Controls[child.Control].Checked && selected < 0)
            {
                selected = childIndex;
            }
        }

        return pill.A > 0 ? selected : -1;
    }

    /// <summary>The root element (fills the window). Style it like any other element.</summary>
    public Element<TMsg> Root => new(this, 0);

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
        if (parentDesc.Text.Language != 0)
        {
            // In an element of a language of its own (Language("ar")): its words are in it too.
            desc.Text.Language = parentDesc.Text.Language;
            desc.Text.Direction = parentDesc.Text.Direction;
            desc.DirectionSet = parentDesc.DirectionSet;
        }

        if (!parentDesc.HasText)
        {
            // A container's font and the way its text runs are those of the text in it.
            desc.Text.Font = parentDesc.Text.Font;
            desc.Text.Direction = parentDesc.Text.Direction;
            desc.DirectionSet = parentDesc.DirectionSet;
        }
        else
        {
            // A text's font is its own, but the menu of a button is in the container the button is in.
            int around = _depth - 2;
            while (around > 0 && Items[_stack[around]].HasText)
            {
                around--;
            }

            if (around >= 0)
            {
                desc.Text.Font = Items[_stack[around]].Text.Font;
            }
        }

        desc.SourceFile = _sourceFile;
        desc.SourceLine = _sourceLine;
        desc.SourceMember = _sourceMember;
        _sourceFile = null;
        return index;
    }

    /// <summary>
    /// How many containers a page may have inside one another. Laying out and the rest go down a page a call a level,
    /// and past about 560 that overflows a thread's 1 MB stack, which ends the app with nothing to say where.
    /// </summary>
    internal const int MaxNesting = 400;

    private InvalidOperationException TooDeep(int index)
    {
        // A control's own parts have no line: that of the control.
        string? file = Items[index].SourceFile;
        int line = Items[index].SourceLine;
        for (int above = _depth - 1; file == null && above > 0; above--)
        {
            file = Items[_stack[above]].SourceFile;
            line = Items[_stack[above]].SourceLine;
        }

        string at = file != null ? $" at {ElementInspection.ShortPath(file)}:{line}" : "";
        return new InvalidOperationException(
            $"The container{at} is inside {MaxNesting} others, as many as a page may have: is a part of the page "
            + "describing itself?");
    }

    // The line the next element was described at, set by the public builder the app called. A builder the framework
    // calls inside another (Row in Button) leaves it, so the outer one's line stays and a control's parts get none.
    private string? _sourceFile;
    private int _sourceLine;
    private string? _sourceMember;
    private string? _appFile;       // the last of the app's files seen
    private string? _frameworkFile; // and of the framework's

    private void Source(string file, int line, string member)
    {
        // The compiler gives every call in a file the same string, so a file is looked at once and not at each element.
        if (!ReferenceEquals(file, _appFile))
        {
            if (ReferenceEquals(file, _frameworkFile))
            {
                return;
            }

            if (file.Length == 0 || file.StartsWith(FrameworkSource, StringComparison.Ordinal))
            {
                _frameworkFile = file;
                return;
            }

            _appFile = file;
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
        // .../src/CushtyUI/UI/Ui.cs: three folders up, with the separator the compiler used.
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
        return index;
    }

    internal VirtualWindow Push(int index)
    {
        FlushStyledSpans();
        ref ElementDesc<TMsg> desc = ref Items[index];
        ref readonly ControlDesc control = ref Controls[desc.Control];
        // A container opens as it's made; Open on it again after its settings were chained takes the key and the
        // virtual rows set since, as long as nothing was added to it yet.
        bool open = _depth > 1 && _stack[_depth - 1] == index;
        if (open && desc.ChildCount > 0)
        {
            ref readonly ListDesc known = ref Lists[desc.List];
            return known.Virtual
                ? AppRows(in known, new VirtualWindow(known.First, known.End))
                : default;
        }

        if (!open)
        {
            if (_depth > MaxNesting)
            {
                throw TooDeep(index);
            }

            if (_depth == _stack.Length)
            {
                Array.Resize(ref _stack, _stack.Length * 2);
            }

            _stack[_depth++] = index;
        }

        if (!Lists[desc.List].Virtual)
        {
            return default;
        }

        ref ListDesc list = ref Lists.Of(ref desc.List, ref desc.Parts);
        float stride = list.RowHeight + desc.Layout.Gap;
        if (control.State is ListRows { Fresh: true } fresh && desc.Layout.StickToEnd)
        {
            // Not laid out yet and starting at its end: the rows a window's height or two above the end.
            int from = fresh.RowAt(
                Math.Max(
                    0, fresh.TopOf(fresh.Count) + (fresh.Count * desc.Layout.Gap) - (2 * _height)), desc.Layout.Gap);
            list.First = Math.Min(from, fresh.Count);
            list.End = fresh.Count;
            return new VirtualWindow(list.First, list.End);
        }

        VirtualWindow? found = null;
        if (Windows != null)
        {
            desc.Path = OpenPath();
            found = control.State != null
                ? Windows.WindowFor(control.State, list.Count, stride, _height)
                : Windows.WindowFor(desc.Path, list.Count, stride, _height);
        }

        VirtualWindow window = found
            ?? new VirtualWindow(0, Math.Min(list.Count, (int)MathF.Ceiling(_height / stride) * 2));
        list.First = window.First;
        list.End = window.End;
        return AppRows(in list, window);
    }

    // Caps the caller's virtual window to VirtualDataCount when a composite control reserves trailing virtual rows
    // (such as a loading row added on close).
    private static VirtualWindow AppRows(in ListDesc list, VirtualWindow window)
    {
        if (list.DataCount >= list.Count)
        {
            return window;
        }

        int end = Math.Min(window.End, list.DataCount);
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
        if (Scopes[Items[top].Scope].OnCloseToo is { } onCloseToo)
        {
            onCloseToo(this, new Element<TMsg>(this, top));
        }

        if (Scopes[Items[top].Scope].OnClose is { } onClose)
        {
            onClose(this, new Element<TMsg>(this, top));
        }

        int labelTarget = Scopes[Items[top].Scope].LabelTo - 1;
        if (labelTarget >= 0)
        {
            ref readonly SemanticsDesc closed = ref Semantics[Items[top].Semantics];
            ref readonly SemanticsDesc outer = ref Semantics[Items[labelTarget].Semantics];
            if ((closed.Label != null || closed.LabelLength > 0) && outer.Label == null && outer.LabelLength == 0)
            {
                GiveLabel(ref Items[top], ref Items[labelTarget]);
            }
        }

        int closeOuter = Scopes[Items[top].Scope].CloseOuter - 1;
        _depth--;

        ref ElementDesc<TMsg> desc = ref Items[top];
        if (Spans[desc.Span].IsParagraph)
        {
            // Its text is the spans' text, which they appended one after another: up to the last span's end, not the
            // arena's, which may hold the next element's text already (a styled paragraph's spans are made late).
            int end = desc.TextStart;
            for (int span = desc.FirstChild; span >= 0; span = Items[span].NextSibling)
            {
                if (!Spans[Items[span].Span].IsSpan)
                {
                    throw new InvalidOperationException("A Paragraph() holds only Span()s.");
                }

                end = Items[span].TextStart + Items[span].TextLength;
            }

            desc.TextLength = end - desc.TextStart;
        }

        return closeOuter;
    }

    private void GiveLabel(ref ElementDesc<TMsg> from, ref ElementDesc<TMsg> to)
    {
        Semantics.Of(ref to.Semantics, ref to.Parts); // made first: it may move the others
        ref SemanticsDesc given = ref Semantics.Of(ref from.Semantics, ref from.Parts);
        ref SemanticsDesc taker = ref Semantics.Of(ref to.Semantics, ref to.Parts);
        taker.Label = given.Label;
        taker.LabelStart = given.LabelStart;
        taker.LabelLength = given.LabelLength;
        taker.LabelIsFallback = given.LabelIsFallback;
        given.Label = null;
        given.LabelLength = 0;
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

    // A Guid's 128 bits folded to the 62 an id has, in the strings' space: its halves mixed, so two that differ in
    // either half differ here but for a chance as small as two strings' hashes meeting.
    public static long Of(Guid id)
    {
        Span<byte> bytes = stackalloc byte[16];
        id.TryWriteBytes(bytes);
        ulong low = System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(bytes);
        ulong high = System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(bytes[8..]);
        ulong mixed = (low * 0x9E37_79B9_7F4A_7C15UL) ^ high;
        return (long)((2UL << 62) | (mixed & 0x3FFF_FFFF_FFFF_FFFFUL));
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
public ref struct UiTextHandler<TMsg> where TMsg : struct
{
    private readonly Ui<TMsg> _ui;
    private readonly IFormatProvider? _provider;
    internal readonly int Start;

    // Where this text has reached. A hole that formats a text of its own, Text($"{Format($"{n}")} left"), leaves it in
    // the arena after this: each piece is written from here, over it.
    private int _end;

    /// <summary>Called by the compiler for a <c>$"..."</c> given as text.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public UiTextHandler(int literalLength, int formattedCount, Ui<TMsg> ui)
    {
        _ui = ui;
        _provider = AppLanguage.Culture; // a hole with no culture of its own: the language shown's numbers and dates
        Start = _end = ui.CharCount;
        ui.EnsureChars(literalLength + (formattedCount * 8));
    }

    /// <summary>Called by the compiler for a <c>$"..."</c> given as text.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public UiTextHandler(int literalLength, int formattedCount, Ui<TMsg> ui, IFormatProvider? provider)
        : this(literalLength, formattedCount, ui)
    {
        _provider = provider ?? AppLanguage.Culture;
    }

    /// <summary>Called by the compiler for a <c>$"..."</c> given as text.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public UiTextHandler(int literalLength, int formattedCount, Element<TMsg> element)
        : this(literalLength, formattedCount, element.Owner)
    {
    }

    /// <summary>Called by the compiler for a <c>$"..."</c> given as text.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public UiTextHandler(int literalLength, int formattedCount, Container<TMsg> container)
        : this(literalLength, formattedCount, ((Element<TMsg>)container).Owner)
    {
    }

    /// <summary>Called by the compiler for a <c>$"..."</c> given as text.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public UiTextHandler(int literalLength, int formattedCount, IUiHost<TMsg> host)
        : this(literalLength, formattedCount, host.CurrentUi)
    {
    }

    /// <summary>Called by the compiler for a <c>$"..."</c> given as text.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public UiTextHandler(int literalLength, int formattedCount, IUiHost<TMsg> host, IFormatProvider? provider)
        : this(literalLength, formattedCount, host.CurrentUi, provider)
    {
    }

    /// <summary>Called by the compiler for the words between holes.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public void AppendLiteral(string value) => AppendFormatted(value.AsSpan());

    /// <summary>Called by the compiler for a hole.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public void AppendFormatted(string? value) => AppendFormatted(value.AsSpan());

    /// <summary>Called by the compiler for a hole.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public void AppendFormatted(ReadOnlySpan<char> value)
    {
        _ui.CharCount = _end;
        _ui.AppendChars(value);
        _end = _ui.CharCount;
    }

    /// <summary>A phrase of the app's in a sentence of the page's: <c>$"{Strings.Due(date)} · {project}"</c>.</summary>
    public void AppendFormatted(Phrase value)
    {
        _ui.CharCount = _end;
        _ui.AppendPhrase(value, _provider);
        _end = _ui.CharCount;
    }

    /// <summary>Called by the compiler for a hole.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public void AppendFormatted<T>(T value) => AppendFormatted(value, null);

    /// <summary>Called by the compiler for a hole.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public void AppendFormatted<T>(T value, string? format)
    {
        _ui.CharCount = _end;
        _ui.AppendValue(value, format, _provider);
        _end = _ui.CharCount;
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
