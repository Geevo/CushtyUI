using System.Numerics;

/// <summary>A silicon wafer, its chips not yet cut: light moves over it, and each chip lights as it's tested.</summary>
public sealed class Wafer : PaintedScene
{
    private const float MiddleX = 610;
    private const float MiddleY = 330;
    private const float Radius = 505;
    private const float ChipWidth = 62;
    private const float ChipHeight = 47;
    private const float Gap = 3;
    private const int Trail = 7;    // chips still glowing behind the one under test
    private const float SheenSize = 760;

    private static readonly SpringSpec Drift = new(9, 0);
    private static readonly Vector2[] Chips = [.. Places()];

    protected override double Step => 0.35;
    protected override float Ground => 0.34f;

    protected override void Under(bool works, int step)
    {
        for (int sheen = 0; sheen < 2; sheen++)
        {
            float turn = works ? (step / 8 * 0.5f) + (sheen * MathF.PI) : sheen * MathF.PI;
            var place = new Vector2(
                (ScreenWidth * (0.5f + (0.4f * MathF.Cos(turn)))) - (SheenSize / 2),
                (ScreenHeight * (0.5f + (0.42f * MathF.Sin(turn * 1.3f)))) - (SheenSize / 2));
            using (Column(id: sheen).Absolute(0, 0).Translate(place.X, place.Y).Animate(Drift).Snap(Held))
            {
                Box().Size(SheenSize, SheenSize)
                    .RadialGradient(Lamp(sheen).WithAlpha(0.8f), Lamp(sheen).WithAlpha(0), RadialExtent.Edges)
                    .PaintSpring(Recolor);
            }
        }

        // Two testers, half the wafer apart.
        int half = Chips.Length / 2;
        for (int chip = 0; chip < Chips.Length; chip++)
        {
            int since = (((step - chip) % half) + half) % half;
            float lit = works && since < Trail ? 1 - (since / (float)Trail) : 0;
            Box(id: 10 + chip).Absolute(Chips[chip].X, Chips[chip].Y).Size(ChipWidth, ChipHeight)
                .Fill(Lamp(0).Mix(White, 0.55f)).PaintSpring(Recolor).Opacity(lit).Animate(Held ? Stops : Pulse);
        }
    }

    protected override ImageSource Paint()
    {
        var canvas = new Canvas(0.97f);
        var middle = new Vector2(MiddleX, MiddleY);
        canvas.Disc(middle, Radius, Ink.Dark(0.86f));
        canvas.Ring(middle, Radius - 2, 3, Ink.Clear(0.8f));
        canvas.Ring(middle, Radius - 9, 1, Ink.Clear(0.4f));
        foreach (Vector2 chip in Chips)
        {
            DrawChip(canvas, chip.X, chip.Y);

            // Bare silicon splits the light: the colour turns with the way across it.
            float hue = ((chip.X * 0.9f) + (chip.Y * 1.4f)) / 420;
            canvas.Box(chip.X, chip.Y, ChipWidth, ChipHeight, new Ink(Rainbow(hue), 0.11f, true));
        }

        return canvas.ToImage();
    }

    // Row by row and back again, as a tester goes, those wholly on the wafer and at least partly on the screen.
    private static IEnumerable<Vector2> Places()
    {
        const float Across = ChipWidth + Gap, Down = ChipHeight + Gap;
        for (int row = -10; row <= 10; row++)
        {
            for (int step = -8; step <= 8; step++)
            {
                int column = row % 2 == 0 ? step : -step;
                float x = MiddleX + ((column - 0.5f) * Across), y = MiddleY + ((row - 0.5f) * Down);
                var far = new Vector2(
                    MathF.Max(MathF.Abs(x - MiddleX), MathF.Abs(x + ChipWidth - MiddleX)),
                    MathF.Max(MathF.Abs(y - MiddleY), MathF.Abs(y + ChipHeight - MiddleY)));
                bool seen = x > -ChipWidth && x < ScreenWidth && y > -ChipHeight && y < ScreenHeight;
                if (seen && far.Length() < Radius - 12)
                {
                    yield return new Vector2(x, y);
                }
            }
        }
    }

    // Every chip is the same one, so the same blocks each time.
    private static void DrawChip(Canvas canvas, float x, float y)
    {
        canvas.Box(x, y, ChipWidth, ChipHeight, Ink.Clear(0.2f));
        for (int core = 0; core < 4; core++)
        {
            float left = x + 4 + (core * 13.8f);
            canvas.Box(left, y + 4, 12, 13, Ink.Clear(0.52f));
            canvas.Box(left + 1.5f, y + 5.5f, 4, 6, Ink.Clear(0.3f));
            canvas.Box(left + 7, y + 6, 3.5f, 9, Ink.Clear(0.68f));
            canvas.Box(left + 1.5f, y + 13, 4, 2.5f, Ink.Clear(0.7f));
        }

        for (int bank = 0; bank < 6; bank++)
        {
            canvas.Box(x + 4 + (bank * 6.2f), y + 20, 5, 11, Ink.Clear(bank % 2 == 0 ? 0.42f : 0.34f));
        }

        canvas.Box(x + 42, y + 20, 16, 11, Ink.Clear(0.6f));
        canvas.Box(x + 44, y + 22, 12, 2, Ink.Clear(0.3f));
        canvas.Box(x + 44, y + 26, 12, 2, Ink.Clear(0.3f));
        canvas.Box(x + 4, y + 34, 24, 9, Ink.Clear(0.38f));
        canvas.Box(x + 30, y + 34, 28, 9, Ink.Clear(0.5f));
        for (int row = 0; row < 3; row++)
        {
            canvas.Box(x + 32, y + 35.5f + (row * 2.5f), 24, 1, Ink.Clear(0.25f));
        }
    }

    private static ColorF Rainbow(float hue)
    {
        float turn = hue * MathF.Tau;
        return new ColorF(
            0.6f + (0.4f * MathF.Cos(turn)), 0.6f + (0.4f * MathF.Cos(turn - 2.1f)),
            0.6f + (0.4f * MathF.Cos(turn + 2.1f)), 1);
    }
}
