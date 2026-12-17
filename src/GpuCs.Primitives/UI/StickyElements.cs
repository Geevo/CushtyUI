using System.Numerics;
using GpuCs.Compositing;

namespace GpuCs.UI;

/// <summary>The <c>Sticky()</c> elements: each is held at the top of its scroller while its section is in view.
/// </summary>
internal sealed class StickyElements(Nodes nodes, Sender sender)
{
    // How far a sticky direct child of its scroller may be held: as far as anything scrolls.
    private const float StuckForGood = 1e9f;

    private readonly List<int> _stickies = []; // as of the last render

    /// <summary>An update begins: the sticky elements are those it finds.</summary>
    public void Clear() => _stickies.Clear();

    public void Add(int node) => _stickies.Add(node);

    /// <summary>After a layout: sends where each is held and how far, if that changed.</summary>
    /// <summary>
    /// Tells each Sticky() element where it's held: from how far down its scroller's content it's laid out, for as far
    /// as its parent goes on below it.
    /// </summary>
    public void Sync()
    {
        foreach (int index in _stickies)
        {
            ref Node node = ref nodes[index];
            int scroller = -1;
            if (node.Alive && node.Sticky)
            {
                scroller = node.Parent;
                while (scroller >= 0 && (nodes[scroller].Layout.Scroll & ScrollMode.Vertical) == 0)
                {
                    scroller = nodes[scroller].Parent;
                }
            }

            Vector2 limits = default;
            if (scroller >= 0)
            {
                ref Node view = ref nodes[scroller];
                ref Node parent = ref nodes[node.Parent];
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
            sender.Send(CompositorCommand.ScrollFollow(index + 1, stickTo, sender.Now, mode, limits.X, limits.Y));
        }
    }
}
