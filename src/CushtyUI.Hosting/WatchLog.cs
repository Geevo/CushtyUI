using System.Text;

namespace CushtyUI.Hosting;

/// <summary>What became of a saved file, by what <c>dotnet watch</c> said.</summary>
internal enum WatchResult
{
    /// <summary>Nothing yet, or it wasn't seen.</summary>
    Unknown,

    /// <summary>It was compiled, and patched in when that changed the code.</summary>
    In,

    /// <summary>The code with it doesn't compile.</summary>
    Failed,

    /// <summary>
    /// It was compiled together with a new file. <c>dotnet watch</c> loads the project again for a new file, and with
    /// some SDKs the other edits are lost then, though it says they were patched in.
    /// </summary>
    Doubtful,
}

/// <summary>
/// What <c>dotnet watch</c> writes to a session's log at <paramref name="path"/>: each file it sees saved, from the
/// <paramref name="folder"/> it runs in, and then what became of it.
/// </summary>
/// <remarks>
/// The lines are written for people and their wording differs between SDKs. One that isn't known here leaves the save
/// at <see cref="WatchResult.Unknown"/>, which is never taken for being in.
/// </remarks>
internal sealed class WatchLog(string path, string folder)
{
    private const string Watch = "dotnet watch ";
    private const string Updated = " updated: ";
    private const string Added = " added: ";
    private static readonly string[] Taken = ["Hot reload succeeded", "changes applied in", "changes to apply"];

    /// <summary>How long it is: a line past here is written later.</summary>
    public long Length => File.Exists(path) ? new FileInfo(path).Length : 0;

    /// <summary>
    /// What became of <paramref name="file"/>, saved before the log was <paramref name="at"/> long. A save it's said
    /// to have seen after that is compiled with the text the file had then or later.
    /// </summary>
    public WatchResult ResultOf(string file, long at)
    {
        bool seen = false;
        bool added = false;
        WatchResult result = WatchResult.Unknown;
        foreach (string line in LinesFrom(at))
        {
            if (FilesAfter(Added, line) is { } made)
            {
                added = true;
                seen |= made.Contains(file);
            }
            else if (FilesAfter(Updated, line) is { } saved)
            {
                seen |= saved.Contains(file);
            }
            else if (Array.Exists(Taken, line.Contains))
            {
                if (seen)
                {
                    return added ? WatchResult.Doubtful : WatchResult.In;
                }

                added = false;
            }
            else if (seen && line.Contains("Unable to apply changes", StringComparison.Ordinal))
            {
                result = WatchResult.Failed; // until a later save mends it
            }
        }

        return result;
    }

    // One is told as `File updated: A.cs`, and several saved together as `Files updated: A.cs, B.cs`.
    private string[]? FilesAfter(string words, string line)
    {
        int at = line.IndexOf(words, StringComparison.Ordinal);
        return at >= 0
            ? Array.ConvertAll(line[(at + words.Length)..].Split(", "), name => Path.GetFullPath(name.Trim(), folder))
            : null;
    }

    // Its own whole lines from a place in it: the last can be half written, and the app's are there too.
    private string[] LinesFrom(long at)
    {
        if (Length <= at)
        {
            return [];
        }

        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        file.Position = at;
        byte[] rest = new byte[file.Length - at];
        file.ReadExactly(rest);
        string text = Encoding.UTF8.GetString(rest);
        string[] lines = text[..(text.LastIndexOf('\n') + 1)].Split('\n');
        return Array.FindAll(lines, line => line.StartsWith(Watch, StringComparison.Ordinal));
    }
}
