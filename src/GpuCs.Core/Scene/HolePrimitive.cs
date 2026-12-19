using System.Numerics;

namespace GpuCs.Scene;

/// <summary>
/// Where the system draws in the scene's place (a web page): what the scene drew before quad <see cref="Quad"/> is
/// under it, what it draws from there on is over it. In the same terms as a quad's box.
/// </summary>
public struct HolePrimitive
{
    /// <summary>The first quad drawn over it.</summary>
    public int Quad;
    /// <summary>The visual it's in place of.</summary>
    public int Id;
    /// <summary>Index into <see cref="Scene.Transforms"/> (0: none).</summary>
    public int Transform;
    /// <summary>Its box: x, y, width, height in logical px, in its transform's space.</summary>
    public Vector4 Bounds;
    /// <summary>Its corners' radii: top left, top right, bottom right, bottom left.</summary>
    public Vector4 CornerRadii;
    /// <summary>What its clips leave of it, as <see cref="QuadPrimitive.Clip"/>.</summary>
    public Vector4 Clip;
    /// <summary>The rounding of the clip's corners.</summary>
    public Vector4 ClipRadii;
    /// <summary>Its opacity, its groups' included.</summary>
    public float Opacity;
}

/// <summary>
/// The places the system draws in a scene (<see cref="Scene.Holes"/>), made by the first: an app that never shows a
/// web page keeps none of it.
/// </summary>
public sealed class SceneHoles
{
    private HolePrimitive[] _holes = new HolePrimitive[2];
    private int _count;

    /// <summary>The holes, in the order they're drawn.</summary>
    public ReadOnlySpan<HolePrimitive> All => _holes.AsSpan(0, _count);

    /// <summary>The scene is drawn again: no holes yet.</summary>
    public void Clear() => _count = 0;

    /// <summary>Adds a place the system draws in, under the quads of <paramref name="scene"/> added after it.</summary>
    public void Add(Scene scene, in HolePrimitive hole)
    {
        if (_count == _holes.Length)
        {
            Array.Resize(ref _holes, _holes.Length * 2);
        }

        _holes[_count] = hole;
        _holes[_count++].Quad = scene.QuadCount;
    }
}
