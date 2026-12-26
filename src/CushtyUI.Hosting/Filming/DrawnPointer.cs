using System.Numerics;
using CushtyUI.Diagnostics;
using CushtyUI.Platform;

namespace CushtyUI.Hosting.Filming;

/// <summary>
/// The mouse pointer drawn on a film's pictures, which the system never draws there: an arrow, or an I-beam over text,
/// smaller while its button is down.
/// </summary>
internal sealed class DrawnPointer(float scale)
{
    private const float Size = 1.3f; // of the shapes below, whose units are the px of a pointer at 100%
    private const float Outline = 1.1f;
    private const float ShadowReach = 5;
    private const float ShadowStrength = 0.35f;
    private const float PressedSize = 0.82f;

    private static readonly Vector2 ShadowOffset = new(1, 2.5f);

    // From the tip, which is where it points.
    private static readonly Vector2[] Arrow =
    [
        new(0, 0), new(0, 16.4f), new(3.8f, 12.9f), new(6.3f, 18.6f), new(8.8f, 17.5f), new(6.4f, 11.9f),
        new(11.6f, 11.9f),
    ];

    // Round its middle, which is where it points.
    private static readonly Vector2[] Beam =
    [
        new(-3.4f, -8.6f), new(3.4f, -8.6f), new(3.4f, -7.6f), new(0.5f, -7.1f), new(0.5f, 7.1f), new(3.4f, 7.6f),
        new(3.4f, 8.6f), new(-3.4f, 8.6f), new(-3.4f, 7.6f), new(-0.5f, 7.1f), new(-0.5f, -7.1f), new(-3.4f, -7.6f),
    ];

    private Vector2[] _shape = Arrow;
    private Vector2 _at;
    private bool _seen;
    private float _press; // 0 up, 1 down
    private byte[] _under = [];
    private (int X, int Y, int Width, int Height) _covered;

    /// <summary>Takes where the host's pointer is now, <paramref name="seconds"/> after the last time.</summary>
    public void Follow(HeadlessHost host, double seconds)
    {
        const double PressTime = 0.035;
        _seen = host.PointerSeen;
        _at = host.Pointer * scale;
        _shape = host.TextInput.Cursor == PointerCursor.Text ? Beam : Arrow;
        float target = host.ButtonHeld ? 1 : 0;
        _press += (target - _press) * (float)(1 - Math.Exp(-seconds / PressTime));
    }

    /// <summary>Draws it, keeping what was under it for <see cref="TakeOff"/>.</summary>
    public void DrawOn(RgbaImage picture)
    {
        float unit = Size * scale * float.Lerp(1, PressedSize, _press);
        const float Margin = Outline + ShadowReach + 3;
        Vector2 least = new(float.MaxValue), most = new(float.MinValue);
        foreach (Vector2 corner in _shape)
        {
            least = Vector2.Min(least, corner);
            most = Vector2.Max(most, corner);
        }

        int left = Math.Clamp((int)(_at.X + ((least.X - Margin) * unit)), 0, picture.Width);
        int top = Math.Clamp((int)(_at.Y + ((least.Y - Margin) * unit)), 0, picture.Height);
        int right = Math.Clamp((int)(_at.X + ((most.X + Margin) * unit)), left, picture.Width);
        int bottom = Math.Clamp((int)(_at.Y + ((most.Y + Margin) * unit)), top, picture.Height);
        _covered = _seen ? (left, top, right - left, bottom - top) : default;
        int bytes = _covered.Width * _covered.Height * 4;
        if (_under.Length < bytes)
        {
            _under = new byte[bytes];
        }

        for (int row = 0; row < _covered.Height; row++)
        {
            Span<byte> pixels = RowOf(picture, row);
            pixels.CopyTo(_under.AsSpan(row * pixels.Length));
            for (int x = 0; x < _covered.Width; x++)
            {
                Vector2 point = (new Vector2(left + x + 0.5f, top + row + 0.5f) - _at) / unit;
                Shade(pixels.Slice(x * 4, 4), point, unit);
            }
        }
    }

    /// <summary>Puts back what <see cref="DrawOn"/> drew over.</summary>
    public void TakeOff(RgbaImage picture)
    {
        for (int row = 0; row < _covered.Height; row++)
        {
            Span<byte> pixels = RowOf(picture, row);
            _under.AsSpan(row * pixels.Length, pixels.Length).CopyTo(pixels);
        }
    }

    private Span<byte> RowOf(RgbaImage picture, int row) =>
        picture.Pixels.AsSpan((((_covered.Y + row) * picture.Width) + _covered.X) * 4, _covered.Width * 4);

    // A soft shadow, a white outline, then the shape in near black, each over what's there.
    private void Shade(Span<byte> pixel, Vector2 point, float unit)
    {
        const float Ink = 16;
        float shadow = Math.Clamp(1 - (DistanceTo(point - ShadowOffset) / ShadowReach), 0, 1);
        Blend(pixel, 0, shadow * shadow * ShadowStrength);
        float distance = DistanceTo(point);
        Blend(pixel, byte.MaxValue, Math.Clamp(((Outline - distance) * unit) + 0.5f, 0, 1));
        Blend(pixel, Ink, Math.Clamp((-distance * unit) + 0.5f, 0, 1));
    }

    private static void Blend(Span<byte> pixel, float grey, float share)
    {
        for (int channel = 0; channel < 3; channel++)
        {
            pixel[channel] = (byte)(float.Lerp(pixel[channel], grey, share) + 0.5f);
        }
    }

    // How far a point is from the shape's edge, less than 0 inside it.
    private float DistanceTo(Vector2 point)
    {
        float nearest = float.MaxValue;
        bool inside = false;
        Vector2 previous = _shape[^1];
        foreach (Vector2 corner in _shape)
        {
            Vector2 edge = previous - corner;
            Vector2 away = point - corner;
            float along = Math.Clamp(Vector2.Dot(away, edge) / edge.LengthSquared(), 0, 1);
            nearest = Math.Min(nearest, (away - (edge * along)).LengthSquared());
            bool crosses = corner.Y > point.Y != previous.Y > point.Y;
            if (crosses && point.X < corner.X + (edge.X * (point.Y - corner.Y) / edge.Y))
            {
                inside = !inside;
            }

            previous = corner;
        }

        float distance = MathF.Sqrt(nearest);
        return inside ? -distance : distance;
    }
}
