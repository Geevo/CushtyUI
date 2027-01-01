namespace CushtyUI.Platform.Pacing;

/// <summary>
/// Frame pacing on the render thread: starts each frame of an animation, drag or burst of typing just before the
/// refresh that will show it, instead of as soon as the swapchain has an image, which under FIFO runs ahead of the
/// display so that a frame waits behind the ones before it. Implemented from the compositor's presentation
/// feedback on Wayland (<see cref="WaylandPresentationFeedback"/>) and from DWM's composition timing on Windows
/// (<see cref="DwmFramePacing"/>). Called only on the render thread.
/// </summary>
internal interface IFramePacer
{
    /// <summary>Starts the statistics over.</summary>
    void Reset();

    /// <summary>Delivers whatever the platform has told us, without blocking.</summary>
    void Poll();

    /// <summary>
    /// Waits until the frame about to be made should start. <paramref name="beforeStart"/> runs once, a little before
    /// that (the app thread's paced work goes there), or at once when nothing is waited for.
    /// </summary>
    void Pace(Func<bool> stop, Action beforeStart);

    /// <summary>
    /// Right after the swapchain image was acquired (a <see cref="System.Diagnostics.Stopwatch"/> timestamp).
    /// </summary>
    void Acquired(long time);

    /// <summary>
    /// Right before the frame is presented; <paramref name="continuing"/> if the one before it left something
    /// animating, or it is one of a page rendering every frame.
    /// </summary>
    void BeforePresent(long inputStamp, bool continuing);

    /// <summary>Right after the present: the submit time.</summary>
    void AfterPresent(long submit);

    /// <summary>
    /// A page rendering every frame changed nothing, and is told at <paramref name="time"/> to render the next, as if
    /// there had been a frame.
    /// </summary>
    void PassFrame(long time)
    {
    }

    /// <summary>
    /// The next frame shows input: it goes out as soon as it can, not held for a refresh <see cref="PassFrame"/> let
    /// pass.
    /// </summary>
    void ForgetPassedFrame()
    {
    }

    /// <summary>
    /// With nothing to draw: waits until <paramref name="work"/> is set or <paramref name="seconds"/> have passed, a
    /// little after at most.
    /// </summary>
    void WaitFor(WaitHandle work, double seconds) => WaitInMilliseconds(work, seconds);

    /// <summary>As <see cref="WaitFor"/>, by the whole millisecond: up to one late.</summary>
    static void WaitInMilliseconds(WaitHandle work, double seconds) =>
        work.WaitOne((int)Math.Clamp(Math.Ceiling(seconds * 1000), 1, int.MaxValue));

    /// <summary>The display's settings changed, and its refresh may be another from now on.</summary>
    void DisplayChanged()
    {
    }

    /// <summary>The display's refresh period in milliseconds, or 0 until it is known.</summary>
    double RefreshMs { get; }
}
