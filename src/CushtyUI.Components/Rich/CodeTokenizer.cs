namespace CushtyUI.Text;

/// <summary>What a run of source code is, for colouring it.</summary>
public enum CodeToken : byte
{
    /// <summary>Anything not told apart: a variable's name.</summary>
    Plain,
    /// <summary>A word of the language: <c>if</c>, <c>return</c>.</summary>
    Keyword,
    /// <summary>Text in quotes, the quotes included.</summary>
    String,
    /// <summary>A number.</summary>
    Number,
    /// <summary>A comment.</summary>
    Comment,

    /// <summary>A name followed by an opening parenthesis: a call or a declaration.</summary>
    Function,

    /// <summary>A name starting with a capital letter: a type, as most languages name them.</summary>
    Type,
    /// <summary>Brackets, commas, semicolons and the like.</summary>
    Punctuation,

    /// <summary>A run of operator characters: <c>=&gt;</c>, <c>*</c>, <c>===</c>, <c>&amp;&amp;</c>.</summary>
    Operator,

    /// <summary>A key in data (JSON, YAML, TOML): the name before its <c>:</c> or <c>=</c>, quoted or not.</summary>
    Property,

    /// <summary>A literal in data (JSON, YAML, TOML): <c>true</c>, <c>false</c> and <c>null</c>.</summary>
    Constant,
}

/// <summary>
/// Splits source code into runs to colour, for a code block in a chat or a document: comments, strings, numbers,
/// keywords, calls, types and punctuation, the shapes C, C#, Java, JavaScript, TypeScript, Rust, Go, Python and shell
/// share, and in JSON, YAML and TOML their keys and literals. It reads a run at a time and allocates nothing; it
/// doesn't parse, so it is a guide, as a highlighter without a grammar is. A block comment or string left open at the
/// end of a line carries on into the next only within one call.
/// </summary>
public static class CodeTokenizer
{
    /// <summary>
    /// The run of <paramref name="code"/> starting at <paramref name="at"/>: its kind and how many characters it
    /// takes. A run never crosses a line break, which is a <see cref="CodeToken.Plain"/> run of its own.
    /// </summary>
    public static (CodeToken Kind, int Length) Next(ReadOnlySpan<char> code, int at, ReadOnlySpan<char> language) =>
        Next(code, at, TraitsOf(language));

    /// <summary>What sets a language's runs apart, worked out once for a file, not at each run.</summary>
    [Flags]
    internal enum Traits : byte
    {
        None,
        HashComments = 1,
        DashComments = 2,
        Data = 4,
        Toml = 8,
        Yaml = 16,
        TypeScript = 32,
    }

    internal static Traits TraitsOf(ReadOnlySpan<char> language)
    {
        Traits traits = IsHashCommented(language) ? Traits.HashComments : Traits.None;
        traits |= language is "sql" or "lua" or "haskell" ? Traits.DashComments : Traits.None;
        traits |= language is "toml" ? Traits.Toml : Traits.None;
        traits |= language is "yaml" or "yml" ? Traits.Yaml : Traits.None;
        traits |= IsData(language) ? Traits.Data : Traits.None;
        traits |= IsTypeScript(language) ? Traits.TypeScript : Traits.None;
        return traits;
    }

    /// <inheritdoc cref="Next(ReadOnlySpan{char}, int, ReadOnlySpan{char})"/>
    internal static (CodeToken Kind, int Length) Next(ReadOnlySpan<char> code, int at, Traits language)
    {
        ReadOnlySpan<char> rest = code[at..];
        char first = rest[0];
        bool hashComments = (language & Traits.HashComments) != 0;

        if (first == '\n')
        {
            return (CodeToken.Plain, 1);
        }

        if (first is ' ' or '\t')
        {
            int blank = rest.IndexOfAnyExcept(' ', '\t');
            return (CodeToken.Plain, blank < 0 ? rest.Length : blank);
        }

        if (rest.StartsWith("//") || (hashComments && first == '#') || (first == '-' && rest.StartsWith("--")
            && (language & Traits.DashComments) != 0))
        {
            return (CodeToken.Comment, LineLength(rest));
        }

        if (rest.StartsWith("/*"))
        {
            int close = rest[2..].IndexOf("*/");
            int line = LineLength(rest);
            return (CodeToken.Comment, close >= 0 && close + 4 <= line ? close + 4 : line);
        }

        bool data = (language & Traits.Data) != 0;
        if (first is '"' or '\'' or '`')
        {
            int length = StringLength(rest);
            return (data && IsKey(rest, length, language) ? CodeToken.Property : CodeToken.String, length);
        }

        if (char.IsAsciiDigit(first) || (first == '.' && rest.Length > 1 && char.IsAsciiDigit(rest[1])))
        {
            return (CodeToken.Number, Span(rest, static ch => char.IsAsciiLetterOrDigit(ch) || ch is '.' or '_'));
        }

        if (char.IsLetter(first) || first is '_' or '$' or '@')
        {
            int length = 1 + Span(rest[1..], static ch => char.IsLetterOrDigit(ch) || ch is '_' or '$');
            ReadOnlySpan<char> word = rest[..length];
            if (data)
            {
                return DataWord(rest, word, language);
            }

            if (IsKeyword(word))
            {
                return (CodeToken.Keyword, length);
            }

            if ((language & Traits.TypeScript) != 0 && IsPrimitiveType(word))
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

    // A word in data: a literal, a bare key (YAML's, TOML's, JSON5's) or a plain value (YAML's unquoted strings).
    private static (CodeToken Kind, int Length) DataWord(
        ReadOnlySpan<char> rest,
        ReadOnlySpan<char> word,
        Traits language)
    {
        if (word is "true" or "false" or "null")
        {
            return (CodeToken.Constant, word.Length);
        }

        if (IsKey(rest, word.Length, language))
        {
            return (CodeToken.Property, word.Length);
        }

        return (CodeToken.Plain, word.Length);
    }

    // Whether the run of `length` at the start of `rest` is a key: followed, past spaces, by TOML's `=` or another
    // language's `:`, which in YAML ends the line or has a space after it, as `http://` doesn't.
    private static bool IsKey(ReadOnlySpan<char> rest, int length, Traits language)
    {
        int after = length;
        while (after < rest.Length && rest[after] is ' ' or '\t')
        {
            after++;
        }

        if (after >= rest.Length)
        {
            return false;
        }

        if ((language & Traits.Toml) != 0)
        {
            return rest[after] == '=';
        }

        if (rest[after] != ':')
        {
            return false;
        }

        bool yaml = (language & Traits.Yaml) != 0;
        return !yaml || after + 1 >= rest.Length || rest[after + 1] is ' ' or '\t' or '\n' or '\r';
    }

    internal static bool IsData(ReadOnlySpan<char> language) =>
        language is "json" or "jsonc" or "json5" or "yaml" or "yml" or "toml";

    private static bool IsOperator(char character) =>
        character is '=' or '<' or '>' or '!' or '+' or '-' or '*' or '/' or '%'
        or '&' or '|' or '^' or '~';

    internal static bool IsTypeScript(ReadOnlySpan<char> language) =>
        language is "ts" or "tsx" or "typescript" or "mts" or "cts";

    // TypeScript's built-in types, which a highlighter colours as types though they're lower case.
    private static bool IsPrimitiveType(ReadOnlySpan<char> word) =>
        word is "number" or "string" or "boolean" or "bigint" or "symbol" or "object" or "any" or "unknown"
            or "never";

    internal static bool IsHashCommented(ReadOnlySpan<char> language) =>
        language is "py" or "python" or "sh" or "bash" or "shell" or "zsh" or "rb" or "ruby" or "yaml" or "yml"
            or "toml" or "dockerfile" or "make" or "makefile" or "r" or "perl" or "pl" or "ps1" or "powershell";

    // The words of all those languages together. A pattern and not a list gone through, as it goes by the word's length
    // and letters: every word of a file is asked about as it opens, and most are none of these.
    private static bool IsKeyword(ReadOnlySpan<char> word) =>
        word is "abstract" or "and" or "as" or "async" or "await" or "break" or "case" or "catch" or "class"
            or "const" or "continue" or "def" or "default" or "defer" or "delete" or "do" or "elif" or "else"
            or "enum" or "export" or "extends" or "false" or "final" or "finally" or "fn" or "for" or "from" or "func"
            or "function" or "go" or "if" or "impl" or "implements" or "import" or "in" or "instanceof" or "interface"
            or "is" or "let" or "match" or "mod" or "module" or "mut" or "namespace" or "new" or "nil" or "None"
            or "not" or "null" or "or" or "override" or "package" or "private" or "protected" or "pub" or "public"
            or "readonly" or "return" or "self" or "static" or "struct" or "super" or "switch" or "this" or "throw"
            or "trait" or "True" or "False" or "true" or "try" or "type" or "typeof" or "undefined" or "use"
            or "using" or "var" or "virtual" or "void" or "while" or "with" or "yield" or "fi" or "then" or "done"
            or "esac" or "echo" or "local";

    private static int LineLength(ReadOnlySpan<char> rest)
    {
        int end = rest.IndexOf('\n');
        return end < 0 ? rest.Length : end;
    }

    // A quoted string up to its closing quote (a backslash escapes), or the end of the line.
    private static int StringLength(ReadOnlySpan<char> rest)
    {
        char quote = rest[0];
        char lineEnd = quote == '`' ? quote : '\n'; // a template goes on past its line
        int at = 1;
        while (at < rest.Length)
        {
            int next = rest[at..].IndexOfAny('\\', quote, lineEnd);
            if (next < 0)
            {
                break;
            }

            at += next;
            if (rest[at] == quote)
            {
                return at + 1;
            }

            if (rest[at] == '\n')
            {
                return at;
            }

            at += 2; // a backslash, and what it escapes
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

        return length;
    }
}
