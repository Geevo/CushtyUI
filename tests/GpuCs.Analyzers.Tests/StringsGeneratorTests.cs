using System.Collections.Immutable;
using GpuCs.Analyzers;
using GpuCs.UI;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace GpuCs.Analyzers.Tests;

// The Strings folder made into a class: compiled with the generator and called, in English and after the language
// is set, and each GPUCS017 to 020 found at its file and line. The language is the process's, so these run alone.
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
        await Assert.That(Call("Due")).IsEqualTo("Report : à rendre le 9 Mar");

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
        await Assert.That(lines.Any(line => line.StartsWith("GPUCS017 fr.txt:2", StringComparison.Ordinal)
            && line.Contains("en.txt has no key 'RemoveNoet'; did you mean 'RemoveNote'"))).IsTrue().Because(all);
        await Assert.That(lines.Any(line => line.StartsWith("GPUCS018 fr.txt:6", StringComparison.Ordinal)
            && line.Contains("did you mean 'date'"))).IsTrue().Because(all);
        await Assert.That(lines.Any(line => line.StartsWith("GPUCS019 fr.txt:1", StringComparison.Ordinal)
            && line.Contains("RemoveNote"))).IsTrue().Because(all);
        await Assert.That(lines.Any(line => line.StartsWith("GPUCS020 pl.txt:1", StringComparison.Ordinal)
            && line.Contains("few, many"))).IsTrue().Because(all);
        await Assert.That(lines.Any(line => line.StartsWith("GPUCS018 pl.txt:4", StringComparison.Ordinal)
            && line.Contains("no 'other' form"))).IsTrue().Because(all);
        await Assert.That(lines.Any(line => line.StartsWith("GPUCS018 en.txt:", StringComparison.Ordinal)
            && line.Contains("can't be a Thing"))).IsTrue().Because(all);
        await Assert.That(lines.Any(line => line.StartsWith("GPUCS018 de.txt:1", StringComparison.Ordinal)
            && line.Contains("'Name = words'"))).IsTrue().Because(all);
        await Assert.That(lines.Any(line => line.StartsWith("GPUCS018 de.txt:2", StringComparison.Ordinal)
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

    private static (Compilation Compiled, ImmutableArray<Diagnostic> Found) Run(
        string source, params (string Path, string Content)[] files)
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
            new Options(texts));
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
    private sealed class Options(AdditionalText[] texts) : AnalyzerConfigOptionsProvider
    {
        public override AnalyzerConfigOptions GlobalOptions { get; } =
            new Values([]);

        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => new Values([]);

        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) =>
            new Values(texts.Contains(textFile)
                ? new() { ["build_metadata.AdditionalFiles.GpuCsStrings"] = "Strings" }
                : []);
    }

    private sealed class Values(Dictionary<string, string> values) : AnalyzerConfigOptions
    {
        public override bool TryGetValue(
            string key, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out string? value) =>
            values.TryGetValue(key, out value);
    }
}
