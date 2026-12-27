namespace CushtyUI.Hosting;

/// <summary>
/// The log of a session <c>--ask</c> keeps, line by line: which of them answer, which say why the app doesn't run,
/// and which are <c>dotnet watch</c> and the build talking to themselves.
/// </summary>
internal sealed class SessionLog
{
    private const string Watch = "dotnet watch ";

    // Each error of a build is printed as it's found and again at its end.
    private readonly HashSet<string> _errors = [];
    private bool _crashed;

    /// <summary>Whether the app is up: its first line was read, and not yet that it ended.</summary>
    public bool Runs { get; private set; }

    /// <summary>The app doesn't run and won't until a file is saved: it closed, failed or doesn't compile.</summary>
    public bool Ended { get; private set; }

    /// <summary>
    /// The app closed, or is about to, to start again, for an edit or as asked: it does when a file is saved.
    /// </summary>
    public bool NeedsRestart { get; private set; }

    /// <summary>The number of the last ask answered.</summary>
    public string? Answered { get; private set; }

    /// <summary>Whether a line told so far says that something failed.</summary>
    public bool Failed { get; private set; }

    /// <summary>Forgets that something failed, for the next ask.</summary>
    public void Begin() => Failed = false;

    /// <summary>The app starts again.</summary>
    public void Restarted() => (NeedsRestart, Ended, IsSilent) = (false, false, true);

    /// <summary>Whether nothing was said since the app was to start again.</summary>
    public bool IsSilent { get; private set; }

    /// <summary>Takes the log's next line; true when it's for the one asking.</summary>
    public bool Tells(string line)
    {
        IsSilent = false;
        if (line.StartsWith(AskedLines.Answered, StringComparison.Ordinal))
        {
            Answered = line[AskedLines.Answered.Length..];
            return false;
        }

        if (line.StartsWith("[cushtyui] headless ", StringComparison.Ordinal))
        {
            Runs = true;
            Ended = false;
            NeedsRestart = false;
            _crashed = false;
            _errors.Clear();
            return false;
        }

        if (line == AskedLines.Restarts || line.StartsWith(HotReload.NeedsRestart, StringComparison.Ordinal))
        {
            NeedsRestart = true;
            return false;
        }

        bool compileError = line.Contains(": error ", StringComparison.Ordinal);
        if (line.StartsWith(Watch, StringComparison.Ordinal))
        {
            FollowWatch(line);
            bool watchFailed = line.Contains("An unexpected error occurred", StringComparison.Ordinal);
            Failed |= watchFailed;
            return watchFailed || (compileError && Fails(line));
        }

        if (compileError)
        {
            return Fails(line);
        }

        _crashed |= line.StartsWith("Unhandled exception", StringComparison.Ordinal);
        Failed |= _crashed || line.StartsWith("error: ", StringComparison.Ordinal);
        return Runs || _crashed;
    }

    private void FollowWatch(string line)
    {
        _crashed = false;
        if (line.Contains("Waiting for a file to change", StringComparison.Ordinal))
        {
            Runs = false;
            Ended = true;
        }
        else if (line.Contains("Fix the error to continue", StringComparison.Ordinal))
        {
            Ended = !Runs;
        }
        else if (line.Contains("Exited", StringComparison.Ordinal)
            || line.Contains("Restart", StringComparison.Ordinal))
        {
            Runs = false;
        }
        else if (line.Contains("Building", StringComparison.Ordinal))
        {
            Ended = false;
        }
    }

    private bool Fails(string line)
    {
        Failed = true;
        int message = line.IndexOf(": error ", StringComparison.Ordinal);
        int project = line.LastIndexOf(" [", StringComparison.Ordinal);
        return _errors.Add(project > message ? line[message..project] : line[message..]);
    }
}
