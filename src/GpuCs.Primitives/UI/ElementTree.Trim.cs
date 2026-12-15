using GpuCs.Collections;

namespace GpuCs.UI;

public sealed partial class ElementTree<TMsg>
{
    /// <summary>Spare text layouts kept through a trim, the newest; a page that needs more makes them again.</summary>
    private const int SpareTextsKept = 64;

    private const int MinimumNodes = 256;

    /// <summary>How many nodes the tree's arrays hold room for (tests).</summary>
    internal int NodeCapacity => _nodes.Length;

    /// <summary>The array of nodes itself, to see it collected once it's let go (tests).</summary>
    internal object NodeArray => _nodes;

    /// <summary>
    /// After a rest (the host's, about 10 s with nothing to do): gives back what the tree and
    /// <paramref name="ui"/>'s buffers grew to for a page larger than the one shown now. The arrays kept by node
    /// shrink to the highest live node, the spare text layouts to the newest few, the description's buffers to what
    /// the last render used. Nothing shown changes; an array shrinks only when it holds four times what it uses.
    /// </summary>
    public void Trim(Ui<TMsg> ui)
    {
        int live = _highWater;
        while (live > 0 && !_nodes[live - 1].Alive)
        {
            live--;
        }

        if (live < _highWater)
        {
            // Free nodes past the last live one are forgotten, so the next node made past it is made new.
            int kept = 0;
            for (int i = 0; i < _freeCount; i++)
            {
                if (_free[i] < live)
                {
                    _free[kept++] = _free[i];
                }
            }

            _freeCount = kept;
            _highWater = live;
        }

        int nodes = Capacity.Trimmed(_nodes.Length, live, MinimumNodes);
        if (nodes < _nodes.Length)
        {
            ResizeNodes(nodes);
            if (_tabPosition.Length > nodes)
            {
                _tabPosition = [];
            }
        }

        int free = Capacity.Trimmed(_free.Length, _freeCount, 64);
        if (free < _free.Length)
        {
            Array.Resize(ref _free, free);
        }

        TrimSpareTexts();
        Capacity.TrimExcess(_byKey, 256);
        ui.Trim();
        _chars = ui.Chars;
        _renderTracks = ui.Tracks;
        _renderInputs = ui.Inputs;
        _renderHandlers = ui.Handlers;
        _renderExtras = ui.Extras;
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
