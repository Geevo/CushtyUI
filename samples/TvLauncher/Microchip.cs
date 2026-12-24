using System.Numerics;

/// <summary>One chip, its traces fanning out to the edges of the screen, and light going in and out.</summary>
public sealed class Microchip : PaintedScene
{
    private const float MiddleX = 560;
    private const float MiddleY = 196;
    private const float Half = 88;   // from the chip's middle to its edge
    private const float Spread = 8;  // between its pins
    private const int Pins = 9;      // to either side of the middle of an edge
    private const float Stride = 80;
    private const int Lights = 14;

    private static readonly Vector2[][] Wires = [.. Fan()];
    private static readonly Vector2[][] Paths =
        [.. Enumerable.Range(0, Lights).Select(light => PathOf(Wires[light * 29 % Wires.Length], light % 3 == 2))];

    protected override double Step => 0.3;
    protected override float Ground => 0.6f;

    protected override void Under(bool works, int step)
    {
        var middle = new Vector2(MiddleX, MiddleY);
        Glow(0, middle, Half * 4.4f, Half * 4.4f, Lamp(0), works ? 0.45f + (0.4f * Chance(1, step / 4)) : 0.3f);
        float die = works ? 0.35f + (0.65f * Chance(2, step / 3)) : 0;
        Glow(1, middle, Half * 1.7f, Half * 1.7f, Lamp(1).Mix(White, 0.35f), die);
        for (int light = 0; light < Lights; light++)
        {
            Runner(100 + light, Paths[light], 110, Lamp(light), step + (light * 4), 3 + (light % 4), works);
        }
    }

    protected override ImageSource Paint()
    {
        var canvas = new Canvas(0.95f);
        foreach (Vector2[] wire in Wires)
        {
            canvas.Path(wire, 1.7f, Ink.Clear(0.66f));
            canvas.Disc(wire[^1], 4.6f, Ink.Dark(0.95f));
            canvas.Ring(wire[^1], 3.6f, 1.6f, Ink.Clear(0.85f));
        }

        Body(canvas);
        return canvas.ToImage();
    }

    // The traces of the right-hand edge, turned a quarter at a time for the other three.
    private static IEnumerable<Vector2[]> Fan()
    {
        var middle = new Vector2(MiddleX, MiddleY);
        var random = new Random(7);
        for (int edge = 0; edge < 4; edge++)
        {
            (int right, int down) = edge switch { 0 => (1, 0), 1 => (0, 1), 2 => (-1, 0), _ => (0, -1) };
            for (int pin = -Pins; pin <= Pins; pin++)
            {
                // Those furthest out turn first and go furthest across, in threes that keep together.
                int apart = Math.Abs(pin);
                float turnsAt = Half + 16 + ((Pins - apart) * Spread);
                float across = apart == 0 ? 0 : MathF.Sign(pin) * 26 * ((apart + 2) / 3) * ((apart + 2) / 3);
                float ends = turnsAt + MathF.Abs(across) + 60 + (random.Next(9) * 38);
                float side = pin * Spread;
                Vector2[] wire = across == 0
                    ? [new(Half, side), new(ends, side)]
                    : [new(Half, side), new(turnsAt, side), new(turnsAt + MathF.Abs(across), side + across),
                        new(ends, side + across)];
                yield return [.. wire.Select(point => middle
                    + new Vector2((point.X * right) - (point.Y * down), (point.X * down) + (point.Y * right)))];
            }
        }
    }

    private static Vector2[] PathOf(Vector2[] wire, bool inward) =>
        Traces.Strides(inward ? [.. wire.Reverse()] : wire, Stride);

    private static void Body(Canvas canvas)
    {
        const float Left = MiddleX - Half, Top = MiddleY - Half, Side = Half * 2;
        for (int pin = -Pins; pin <= Pins; pin++)
        {
            float along = pin * Spread;
            canvas.Box(Left - 9, MiddleY + along - 2, 9, 4, Ink.Of(0xFFD28A, 0.5f), 1);
            canvas.Box(Left + Side, MiddleY + along - 2, 9, 4, Ink.Of(0xFFD28A, 0.5f), 1);
            canvas.Box(MiddleX + along - 2, Top - 9, 4, 9, Ink.Of(0xFFD28A, 0.5f), 1);
            canvas.Box(MiddleX + along - 2, Top + Side, 4, 9, Ink.Of(0xFFD28A, 0.5f), 1);
        }

        canvas.Box(Left, Top, Side, Side, Ink.Dark(0.94f), 9);
        canvas.Frame(Left, Top, Side, Side, 2, Ink.Clear(0.8f), 9);
        canvas.Frame(Left + 12, Top + 12, Side - 24, Side - 24, 1.2f, Ink.Clear(0.4f), 5);

        // The die in the middle: blocks on a grid, some of them two or three wide.
        const int Cells = 9;
        const float First = 32, Cell = (Side - (First * 2)) / Cells;
        canvas.Frame(Left + First - 6, Top + First - 6, Side - (First * 2) + 12, Side - (First * 2) + 12, 1.6f,
            Ink.Clear(0.75f), 3);
        var random = new Random(21);
        for (int row = 0; row < Cells; row++)
        {
            for (int column = 0; column < Cells;)
            {
                int wide = Math.Min(1 + random.Next(3), Cells - column);
                float x = Left + First + (column * Cell) + 1, y = Top + First + (row * Cell) + 1;
                canvas.Box(x, y, (wide * Cell) - 2, Cell - 2, Ink.Clear(0.22f + (0.6f * random.NextSingle())), 1.5f);
                column += wide;
            }
        }
    }
}
