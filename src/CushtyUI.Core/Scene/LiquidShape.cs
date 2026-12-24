using System.Numerics;
using System.Runtime.InteropServices;

namespace CushtyUI.Scene;

/// <summary>
/// One shape of a liquid group (<see cref="QuadPrimitive.KindLiquid"/>), uploaded to the GPU as is (48 bytes).
/// Lengths are logical px.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 16)]
internal struct LiquidShape
{
    /// <summary>x, y, width, height.</summary>
    public Vector4 Rect;
    /// <summary>Straight RGBA: the shape's fill (a glass group's tint).</summary>
    public Vector4 Fill;
    /// <summary>x: corner radius. y: opacity. z, w: unused.</summary>
    public Vector4 Params;

    public const int SizeInBytes = 48;
}
