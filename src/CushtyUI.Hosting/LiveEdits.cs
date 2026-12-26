namespace CushtyUI.Hosting;

/// <summary>
/// Keeps a headless session under <c>dotnet watch</c> in step with the source: a command sent straight after an edit
/// is saved waits for its patch, rather than answering from the page as it was, and says so when none comes. An edit
/// that restarts the app instead brings it back to its <see cref="Place"/>.
/// </summary>
internal sealed class LiveEdits(SourceEdits edits, SessionPlace? place = null, string? picture = null)
{
    // The first patch of a session loads the compiler, and one for a new file its project; another takes a fraction
    // of a second.
    private static readonly TimeSpan FirstPatch = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan NextPatch = TimeSpan.FromSeconds(2);
    // For the patch after one that came while an edit was being saved.
    private static readonly TimeSpan FollowingPatch = TimeSpan.FromSeconds(0.5);

    private int _patches;
    private TimeSpan _slowest;
    private DateTime _told;
    private PageElement? _page;
    private bool _restarts;

    /// <summary>Whether <c>dotnet watch</c> started this app and patches it.</summary>
    public static bool UnderWatch => HotReload.On && Environment.GetEnvironmentVariable("DOTNET_WATCH") == "1";

    /// <summary>
    /// Whether the app has to start again: a command asked for it, or an edit was patched in that the page already
    /// open can't run (<see cref="HotReload.AddedField"/>).
    /// </summary>
    public bool NeedsRestart => _restarts || HotReload.AddedField != null;

    /// <summary>Whether something starts the app again when it closes, as <c>--ask</c> does.</summary>
    public bool CanRestart { get; init; }

    /// <summary>Where the session is, for the app started again to go back to.</summary>
    public SessionPlace? Place => place;

    /// <summary>The file a picture of what an edit changed goes to, or null for none.</summary>
    public string? Picture => picture;

    /// <summary>
    /// Has the app started again once it closes, back at its <see cref="Place"/> with its data afresh.
    /// </summary>
    public void Restart(TextWriter output)
    {
        _restarts = true;
        place?.Wait(SessionPlace.Restart);
        output.WriteLine(AskedLines.Restarts);
        output.Flush();
    }

    /// <summary>Keeps the page as a command left it, to compare with once it's patched.</summary>
    public void Remember(HeadlessHost host) => _page = PageOf(host);

    /// <summary>What is otherwise on the page now than when it was remembered; null when it never was.</summary>
    public PageChanges? Changes(HeadlessHost host)
    {
        PageElement? before = _page;
        _page = PageOf(host);
        return before != null && _page != null ? new PageChanges(before, _page) : null;
    }

    /// <summary>
    /// Waits until the running code has every edit saved so far: null then, or what to say when it hasn't been
    /// patched with the last one in the time a patch takes. <paramref name="command"/> is the one to run then, or in
    /// the app started again when that's how the edit is taken up.
    /// </summary>
    public string? WaitForPatch(HeadlessHost host, string command)
    {
        string? behind = Wait(host, command);
        place?.Wait(null);
        return behind;
    }

    private static PageElement? PageOf(HeadlessHost host) =>
        PageElement.Of(host.Elements, host.Elements.InspectRoot);

    private string? Wait(HeadlessHost host, string command)
    {
        while (true)
        {
            edits.Look();
            TakeUp(host);
            if (edits.Latest is not { } file)
            {
                return null;
            }

            TimeSpan waited = DateTime.UtcNow - (edits.LatestMayBeIn ? host.Patched : edits.Saved);
            if (waited < Limit)
            {
                place?.Wait(command);
                Thread.Sleep(10);
            }
            else if (edits.LatestMayBeIn)
            {
                edits.NothingFollowed();
            }
            else
            {
                return FormattableString.Invariant(
                    $"the window is older than {Path.GetFileName(file)}, saved {waited.TotalSeconds:0.0} s ago");
            }
        }
    }

    /// <summary>True the first time the window is behind an edit: once told, a command runs on it as it is.</summary>
    public bool TellFirst()
    {
        bool first = _told != edits.Saved;
        _told = edits.Saved;
        return first;
    }

    // How long the edit waited for may still take: some times what the slowest took on this machine.
    private TimeSpan Limit
    {
        get
        {
            if (edits.LatestMayBeIn)
            {
                return FollowingPatch;
            }

            if (_patches == 0 || edits.HasNewFile)
            {
                return FirstPatch;
            }

            var slow = TimeSpan.FromTicks(Math.Min(_slowest.Ticks * 5, FirstPatch.Ticks));
            return slow > NextPatch ? slow : NextPatch;
        }
    }

    private void TakeUp(HeadlessHost host)
    {
        int patches = host.Patches;
        if (patches == _patches)
        {
            return;
        }

        bool first = _patches == 0;
        _patches = patches;
        TimeSpan took = host.Patched - edits.Saved;
        if (!first && edits.Latest != null && !edits.HasNewFile && took > _slowest)
        {
            _slowest = took;
        }

        edits.Patched(host.Patched, first);
    }
}
