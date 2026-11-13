namespace GpuCs.Compositing;

/// <summary>Destination for compositor commands (the app→render queue, or a compositor directly in tests).</summary>
public interface ICompositorSink
{
    void Send(in CompositorCommand command);
}
