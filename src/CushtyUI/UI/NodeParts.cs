using System.Numerics;
using CushtyUI.Compositing;
using CushtyUI.Imaging;
using CushtyUI.Motion;

namespace CushtyUI;

// What the tree keeps of an element that few have, each kind in a NodeStore of its own rather than in Node, which
// every element pays for.

/// <summary>The effects an element was last sent with: its shadow, gradient, transform, glass and liquid.</summary>
internal struct SentEffects
{
    public BoxShadow Shadow;
    public GradientKind Gradient;
    public ColorF GradientTo;
    public float GradientAngle;
    public float GradientStart;
    public float StripeWidth;
    public bool HasTransform;       // Transform was sent: until then it is the identity
    public Transform2D Transform;
    public bool IsGlass;
    public GlassStyle Glass;
    public ColorF GlassText;
    public float LiquidBlend;
    public int LiquidGroup;         // visual id of the liquid group it was sent as a member of
}

/// <summary>How an element comes in, in the update it does, and what takes the place of one that goes.</summary>
internal struct Arrival
{
    public int MorphFrom;           // 1 + index in _morphFrom this update when it starts from a morph source
    public int ReplacedBy;          // 1 + the node that took its key this update (a button that became a spinner)
    public bool ReplacerLoops;      //   and whether that one loops
    public uint MorphGeneration;    // == _generation: this update it (or an ancestor) morphs, its contents
    public Vector2 MorphShift;      //   start shifted by this (the source's corner less its own)
    public SpringSpec MorphSpec;
    public RectF MorphSource;       //   the rect it morphs from, when it is the element that replaces another
    // == _generation: it comes into a list whose rows move, from EnterShift off its place
    public uint EnterGeneration;
    public float EnterShift;
    public bool EnterFades;         //   and fades in (it was inserted, not carried in from past the window)
}

/// <summary>A motion of an element's own besides its spring.</summary>
internal struct OwnMotion
{
    public Transition Transition;   // how it replaces the element with the same morph key
    public Vector4 SentLoop;        // the looping motion last sent (SetLoop)
}

/// <summary>The last picture sent (image, icon, plot or GPU surface) and its natural size.</summary>
internal struct SentPicture
{
    public SurfaceUpdate Surface;
    public int ImageId;
    public ImageFit Fit;
    public bool Pixelated;
    public ImageState ImageState;
    public bool HasImagePixels;    // a DDS can gain atlas pixels while its state stays Ready
    public int PathId;
    public VectorPath? IconPath;    // the icon's path, held while shown: the registry holds paths only weakly
    public int PlotId, PlotVersion; // a Plot's series and its version when last sent
    public float PlotWidth, PlotArea;
    public bool PlotEven;
    public Vector2 Size;            // a loaded image's natural size, or an icon's view box, in logical px
    // the width an image or icon with an auto height was last given: its height follows it
    public float AspectAt;
}

/// <summary>The rows of a virtual list, or of any scroller sent a range longer than its layout.</summary>
internal sealed class VirtualList
{
    /// <summary>What an element that isn't a list reads: never set.</summary>
    public static readonly VirtualList None = new();

    // Those of lists gone, blank, for the next: a combo box opened again and again makes no new one.
    [ThreadStatic] private static VirtualList? s_spare;
    private VirtualList? _nextSpare;

    public int Count;
    public int DataCount;           // without the rows past the data, a loading row
    public float RowHeight;
    public int[]? Headers;          // VirtualHeaders(): the tree's own copy, ascending
    public int HeaderCount;
    public float HeaderHeight;
    public int First, End;          // the window the last description realised
    // Virtualize(rows, edges): rows of their own heights, measured as they're laid out
    public ListRows? Rows;
    public int RowsVersion;         // its Version as last laid out
    public long ShiftedUntil;       // a snapshot frame: offsets presented before it may not have the last shift yet
    // another ListRows took the list over (another chat): put it back where it was read
    public bool RowsSwapped;
    // A list of measured rows taller than BandLength is laid out from an origin near the view, in the document's
    // pixels: its rows, its extent and the offset the compositor keeps are from there, so they stay where a float
    // counts whole pixels however long the document is.
    public double Origin;
    public double SentOrigin, SentDocExtent; // as last sent with SetScrollRange; 0 for none

    /// <summary>A blank one: one a list let go, or a new one.</summary>
    public static VirtualList Take()
    {
        if (s_spare is not { } spare)
        {
            return new VirtualList();
        }

        s_spare = spare._nextSpare;
        spare._nextSpare = null;
        return spare;
    }

    /// <summary>The element is gone: what its list held goes, and the rest waits for the next list.</summary>
    public static void LetGo(ref VirtualList? list)
    {
        if (list is not { } gone)
        {
            return;
        }

        list = null;
        gone.Clear();
        gone._nextSpare = s_spare;
        s_spare = gone;
    }

    private void Clear()
    {
        Count = DataCount = HeaderCount = First = End = RowsVersion = 0;
        RowHeight = HeaderHeight = 0;
        Headers = null;
        Rows = null;
        ShiftedUntil = 0;
        RowsSwapped = false;
        Origin = SentOrigin = SentDocExtent = 0;
    }
}
