using GpuCs.Compositing;

namespace GpuCs.UI;

/// <summary>
/// What a tree tells the compositor goes through here, and the time it says it at: that of the update or the input
/// being handled.
/// </summary>
internal sealed class Sender(ICompositorSink sink)
{
    /// <summary>When what is being handled happened.</summary>
    public double Now { get; set; }

    /// <summary>How many commands have gone since it was last set to 0.</summary>
    public int Count { get; set; }

    public void Send(in CompositorCommand command)
    {
        sink.Send(command);
        Count++;
    }
}
