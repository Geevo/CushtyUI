namespace CushtyUI.Platform.Pacing;

/// <summary>
/// When the display refreshes, from what the compositor says of it: the time of one refresh and how long each lasts.
/// <para>
/// A window in front is often shown without being composed, and the compositor then says nothing new for up to half a
/// second. What it says first after such a stretch can be wrong, a 240 Hz display's refresh a tenth too long, and no
/// better answer comes until it next composes. Frames aimed by it until then start a little later each time, until a
/// refresh goes by without one. So an answer that doesn't follow from the last is taken once another bears it out.
/// </para>
/// </summary>
internal struct RefreshBeat
{
    // After this many answers not taken the next is, however odd: a display whose refreshes vary never gives two that
    // agree. Wrong ones can come three and more in a row.
    private const int MostDoubted = 8;

    private long _heardTime;
    private long _heardPeriod;
    private int _doubted;

    /// <summary>A refresh's time.</summary>
    public long Time { get; private set; }

    /// <summary>From one refresh to the next, 0 until it's known.</summary>
    public long Period { get; private set; }

    /// <summary>Takes what the compositor says now, which is often what it said before.</summary>
    public void Hear(long time, long period)
    {
        if (time == _heardTime && period == _heardPeriod)
        {
            return;
        }

        bool borneOut = _doubted > 0 && Alike(period, _heardPeriod) && OnBeat(time - _heardTime, period);
        (_heardTime, _heardPeriod) = (time, period);
        if (Period != 0 && !borneOut && _doubted < MostDoubted && !GoesOn(time, period))
        {
            _doubted++;
            return;
        }

        (Time, Period) = (time, period);
        _doubted = 0;
    }

    /// <summary>The display's settings changed: the next new answer is taken as it is.</summary>
    public void DisplayChanged() => _doubted = MostDoubted;

    // Whether it goes on from the refresh known. An answer can have the right length and be half a refresh out. Over
    // more refreshes than this the length isn't known closely enough to tell, and it's taken at its word.
    private readonly bool GoesOn(long time, long period)
    {
        return Alike(period, Period) && (Math.Abs(time - Time) > 300 * Period || OnBeat(time - Time, Period));
    }

    // Right answers differ by a few parts in a hundred thousand, and 59.94 Hz from 60 by one in a thousand.
    private static bool Alike(long period, long other) => Math.Abs(period - other) <= other / 2000;

    // Whether this long is near enough a whole number of refreshes. Two wrong answers can say much the same of a
    // refresh's length, but each puts it in a wrong place of its own.
    private static bool OnBeat(long time, long period)
    {
        long over = Math.Abs(time) % period; // an answer can be earlier than the one it's held against
        return Math.Min(over, period - over) <= period / 20;
    }
}
