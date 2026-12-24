using System.Numerics;

namespace CushtyUI.Scene;

/// <summary>
/// Where the system draws in the scene's place (a web page): what the scene drew before quad <see cref="Quad"/> is
/// under it, what it draws from there on is over it. In the same terms as a quad's box.
/// </summary>
internal struct HolePrimitive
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
internal sealed class SceneHoles
{
    private HolePrimitive[] _holes = new HolePrimitive[2];

    /// <summary>The holes of <paramref name="scene"/>'s frame, in the order they're drawn.</summary>
    public ReadOnlySpan<HolePrimitive> Of(Scene scene) => _holes.AsSpan(0, scene.HoleCount);

    /// <summary>Adds a place the system draws in, under the quads of <paramref name="scene"/> added after it.</summary>
    public void Add(Scene scene, in HolePrimitive hole)
    {
        int count = scene.HoleCount;
        if (count == _holes.Length)
        {
            Array.Resize(ref _holes, _holes.Length * 2);
        }

        _holes[count] = hole;
        _holes[count].Quad = scene.QuadCount;
        scene.LastHole = scene.QuadCount;
        scene.HoleCount = count + 1;
    }
}
