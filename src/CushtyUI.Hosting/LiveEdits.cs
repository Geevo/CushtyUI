namespace CushtyUI.Hosting;

/// <summary>
/// Keeps a headless session under <c>dotnet watch</c> in step with the source: a command sent straight after an edit
/// is saved waits for its patch, rather than answering from the page as it was, and says so when none comes. An edit
/// that restarts the app instead brings it back to its <see cref="Place"/>.
/// </summary>
internal sealed class LiveEdits(SourceEdits edits, SessionPlace? place = null, string? picture = null) : IDisposable
{
    // The first patch of a session loads the compiler, and one for a new file its project; another takes a fraction
    // of a second.
    private static readonly TimeSpan FirstPatch = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan NextPatch = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan UnknownPatch = TimeSpan.FromSeconds(5);

    // For an edit saved as the app came up. dotnet watch starts looking for edits a moment later, about 2 s on a slow
    // laptop, and never patches in one saved before then. So this waits less than FirstPatch before starting again.
    private static readonly TimeSpan NotYetWatched = TimeSpan.FromSeconds(5);

    private int _patches;
    private DateTime _patched;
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

    /// <summary>When the app came up.</summary>
    public DateTime Started { get; init; } = DateTime.UtcNow;

    /// <summary>Where the session is, for the app started again to go back to.</summary>
    public SessionPlace? Place => place;

    /// <summary>What the session did, for <c>save</c>; null in one that can't start the app again to run it.</summary>
    public SessionSteps? Steps { get; init; }

    /// <summary>The file a picture of what an edit changed goes to, or null for none.</summary>
    public string? Picture => picture;

    /// <summary>
    /// Has the app started again once it closes, back at its <see cref="Place"/> with its data afresh, and
    /// <paramref name="waiting"/>, a command, to run then.
    /// </summary>
    public void Restart(TextWriter output, string waiting = SessionPlace.Restart)
    {
        _restarts = true;
        place?.Wait(waiting);
        output.WriteLine(AskedLines.Restarts);
        output.Flush();
    }

    public void Dispose() => edits.Dispose();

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
    /// the app started again when that's how the edit is taken up, which <paramref name="output"/> is told.
    /// </summary>
    public string? WaitForPatch(HeadlessHost host, string command, TextWriter output)
    {
        string? behind = Wait(host, command);
        if (behind != null && CanRestart && !edits.Failed)
        {
            Restart(output);
            return null;
        }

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

            TimeSpan waited = DateTime.UtcNow - (PatchedWithoutIt ? _patched : edits.Saved);
            if (waited < Limit && !edits.Failed)
            {
                place?.Wait(command);
                Thread.Sleep(10);
            }
            else if (!edits.Settle())
            {
                TimeSpan ago = DateTime.UtcNow - edits.Saved;
                return FormattableString.Invariant(
                    $"the window is older than {Path.GetFileName(file)}, saved {ago.TotalSeconds:0.0} s ago");
            }
        }
    }

    // A patch came after the save without it being known to be in. The wait is counted from that patch: the save is
    // being compiled for the next one, or was lost.
    private bool PatchedWithoutIt => _patched > edits.Saved;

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
            if (CanRestart && !edits.Watched && edits.FirstSaved < Started + NotYetWatched)
            {
                return NotYetWatched;
            }

            // dotnet watch has already compiled it, so no later patch will bring it.
            if (edits.Doubtful)
            {
                return NextPatch;
            }

            if (!edits.Watched || edits.HasNewFile)
            {
                return FirstPatch;
            }

            // Once this runs out it's taken to be in, so it has to outlast any patch, and how long one takes on this
            // machine isn't known yet.
            if (edits.MayBeIn && _slowest == default)
            {
                return UnknownPatch;
            }

            var slow = TimeSpan.FromTicks(Math.Min(_slowest.Ticks * 5, FirstPatch.Ticks));
            return slow > NextPatch ? slow : NextPatch;
        }
    }

    private void TakeUp(HeadlessHost host)
    {
        foreach (CodePatch patch in host.PatchesFrom(_patches))
        {
            _patches++;
            _patched = patch.Time;
            bool usual = edits.Watched && !edits.HasNewFile;
            TimeSpan? took = edits.Patched(patch.Time, patch.Types.Select(SourceEdits.NameOf));
            if (usual && took > _slowest)
            {
                _slowest = took.Value;
            }
        }
    }
}
