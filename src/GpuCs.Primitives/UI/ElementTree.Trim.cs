using GpuCs.Collections;

namespace GpuCs.UI;

public sealed partial class ElementTree<TMsg>
{
    /// <summary>Spare text layouts kept through a trim, the newest; a page that needs more makes them again.</summary>
    private const int SpareTextsKept = 64;

    /// <summary>How many nodes the tree's arrays hold room for (tests).</summary>
    internal int NodeCapacity => _nodes.Capacity;

    /// <summary>The array of nodes itself, to see it collected once it's let go (tests).</summary>
    internal object NodeArray => _nodes.Array;

    /// <summary>
    /// After a rest (the host's, about 10 s with nothing to do): gives back what the tree and
    /// <paramref name="ui"/>'s buffers grew to for a page larger than the one shown now. The arrays kept by node
    /// shrink to the highest live node, the spare text layouts to the newest few, the description's buffers to what
    /// the last render used, and what was kept for more marks goes. Nothing shown changes; an array shrinks only when
    /// it holds four times what it uses.
    /// </summary>
    public void Trim(Ui<TMsg> ui)
    {
        _nodes.Trim();
        if (_clicks.Length != _nodes.Capacity)
        {
            ResizeBeside(_nodes.Capacity);
            if (_tabPosition.Length > _nodes.Capacity)
            {
                _tabPosition = [];
            }
        }

        TrimSpareTexts();
        _marks.Trim();
        _fields.Trim();
        _fieldDrawing.Trim();
        ui.Trim();
        _chars = ui.Chars;
        _renderTracks = ui.Tracks;
        _renderKeyBindings = ui.KeyBindings;
        if (_callSiteKeys.Length > ui.Items.Length)
        {
            _callSiteKeys = new long[ui.Items.Length];
        }
    }

    private void TrimSpareTexts()
    {
        if (_spareTextCount > SpareTextsKept)
        {
            int dropped = _spareTextCount - SpareTextsKept;
            Array.Copy(_spareTexts, dropped, _spareTexts, 0, SpareTextsKept);
            Array.Clear(_spareTexts, SpareTextsKept, dropped);
            _spareTextCount = SpareTextsKept;
        }

        int spares = Capacity.Trimmed(_spareTexts.Length, _spareTextCount, 16);
        if (spares < _spareTexts.Length)
        {
            Array.Resize(ref _spareTexts, spares);
        }
    }
}
