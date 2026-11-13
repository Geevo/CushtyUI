using System.Numerics;
using System.Runtime.InteropServices;

namespace GpuCs.Scene;

/// <summary>
/// A rounded, optionally bordered rectangle. This exact layout is uploaded to the GPU as an
/// instance, so it is kept blittable and 16-byte aligned (96 bytes).
/// Coordinates are logical pixels; the renderer applies the DPI scale.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 16)]
public struct QuadPrimitive
{
    public Vector4 Bounds;       // x, y, width, height
    public Vector4 CornerRadii;  // top-left, top-right, bottom-right, bottom-left; glyphs: atlas x, y, w, h (texels)
    public Vector4 Background;   // straight RGBA; glyphs: text colour
    public Vector4 BorderColor;  // straight RGBA
    public Vector4 Clip;         // x, y, width, height
    public float BorderWidth;
    public float Opacity;
    /// <summary><see cref="KindRect"/>, <see cref="KindGlyph"/> (an 8-bit atlas coverage mask) or <see cref="KindColorGlyph"/> (a premultiplied colour atlas image).</summary>
    public float Kind;
    private float _pad1;

    public const int SizeInBytes = 96;
    public const float KindRect = 0;
    public const float KindGlyph = 1;
    public const float KindColorGlyph = 2;
}
