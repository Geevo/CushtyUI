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

namespace CushtyUI.Analyzers;

/// <summary>
/// Makes the app's <c>Strings</c> class from its <c>Strings</c> folder, a text file a language: the source language's
/// file (<c>en.txt</c>, or <c>CushtySourceLanguage</c>'s) declares each key, the types of its holes and its words; the
/// others translate it. A key without holes becomes a <c>string</c> property, one with holes a method returning a
/// <c>Phrase</c>; every translation and its plural rule is compiled in, and nothing is read at run time.
/// </summary>
[Generator(LanguageNames.CSharp)]
public sealed class StringsGenerator : IIncrementalGenerator
{
    private const string Category = "CushtyUI";

    public static readonly DiagnosticDescriptor UnknownKey = new(
        "CUSHTY017",
        "A translated key the source language doesn't have",
        "{0}: {1} has no key '{2}'{3}",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "A translation translates the source language's keys; a key the source doesn't declare is a " +
            "typo or a key renamed there.");

    public static readonly DiagnosticDescriptor BadLine = new(
        "CUSHTY018",
        "A line of a Strings file that can't be used",
        "{0}",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "A key is 'Name = words', 'Name(int count, string name) = words with {count} and {name}' in " +
            "the source language, and 'Name = words' in a translation, which takes its holes from the source. A " +
            "plural key's forms follow it on indented lines, 'one {count} file', 'other {count} files'.");

    public static readonly DiagnosticDescriptor MissingKeys = new(
        "CUSHTY019",
        "A translation that lacks some of the source language's keys",
        "{0} lacks {1} of {2}'s keys, shown in {3} until translated: {4}",
        Category,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "A key the source language has and a translation lacks is shown in the source language.");

    public static readonly DiagnosticDescriptor MissingForms = new(
        "CUSHTY020",
        "A plural key that lacks a form its language uses",
        "{0}",
        Category,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Each language has its own plural forms (CLDR's): English one and other, Polish one, few, many " +
            "and other, Arabic all six. A number that takes a form the key lacks is shown in its 'other' form.");

    public static readonly DiagnosticDescriptor BadFormat = new(
        "CUSHTY021",
        "A hole's format that doesn't suit its type",
        "{0}",
        Category,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "A hole's format follows its type's: N0 or 0.0 for a number, d MMM or D for a date, c or " +
            "hh\\:mm for a TimeSpan; a string or an enum takes none.");

    private static readonly string[] FormNames = ["zero", "one", "two", "few", "many", "other"];

    private static readonly Dictionary<string, string> HoleTypes = new(StringComparer.Ordinal)
    {
        ["string"] = "global::System.ReadOnlySpan<char>", // a string or a span of one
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

    // Names every class has from object, which a key for a button's = or a kind of clone may take.
    private static readonly HashSet<string> ObjectsOwn =
        new(StringComparer.Ordinal)
        {
            "Equals", "GetHashCode", "GetType", "MemberwiseClone", "ReferenceEquals", "ToString",
        };

    private static readonly HashSet<string> Counts =
        new(StringComparer.Ordinal)
        {
            "int", "long", "uint", "ulong", "short", "ushort", "byte", "sbyte", "float", "double", "decimal",
        };

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        IncrementalValuesProvider<StringsFile> files = context.AdditionalTextsProvider
            .Combine(context.AnalyzerConfigOptionsProvider)
            .Select(static (pair, cancel) => Read(pair.Left, pair.Right.GetOptions(pair.Left), cancel))
            .Where(static file => file != null)!;
        IncrementalValueProvider<Settings> settings = context.AnalyzerConfigOptionsProvider
            .Select(static (options, _) => new Settings(
                Option(options.GlobalOptions, "build_property.CushtySourceLanguage", "en"),
                Flag(options.GlobalOptions, "build_property.CushtyStringsFramework"),
                Flag(options.GlobalOptions, "build_property.CushtyPseudoLanguages")));
        context.RegisterSourceOutput(
            files.Collect().Combine(settings).Combine(context.CompilationProvider),
            static (output, all) => Emit(output, all.Left.Left, all.Left.Right, all.Right));
    }

    private static bool Flag(AnalyzerConfigOptions options, string name) =>
        options.TryGetValue(name, out string? value)
        && string.Equals(value?.Trim(), "true", StringComparison.OrdinalIgnoreCase);

    private static string Option(AnalyzerConfigOptions options, string name, string fallback) =>
        options.TryGetValue(name, out string? value) && !string.IsNullOrWhiteSpace(value) ? value.Trim() : fallback;

    private static StringsFile? Read(
        AdditionalText text, AnalyzerConfigOptions options, System.Threading.CancellationToken cancel)
    {
        if (!options.TryGetValue("build_metadata.AdditionalFiles.CushtyStrings", out string? folder)
            || string.IsNullOrWhiteSpace(folder)
            || !text.Path.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        string content = text.GetText(cancel)?.ToString() ?? "";
        return new StringsFile(text.Path, Path.GetFileNameWithoutExtension(text.Path), folder.Trim(), content);
    }

    private static void Emit(
        SourceProductionContext output, ImmutableArray<StringsFile> files, Settings settings, Compilation compilation)
    {
        var types = new TypeFinder(compilation);
        foreach (IGrouping<string, StringsFile> folder in files.GroupBy(file => file.Folder, StringComparer.Ordinal))
        {
            List<StringsFile> sorted = [.. folder.OrderBy(file => file.Tag, StringComparer.OrdinalIgnoreCase)];
            EmitFolder(output, sorted, settings, types);
        }
    }

    private static void EmitFolder(
        SourceProductionContext output, List<StringsFile> files, Settings settings, TypeFinder types)
    {
        string sourceTag = settings.SourceTag;
        StringsFile? sourceFile = files.FirstOrDefault(
            file => string.Equals(file.Tag, sourceTag, StringComparison.OrdinalIgnoreCase));
        if (sourceFile == null)
        {
            Location first = At(files[0].Path, files[0].Content, 0, 0, 0);
            output.ReportDiagnostic(Diagnostic.Create(BadLine, first,
                $"{Name(files[0])} has no source language beside it: the keys and their holes are declared in " +
                $"{sourceTag}.txt (or set CushtySourceLanguage to the language that declares them)"));
            return;
        }

        Framework? framework = settings.Framework || !types.HasFrameworkWords ? null : Framework.Embedded;
        var context = new ParseContext(output.ReportDiagnostic, types, framework);
        List<Entry> keys = Parse(context, sourceFile, source: null);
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

            List<Entry> translated = Parse(context, file, byName, Name(sourceFile));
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

        if (settings.Pseudo && !settings.Framework)
        {
            Dictionary<string, Entry> source = languages[0].Entries;
            languages.Add((sourceFile.As(Pseudo.Long), PseudoEntries(source, rightToLeft: false)));
            languages.Add((sourceFile.As(Pseudo.RightToLeft), PseudoEntries(source, rightToLeft: true)));
        }

        // CushtyUI's own words carry only their source language: the others, checked here, are built into the
        // generator and written into an app that ships them, so an English app carries no French.
        if (settings.Framework)
        {
            output.AddSource("CushtyWords.g.cs", Write("CushtyWords", keys, [languages[0]], framework: true));
            return;
        }

        string className = SyntaxFacts.IsValidIdentifier(sourceFile.Folder) ? sourceFile.Folder : "Strings";
        string code = Write(className, keys, languages, framework: false);
        if (framework != null)
        {
            code += FrameworkPacks(className, framework, context.Overrides,
                languages.Select(language => language.File.Tag));
        }

        output.AddSource($"{className}.g.cs", code);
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

            if (entry.Forms[entry.Forms.Length - 1] == null)
            {
                output.ReportDiagnostic(Diagnostic.Create(BadLine, entry.Location, entry.Selects
                    ? $"{Name(file)}: select key '{entry.Key}' has no 'other' line, for a member it doesn't name"
                    : $"{Name(file)}: plural key '{entry.Key}' has no 'other' form, which every language needs"));
                continue;
            }

            if (entry.Selects)
            {
                continue;
            }

            anyPlural = true;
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
                $"{Name(file)}: CushtyUI has no plural rule for '{file.Tag}' yet, so its plural keys take 'one' for " +
                "1 and 'other' for every other number"));
        }
    }

    // One file's keys. The source language's (source null) declare their holes; a translation's take them from it.
    private static List<Entry> Parse(
        ParseContext context, StringsFile file, Dictionary<string, Entry>? source, string sourceName = "")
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
                context.Report(Diagnostic.Create(BadLine, here, $"{Name(file)}: {message}"));
            void Warn(string message) =>
                context.Report(Diagnostic.Create(BadFormat, here, $"{Name(file)}: {message}"));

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
                int which = plural.Selects ? ChoiceForm(plural, form) : Array.IndexOf(FormNames, form);
                if (which < 0)
                {
                    Bad(plural.Selects
                        ? $"'{form}' isn't a member of {plural.Holes[plural.PluralHole].Type}, nor 'other'"
                        : $"'{form}' isn't a plural form: they are zero, one, two, few, many and other");
                    continue;
                }

                if (plural.Forms![which] != null)
                {
                    Bad($"'{plural.Key}' has its '{form}' form twice");
                    continue;
                }

                string formWords = space < 0 ? "" : trimmed.Substring(space + 1).Trim();
                plural.Forms[which] = Template(formWords, plural.Holes, Bad, Warn);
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
            // CushtyUI.Cancel: the framework's own word, in this language, the app's way.
            Dictionary<string, Entry>? words = source;
            bool overrides = key.StartsWith(Framework.Prefix, StringComparison.Ordinal);
            if (overrides)
            {
                if (context.Framework == null)
                {
                    Bad($"'{key}' names one of CushtyUI's own words, and this app doesn't use CushtyUI.Components");
                    continue;
                }

                key = key.Substring(Framework.Prefix.Length);
                words = context.Framework.Keys;
                if (open >= 0)
                {
                    Bad($"CushtyUI's '{key}' has its holes already: write '{Framework.Prefix}{key} = ...'");
                    continue;
                }
            }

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

            List<Entry> into = overrides ? context.OverridesOf(file.Tag) : entries;
            if (into.Any(entry => entry.Key == key))
            {
                Bad($"'{key}' is a key already");
                continue;
            }

            List<Hole> holes;
            Entry? declared = null;
            if (words == null)
            {
                holes = open < 0 ? [] : Holes(head.Substring(open), Bad, context.Types) ?? [];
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

                if (!words.TryGetValue(key, out declared))
                {
                    string near = Nearest(key, words.Keys);
                    string from = overrides ? "CushtyUI's own words" : sourceName;
                    string prefix = overrides ? Framework.Prefix : "";
                    context.Report(Diagnostic.Create(UnknownKey, here, Name(file), from, prefix + key,
                        near.Length > 0 ? $"; did you mean '{prefix}{near}'?" : ""));
                    continue;
                }

                holes = declared.Holes;
            }

            var entry = new Entry(key, holes, here);
            // 'plural count' or nothing after the '=': the forms follow, on indented lines.
            bool formsFollow = number + 1 < lines.Length && lines[number + 1].Length > 0
                && char.IsWhiteSpace(lines[number + 1][0]);
            bool pluralHead = value.StartsWith("plural ", StringComparison.Ordinal)
                && SyntaxFacts.IsValidIdentifier(value.Substring(7).Trim()) && formsFollow;
            // 'select gender': a line for each of an enum hole's members, as a language's words change with it.
            bool selectHead = value.StartsWith("select ", StringComparison.Ordinal)
                && SyntaxFacts.IsValidIdentifier(value.Substring(7).Trim()) && formsFollow;
            if (selectHead || (value.Length == 0 && declared?.Selects == true))
            {
                string? chosen = selectHead ? value.Substring(7).Trim() : null;
                int picks = chosen != null ? holes.FindIndex(hole => hole.Name == chosen) : declared!.PluralHole;
                if (declared != null && !declared.Selects)
                {
                    Bad($"'{key}' isn't a select key in the source; give it its lines there first");
                    continue;
                }

                if (picks < 0 || holes[picks].Choices is not { } choices)
                {
                    Bad($"'{chosen}' isn't one of '{key}''s enum holes, whose member picks its line");
                    continue;
                }

                entry.PluralHole = picks;
                entry.Selects = true;
                entry.Forms = new string?[choices.Members.Length + 1];
                plural = entry;
            }
            else if (value.Length == 0 || pluralHead)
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
                        ? $"'{named}' isn't one of '{key}''s number holes, which pick its plural form"
                        : $"'{key}' has plural forms but no number hole to pick one: declare it in the " +
                            "source, 'Files(int count) ='");
                    continue;
                }

                entry.PluralHole = counted;
                entry.Forms = new string?[6];
                plural = entry;
            }
            else
            {
                string? template = Template(value, holes, Bad, Warn);
                if (template == null)
                {
                    continue;
                }

                if (declared?.Forms != null)
                {
                    // A language with one form for every number writes it once.
                    entry.PluralHole = declared.PluralHole;
                    entry.Selects = declared.Selects;
                    entry.Forms = new string?[declared.Forms.Length];
                    entry.Forms[entry.Forms.Length - 1] = template;
                }
                else
                {
                    entry.Words = template;
                }
            }

            skipForms = false;
            into.Add(entry);
        }

        return entries;
    }

    // "(int count, string name)": each hole's type and name.
    private static List<Hole>? Holes(string list, Action<string> bad, TypeFinder types)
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

            EnumType? choices = null;
            if (!HoleTypes.ContainsKey(words[0]) && (choices = types.Enum(words[0])) == null)
            {
                bad($"a hole can't be a {words[0]}: it is a string, a number (int, long, double, decimal and the " +
                    "rest), a DateTime, DateTimeOffset, DateOnly, TimeOnly or TimeSpan, or an enum of the app's");
                return null;
            }

            if (holes.Any(hole => hole.Name == words[1]))
            {
                bad($"two holes are named '{words[1]}'");
                return null;
            }

            holes.Add(new Hole(words[0], words[1], choices));
        }

        if (holes.Count > 4)
        {
            bad($"a key takes up to 4 holes, not {holes.Count}: split the sentence, or join values in the page");
            return null;
        }

        return holes;
    }

    // The words with each hole as its place in the key's list, "{0}" or "{0:N0}", braces of its own doubled.
    private static string? Template(string words, List<Hole> holes, Action<string> bad, Action<string> warn)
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
            string? problem = colon < 0
                ? null
                : Formats.Problem(holes[index].Type, name, holes[index].Choices != null, hole.Substring(colon + 1));
            if (problem != null)
            {
                warn(problem);
            }

            if (colon >= 0)
            {
                built.Append(':').Append(hole.Substring(colon + 1));
            }

            built.Append('}');
            at = close;
        }

        return built.ToString();
    }

    // In the global namespace, which every page sees, whatever namespace (or none) it is in; CushtyUI's own words in
    // CushtyUI, as CushtyWords, for the app's generated code to give its languages to.
    private static string Write(
        string className,
        List<Entry> keys,
        List<(StringsFile File, Dictionary<string, Entry> Entries)> languages,
        bool framework)
    {
        var code = new StringBuilder();
        code.AppendLine("// <auto-generated/> by CushtyUI from the " + (framework ? "framework's" : "app's") + " "
            + languages[0].File.Folder + " folder: its words in each language it ships.");
        code.AppendLine("#nullable enable");
        code.AppendLine();
        string indent = "";
        if (framework)
        {
            code.AppendLine("namespace CushtyUI");
            code.AppendLine("{");
            indent = "    ";
        }

        var body = new StringBuilder();
        body.AppendLine($"/// <summary>The {(framework ? "framework's" : "app's")} words from "
            + $"{languages[0].File.Folder}/{languages[0].File.Tag}.txt, in the language it shows (<c>Language</c>)."
            + "</summary>");
        if (framework)
        {
            body.AppendLine("[global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel."
                + "EditorBrowsableState.Never)]");
        }

        body.AppendLine($"{(framework ? "public" : "internal")} static partial class {className}");
        body.AppendLine("{");
        body.AppendLine("    private static readonly global::CushtyUI.StringBook _book = new(");
        string tags = string.Join(", ", languages.Select(language =>
            $"new({Literal(language.File.Tag)}, {Literal(LanguageName(language.File.Tag))})"));
        body.AppendLine($"        [{tags}],");
        List<Entry> phrases = [.. keys.Where(key => key.Holes.Count > 0 || key.Forms != null)];
        List<Entry> plain = [.. keys.Where(key => key.Holes.Count == 0 && key.Forms == null)];
        IEnumerable<int> pluralHoles = phrases.Select(key => key.Forms == null ? -1 : key.PluralHole);
        body.AppendLine($"        [{string.Join(", ", pluralHoles)}],");
        string choices = phrases.Any(key => key.Selects)
            ? ", choices: [" + string.Join(", ", phrases.Select(key => key.Selects ? key.Forms!.Length : 0)) + "]"
            : "";
        body.AppendLine($"        _load{(framework ? ", framework: true" : "")}{choices});");
        body.AppendLine();
        if (framework)
        {
            body.AppendLine(
                "    /// <summary>The book an app's generated code gives the languages it ships to.</summary>");
            body.AppendLine("    public static global::CushtyUI.StringBook Book => _book;");
        }
        else
        {
            // Made as the app starts, so the language and what ships are known before a page first uses a key.
            body.AppendLine("    [global::System.Runtime.CompilerServices.ModuleInitializer]");
            body.AppendLine("    internal static void _register()");
            body.AppendLine("    {");
            body.AppendLine("        global::System.GC.KeepAlive(_book);");
            WriteReport(body, keys, languages);
            body.AppendLine("        _frameworkWords();");
            body.AppendLine("    }");
            body.AppendLine();
            body.AppendLine("    static partial void _frameworkWords();");
            body.AppendLine();
            body.AppendLine("    /// <summary>The languages the app ships, the source first, each named in itself."
                + "</summary>");
            body.AppendLine("    public static global::System.ReadOnlySpan<global::CushtyUI.LanguageInfo> Languages => "
                + "_book.Languages;");
        }

        for (int i = 0; i < plain.Count; i++)
        {
            Entry key = plain[i];
            body.AppendLine();
            body.AppendLine($"    /// <summary>{Xml(key.Words!)}</summary>");
            string hides = ObjectsOwn.Contains(key.Key) ? "new " : "";
            body.AppendLine($"    public static {hides}string {key.Key} => _book.Words is {{ }} words ? words[{i}] : "
                + $"{Literal(key.Words!)};");
        }

        for (int i = 0; i < phrases.Count; i++)
        {
            Entry key = phrases[i];
            string parameters = string.Join(", ", key.Holes.Select(hole => $"{hole.CSharpType} {Name(hole)}"));
            string values = string.Join(", ", key.Holes.Select(Value));
            body.AppendLine();
            body.AppendLine($"    /// <summary>{Xml(key.Words ?? key.Forms?[key.Forms.Length - 1] ?? "")}</summary>");
            body.AppendLine($"    public static global::CushtyUI.Phrase {key.Key}({parameters}) => "
                + $"new(_book, {i}, {values});");
        }

        WriteChoices(body, keys);
        body.AppendLine();
        body.AppendLine("    private static global::CushtyUI.StringPack _load(int language) => language switch");
        body.AppendLine("    {");
        for (int language = 1; language < languages.Count; language++)
        {
            body.Append($"        {language} => ");
            Pack(body, plain, phrases, languages[language].Entries, languages[language].File.Tag);
            body.AppendLine(",");
        }

        body.Append("        _ => ");
        Pack(body, plain: null, phrases, languages[0].Entries, languages[0].File.Tag);
        body.AppendLine(",");
        body.AppendLine("    };");
        WriteRules(body, languages.Select(language => language.File.Tag));
        body.AppendLine("}");
        foreach (string line in body.ToString().Split('\n'))
        {
            string trimmed = line.TrimEnd('\r');
            code.Append(trimmed.Length > 0 ? indent + trimmed : "").Append('\n');
        }

        if (framework)
        {
            code.AppendLine("}");
        }

        return code.ToString();
    }

    // A select key's line for an enum member (by its name), 'other' last; -1 for neither.
    private static int ChoiceForm(Entry key, string form)
    {
        string[] members = key.Holes[key.PluralHole].Choices!.Members;
        return form == "other" ? members.Length : Array.IndexOf(members, form);
    }

    // In a debug build (one with the pseudo languages), for lang report: the keys each language shipped lacks.
    private static void WriteReport(
        StringBuilder body, List<Entry> keys, List<(StringsFile File, Dictionary<string, Entry> Entries)> languages)
    {
        if (!languages.Any(language => Pseudo.NameOf(language.File.Tag) != null))
        {
            return;
        }

        IEnumerable<string> lacking = languages
            .Where(language => Pseudo.NameOf(language.File.Tag) == null)
            .Select(language => "[" + string.Join(", ", keys
                .Where(key => !language.Entries.ContainsKey(key.Key))
                .Select(key => Literal(key.Key))) + "]");
        body.AppendLine($"        _book.Report({keys.Count}, [{string.Join(", ", lacking)}]);");
    }

    // Each language's plural rule, once, as a method of the class.
    private static void WriteRules(StringBuilder code, IEnumerable<string> tags)
    {
        IEnumerable<string> rules = tags
            .Select(tag => PluralRules.For(tag)?.Method ?? PluralRules.Fallback)
            .Distinct(StringComparer.Ordinal);
        foreach (string rule in rules)
        {
            code.AppendLine();
            code.AppendLine(
                $"    private static global::CushtyUI.PluralForm {rule}(in global::CushtyUI.PluralNumber n) =>");
            code.AppendLine($"        {PluralRules.Body(rule)};");
        }
    }

    // An enum hole's member, by its place among the enum's names: written by a switch, so nothing is looked up by
    // reflection and the trimmer keeps nothing of the enum but its values.
    private static void WriteChoices(StringBuilder code, List<Entry> keys)
    {
        IEnumerable<EnumType> enums = keys.SelectMany(key => key.Holes)
            .Where(hole => hole.Choices != null)
            .Select(hole => hole.Choices!)
            .GroupBy(choice => choice.FullName, StringComparer.Ordinal)
            .Select(group => group.First());
        foreach (EnumType choices in enums)
        {
            code.AppendLine();
            code.AppendLine(
                $"    private static global::CushtyUI.PhraseArg {choices.Method}({choices.FullName} value) => "
                    + "value switch");
            code.AppendLine("    {");
            for (int i = 0; i < choices.Members.Length; i++)
            {
                code.AppendLine($"        {choices.FullName}.{choices.Members[i]} => "
                    + $"global::CushtyUI.PhraseArg.Choose({i}, {Literal(choices.Members[i])}),");
            }

            code.AppendLine("        _ => global::CushtyUI.PhraseArg.Choose(-1, \"\"),");
            code.AppendLine("    };");
        }
    }

    // A pseudo language's keys: the source's, each text made long, accented and bracketed.
    private static Dictionary<string, Entry> PseudoEntries(Dictionary<string, Entry> source, bool rightToLeft)
    {
        var entries = new Dictionary<string, Entry>(StringComparer.Ordinal);
        foreach (Entry key in source.Values)
        {
            var entry = new Entry(key.Key, key.Holes, key.Location)
            {
                PluralHole = key.PluralHole,
                Selects = key.Selects,
                Words = key.Words == null ? null : Pseudo.Of(key.Words, rightToLeft),
                Forms = key.Forms?.Select(form => form == null ? null : Pseudo.Of(form, rightToLeft)).ToArray(),
            };
            entries[key.Key] = entry;
        }

        return entries;
    }

    private static string Value(Hole hole) =>
        hole.Choices != null ? $"{hole.Choices.Method}({Name(hole)})" : Name(hole);

    private static string LanguageName(string tag) => Pseudo.NameOf(tag) ?? PluralRules.NameOf(tag);

    private static void Pack(
        StringBuilder code,
        List<Entry>? plain,
        List<Entry> phrases,
        Dictionary<string, Entry> entries,
        string tag,
        bool culture = true)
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
        if (culture && CultureData.For(tag) is string data)
        {
            code.Append(", global::CushtyUI.LanguageCulture.Make(").Append(Literal(data)).Append(')');
        }

        code.Append(')');
    }

    // CushtyUI's own words in each language the app ships that CushtyUI has them in, or the app gives its own for:
    // given to the framework's book as the app starts, so an English-only app carries none.
    private static string FrameworkPacks(
        string className, Framework framework, Dictionary<string, List<Entry>> overrides, IEnumerable<string> appTags)
    {
        var shipped = new List<(string Tag, Dictionary<string, Entry> Entries)>();
        foreach (string tag in appTags)
        {
            var entries = new Dictionary<string, Entry>(StringComparer.Ordinal);
            if (Pseudo.NameOf(tag) != null)
            {
                entries = PseudoEntries(framework.Keys, Pseudo.IsRightToLeft(tag));
            }
            else if (framework.Translations.TryGetValue(tag, out Dictionary<string, Entry>? known)
                || (tag.IndexOf('-') > 0
                    && framework.Translations.TryGetValue(tag.Substring(0, tag.IndexOf('-')), out known)))
            {
                entries = new Dictionary<string, Entry>(known, StringComparer.Ordinal);
            }

            if (overrides.TryGetValue(tag, out List<Entry>? own))
            {
                foreach (Entry entry in own)
                {
                    entries[entry.Key] = entry;
                }
            }

            if (entries.Count > 0)
            {
                shipped.Add((tag, entries));
            }
        }

        if (shipped.Count == 0)
        {
            return "";
        }

        List<Entry> phrases = [.. framework.Order.Where(key => key.Holes.Count > 0 || key.Forms != null)];
        List<Entry> plain = [.. framework.Order.Where(key => key.Holes.Count == 0 && key.Forms == null)];
        var code = new StringBuilder();
        string holder = $"_{className}CushtyWords";
        code.AppendLine();
        code.AppendLine($"internal static partial class {className}");
        code.AppendLine("{");
        code.AppendLine($"    static partial void _frameworkWords() => {holder}._give();");
        code.AppendLine("}");
        code.AppendLine();
        code.AppendLine(
            $"// CushtyUI's own words in the languages the app ships, as {className}'s files and CushtyUI have them.");
        code.AppendLine($"internal static class {holder}");
        code.AppendLine("{");
        code.AppendLine("    internal static void _give() => global::CushtyUI.CushtyWords.Book.Add(");
        string tags = string.Join(", ", shipped.Select(language =>
            $"new({Literal(language.Tag)}, {Literal(LanguageName(language.Tag))})"));
        code.AppendLine($"        [{tags}],");
        code.AppendLine("        _load);");
        code.AppendLine();
        code.AppendLine("    private static global::CushtyUI.StringPack _load(int language) => language switch");
        code.AppendLine("    {");
        for (int language = 0; language < shipped.Count; language++)
        {
            code.Append(language == shipped.Count - 1 ? "        _ => " : $"        {language} => ");
            Pack(code, plain, phrases, shipped[language].Entries, shipped[language].Tag, culture: false);
            code.AppendLine(",");
        }

        code.AppendLine("    };");
        WriteRules(code, shipped.Select(language => language.Tag));
        code.AppendLine("}");
        return code.ToString();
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

        // The same file standing for another language: a pseudo language made from it.
        public StringsFile As(string tag) => new(Path, tag, Folder, Content);

        public bool Equals(StringsFile? other) =>
            other != null && Path == other.Path && Folder == other.Folder && Content == other.Content;

        public override bool Equals(object? obj) => Equals(obj as StringsFile);

        public override int GetHashCode() => Path.GetHashCode() ^ Content.GetHashCode();
    }

    private sealed class Hole(string type, string name, EnumType? choices = null)
    {
        public string Type { get; } = type;

        public string Name { get; } = name;

        // The enum it holds, when it holds one: its members' names, written into the app.
        public EnumType? Choices { get; } = choices;

        public string CSharpType => Choices?.FullName ?? HoleTypes[Type];
    }

    private sealed class Entry(string key, List<Hole> holes, Location location)
    {
        public string Key { get; } = key;

        public List<Hole> Holes { get; } = holes;

        public Location Location { get; } = location;

        public string? Words { get; set; }

        public string?[]? Forms { get; set; }

        // The hole whose value picks a form: a number's plural form, or an enum's member (Selects).
        public int PluralHole { get; set; } = -1;

        // Its forms are picked by an enum hole's member, one line each and 'other' last, not by a number.
        public bool Selects { get; set; }
    }

    private sealed class Settings(string sourceTag, bool framework, bool pseudo) : IEquatable<Settings>
    {
        public string SourceTag { get; } = sourceTag;

        // Building CushtyUI's own words (CushtyUI.Components' Words folder), not an app's.
        public bool Framework { get; } = framework;

        // The pseudo languages too: debug builds, where a script's lang pseudo uses them.
        public bool Pseudo { get; } = pseudo;

        public bool Equals(Settings? other) =>
            other != null && SourceTag == other.SourceTag && Framework == other.Framework && Pseudo == other.Pseudo;

        public override bool Equals(object? obj) => Equals(obj as Settings);

        public override int GetHashCode() => SourceTag.GetHashCode() ^ (Framework ? 1 : 0) ^ (Pseudo ? 2 : 0);
    }

    // What a file's parse needs besides the file: where to report, the app's enums, CushtyUI's own words, and the
    // CushtyUI.X lines each language gives them.
    private sealed class ParseContext(Action<Diagnostic> report, TypeFinder types, Framework? framework)
    {
        public Action<Diagnostic> Report { get; } = report;

        public TypeFinder Types { get; } = types;

        public Framework? Framework { get; } = framework;

        public Dictionary<string, List<Entry>> Overrides { get; } = new(StringComparer.OrdinalIgnoreCase);

        public List<Entry> OverridesOf(string tag)
        {
            if (!Overrides.TryGetValue(tag, out List<Entry>? entries))
            {
                Overrides[tag] = entries = [];
            }

            return entries;
        }
    }

    // CushtyUI's own words (CushtyUI.Components/Words), built into the generator: their keys, as en.txt declares them,
    // and each language it has them in, written into an app that ships that language.
    private sealed class Framework
    {
        public const string Prefix = "CushtyUI.";

        private Framework(List<Entry> order, Dictionary<string, Dictionary<string, Entry>> translations)
        {
            Order = order;
            Keys = order.ToDictionary(entry => entry.Key, StringComparer.Ordinal);
            Translations = translations;
        }

        public static Framework Embedded => field ??= Load();

        public List<Entry> Order { get; }

        public Dictionary<string, Entry> Keys { get; }

        public Dictionary<string, Dictionary<string, Entry>> Translations { get; }

        private static Framework Load()
        {
            System.Reflection.Assembly assembly = typeof(Framework).Assembly;
            var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string name in assembly.GetManifestResourceNames())
            {
                bool words = name.StartsWith("Words.", StringComparison.Ordinal)
                    && name.EndsWith(".txt", StringComparison.Ordinal);
                if (!words)
                {
                    continue;
                }

                using Stream stream = assembly.GetManifestResourceStream(name);
                using var reader = new StreamReader(stream, Encoding.UTF8);
                files[name.Substring(6, name.Length - 10)] = reader.ReadToEnd();
            }

            // Its own files are checked as CushtyUI builds them; here a mistake is left out quietly.
            var quiet = new ParseContext(_ => { }, TypeFinder.None, framework: null);
            List<Entry> order = files.TryGetValue("en", out string? english)
                ? ParseQuietly(quiet, new StringsFile("en.txt", "en", "Words", english), null)
                : [];
            var keys = order.ToDictionary(entry => entry.Key, StringComparer.Ordinal);
            var translations = new Dictionary<string, Dictionary<string, Entry>>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, string> file in files)
            {
                if (file.Key != "en")
                {
                    List<Entry> entries = ParseQuietly(quiet, new StringsFile(file.Key + ".txt", file.Key, "Words",
                        file.Value), keys);
                    translations[file.Key] = entries.ToDictionary(entry => entry.Key, StringComparer.Ordinal);
                }
            }

            return new Framework(order, translations);
        }
    }

    private static List<Entry> ParseQuietly(
        ParseContext context,
        StringsFile file,
        Dictionary<string, Entry>? source) =>
        Parse(context, file, source, "en.txt");

    // The app's own types a hole may name: its enums, found by name (Pronoun, Person.Pronoun or App.Person.Pronoun).
    private sealed class TypeFinder(Compilation? compilation)
    {
        public static readonly TypeFinder None = new(null);

        // Whether the app has CushtyUI's own words to give its languages to (it uses CushtyUI.Components).
        public bool HasFrameworkWords => compilation?.GetTypeByMetadataName("CushtyUI.CushtyWords") != null;

        public EnumType? Enum(string name)
        {
            if (compilation == null || !SyntaxFacts.IsValidIdentifier(name.Replace(".", "")))
            {
                return null;
            }

            string[] parts = name.Split('.');
            foreach (ISymbol symbol in compilation.GetSymbolsWithName(parts[parts.Length - 1], SymbolFilter.Type))
            {
                if (symbol is INamedTypeSymbol { TypeKind: TypeKind.Enum } type && Ends(type, parts))
                {
                    string[] members = [.. type.GetMembers().OfType<IFieldSymbol>()
                        .Where(field => field.HasConstantValue)
                        .Select(field => field.Name)];
                    string full = type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                    return new EnumType(full, members);
                }
            }

            return null;
        }

        // Pronoun names Person.Pronoun; Person.Pronoun does too; Other.Pronoun doesn't.
        private static bool Ends(INamedTypeSymbol type, string[] parts)
        {
            ISymbol? at = type;
            for (int i = parts.Length - 1; i >= 0; i--)
            {
                if (at == null || at.Name != parts[i])
                {
                    return false;
                }

                at = at.ContainingType ?? (ISymbol?)at.ContainingNamespace;
            }

            return true;
        }
    }

    private sealed class EnumType(string fullName, string[] members)
    {
        public string FullName { get; } = fullName;

        public string[] Members { get; } = members;

        // The generated method that makes a hole of one.
        public string Method => "_" + FullName.Replace("global::", "").Replace(".", "_");
    }
}
