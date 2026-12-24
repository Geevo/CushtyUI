using System.Numerics;

/// <summary>
/// The room behind the tiles: three large soft lights, wandering, in the colours of the app shown. The app moves each
/// light's goal every few seconds; the springs carry it there on the render thread, so the app rests in between.
/// </summary>
public sealed class Backdrop : Scene
{
    private const double Step = 3;

    // Longer than a step, so a light is still on its way when its goal moves and never stops.
    private static readonly SpringSpec Drift = new(11, 0);

    // Each light: its size, how fast it goes round, where in the round it starts, and how much of it shows.
    private static readonly (float Size, float Speed, float Phase, float Strength)[] Lights =
    [
        (960, 0.11f, 0.0f, 0.50f),
        (900, 0.083f, 2.1f, 0.54f),
        (720, 0.137f, 4.0f, 0.40f),
    ];

    private readonly Vector2[] _heldAt = new Vector2[Lights.Length];
    private bool _wasHeld;

    protected override void Render()
    {
        if (Held && !_wasHeld)
        {
            for (int light = 0; light < Lights.Length; light++)
            {
                RectF seen = BoundsOf(light);
                _heldAt[light] = new Vector2(seen.X, seen.Y);
            }
        }

        _wasHeld = Held;
        double step = 0;
        if (Moves && !Held)
        {
            step = Math.Floor(Now / Step);
            RenderAt((step + 1) * Step);
        }

        float time = (float)(step * Step);
        SpringSpec recolor = Held ? SpringSpec.Snappy : Recolor;
        ColorF night = ColorF.FromRgb(0x07080F);
        using (Column(id: "backdrop").Decorative().HitTest(false).Absolute(0, 0).Size(ScreenWidth, ScreenHeight).Clip()
            .LinearGradient(night.Mix(Shown.Second, 0.28f), night.Mix(Shown.Second, 0.1f)).PaintSpring(recolor))
        {
            for (int light = 0; light < Lights.Length; light++)
            {
                (float size, float speed, float phase, float strength) = Lights[light];
                float turn = (time * speed) + phase;
                float x = (ScreenWidth * (0.5f + (0.46f * MathF.Cos(turn)))) - (size / 2);
                float y = (ScreenHeight * (0.45f + (0.5f * MathF.Sin(turn * 1.3f)))) - (size / 2);
                ColorF color = light % 2 == 0 ? Shown.Color : Shown.Second;
                if (Held)
                {
                    (x, y) = (_heldAt[light].X, _heldAt[light].Y);
                }

                // Its place and its colours each on a spring of their own: a paint spring carries a Translate too.
                using (Column(id: light).Absolute(0, 0).Size(size, size).Translate(x, y).Animate(Drift).Snap(Held))
                {
                    Box().Size(size, size)
                        .RadialGradient(color.WithAlpha(strength), color.WithAlpha(0), RadialExtent.Edges)
                        .PaintSpring(recolor);
                }
            }
        }
    }
}
