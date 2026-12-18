using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace GpuCs.Analyzers;

/// <summary>
/// Makes the app's <c>Strings</c> class from its <c>Strings</c> folder, a text file a language: the source language's
/// file (<c>en.txt</c>, or <c>GpuCsSourceLanguage</c>'s) declares each key, the types of its holes and its words; the
/// others translate it. A key without holes becomes a <c>string</c> property, one with holes a method returning a
/// <c>Phrase</c>; every translation and its plural rule is compiled in, and nothing is read at run time.
/// </summary>
[Generator(LanguageNames.CSharp)]
public sealed class StringsGenerator : IIncrementalGenerator
{
    private const string Category = "GpuCs";

    public static readonly DiagnosticDescriptor UnknownKey = new(
        "GPUCS017",
        "A translated key the source language doesn't have",
        "{0}: {1} has no key '{2}'{3}",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "A translation translates the source language's keys; a key the source doesn't declare is a " +
            "typo or a key renamed there.");

    public static readonly DiagnosticDescriptor BadLine = new(
        "GPUCS018",
        "A line of a Strings file that can't be used",
        "{0}",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "A key is 'Name = words', 'Name(int count, string name) = words with {count} and {name}' in " +
            "the source language, and 'Name = words' in a translation, which takes its holes from the source. A " +
            "plural key's forms follow it on indented lines, 'one {count} file', 'other {count} files'.");

    public static readonly DiagnosticDescriptor MissingKeys = new(
        "GPUCS019",
        "A translation that lacks some of the source language's keys",
        "{0} lacks {1} of {2}'s keys, shown in {3} until translated: {4}",
        Category,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "A key the source language has and a translation lacks is shown in the source language.");

    public static readonly DiagnosticDescriptor MissingForms = new(
        "GPUCS020",
        "A plural key that lacks a form its language uses",
        "{0}",
        Category,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Each language has its own plural forms (CLDR's): English one and other, Polish one, few, many " +
            "and other, Arabic all six. A number that takes a form the key lacks is shown in its 'other' form.");

    private static readonly string[] FormNames = ["zero", "one", "two", "few", "many", "other"];

    private static readonly Dictionary<string, string> HoleTypes = new(StringComparer.Ordinal)
    {
        ["string"] = "string",
        ["int"] = "int",
        ["long"] = "long",
        ["uint"] = "uint",
        ["ulong"] = "ulong",
        ["short"] = "short",
        ["ushort"] = "ushort",
        ["byte"] = "byte",
        ["sbyte"] = "sbyte",
        ["float"] = "float",
        ["double"] = "double",
        ["decimal"] = "decimal",
        ["DateTime"] = "global::System.DateTime",
        ["DateTimeOffset"] = "global::System.DateTimeOffset",
        ["DateOnly"] = "global::System.DateOnly",
        ["TimeOnly"] = "global::System.TimeOnly",
        ["TimeSpan"] = "global::System.TimeSpan",
    };

    private static readonly HashSet<string> Counts =
        new(StringComparer.Ordinal) { "int", "long", "uint", "ulong", "short", "ushort", "byte", "sbyte" };

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        IncrementalValuesProvider<StringsFile> files = context.AdditionalTextsProvider
            .Combine(context.AnalyzerConfigOptionsProvider)
            .Select(static (pair, cancel) => Read(pair.Left, pair.Right.GetOptions(pair.Left), cancel))
            .Where(static file => file != null)!;
        IncrementalValueProvider<string> sourceTag = context.AnalyzerConfigOptionsProvider
            .Select(static (options, _) => Option(options.GlobalOptions, "build_property.GpuCsSourceLanguage", "en"));
        context.RegisterSourceOutput(
            files.Collect().Combine(sourceTag),
            static (output, all) => Emit(output, all.Left, all.Right));
    }

    private static string Option(AnalyzerConfigOptions options, string name, string fallback) =>
        options.TryGetValue(name, out string? value) && !string.IsNullOrWhiteSpace(value) ? value.Trim() : fallback;

    private static StringsFile? Read(
        AdditionalText text, AnalyzerConfigOptions options, System.Threading.CancellationToken cancel)
    {
        if (!options.TryGetValue("build_metadata.AdditionalFiles.GpuCsStrings", out string? folder)
            || string.IsNullOrWhiteSpace(folder)
            || !text.Path.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        string content = text.GetText(cancel)?.ToString() ?? "";
        return new StringsFile(text.Path, Path.GetFileNameWithoutExtension(text.Path), folder.Trim(), content);
    }

    private static void Emit(SourceProductionContext output, ImmutableArray<StringsFile> files, string sourceTag)
    {
        foreach (IGrouping<string, StringsFile> folder in files.GroupBy(file => file.Folder, StringComparer.Ordinal))
        {
            EmitFolder(output, [.. folder.OrderBy(file => file.Tag, StringComparer.OrdinalIgnoreCase)], sourceTag);
        }
    }

    private static void EmitFolder(SourceProductionContext output, List<StringsFile> files, string sourceTag)
    {
        StringsFile? sourceFile = files.FirstOrDefault(
            file => string.Equals(file.Tag, sourceTag, StringComparison.OrdinalIgnoreCase));
        if (sourceFile == null)
        {
            Location first = At(files[0].Path, files[0].Content, 0, 0, 0);
            output.ReportDiagnostic(Diagnostic.Create(BadLine, first,
                $"{Name(files[0])} has no source language beside it: the keys and their holes are declared in " +
                $"{sourceTag}.txt (or set GpuCsSourceLanguage to the language that declares them)"));
            return;
        }

        List<Entry> keys = Parse(output, sourceFile, source: null);
        var languages = new List<(StringsFile File, Dictionary<string, Entry> Entries)>
        {
            (sourceFile, keys.ToDictionary(key => key.Key, StringComparer.Ordinal)),
        };
        Dictionary<string, Entry> byName = languages[0].Entries;
        foreach (StringsFile file in files)
        {
            if (file == sourceFile)
            {
                continue;
            }

            if (!IsTag(file.Tag))
            {
                output.ReportDiagnostic(Diagnostic.Create(BadLine, At(file.Path, file.Content, 0, 0, 0),
                    $"{Name(file)}: a file's name is its language's tag, as fr.txt or pt-BR.txt"));
                continue;
            }

            List<Entry> translated = Parse(output, file, byName, Name(sourceFile));
            languages.Add((file, translated.ToDictionary(key => key.Key, StringComparer.Ordinal)));
            string[] missing = [.. keys.Where(key => !translated.Any(entry => entry.Key == key.Key))
                .Select(key => key.Key)];
            if (missing.Length > 0)
            {
                string listed = string.Join(", ", missing.Take(8)) + (missing.Length > 8 ? ", …" : "");
                output.ReportDiagnostic(Diagnostic.Create(MissingKeys, At(file.Path, file.Content, 0, 0, 0),
                    Name(file), missing.Length, Name(sourceFile), sourceFile.Tag, listed));
            }
        }

        foreach ((StringsFile file, Dictionary<string, Entry> entries) in languages)
        {
            CheckForms(output, file, entries.Values, PluralRules.For(file.Tag));
        }

        string className = SyntaxFacts.IsValidIdentifier(sourceFile.Folder) ? sourceFile.Folder : "Strings";
        output.AddSource($"{className}.g.cs", Write(className, keys, languages));
    }

    private static void CheckForms(
        SourceProductionContext output, StringsFile file, IEnumerable<Entry> entries, PluralRule? rule)
    {
        bool anyPlural = false;
        foreach (Entry entry in entries)
        {
            if (entry.Forms == null)
            {
                continue;
            }

            anyPlural = true;
            if (entry.Forms[5] == null)
            {
                output.ReportDiagnostic(Diagnostic.Create(BadLine, entry.Location,
                    $"{Name(file)}: plural key '{entry.Key}' has no 'other' form, which every language needs"));
                continue;
            }

            if (rule == null)
            {
                continue;
            }

            string[] lacking = [.. rule.Needs.Where(form => entry.Forms[Array.IndexOf(FormNames, form)] == null)];
            if (lacking.Length > 0)
            {
                output.ReportDiagnostic(Diagnostic.Create(MissingForms, entry.Location,
                    $"{Name(file)}: plural key '{entry.Key}' lacks the form{(lacking.Length > 1 ? "s" : "")} " +
                    $"{string.Join(", ", lacking)} that {file.Tag} uses ({string.Join(" ", rule.Needs)}); a " +
                    "number that takes it is shown in 'other'"));
            }
        }

        if (anyPlural && rule == null)
        {
            output.ReportDiagnostic(Diagnostic.Create(MissingForms, At(file.Path, file.Content, 0, 0, 0),
                $"{Name(file)}: gpu-cs has no plural rule for '{file.Tag}' yet, so its plural keys take 'one' for 1 " +
                "and 'other' for every other number"));
        }
    }

    // One file's keys. The source language's (source null) declare their holes; a translation's take them from it.
    private static List<Entry> Parse(
        SourceProductionContext output, StringsFile file, Dictionary<string, Entry>? source, string sourceName = "")
    {
        var entries = new List<Entry>();
        string[] lines = file.Content.Replace("\r\n", "\n").Split('\n');
        int offset = 0;
        Entry? plural = null;
        bool skipForms = false; // the key above them couldn't be used: its forms say nothing more
        for (int number = 0; number < lines.Length; number++)
        {
            string line = lines[number];
            int lineStart = offset;
            offset += line.Length + 1;
            string trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed[0] == '#')
            {
                continue;
            }

            Location here = At(file.Path, file.Content, lineStart, number, line.Length);
            void Bad(string message) =>
                output.ReportDiagnostic(Diagnostic.Create(BadLine, here, $"{Name(file)}: {message}"));

            if (char.IsWhiteSpace(line[0]))
            {
                if (skipForms)
                {
                    continue;
                }

                if (plural == null)
                {
                    Bad("an indented line is a plural form, and follows a key whose words are left for its forms, " +
                        "'Files(int count) =' then 'one {count} file'");
                    continue;
                }

                int space = IndexOfSpace(trimmed);
                string form = space < 0 ? trimmed : trimmed.Substring(0, space);
                int which = Array.IndexOf(FormNames, form);
                if (which < 0)
                {
                    Bad($"'{form}' isn't a plural form: they are zero, one, two, few, many and other");
                    continue;
                }

                if (plural.Forms![which] != null)
                {
                    Bad($"'{plural.Key}' has its '{form}' form twice");
                    continue;
                }

                string words = space < 0 ? "" : trimmed.Substring(space + 1).Trim();
                plural.Forms[which] = Template(words, plural.Holes, Bad);
                continue;
            }

            plural = null;
            skipForms = true;
            int equals = line.IndexOf('=');
            if (equals < 0)
            {
                Bad("a key is 'Name = words'");
                continue;
            }

            string head = line.Substring(0, equals).Trim();
            string value = line.Substring(equals + 1).Trim();
            int open = head.IndexOf('(');
            string key = (open < 0 ? head : head.Substring(0, open)).Trim();
            if (!SyntaxFacts.IsValidIdentifier(key) || !char.IsLetter(key[0]))
            {
                Bad($"'{key}' can't be a key: a key is a name in C#, as Save or NewMessages");
                continue;
            }

            if (key == "Languages")
            {
                Bad("'Languages' is the list of languages the app ships; name the key otherwise");
                continue;
            }

            if (entries.Any(entry => entry.Key == key))
            {
                Bad($"'{key}' is a key already");
                continue;
            }

            List<Hole> holes;
            Entry? declared = null;
            if (source == null)
            {
                holes = open < 0 ? [] : Holes(head.Substring(open), Bad) ?? [];
                if (open >= 0 && holes.Count == 0)
                {
                    continue;
                }
            }
            else
            {
                if (open >= 0)
                {
                    Bad($"a translation takes '{key}''s holes from {sourceName}: write '{key} = ...'");
                    continue;
                }

                if (!source.TryGetValue(key, out declared))
                {
                    string near = Nearest(key, source.Keys);
                    output.ReportDiagnostic(Diagnostic.Create(UnknownKey, here, Name(file), sourceName, key,
                        near.Length > 0 ? $"; did you mean '{near}'?" : ""));
                    continue;
                }

                holes = declared.Holes;
            }

            var entry = new Entry(key, holes, here);
            // 'plural count' or nothing after the '=': the forms follow, on indented lines.
            bool pluralHead = value.StartsWith("plural ", StringComparison.Ordinal)
                && SyntaxFacts.IsValidIdentifier(value.Substring(7).Trim())
                && number + 1 < lines.Length && lines[number + 1].Length > 0 && char.IsWhiteSpace(lines[number + 1][0]);
            if (value.Length == 0 || pluralHead)
            {
                string? named = pluralHead ? value.Substring(7).Trim() : null;
                int counted = named != null
                    ? holes.FindIndex(hole => hole.Name == named)
                    : declared?.PluralHole ?? holes.FindIndex(hole => Counts.Contains(hole.Type));
                if (declared != null && declared.Forms == null)
                {
                    Bad($"'{key}' has one form in the source; give it plural forms there first");
                    continue;
                }

                if (counted < 0 || !Counts.Contains(holes[counted].Type))
                {
                    Bad(named != null
                        ? $"'{named}' isn't one of '{key}''s whole-number holes, which pick its plural form"
                        : $"'{key}' has plural forms but no whole-number hole to pick one: declare it in the " +
                            "source, 'Files(int count) ='");
                    continue;
                }

                entry.PluralHole = counted;
                entry.Forms = new string?[6];
                plural = entry;
            }
            else
            {
                string? template = Template(value, holes, Bad);
                if (template == null)
                {
                    continue;
                }

                if (declared?.Forms != null)
                {
                    // A language with one form for every number writes it once.
                    entry.PluralHole = declared.PluralHole;
                    entry.Forms = new string?[6];
                    entry.Forms[5] = template;
                }
                else
                {
                    entry.Words = template;
                }
            }

            skipForms = false;
            entries.Add(entry);
        }

        return entries;
    }

    // "(int count, string name)": each hole's type and name.
    private static List<Hole>? Holes(string list, Action<string> bad)
    {
        int close = list.LastIndexOf(')');
        if (close < 0)
        {
            bad("a key's holes are in brackets, 'RemoveNote(string name)'");
            return null;
        }

        var holes = new List<Hole>();
        foreach (string part in list.Substring(1, close - 1).Split(','))
        {
            string[] words = part.Trim().Split([' '], StringSplitOptions.RemoveEmptyEntries);
            if (words.Length != 2 || !SyntaxFacts.IsValidIdentifier(words[1]))
            {
                bad($"'{part.Trim()}' isn't a hole: a hole is a type and a name, 'int count'");
                return null;
            }

            if (!HoleTypes.ContainsKey(words[0]))
            {
                bad($"a hole can't be a {words[0]}: it is a string, a number (int, long, double, decimal and the " +
                    "rest) or a DateTime, DateTimeOffset, DateOnly, TimeOnly or TimeSpan");
                return null;
            }

            if (holes.Any(hole => hole.Name == words[1]))
            {
                bad($"two holes are named '{words[1]}'");
                return null;
            }

            holes.Add(new Hole(words[0], words[1]));
        }

        if (holes.Count > 4)
        {
            bad($"a key takes up to 4 holes, not {holes.Count}: split the sentence, or join values in the page");
            return null;
        }

        return holes;
    }

    // The words with each hole as its place in the key's list, "{0}" or "{0:N0}", braces of its own doubled.
    private static string? Template(string words, List<Hole> holes, Action<string> bad)
    {
        var built = new StringBuilder(words.Length);
        for (int at = 0; at < words.Length; at++)
        {
            char letter = words[at];
            if ((letter == '{' || letter == '}') && at + 1 < words.Length && words[at + 1] == letter)
            {
                built.Append(letter).Append(letter);
                at++;
                continue;
            }

            if (letter == '}')
            {
                bad("a '}' with no '{' before it: write '}}' for the brace itself");
                return null;
            }

            if (letter != '{')
            {
                built.Append(letter);
                continue;
            }

            int close = words.IndexOf('}', at);
            if (close < 0)
            {
                bad("a '{' with no '}' after it: write '{{' for the brace itself");
                return null;
            }

            string hole = words.Substring(at + 1, close - at - 1);
            int colon = hole.IndexOf(':');
            string name = (colon < 0 ? hole : hole.Substring(0, colon)).Trim();
            int index = holes.FindIndex(known => known.Name == name);
            if (index < 0)
            {
                string near = Nearest(name, holes.Select(known => known.Name));
                bad(holes.Count == 0
                    ? $"'{{{name}}}' is a hole, and the key takes none"
                    : $"the key takes no hole '{name}'" + (near.Length > 0 ? $"; did you mean '{near}'?" : "") +
                        $" Its holes are {string.Join(", ", holes.Select(known => known.Name))}");
                return null;
            }

            built.Append('{').Append(index);
            if (colon >= 0)
            {
                built.Append(':').Append(hole.Substring(colon + 1));
            }

            built.Append('}');
            at = close;
        }

        return built.ToString();
    }

    // In the global namespace, which every page sees, whatever namespace (or none) it is in.
    private static string Write(
        string className,
        List<Entry> keys,
        List<(StringsFile File, Dictionary<string, Entry> Entries)> languages)
    {
        var code = new StringBuilder();
        code.AppendLine("// <auto-generated/> by gpu-cs from the app's " + className + " folder: its words in each "
            + "language it ships.");
        code.AppendLine("#nullable enable");
        code.AppendLine();
        code.AppendLine($"/// <summary>The app's words from {className}/{languages[0].File.Tag}.txt, in the "
            + "language it shows (<c>Language</c>).</summary>");
        code.AppendLine($"internal static partial class {className}");
        code.AppendLine("{");
        code.AppendLine("    private static readonly global::GpuCs.UI.StringBook _book = new(");
        string tags = string.Join(", ", languages.Select(language =>
            $"new({Literal(language.File.Tag)}, {Literal(PluralRules.NameOf(language.File.Tag))})"));
        code.AppendLine($"        [{tags}],");
        List<Entry> phrases = [.. keys.Where(key => key.Holes.Count > 0 || key.Forms != null)];
        List<Entry> plain = [.. keys.Where(key => key.Holes.Count == 0 && key.Forms == null)];
        IEnumerable<int> pluralHoles = phrases.Select(key => key.Forms == null ? -1 : key.PluralHole);
        code.AppendLine($"        [{string.Join(", ", pluralHoles)}],");
        code.AppendLine("        _load);");
        code.AppendLine();
        // Made as the app starts, so the language and what ships are known before a page first uses a key.
        code.AppendLine("    [global::System.Runtime.CompilerServices.ModuleInitializer]");
        code.AppendLine("    internal static void _register() => global::System.GC.KeepAlive(_book);");
        code.AppendLine();
        code.AppendLine("    /// <summary>The languages the app ships, the source first, each named in itself."
            + "</summary>");
        code.AppendLine("    public static global::System.ReadOnlySpan<global::GpuCs.UI.LanguageInfo> Languages => "
            + "_book.Languages;");
        for (int i = 0; i < plain.Count; i++)
        {
            Entry key = plain[i];
            code.AppendLine();
            code.AppendLine($"    /// <summary>{Xml(key.Words!)}</summary>");
            code.AppendLine($"    public static string {key.Key} => _book.Words is {{ }} words ? words[{i}] : "
                + $"{Literal(key.Words!)};");
        }

        for (int i = 0; i < phrases.Count; i++)
        {
            Entry key = phrases[i];
            string parameters = string.Join(", ", key.Holes.Select(hole => $"{HoleTypes[hole.Type]} {Name(hole)}"));
            string values = string.Join(", ", key.Holes.Select(Name));
            code.AppendLine();
            code.AppendLine($"    /// <summary>{Xml(key.Words ?? key.Forms?[5] ?? "")}</summary>");
            code.AppendLine($"    public static global::GpuCs.UI.Phrase {key.Key}({parameters}) => "
                + $"new(_book, {i}, {values});");
        }

        code.AppendLine();
        code.AppendLine("    private static global::GpuCs.UI.StringPack _load(int language) => language switch");
        code.AppendLine("    {");
        for (int language = 1; language < languages.Count; language++)
        {
            code.Append($"        {language} => ");
            Pack(code, plain, phrases, languages[language].Entries, languages[language].File.Tag);
            code.AppendLine(",");
        }

        code.Append("        _ => ");
        Pack(code, plain: null, phrases, languages[0].Entries, languages[0].File.Tag);
        code.AppendLine(",");
        code.AppendLine("    };");
        IEnumerable<string> rules = languages
            .Select(language => PluralRules.For(language.File.Tag)?.Method ?? PluralRules.Fallback)
            .Distinct(StringComparer.Ordinal);
        foreach (string rule in rules)
        {
            code.AppendLine();
            code.AppendLine($"    private static global::GpuCs.UI.PluralForm {rule}(long n) =>");
            code.AppendLine($"        {PluralRules.Body(rule)};");
        }

        code.AppendLine("}");
        return code.ToString();
    }

    private static void Pack(
        StringBuilder code, List<Entry>? plain, List<Entry> phrases, Dictionary<string, Entry> entries, string tag)
    {
        code.Append("new(");
        if (plain == null)
        {
            code.Append("null");
        }
        else
        {
            code.Append('[');
            code.Append(string.Join(", ", plain.Select(key =>
                Literal(entries.TryGetValue(key.Key, out Entry? found) && found.Words != null
                    ? found.Words
                    : key.Words!))));
            code.Append(']');
        }

        code.Append(", [");
        var slots = new List<string>();
        foreach (Entry key in phrases)
        {
            Entry chosen = entries.TryGetValue(key.Key, out Entry? found) ? found : key;
            if (key.Forms == null)
            {
                slots.Add(Literal(chosen.Words ?? key.Words ?? ""));
                continue;
            }

            string?[] forms = chosen.Forms ?? key.Forms;
            slots.AddRange(forms.Select(form => form == null ? "null" : Literal(form)));
        }

        code.Append(string.Join(", ", slots));
        code.Append("], ");
        code.Append(PluralRules.For(tag)?.Method ?? PluralRules.Fallback);
        code.Append(')');
    }

    private static string Name(Hole hole) =>
        SyntaxFacts.GetKeywordKind(hole.Name) != SyntaxKind.None ? "@" + hole.Name : hole.Name;

    private static string Name(StringsFile file) => $"{file.Folder}/{Path.GetFileName(file.Path)}";

    private static string Literal(string text) =>
        SymbolDisplay.FormatLiteral(text, quote: true);

    private static string Xml(string text) =>
        text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

    private static bool IsTag(string tag) =>
        tag.Length > 0 && char.IsLetter(tag[0]) && tag.All(letter => char.IsLetterOrDigit(letter) || letter == '-');

    private static int IndexOfSpace(string text)
    {
        for (int i = 0; i < text.Length; i++)
        {
            if (char.IsWhiteSpace(text[i]))
            {
                return i;
            }
        }

        return -1;
    }

    // The closest of the names to a mistyped one, within a couple of letters; empty if none is.
    private static string Nearest(string wrong, IEnumerable<string> names)
    {
        string best = "";
        int bestDistance = Math.Max(2, wrong.Length / 4) + 1;
        foreach (string name in names)
        {
            int distance = Distance(wrong.ToLowerInvariant(), name.ToLowerInvariant());
            if (distance < bestDistance)
            {
                best = name;
                bestDistance = distance;
            }
        }

        return best;
    }

    private static int Distance(string from, string to)
    {
        int[] previous = new int[to.Length + 1];
        int[] current = new int[to.Length + 1];
        for (int j = 0; j <= to.Length; j++)
        {
            previous[j] = j;
        }

        for (int i = 1; i <= from.Length; i++)
        {
            current[0] = i;
            for (int j = 1; j <= to.Length; j++)
            {
                int change = from[i - 1] == to[j - 1] ? 0 : 1;
                current[j] = Math.Min(Math.Min(current[j - 1] + 1, previous[j] + 1), previous[j - 1] + change);
            }

            (previous, current) = (current, previous);
        }

        return previous[to.Length];
    }

    private static Location At(string path, string content, int start, int line, int length)
    {
        int end = Math.Min(content.Length, start + length);
        var span = new TextSpan(Math.Min(start, content.Length), Math.Max(0, end - start));
        var lines = new LinePositionSpan(new LinePosition(line, 0), new LinePosition(line, length));
        return Location.Create(path, span, lines);
    }

    private sealed class StringsFile(string path, string tag, string folder, string content)
        : IEquatable<StringsFile>
    {
        public string Path { get; } = path;

        public string Tag { get; } = tag;

        public string Folder { get; } = folder;

        public string Content { get; } = content;

        public bool Equals(StringsFile? other) =>
            other != null && Path == other.Path && Folder == other.Folder && Content == other.Content;

        public override bool Equals(object? obj) => Equals(obj as StringsFile);

        public override int GetHashCode() => Path.GetHashCode() ^ Content.GetHashCode();
    }

    private sealed class Hole(string type, string name)
    {
        public string Type { get; } = type;

        public string Name { get; } = name;
    }

    private sealed class Entry(string key, List<Hole> holes, Location location)
    {
        public string Key { get; } = key;

        public List<Hole> Holes { get; } = holes;

        public Location Location { get; } = location;

        public string? Words { get; set; }

        public string?[]? Forms { get; set; }

        public int PluralHole { get; set; } = -1;
    }
}
