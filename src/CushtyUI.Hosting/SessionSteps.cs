namespace CushtyUI.Hosting;

/// <summary>
/// What a headless session did to its app since the app started: each click, key, wait and <c>expect</c> that worked,
/// for <c>save</c> to write as a script. They're kept in a file, as saving starts the app again to run them, and so
/// does an edit <c>dotnet watch</c> can't patch in.
/// </summary>
internal sealed class SessionSteps(string file)
{
    /// <summary>The command that saves them.</summary>
    public const string Save = "save";

    // The first line of a script this wrote, by which it knows one it may write over.
    private const string Heading = "# Saved from a session. Run it with: dotnet run -- --headless ";

    // Commands that look at the window and leave it as it is, or make a file.
    private static readonly string[] Looks =
    [
        "help", "check", "sweep", "shot", "capture", "tree", "find", "actions", "dump", "diff", "windows", "stats",
        "gpu", "names", "urls", "record", "zoom", Save,
    ];

    // Commands that look when they're given nothing to set or do.
    private static readonly string[] LooksAlone = ["clipboard", "lang", "dragout"];

    private readonly List<string> _steps = [];
    private readonly List<string> _failed = [];

    /// <summary>The steps so far, each a script's command.</summary>
    public IReadOnlyList<string> Steps => _steps;

    /// <summary>What was tried since the app started and failed, which a script leaves out.</summary>
    public IReadOnlyList<string> Failed => _failed;

    /// <summary>This app's, in a file beside it.</summary>
    public static SessionSteps OfThisApp() =>
        new(Path.Combine(AppContext.BaseDirectory, "headless-steps.txt"));

    /// <summary>
    /// What a script has for a command a session ran, or null for one that only looked: the clock a
    /// <c>film</c> moved on, and the command an <c>alloc</c> measured, are kept.
    /// </summary>
    public static string? Kept(string command)
    {
        List<string> words = HeadlessScript.Tokenize(command);
        string name = words[0].ToLowerInvariant();
        if (name == "alloc")
        {
            return Kept(command[name.Length..].TrimStart());
        }

        if (name == "film")
        {
            return "advance " + words.Where(word => !word.StartsWith("pad=", StringComparison.Ordinal)).ElementAt(2);
        }

        bool looks = Looks.Contains(name) || (words.Count == 1 && LooksAlone.Contains(name));
        return looks ? null : command;
    }

    /// <summary>The app started, and <paramref name="restored"/> put its window back where it was.</summary>
    public void Begin(IEnumerable<string> restored)
    {
        _steps.Clear();
        _steps.AddRange(restored);
        Keep();
    }

    /// <summary>A command worked.</summary>
    public void Did(string command)
    {
        if (Kept(command) is { } step)
        {
            _steps.Add(step);
            Keep();
        }
    }

    /// <summary>A command failed.</summary>
    public void Failing(string command)
    {
        if (!Looks.Contains(command.Split(' ')[0].ToLowerInvariant()))
        {
            _failed.Add(command);
        }
    }

    /// <summary>
    /// Writes them to the session's file, after the folder that paths are relative to now, for the app started again.
    /// </summary>
    public void Keep() => File.WriteAllLines(file, [Environment.CurrentDirectory, .. _steps]);

    /// <summary>
    /// Takes the steps of the app that ran before this one, to run again from the first, and goes to its folder.
    /// </summary>
    public string[] TakeAgain()
    {
        string[] lines = File.ReadAllLines(file);
        if (lines[0] != Environment.CurrentDirectory)
        {
            Environment.CurrentDirectory = lines[0];
        }

        _steps.Clear();
        return lines[1..];
    }

    /// <summary>The session ended.</summary>
    public void Forget() => File.Delete(file);

    /// <summary>
    /// The file <c>save tests/add-milk.txt</c> names; throws when it names none, or one that <c>save</c> didn't write.
    /// </summary>
    public static string PathIn(List<string> words)
    {
        if (words.Count != 2)
        {
            throw new ArgumentException("save needs the file to write, e.g. save tests/add-milk.txt");
        }

        string path = words[1];
        if (Directory.Exists(path))
        {
            throw new ArgumentException($"{path} is a folder: name a file in it, e.g. save {path}/add-milk.txt");
        }

        if (File.Exists(path)
            && File.ReadLines(path).FirstOrDefault()?.StartsWith(Heading, StringComparison.Ordinal) != true)
        {
            throw new ArgumentException($"{path} is there already and save didn't write it: name another file");
        }

        return path;
    }

    /// <summary>How the script at <paramref name="path"/> is run.</summary>
    public static string RunBy(string path) =>
        "dotnet run -- --headless " + (path.Contains(' ') ? $"\"{path}\"" : path);

    /// <summary>Writes the steps as a script.</summary>
    public void WriteTo(string path)
    {
        if (Path.GetDirectoryName(Path.GetFullPath(path)) is { } folder)
        {
            Directory.CreateDirectory(folder);
        }

        string quoted = path.Contains(' ') ? $"\"{path}\"" : path;
        File.WriteAllText(path, string.Join('\n', [Heading + quoted, .. _steps]) + "\n");
    }
}
