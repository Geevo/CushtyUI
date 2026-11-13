namespace GpuCs.Scene;

/// <summary>
/// The flat, ordered list of primitives produced for one frame. Storage is reused across frames,
/// so after warm-up building a scene does not allocate.
/// </summary>
public sealed class Scene
{
    private QuadPrimitive[] _quads = new QuadPrimitive[256];
    private int _count;

    public int QuadCount => _count;

    /// <summary>Current storage, in quads. It only grows, by doubling, when a frame needs more than ever before.</summary>
    public int Capacity => _quads.Length;

    /// <summary>Times the storage grew (each one allocates once; see <see cref="Capacity"/>).</summary>
    public int Growths { get; private set; }

    public ReadOnlySpan<QuadPrimitive> Quads => _quads.AsSpan(0, _count);

    public void Clear() => _count = 0;

    public ref QuadPrimitive AddQuad()
    {
        if (_count == _quads.Length)
        {
            Array.Resize(ref _quads, _quads.Length * 2);
            Growths++;
        }
        ref QuadPrimitive q = ref _quads[_count++];
        q = default;
        return ref q;
    }
}
