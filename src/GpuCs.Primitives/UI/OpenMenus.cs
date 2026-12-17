namespace GpuCs.UI;

/// <summary>What has the focus back when a popup closes, or -1 for nothing, and whether it showed no ring.</summary>
internal readonly record struct FocusReturn(int Node, bool Quiet);

/// <summary>
/// The popups that took the keyboard, outermost first, each with what had the focus when it opened, for the focus to
/// go back there. It moves no focus of itself.
/// </summary>
internal sealed class OpenMenus(Nodes nodes, Popups popups)
{
    private readonly List<(int Popup, FocusReturn Back)> _opened = [];

    /// <summary>The last that opened and is still open, or -1.</summary>
    public int Last => _opened.Count > 0 ? _opened[^1].Popup : -1;

    /// <summary><paramref name="popup"/> took the keyboard.</summary>
    public void Open(int popup, FocusReturn back) => _opened.Add((popup, back));

    /// <summary>
    /// Takes out those that have closed, from the last. False when none has; <paramref name="back"/> is what the
    /// outermost of them took the focus from.
    /// </summary>
    public bool TakeClosed(out FocusReturn back)
    {
        back = new FocusReturn(-1, Quiet: false);
        bool closed = false;
        while (_opened.Count > 0 && (Last < 0 || !popups.HoldsKeys(Last)))
        {
            back = _opened[^1].Back;
            _opened.RemoveAt(_opened.Count - 1);
            closed = true;
        }

        return closed;
    }

    /// <summary>
    /// The focus goes to <paramref name="node"/>, out of the popups it isn't in: it goes back there when they close.
    /// True if there were any.
    /// </summary>
    public bool LeaveFor(int node)
    {
        bool left = false;
        for (int i = _opened.Count - 1; i >= 0 && !nodes.IsInside(node, _opened[i].Popup); i--)
        {
            _opened[i] = (_opened[i].Popup, new FocusReturn(node, Quiet: false));
            left = true;
        }

        return left;
    }

    /// <summary>Element <paramref name="index"/> is going: it is no open popup, nor has the focus back.</summary>
    public void Forget(int index)
    {
        for (int i = 0; i < _opened.Count; i++)
        {
            (int popup, FocusReturn back) = _opened[i];
            if (popup == index || back.Node == index)
            {
                _opened[i] = (popup == index ? -1 : popup, back.Node == index ? back with { Node = -1 } : back);
            }
        }
    }
}
