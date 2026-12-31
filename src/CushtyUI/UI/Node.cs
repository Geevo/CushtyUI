using System.Numerics;
using CushtyUI.Compositing;
using CushtyUI.Imaging;
using CushtyUI.Motion;
using CushtyUI.Platform;
using CushtyUI.Scene;
using CushtyUI.Text;

namespace CushtyUI;

/// <summary>
/// An element as the tree keeps it from one update to the next: its place, what its last description said, where layout
/// put it, and what the compositor was last sent of it.
/// </summary>
internal struct Node
{
    public Features Parts;          // the features the last render gave it: all of them when it is new
    public long Key;
    public int Parent;
    public int FirstChild;
    public int NextSibling;
    public uint Generation;
    public uint StaysGeneration;    // == _generation: this update describes it, though it may not be matched yet
    public uint Made;               // which node made in this tree it is: a visual id's slot is used again
    public bool Alive;
    public bool IsNew;
    public uint JumpGeneration;     // == _generation: this update it moved at once, and its contents go with it
    public uint SpringGeneration;   // == _generation: this update it moves on a spring, and what keeps its place
                                    //   in it goes on that spring
    public Vector2 Jump;            // how far it moved this update
    public int RowIndex;            // a virtual list's row: its index when last described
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
    public float TurnsWithin;       // the width its children are mirrored in where it scrolls sideways: its content's
    public float SentTurnedOver;    //   and how much wider that is than it, as last sent: where its start is
    public bool RightToLeft;        // its content runs right to left, as the window's language or its own Flow says
    public bool Mirrors;            //   and is placed mirrored, its sides swapped (not in a sideways scroller)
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
    public bool HasSentEffects;     // it was sent a shadow, a gradient, a transform or glass: in _sentEffects
    public bool HasText;
    public int TextVersion;         // bumped whenever the shaped layout changes
    public bool HasSentText;
    public bool NewWords;           // it shows other words than were last sent
    public int SentTextVersion;
    public Vector4 SentTextBox;     // content origin (relative to the visual) and size
    public int FirstSentLine;       // the lines sent, up to EndSentLine: all of them but for a long field
    public int EndSentLine;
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
    public VirtualList? List;       // its rows, null until it is given any; read and set through the V* below
    public bool SentStick;          // StickToEnd() as last sent with the extent
    public bool RevealGroup;        // has ShowOnHover elements below it that it shows while hovered
    public bool HasSharers;         // has SharesHover elements below it that follow its hover and press
    public float ScrollY;           // presented scroll offset, from the snapshot
    public bool ShowsPlaceholder;   // a text field showing its placeholder (dimmed, caret at 0)
    public TextLayout? TextLayout;  // its text as shaped and laid out, null for none
    public Field? Field;            // the text field it is, null for none: Fields keeps it
    public DrawnField? Drawn;       // its colours and line numbers, null for a plain one: FieldDrawing keeps them
    public MarkSet? Marks;          // what is marked on its text, null for nothing: Marks keeps it
    public float WrapAt;            // a wrapping container: the line length it was last arranged to, if WrapKnown
    public bool WrapKnown;          // arranged once: a line of 0, a box narrower than its padding, is a length too
    public float WrapCross;         // and the depth of its lines measured at that length
    public bool HasLinkMessage;      // a document given a link message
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
    // visual id of the scroller this one's children follow sideways (FollowSideways)
    public int SentScrollFollow;
    public bool PinnedCells;           // a row whose cells were last told which are pinned
    public bool HasFollower;           // holds an element that goes sideways with a scroller beside it
    public bool RingsForParent;
    public ScrollFollowMode SentPin;   // a row's cell (PinCells): held at an end, or under those
    public Vector2 SentPinLimits;
    public bool Sticky;             // held at its scroller's top (Sticky()); drawn after the scroller's content
    public float StickyTop;         // how far below the top it's held
    public int SentStickTo;         // the scroller it was last told to stick to (visual id), 0 for none
    public Vector2 SentStickLimits;
    public bool AlphaGroup;     // has had an opacity other than 1: its children are placed under it to inherit it
    public bool TransformGroup; // has had a transform: its children are placed under it to be drawn through it
    public Role Role;               // as described (None = worked out when the semantic tree is read)
    public bool Checked;
    public Roving Roving;
    public int OptionIndex;
    public bool TabIndicator;       // a tab list's underline: placed under the selected tab by layout
    public bool Droplet;            // a tab list whose indicator covers the selected tab, as a segmented control's
    public bool RingsFocus;         // draws the focus ring of the text field directly inside it
    public bool NoFocusRing;        // its focus shows another way (a caret)
    public bool HasOwnMotion;       // it loops or has a transition: in _ownMotions
    // arrange scratch: its share would pass its max (or fall short of its min), so it takes CappedAt and the rest
    // share what is left
    public bool GrowCapped;
    public float CappedAt;
    public bool PressGoesOn;
    public bool IsDefault;          // the button Enter presses in its dialog
    public bool Invalid;            // a field whose value is wrong (Error, Field)
    public bool Busy;               // what it holds is still loading
    public bool Untranslated;       // its words are the same in every language: check untranslated passes them
    public bool Scrim;              // a dialog's scrim: placed over the whole window
    public bool Modal;              // a dialog: centred in the window; holds the keyboard and the pointer
    public bool ControlPopup;       // a popup the control round it opens and closes
    public bool RovingStart;        // where Tab enters the group it's in
    public bool DismissOnScrim;     // a press outside the dialog sends its dismiss message
    public float DialogTop;         // a dialog placed this far from the window's top; 0 in the middle
    public bool FillsWindow;        // a dialog over the whole window, to its edges
    public bool HasProgress;
    public float Progress;          // 0..1, or -1: indeterminate
    public bool OwnDisabled;        // Disabled() on this element (dimmed)
    public bool Disabled;           // effective: its own or an ancestor's
    // inside a shut expander (or another Inert element): no input, not in the semantic tree
    public bool Inert;
    // a tray icon or something in one: inert in the window, but in the semantic tree and clicked through it
    public bool Tray;
    // ReadOnly(), its own or an ancestor's, and not turned off otherwise: no input, as Disabled, but read as
    // read-only
    public bool ReadOnly;
    public bool HasPicture;         // it shows, or has shown, an image, an icon or a plot: in _pictures
    public bool HasScrolled;
    public bool HasContextMenu;
    public bool HasMiddleClick;
    public Vector2 ReportedScroll;  // an OnScroll scroller's offset when its message was last sent
    public bool HasChange;
    public KeyChord Shortcut;
    public bool HasPoint;           // a popup at Point (window px) instead of beside its anchor
    public Vector2 Point;
    public bool AtCaret;            // a popup at the focused text's caret,
    public int CaretBack;           // or this many characters before it
    public bool Follow;             // a drag preview: at Point, clamped without flipping, never hit
    public bool HasPointer;         // a tooltip: by Pointer, where the pointer rested (window logical px)
    public Vector2 Pointer;
    public bool Draggable;
    public WindowPart WindowPart;   // WindowDrag() or a caption button
    public DragAxis DragAxis;
    public bool DropGap;
    public bool MainPart;           // what it's in is focused and scrolled through it
    public bool NamesParent;        // its words name what it's in
    public bool NamedByParent;      // it has the name of what it's in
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
    public bool ContinuesText;      // asked to be one text with the paragraph before it: Nodes.NextPiece says if it is
    public long KeptSpansVersion;   // a StyledText paragraph's text and looks when it last took its spans
    public int KeptChildClip;       // and the clip its spans had then
    // a run of its parent paragraph: gets that paragraph's glyphs for its characters
    public bool IsSpan;
    public int SpanStart, SpanEnd;  // a span's characters in its paragraph's text
    public TextDecoration Decoration;
    public bool Selectable;
    public bool HasSelectAll, HasCopy; // OnSelectAll(), OnCopy() on a Selectable() element
    public int GridColumns, GridRows;  // a grid's tracks as described (in Grids: columns, then rows)
    public int GridColumnsN, GridRowsN; // and as placed, with the implicit ones its children needed
    public int CellColumn, CellRow;     // a grid child's cell, 0-based, as placed
    public DocumentPart Part;           // a document (its state is in _tags) or a block of one
    public bool TellsClick;             // a click tells the IClickTarget in _tags
    public byte Level;                  // how deep it is, from 1: a heading, 1 to 6, a tree's row; 0 for none
    public int LayoutVersion;           // a layout of the app's own: as it was when described

    // A virtual list's rows, as fields of its own: what isn't a list reads the defaults of an empty one. The first set
    // makes them, so set none on an element that isn't a list.

    public int VCount
    {
        readonly get => (List ?? VirtualList.None).Count;
        set => (List ??= VirtualList.Take()).Count = value;
    }

    public int VDataCount
    {
        readonly get => (List ?? VirtualList.None).DataCount;
        set => (List ??= VirtualList.Take()).DataCount = value;
    }

    public float VRowHeight
    {
        readonly get => (List ?? VirtualList.None).RowHeight;
        set => (List ??= VirtualList.Take()).RowHeight = value;
    }

    public int[]? VHeaders
    {
        readonly get => (List ?? VirtualList.None).Headers;
        set => (List ??= VirtualList.Take()).Headers = value;
    }

    public int VHeaderCount
    {
        readonly get => (List ?? VirtualList.None).HeaderCount;
        set => (List ??= VirtualList.Take()).HeaderCount = value;
    }

    public float VHeaderHeight
    {
        readonly get => (List ?? VirtualList.None).HeaderHeight;
        set => (List ??= VirtualList.Take()).HeaderHeight = value;
    }

    public int VFirst
    {
        readonly get => (List ?? VirtualList.None).First;
        set => (List ??= VirtualList.Take()).First = value;
    }

    public int VEnd
    {
        readonly get => (List ?? VirtualList.None).End;
        set => (List ??= VirtualList.Take()).End = value;
    }

    public ListRows? VRows
    {
        readonly get => (List ?? VirtualList.None).Rows;
        set => (List ??= VirtualList.Take()).Rows = value;
    }

    public int VRowsVersion
    {
        readonly get => (List ?? VirtualList.None).RowsVersion;
        set => (List ??= VirtualList.Take()).RowsVersion = value;
    }

    public long ShiftedUntil
    {
        readonly get => (List ?? VirtualList.None).ShiftedUntil;
        set => (List ??= VirtualList.Take()).ShiftedUntil = value;
    }

    public bool VRowsSwapped
    {
        readonly get => (List ?? VirtualList.None).RowsSwapped;
        set => (List ??= VirtualList.Take()).RowsSwapped = value;
    }

    public double VOrigin
    {
        readonly get => (List ?? VirtualList.None).Origin;
        set => (List ??= VirtualList.Take()).Origin = value;
    }

    public double SentOrigin
    {
        readonly get => (List ?? VirtualList.None).SentOrigin;
        set => (List ??= VirtualList.Take()).SentOrigin = value;
    }

    public double SentDocExtent
    {
        readonly get => (List ?? VirtualList.None).SentDocExtent;
        set => (List ??= VirtualList.Take()).SentDocExtent = value;
    }
}
