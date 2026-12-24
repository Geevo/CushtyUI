// The circuit behind the Gallery: faint traces across the window and, now and then, a pulse of light along one of
// them. A pulse is the trace drawn again, lit, inside a narrow window that slides along it on the render thread, so
// the Gallery renders twice for each one and sleeps in between.

using System.Numerics;
using GpuCs;
using GpuCs.Motion;
using GpuCs.UI;

public sealed partial class Circuit : View
{
    private const float LineWidth = 1.5f;
    private const float PadSize = 7;

    private const float HaloWidth = 6;

    // How long a pulse's light is: these windows lie over one another, the shortest and brightest at the head.
    private static readonly float[] Glows = [200, 130, 70, 26];

    // A pulse is sent this far past its trace's end, so that it's gone before its spring slows down.
    private const float RunOut = 260;
    private const double SecondsPerPixel = 1 / 360.0;

    // The room round a page's cards, where the board shows.
    private const float SidebarWidth = 260, PageWidth = 1060, NarrowestMargin = 48, TopRoom = 66;

    // The least of a trace that must show there for a pulse to run along it.
    private const float ShortestStretch = 110;

    // Seconds of quiet before the first pulse and between pulses.
    private const double FirstRest = 4;
    private const double ShortestRest = 5;
    private const double LongestRest = 14;

    private readonly Trace[] _traces = Trace.Board();
    private readonly Random _random = new(7);

    private int _lit = -1;
    private int _pulses;
    private bool _running;
    private double _next;

    public bool Pulses { get; set; } = true;

    protected override void Render()
    {
        // A window as wide as this shows no more of the board, so a small one describes no more either.
        float shown = Below(1400) ? 1400 : float.MaxValue;
        ColorF ink = Colors.Text.Mix(Colors.Accent, 0.5f).WithAlpha(Colors.IsDark ? 0.09f : 0.07f);
        using (Column(id: "circuit").Decorative().Absolute(0, 0).FillWidth().FillHeight().Clip().HitTest(false))
        {
            for (int trace = 0; trace < _traces.Length; trace++)
            {
                if (_traces[trace].Left < shown)
                {
                    Draw(_traces[trace], ink, trace * Trace.MostParts, LineWidth);
                }
            }

            if (_lit >= 0)
            {
                Pulse(_traces[_lit]);
            }
        }

        if (Pulses && !ReducedMotion && Window.IsActive)
        {
            Schedule();
        }
    }

    private void Schedule()
    {
        if (_next == 0)
        {
            _next = Now + FirstRest;
        }

        At(_next, StepCommand);
    }

    // A pulse waits at the start of its trace, runs to the end, and then the next one waits on another trace.
    [Command]
    private void Step()
    {
        if (_lit >= 0 && !_running)
        {
            _running = true;
            _next = Now + TravelOf(_traces[_lit]).Duration;
            return;
        }

        bool first = _lit < 0;
        _running = false;
        _lit = NextTrace();
        _pulses++;
        _next = Now + (first ? 0.1 : ShortestRest + (_random.NextDouble() * (LongestRest - ShortestRest)));
    }

    // Another trace with a good stretch in the open, if some tries find one.
    private int NextTrace()
    {
        RectF window = BoundsOf("circuit");
        int next = 0;
        for (int attempt = 0; attempt < 200; attempt++)
        {
            next = _random.Next(_traces.Length);
            if (next != _lit && OpenStretch(_traces[next], window) >= ShortestStretch)
            {
                break;
            }
        }

        return next;
    }

    // How much of a trace shows between the sidebar, the page's cards and the window's edges.
    private static float OpenStretch(Trace trace, RectF window)
    {
        const float STEP = 11;
        float margin = MathF.Max(NarrowestMargin, (window.Width - SidebarWidth - PageWidth) / 2);
        float open = 0;
        for (int point = 1; point < trace.Points.Length; point++)
        {
            Vector2 from = trace.Points[point - 1], to = trace.Points[point];
            float length = Vector2.Distance(from, to);
            for (float along = 0; along < length; along += STEP)
            {
                Vector2 at = Vector2.Lerp(from, to, along / length);
                bool besidePage = at.X < SidebarWidth + margin || at.X > window.Width - margin;
                bool inTheOpen = at.Y < TopRoom || (at.X > SidebarWidth && besidePage);
                open += inTheOpen && window.Contains(at.X, at.Y) ? STEP : 0;
            }
        }

        return open;
    }

    private static SpringSpec TravelOf(Trace trace) =>
        new((trace.End - trace.Start + RunOut) * SecondsPerPixel);

    private void Pulse(Trace trace)
    {
        ColorF head = Colors.IsDark ? Colors.Accent.Mix(Colors.Text, 0.65f) : Colors.Accent;
        SpringSpec travel = TravelOf(trace);
        for (int glow = 0; glow < Glows.Length; glow++)
        {
            float length = Glows[glow];
            float front = _running ? trace.End + RunOut : trace.Start - PadSize;
            float x = trace.IsUpright ? 0 : front - length;
            float y = trace.IsUpright ? front - length : 0;
            float width = trace.IsUpright ? Trace.BoardWidth : length;
            float height = trace.IsUpright ? length : Trace.BoardHeight;
            using (Column(id: (_pulses * Glows.Length) + glow + 100_000)
                .Absolute(x, y).Size(width, height).Clip()
                .Animate(travel))
            using (Column().Absolute(-x, -y).Size(Trace.BoardWidth, Trace.BoardHeight))
            {
                ColorF light = Colors.Accent.Mix(head, glow / (Glows.Length - 1f));
                Draw(trace, light.WithAlpha(0.07f), 0, HaloWidth);
                Draw(trace, light.WithAlpha(0.25f + (0.2f * glow)), Trace.MostParts, LineWidth);
            }
        }
    }

    private void Draw(Trace trace, ColorF ink, int id, float width)
    {
        ReadOnlySpan<Vector2> points = trace.Points;
        for (int point = 1; point < points.Length; point++)
        {
            Vector2 from = points[point - 1], to = points[point];
            Vector2 way = Vector2.Normalize(to - from);
            from += point == 1 ? way * (PadSize / 2) : Vector2.Zero;
            to -= point == points.Length - 1 ? way * (PadSize / 2) : Vector2.Zero;
            Line(from.X, from.Y, to.X, to.Y, ink, width, id: id + point + 2);
        }

        SolderPad(points[0], ink, id + 1, width);
        SolderPad(points[^1], ink, id + 2, width);
    }

    private void SolderPad(Vector2 at, ColorF ink, int id, float width)
    {
        // Its ring is as thick as the lines and its middle runs along the same circle, whatever the width.
        float size = PadSize - LineWidth + width;
        Box(id: id)
            .Absolute(at.X - (size / 2), at.Y - (size / 2)).Size(size)
            .Radius(size / 2).Border(width, ink);
    }

    /// <summary>One trace, from left to right or, upright, from top to bottom, with bends of 45 degrees.</summary>
    private sealed record Trace(Vector2[] Points, bool IsUpright)
    {
        public const float BoardWidth = 2640, BoardHeight = 1540;

        /// <summary>More ids than one trace's lines and pads take.</summary>
        public const int MostParts = 40;

        private const float Pitch = 22;
        private const int Columns = (int)(BoardWidth / Pitch), Rows = (int)(BoardHeight / Pitch);
        private const int Tries = 260, Shortest = 7, Longest = 34, MostBends = 6;

        public float Start => IsUpright ? Points[0].Y : Points[0].X;
        public float End => IsUpright ? Points[^1].Y : Points[^1].X;
        public float Left => IsUpright ? MathF.Min(Points[0].X, Points[^1].X) : Points[0].X;

        /// <summary>The whole board, the same every time.</summary>
        public static Trace[] Board()
        {
            var random = new Random(11);
            var taken = new bool[Columns, Rows];
            List<Trace> traces = [];
            for (int attempt = 0; attempt < Tries; attempt++)
            {
                if (Walk(random, taken) is { } trace)
                {
                    traces.Add(trace);
                }
            }

            return [.. traces];
        }

        // Steps on from a random place, bending now and then, until the way is taken or it is long enough.
        private static Trace? Walk(Random random, bool[,] taken)
        {
            bool upright = random.Next(3) == 0;
            int column = random.Next(Columns), row = random.Next(Rows);
            int longest = random.Next(Shortest, Longest);
            if (taken[column, row])
            {
                return null;
            }

            List<(int Column, int Row)> cells = [(column, row)];
            List<Vector2> points = [At(column, row)];
            int slant = 0, straight = 0;
            while (cells.Count < longest)
            {
                int turned = slant != 0 ? 0 : (random.Next(2) * 2) - 1;
                bool bends = straight > (slant != 0 ? 1 : 4) && random.Next(4) == 0 && points.Count <= MostBends;
                if (bends && IsFree(column, row, turned))
                {
                    points.Add(At(column, row));
                    (slant, straight) = (turned, 0);
                }

                if (!IsFree(column, row, slant))
                {
                    break;
                }

                (column, row) = Next(column, row, slant);
                cells.Add((column, row));
                straight++;
            }

            if (cells.Count < Shortest)
            {
                return null;
            }

            foreach ((int cellColumn, int cellRow) in cells)
            {
                taken[cellColumn, cellRow] = true;
            }

            points.Add(At(column, row));
            return new Trace([.. points], upright);

            (int Column, int Row) Next(int fromColumn, int fromRow, int side) =>
                upright ? (fromColumn + side, fromRow + 1) : (fromColumn + 1, fromRow + side);

            // A slanting step also needs the place beside it, so that it can't cross another trace between two places.
            bool IsFree(int fromColumn, int fromRow, int side)
            {
                (int toColumn, int toRow) = Next(fromColumn, fromRow, side);
                return toColumn is >= 0 and < Columns && toRow is >= 0 and < Rows
                    && !taken[toColumn, toRow]
                    && (side == 0 || !taken[toColumn, fromRow] || !taken[fromColumn, toRow]);
            }
        }

        private static Vector2 At(int column, int row) => new((column + 0.5f) * Pitch, (row + 0.5f) * Pitch);
    }
}
