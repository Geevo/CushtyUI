using System.Globalization;

namespace CushtyUI.Hosting;

/// <summary>
/// Where a headless session under <c>dotnet watch</c> is, kept in a file so that the app comes back to it when an edit
/// restarts it: the window's settings, the tabs shown and the command that was waiting for the edit. Nothing else the
/// session did is done again, as a click may have saved, sent or deleted something.
/// </summary>
internal sealed class SessionPlace(string file)
{
    /// <summary>The command that starts the app again, waiting in the place while it does.</summary>
    public const string Restart = "restart";

    private const string Setting = "setting ";
    private const string Tab = "tab ";
    private const string TreeItem = "treeitem ";
    private const string Waiting = "waiting ";

    // Commands that say how the window is: the last of each is kept.
    private static readonly string[] Settings = ["size", "scale", "textscale", "theme", "lang", "motion", "remote"];

    private readonly List<string> _settings = [];
    private readonly List<string> _restored = [];
    private List<string> _shown = [];
    private string? _waiting;
    private string _written = "";

    /// <summary>The commands that put the window back where it was, as a script has them.</summary>
    public IReadOnlyList<string> Restored => _restored;

    /// <summary>
    /// Whether a command saves the session: it runs from the app's own start, with nothing put back first.
    /// </summary>
    public static bool IsSave(string command) =>
        command.Split(' ')[0] == SessionSteps.Save;

    /// <summary>
    /// This app's, in a file beside it: empty when <c>dotnet watch</c> starts it for the first time.
    /// </summary>
    public static SessionPlace OfThisApp()
    {
        var place = new SessionPlace(Path.Combine(AppContext.BaseDirectory, "headless-session.txt"));
        string? iteration = Environment.GetEnvironmentVariable("DOTNET_WATCH_ITERATION");
        if (!int.TryParse(iteration, NumberStyles.None, CultureInfo.InvariantCulture, out int start) || start <= 1)
        {
            place.Forget();
        }

        return place;
    }

    /// <summary>
    /// Puts the window back where the session was before the restart, <paramref name="run"/> running a setting's
    /// command, and says so. Returns the command that was waiting for the edit, to run now.
    /// </summary>
    public string? GoBack(HeadlessHost host, TextWriter output, Action<string> run)
    {
        List<string> back = [];
        List<string> lost = [];
        string? waiting = null;
        string[] lines = Read();
        _written = string.Join('\n', lines); // with a command waiting, which goes from it now
        if (lines.Length > 0 && lines[^1].StartsWith(Waiting, StringComparison.Ordinal)
            && IsSave(lines[^1][Waiting.Length..]))
        {
            Save(host);
            return lines[^1][Waiting.Length..];
        }

        foreach (string line in lines)
        {
            if (line.StartsWith(Waiting, StringComparison.Ordinal))
            {
                waiting = line[Waiting.Length..];
                continue;
            }

            string said = Said(line);
            try
            {
                Restore(host, line, run);
                back.Add(said);
            }
            catch (Exception error) when (error is InvalidOperationException or ArgumentException or FormatException)
            {
                lost.Add(said);
            }
        }

        bool wasAsked = waiting == Restart;
        if (lines.Length > 0)
        {
            output.WriteLine(
                (wasAsked ? "note: the app started again" : "note: an edit restarted the app")
                    + (back.Count > 0 ? "; back to " + string.Join(", ", back) : "")
                    + (lost.Count > 0 ? "; no longer there: " + string.Join(", ", lost) : "")
                    + ". What was typed, scrolled or opened is as at a start");
            output.Flush();
        }

        Save(host);
        return wasAsked ? null : waiting;
    }

    /// <summary>A command ran: kept when it says how the window is.</summary>
    public void Did(string command)
    {
        string name = command.Split(' ')[0].ToLowerInvariant();
        if (Settings.Contains(name))
        {
            _settings.RemoveAll(setting => setting.Split(' ')[0].Equals(name, StringComparison.OrdinalIgnoreCase));
            _settings.Add(command);
        }
    }

    /// <summary>
    /// <paramref name="command"/> is waiting for an edit, which may end this process; null when it's about to run.
    /// </summary>
    public void Wait(string? command)
    {
        if (_waiting != command)
        {
            _waiting = command;
            Write();
        }
    }

    /// <summary>Keeps the settings and the tabs shown now.</summary>
    public void Save(HeadlessHost host)
    {
        IReadOnlyList<SemanticNode> nodes = host.Semantics();
        // An open dialog hides the page behind it: the tabs are those there were before it.
        if (!nodes.Any(node => node.Is(SemanticState.Modal)))
        {
            _shown = [.. nodes.Where(IsShown).Select(node => (node.Role == Role.Tab ? Tab : TreeItem) + node.Name)];
        }

        Write();
    }

    /// <summary>The session ended: the next one starts afresh.</summary>
    public void Forget() => File.Delete(file);

    private static bool IsShown(SemanticNode node) =>
        node.Role is Role.Tab or Role.TreeItem
        && node.Is(SemanticState.Selected)
        && !string.IsNullOrEmpty(node.Name)
        && !node.Name.Contains('\n');

    private void Restore(HeadlessHost host, string line, Action<string> run)
    {
        if (line.StartsWith(Setting, StringComparison.Ordinal))
        {
            string command = line[Setting.Length..];
            run(command);
            Did(command);
            _restored.Add(command);
            return;
        }

        bool isTab = line.StartsWith(Tab, StringComparison.Ordinal);
        string name = isTab ? line[Tab.Length..] : line[TreeItem.Length..];
        Role role = isTab ? Role.Tab : Role.TreeItem;
        bool shown = host.Semantics().Any(node => node.Role == role && node.Name == name && IsShown(node));
        if (!shown)
        {
            host.Click(name, role);
            host.Settle();
            string quoted = name.Replace("\\", "\\\\").Replace("\"", "\\\"");
            _restored.Add($"click \"{quoted}\" {(isTab ? "tab" : "treeitem")}");
        }
    }

    private static string Said(string line)
    {
        if (line.StartsWith(Setting, StringComparison.Ordinal))
        {
            return line[Setting.Length..];
        }

        return $"\"{line[(line.IndexOf(' ', StringComparison.Ordinal) + 1)..]}\"";
    }

    private string[] Read()
    {
        try
        {
            return File.ReadAllLines(file);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private void Write()
    {
        IEnumerable<string> lines = _settings.Select(setting => Setting + setting).Concat(_shown);
        string text = string.Join('\n', _waiting == null ? lines : lines.Append(Waiting + _waiting));
        if (text != _written)
        {
            _written = text;
            File.WriteAllText(file, text);
        }
    }
}
