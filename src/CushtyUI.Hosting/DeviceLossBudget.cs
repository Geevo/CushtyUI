using System.Diagnostics;

namespace CushtyUI.Hosting;

/// <summary>
/// How many device losses a window takes on the GPU before it goes to software for good:
/// a driver that loses the device over and over leaves a window flickering black, where a CPU
/// adapter draws it slowly but steadily. Each loss spends one of <see cref="Losses"/>, and one comes back
/// each <see cref="Forgiveness"/>, so a loss now and then never adds up.
/// </summary>
internal sealed class DeviceLossBudget
{
    public const int Losses = 3;
    public static readonly TimeSpan Forgiveness = TimeSpan.FromMinutes(5);

    private int _spent;
    private long _forgivenFrom;

    /// <summary>True once the budget is spent; it stays spent.</summary>
    public bool Spent { get; private set; }

    /// <summary>Counts a loss seen at <paramref name="timestamp"/> (a <see cref="Stopwatch"/> one).</summary>
    public bool Spend(long timestamp)
    {
        if (Spent)
        {
            return true;
        }

        long period = (long)(Forgiveness.TotalSeconds * Stopwatch.Frequency);
        long forgiven = _spent == 0 ? 0 : (timestamp - _forgivenFrom) / period;
        _spent = (int)Math.Max(0, _spent - forgiven);
        _forgivenFrom = _spent == 0 ? timestamp : _forgivenFrom + forgiven * period;
        _spent++;
        Spent = _spent >= Losses;
        return Spent;
    }
}
