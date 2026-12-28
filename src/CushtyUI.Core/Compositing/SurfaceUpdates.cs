namespace CushtyUI.Compositing;

internal readonly record struct SurfaceUpdate(Func<IGpuSurface>? Create, object? State, bool Animate)
{
    public bool Same(in SurfaceUpdate other) =>
        Create == other.Create && ReferenceEquals(State, other.State) && Animate == other.Animate;
}

// One entry per SetSurface, in command order. Keep managed references out of the command ring. The consumer
// takes them only when it reaches the matching command, even if the producer is already on a later update.
internal sealed class SurfaceUpdates(uint maxTextureSide)
{
    private readonly Queue<SurfaceUpdate> _pending = new();

    // A single RGBA8 colour attachment up to 64 MiB.
    public int MaxSide { get; } = (int)Math.Min(maxTextureSide, 4096u);

    public void Add(in SurfaceUpdate update)
    {
        lock (_pending)
        {
            _pending.Enqueue(update);
        }
    }

    public SurfaceUpdate Take()
    {
        lock (_pending)
        {
            return _pending.Dequeue();
        }
    }
}

// The identity stays with the visual through changes of state and through its exit animation.
internal sealed class SurfaceContent(Func<IGpuSurface> create)
{
    public Func<IGpuSurface> Create { get; } = create;
    public object? State;
    public bool Animate;
}
