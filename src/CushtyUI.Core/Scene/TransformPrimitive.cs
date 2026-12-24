using System.Numerics;
using System.Runtime.InteropServices;

namespace CushtyUI.Scene;

/// <summary>
/// A transform quads are drawn through (uploaded to the GPU as is, 48 bytes). It maps the quads' own logical
/// coordinates to the window's: screen = (x·M11 + y·M21 + M31, x·M12 + y·M22 + M32), as <see cref="Matrix3x2"/> does.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 16)]
internal struct TransformPrimitive
{
    /// <summary>M11, M12, M21, M22.</summary>
    public Vector4 Linear;
    /// <summary>M31, M32 (translation, logical px); z: window px per local px, for anti-aliasing; w unused.</summary>
    public Vector4 Translation;
    /// <summary>Clip in window coordinates (logical x, y, w, h): the clip outside the outermost transform.</summary>
    public Vector4 ScreenClip;

    public const int SizeInBytes = 48;

    public static TransformPrimitive From(in Matrix3x2 matrix, RectF screenClip)
    {
        float determinant = MathF.Abs((matrix.M11 * matrix.M22) - (matrix.M12 * matrix.M21));
        return new TransformPrimitive
        {
            Linear = new Vector4(matrix.M11, matrix.M12, matrix.M21, matrix.M22),
            Translation = new Vector4(matrix.M31, matrix.M32, MathF.Sqrt(determinant), 0),
            ScreenClip = new Vector4(screenClip.X, screenClip.Y, screenClip.Width, screenClip.Height),
        };
    }
}
