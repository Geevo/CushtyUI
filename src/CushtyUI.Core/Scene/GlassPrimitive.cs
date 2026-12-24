using System.Numerics;
using System.Runtime.InteropServices;

namespace CushtyUI.Scene;

/// <summary>
/// The look of a glass quad (<see cref="QuadPrimitive.KindGlass"/>), uploaded to the GPU as is (80 bytes). Its tint is
/// the quad's <see cref="QuadPrimitive.Background"/>; lengths are logical px.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 16)]
internal struct GlassPrimitive
{
    /// <summary>Blur (Gaussian sigma of the backdrop), lens depth (how far in the edge reads), lens width (the band
    /// along the edge that bends), chroma (0..1, how far the colour channels split in the lens).</summary>
    public Vector4 Lens;
    /// <summary>x: saturation of the backdrop (1 = as is). y: minimum contrast ratio against <see cref="Text"/> (0 =
    /// none). z: set by the renderer (the backdrop layer). w: magnification (how far the middle of the glass reads
    /// towards its own middle, as a fraction of the distance from it).</summary>
    public Vector4 Look;
    /// <summary>The colour of text drawn on the glass (straight RGBA), for the contrast minimum.</summary>
    public Vector4 Text;
    /// <summary>Rim light colour (straight RGBA; alpha is its strength).</summary>
    public Vector4 Rim;
    /// <summary>x: haze (0..1, how far the backdrop is veiled towards the rim colour, as frosted glass is milky). y:
    /// texture (how far, in logical px, a rough surface bends what is behind). z: texture scale (logical px between
    /// its bumps). w: grain (0..1, the strength of the fine static noise of a matt surface).</summary>
    public Vector4 Surface;

    public const int SizeInBytes = 80;
}
