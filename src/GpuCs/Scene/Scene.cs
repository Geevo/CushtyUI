namespace GpuCs.Scene;

/// <summary>
/// The flat, ordered list of primitives produced for one frame. Storage is reused across frames,
/// so after warm-up building a scene does not allocate.
/// </summary>
public sealed class Scene
{
    private QuadPrimitive[] _quads = new QuadPrimitive[256];
    private int _count;
    private TransformPrimitive[] _transforms = new TransformPrimitive[16];
    private int _transformCount = 1; // 0: identity, never used by the shader

    public int QuadCount => _count;

    /// <summary>Current storage, in quads. It only grows, by doubling, when a frame needs more than ever before.</summary>
    public int Capacity => _quads.Length;

    /// <summary>Times the storage grew (each one allocates once; see <see cref="Capacity"/>).</summary>
    public int Growths { get; private set; }

    public ReadOnlySpan<QuadPrimitive> Quads => _quads.AsSpan(0, _count);

    /// <summary>Transforms quads refer to by index; index 0 is the identity (no transform).</summary>
    public ReadOnlySpan<TransformPrimitive> Transforms => _transforms.AsSpan(0, _transformCount);

    /// <summary>Stamped on every quad <see cref="AddQuad"/> returns (an index into <see cref="Transforms"/>).</summary>
    public int CurrentTransform { get; set; }

    public void Clear()
    {
        _count = 0;
        _transformCount = 1;
        CurrentTransform = 0;
    }

    /// <summary>Adds a transform and returns its index.</summary>
    public int AddTransform(in TransformPrimitive transform)
    {
        if (_transformCount == _transforms.Length)
        {
            Array.Resize(ref _transforms, _transforms.Length * 2);
            Growths++;
        }
        _transforms[_transformCount] = transform;
        return _transformCount++;
    }

    public ref QuadPrimitive AddQuad()
    {
        if (_count == _quads.Length)
        {
            Array.Resize(ref _quads, _quads.Length * 2);
            Growths++;
        }
        ref QuadPrimitive q = ref _quads[_count++];
        q = default;
        q.Transform = CurrentTransform;
        return ref q;
    }
}
