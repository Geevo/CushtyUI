/// <summary>A notification on the TV: who it's from, what it says, and when it came.</summary>
public sealed record Notice(string Key, string App, string Title, string Text, DateTimeOffset Posted)
{
    private const int LongestText = 260;

    public ImageSource? Icon { get; init; }

    /// <summary>Whether it leads anywhere: OK opens that.</summary>
    public bool Opens { get; init; }

    /// <summary>One its app keeps changing (a download's progress), which is news only the first time.</summary>
    public bool Updates { get; init; }

    /// <summary>What its line in the list is known by, and the button on it that clears it.</summary>
    public string LineKey { get; } = "line " + Key;

    public string ClearKey { get; } = "clear " + Key;

    /// <summary>What a screen reader says for it.</summary>
    public string Spoken { get; } = $"{App}, {Title}. {Text}";

    /// <summary>On one line, and no longer than a TV's screen has room for.</summary>
    public static string Tidy(string text)
    {
        string line = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return line.Length <= LongestText ? line : line[..(LongestText - 1)].TrimEnd() + "…";
    }
}
