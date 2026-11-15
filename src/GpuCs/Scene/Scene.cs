using System.Numerics;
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
    private GlassPrimitive[] _glasses = new GlassPrimitive[4];
    private int _glassCount;
    private LiquidShape[] _liquids = new LiquidShape[8];
    private int _liquidCount;

    public int QuadCount => _count;

    /// <summary>Current storage, in quads. It only grows, by doubling, when a frame needs more than ever before.</summary>
    public int Capacity => _quads.Length;

    /// <summary>Times the storage grew (each one allocates once; see <see cref="Capacity"/>).</summary>
    public int Growths { get; private set; }

    public ReadOnlySpan<QuadPrimitive> Quads => _quads.AsSpan(0, _count);

    /// <summary>Transforms quads refer to by index; index 0 is the identity (no transform).</summary>
    public ReadOnlySpan<TransformPrimitive> Transforms => _transforms.AsSpan(0, _transformCount);

    /// <summary>Looks of glass quads, by <see cref="QuadPrimitive.Glass"/>.</summary>
    public ReadOnlySpan<GlassPrimitive> Glasses => _glasses.AsSpan(0, _glassCount);

    /// <summary>Shapes of liquid quads, from <see cref="QuadPrimitive.LiquidStart"/>.</summary>
    public ReadOnlySpan<LiquidShape> LiquidShapes => _liquids.AsSpan(0, _liquidCount);

    /// <summary>Stamped on every quad <see cref="AddQuad"/> returns (an index into <see cref="Transforms"/>).</summary>
    public int CurrentTransform { get; set; }

    /// <summary>Stamped on every quad <see cref="AddQuad"/> returns: the rounding of its clip's corners.</summary>
    public Vector4 CurrentClipRadii { get; set; }

    public void Clear()
    {
        _count = 0;
        _transformCount = 1;
        _glassCount = 0;
        _liquidCount = 0;
        CurrentTransform = 0;
        CurrentClipRadii = default;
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

    /// <summary>Adds a glass look and returns its index.</summary>
    public int AddGlass(in GlassPrimitive glass)
    {
        if (_glassCount == _glasses.Length)
        {
            Array.Resize(ref _glasses, _glasses.Length * 2);
            Growths++;
        }
        _glasses[_glassCount] = glass;
        return _glassCount++;
    }

    /// <summary>Adds a liquid shape and returns its index.</summary>
    public int AddLiquid(in LiquidShape shape)
    {
        if (_liquidCount == _liquids.Length)
        {
            Array.Resize(ref _liquids, _liquids.Length * 2);
            Growths++;
        }
        _liquids[_liquidCount] = shape;
        return _liquidCount++;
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
        q.ClipRadii = CurrentClipRadii;
        return ref q;
    }
}
