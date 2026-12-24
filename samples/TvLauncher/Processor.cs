/// <summary>
/// The room as the inside of a busy processor: cores that glow in the app's colours as work reaches them, transistors
/// that light, and data on the buses between. The app picks what's busy a few times a second, and the springs carry it
/// there on the render thread.
/// </summary>
public sealed class Processor : PaintedScene
{
    private const int Cores = Die.CoreColumns * Die.CoreRows;
    private const int Packets = 9;
    private const int PacketSteps = 6; // from one start to the next
    private const float PacketLength = 54;
    private const float BusStart = 64;
    private const float BusEnd = 896 - PacketLength;

    private static readonly SpringSpec Travel = new(1.5, 0);

    // The middle of each bus, down the screen.
    private static readonly float[] Buses = [206, 269, 333];

    private Die? _die;

    protected override double Step => 0.4;
    protected override float Ground => 0.24f;

    protected override ImageSource Paint()
    {
        _die = Die.Draw();
        return _die.Picture;
    }

    public override void Forget()
    {
        base.Forget();
        foreach (ImageSource sparks in _die?.Sparks ?? [])
        {
            sparks.Dispose();
        }
    }

    protected override void Under(bool works, int step)
    {
        for (int core = 0; core < Cores; core++)
        {
            CoreGlow(core, works ? Load(core, step) : 0);
        }
    }

    protected override void Over(bool works, int step)
    {
        for (int core = 0; core < Cores && _die != null; core++)
        {
            CoreSparks(_die, core, works, step);
        }

        for (int packet = 0; packet < Packets; packet++)
        {
            Packet(packet, works, step);
        }
    }

    private void CoreGlow(int core, float load)
    {
        const float Spill = 26;
        (float x, float y) = Die.CoreAt(core % Die.CoreColumns, core / Die.CoreColumns);
        ColorF color = core % 3 == 1 ? Shown.Second.Mix(ColorF.FromRgb(0xFFFFFF), 0.25f) : Shown.Color;
        using (Column(id: core).Absolute(x - Spill, y - Spill).Opacity(load).Animate(Held ? Stops : Pulse))
        {
            Box().Size(Die.CoreWidth + (2 * Spill), Die.CoreHeight + (2 * Spill))
                .RadialGradient(color.WithAlpha(0.85f), color.WithAlpha(0), RadialExtent.Edges).PaintSpring(Recolor);
        }
    }

    private void CoreSparks(Die die, int core, bool works, int step)
    {
        const float Width = Die.CoreWidth / Die.PartsAcross, Height = Die.CoreHeight / Die.PartsDown;
        (float left, float top) = Die.CoreAt(core % Die.CoreColumns, core / Die.CoreColumns);
        for (int part = 0; part < die.Sparks.Count; part++)
        {
            int place = (core * die.Sparks.Count) + part;
            float lit = works ? Load(core, step) * Chance(place + 100, step) * 1.3f : 0;
            Image(die.Sparks[part], id: 100 + place).Decorative()
                .Absolute(left + (part % Die.PartsAcross * Width), top + (part / Die.PartsAcross * Height))
                .Size(Width, Height).Opacity(MathF.Min(lit, 1)).Animate(Held ? Stops : Pulse);
        }
    }

    // A streak that runs along a bus from one core's column to another's, then waits unseen where it starts next.
    private void Packet(int packet, bool works, int step)
    {
        int turn = step + (packet * 2);
        int run = turn / PacketSteps, at = turn % PacketSteps;
        float bus = Buses[packet % Buses.Length] + (((packet / Buses.Length) - 1) * 4);
        bool forward = (packet + run) % 2 == 0;
        float from = BusStart + (Chance(packet + 300, run) * 0.35f * (BusEnd - BusStart));
        float to = BusEnd - (Chance(packet + 400, run) * 0.35f * (BusEnd - BusStart));
        bool waits = at == 0;
        float x = waits == forward ? from : to;
        bool seen = works && at is >= 1 and <= 3;
        ColorF bright = Shown.Color.Mix(ColorF.FromRgb(0xFFFFFF), 0.7f);
        using (Column(id: 500 + packet).Absolute(0, bus - 1).Translate(x, 0).Animate(Travel).Snap(waits || !works))
        {
            Box().Size(PacketLength, 2).Radius(1)
                .LinearGradient(
                    bright.WithAlpha(forward ? 0 : 1), bright.WithAlpha(forward ? 1 : 0), 90)
                .Opacity(seen ? 1 : 0).Animate(Held ? Stops : SpringSpec.Smooth);
        }
    }

    // How busy a core is: a slow wave that differs for each, with bursts on it.
    private static float Load(int core, int step)
    {
        float wave = 0.5f + (0.5f * MathF.Sin((step * 0.23f) + (core * 2.4f)));
        return 0.12f + (0.5f * wave) + (0.38f * Chance(core, step));
    }
}
