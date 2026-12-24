using System.Numerics;
using System.Runtime.CompilerServices;
using CushtyUI.Imaging;

namespace CushtyUI;

// Lines and arrows between two points of the element they are in, for diagrams and canvases.
public sealed partial class Ui<TMsg> where TMsg : struct
{
    private const float ShortestHead = 8;
    private const float HeadPerWidth = 4;
    // How far the shaft runs in under the head, so that no gap shows where their edges are softened.
    private const float HeadOverlap = 0.5f;

    private static readonly VectorPath ArrowHead = VectorPath.Parse("M0 0L10 5L0 10Z", 10);

    /// <summary>
    /// A straight line with round ends from (<paramref name="x0"/>, <paramref name="y0"/>) to
    /// (<paramref name="x1"/>, <paramref name="y1"/>), counted as <c>Absolute(x, y)</c> counts, in the element it is
    /// in. It is <paramref name="width"/> px wide in <paramref name="color"/>, the theme's muted text colour with
    /// none. It moves with its points at once, a click goes through it, and a screen reader passes it by.
    /// </summary>
    private Element<TMsg> LineCore(
        float x0, float y0, float x1, float y1, ColorF? color = null, float width = 2,
        [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        float radius = width / 2;
        float length = Vector2.Distance(new Vector2(x0, y0), new Vector2(x1, y1));
        // Its round ends are centred on the points, so that lines meeting at a point join round.
        return Between(x0 - radius, y0, x1 - x0, y1 - y0, length + width, width, radius)
            .Radius(radius)
            .Fill(color ?? Theme.MutedText);
    }

    /// <summary>
    /// A line as <c>Line</c> draws, with an arrow's head at its end: its tip is at (<paramref name="x1"/>,
    /// <paramref name="y1"/>). The head is 8 px long, or 4 times <paramref name="width"/> when that is more.
    /// </summary>
    private Element<TMsg> ArrowCore(
        float x0, float y0, float x1, float y1, ColorF? color = null, float width = 2,
        [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        ColorF ink = color ?? Theme.MutedText;
        float length = Vector2.Distance(new Vector2(x0, y0), new Vector2(x1, y1));
        float head = MathF.Min(length, MathF.Max(ShortestHead, width * HeadPerWidth));
        float shaft = MathF.Max(0, length - head + HeadOverlap);
        bool mirrors = OpenElementMirrors();
        Element<TMsg> arrow = Between(x0, y0, x1 - x0, y1 - y0, length, head, 0);
        using (Open(arrow))
        {
            bool offGrid = Items[arrow.Index].Layout.OffGrid;
            Element<TMsg> line = BoxCore().Id(0).Decorative().Absolute(0, (head - width) / 2).Size(shaft, width)
                .Fill(ink);
            Items[line.Index].Layout.OffGrid = offGrid;
            Element<TMsg> tip = IconCore(mirrors ? ArrowHead.Turned : ArrowHead).Id(1).Decorative()
                .Absolute(length - head, 0).Size(head, head).TextColor(ink);
            Items[tip.Index].Layout.OffGrid = offGrid;
        }

        return arrow;
    }

    // A box lying along a line: its middle left, moved in by inset, is where the line starts, and it is turned there.
    private Element<TMsg> Between(float x, float y, float dx, float dy, float length, float height, float inset)
    {
        float degrees = MathF.Atan2(dy, dx) * (180 / MathF.PI);
        float origin = length > 0 ? inset / length : 0;
        if (OpenElementMirrors())
        {
            // It is placed from the right there and runs to the left.
            degrees = -degrees;
            origin = 1 - origin;
        }

        Element<TMsg> box = BoxCore().Decorative().HitTest(false).Snap()
            .Absolute(x, y - (height / 2)).Size(length, height)
            .Rotate(degrees).TransformOrigin(origin, 0.5f);
        // A level or upright line keeps to whole pixels, where its edges are sharp; a sloping one's ends stay where
        // they were given, for the next line to meet.
        Items[box.Index].Layout.OffGrid = dx != 0 && dy != 0;
        return box;
    }

    // Whether what goes in the open element is placed from its right, as ElementLayout works out once it is laid out.
    private bool OpenElementMirrors()
    {
        ref ElementDesc<TMsg> open = ref Items[_stack[_depth - 1]];
        if ((open.Layout.Scroll & ScrollMode.Horizontal) != 0 && Controls[open.Control].Roving != Roving.Tabs)
        {
            return false;
        }

        for (int level = _depth - 1; level >= 0; level--)
        {
            Flow flow = Items[_stack[level]].Layout.Flow;
            if (flow == Flow.Language)
            {
                break;
            }

            if (flow != Flow.Inherit)
            {
                return flow == Flow.RightToLeft;
            }
        }

        return AppLanguage.IsRightToLeft;
    }
}
