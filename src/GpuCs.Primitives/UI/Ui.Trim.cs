using GpuCs.Collections;

namespace GpuCs.UI;

public sealed partial class Ui<TMsg>
{
    /// <summary>
    /// Gives back what the description's buffers grew to for a page larger than the one shown now, keeping what the
    /// last render described (the tree reads its text, tracks, inputs and handlers between renders). After a rest; see
    /// <see cref="ElementTree{TMsg}.Trim"/>.
    /// </summary>
    internal void Trim()
    {
        int items = Capacity.Trimmed(Items.Length, Count, 256);
        if (items < Items.Length)
        {
            Array.Resize(ref Items, items);
        }

        int chars = Capacity.Trimmed(Chars.Length, CharCount, 1024);
        if (chars < Chars.Length)
        {
            Array.Resize(ref Chars, chars);
        }

        int tracks = Capacity.Trimmed(Tracks.Length, TrackCount, 64);
        if (tracks < Tracks.Length)
        {
            Array.Resize(ref Tracks, tracks);
        }

        int inputs = Capacity.Trimmed(Inputs.Length, InputCount, 16);
        if (inputs < Inputs.Length)
        {
            Array.Resize(ref Inputs, inputs);
        }

        int handlers = Capacity.Trimmed(Handlers.Length, HandlerCount, 16);
        if (handlers < Handlers.Length)
        {
            Array.Resize(ref Handlers, handlers);
        }

        int extras = Capacity.Trimmed(Extras.Length, ExtrasCount, 16);
        if (extras < Extras.Length)
        {
            Array.Resize(ref Extras, extras);
        }
    }
}
