using System.Numerics;

/// <summary>
/// A scene with a picture that's painted once, and lights under and over it. The app picks where the lights go a few
/// times a second, and the springs carry them there on the render thread.
/// </summary>
public abstract partial class PaintedScene : Scene
{
    private const double Rest = 2; // from being painted to its first move

    protected static readonly SpringSpec Pulse = new(0.7, 0);
    protected static readonly SpringSpec Stops = new(0.1, 0);
    private static readonly SpringSpec Glide = new(0.8, 0);

    private ImageSource? _picture;
    private bool _painting;
    private bool _forgotten;
    private double _startsAt;

    /// <summary>The seconds between one move and the next.</summary>
    protected abstract double Step { get; }

    /// <summary>How much of the app's colours the ground under the picture has, 0 to 1.</summary>
    protected abstract float Ground { get; }

    /// <summary>Paints the picture; it takes a moment, so it's not on the app's own thread.</summary>
    protected abstract ImageSource Paint();

    /// <summary>What shines through the picture. <paramref name="works"/>: whether it moves now.</summary>
    protected abstract void Under(bool works, int step);

    /// <summary>What's drawn over the picture.</summary>
    protected virtual void Over(bool works, int step)
    {
    }

    public override void Forget()
    {
        _forgotten = true;
        _picture?.Dispose();
        _picture = null;
    }

    protected override void Render()
    {
        if (!_painting)
        {
            At(Now, PaintPictureCommand);
        }

        bool ready = _picture != null && Moves && !Held;
        bool works = ready && Now >= _startsAt;
        int step = 0;
        if (works)
        {
            step = (int)(Now / Step);
            RenderAt((step + 1) * Step);
        }
        else if (ready)
        {
            RenderAt(_startsAt);
        }

        ColorF night = ColorF.FromRgb(0x05060B);
        float ground = _picture == null ? 0.08f : Ground;
        using (Column(id: "scene").Decorative().HitTest(false).Absolute(0, 0).Size(ScreenWidth, ScreenHeight).Clip()
            .LinearGradient(night.Mix(Shown.Color, ground), night.Mix(Shown.Second, ground), 135)
            .PaintSpring(Held || !works ? SpringSpec.Snappy : Recolor))
        {
            Under(works, step);
            if (_picture is { } picture)
            {
                Image(picture, id: "picture").Decorative().Absolute(0, 0).Size(ScreenWidth, ScreenHeight);
                Over(works, step);
            }
        }
    }

    /// <summary>
    /// A light that runs along <paramref name="path"/>, one point a step, then waits unseen for
    /// <paramref name="wait"/> steps and starts again. Under a picture it shows where that's clear.
    /// </summary>
    protected void Runner(int id, Vector2[] path, float size, ColorF color, int turn, int wait, bool works)
    {
        int at = turn % (path.Length + wait);
        bool starts = at == 0 || at >= path.Length + 1;
        bool seen = works && at > 0 && at < path.Length;
        Vector2 place = path[starts ? 0 : Math.Min(at, path.Length - 1)];
        float middle = size * 0.62f;
        ColorF hot = color.Mix(White, 0.45f);
        using (Column(id: id).Absolute(0, 0).Size(size, size).Center()
            .Translate(place.X - (size / 2), place.Y - (size / 2)).Animate(Glide).Snap(starts || !works))
        using (Column().Size(size, size).Center().Opacity(seen ? 1 : 0).Animate(Held ? Stops : SpringSpec.Smooth))
        {
            Box().Absolute(0, 0).Size(size, size)
                .RadialGradient(color, color.WithAlpha(0), RadialExtent.Edges).PaintSpring(Recolor);
            Box().Size(middle, middle)
                .RadialGradient(hot, hot.WithAlpha(0), RadialExtent.Edges).PaintSpring(Recolor);
        }
    }

    /// <summary>A round light that stays in its place and comes and goes.</summary>
    protected void Glow(int id, Vector2 middle, float width, float height, ColorF color, float strength)
    {
        using (Column(id: id).Absolute(middle.X - (width / 2), middle.Y - (height / 2)).Opacity(strength)
            .Animate(Held ? Stops : Pulse))
        {
            Box().Size(width, height)
                .RadialGradient(color, color.WithAlpha(0), RadialExtent.Edges).PaintSpring(Recolor);
        }
    }

    /// <summary>The app's first colour or its second, bright enough to shine through a trace.</summary>
    protected ColorF Lamp(int light) => light % 3 == 1 ? Shown.Second.Mix(White, 0.3f) : Shown.Color.Mix(White, 0.12f);

    protected static ColorF White => ColorF.FromRgb(0xFFFFFF);

    // The same number, 0 to 1, each time it's asked for a place and a step.
    protected static float Chance(int place, int step)
    {
        uint mixed = ((uint)place * 2654435761u) ^ ((uint)step * 2246822519u);
        mixed = (mixed ^ (mixed >> 15)) * 3266489917u;
        return (mixed >> 8) / (float)(1 << 24);
    }

    [Command]
    private async void PaintPicture()
    {
        _painting = true;
        ImageSource picture = await Task.Run(Paint);
        if (_forgotten)
        {
            picture.Dispose();
            return;
        }

        _picture = picture;
        _startsAt = Now + Rest;
    }
}
