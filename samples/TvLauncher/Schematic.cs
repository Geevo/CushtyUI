using System.Numerics;

/// <summary>
/// A circuit diagram that works: its inputs change now and then, and each gate answers those before it a step later, so
/// the wires that are on show the signal going through.
/// </summary>
public sealed class Schematic : PaintedScene
{
    private const int Rows = 5;
    private const int Columns = 5;     // of gates, after a column of inputs
    private const int StepsAnInput = 7; // how long an input stays as it is
    private const float GateWidth = 46;
    private const float GateHeight = 38;
    private const float FirstGate = 142;
    private const float ColumnPitch = 164;
    private const float FirstRow = 58;
    private const float RowPitch = 98;

    private static readonly Gate[,] Gates = Wire();
    private static readonly (int Column, int Row, RectF Place)[] Runs = [.. Lines()];

    private enum GateKind
    {
        And,
        Or,
        Not,
        ExclusiveOr,
        NotAnd,
    }

    private readonly record struct Gate(GateKind Kind, int First, int Second);

    protected override double Step => 0.5;
    protected override float Ground => 0.5f;

    protected override void Under(bool works, int step)
    {
        for (int column = 0; column <= Columns; column++)
        {
            for (int row = 0; row < Rows; row++)
            {
                bool on = works && IsOn(column, row, step);
                Vector2 middle = column == 0
                    ? new Vector2(InputX, OutY(row))
                    : new Vector2(GateX(column) + (GateWidth / 2), OutY(row));
                Glow((column * Rows) + row, middle, 104, 88, Lamp(row), on ? 0.9f : 0);
            }
        }

        for (int run = 0; run < Runs.Length; run++)
        {
            (int column, int row, RectF place) = Runs[run];
            bool on = works && IsOn(column, row, step);
            Box(id: 100 + run).Absolute(place.X - 2, place.Y - 2).Size(place.Width + 4, place.Height + 4).Radius(2)
                .Fill(Lamp(row).Mix(White, 0.35f)).PaintSpring(Recolor)
                .Opacity(on ? 1 : 0).Animate(Held ? Stops : SpringSpec.Snappy);
        }
    }

    protected override ImageSource Paint()
    {
        var canvas = new Canvas(0.93f);
        Paper(canvas);
        foreach ((_, _, RectF place) in Runs)
        {
            canvas.Line(new Vector2(place.X, place.Y), new Vector2(place.Right, place.Bottom), 1.8f, Ink.Clear(0.62f));
        }

        for (int row = 0; row < Rows; row++)
        {
            var input = new Vector2(InputX, OutY(row));
            canvas.Disc(input, 9, Ink.Dark(0.9f));
            canvas.Ring(input, 8, 1.8f, Ink.Clear(0.8f));
            canvas.Disc(input, 3, Ink.Clear(0.8f));
            var output = new Vector2(ScreenWidth - 22, OutY(row));
            canvas.Disc(output, 9, Ink.Dark(0.7f));
            canvas.Ring(output, 8, 1.8f, Ink.Clear(0.8f));
            canvas.Line(output - new Vector2(5.4f, 5.4f), output + new Vector2(5.4f, 5.4f), 1.4f, Ink.Clear(0.8f));
            canvas.Line(output - new Vector2(5.4f, -5.4f), output + new Vector2(5.4f, -5.4f), 1.4f, Ink.Clear(0.8f));
        }

        for (int column = 1; column <= Columns; column++)
        {
            for (int row = 0; row < Rows; row++)
            {
                Draw(canvas, Gates[column - 1, row].Kind, new Vector2(GateX(column), OutY(row)));
            }
        }

        // A dot where a wire branches, as against one that only crosses another.
        foreach ((int column, int row, RectF place) in Runs)
        {
            bool goesIn = place.Height == 0 && place.X > OutX(column) + 1;
            if (goesIn && Runs.Count(other => (other.Column, other.Row) == (column, row)) > 3)
            {
                canvas.Disc(new Vector2(place.X, place.Y), 3.2f, Ink.Clear(0.8f));
            }
        }

        return canvas.ToImage();
    }

    private static float InputX => 34;

    private static float GateX(int column) => FirstGate + ((column - 1) * ColumnPitch);

    private static float OutX(int column) => column == 0 ? InputX + 8 : GateX(column) + GateWidth;

    private static float OutY(int row) => FirstRow + (row * RowPitch) + (GateHeight / 2);

    private static bool IsOn(int column, int row, int step)
    {
        if (column == 0)
        {
            return Chance(row, (step + row) / StepsAnInput) > 0.45f;
        }

        Gate gate = Gates[column - 1, row];
        bool first = IsOn(column - 1, gate.First, step - 1), second = IsOn(column - 1, gate.Second, step - 1);
        return gate.Kind switch
        {
            GateKind.And => first && second,
            GateKind.Or => first || second,
            GateKind.Not => !first,
            GateKind.ExclusiveOr => first != second,
            _ => !(first && second),
        };
    }

    private static Gate[,] Wire()
    {
        var gates = new Gate[Columns, Rows];
        var random = new Random(12);
        for (int column = 0; column < Columns; column++)
        {
            for (int row = 0; row < Rows; row++)
            {
                // The first input is from its own row or one beside it, so every output is used and wires stay short.
                int first = (row + column + 1) % Rows;
                int second = (row + (random.Next(2) == 0 ? 0 : Rows - 1)) % Rows;
                var kind = (GateKind)random.Next(5);
                gates[column, row] = new Gate(kind, Math.Min(first, second), Math.Max(first, second));
            }
        }

        return gates;
    }

    // Each wire: out of its gate, up and down a channel of its own, and into every gate it goes to.
    private static IEnumerable<(int Column, int Row, RectF Place)> Lines()
    {
        for (int column = 0; column < Columns; column++)
        {
            for (int row = 0; row < Rows; row++)
            {
                float channel = GateX(column + 1) - 22 - (row * 14), out1 = OutY(row);
                float top = out1, bottom = out1;
                for (int to = 0; to < Rows; to++)
                {
                    Gate gate = Gates[column, to];
                    bool one = gate.Kind == GateKind.Not;
                    if (gate.First == row)
                    {
                        float y = OutY(to) - (one ? 0 : 9);
                        (top, bottom) = (MathF.Min(top, y), MathF.Max(bottom, y));
                        yield return (column, row, new RectF(channel, y, GateX(column + 1) + 3 - channel, 0));
                    }

                    if (gate.Second == row && !one)
                    {
                        float y = OutY(to) + 9;
                        (top, bottom) = (MathF.Min(top, y), MathF.Max(bottom, y));
                        yield return (column, row, new RectF(channel, y, GateX(column + 1) + 3 - channel, 0));
                    }
                }

                yield return (column, row, new RectF(OutX(column), out1, channel - OutX(column), 0));
                yield return (column, row, new RectF(channel, top, 0, bottom - top));
            }
        }

        for (int row = 0; row < Rows; row++)
        {
            float from = OutX(Columns);
            yield return (Columns, row, new RectF(from, OutY(row), ScreenWidth - 31 - from, 0));
        }
    }

    private static void Paper(Canvas canvas)
    {
        const float Square = 16;
        const int InBig = 5;
        for (int line = 1; line < ScreenWidth / Square; line++)
        {
            var ink = Ink.Clear(line % InBig == 0 ? 0.4f : 0.22f);
            canvas.Line(new Vector2(line * Square, 0), new Vector2(line * Square, ScreenHeight), 0.7f, ink);
            if (line < ScreenHeight / Square)
            {
                canvas.Line(new Vector2(0, line * Square), new Vector2(ScreenWidth, line * Square), 0.7f, ink);
            }
        }
    }

    // A gate as its symbol, with the wire out of it at the middle of its right side.
    private static void Draw(Canvas canvas, GateKind kind, Vector2 left)
    {
        const float Half = GateHeight / 2;
        const float Bubble = 4;
        bool turns = kind is GateKind.Not or GateKind.NotAnd;
        float width = GateWidth - (turns ? Bubble * 2 : 0);
        List<Vector2> outline = [];
        switch (kind)
        {
            case GateKind.Not:
                outline.AddRange([new(0, -Half), new(width, 0), new(0, Half)]);
                break;
            case GateKind.And or GateKind.NotAnd:
                outline.Add(new Vector2(0, -Half));
                for (int part = 0; part <= 16; part++)
                {
                    (float sine, float cosine) = MathF.SinCos((part / 16f * MathF.PI) - (MathF.PI / 2));
                    outline.Add(new Vector2(width - Half + (cosine * Half), sine * Half));
                }

                outline.Add(new Vector2(0, Half));
                break;
            default:
                Curve(outline, new(-4, -Half), new(width * 0.62f, -Half), new(width, 0));
                Curve(outline, new(width, 0), new(width * 0.62f, Half), new(-4, Half));
                Curve(outline, new(-4, Half), new(9, 0), new(-4, -Half));
                break;
        }

        Vector2[] points = [.. outline.Select(point => point + left), left + outline[0]];
        for (float y = -Half + 1; y < Half; y++)
        {
            float reach = kind == GateKind.Not ? width * (1 - (MathF.Abs(y) / Half)) : width * 0.8f;
            Vector2 end = left + new Vector2(MathF.Max(reach - 5, 4), y);
            canvas.Line(left + new Vector2(4, y), end, 1.4f, Ink.Dark(0.86f));
        }

        canvas.Path(points, 2.4f, Ink.Clear(0.86f));
        if (kind == GateKind.ExclusiveOr)
        {
            List<Vector2> second = [];
            Curve(second, new(-10, Half), new(3, 0), new(-10, -Half));
            canvas.Path([.. second.Select(point => point + left)], 2.4f, Ink.Clear(0.86f));
        }

        if (turns)
        {
            Vector2 bubble = left + new Vector2(width + Bubble, 0);
            canvas.Disc(bubble, Bubble, Ink.Dark(0.93f));
            canvas.Ring(bubble, Bubble - 0.6f, 2, Ink.Clear(0.86f));
        }
    }

    private static void Curve(List<Vector2> points, Vector2 from, Vector2 by, Vector2 to)
    {
        for (int part = 0; part <= 12; part++)
        {
            float share = part / 12f;
            points.Add(Vector2.Lerp(Vector2.Lerp(from, by, share), Vector2.Lerp(by, to, share), share));
        }
    }
}
