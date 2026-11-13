using GpuCs.Platform;

namespace GpuCs.Desktop;

/// <summary>
/// Application-side logic. All callbacks run on the main (application) thread; they describe
/// intent by sending commands through <see cref="UiContext"/> and never touch presentation state.
/// </summary>
public abstract class DesktopApp
{
    /// <summary>Called once, after the window and renderer exist, before the window is shown.</summary>
    public virtual void OnStart(UiContext ui) { }

    /// <summary>Logical size or DPI scale changed.</summary>
    public virtual void OnResize(UiContext ui) { }

    public virtual void OnEvent(UiContext ui, in PlatformEvent ev) { }

    /// <summary>
    /// Called once after a batch of events (everything pending when the loop woke), before the batch
    /// is committed. Work that only needs the latest state (for example re-rendering for a pointer
    /// that moved eight times in the batch) belongs here, not in <see cref="OnEvent"/>.
    /// </summary>
    public virtual void OnEventsHandled(UiContext ui) { }

    /// <summary>
    /// Optional app timer: return an absolute clock time (seconds) to be woken at, or
    /// <see cref="double.PositiveInfinity"/> for none. Checked after every batch of events.
    /// </summary>
    public virtual double NextTimer(UiContext ui) => double.PositiveInfinity;

    public virtual void OnTimer(UiContext ui) { }

    /// <summary>The app's elements as a semantic tree (roles, names, state), or null if it has none.</summary>
    public virtual GpuCs.UI.ISemanticTree? SemanticTree => null;

    /// <summary>What assistive technologies can do to the app's elements, or null if nothing.</summary>
    public virtual GpuCs.UI.ISemanticActions? SemanticActions => null;
}
