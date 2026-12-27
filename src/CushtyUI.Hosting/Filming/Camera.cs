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

    /// <summary>
    /// How much closer the camera can go with all of a <paramref name="wide"/> by <paramref name="high"/> element in
    /// the picture and room around it: 1, the whole window, for one that fills it, and <paramref name="most"/> at most.
    /// </summary>
    public float TimesToFit(float wide, float high, float most)
    {
        const float Filled = 0.8f; // of the picture's width or height, whichever is reached first
        float times = Filled * Math.Min(width / Math.Max(1, wide), height / Math.Max(1, high));
        return Math.Clamp(times, 1, most);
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
