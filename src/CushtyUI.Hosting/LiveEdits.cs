namespace CushtyUI.Hosting;

/// <summary>
/// Keeps a headless session under <c>dotnet watch</c> in step with the source: a command sent straight after an edit
/// is saved waits for its patch, rather than answering from the page as it was, and says so when none comes.
/// </summary>
internal sealed class LiveEdits(SourceEdits edits)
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

    /// <summary>Whether <c>dotnet watch</c> started this app and patches it.</summary>
    public static bool UnderWatch => HotReload.On && Environment.GetEnvironmentVariable("DOTNET_WATCH") == "1";

    /// <summary>
    /// Waits until the running code has every edit saved so far: null then, or what to say when it hasn't been
    /// patched with the last one in the time a patch takes.
    /// </summary>
    public string? WaitForPatch(HeadlessHost host)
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
