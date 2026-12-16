using System.Numerics;
using GpuCs.Compositing;
using GpuCs.Imaging;
using GpuCs.Motion;
using GpuCs.Platform;
using GpuCs.Scene;
using GpuCs.Text;

namespace GpuCs.UI;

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
    public int VDataCount;             // without the rows past the data, a loading row
    public float VRowHeight;
    public int[]? VHeaders;         // VirtualHeaders(): the tree's own copy, ascending
    public int VHeaderCount;
    public float VHeaderHeight;
    public int VFirst, VEnd;        // the window the last description realised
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
    public bool Spellcheck;         // a text field or document whose words are checked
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
    public int FindKey;             // a document: the matches and blocks its highlights were last sent for
    // a document: the current match last scrolled into view (its find version and start)
    public long FindShown;
    public bool FindRoot;           // a document listed in _findRoots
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
    public bool HasLinkMessage;      // a document given a link message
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
    public Transform2D SentTransform;
    public Role Role;               // as described (None = worked out when the semantic tree is read)
    public bool Checked;
    public Roving Roving;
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
    public bool PressGoesOn;
    public bool IsDefault;          // the button Enter presses in its dialog
    public bool Invalid;            // a field whose value is wrong (Error, Field)
    public bool Busy;               // what it holds is still loading
    public bool Scrim;              // a dialog's scrim: placed over the whole window
    public bool Modal;              // a dialog: centred in the window; holds the keyboard and the pointer
    public bool ControlPopup;       // a popup the control round it opens and closes
    public bool RovingStart;        // where Tab enters the group it's in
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
    public DocumentPart Part;           // a document (its state is in _controls) or a block of one
    public bool TellsClick;             // a click tells the IClickTarget in _controls
    public byte Level;                  // how deep it is, from 1: a heading, 1 to 6, a tree's row; 0 for none
    public bool Masked;                 // a password's text: shown as dots, not copied
    public bool EscapeClears;           // a text field: Escape empties it before it leaves it
    public int LayoutVersion;           // a layout of the app's own: as it was when described
}
