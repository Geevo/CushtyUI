using CushtyUI.Platform;

namespace CushtyUI;

/// <summary>
/// Application-side logic. All callbacks run on the main (application) thread; they describe
/// intent by sending commands through <see cref="UiContext"/> and never touch presentation state.
/// </summary>
public abstract class AppBase
{
    /// <summary>
    /// The app has its own <see cref="OnCloseRequested"/>, so it can act on the computer shutting down (save, or ask
    /// to wait): only then does a host hold up the shutdown for it.
    /// </summary>
    internal bool AnswersClose
    {
        get
        {
            // A delegate to a virtual method is to the override this app runs, which says whose it is.
            Func<UiContext, CloseReason, bool> answer = OnCloseRequested;
            return answer.Method.DeclaringType != typeof(AppBase);
        }
    }

    /// <summary>The window this app runs in: set as the host makes it, before <see cref="OnStart"/>.</summary>
    internal AppWindow? HostWindow;

    /// <summary>
    /// This app's window: its state, bounds and screen, and what it can be asked to do
    /// (<c>Window.State = WindowState.Maximized</c>). Only the app and its views reach it.
    /// </summary>
    protected AppWindow Window =>
        HostWindow ?? throw new InvalidOperationException("The app has no window until its host makes one.");

    /// <summary>
    /// The window changed: <paramref name="changes"/> says what (its state, size, position, activation, screen or
    /// scale). Called once per change, after the events that made it; the views render again for any but a move or
    /// a resize, which lays them out again. This is for acting once, as saving the size or pausing a video
    /// while minimised. A scale change is the moment to reload images drawn for the old one.
    /// </summary>
    public virtual void OnWindowChanged(UiContext ui, WindowChanges changes)
    {
    }

    /// <summary>
    /// How big the window's content is, laid out at the window's size now; null for an app with no views.
    /// </summary>
    internal virtual System.Numerics.Vector2? ContentSize(UiContext ui) => null;

    // The host's word of a change: an app with views renders them again before it calls OnWindowChanged.
    internal virtual void HearWindowChanged(UiContext ui, WindowChanges changes) => OnWindowChanged(ui, changes);

    /// <summary>Called once, after the window and renderer exist, before the window is shown.</summary>
    public virtual void OnStart(UiContext ui)
    {
    }

    /// <summary>Logical size or DPI scale changed.</summary>
    public virtual void OnResize(UiContext ui)
    {
    }

    /// <summary>
    /// An event came to the window: input, a drop, the window hidden or shown. An app with views reads input on its
    /// elements instead (<c>.OnClick</c>, <c>.OnKey</c>).
    /// </summary>
    public virtual void OnEvent(UiContext ui, in PlatformEvent platformEvent)
    {
    }

    /// <summary>
    /// Called once after a batch of events (everything pending when the loop woke), before the batch
    /// is committed. Work that only needs the latest state (for example re-rendering for a pointer
    /// that moved eight times in the batch) belongs here, not in <see cref="OnEvent"/>.
    /// </summary>
    public virtual void OnEventsHandled(UiContext ui)
    {
    }

    /// <summary>
    /// Optional app timer: return an absolute clock time (seconds) to be woken at, or
    /// <see cref="double.PositiveInfinity"/> for none. Checked after every batch of events.
    /// </summary>
    public virtual double NextTimer(UiContext ui) => double.PositiveInfinity;

    // Whether a render asked for the next frame and waits for the one it made to be under way: a timer of a kind, so a
    // headless host settling doesn't wait for it.
    internal virtual bool AwaitsNextFrame => false;

    /// <summary>
    /// Whether a drag held at the edge of what scrolls is scrolling it, which goes on until the button is let go:
    /// a headless script holding a drag settles only until it starts.
    /// </summary>
    internal virtual bool AutoScrolling => false;

    /// <summary>The time <see cref="NextTimer"/> gave has come.</summary>
    public virtual void OnTimer(UiContext ui)
    {
    }

    /// <summary>
    /// The window has had no event for <see cref="UiContext.RestSeconds"/>: give back buffers and caches that grew
    /// for a busier moment (a long list shown once). Called once each time the window comes to rest.
    /// </summary>
    public virtual void OnRest(UiContext ui)
    {
    }

    /// <summary>
    /// The window is asked to close: by the user (its close button, Alt+F4), the app (<c>Window.RequestClose()</c>)
    /// or the computer shutting down or the user signing out, which <paramref name="reason"/> says. Return false to
    /// keep it open (to ask about unsaved changes first, say, in a dialog: the window renders again); true closes it,
    /// which for the main window quits. As the session ends there is little time: save what can't wait, as the system
    /// waits on the answer only briefly.
    /// </summary>
    public virtual bool OnCloseRequested(UiContext ui, CloseReason reason) => true;

    /// <summary>
    /// macOS: the app is asked to open <paramref name="address"/>, a link of a scheme its <c>Info.plist</c> names
    /// (<c>CFBundleURLTypes</c>) or a file of a type it names, as a <c>file://</c> address. It comes here while the app
    /// runs and as it's started for one, soon after <see cref="OnStart"/>; Windows and Linux start the app with the
    /// address on its command line instead. The window renders again after it, and is shown if the app shows it. Any
    /// page can open a link, so what one says is no more to be trusted than what a stranger typed.
    /// </summary>
    public virtual void OnOpenRequested(UiContext ui, string address)
    {
    }

    private string _opening = ""; // the pieces of an address so far

    internal void HearOpen(UiContext ui, in PlatformEvent platformEvent)
    {
        _opening += PlatformEvent.GetText(in platformEvent).ToString();
        if (platformEvent.Continued)
        {
            return;
        }

        string address = _opening;
        _opening = "";
        OnOpenRequested(ui, address);
        RenderAgain();
    }

    /// <summary>Renders again after what the app decided outside a command (a close it refused).</summary>
    internal virtual void RenderAgain()
    {
    }

    /// <summary>
    /// The window closed (by the app, the user, its parent closing or quitting). Its context still works, but nothing
    /// it sends is shown. An <c>async void</c> command still running (a save) goes on to its end, and one begun here
    /// too; as the app quits it has 5 seconds, so end a loop that has no end here.
    /// </summary>
    public virtual void OnClosed(UiContext ui)
    {
    }

    // The host's word of it: an app with commands counts the work it begins there.
    internal virtual void HearClosed(UiContext ui) => OnClosed(ui);

    /// <summary>A file dialog this window showed (<see cref="UiContext.ShowFileDialog"/>) was answered.</summary>
    public virtual void OnFileDialog(UiContext ui, CushtyUI.Platform.FileDialogResult result)
    {
    }

    /// <summary>The app's elements as a semantic tree (roles, names, state), or null if it has none.</summary>
    public virtual CushtyUI.ISemanticTree? SemanticTree => null;

    /// <summary>
    /// Whether the app's colours follow the OS's light or dark preference; false for an app that keeps a theme of its
    /// own, which the headless <c>theme</c> and <c>sweep</c> commands then say rather than check one theme twice.
    /// </summary>
    public virtual bool FollowsSystemTheme => true;

    /// <summary>
    /// For an app keeping a theme of its own, whether it's dark; null when it follows the OS or can't say.
    /// </summary>
    internal virtual bool? OwnThemeIsDark => null;

    /// <summary>The app's own work still running (async commands and tracked tasks), which settle waits for.</summary>
    internal virtual int RunningWork => 0;

    /// <summary>Whether an image has finished loading since the app last looked for ones it shows.</summary>
    internal virtual bool HasUnseenImages => false;

    /// <summary>Carries on with the work that is ready to, its window closed: nothing renders for it.</summary>
    internal virtual void ContinueWork()
    {
    }

    /// <summary>Runs the app's queued continuations in an order <paramref name="seed"/> picks (headless).</summary>
    internal virtual void ShuffleContinuations(int seed)
    {
    }

    /// <summary>
    /// What a request from the app missed: a ScrollIntoView, Focus or ScrollToRow whose key matched nothing, or more
    /// than one element and took the first, written to the debug output and printed by the headless script after the
    /// command that caused it, rather than silently doing nothing.
    /// </summary>
    internal readonly List<string> RequestMisses = [];

    private protected void RequestMissed(string note)
    {
        if (RequestMisses.Count < 16 && !RequestMisses.Contains(note))
        {
            RequestMisses.Add(note);
        }

        System.Diagnostics.Debug.WriteLine("CushtyUI: " + note);
    }

    /// <summary>What assistive technologies can do to the app's elements, or null if nothing.</summary>
    public virtual CushtyUI.ISemanticActions? SemanticActions => null;
}
