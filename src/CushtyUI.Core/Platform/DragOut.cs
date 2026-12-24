namespace CushtyUI.Platform;

/// <summary>What a drag out of the window may do with what it carries: the target picks one.</summary>
[Flags]
public enum DragOutActions : byte
{
    /// <summary>Nothing: the drag can't be dropped anywhere.</summary>
    None = 0,
    /// <summary>The target copies the files (or the text).</summary>
    Copy = 1,
    /// <summary>The target moves the files: the app's copies are gone after it.</summary>
    Move = 2,
}

/// <summary>How a drag out of the window ended.</summary>
public enum DragOutResult : byte
{
    /// <summary>Let go where nothing took it, given up with Escape, or refused by the target.</summary>
    Cancelled,
    /// <summary>The target took a copy.</summary>
    Copied,
    /// <summary>The target moved the files.</summary>
    Moved,
}

/// <summary>
/// What a drag out of the window to another app carries: files, as a file manager's drag does, and text. Another app
/// reads the files as a list of <c>file://</c> addresses, as text too: an app that reads a drop's text before its
/// files, as SDL's does, still finds files in it. Text alone goes as text.
/// </summary>
public sealed record DragOutData(IReadOnlyList<string> Files, string? Text = null)
{
    /// <summary>What the target may do; copy, or copy or move.</summary>
    public DragOutActions Actions { get; init; } = DragOutActions.Copy;

    /// <summary>Files from their full paths.</summary>
    public static DragOutData FromFiles(params string[] paths) => new(paths);

    /// <summary>Text alone, as a word dragged from a field.</summary>
    public static DragOutData FromText(string text) => new([], text);

    /// <summary>
    /// The files as <c>text/uri-list</c> wants them: one <c>file://</c> address a line, each ended by CR LF, with
    /// everything but unreserved characters and <c>/</c> escaped as UTF-8 <c>%XX</c>.
    /// </summary>
    public string UriList()
    {
        var list = new System.Text.StringBuilder();
        Span<byte> utf8 = stackalloc byte[4];
        foreach (string file in Files)
        {
            list.Append("file://");
            string path = Path.GetFullPath(file).Replace('\\', '/');
            if (path.Length > 0 && path[0] != '/')
            {
                list.Append('/'); // C:/x as file:///C:/x
            }

            for (int i = 0; i < path.Length; i++)
            {
                int length;
                if (char.IsHighSurrogate(path[i]) && i + 1 < path.Length)
                {
                    length = System.Text.Encoding.UTF8.GetBytes(path.AsSpan(i, 2), utf8);
                    i++;
                }
                else
                {
                    char character = path[i];
                    bool kept = char.IsAsciiLetterOrDigit(character) || character is '/' or '-' or '.' or '_' or '~';
                    if (kept || (character == ':' && i == 1))
                    {
                        list.Append(character);
                        continue;
                    }

                    length = System.Text.Encoding.UTF8.GetBytes(path.AsSpan(i, 1), utf8);
                }

                foreach (byte part in utf8[..length])
                {
                    list.Append('%').Append(Hex[part >> 4]).Append(Hex[part & 15]);
                }
            }

            list.Append("\r\n");
        }

        return list.ToString();
    }

    private const string Hex = "0123456789ABCDEF";

    /// <summary>
    /// What a target that takes text gets: the text, or with files their addresses as <see cref="UriList"/> has them.
    /// </summary>
    public string PlainText() => Text ?? UriList();
}
