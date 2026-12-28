namespace CushtyUI.Compositing;

/// <summary>Destination for compositor commands (the app→render queue, or a compositor directly in tests).</summary>
internal interface ICompositorSink
{
    SurfaceUpdates? SurfaceUpdates => null;

    void Send(in CompositorCommand command);
}
