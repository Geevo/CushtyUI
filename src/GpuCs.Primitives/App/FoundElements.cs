using GpuCs.UI;

namespace GpuCs;

// What an app asked to show of elements a search found: those to scroll into view after the next render, and the one
// to light for a while. Made by the first such request, so an app that never searches carries none of it.
internal sealed class FoundElements<TMsg> where TMsg : struct
{
    private readonly List<ElementLocator> _reveals = [];
    private ElementLocator _highlight;
    private BoxShadow _glow;
    private double _seconds;
    private double _until = double.NaN; // from the render that finds it; NaN until then

    public void Reveal(ElementLocator element) => _reveals.Add(element);

    public void Highlight(ElementLocator element, BoxShadow glow, double seconds)
    {
        _highlight = element;
        _glow = glow;
        _seconds = seconds;
        _until = double.NaN;
    }

    // After a render: the elements asked for scrolled to, the highlight put on what it names or taken off when its
    // time is up. What wasn't found is said in `missed`.
    public void Run(ElementTree<TMsg> tree, Ui<TMsg> ui, double now, Action<string> missed)
    {
        foreach (ElementLocator element in _reveals)
        {
            if (!tree.RevealCentred(tree.Locate(element), now))
            {
                missed("ScrollIntoView(element): the element isn't in the window");
            }
        }

        _reveals.Clear();
        if (_highlight.IsNone)
        {
            return;
        }

        if (double.IsNaN(_until))
        {
            // Not there (a row not realised, a view not placed): nothing to light, so no time to keep.
            int found = tree.Locate(_highlight);
            if (found < 0)
            {
                _highlight = default;
                return;
            }

            _until = now + _seconds;
            tree.Mark(found, _glow);
            KeepTime(ui);
        }
        else if (now >= _until)
        {
            _highlight = default;
            tree.Mark(-1, default);
        }
    }

    // Asks the render for the time the highlight comes off: each render that still has one asks again.
    public void KeepTime(Ui<TMsg> ui)
    {
        if (!_highlight.IsNone && double.IsFinite(_until))
        {
            ui.RenderAt(_until);
        }
    }
}
