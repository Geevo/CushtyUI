using System.Numerics;
using System.Runtime.InteropServices;

namespace GpuCs;

/// <summary>Axis-aligned rectangle in logical (DPI-independent) pixels.</summary>
[StructLayout(LayoutKind.Sequential)]
public readonly record struct RectF(float X, float Y, float Width, float Height)
{
    public float Right => X + Width;
    public float Bottom => Y + Height;
    public Vector2 Center => new(X + Width * 0.5f, Y + Height * 0.5f);

    public bool Contains(float px, float py) => px >= X && py >= Y && px < Right && py < Bottom;

    public static RectF FromCenter(float cx, float cy, float width, float height) =>
        new(cx - width * 0.5f, cy - height * 0.5f, width, height);

    public static RectF Infinite => new(-1e7f, -1e7f, 2e7f, 2e7f);

    public bool IsEmpty => Width <= 0 || Height <= 0;

    public RectF Intersect(RectF o)
    {
        float x0 = MathF.Max(X, o.X), y0 = MathF.Max(Y, o.Y);
        float x1 = MathF.Min(Right, o.Right), y1 = MathF.Min(Bottom, o.Bottom);
        return new RectF(x0, y0, MathF.Max(0, x1 - x0), MathF.Max(0, y1 - y0));
    }

    /// <summary>The smallest rect covering both.</summary>
    public RectF Union(RectF o)
    {
        float x0 = MathF.Min(X, o.X), y0 = MathF.Min(Y, o.Y);
        return new RectF(x0, y0, MathF.Max(Right, o.Right) - x0, MathF.Max(Bottom, o.Bottom) - y0);
    }

    public bool Intersects(RectF o) => X < o.Right && o.X < Right && Y < o.Bottom && o.Y < Bottom;

    public RectF Offset(float dx, float dy) => new(X + dx, Y + dy, Width, Height);
}

/// <summary>Straight (non-premultiplied) RGBA colour, components in 0..1, sRGB-encoded.</summary>
[StructLayout(LayoutKind.Sequential)]
public readonly record struct ColorF(float R, float G, float B, float A = 1f)
{
    public static ColorF FromRgb(uint rgb, float alpha = 1f) =>
        new(((rgb >> 16) & 0xFF) / 255f, ((rgb >> 8) & 0xFF) / 255f, (rgb & 0xFF) / 255f, alpha);

    public static ColorF Transparent => default;
    public static ColorF White => new(1, 1, 1);
    public static ColorF Black => new(0, 0, 0);

    public Vector4 ToVector4() => new(R, G, B, A);
}

/// <summary>Pixel snapping.</summary>
public static class PixelSnap
{
    /// <summary>
    /// Rounds to the nearest whole number with halves going up. Unlike <see cref="MathF.Round(float)"/>
    /// (halves to even), this commutes with integer shifts: an edge at 365.5 and one at 372.5 both round up,
    /// so a box moved by whole pixels keeps its snapped size.
    /// </summary>
    public static float Round(float v) => MathF.Floor(v + 0.5f);
}
