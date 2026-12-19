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
