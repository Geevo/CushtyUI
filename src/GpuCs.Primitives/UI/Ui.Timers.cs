namespace GpuCs.UI;

// What a render asks of the clock: a command to run at a time, a render at a time, a render at the next frame. Each is
// asked again by every render that still wants it, as an element is described again, so a page that stops asking (its
// upload done, the page hidden) has no timer left to cancel.
public sealed partial class Ui<TMsg>
{
    private readonly List<(double Due, TMsg Command)> _timers = [];

    internal List<(double Due, TMsg Command)> Timers => _timers;

    // The soonest time a render asked to be made at, or infinity.
    internal double RenderDue { get; private set; } = double.PositiveInfinity;

    /// <summary>
    /// Runs <paramref name="command"/> when the window's clock reaches <paramref name="time"/> (in seconds, as
    /// <c>Now</c> reads), and the window renders after it: an upload's next step, a banner's wait. Ask again in each
    /// render that still wants it, <c>At(_uploadNext, StepCommand)</c>, with the time worked out from state; a time
    /// that's infinite or NaN asks for nothing. A command that has run isn't run again for the same time, so one that
    /// leaves the time where it was runs once, not each render.
    /// </summary>
    public void At(double time, TMsg command)
    {
        if (double.IsFinite(time))
        {
            _timers.Add((time, command));
        }
    }

    /// <summary>
    /// Renders the window again when the clock reaches <paramref name="time"/>, for what a render shows by time: a
    /// clock, "3 s ago", a countdown. Ask in each render, <c>RenderAt(Math.Floor(Now) + 1)</c> for each second.
    /// </summary>
    public void RenderAt(double time)
    {
        if (time > Now && time < RenderDue)
        {
            RenderDue = time;
        }
    }

    // Whether the render asked to be made again at the next frame.
    internal bool NextFrameWanted { get; private set; }

    /// <summary>
    /// Renders the window again at the next frame, as long as each render asks: what changes every frame, a game, a
    /// chart of live data. The next render is made once this one's frame is under way, one a frame, never faster than
    /// the display shows them. Motion the framework draws (springs, transitions) needs none: it renders while it moves.
    /// </summary>
    public void RenderNextFrame() => NextFrameWanted = true;

    private void ResetTimers()
    {
        _timers.Clear();
        RenderDue = double.PositiveInfinity;
        NextFrameWanted = false;
    }
}
