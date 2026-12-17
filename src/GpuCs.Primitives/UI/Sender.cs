using GpuCs.Compositing;

namespace GpuCs.UI;

/// <summary>
/// What a tree tells the compositor goes through here, and the time it says it at: that of the update or the input
/// being handled.
/// </summary>
internal sealed class Sender(ICompositorSink sink)
{
    /// <summary>When what is being handled happened.</summary>
    public double Now { get; set; }

    /// <summary>How many commands have gone since it was last set to 0.</summary>
    public int Count { get; set; }

    /// <summary>Device pixels per logical pixel: what's sent lies on that grid, for crisp edges.</summary>
    public float PixelScale { get; set; } = 1;

    /// <summary>A rectangle with each edge on the nearest device pixel.</summary>
    public RectF Snap(RectF rect)
    {
        float left = PixelSnap.Round(rect.X * PixelScale) / PixelScale;
        float top = PixelSnap.Round(rect.Y * PixelScale) / PixelScale;
        float right = PixelSnap.Round(rect.Right * PixelScale) / PixelScale;
        float bottom = PixelSnap.Round(rect.Bottom * PixelScale) / PixelScale;
        return new RectF(left, top, right - left, bottom - top);
    }

    /// <summary>A size no less than <paramref name="size"/> in whole device pixels.</summary>
    public float RoundUp(float size) => MathF.Ceiling(size * PixelScale) / PixelScale;

    public void Send(in CompositorCommand command)
    {
        sink.Send(command);
        Count++;
    }
}
