using System.Collections.Immutable;
using GpuCs.Analyzers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace GpuCs.Analyzers.Tests;

// Each rule on a page written wrong, found at the lines marked "// GPUCS00n", and the same page written right with
// nothing found. The pages compile against gpu-cs itself, so a renamed call breaks the test rather than the rule.
public class UiAnalyzerTests
{
    private const string Header = """
        using System;
        using GpuCs;
        using GpuCs.UI;
        using GpuCs.Imaging;
        public struct M { }
        public class Page
        {
            private static readonly string[] Names = ["Ada", "Grace", "Edsger"];
            private static readonly VectorPath Gear = VectorPath.Parse("M0 0h24v24H0z");
            private static readonly ColorF Series = ColorF.FromRgb(0x4F8CFF);
            private int _count;
            private bool _busy;
            private string _word = "teh";
            public void Render(Ui<M> ui)
            {
                Theme t = ui.Theme;
        """;

    private const string Footer = """
            }
        }
        """;

    private static async Task<List<(string Id, int Line)>> Analyze(string body, string helpers = "")
    {
        ImmutableArray<Diagnostic> found = await Diagnostics(body, helpers);
        int first = Header.Split('\n').Length + 1; // the body's first line, 1-based
        foreach (Diagnostic diagnostic in found)
        {
            int line = diagnostic.Location.GetLineSpan().StartLinePosition.Line + 2 - first;
            Console.WriteLine($"{diagnostic.Id} at body line {line}: {diagnostic.GetMessage()}");
        }

        return [.. found
            .Select(diagnostic => (diagnostic.Id, diagnostic.Location.GetLineSpan().StartLinePosition.Line + 2 - first))
            .OrderBy(x => x.Item2)
            .ThenBy(x => x.Id)];
    }

    private static Task<ImmutableArray<Diagnostic>> Diagnostics(string body, string helpers = "") =>
        Compile(body, helpers).WithAnalyzers([new UiAnalyzer()]).GetAnalyzerDiagnosticsAsync();

    private static CSharpCompilation Compile(string body, string helpers = "")
    {
        string source = Header + "\n" + body + "\n" + Footer.TrimEnd().TrimEnd('}') + helpers + "\n}\n";
        string[] tpa = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator);
        var refs = tpa
            .Where(path => Path.GetFileName(path).StartsWith("System.", StringComparison.Ordinal)
                || Path.GetFileName(path) is "netstandard.dll" or "mscorlib.dll")
            .Select(path => MetadataReference.CreateFromFile(path))
            .ToList();
        refs.Add(MetadataReference.CreateFromFile(typeof(GpuCs.ColorF).Assembly.Location));
        refs.Add(MetadataReference.CreateFromFile(typeof(GpuCs.UI.Ui<>).Assembly.Location));
        refs.Add(MetadataReference.CreateFromFile(typeof(GpuCs.UI.UiComponents).Assembly.Location));
        var options = new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary,
            nullableContextOptions: NullableContextOptions.Enable,
            specificDiagnosticOptions: new Dictionary<string, ReportDiagnostic>
            {
                ["GPUCS002"] = ReportDiagnostic.Warn,
            });
        var compilation = CSharpCompilation.Create("Page",
            [CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Preview))], refs, options);
        ImmutableArray<Diagnostic> errors =
            [.. compilation.GetDiagnostics().Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)];
        if (errors.Length > 0)
        {
            throw new InvalidOperationException("The page doesn't compile:\n" + string.Join("\n", errors));
        }

        return compilation;
    }

    // The lines of the body marked "// GPUCS00n", 1-based.
    private static List<(string Id, int Line)> Marked(string body) =>
        [.. body.Split('\n')
            .Select((text, index) => (text, index))
            .Where(x => x.text.Contains("// GPUCS", StringComparison.Ordinal))
            .Select(x => (x.text[(x.text.IndexOf("// GPUCS", StringComparison.Ordinal) + 3)..].Trim(), x.index + 1))
            .OrderBy(x => x.Item2)
            .ThenBy(x => x.Item1)];

    private static async Task Check(string body, string helpers = "")
    {
        List<(string Id, int Line)> found = await Analyze(body, helpers);
        await Assert.That(string.Join(", ", found)).IsEqualTo(string.Join(", ", Marked(body)));
    }

    [Test]
    public Task AStringBuiltEachRenderIsFound() => Check("""
        ui.Text($"{_count} items").Id(1);
        ui.Text(_busy ? "Saving" : $"{_count} saved").Id(2); // GPUCS001
        ui.Box().Id(3).Label($"Item {_count}"); // GPUCS001
        ui.MenuItem($"Add {_word} to the dictionary", default).Id(4); // GPUCS001
        ui.MenuItem(ui.Format($"Add {_word} to the dictionary"), default).Id(5);
        ui.Box().Id(6).Label("Plain");
        const string Name = "Ada";
        ui.Box().Id(7).Label($"Hello {Name}");
        if (_busy) ui.Text("Saving").Id(8); else ui.Text($"{_count} saved").Id(8);
        ui.Text($"{_count.ToString("N0")} items").Id(9); // GPUCS001
        ui.Text($"{_count.ToString()} items").Id(10); // GPUCS001
        ui.Text(System.Globalization.CultureInfo.InvariantCulture, $"{_count:N0} items").Id(11);
        ui.Text($"{_word.Length} letters").Id(12);
        ui.Text("Total: " + _count).Id(13); // GPUCS001
        ui.Box().Id(14).Label("Hello " + _word + "!"); // GPUCS001
        ui.Text("Ada" + " Lovelace").Id(15);
        ui.Text(_busy ? "Saving" : "Saved " + _word).Id(16); // GPUCS001
        ui.Box().Id(17).Label(ui.Format($"Remove {_word}"));
        """);

    // A name per row, "Remove Ada", is formatted into the render's text: the rule says how, not to keep a field per
    // row.
    [Test]
    public async Task ALabelBuiltEachRenderSaysUiFormat()
    {
        ImmutableArray<Diagnostic> found = await Diagnostics("""ui.Box().Id(1).Label($"Remove {_word}");""");
        await Assert.That(found.Length).IsEqualTo(1);
        await Assert.That(found[0].GetMessage()).Contains("ui.Format($");
    }

    [Test]
    public Task ALiteralColourIsFound() => Check("""
        ui.Box().Id(1).Fill(ColorF.FromRgb(0x14A894)); // GPUCS002
        ui.Text("Hi").Id(2).TextColor(new ColorF(1, 0, 0)); // GPUCS002
        ui.Box().Id(3).Fill(t.Accent).Border(1, t.Border);
        ui.Box().Id(4).Fill(Series);
        ui.Box().Id(5).Shadow(0, 4, 12, new ColorF(0, 0, 0, 0.2f));
        """);

    [Test]
    public Task GrowingFromAFixedPixelIsFound() => Check("""
        using (ui.Row().Id(1).Begin())
        {
            ui.Box().Id(1).Width(1).Grow(); // GPUCS003
            ui.Box().Id(2).Grow().Width(0); // GPUCS003
            ui.Box().Id(3).Share();
            ui.Box().Id(4).Grow().Height(1);
            ui.Box().Id(5).Width(200).Grow();
        }
        using (ui.Column().Id(2).Begin())
        {
            ui.Box().Id(1).Height(1).Grow(); // GPUCS003
            ui.Box().Id(2).Width(1).Grow();
        }
        """);

    [Test]
    public Task AnElementMadeInALoopWithoutAKeyIsFound() => Check("""
        using (ui.Row().Id(1).Begin())
            for (int i = 0; i < Names.Length; i++)
                ui.Text(Names[i]); // GPUCS004
        using (ui.Row().Id(2).Begin())
            foreach (string n in Names)
                using (ui.Column().Begin()) // GPUCS004
                    ui.Text(n);
        using (ui.Row().Id(3).Begin())
            for (int i = 0; i < Names.Length; i++)
            {
                ui.Text(Names[i]).Id(i);
                using (ui.Column().Id(Names[i]).Begin())
                    ui.Text("inside a keyed parent");
                Element<M> e = ui.Box();
                e.Id(i + 10);
                ui.Text(Names[i], id: i + 20);
                using (ui.Column(id: i + 30))
                    ui.Text("an id as a named argument");
                ui.Text(Names[i]).Bold(); // GPUCS004
            }
        ui.Text("not in a loop");
        var table = new TableState();
        using (var rows = ui.Table(table, 3, default).Id(4).Begin())
            for (int r = rows.First; r < rows.End; r++)
                using (ui.TableRow(table, r).Begin())
                    ui.Text("a [SetsId] call gives itself an id").Id(1);
        """);

    [Test]
    public Task AnIconOnlyButtonWithNoNameIsFound() => Check("""
        using (ui.Box().Id(1).OnClick(default).Begin()) // GPUCS005
            ui.Icon(Gear).Id(1);
        using (ui.Box().Id(2).OnClick(default).Label("Settings").Tooltip("Settings").Begin())
            ui.Icon(Gear).Id(1);
        using (ui.Box().Id(3).OnClick(default).Begin())
        {
            ui.Icon(Gear).Id(1);
            ui.Text("Settings").Id(2);
        }
        ui.Button("", default).Id(4); // GPUCS005
        ui.Button("", default).Id(5).Label("Close");
        ui.Button("Save", default).Id(6);
        using (ui.Row(id: 7).OnClick(default)) // GPUCS005
            ui.Icon(Gear).Id(1);
        using (ui.Row(id: 8, label: "Settings").OnClick(default))
            ui.Icon(Gear).Id(1);
        ui.Button("", default, id: 9); // GPUCS005
        ui.Button("", default, id: 10).Tooltip("Close");
        ui.Button(Gear, default, id: 11); // GPUCS005
        ui.Button(Gear, default, id: 12, label: "Settings");
        """);

    // A lambda capturing a local makes its closure where the local's scope starts, every render, even when the line
    // that makes the lambda doesn't run (a composer page, 24 B a render); one capturing the page makes a
    // new delegate each time it runs (List.Find in Render, 936 B a render). One capturing nothing is made once.
    [Test]
    public Task ALambdaThatAllocatesEachRenderIsFound() => Check("""
        var names = new System.Collections.Generic.List<string>(Names);
        string found = names.Find(n => n == _word) ?? ""; // GPUCS007
        int limit = _count;
        if (_busy)
        {
            bool longer = names.Exists(n => n.Length > limit); // GPUCS007
        }
        bool shorter = names.Exists(static n => n.Length < 3);
        bool empty = names.Exists(n => n.Length == 0);
        bool dark = names.Exists(n => t.Background.R > 0.5f); // GPUCS007
        bool any = names.Exists(n => names.Count > 1 && names.Exists(m => m == n)); // GPUCS007
        """);

    // A Box is IDisposable as every element is, so a using round one compiles, but it never opened: its children go
    // in its parent and the run-time error named the parent.
    [Test]
    public Task AUsingRoundAnElementThatDoesntOpenIsFound() => Check("""
        using (ui.Box(id: 1).Padding(8)) // GPUCS008
            ui.Text("in the parent, not the box").Id(1);
        using (ui.Box().Id(2).Fill(t.Surface)) // GPUCS008
            ui.Text("nor here").Id(1);
        using (ui.Row(id: 3).Padding(8))
            ui.Text("in the row").Id(1);
        using (ui.Card(id: 4).Fill(t.Surface))
            ui.Text("in the card").Id(1);
        using (ui.BannerWithContent(NoticeKind.Info, id: 7))
            ui.Text("in the banner").Id(1);
        using (ui.Box().Id(5).Begin())
            ui.Text("opened by Begin").Id(1);
        using (Panel(ui))
            ui.Text("a helper of the page's own may return its element open").Id(1);
        using (var panel = ui.Box()) // GPUCS008
            ui.Text("a named resource needs a scope too").Id(1);
        """, helpers: """
        private static Element<M> Panel(Ui<M> ui) => ui.Column(id: 6);
        """);

    [Test]
    [Arguments("using (ui.Box().Padding(8))", "using (ui.Column().Padding(8))")]
    [Arguments("using (ui.Box() /* panel */)", "using (ui.Column() /* panel */)")]
    [Arguments("using (ui.Box(id: 7).Direction(Axis.Row))", "using (ui.Column(id: 7).Direction(Axis.Row))")]
    [Arguments("using (ui.Banner(NoticeKind.Info, text: \"Notice\"))", null)]
    [Arguments("using (ui.Text(\"Standalone\"))", null)]
    [Arguments("using (var panel = ui.Box())", "using (var panel = ui.Column())")]
    [Arguments("using var panel = ui.Box();", "using var panel = ui.Column();")]
    public async Task TheScopeQuickFixReplacesOnlyTheBoxBuilder(string statement, string? replacement)
    {
        CSharpCompilation compilation = Compile(statement + "\n{ ui.Text(\"Child\"); }");
        SyntaxTree source = compilation.SyntaxTrees.Single();
        using var workspace = new AdhocWorkspace();
        Project project = workspace.AddProject(ProjectInfo.Create(
            ProjectId.CreateNewId(), VersionStamp.Create(), "Page", "Page", LanguageNames.CSharp,
            compilationOptions: compilation.Options, parseOptions: source.Options,
            metadataReferences: compilation.References));
        Document document = workspace.AddDocument(project.Id, "Page.cs", source.GetText());
        Compilation before = (await document.Project.GetCompilationAsync())!;
        ImmutableArray<Diagnostic> diagnostics = await before.WithAnalyzers([new UiAnalyzer()])
            .GetAnalyzerDiagnosticsAsync();
        Diagnostic missingScope = diagnostics.Single(diagnostic => diagnostic.Id == UiAnalyzer.UsingDoesntOpen.Id);
        var fixes = new List<CodeAction>();
        var context = new CodeFixContext(document, missingScope, (fix, _) => fixes.Add(fix), CancellationToken.None);
        await new ChildScopeCodeFix().RegisterCodeFixesAsync(context);

        if (replacement == null)
        {
            await Assert.That(fixes).IsEmpty();
            return;
        }

        CodeAction action = fixes.Single();
        ImmutableArray<CodeActionOperation> operations = await action.GetOperationsAsync(CancellationToken.None);
        Document fixedDocument = operations.OfType<ApplyChangesOperation>().Single().ChangedSolution
            .GetDocument(document.Id)!;
        string text = (await fixedDocument.GetTextAsync()).ToString();
        await Assert.That(text).Contains(replacement + "\n{ ui.Text(\"Child\"); }");
        Compilation after = (await fixedDocument.Project.GetCompilationAsync())!;
        await Assert.That(after.GetDiagnostics().Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error))
            .IsEmpty();
        await Assert.That(await after.WithAnalyzers([new UiAnalyzer()]).GetAnalyzerDiagnosticsAsync()).IsEmpty();
    }

    // GPUCS009: a container that opens, made as a statement of its own. Nothing closes it, so everything after it
    // went in it, and the frame ended with the run-time error "Unbalanced Begin()/Dispose()".
    [Test]
    public Task AContainerOpenedWithoutAUsingIsFound() => Check("""
        ui.Row(id: 1).Gap(8); // GPUCS009
        ui.Card(id: 2).Fill(t.Surface); // GPUCS009
        ui.Box().Id(3).Begin(); // GPUCS009
        ui.BannerWithContent(NoticeKind.Info, id: 9); // GPUCS009
        ui.Text("a leaf opens nothing").Id(4);
        ui.Box(id: 5).Padding(8);
        using (ui.Column(id: 6))
            ui.Text("closed by its using").Id(1);
        Element<M> open = ui.Row(id: 7);
        open.Dispose();
        Panel(ui).Dispose();
        """, helpers: """
        private static Element<M> Panel(Ui<M> ui) => ui.Column(id: 8);
        """);

    // GPUCS010: an if holding one setter on an element kept in a local. Each setter taking nothing takes a bool too,
    // and each taking a value takes it as nullable, doing nothing for false or null: an app port had ten such ifs.
    // Wrap(false) on a paragraph says something of its own, so an if round Wrap() is left alone.
    [Test]
    public Task ASettingThatCanStayInTheChainIsFound() => Check("""
        ColorF? tint = _busy ? t.Accent : null;
        Element<M> row = ui.Box(id: 1).Padding(8);
        if (_busy) // GPUCS010
        {
            row.Center();
        }

        if (tint.HasValue) // GPUCS010
        {
            row.Fill(tint.Value);
        }

        if (tint != null) // GPUCS010
        {
            row.TextColor(tint.Value);
        }

        if (_busy)
        {
            row.Fill(t.Accent);
        }

        if (_busy)
        {
            row.Center();
        }
        else
        {
            row.Clip();
        }

        if (_busy)
        {
            row.Center();
            row.Clip();
        }

        if (_busy)
        {
            row.Opacity(0.5f);
        }

        if (_busy)
        {
            row.Wrap();
        }

        if (_busy) // GPUCS010
        {
            row.Disabled();
        }

        // A property is read twice by the if and once by the chain: it may do something each time, so it stays.
        if (NextTint.HasValue)
        {
            row.Fill(NextTint.Value);
        }

        // A field reached through a call: the if calls it twice and the chain once.
        if (NextPalette().Tint.HasValue)
        {
            row.Fill(NextPalette().Tint.Value);
        }

        // A field reached through fields only reads the same either way.
        if (_palette.Tint.HasValue) // GPUCS010
        {
            row.Fill(_palette.Tint.Value);
        }

        ui.Box(id: 2).Center(_busy).Fill(tint);
        """, helpers: """
        private static ColorF? NextTint => null;
        private sealed class Palette { public ColorF? Tint; }
        private readonly Palette _palette = new();
        private static Palette NextPalette() => new();
        """);

    [Test]
    public async Task UiViewChecksRunWithoutUiPrefix()
    {
        ImmutableArray<Diagnostic> found = await Diagnostics("", helpers: """
            private sealed class SampleView : UiView<M>
            {
                private int _count;

                protected override void Render()
                {
                    using (Column().Gap(8))
                    {
                        for (int i = 0; i < 3; i++)
                        {
                            Text("item");
                        }

                        using (Box())
                        {
                        }

                        Row().Gap(4);
                        Text($"{_count} items");
                        using (Row(id: 1).Gap(4))
                        {
                            Text("ok");
                        }
                    }
                }
            }
            """);

        string[] ids = [.. found.Select(diagnostic => diagnostic.Id).Order()];
        await Assert.That(ids).IsEquivalentTo(["GPUCS004", "GPUCS008", "GPUCS009"]);
    }
}
