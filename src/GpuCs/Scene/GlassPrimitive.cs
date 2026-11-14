using System.Numerics;
using System.Runtime.InteropServices;

namespace GpuCs.Scene;

/// <summary>
/// The look of a glass quad (<see cref="QuadPrimitive.KindGlass"/>), uploaded to the GPU as is (64 bytes). Its tint is
/// the quad's <see cref="QuadPrimitive.Background"/>; lengths are logical px.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 16)]
public struct GlassPrimitive
{
    /// <summary>Blur (Gaussian sigma of the backdrop), lens depth (how far in the edge reads), lens width (the band
    /// along the edge that bends), chroma (0..1, how far the colour channels split in the lens).</summary>
    public Vector4 Lens;
    /// <summary>x: saturation of the backdrop (1 = as is). y: minimum contrast ratio against <see cref="Text"/> (0 =
    /// none). z: set by the renderer (the backdrop layer). w: unused.</summary>
    public Vector4 Look;
    /// <summary>The colour of text drawn on the glass (straight RGBA), for the contrast minimum.</summary>
    public Vector4 Text;
    /// <summary>Rim light colour (straight RGBA; alpha is its strength).</summary>
    public Vector4 Rim;

    public const int SizeInBytes = 64;
}
