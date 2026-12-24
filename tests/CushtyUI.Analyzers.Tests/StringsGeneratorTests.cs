using System.Collections.Immutable;
using CushtyUI.Analyzers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace CushtyUI.Analyzers.Tests;

// The Strings folder made into a class: compiled with the generator and called, in English and after the language
// is set, and each CUSHTY017 to 020 found at its file and line. The language is the process's, so these run alone.
[NotInParallel("language")]
public class StringsGeneratorTests
{
    private const string English = """
        # The source language: each key, its holes' types and its words.
        Save = Save
        RemoveNote(string name) = Remove {name}
        NewMessages(int count) =
            one   {count} new message
            other {count} new messages
        Due(DateOnly date, string project) = {project} is due {date:d MMM}
        Braces(int count) = {{{count}}}
        """;

    private const string French = """
        Save = Enregistrer
        RemoveNote = Supprimer {name}
        NewMessages =
            one   {count} nouveau message
            many  {count} de nouveaux messages
            other {count} nouveaux messages
        Due = {project} : à rendre le {date:d MMM}
        Braces = {{{count}}}
        """;

    private const string Probe = """
        namespace App;
        public static class Probe
        {
            public static string Save() => Strings.Save;
            public static string Remove(string name) => Strings.RemoveNote(name).ToString();
            public static string Messages(int count) => Strings.NewMessages(count).ToString();
            public static string Due() => Strings.Due(new System.DateOnly(2026, 3, 9), "Report").ToString();
            public static string Braces() => Strings.Braces(7).ToString();
            public static int Languages() => Strings.Languages.Length;
            public static string Name(int at) => Strings.Languages[at].Name;
        }
        """;

    [Test]
    public async Task KeysAreTheSourceWordsUntilTheLanguageIsSet()
    {
        (Compilation compiled, ImmutableArray<Diagnostic> found) =
            Run(Probe, ("Strings/en.txt", English), ("Strings/fr.txt", French));
        await Assert.That(found).IsEmpty().Because(string.Join("\n", found));
        Type probe = Load(compiled).GetType("App.Probe")!;
        string Call(string name, params object[] values) => (string)probe.GetMethod(name)!.Invoke(null, values)!;

        AppLanguage.Set("en");
        await Assert.That(Call("Save")).IsEqualTo("Save");
        await Assert.That(Call("Remove", "Milk")).IsEqualTo("Remove Milk");
        await Assert.That(Call("Messages", 1)).IsEqualTo("1 new message");
        await Assert.That(Call("Messages", 0)).IsEqualTo("0 new messages");
        await Assert.That(Call("Due")).IsEqualTo("Report is due 9 Mar");
        await Assert.That(Call("Braces")).IsEqualTo("{7}");
        await Assert.That((int)probe.GetMethod("Languages")!.Invoke(null, null)!).IsEqualTo(2);
        await Assert.That(Call("Name", 1)).IsEqualTo("Français");

        AppLanguage.Set("fr-CA"); // no fr-CA.txt: fr's words
        await Assert.That(Call("Save")).IsEqualTo("Enregistrer");
        await Assert.That(Call("Remove", "Lait")).IsEqualTo("Supprimer Lait");
        await Assert.That(Call("Messages", 0)).IsEqualTo("0 nouveau message"); // French says 0 as 1
        await Assert.That(Call("Messages", 2)).IsEqualTo("2 nouveaux messages");
        await Assert.That(Call("Messages", 1000000)).IsEqualTo("1000000 de nouveaux messages");
        await Assert.That(Call("Due")).IsEqualTo("Report : à rendre le 9 mars");

        AppLanguage.Set("de"); // not shipped: the source
        await Assert.That(Call("Save")).IsEqualTo("Save");
        AppLanguage.Set("en");
    }

    [Test]
    public async Task EachLanguageTakesItsOwnPluralForms()
    {
        const string Source = """
            Files(int count) =
                zero  zero
                one   one
                two   two
                few   few
                many  many
                other other
            """;
        const string Probe = """
            namespace App;
            public static class Probe
            {
                public static string Files(int count) => Strings.Files(count).ToString();
            }
            """;
        string all = Source.Replace("Files(int count) =", "Files =");
        (Compilation compiled, ImmutableArray<Diagnostic> found) = Run(
            Probe, ("Strings/en.txt", Source), ("Strings/pl.txt", all), ("Strings/ru.txt", all),
            ("Strings/ar.txt", all), ("Strings/ja.txt", all), ("Strings/cs.txt", all));
        await Assert.That(found).IsEmpty().Because(string.Join("\n", found));
        System.Reflection.MethodInfo files = Load(compiled).GetType("App.Probe")!.GetMethod("Files")!;
        (string Language, int Count, string Form)[] cases =
        [
            ("en", 1, "one"), ("en", 0, "other"), ("en", -1, "one"),
            ("pl", 1, "one"), ("pl", 3, "few"), ("pl", 22, "few"), ("pl", 12, "many"), ("pl", 5, "many"),
            ("pl", 21, "many"),
            ("ru", 21, "one"), ("ru", 11, "many"), ("ru", 23, "few"), ("ru", 25, "many"),
            ("ar", 0, "zero"), ("ar", 2, "two"), ("ar", 103, "few"), ("ar", 111, "many"), ("ar", 100, "other"),
            ("ja", 1, "other"),
            ("cs", 4, "few"), ("cs", 5, "other"),
        ];
        foreach ((string language, int count, string form) in cases)
        {
            AppLanguage.Set(language);
            await Assert.That((string)files.Invoke(null, [count])!).IsEqualTo(form).Because($"{language} {count}");
        }

        AppLanguage.Set("en");
    }

    // Each language's numbers and dates, from the data the generator writes for it (CLDR's, by hand): a hole with no
    // culture follows the language its words are in. 8 March 2026 is a Sunday.
    [Test]
    public async Task EachLanguageWritesNumbersAndDatesItsOwnWay()
    {
        const string Source = "Report(decimal amount, DateOnly date) = {amount:N2} {date:dddd d MMMM} {date:d}";
        const string Probe = """
            namespace App;
            public static class Probe
            {
                public static string Report() => Strings.Report(1234.5m, new System.DateOnly(2026, 3, 8)).ToString();
            }
            """;
        string other = Source.Replace("Report(decimal amount, DateOnly date) =", "Report =");
        (Compilation compiled, ImmutableArray<Diagnostic> found) = Run(
            Probe, ("Strings/en.txt", Source), ("Strings/fr.txt", other), ("Strings/de.txt", other),
            ("Strings/es.txt", other), ("Strings/ar.txt", other), ("Strings/he.txt", other));
        await Assert.That(found).IsEmpty().Because(string.Join("\n", found));
        System.Reflection.MethodInfo report = Load(compiled).GetType("App.Probe")!.GetMethod("Report")!;
        (string Language, string Written)[] cases =
        [
            ("en", "1,234.50 Sunday 8 March 03/08/2026"),
            ("fr", "1\u202F234,50 dimanche 8 mars 08/03/2026"),
            ("de", "1.234,50 Sonntag 8 März 08.03.2026"),
            ("es", "1.234,50 domingo 8 marzo 08/03/2026"),
            ("ar", "1,234.50 الأحد 8 مارس 8\u200F/3\u200F/2026"),
            ("he", "1,234.50 יום ראשון 8 מרץ 8.3.2026"),
        ];
        foreach ((string language, string written) in cases)
        {
            AppLanguage.Set(language);
            await Assert.That((string)report.Invoke(null, null)!).IsEqualTo(written).Because(language);
        }

        AppLanguage.Set("en");
    }

    // CLDR's fraction operands: 1.5 is 'other' in English, 'one' in French (i = 0,1), 'many' in Czech, 'other' in
    // Polish, Russian and Arabic; 1.0 is 1, its trailing zero left out.
    [Test]
    public async Task FractionsTakeTheirLanguagesForms()
    {
        const string Source = """
            Hours(double count) =
                zero  zero
                one   one
                two   two
                few   few
                many  many
                other other
            """;
        const string Probe = """
            namespace App;
            public static class Probe
            {
                public static string Hours(double count) => Strings.Hours(count).ToString();
            }
            """;
        string all = Source.Replace("Hours(double count) =", "Hours =");
        (Compilation compiled, ImmutableArray<Diagnostic> found) = Run(
            Probe, ("Strings/en.txt", Source), ("Strings/fr.txt", all), ("Strings/cs.txt", all),
            ("Strings/pl.txt", all), ("Strings/ru.txt", all), ("Strings/ar.txt", all), ("Strings/he.txt", all));
        await Assert.That(found).IsEmpty().Because(string.Join("\n", found));
        System.Reflection.MethodInfo hours = Load(compiled).GetType("App.Probe")!.GetMethod("Hours")!;
        (string Language, double Count, string Form)[] cases =
        [
            ("en", 1.5, "other"), ("en", 1.0, "one"), ("en", 0.5, "other"),
            ("fr", 1.5, "one"), ("fr", 0.5, "one"), ("fr", 2.5, "other"),
            ("cs", 1.5, "many"), ("cs", 2, "few"),
            ("pl", 1.5, "other"), ("ru", 2.5, "other"),
            ("ar", 1.5, "other"), ("ar", 2.0, "two"),
            ("he", 0.5, "one"), ("he", 1.5, "other"),
        ];
        foreach ((string language, double count, string form) in cases)
        {
            AppLanguage.Set(language);
            await Assert.That((string)hours.Invoke(null, [count])!).IsEqualTo(form).Because($"{language} {count}");
        }

        AppLanguage.Set("en");
    }

    // An enum in a hole is written as its member's name, with nothing boxed.
    [Test]
    public async Task AnEnumInAHoleIsWrittenByName()
    {
        const string Probe = """
            namespace App;
            public enum Sort { Name, Date }
            public static class Probe
            {
                public static string Sorted(Sort sort) => Strings.SortedBy(sort).ToString();
            }
            """;
        (Compilation compiled, ImmutableArray<Diagnostic> found) =
            Run(Probe, ("Strings/en.txt", "SortedBy(Sort sort) = Sorted by {sort}"));
        await Assert.That(found).IsEmpty().Because(string.Join("\n", found));
        System.Reflection.MethodInfo sorted = Load(compiled).GetType("App.Probe")!.GetMethod("Sorted")!;
        Type sort = sorted.GetParameters()[0].ParameterType;
        AppLanguage.Set("en");
        await Assert.That((string)sorted.Invoke(null, [Enum.ToObject(sort, 1)])!).IsEqualTo("Sorted by Date");
    }

    // A select key: a line for each member of an enum hole, as French agrees its words with a noun's gender, and
    // 'other' for a member with no line; one with a line it can't use is found at it.
    [Test]
    public async Task AnEnumHoleSelectsALine()
    {
        const string Probe = """
            namespace App;
            public enum Kind { Board, Image, Sheet }
            public static class Probe
            {
                public static string Shared(Kind kind) => Strings.Shared(kind).ToString();
            }
            """;
        const string English = """
            Shared(Kind kind) = select kind
                Board  New board shared.
                Image  New image shared.
                other  New file shared.
            """;
        const string French = """
            Shared =
                Board  Nouveau tableau partagé.
                Image  Nouvelle image partagée.
                other  Nouveau fichier partagé.
            """;
        (Compilation compiled, ImmutableArray<Diagnostic> found) =
            Run(Probe, ("Strings/en.txt", English), ("Strings/fr.txt", French));
        await Assert.That(found).IsEmpty().Because(string.Join("\n", found));
        System.Reflection.MethodInfo shared = Load(compiled).GetType("App.Probe")!.GetMethod("Shared")!;
        Type kind = shared.GetParameters()[0].ParameterType;
        string Say(int member) => (string)shared.Invoke(null, [Enum.ToObject(kind, member)])!;
        AppLanguage.Set("fr");
        string image = Say(1);
        string sheet = Say(2);
        AppLanguage.Set("en");

        await Assert.That(Say(0)).IsEqualTo("New board shared.");
        await Assert.That(image).IsEqualTo("Nouvelle image partagée.");
        await Assert.That(sheet).IsEqualTo("Nouveau fichier partagé.");

        (_, ImmutableArray<Diagnostic> wrong) = Run(
            Probe, ("Strings/en.txt", English), ("Strings/fr.txt", French.Replace("Image ", "Picture ")));
        await Assert.That(wrong.Select(diagnostic => diagnostic.Id)).Contains("CUSHTY018");
    }

    // A debug build's pseudo languages: the source's words longer, accented and bracketed, its holes kept; pseudo-rtl
    // the same right to left. A release build has neither.
    [Test]
    public async Task ADebugBuildHasThePseudoLanguages()
    {
        (Compilation compiled, ImmutableArray<Diagnostic> found) =
            Run(Probe, pseudo: true, ("Strings/en.txt", English));
        await Assert.That(found).IsEmpty().Because(string.Join("\n", found));
        Type probe = Load(compiled).GetType("App.Probe")!;
        string Call(string name, params object[] values) => (string)probe.GetMethod(name)!.Invoke(null, values)!;

        await Assert.That((int)probe.GetMethod("Languages")!.Invoke(null, null)!).IsEqualTo(1); // shipped: en
        AppLanguage.Set(AppLanguage.Pseudo);
        string save = Call("Save");
        await Assert.That(save).StartsWith("⟦").And.EndsWith("⟧").And.Contains("·");
        await Assert.That(save.Length).IsGreaterThanOrEqualTo("Save".Length * 13 / 10);
        await Assert.That(Call("Remove", "Milk")).Contains("Milk");
        AppLanguage.Set(AppLanguage.PseudoRightToLeft);
        await Assert.That(AppLanguage.IsRightToLeft).IsTrue();
        await Assert.That(Call("Save")).Contains("\u202E");
        AppLanguage.Set("en");

        (Compilation release, _) = Run(Probe, ("Strings/en.txt", English));
        await Assert.That(release.SyntaxTrees.Any(tree => tree.ToString().Contains("pseudo"))).IsFalse();
    }

    // CUSHTY021: a format that doesn't suit its hole: a number's on a string, a date's letters on a number.
    [Test]
    public async Task AFormatThatDoesntSuitItsHoleIsFound()
    {
        (_, ImmutableArray<Diagnostic> found) = Run(
            "public class Page { }",
            ("Strings/en.txt", "Hello(string name, int count, DateOnly day) = {name:N0} {count:dddd} {day:d MMM}"));
        string[] ids = [.. found.Select(diagnostic => diagnostic.Id)];
        await Assert.That(string.Join(",", ids)).IsEqualTo("CUSHTY021,CUSHTY021").Because(string.Join("\n", found));
    }

    // CushtyUI's own words ship in the languages the app does, and only those: an English app carries none of French's.
    [Test]
    public async Task CushtyWordsComeInTheLanguagesTheAppShips()
    {
        (Compilation french, ImmutableArray<Diagnostic> found) =
            Run(Probe, components: true, ("Strings/en.txt", English), ("Strings/fr.txt", French));
        await Assert.That(found).IsEmpty().Because(string.Join("\n", found));
        string written = string.Join("\n", french.SyntaxTrees.Select(tree => tree.ToString()));
        await Assert.That(written).Contains("CushtyWords.Book.Add").And.Contains("\"Annuler\"");

        (Compilation english, _) = Run(Probe, components: true, ("Strings/en.txt", English));
        written = string.Join("\n", english.SyntaxTrees.Select(tree => tree.ToString()));
        await Assert.That(written).DoesNotContain("Annuler").And.DoesNotContain("LanguageCulture");

        // The app's own word for one of CushtyUI's, in its source language.
        (Compilation changed, found) = Run(
            Probe, components: true, ("Strings/en.txt", English + "\nCushtyUI.Cancel = Leave it"));
        await Assert.That(found).IsEmpty().Because(string.Join("\n", found));
        written = string.Join("\n", changed.SyntaxTrees.Select(tree => tree.ToString()));
        await Assert.That(written).Contains("\"Leave it\"");
    }

    [Test]
    public async Task EachMistakeIsFoundAtItsLine()
    {
        const string Wrong = """
            Save = Enregistrer
            RemoveNoet = Supprimer {name}
            NewMessages =
                one   {count} nouveau message
                other {count} nouveaux messages
            Due = À rendre le {daet}
            """;
        const string Polish = """
            NewMessages =
                one   {count} nowa wiadomość
                other {count} nowych wiadomości
            Files =
                one {count} plik
            """;
        const string Bad = """
            Save
            Count(int count, Thing thing) = {count}
            """;
        (_, ImmutableArray<Diagnostic> found) = Run(
            "",
            ("Strings/en.txt", English + "\nCount(int count, Thing thing) = x\nFiles(int count) =\n  one a\n  other b"),
            ("Strings/fr.txt", Wrong),
            ("Strings/pl.txt", Polish),
            ("Strings/de.txt", Bad));
        string[] lines = [.. found.Select(diagnostic =>
            $"{diagnostic.Id} {Path.GetFileName(diagnostic.Location.GetLineSpan().Path)}:"
            + $"{diagnostic.Location.GetLineSpan().StartLinePosition.Line + 1} {diagnostic.GetMessage()}")];
        string all = string.Join("\n", lines);
        await Assert.That(lines.Any(line => line.StartsWith("CUSHTY017 fr.txt:2", StringComparison.Ordinal)
            && line.Contains("en.txt has no key 'RemoveNoet'; did you mean 'RemoveNote'"))).IsTrue().Because(all);
        await Assert.That(lines.Any(line => line.StartsWith("CUSHTY018 fr.txt:6", StringComparison.Ordinal)
            && line.Contains("did you mean 'date'"))).IsTrue().Because(all);
        await Assert.That(lines.Any(line => line.StartsWith("CUSHTY019 fr.txt:1", StringComparison.Ordinal)
            && line.Contains("RemoveNote"))).IsTrue().Because(all);
        await Assert.That(lines.Any(line => line.StartsWith("CUSHTY020 pl.txt:1", StringComparison.Ordinal)
            && line.Contains("few, many"))).IsTrue().Because(all);
        await Assert.That(lines.Any(line => line.StartsWith("CUSHTY018 pl.txt:4", StringComparison.Ordinal)
            && line.Contains("no 'other' form"))).IsTrue().Because(all);
        await Assert.That(lines.Any(line => line.StartsWith("CUSHTY018 en.txt:", StringComparison.Ordinal)
            && line.Contains("can't be a Thing"))).IsTrue().Because(all);
        await Assert.That(lines.Any(line => line.StartsWith("CUSHTY018 de.txt:1", StringComparison.Ordinal)
            && line.Contains("'Name = words'"))).IsTrue().Because(all);
        await Assert.That(lines.Any(line => line.StartsWith("CUSHTY018 de.txt:2", StringComparison.Ordinal)
            && line.Contains("takes 'Count''s holes from Strings/en.txt"))).IsTrue().Because(all);
        await Assert.That(lines.Any(line => line.Contains("an indented line"))).IsFalse().Because(all);
    }

    [Test]
    public async Task AProjectWithNoStringsGetsNoClass()
    {
        (Compilation compiled, ImmutableArray<Diagnostic> found) = Run("public class Page { }");
        await Assert.That(found).IsEmpty();
        await Assert.That(compiled.SyntaxTrees.Count()).IsEqualTo(1);
    }

    private static System.Reflection.Assembly Load(Compilation compiled)
    {
        using var image = new MemoryStream();
        Microsoft.CodeAnalysis.Emit.EmitResult emitted = compiled.Emit(image);
        if (!emitted.Success)
        {
            throw new InvalidOperationException(string.Join("\n", emitted.Diagnostics));
        }

        return System.Reflection.Assembly.Load(image.ToArray());
    }

    // Equals is a natural key for a button that says =. The property hid object's Equals: a warning in made code.
    [Test]
    public async Task AKeyNamedAsAMemberOfObjectBuildsClean()
    {
        const string Words = """
            Equals = Equals
            ToString = To text
            GetType(int count) = {count} types
            """;
        const string Page = """
            namespace App;
            public static class Page
            {
                public static string All => Strings.Equals + Strings.ToString + Strings.GetType(2).ToString();
            }
            """;
        (Compilation compiled, ImmutableArray<Diagnostic> found) = Run(Page, ("Strings/en.txt", Words));
        ImmutableArray<Diagnostic> wrong =
            [.. compiled.GetDiagnostics().Where(diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning)];
        await Assert.That(found.Length + wrong.Length).IsEqualTo(0)
            .Because(string.Join("\n", found.Concat(wrong)));
    }

    private static (Compilation Compiled, ImmutableArray<Diagnostic> Found) Run(
        string source, params (string Path, string Content)[] files) =>
        Run(source, pseudo: false, components: false, files);

    private static (Compilation Compiled, ImmutableArray<Diagnostic> Found) Run(
        string source, bool pseudo, params (string Path, string Content)[] files) =>
        Run(source, pseudo, components: false, files);

    private static (Compilation Compiled, ImmutableArray<Diagnostic> Found) Run(
        string source,
        bool components,
        (string Path, string Content) first,
        params (string Path, string Content)[] files) =>
        Run(source, pseudo: false, components, [first, .. files]);

    // The app's source and Strings files through the generator: with pseudo, as a debug build; with components,
    // referencing CushtyUI.Components, whose CushtyWords the app's languages add to.
    private static (Compilation Compiled, ImmutableArray<Diagnostic> Found) Run(
        string source, bool pseudo, bool components, (string Path, string Content)[] files)
    {
        string[] platform = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator);
        List<MetadataReference> references =
        [
            .. platform
                .Where(path => Path.GetFileName(path).StartsWith("System.", StringComparison.Ordinal)
                    || Path.GetFileName(path) is "netstandard.dll" or "mscorlib.dll")
                .Select(path => MetadataReference.CreateFromFile(path)),
            MetadataReference.CreateFromFile(typeof(Ui<>).Assembly.Location),
        ];
        if (components)
        {
            references.Add(MetadataReference.CreateFromFile(typeof(UiComponents).Assembly.Location));
            references.Add(MetadataReference.CreateFromFile(typeof(ColorF).Assembly.Location));
        }

        var options = new CSharpParseOptions(LanguageVersion.Preview);
        var compilation = CSharpCompilation.Create(
            "App",
            [CSharpSyntaxTree.ParseText(source, options)],
            references,
            new CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        AdditionalText[] texts = [.. files.Select(file => new MemoryText(file.Path, file.Content))];
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            [new StringsGenerator().AsSourceGenerator()],
            texts,
            options,
            new Options(texts, pseudo));
        driver.RunGeneratorsAndUpdateCompilation(
            compilation, out Compilation compiled, out ImmutableArray<Diagnostic> found);
        ImmutableArray<Diagnostic> errors =
        [
            .. compiled.GetDiagnostics().Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error),
        ];
        return (compiled, found.AddRange(errors));
    }

    private sealed class MemoryText(string path, string content) : AdditionalText
    {
        public override string Path { get; } = path;

        public override SourceText GetText(CancellationToken cancellationToken = default) => SourceText.From(content);
    }

    // The build's: each Strings file marked as one.
    private sealed class Options(AdditionalText[] texts, bool pseudo) : AnalyzerConfigOptionsProvider
    {
        public override AnalyzerConfigOptions GlobalOptions { get; } =
            new Values(pseudo ? new() { ["build_property.CushtyPseudoLanguages"] = "true" } : []);

        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => new Values([]);

        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) =>
            new Values(texts.Contains(textFile)
                ? new() { ["build_metadata.AdditionalFiles.CushtyStrings"] = "Strings" }
                : []);
    }

    private sealed class Values(Dictionary<string, string> values) : AnalyzerConfigOptions
    {
        public override bool TryGetValue(
            string key, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out string? value) =>
            values.TryGetValue(key, out value);
    }
}
