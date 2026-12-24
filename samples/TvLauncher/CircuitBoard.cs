using System.Numerics;

/// <summary>A circuit board at night: chips and small parts, and light running along the traces between them.</summary>
public sealed class CircuitBoard : PaintedScene
{
    private const int Seed = 1979;
    private const float Spread = 7; // between the traces of a bus
    private const float Stride = 70;
    private const uint Gold = 0xFFD28A;

    private static readonly RectF[] Chips =
    [
        new(420, 66, 126, 112), new(690, 322, 150, 118), new(112, 306, 112, 98), new(326, 420, 92, 56),
        new(772, 96, 84, 66), new(276, 96, 84, 62), new(480, 292, 80, 80),
    ];

    // The middle trace of each bus, from chip to chip, and how many run together.
    private static readonly (int Count, Vector2[] Run)[] Buses =
    [
        (7, [new(546, 122), new(640, 122), new(664, 146), new(772, 146)]),
        (6, [new(360, 126), new(374, 126), new(390, 110), new(420, 110)]),
        (7, [new(766, 322), new(766, 270), new(808, 228), new(808, 162)]),
        (6, [new(224, 356), new(330, 356), new(354, 332), new(480, 332)]),
        (6, [new(560, 332), new(612, 332), new(640, 360), new(690, 360)]),
        (5, [new(168, 306), new(168, 250), new(190, 228), new(300, 228), new(318, 210), new(318, 158)]),
        (5, [new(372, 420), new(372, 392), new(420, 344), new(420, 252), new(470, 202), new(470, 178)]),
        (5, [new(418, 448), new(560, 448), new(600, 408), new(690, 408)]),
        (6, [new(840, 380), new(890, 380), new(912, 358), new(912, 0)]),
        (5, [new(112, 356), new(70, 356), new(44, 330), new(44, 0)]),
        (6, [new(520, 292), new(520, 250), new(560, 210), new(640, 210), new(672, 242), new(700, 242), new(736, 278),
            new(736, 322)]),
        (5, [new(166, 404), new(166, 470), new(196, 500), new(300, 500), new(340, 540)]),
        (6, [new(760, 440), new(760, 480), new(720, 520), new(560, 520), new(540, 540)]),
        (4, [new(480, 66), new(480, 30), new(510, 0)]),
    ];

    private static readonly Vector2[][] Paths = [.. Buses.Select(bus => Traces.Strides(bus.Run, Stride))];

    protected override double Step => 0.3;
    protected override float Ground => 0.66f;

    protected override void Under(bool works, int step)
    {
        for (int chip = 0; chip < Chips.Length; chip++)
        {
            RectF body = Chips[chip];
            float busy = 0.25f + (0.75f * Chance(chip, step / 5));
            Glow(chip, new Vector2(body.X + (body.Width / 2), body.Y + (body.Height / 2)), body.Width * 1.7f,
                body.Height * 1.7f, Lamp(chip), works ? busy : 0);
        }

        for (int light = 0; light < Paths.Length; light++)
        {
            Runner(100 + light, Paths[light], 130, Lamp(light), step + (light * 5), 5 + (light % 4), works);
        }
    }

    protected override ImageSource Paint()
    {
        var canvas = new Canvas(0.93f);
        var room = new BoardRoom();
        var random = new Random(Seed);
        foreach (RectF chip in Chips)
        {
            room.Take(chip.X - 8, chip.Y - 8, chip.Width + 16, chip.Height + 16);
        }

        foreach ((int count, Vector2[] run) in Buses)
        {
            for (int trace = 0; trace < count; trace++)
            {
                Vector2[] wire = Traces.Beside(run, (trace - ((count - 1) / 2f)) * Spread);
                room.Take(wire);
                canvas.Path(wire, 1.8f, Ink.Clear(0.72f));
            }
        }

        SmallParts(canvas, room, random);
        for (int walk = 0; walk < 2600; walk++)
        {
            if (room.Walk(random, 34) is { } wire)
            {
                canvas.Path(wire, 1.3f, Ink.Clear(0.42f));
                Via(canvas, wire[0]);
                Via(canvas, wire[^1]);
            }
        }

        foreach (RectF chip in Chips)
        {
            Chip(canvas, chip);
        }

        return canvas.ToImage();
    }

    private static void Via(Canvas canvas, Vector2 at)
    {
        canvas.Disc(at, 2.9f, Ink.Dark(0.93f));
        canvas.Ring(at, 2.3f, 1.3f, Ink.Clear(0.62f));
    }

    private static void SmallParts(Canvas canvas, BoardRoom room, Random random)
    {
        for (int part = 0; part < 420; part++)
        {
            bool upright = random.Next(2) == 0;
            float width = upright ? 7 : 14, height = upright ? 14 : 7;
            float x = random.Next(130) * BoardRoom.Pitch, y = random.Next(74) * BoardRoom.Pitch;
            if (!room.IsFree(x - 4, y - 4, width + 8, height + 8))
            {
                continue;
            }

            room.Take(x - 3, y - 3, width + 6, height + 6);
            canvas.Box(x, y, width, height, Ink.Dark(0.97f), 1);
            canvas.Box(x, y, width, height, Ink.Of(0xFFFFFF, 0.07f), 1);
            float endWidth = upright ? width : 3.5f, endHeight = upright ? 3.5f : height;
            canvas.Box(x, y, endWidth, endHeight, Ink.Of(Gold, 0.34f), 1);
            canvas.Box(x + width - endWidth, y + height - endHeight, endWidth, endHeight, Ink.Of(Gold, 0.34f), 1);
        }
    }

    private static void Chip(Canvas canvas, RectF body)
    {
        const float PinPitch = 7, PinLength = 6;
        for (float along = 8; along < body.Width - 6; along += PinPitch)
        {
            canvas.Box(body.X + along - 1.5f, body.Y - PinLength, 3, PinLength, Ink.Of(Gold, 0.42f));
            canvas.Box(body.X + along - 1.5f, body.Bottom, 3, PinLength, Ink.Of(Gold, 0.42f));
        }

        for (float along = 8; along < body.Height - 6; along += PinPitch)
        {
            canvas.Box(body.X - PinLength, body.Y + along - 1.5f, PinLength, 3, Ink.Of(Gold, 0.42f));
            canvas.Box(body.Right, body.Y + along - 1.5f, PinLength, 3, Ink.Of(Gold, 0.42f));
        }

        canvas.Box(body.X, body.Y, body.Width, body.Height, Ink.Dark(0.965f), 4);
        canvas.Frame(body.X, body.Y, body.Width, body.Height, 1.2f, Ink.Clear(0.6f), 4);
        canvas.Frame(body.X + 9, body.Y + 9, body.Width - 18, body.Height - 18, 1, Ink.Clear(0.3f), 2);
        canvas.Disc(new Vector2(body.X + 17, body.Y + 17), 2.5f, Ink.Clear(0.7f));
        for (int line = 0; line < 3; line++)
        {
            float width = body.Width * (line == 1 ? 0.42f : 0.3f);
            canvas.Box(body.X + (body.Width * 0.26f), body.Y + (body.Height / 2) - 9 + (line * 7), width, 2.4f,
                Ink.Clear(0.34f), 1);
        }
    }
}
