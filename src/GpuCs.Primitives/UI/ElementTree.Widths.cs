namespace GpuCs.UI;

// Container queries (Element.Below): the elements asked about their width, by path, so the next render's answers come
// from the width each was laid out at, and a layout that crosses a width asked about describes the window again.
public sealed partial class ElementTree<TMsg>
{
    private readonly Dictionary<long, int> _askedByPath = new(4);

    private void SyncWidthAsks(int index, ref ElementDesc<TMsg> desc)
    {
        ref readonly WidthDesc width = ref _render.Widths[desc.Width];
        ref Node node = ref _nodes[index];
        if (width.AskCount > 0)
        {
            _askedByPath[node.Path] = index;
        }
        else if (node.WidthAskCount > 0 && _askedByPath.TryGetValue(node.Path, out int asked) && asked == index)
        {
            _askedByPath.Remove(node.Path);
        }

        node.WidthAsks = width.Asks;
        node.WidthAskCount = width.AskCount;
        node.WidthAnswered = width.Answered;
    }

    float IVirtualWindows.LaidOutWidth(long path) =>
        _askedByPath.TryGetValue(path, out int node) && _nodes[node].HasRect ? _nodes[node].Rect.Width : float.NaN;

    /// <summary>
    /// True if an element asked <see cref="Element{TMsg}.Below"/> was laid out on the other side of a width it was
    /// asked about than it answered: describe the window again before it's shown.
    /// </summary>
    public bool WidthQueriesStale
    {
        get
        {
            foreach (KeyValuePair<long, int> entry in _askedByPath)
            {
                ref Node node = ref _nodes[entry.Value];
                if (!node.HasRect)
                {
                    continue;
                }

                for (int ask = 0; ask < node.WidthAskCount; ask++)
                {
                    float width = node.WidthAsks[ask];
                    if ((node.WidthAnswered < width) != (node.Rect.Width < width))
                    {
                        return true;
                    }
                }
            }

            return false;
        }
    }
}
