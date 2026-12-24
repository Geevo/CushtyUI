using System.Numerics;

/// <summary>The wires of a circuit board, as points: runs side by side, and walks that fill the room left.</summary>
public static class Traces
{
    /// <summary>The run that keeps <paramref name="distance"/> to the right of another, round its bends too.</summary>
    public static Vector2[] Beside(ReadOnlySpan<Vector2> run, float distance)
    {
        var points = new Vector2[run.Length];
        for (int point = 0; point < run.Length; point++)
        {
            Vector2 before = Way(run, Math.Max(point - 1, 0)), after = Way(run, Math.Min(point, run.Length - 2));
            Vector2 middle = Vector2.Normalize(Right(before) + Right(after));
            points[point] = run[point] + (middle * (distance / Vector2.Dot(middle, Right(after))));
        }

        return points;
    }

    /// <summary>Points along a run, every <paramref name="stride"/> units and at its end.</summary>
    public static Vector2[] Strides(ReadOnlySpan<Vector2> run, float stride)
    {
        List<Vector2> points = [run[0]];
        float left = stride;
        for (int point = 1; point < run.Length; point++)
        {
            Vector2 from = run[point - 1], way = Way(run, point - 1);
            float length = Vector2.Distance(from, run[point]);
            for (; left <= length; left += stride)
            {
                points.Add(from + (way * left));
            }

            left -= length;
        }

        points.Add(run[^1]);
        return [.. points];
    }

    private static Vector2 Way(ReadOnlySpan<Vector2> run, int point) => Vector2.Normalize(run[point + 1] - run[point]);

    private static Vector2 Right(Vector2 way) => new(-way.Y, way.X);
}

/// <summary>Which places on a board are taken, on a grid of <see cref="Pitch"/> units.</summary>
public sealed class BoardRoom
{
    public const float Pitch = 7;

    private const int Columns = (int)(960 / Pitch) + 1;
    private const int Rows = (int)(540 / Pitch) + 1;

    private static readonly (int X, int Y)[] Ways =
        [(1, 0), (1, 1), (0, 1), (-1, 1), (-1, 0), (-1, -1), (0, -1), (1, -1)];

    private readonly bool[] _taken = new bool[Columns * Rows];

    public void Take(float x, float y, float width, float height)
    {
        for (int row = Cell(y); row <= Cell(y + height); row++)
        {
            for (int column = Cell(x); column <= Cell(x + width); column++)
            {
                if (IsOnBoard(column, row))
                {
                    _taken[(row * Columns) + column] = true;
                }
            }
        }
    }

    public void Take(ReadOnlySpan<Vector2> run)
    {
        foreach (Vector2 point in Traces.Strides(run, Pitch / 2))
        {
            Take(point.X, point.Y, 0, 0);
        }
    }

    public bool IsFree(float x, float y, float width, float height)
    {
        for (int row = Cell(y); row <= Cell(y + height); row++)
        {
            for (int column = Cell(x); column <= Cell(x + width); column++)
            {
                if (!IsFree(column, row))
                {
                    return false;
                }
            }
        }

        return true;
    }

    /// <summary>A trace through free places from a random one: straight a while, then a turn of 45 degrees.</summary>
    public Vector2[]? Walk(Random random, int longest)
    {
        int column = random.Next(Columns), row = random.Next(Rows), way = random.Next(Ways.Length);
        if (!IsFree(column, row))
        {
            return null;
        }

        List<Vector2> points = [new Vector2(column, row) * Pitch];
        List<int> cells = [(row * Columns) + column];
        int straight = 0;
        for (int step = 0; step < longest; step++)
        {
            int turn = straight > 3 && random.Next(5) == 0 ? (random.Next(2) * 2) - 1 : 0;
            if (!CanGo(column, row, way + turn))
            {
                turn = CanGo(column, row, way + 1) ? 1 : -1;
                if (!CanGo(column, row, way + turn))
                {
                    break;
                }
            }

            if (turn != 0 && step > 0)
            {
                points.Add(new Vector2(column, row) * Pitch);
                straight = 0;
            }

            way = (way + turn + Ways.Length) % Ways.Length;
            (column, row) = (column + Ways[way].X, row + Ways[way].Y);
            cells.Add((row * Columns) + column);
            straight++;
        }

        points.Add(new Vector2(column, row) * Pitch);
        if (cells.Count < 5)
        {
            return null;
        }

        foreach (int cell in cells)
        {
            _taken[cell] = true;
        }

        return [.. points];
    }

    private bool CanGo(int column, int row, int way)
    {
        (int x, int y) = Ways[(way + Ways.Length) % Ways.Length];

        // Between two taken corners is through the trace that joins them.
        return IsFree(column + x, row + y) && (x == 0 || y == 0 || IsFree(column + x, row) || IsFree(column, row + y));
    }

    private bool IsFree(int column, int row) => IsOnBoard(column, row) && !_taken[(row * Columns) + column];

    private static bool IsOnBoard(int column, int row) => column is >= 0 and < Columns && row is >= 0 and < Rows;

    private static int Cell(float at) => (int)MathF.Round(at / Pitch);
}
