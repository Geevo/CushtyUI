namespace CushtyUI.Hosting;

// save tests/add-milk.txt: what the session did, run again from a fresh start and kept as a script when it works.
public static partial class HeadlessScript
{
    /// <summary>
    /// Saves the session's steps, in the app started again for it. False in the one that's asked, whose page is as the
    /// steps left it: it's to start again, with this command waiting.
    /// </summary>
    private static bool Save(
        HeadlessHost host, LiveEdits? edits, List<string> words, bool startedAgain, TextWriter output)
    {
        if (edits is not { CanRestart: true, Steps: { } steps })
        {
            throw new InvalidOperationException(
                "save is for a session --ask keeps: dotnet run -- --ask 'click \"Add\"; expect \"Milk\" present; "
                    + "save tests/add-milk.txt'");
        }

        string path = SessionSteps.PathIn(words);
        if (!startedAgain)
        {
            HasSteps(steps.Steps);
            if (steps.Failed.Count > 0)
            {
                string failed = steps.Failed.Count == 1 ? "1 command" : $"{steps.Failed.Count} commands";
                output.WriteLine($"note: left out {failed} that failed, the last {steps.Failed[^1]}");
            }

            steps.Keep();
            return false;
        }

        string[] again = steps.TakeAgain();
        HasSteps(again);
        for (int i = 0; i < again.Length; i++)
        {
            RunAgain(host, again, i, path);
            steps.Did(again[i]);
            edits.Place?.Did(again[i]);
        }

        steps.WriteTo(path);
        string count = again.Length == 1 ? "1 command" : $"{again.Length} commands";
        output.WriteLine($"saved {path}: {count}, which worked from a fresh start. Run it with: "
            + SessionSteps.RunBy(path));
        if (!again.Any(step => Tokenize(step)[0].Equals("expect", StringComparison.OrdinalIgnoreCase)))
        {
            output.WriteLine(
                "note: it only fails where a command can't be done, as it expects nothing. Say what should be there, "
                    + $"expect \"Milk\" present, and save {path} again");
        }

        return true;
    }

    private static void HasSteps(IReadOnlyList<string> steps)
    {
        if (steps.Count == 0)
        {
            throw new InvalidOperationException(
                "nothing to save: no click, key or expect has worked since the app started");
        }
    }

    // One step of a session, in the app started again. Where it fails the session stays, to look at.
    private static void RunAgain(HeadlessHost host, string[] steps, int index, string path)
    {
        string? why = null;
        try
        {
            Execute(host, Tokenize(steps[index]), TextWriter.Null);
            _ = host.TakeNotes();
            if (host.QuitRequested && index + 1 < steps.Length)
            {
                why = "the app closed";
            }
        }
        catch (Exception error) when (IsCommandError(error))
        {
            why = error.Message;
        }

        if (why != null)
        {
            throw new InvalidOperationException(
                $"{path} isn't saved: from a fresh start, command {index + 1} of {steps.Length} failed, "
                    + $"{steps[index]}: {why}. The session is where it stopped");
        }
    }

    // What a command that can't be done throws; anything else is the app's own error, and ends the run.
    private static bool IsCommandError(Exception error) => error
        is InvalidOperationException
        or ArgumentException
        or FormatException
        or IOException
        or TimeoutException;
}
