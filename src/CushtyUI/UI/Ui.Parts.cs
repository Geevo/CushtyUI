using System.Numerics;
using CushtyUI.Collections;
using CushtyUI.Imaging;
using CushtyUI.Motion;
using CushtyUI.Platform;
using CushtyUI.Text;

namespace CushtyUI;

// What an element is made of. ElementDesc has what every element has: its identity, its place in the tree, its layout,
// its paint, its text and whether it takes input. Everything else is a feature, and a feature's settings are a part of
// their own, all of them together, which ElementDesc has only the slot of. So a feature costs the elements that use it
// and no others, and a new one is a new part. Every part is kept in a PartStore of Ui's, made by the first setting
// an element has of it and read the same way whether the element has it or not.

/// <summary>
/// The features an element can have, one for each part. The first setting an element has of one marks it, so the tree
/// takes the features an element has or had last time (<c>TakeDescription</c>) and none of the others. The paint takes
/// <see cref="Extras"/>, the text <see cref="Span"/>, and <see cref="Scope"/> is the builder's own.
/// </summary>
[Flags]
internal enum Features : uint
{
    None = 0,
    Handlers = 1 << 0,
    Input = 1 << 1,
    Extras = 1 << 2,
    Scope = 1 << 3,
    Control = 1 << 4,
    Semantics = 1 << 5,
    Focus = 1 << 6,
    Overlay = 1 << 7,
    Tooltip = 1 << 8,
    Field = 1 << 9,
    Span = 1 << 10,
    List = 1 << 11,
    Section = 1 << 12,
    Picture = 1 << 13,
    Motion = 1 << 14,
    Drag = 1 << 15,
    Sticky = 1 << 16,
    Grid = 1 << 17,
    Width = 1 << 18,
    All = (1 << 19) - 1,
}

/// <summary>What is done to every part, whatever it holds.</summary>
internal abstract class PartStore(Features feature)
{
    /// <summary>The feature it has the settings of, marked on an element given its first.</summary>
    public Features Feature => feature;

    /// <summary>A render begins: no element has the part yet.</summary>
    public abstract void Begin();

    /// <summary>A render is described: what the last one left in slots this one didn't fill is let go.</summary>
    public abstract void Finish();

    /// <summary>Gives back what it grew to for a larger page.</summary>
    public abstract void Trim();
}

/// <summary>One feature's settings for the elements of a render that have any: a slot each, reused every render.
/// </summary>
internal sealed class PartStore<T>(Features feature) : PartStore(feature) where T : struct
{
    private const int Least = 16;

    // The first slot is never given out: an element with none of the feature has slot 0, and reads all defaults there.
    private T[] _parts = new T[Least];
    private int _count = 1;
    private int _reached = 1; // the most slots filled since what's past the last render's was cleared

    /// <summary>The part in a slot, to read: all defaults in slot 0.</summary>
    public ref readonly T this[int slot] => ref _parts[slot];

    /// <summary>
    /// An element's part, to set, made on first use. Hold the reference no longer than the setting of it: another
    /// element's first may move them.
    /// </summary>
    public ref T Of(ref int slot, ref Features parts)
    {
        if (slot == 0)
        {
            slot = Add();
            parts |= Feature;
        }

        return ref _parts[slot];
    }

    private int Add()
    {
        if (_count == _parts.Length)
        {
            Array.Resize(ref _parts, _count * 2);
        }

        _parts[_count] = default;
        return _count++;
    }

    public override void Begin()
    {
        _reached = Math.Max(_reached, _count);
        _count = 1;
    }

    public override void Finish()
    {
        if (_reached > _count)
        {
            Array.Clear(_parts, _count, _reached - _count);
        }

        _reached = _count;
    }

    public override void Trim()
    {
        int size = Capacity.Trimmed(_parts.Length, _count, Least);
        if (size < _parts.Length)
        {
            Array.Resize(ref _parts, size);
        }
    }
}

/// <summary>The messages an element delivers. What it does with the pointer and keys is <see cref="InputDesc{TMsg}"/>.
/// </summary>
internal struct HandlerDesc<TMsg> where TMsg : struct
{
    public bool HasClick; // OnClick(): not set for a control's own message, which Click holds too
    public bool HasDismiss;
    public bool HasChange; // OnChange(): not set for a list's edges message, which Change holds too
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
    public TMsg Dismiss;         // OnDismiss(): a popup's Escape or press outside
    public TMsg Change;          // OnChange(): a text field's text edited by the user
    public TMsg ContextMenu;     // OnContextMenu(): right click, Menu key, Shift+F10
    public TMsg MiddleClick;     // OnMiddleClick(): a press of the middle button
    public TMsg Scrolled;        // OnScroll(): a scroller's offset changed, however it moved
    public TMsg Drop;            // OnDrop(): an in-app drag released over it
    public TMsg Resize;          // OnResize(): its laid-out size changed
    public TMsg Moved;           // Virtualize(rows, edges, moved): the row at the top of its view changed
    public TMsg FileDrop;        // OnFileDrop(): files or text dropped from another app
    public TMsg SelectAll, Copy; // OnSelectAll(), OnCopy(): Ctrl+A and Ctrl+C there go to the app
    public TMsg LinkMessage;     // a document's OnLink: Ctrl+K or Ctrl+click on a link
}

/// <summary>What an element is to the elements inside it that it was made with: a control's outer element.</summary>
internal struct ScopeDesc<TMsg> where TMsg : struct
{
    // Each 1 + the element's index, 0 for none.
    public int KeyTo;      // the one a Key() on this names: a control's outer element, when it hands back its body
    public int LabelTo;    // the one that gets this one's accessible label as it closes
    public int CloseOuter; // the outermost of the open elements this one owns, closed when it closes
    public int TextTo;     // the label a text setting on this goes to: an icon button's, a row of no text
    public int IconTo;     // the icon that takes its text colour too
    public Action<Ui<TMsg>, Element<TMsg>>? OnClose;    // static finalizer invoked while this scope is still open
    public Action<Ui<TMsg>, Element<TMsg>>? OnCloseToo; // a second one, the page's on a control with its own: first
}

/// <summary>What an element is to a control: the control itself, or one of the pieces it is made of.</summary>
internal struct ControlDesc
{
    public object? State;      // the control's state, or a Tag; Click holds its message
    public bool TellsClick;    // a click tells State, an IClickTarget, OptionIndex before its message
    public int OptionIndex;    // which of the control's pieces it is
    public DocumentPart Part;  // a text of several paragraphs (State), or one of them (OptionIndex)
    public long DocumentShape; // a document: what its blocks were described from (DocumentState.ShapeVersion)
    public int LayoutVersion;  // Layout(): the state's as it was described with (a change re-lays it out)
    public bool MainPart;      // MainPart(): stands for what it's in when that is focused or scrolled by its id
    public bool Checked;       // a checkbox or switch that is on, a radio or tab that is selected
    public bool HasProgress;   // a progress bar or spinner: Progress is 0..1, or -1 when indeterminate
    public float Progress;
    public Roving Roving;       // a radio group or tab list: one Tab stop, arrows move within it
    public bool RovingStart;    // RovingStart(): where Tab enters the group it's in
    public TabLook TabLook;     // a tab list's look, which its tabs take
    public bool TabIndicator;   // a tab list's underline, placed by layout under the selected tab
    public bool Droplet;        // a tab list whose indicator is a droplet over the whole tab, not an underline
    public bool AccentPill;     // a segmented control whose active pill uses AccentFill and OnAccent text
    public bool KeepsSelection; // a selected row or list item: a fill the app gives it is for when it isn't
    public bool HasHeldFill, HasHeldHoverFill; // the app's fills while KeepsSelection, given if it's turned off
    public ColorF HeldFill, HeldHoverFill;
}

/// <summary>What a screen reader is told an element is, besides its text.</summary>
internal struct SemanticsDesc
{
    public Role Role;                   // explicit or set by a control builder; None = worked out by the tree
    public byte Level;                  // how deep it is, from 1: a heading, 1 to 6, a tree's row; 0 for none
    public string? Label;               // accessible name (Label(), or a text field's placeholder)
    public int LabelStart, LabelLength; // Label(span): the name in this render's chars, when Label is null
    public bool LabelIsFallback;        // Label is the placeholder: LabelledBy beats it
    public bool NamesParent;            // NamesParent(): its words name what it's in
    public bool NamedByParent;          // NamedByParent(): it has the name of what it's in
    public long LabelledBy;             // key of the element whose words name this one (0 = none)
    public long DescribedBy;            // key of the element whose words describe this one (0 = none)
    public string? Description;
    public bool Invalid; // Error(): a field whose value is wrong
    public bool Busy;    // Busy(): what it holds is still loading
    public bool Untranslated; // Untranslated(): its words are meant to be as they are in every language
    public string? Language;  // Language("ar"): its words are in this language, not the window's
}

/// <summary>How an element takes the focus, its shortcut and a press, besides its handlers.</summary>
internal struct FocusDesc
{
    public KeyChord Shortcut;   // Shortcut(): sends Click when pressed anywhere in the window
    public bool IsDefault;      // Default(): the button Enter presses in its dialog
    public bool RingsFocus;     // draws the focus ring of a text field directly inside it
    public bool RingsForParent; // RingsForParent(): shows the focus ring of the row it's in
    public bool NoFocusRing;    // shows its focus some other way (a caret): no ring
    public bool RevealOnAppear; // scrolled into view when it comes into a window already shown: a field's error
    public bool PressGoesOn;    // a press that closes a popup open over this one goes on to what it hit
}

/// <summary>A popup, a dialog, its scrim or a tooltip: laid out over the page.</summary>
internal struct OverlayDesc
{
    public bool Shown; // laid out against its anchor, painted above everything, unclipped
    public PopupPlacement Placement;
    public bool MatchAnchorWidth;
    public int AnchorVisual;   // explicit anchor (visual id); 0 = the parent
    public bool InWindow;      // OverWindow(): an overlay its pin places in the window, not beside an anchor
    public float WindowMargin; // and how far from the window's edges
    public bool HasPoint;      // a Popup placed at Point (window logical px) instead of beside its anchor
    public Vector2 Point;
    public bool AtCaret;       // AtCaret(): a Popup at the focused text's caret,
    public int CaretBack;      // or this many characters before it
    public bool Follow;     // a DragPreview: at Point, kept in the window without flipping, never hit
    public bool HasPointer; // a tooltip: by Pointer, where the pointer rested (window logical px)
    public Vector2 Pointer;
    public bool Scrim;          // a dialog's scrim: an overlay over the whole window
    public bool Modal;          // a dialog: an overlay centred in the window, holding the keyboard and pointer
    public float DialogTop;     // DialogTop(): a dialog this far from the window's top rather than in its middle
    public bool FillWindow;     // FillWindow(): a dialog over the whole window, to its edges
    public bool ControlPopup;   // ControlPopup(): the control round it opens and closes it
    public bool DismissOnScrim; // DismissOnScrim(): a press on a dialog's scrim sends its OnDismiss
}

/// <summary>An element's tooltip.</summary>
internal struct TooltipDesc
{
    public string? Text;
    public ImageSource? Image;
    public float ImageSize;
}

/// <summary>Text that is edited: a text field, or a document's.</summary>
internal struct FieldDesc
{
    public TextEditor? Editor;                    // a TextField: the app's editor (text, caret, selection, composition)
    public bool ShowsPlaceholder;                 // a TextField whose text is empty, showing its placeholder
    public bool ReadsEditor;                      // its text is the editor's own, not in the pass's characters
    public bool Masked;                           // a password's text: shown as dots, not copied
    public bool EscapeClears;                     // a text field: Escape empties it before it leaves it
    public bool Spellcheck;                       // a TextField or RichTextEditor whose words are checked
    public bool LineNumbers;                      // LineNumbers(): a multiline field numbers its lines in a gutter
    public bool NumbersInPadding;                 // LineNumbers(inPadding:): the gutter in the padding, not added
    public bool NumbersTaken;                     // the gutter is in the padding: met again, it isn't added twice
    public IReadOnlyList<StyledRun>? ColorRuns;   // TextColors(): a field's coloured stretches
    public int InkStart, InkCount;                // and their colours, in the pass's ink arena
    public IReadOnlyList<TextMark>? TextMarks;    // TextMarks(): a field's stretches with a wavy line under them
    public IReadOnlyList<TextMatch>? TextMatches; // TextMatches(): what a search found in a field, highlighted
    public int CurrentMatch;                      // and which of them is the current one, -1 for none
}

/// <summary>A paragraph of several styles, or one of the spans it is made of.</summary>
internal struct SpanDesc
{
    public bool IsParagraph;  // Paragraph(): its text is its spans' text, shaped and broken as one
    public long SpansVersion; // Paragraph(StyledText, looks): the same text and looks as last render, which
    public bool SpansKept;    // the paragraph keeps the spans of, so none were given
    public bool ContinuesText; // ContinuesText(): one text with the paragraph before it
    public bool IsSpan;       // Span(): a styled run of the enclosing paragraph
    public sbyte Script;      // Superscript() 1, Subscript() -1: a span lifted or lowered, and smaller
}

/// <summary>A virtualised list: how many rows, how tall, and which are described.</summary>
internal struct ListDesc
{
    public bool Virtual;
    public int Count;
    public int DataCount;
    public float RowHeight;
    public int First;
    public int End;
    public int[]? HeaderRows; // VirtualHeaders(): rows with a header above them, ascending
    public int HeaderCount;
    public float HeaderHeight;
}

/// <summary>RowsNearView: an element whose rows are keyed, and described only near the view.</summary>
internal struct SectionDesc
{
    public long Path;        // what the tree knows it by
    public int Start, Count; // its keys in Ui.SectionKeys
    public int First, End;   // the rows described
    public float Above;      // the padding added for the rows above them
}

/// <summary>What is drawn in an element's box: an image, an icon, a GPU surface or a plot.</summary>
internal struct PictureDesc
{
    public Compositing.SurfaceUpdate Surface;
    public ImageSource? Image;
    public ImageFit Fit;
    public bool Pixelated;       // an image's pixels shown when it's enlarged, not smoothed
    public VectorPath? IconPath; // drawn in the text colour, fitted into the element's box
    public PlotSeries? Plot;     // its line drawn in the text colour
    public float PlotWidth, PlotArea;
    public bool PlotEven;        // its area as strong at the bottom as at the top
}

/// <summary>How an element moves: Animate(), Snap(), a transition or a loop.</summary>
internal struct MotionDesc
{
    public bool Animated;
    public SpringSpec Spring;
    public bool Snap;
    public Transition Transition; // how it replaces the element with the same morph key
    public Vector4 Loop;          // looping motion run by the compositor: LoopKind, period (s), slide from, slide span
}

/// <summary>What dragging an element does: carries its payload, or moves the window.</summary>
internal struct DragDesc
{
    public bool Draggable; // Draggable(): a drag source carrying Payload
    public long Payload;
    public DragAxis DragAxis;     // Draggable(payload, axis): the drag moves only along this axis
    public bool DropGap;          // DropGap(): the place a dragged item would land, left out of Drag.Slot
    public WindowPart WindowPart; // WindowDrag() or a caption button: the host moves, maximizes or closes the window
}

/// <summary>Sticky(): an element held at its scroller's top while its parent shows.</summary>
internal struct StickyDesc
{
    public bool On;
    public float Top; // Sticky(top:): held this far below the top, under another held element
}

/// <summary>A grid's tracks, in the pass's track arena.</summary>
internal struct GridDesc
{
    public int ColumnStart, ColumnCount;
    public int RowStart, RowCount;
}

/// <summary>What Below asked about an element's width this pass.</summary>
internal struct WidthDesc
{
    public Vector4 Asks; // the widths asked about, up to four
    public int AskCount;
    public float Answered; // the width those answers were given from
}

public sealed partial class Ui<TMsg>
{
    internal readonly PartStore<HandlerDesc<TMsg>> Handlers = new(Features.Handlers);
    internal readonly PartStore<InputDesc<TMsg>> Inputs = new(Features.Input);
    internal readonly PartStore<PaintExtras> Extras = new(Features.Extras);
    internal readonly PartStore<ScopeDesc<TMsg>> Scopes = new(Features.Scope);
    internal readonly PartStore<ControlDesc> Controls = new(Features.Control);
    internal readonly PartStore<SemanticsDesc> Semantics = new(Features.Semantics);
    internal readonly PartStore<FocusDesc> Focuses = new(Features.Focus);
    internal readonly PartStore<OverlayDesc> Overlays = new(Features.Overlay);
    internal readonly PartStore<TooltipDesc> Tooltips = new(Features.Tooltip);
    internal readonly PartStore<FieldDesc> Fields = new(Features.Field);
    internal readonly PartStore<SpanDesc> Spans = new(Features.Span);
    internal readonly PartStore<ListDesc> Lists = new(Features.List);
    internal readonly PartStore<SectionDesc> Sections = new(Features.Section);
    internal readonly PartStore<PictureDesc> Pictures = new(Features.Picture);
    internal readonly PartStore<MotionDesc> Motions = new(Features.Motion);
    internal readonly PartStore<DragDesc> Drags = new(Features.Drag);
    internal readonly PartStore<StickyDesc> Stickies = new(Features.Sticky);
    internal readonly PartStore<GridDesc> Grids = new(Features.Grid);
    internal readonly PartStore<WidthDesc> Widths = new(Features.Width);

    // Every part, for what is done to them all: a part that isn't here is never begun again.
    private PartStore[] AllParts => field ??=
    [
        Handlers, Inputs, Extras, Scopes, Controls, Semantics, Focuses, Overlays, Tooltips, Fields, Spans, Lists,
        Sections, Pictures, Motions, Drags, Stickies, Grids, Widths,
    ];
}
