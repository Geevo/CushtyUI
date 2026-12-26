using CushtyUI.Scene;

namespace CushtyUI.Hosting.Filming;

/// <summary>Which part of the window a film shows, in logical px: all of it, or an element closer up.</summary>
internal sealed class Camera(float width, float height)
{
    private RectF _from = new(0, 0, width, height);
    private RectF _to = new(0, 0, width, height);
    private double _start, _seconds;

    /// <summary>
    /// Goes from where it is to a point, that many <paramref name="times"/> closer, never showing past the window's
    /// edge.
    /// </summary>
    public void GoTo(float x, float y, float times, double now, double seconds)
    {
        float wide = width / times;
        float high = height / times;
        float left = Math.Clamp(x - (wide / 2), 0, width - wide);
        float top = Math.Clamp(y - (high / 2), 0, height - high);
        Go(new RectF(left, top, wide, high), now, seconds);
    }

    /// <summary>Goes back to the whole window.</summary>
    public void GoBack(double now, double seconds) => Go(new RectF(0, 0, width, height), now, seconds);

    private void Go(RectF view, double now, double seconds) =>
        (_from, _to, _start, _seconds) = (ViewAt(now), view, now, seconds);

    /// <summary>What it shows at a time.</summary>
    public RectF ViewAt(double now)
    {
        if (now >= _start + _seconds)
        {
            return _to;
        }

        float along = Ease.InOut((float)((now - _start) / _seconds));
        return new RectF(
            float.Lerp(_from.X, _to.X, along),
            float.Lerp(_from.Y, _to.Y, along),
            float.Lerp(_from.Width, _to.Width, along),
            float.Lerp(_from.Height, _to.Height, along));
    }
}
