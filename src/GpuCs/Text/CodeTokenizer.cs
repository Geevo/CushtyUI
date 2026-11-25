namespace GpuCs.Text;

/// <summary>What a run of source code is, for colouring it.</summary>
public enum CodeToken : byte
{
    Plain,
    Keyword,
    String,
    Number,
    Comment,

    /// <summary>A name followed by an opening parenthesis: a call or a declaration.</summary>
    Function,

    /// <summary>A name starting with a capital letter: a type, as most languages name them.</summary>
    Type,
    Punctuation,

    /// <summary>A run of operator characters: <c>=&gt;</c>, <c>*</c>, <c>===</c>, <c>&amp;&amp;</c>.</summary>
    Operator,
}

/// <summary>
/// Splits source code into runs to colour, for a code block in a chat or a document: comments, strings, numbers,
/// keywords, calls, types and punctuation, the shapes C, C#, Java, JavaScript, TypeScript, Rust, Go, Python and
/// shell share. It reads a run at a time and allocates nothing; it doesn't parse, so it is a guide, as a
/// highlighter without a grammar is. A block comment or string left open at the end of a line carries on into the
/// next only within one call.
/// </summary>
public static class CodeTokenizer
{
    private static readonly string[] Keywords =
    [
        "abstract", "and", "as", "async", "await", "break", "case", "catch", "class", "const", "continue", "def",
        "default", "defer", "delete", "do", "elif", "else", "enum", "export", "extends", "false", "final", "finally",
        "fn", "for", "from", "func", "function", "go", "if", "impl", "implements", "import", "in", "instanceof",
        "interface", "is", "let", "match", "mod", "module", "mut", "namespace", "new", "nil", "None", "not", "null",
        "or", "override", "package", "private", "protected", "pub", "public", "readonly", "return", "self",
        "static", "struct", "super", "switch", "this", "throw", "trait", "True", "False", "true", "try", "type",
        "typeof", "undefined", "use", "using", "var", "virtual", "void", "while", "with", "yield", "fi", "then",
        "done", "esac", "echo", "local",
    ];

    /// <summary>
    /// The run of <paramref name="code"/> starting at <paramref name="at"/>: its kind and how many characters it
    /// takes. A run never crosses a line break, which is a <see cref="CodeToken.Plain"/> run of its own.
    /// </summary>
    public static (CodeToken Kind, int Length) Next(ReadOnlySpan<char> code, int at, ReadOnlySpan<char> language)
    {
        ReadOnlySpan<char> rest = code[at..];
        char first = rest[0];
        bool hashComments = IsHashCommented(language);

        if (first == '\n')
        {
            return (CodeToken.Plain, 1);
        }

        if (first is ' ' or '\t')
        {
            return (CodeToken.Plain, Span(rest, static ch => ch is ' ' or '\t'));
        }

        if (rest.StartsWith("//") || (hashComments && first == '#') || (first == '-' && rest.StartsWith("--")
            && language is "sql" or "lua" or "haskell"))
        {
            return (CodeToken.Comment, LineLength(rest));
        }

        if (rest.StartsWith("/*"))
        {
            int close = rest[2..].IndexOf("*/");
            int line = LineLength(rest);
            return (CodeToken.Comment, close >= 0 && close + 4 <= line ? close + 4 : line);
        }

        if (first is '"' or '\'' or '`')
        {
            return (CodeToken.String, StringLength(rest));
        }

        if (char.IsAsciiDigit(first) || (first == '.' && rest.Length > 1 && char.IsAsciiDigit(rest[1])))
        {
            return (CodeToken.Number, Span(rest, static ch => char.IsAsciiLetterOrDigit(ch) || ch is '.' or '_'));
        }

        if (char.IsLetter(first) || first is '_' or '$' or '@')
        {
            int length = 1 + Span(rest[1..], static ch => char.IsLetterOrDigit(ch) || ch is '_' or '$');
            ReadOnlySpan<char> word = rest[..length];
            if (IsKeyword(word))
            {
                return (CodeToken.Keyword, length);
            }

            if (IsTypeScript(language) && IsPrimitiveType(word))
            {
                return (CodeToken.Type, length);
            }

            int after = length;
            while (after < rest.Length && rest[after] == ' ')
            {
                after++;
            }

            if (after < rest.Length && rest[after] == '(')
            {
                return (CodeToken.Function, length);
            }

            if (char.IsUpper(word[0]))
            {
                return (CodeToken.Type, length);
            }

            return (CodeToken.Plain, length);
        }

        if (IsOperator(first))
        {
            return (CodeToken.Operator, Span(rest, IsOperator));
        }

        return (CodeToken.Punctuation, 1);
    }

    private static bool IsOperator(char character) =>
        character is '=' or '<' or '>' or '!' or '+' or '-' or '*' or '/' or '%'
        or '&' or '|' or '^' or '~';

    private static bool IsTypeScript(ReadOnlySpan<char> language) =>
        language is "ts" or "tsx" or "typescript" or "mts" or "cts";

    // TypeScript's built-in types, which a highlighter colours as types though they're lower case.
    private static bool IsPrimitiveType(ReadOnlySpan<char> word) =>
        word is "number" or "string" or "boolean" or "bigint" or "symbol" or "object" or "any" or "unknown"
            or "never";

    private static bool IsHashCommented(ReadOnlySpan<char> language) =>
        language is "py" or "python" or "sh" or "bash" or "shell" or "zsh" or "rb" or "ruby" or "yaml" or "yml"
            or "toml" or "dockerfile" or "make" or "makefile" or "r" or "perl" or "pl" or "ps1" or "powershell";

    private static bool IsKeyword(ReadOnlySpan<char> word)
    {
        foreach (string keyword in Keywords)
        {
            if (word.SequenceEqual(keyword))
            {
                return true;
            }
        }

        return false;
    }

    private static int LineLength(ReadOnlySpan<char> rest)
    {
        int end = rest.IndexOf('\n');
        return end < 0 ? rest.Length : end;
    }

    // A quoted string up to its closing quote (a backslash escapes), or the end of the line.
    private static int StringLength(ReadOnlySpan<char> rest)
    {
        char quote = rest[0];
        for (int i = 1; i < rest.Length; i++)
        {
            char character = rest[i];
            if (character == '\\')
            {
                i++;
                continue;
            }

            if (character == quote)
            {
                return i + 1;
            }

            if (character == '\n' && quote != '`')
            {
                return i;
            }
        }

        return rest.Length;
    }

    private static int Span(ReadOnlySpan<char> rest, Func<char, bool> keep)
    {
        int length = 0;
        while (length < rest.Length && keep(rest[length]))
        {
            length++;
        }

        return Math.Max(length, 1);
    }
}
