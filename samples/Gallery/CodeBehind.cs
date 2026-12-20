// The code behind each example: the page files are built into the app as they were compiled (Gallery.csproj embeds
// Pages/*.cs), so what a card shows is the code that runs, never a copy that can drift from it.
//
// A card is found by the line that made it: Card() takes its caller's file and line. Its code is the `using` statement
// that opens it, and after it each member of the page that statement uses, and the members those use, in the order
// the file has them. The repository's formatting is enforced by the build, so a statement or a member ends where the
// indentation says.

using System.Collections.Concurrent;
using System.Text;

internal static class CodeBehind
{
    /// <summary>Where an example is made: its page's file, the line of its card (0 for the whole page) and its
    /// title.</summary>
    internal readonly record struct Spot(string File, int Line, string Title, string Label);

    private static readonly ConcurrentDictionary<(string File, int Line), int> SpotIds = new();
    private static readonly List<Spot> Spots = [];
    private static readonly ConcurrentDictionary<string, string[]> Files = new();

    /// <summary>The number that stands for a card's place, made the first time it renders.</summary>
    internal static int SpotOf(string callerFile, int line, string title)
    {
        if (SpotIds.TryGetValue((callerFile, line), out int known))
        {
            return known;
        }

        return AddSpot(callerFile, line, title);
    }

    // Apart from SpotOf, as its lambda captures the title: C# makes the captured variables' object as the method
    // holding them starts, so in SpotOf every render of every card would allocate it.
    private static int AddSpot(string callerFile, int line, string title)
    {
        lock (Spots)
        {
            return SpotIds.GetOrAdd((callerFile, line), place =>
            {
                string label = place.Line == 0 ? "The code of the page " + title : CodeLabel + title;
                Spots.Add(new Spot(Path.GetFileName(place.File), place.Line, title, label));
                return Spots.Count - 1;
            });
        }
    }

    /// <summary>How many places have shown a code button so far.</summary>
    internal static int SpotCount
    {
        get
        {
            lock (Spots)
            {
                return Spots.Count;
            }
        }
    }

    internal static Spot SpotFor(int id)
    {
        lock (Spots)
        {
            return Spots[id];
        }
    }

    /// <summary>What the button that shows a spot's code is called.</summary>
    internal static string LabelOf(int id) => SpotFor(id).Label;

    /// <summary>How each code button's name starts: "The code of Type scale".</summary>
    internal const string CodeLabel = "The code of ";

    /// <summary>A page file's lines as they were built into the app.</summary>
    internal static string[] Lines(string file) => Files.GetOrAdd(file, static name =>
    {
        using Stream? stream = typeof(CodeBehind).Assembly.GetManifestResourceStream("Pages/" + name);
        if (stream == null)
        {
            return [];
        }

        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().Replace("\r\n", "\n").Split('\n');
    });

    /// <summary>The code of the example at <paramref name="spot"/>, or the whole file for a page.</summary>
    internal static string CodeOf(Spot spot)
    {
        string[] lines = Lines(spot.File);
        if (lines.Length == 0)
        {
            return "// " + spot.File + " isn't built into this app.";
        }

        if (spot.Line <= 0)
        {
            return string.Join('\n', lines).TrimEnd() + "\n";
        }

        return CardCode(lines, spot.Line - 1);
    }

    private readonly record struct Member(string Name, int First, int Last);

    private static string CardCode(string[] lines, int start)
    {
        int last = StatementEnd(lines, start);
        (int classFirst, int classLast) = EnclosingType(lines, start);
        List<Member> members = Members(lines, classFirst, classLast);

        // The members the card uses, and the ones those use, but not the card's own method or the page's Render.
        var used = new SortedSet<int>();
        var seen = new HashSet<string>(StringComparer.Ordinal) { "Render" };
        var pending = new Queue<(int First, int Last)>();
        pending.Enqueue((start, last));
        while (pending.Count > 0)
        {
            (int first, int end) = pending.Dequeue();
            for (int line = first; line <= end; line++)
            {
                foreach (string name in Names(lines[line]))
                {
                    if (!seen.Add(name))
                    {
                        continue;
                    }

                    for (int index = 0; index < members.Count; index++)
                    {
                        Member member = members[index];
                        bool inside = member.First <= start && start <= member.Last;
                        if (member.Name != name || inside)
                        {
                            continue;
                        }

                        if (used.Add(index))
                        {
                            pending.Enqueue((member.First, member.Last));
                        }
                    }
                }
            }
        }

        var code = new StringBuilder();
        Append(code, lines, start, last);
        foreach (int index in used)
        {
            code.Append('\n');
            Append(code, lines, members[index].First, members[index].Last);
        }

        return code.ToString();
    }

    // Appends lines first to last, the first one's indentation taken off them all.
    private static void Append(StringBuilder code, string[] lines, int first, int last)
    {
        int indent = Indent(lines[first]);
        for (int line = first; line <= last; line++)
        {
            string text = lines[line];
            int cut = Math.Min(indent, Indent(text));
            code.Append(text.AsSpan(text.Length == 0 ? 0 : cut)).Append('\n');
        }
    }

    // The last line of the statement on `start`: a braced body's closing brace at its indentation, stacked usings
    // and a header that spans lines included; or, unbraced, the line before anything back at its indentation.
    private static int StatementEnd(string[] lines, int start)
    {
        int indent = Indent(lines[start]);
        for (int line = start + 1; line < lines.Length; line++)
        {
            string text = lines[line];
            if (text.Trim().Length == 0)
            {
                continue;
            }

            int at = Indent(text);
            if (at > indent)
            {
                continue;
            }

            ReadOnlySpan<char> trimmed = text.AsSpan(at);
            if (at == indent && trimmed.StartsWith("using ("))
            {
                continue;
            }

            if (at == indent && trimmed.SequenceEqual("{"))
            {
                return ClosingBrace(lines, line, indent);
            }

            return line - 1;
        }

        return lines.Length - 1;
    }

    private static int ClosingBrace(string[] lines, int open, int indent)
    {
        for (int line = open + 1; line < lines.Length; line++)
        {
            if (Indent(lines[line]) == indent && lines[line].AsSpan(indent).StartsWith("}"))
            {
                return line;
            }
        }

        return lines.Length - 1;
    }

    // The type at the file's top level that holds `line`: from its declaration to its closing brace.
    private static (int First, int Last) EnclosingType(string[] lines, int line)
    {
        int first = 0;
        for (int at = line; at >= 0; at--)
        {
            string text = lines[at];
            if (text.Length > 0 && !char.IsWhiteSpace(text[0]) && text.Contains(" class "))
            {
                first = at;
                break;
            }
        }

        int open = first;
        while (open < lines.Length && lines[open] != "{")
        {
            open++;
        }

        return (first, ClosingBrace(lines, open, 0));
    }

    // The type's members, each from the comments and attributes above it to its last line.
    private static List<Member> Members(string[] lines, int first, int last)
    {
        var members = new List<Member>();
        int above = -1;
        for (int line = first + 1; line < last; line++)
        {
            string text = lines[line];
            if (Indent(text) != 4 || text.Length <= 4 || char.IsWhiteSpace(text[4]))
            {
                above = -1;
                continue;
            }

            ReadOnlySpan<char> trimmed = text.AsSpan(4);
            if (trimmed.StartsWith("//") || trimmed.StartsWith("["))
            {
                if (above < 0)
                {
                    above = line;
                }

                continue;
            }

            if (trimmed[0] is '{' or '}' or '#')
            {
                above = -1;
                continue;
            }

            int end = MemberEnd(lines, line);
            string name = DeclaredName(lines, line, end);
            if (name.Length > 0)
            {
                members.Add(new Member(name, above >= 0 ? above : line, end));
            }

            above = -1;
            line = end;
        }

        return members;
    }

    // A member ends at its body's closing brace, or at the first line ending in `;` when it has no body.
    private static int MemberEnd(string[] lines, int start)
    {
        for (int line = start; line < lines.Length; line++)
        {
            string text = lines[line];
            if (line > start && text == "    {")
            {
                return ClosingBrace(lines, line, 4);
            }

            if (text.EndsWith(';'))
            {
                return line;
            }
        }

        return lines.Length - 1;
    }

    // The name a declaration declares: the last word before its first `(`, `=`, `;` or `{` (generics skipped).
    private static string DeclaredName(string[] lines, int first, int last)
    {
        string text = lines[first];
        int stop = text.Length;
        foreach (char mark in "(=;{")
        {
            int at = text.IndexOf(mark, 4);
            if (at >= 0 && at < stop)
            {
                stop = at;
            }
        }

        int end = stop;
        while (end > 0 && (char.IsWhiteSpace(text[end - 1]) || text[end - 1] == '>'))
        {
            if (text[end - 1] == '>')
            {
                end = text.LastIndexOf('<', end - 1);
            }
            else
            {
                end--;
            }
        }

        int begin = end;
        while (begin > 0 && (char.IsLetterOrDigit(text[begin - 1]) || text[begin - 1] == '_'))
        {
            begin--;
        }

        return text[begin..end];
    }

    // The names a line uses that could be the page's own: a word not after a dot (`this.` aside), and for a
    // command, `SaveCommand` or `SaveCommand(id)`, the method `Save`.
    private static IEnumerable<string> Names(string line)
    {
        int comment = line.IndexOf("//", StringComparison.Ordinal);
        int length = comment >= 0 ? comment : line.Length;
        bool quoted = false;
        for (int at = 0; at < length; at++)
        {
            char letter = line[at];
            if (letter == '"')
            {
                quoted = !quoted;
            }

            if (quoted || !(char.IsLetter(letter) || letter == '_'))
            {
                continue;
            }

            int begin = at;
            while (at < length && (char.IsLetterOrDigit(line[at]) || line[at] == '_'))
            {
                at++;
            }

            bool member = begin > 0 && line[begin - 1] == '.' && !line.AsSpan(0, begin).EndsWith("this.");
            if (member)
            {
                continue;
            }

            string word = line[begin..at];
            yield return word;
            if (word.Length > "Command".Length && word.EndsWith("Command", StringComparison.Ordinal))
            {
                yield return word[..^"Command".Length];
            }
        }
    }

    private static int Indent(string text)
    {
        int at = 0;
        while (at < text.Length && text[at] == ' ')
        {
            at++;
        }

        return at;
    }
}
