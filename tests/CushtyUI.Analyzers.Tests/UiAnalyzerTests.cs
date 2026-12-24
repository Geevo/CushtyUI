using System.Collections.Immutable;
using CushtyUI.Analyzers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace CushtyUI.Analyzers.Tests;

// Each rule on a page written wrong, found at the lines marked "// CUSHTY00n", and the same page written right with
// nothing found. The pages compile against CushtyUI itself, so a renamed call breaks the test rather than the rule.
public class UiAnalyzerTests
{
    private const string Header = """
        using System;
        using CushtyUI;
        using CushtyUI;
        using CushtyUI.Imaging;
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
        CSharpCompilation compilation = Build(body, helpers);
        ImmutableArray<Diagnostic> errors =
            [.. compilation.GetDiagnostics().Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)];
        if (errors.Length > 0)
        {
            throw new InvalidOperationException("The page doesn't compile:\n" + string.Join("\n", errors));
        }

        return compilation;
    }

    // The page's errors from the compiler, at 1-based body lines.
    private static List<(string Id, int Line)> Errors(string body, string helpers = "")
    {
        int first = Header.Split('\n').Length + 1;
        return [.. Build(body, helpers).GetDiagnostics()
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
            .Select(diagnostic => (diagnostic.Id, diagnostic.Location.GetLineSpan().StartLinePosition.Line + 2 - first))
            .OrderBy(x => x.Item2)];
    }

    private static CSharpCompilation Build(string body, string helpers)
    {
        string source = Header + "\n" + body + "\n" + Footer.TrimEnd().TrimEnd('}') + helpers + "\n}\n";
        string[] tpa = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator);
        var refs = tpa
            .Where(path => Path.GetFileName(path).StartsWith("System.", StringComparison.Ordinal)
                || Path.GetFileName(path) is "netstandard.dll" or "mscorlib.dll")
            .Select(path => MetadataReference.CreateFromFile(path))
            .ToList();
        refs.Add(MetadataReference.CreateFromFile(typeof(CushtyUI.ColorF).Assembly.Location));
        refs.Add(MetadataReference.CreateFromFile(typeof(CushtyUI.Ui<>).Assembly.Location));
        refs.Add(MetadataReference.CreateFromFile(typeof(CushtyUI.UiComponents).Assembly.Location));
        var options = new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary,
            nullableContextOptions: NullableContextOptions.Enable,
            specificDiagnosticOptions: new Dictionary<string, ReportDiagnostic>
            {
                ["CUSHTY002"] = ReportDiagnostic.Warn,
            });
        return CSharpCompilation.Create("Page",
            [CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Preview))], refs, options);
    }

    // The lines of the body marked "// CUSHTY00n", 1-based.
    private static List<(string Id, int Line)> Marked(string body) =>
        [.. body.Split('\n')
            .Select((text, index) => (text, index))
            .Where(x => x.text.Contains("// CUSHTY", StringComparison.Ordinal))
            .Select(x => (x.text[(x.text.IndexOf("// CUSHTY", StringComparison.Ordinal) + 3)..].Trim(), x.index + 1))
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
        ui.Text(_busy ? "Saving" : $"{_count} saved").Id(2); // CUSHTY001
        ui.Box().Id(3).Label($"Item {_count}");
        ui.MessageBox($"Remove {_word}?", "It goes for good.", default).Id(4); // CUSHTY001
        ui.MenuItem($"Add {_word} to the dictionary", default).Id(5);
        ui.Box().Id(6).Label("Plain");
        const string Name = "Ada";
        ui.Box().Id(7).Label($"Hello {Name}");
        if (_busy) ui.Text("Saving").Id(8); else ui.Text($"{_count} saved").Id(8);
        ui.Text($"{_count.ToString("N0")} items").Id(9); // CUSHTY001
        ui.Text($"{_count.ToString()} items").Id(10); // CUSHTY001
        ui.Text(System.Globalization.CultureInfo.InvariantCulture, $"{_count:N0} items").Id(11);
        ui.Text($"{_word.Length} letters").Id(12);
        ui.Text("Total: " + _count).Id(13); // CUSHTY001
        ui.Box().Id(14).Label("Hello " + _word + "!"); // CUSHTY001
        ui.Text("Ada" + " Lovelace").Id(15);
        ui.Text(_busy ? "Saving" : "Saved " + _word).Id(16); // CUSHTY001
        ui.Box().Id(17).Label(ui.Format($"Remove {_word}"));
        """);

    // A call that formats a string, passed straight to the UI: a new string each render, where the $"..." the UI
    // takes formats into the render's own text. A string's own ToString and an enum's are kept strings, and pass.
    [Test]
    public Task AStringFormattedByACallIsFound() => Check("""
        ui.Text(FormattableString.Invariant($"{_count}%")).Id(1); // CUSHTY001
        ui.Text(string.Format("{0} items", _count)).Id(2); // CUSHTY001
        ui.Text(_count.ToString()).Id(3); // CUSHTY001
        ui.Box().Id(4).Label(_count.ToString("N0")); // CUSHTY001
        ui.Text(_busy ? "None" : _count.ToString()).Id(5); // CUSHTY001
        ui.Text(string.Concat("a", _word)).Id(6); // CUSHTY001
        ui.Text(_word.ToString()).Id(7);
        ui.Text(DayOfWeek.Monday.ToString()).Id(8);
        ui.Text(string.Join(", ", Names)).Id(9); // CUSHTY001
        ui.Text($"{_count}%").Id(10);
        string kept = _count.ToString();
        """);

    // A hole the handler can't format into the render's text calls the value's ToString: the one the compiler
    // writes for a record, a tuple's and an anonymous type's build a string each time (a record's, 272 B a hole a
    // render), and a struct without its own is boxed. Numbers, dates, enums, bool, char and strings format with
    // nothing made; a class's or a record's own ToString may return a kept string (a Uri's does), and an object, an
    // interface or a T may hold a number, so they pass.
    [Test]
    public Task AHoleWhoseValueMakesAStringIsFound() => Check("""
        var point = new Point(1, 2);
        ui.Text($"At {point}").Id(1); // CUSHTY001
        ui.Text($"At {point.X}, {point.Y}").Id(2);
        ui.Text($"{DateTime.Now:t} {DayOfWeek.Monday} {_busy} {'x'} {_word} {Guid.Empty}").Id(3);
        ui.Text($"{(int?)_count} {(object)_count} {(IFormattable)1.5}").Id(4);
        ui.Text($"{new Uri("https://a/")} {_word.AsSpan(0, 1)}").Id(5);
        ui.Text($"{(_count, 2)}").Id(6); // CUSHTY001
        ui.Text($"{new Size()} {new Named()}").Id(7); // CUSHTY001
        ui.Text($"{new { A = 1 }}").Id(8); // CUSHTY001
        ui.Text($"{new Cell(1)}").Id(9); // CUSHTY001
        ui.Text($"{new Tag("a")} {new Spot(1)} {new Derived(1, 2)}").Id(10);
        """, helpers: """
        public record Point(int X, int Y);
        public readonly record struct Cell(int X);
        public record Tag(string Name) { public override string ToString() => Name; }
        public record struct Spot(int X) { public override readonly string ToString() => "spot"; }
        public record Base(int A) { public sealed override string ToString() => "base"; }
        public record Derived(int A, int B) : Base(A);
        public struct Size { public int Width; }
        public struct Named { public override string ToString() => "named"; }
        """);

    // A name per row, "Remove Ada", is formatted into the render's text by label: $"..." as by .Label($"..."); one
    // chosen between two in a ?: is a string first, and the rule says to chain the choice.
    [Test]
    public async Task ALabelBuiltEachRenderSaysToChainIt()
    {
        ImmutableArray<Diagnostic> found = await Diagnostics("""
            ui.Box(label: $"Remove {_word}").Id(1);
            ui.Box().Id(2).Label($"Remove {_word}");
            ui.Box(label: _busy ? "Working" : $"Remove {_word}").Id(3);
            ui.Box().Id(4).Label(_busy ? "Working" : ui.Format($"Remove {_word}"));
            """);
        await Assert.That(found.Length).IsEqualTo(1);
        await Assert.That(found[0].GetMessage()).Contains(".Label(busy ?");
    }

    // Each form of code a message suggests compiles, and is found clean: a fix that doesn't build is worse than none.
    // A message changed to suggest another form gets its line here.
    [Test]
    public Task TheCodeTheAdviceSuggestsCompiles() => Check("""
        var culture = System.Globalization.CultureInfo.InvariantCulture;
        ui.Text(culture, $"{_count:C}").Id(1);
        ui.Button(ui.Format(culture, $"{_count:C}"), default).Id(2);
        ui.Button($"{_count}%", default).Id(3);
        ui.Box().Id(4).Label(_busy ? "Working" : ui.Format($"Remove {_word}"));
        if (_busy) ui.Text("Saving").Id(5); else ui.Text($"{_count} saved").Id(5);
        ui.Text($"Total: {_count}").Id(6);
        ui.Box(id: Guid.Empty);
        ui.Button(Gear, default).Id(7).Tooltip("Settings");
        ui.Box(label: "Settings").Id(8);
        """);

    // The culture's form for the call it's in: Text takes it first, any other call a Format of it.
    [Test]
    public async Task TheCultureAdviceNamesAFormTheCallTakes()
    {
        ImmutableArray<Diagnostic> found = await Diagnostics("""
            var culture = System.Globalization.CultureInfo.InvariantCulture;
            ui.Button(_count.ToString("C", culture), default).Id(1);
            ui.Text(_count.ToString("C", culture)).Id(2);
            ui.Button($"{_count.ToString("C", culture)}", default).Id(3);
            """);
        string[] messages = [.. found.OrderBy(diagnostic => diagnostic.Location.SourceSpan.Start)
            .Select(diagnostic => diagnostic.GetMessage())];
        await Assert.That(messages.Length).IsEqualTo(3);
        await Assert.That(messages[0]).Contains("Button(Format(culture, $\"...\"), ...)");
        await Assert.That(messages[1]).Contains("Text(culture, $\"...\")");
        await Assert.That(messages[2]).Contains("Button(Format(culture, $\"...\"), ...)");
    }

    // An id made a string each render, id: key.ToString(): the id is the value itself, a Guid among them.
    [Test]
    public async Task AnIdMadeAStringSaysToPassTheValue()
    {
        ImmutableArray<Diagnostic> found = await Diagnostics("""
            var key = Guid.NewGuid();
            ui.Box(id: key.ToString());
            ui.Box(id: key);
            """);
        await Assert.That(found.Length).IsEqualTo(1);
        await Assert.That(found[0].GetMessage()).Contains("id: row.Id");
    }

    [Test]
    public Task ALiteralColourIsFound() => Check("""
        ui.Box().Id(1).Fill(ColorF.FromRgb(0x14A894)); // CUSHTY002
        ui.Text("Hi").Id(2).TextColor(new ColorF(1, 0, 0)); // CUSHTY002
        ui.Box().Id(3).Fill(t.Accent).Border(1, t.Border);
        ui.Box().Id(4).Fill(Series);
        ui.Box().Id(5).Shadow(0, 4, 12, new ColorF(0, 0, 0, 0.2f));
        """);

    [Test]
    public Task GrowingFromAFixedPixelIsFound() => Check("""
        using (ui.Row().Id(1))
        {
            ui.Box().Id(1).Width(1).Grow(); // CUSHTY003
            ui.Box().Id(2).Grow().Width(0); // CUSHTY003
            ui.Box().Id(3).Share();
            ui.Box().Id(4).Grow().Height(1);
            ui.Box().Id(5).Width(200).Grow();
        }
        using (ui.Column().Id(2))
        {
            ui.Box().Id(1).Height(1).Grow(); // CUSHTY003
            ui.Box().Id(2).Width(1).Grow();
        }
        """);

    [Test]
    public Task AnElementMadeInALoopWithoutAKeyIsFound() => Check("""
        using (ui.Row().Id(1))
            for (int i = 0; i < Names.Length; i++)
                ui.Text(Names[i]); // CUSHTY004
        using (ui.Row().Id(2))
            foreach (string n in Names)
                using (ui.Column()) // CUSHTY004
                    ui.Text(n);
        using (ui.Row().Id(3))
            for (int i = 0; i < Names.Length; i++)
            {
                ui.Text(Names[i]).Id(i);
                using (ui.Column().Id(Names[i]))
                    ui.Text("inside a keyed parent");
                Element<M> e = ui.Box();
                e.Id(i + 10);
                ui.Text(Names[i], id: i + 20);
                using (ui.Column(id: i + 30))
                    ui.Text("an id as a named argument");
                ui.Text(Names[i]).Bold(); // CUSHTY004
            }
        ui.Text("not in a loop");
        var table = new TableState();
        using (Container<M> grid = ui.Table(table, 3, default).Id(4))
        {
            VirtualWindow rows = grid.RowsOnScreen;
            for (int r = rows.First; r < rows.End; r++)
                using (ui.TableRow(table, r))
                    ui.Text("a [SetsId] call gives itself an id").Id(1);
        }
        """);

    [Test]
    public Task AnIconOnlyButtonWithNoNameIsFound() => Check("""
        using (ui.Open(ui.Box().Id(1).OnClick(default))) // CUSHTY005
            ui.Icon(Gear).Id(1);
        using (ui.Open(ui.Box().Id(2).OnClick(default).Label("Settings").Tooltip("Settings")))
            ui.Icon(Gear).Id(1);
        using (ui.Open(ui.Box().Id(3).OnClick(default)))
        {
            ui.Icon(Gear).Id(1);
            ui.Text("Settings").Id(2);
        }
        ui.Button("", default).Id(4); // CUSHTY005
        ui.Button("", default).Id(5).Label("Close");
        ui.Button("Save", default).Id(6);
        using (ui.Row(id: 7).OnClick(default)) // CUSHTY005
            ui.Icon(Gear).Id(1);
        using (ui.Row(id: 8, label: "Settings").OnClick(default))
            ui.Icon(Gear).Id(1);
        ui.Button("", default, id: 9); // CUSHTY005
        ui.Button("", default, id: 10).Tooltip("Close");
        ui.Button(Gear, default, id: 11); // CUSHTY005
        ui.Button(Gear, default, id: 12, label: "Settings");
        ui.Button("", default, id: 13, label: "Close");
        ui.Button(Gear, "Settings", default, id: 14);
        """);

    // A lambda capturing a local makes its closure where the local's scope starts, every render, even when the line
    // that makes the lambda doesn't run (a composer page, 24 B a render); one capturing the page makes a
    // new delegate each time it runs (List.Find in Render, 936 B a render). One capturing nothing is made once.
    [Test]
    public Task ALambdaThatAllocatesEachRenderIsFound() => Check("""
        var names = new System.Collections.Generic.List<string>(Names);
        string found = names.Find(n => n == _word) ?? ""; // CUSHTY007
        int limit = _count;
        if (_busy)
        {
            bool longer = names.Exists(n => n.Length > limit); // CUSHTY007
        }
        bool shorter = names.Exists(static n => n.Length < 3);
        bool empty = names.Exists(n => n.Length == 0);
        bool dark = names.Exists(n => t.Background.R > 0.5f); // CUSHTY007
        bool any = names.Exists(n => names.Count > 1 && names.Exists(m => m == n)); // CUSHTY007
        """);

    // Only a container goes in a using: a Box, a Text or a Banner is an Element, which isn't IDisposable, so a using
    // round one doesn't compile, where it once put the children in the parent and failed at run time.
    [Test]
    public async Task AUsingRoundALeafDoesntCompile()
    {
        List<(string Id, int Line)> errors = Errors("""
            using (ui.Box(id: 1).Pad(8))
                ui.Text("in the parent, not the box").Id(1);
            using (ui.Text("Standalone")) { }
            using (var panel = ui.Box()) { }
            using (ui.Row(id: 3).Pad(8))
                ui.Text("in the row").Id(1);
            using (ui.Card(id: 4).Fill(t.Surface))
                ui.Text("in the card").Id(1);
            using (ui.BannerWithContent(NoticeKind.Info, id: 7))
                ui.Text("in the banner").Id(1);
            using (ui.Open(ui.Box().Id(5)))
                ui.Text("opened by Open").Id(1);
            using (Panel(ui))
                ui.Text("a helper of the page's own returns its container").Id(1);
            """, helpers: """
            private static Container<M> Panel(Ui<M> ui) => ui.Column(id: 6);
            """);
        await Assert.That(string.Join(", ", errors)).IsEqualTo("(CS1674, 1), (CS1674, 3), (CS1674, 4)");
    }

    // CUSHTY009: a container that opens, made as a statement of its own. Nothing closes it, so everything after it
    // went in it, and the frame ended with the run-time error "Unbalanced Open/Dispose".
    [Test]
    public Task AContainerOpenedWithoutAUsingIsFound() => Check("""
        ui.Row(id: 1).Gap(8); // CUSHTY009
        ui.Card(id: 2).Fill(t.Surface); // CUSHTY009
        ui.Open(ui.Box().Id(3)); // CUSHTY009
        ui.BannerWithContent(NoticeKind.Info, id: 9); // CUSHTY009
        ui.Text("a leaf opens nothing").Id(4);
        ui.Box(id: 5).Pad(8);
        using (ui.Column(id: 6))
            ui.Text("closed by its using").Id(1);
        Container<M> open = ui.Row(id: 7);
        open.Pad(8);
        open.Dispose();
        Panel(ui).Dispose();
        """, helpers: """
        private static Container<M> Panel(Ui<M> ui) => ui.Column(id: 8);
        """);

    // The body of a void method written with => is a statement too: it built clean and the page's first render threw.
    [Test]
    public async Task AContainerLeftOpenAsAVoidMethodsBodyIsFound()
    {
        ImmutableArray<Diagnostic> found = await Diagnostics("""
            Bar(ui);
            Panel(ui).Dispose();
            Local();
            void Local() => ui.Card(id: 3).Pad(8);
            """, helpers: """
            private static void Bar(Ui<M> ui) => ui.Row(id: 1).Gap(8);
            private static void Leaf(Ui<M> ui) => ui.Text("a leaf opens nothing").Id(4);
            private static Container<M> Panel(Ui<M> ui) => ui.Column(id: 2);
            """);
        await Assert.That(string.Join(", ", found.Select(diagnostic => diagnostic.Id)))
            .IsEqualTo("CUSHTY009, CUSHTY009");
    }

    // CUSHTY011: state on a page named as one of its calls. In the page the name finds the member, so Table(...) was an
    // error at each call (a non-invocable member, a missing overload) instead of at the name; 28 test apps had one.
    [Test]
    public async Task APageMemberNamedAsACallIsFound()
    {
        ImmutableArray<Diagnostic> found = await Diagnostics("", helpers: """
            private sealed class FilesPage : View<M>
            {
                public readonly TableState Table = new(new TableColumn("Name", 100));
                private bool Menu { get; set; }
                private sealed class Row { }
                private readonly TableState _table = new(new TableColumn("Size", 80));
                public bool Open;
                public int Count;

                protected override void Render()
                {
                }
            }
            """);

        string[] found011 = [.. found
            .Where(diagnostic => diagnostic.Id == "CUSHTY011")
            .Select(diagnostic => diagnostic.GetMessage())
            .Order()];
        await Assert.That(found011.Length).IsEqualTo(3);
        await Assert.That(found011[0]).StartsWith("This field hides the page's Table() call");
        await Assert.That(found011[1]).StartsWith("This property hides the page's Menu() call");
        await Assert.That(found011[2]).StartsWith("This type hides the page's Row() call");
    }

    // CUSHTY013: a page's command taking the window's context, which its bare calls reach; a method that isn't a
    // command, or a command on a class that isn't a page, keeps its parameter.
    [Test]
    public async Task ATextACommandMakesIsNotOneEachRender()
    {
        ImmutableArray<Diagnostic> found = await Diagnostics("", helpers: """
            private sealed class CopyPage : View<M>
            {
                private readonly System.Text.StringBuilder _lines = new();
                private int _count;

                [Command]
                private void Copy()
                {
                    SetClipboard(_lines.ToString());
                    SetClipboard("Rows: " + _count);
                    SetClipboard($"{_count} rows");
                }

                private void Helper() => SetClipboard(_lines.ToString());

                protected override void Render()
                {
                    Text(_lines.ToString());
                }
            }
            """);
        await Assert.That(found.Count(diagnostic => diagnostic.Id == "CUSHTY001")).IsEqualTo(1);
    }

    [Test]
    public async Task ACommandGivenTheContextIsFound()
    {
        ImmutableArray<Diagnostic> found = await Diagnostics("", helpers: """
            private sealed class CopyPage : View<M>
            {
                [Command]
                private void Copy(UiContext ui) { }

                [Command]
                private void Pick(UiContext ui, int row) { }

                [Command]
                private void Save() { }

                private void Helper(UiContext ui) { }

                protected override void Render()
                {
                }
            }

            private sealed class NotAPage
            {
                [Command]
                private void Copy(UiContext ui) { }
            }
            """);

        string[] found013 = [.. found
            .Where(diagnostic => diagnostic.Id == "CUSHTY013")
            .Select(diagnostic => diagnostic.GetMessage())
            .Order()];
        await Assert.That(found013.Length).IsEqualTo(2);
        await Assert.That(found013[0]).StartsWith("Copy takes the window's context");
        await Assert.That(found013[1]).StartsWith("Pick takes the window's context");
    }

    // CUSHTY014: a page's constructor starting async work, which carries on off the app thread; the same call in
    // Started, Task.Run in the constructor, or a constructor of a class that isn't a page, is left alone.
    [Test]
    public async Task AsyncWorkInAPagesConstructorIsFound()
    {
        ImmutableArray<Diagnostic> found = await Diagnostics("", helpers: """
            private sealed class SessionsPage : View<M>
            {
                public SessionsPage()
                {
                    LoadSessions();
                    _ = ConnectAsync();
                    _ = System.Threading.Tasks.Task.Run(static () => { });
                    Count();
                }

                private async void LoadSessions() => await System.Threading.Tasks.Task.Yield();

                private System.Threading.Tasks.Task ConnectAsync() => System.Threading.Tasks.Task.CompletedTask;

                private int Count() => 0;

                protected override void Render()
                {
                    LoadSessions();
                }
            }

            private sealed class NotAPage
            {
                public NotAPage()
                {
                    _ = Connect();
                }

                private async System.Threading.Tasks.Task Connect() => await System.Threading.Tasks.Task.Yield();
            }
            """);

        string[] found014 = [.. found
            .Where(diagnostic => diagnostic.Id == "CUSHTY014")
            .Select(diagnostic => diagnostic.GetMessage())
            .Order()];
        await Assert.That(found014.Length).IsEqualTo(2);
        await Assert.That(found014[0]).StartsWith("ConnectAsync starts async work in the constructor");
        await Assert.That(found014[1]).StartsWith("LoadSessions starts async work in the constructor");
    }

    // CUSHTY015: waiting on a task, which hangs the window when an await inside the task needs the app thread to
    // carry on, as an app's signer store's file write did; in a page or in a class it calls. A task awaited or checked
    // as finished first, one waited on in a lambda (Run's work) or made by Task.Run, and Main are left alone.
    [Test]
    public async Task WaitingOnATaskIsFound()
    {
        ImmutableArray<Diagnostic> found = await Diagnostics("", helpers: """
            private sealed class TrustPage : View<M>
            {
                private System.Threading.Tasks.Task<int> _count = System.Threading.Tasks.Task.FromResult(1);

                private void Trust()
                {
                    WriteAsync().Wait();
                    WriteAsync().GetAwaiter().GetResult();
                    int count = _count.Result;
                    System.Threading.Tasks.Task.WaitAll(WriteAsync());
                    if (_count.IsCompleted)
                    {
                        count += _count.Result;
                    }

                    _ = System.Threading.Tasks.Task.Run(() => WriteAsync().Wait());
                }

                private async System.Threading.Tasks.Task Gather()
                {
                    System.Threading.Tasks.Task<int> first = ReadAsync();
                    await System.Threading.Tasks.Task.WhenAll(first, _count);
                    int sum = first.Result + _count.Result;
                }

                private System.Threading.Tasks.Task WriteAsync() => System.Threading.Tasks.Task.CompletedTask;

                private System.Threading.Tasks.Task<int> ReadAsync() => System.Threading.Tasks.Task.FromResult(1);

                protected override void Render()
                {
                }
            }

            private sealed class SignerStore
            {
                public int Read() => System.Threading.Tasks.Task.FromResult(1).Result;

                public void Save() => System.Threading.Tasks.Task.Run(static () => { }).Wait();

                public bool Flush()
                {
                    System.Threading.Tasks.Task writing = System.Threading.Tasks.Task.Run(static () => { });
                    return writing.Wait(1000);
                }

                public static void Main() => System.Threading.Tasks.Task.Delay(1).Wait();
            }
            """);

        string[] found015 = [.. found
            .Where(diagnostic => diagnostic.Id == "CUSHTY015")
            .Select(diagnostic => diagnostic.GetMessage().Split(" waits on a task")[0])
            .Order(StringComparer.Ordinal)];
        await Assert.That(found015).IsEquivalentTo((string[])
        [
            "System.Threading.Tasks.Task.FromResult(1).Result",
            "System.Threading.Tasks.Task.WaitAll(WriteAsync())",
            "WriteAsync().GetAwaiter().GetResult()",
            "WriteAsync().Wait()",
            "_count.Result",
        ]);
    }

    // CUSHTY022: in an app with a Strings folder, words a person reads passed as they are written. Words with no
    // letters, an id or a format pass; an app with no Strings folder hears nothing (every test above).
    [Test]
    public async Task WordsNotTranslatedAreFoundInAnAppThatTranslates()
    {
        const string Body = """
            ui.Text("Save changes").Id(1); // CUSHTY022
            ui.Box(label: "Close").Id(2); // CUSHTY022
            ui.Text("42 · 7").Id(3);
            ui.Box(id: "close").Id(4);
            """;
        var strings = new Text("Strings/en.txt", "Save = Save");
        var options = new AnalyzerOptions([strings], new StringsOptions(strings));
        ImmutableArray<Diagnostic> found = await Compile(Body)
            .WithAnalyzers([new UiAnalyzer()], options)
            .GetAnalyzerDiagnosticsAsync();
        int first = Header.Split('\n').Length + 1;
        List<(string Id, int Line)> lines = [.. found
            .Select(diagnostic => (diagnostic.Id, diagnostic.Location.GetLineSpan().StartLinePosition.Line + 2 - first))
            .OrderBy(x => x.Item2)];
        await Assert.That(string.Join(", ", lines)).IsEqualTo(string.Join(", ", Marked(Body)));
        await Assert.That(found[0].GetMessage()).Contains("Strings/en.txt").And.Contains("Strings.SaveChanges");
    }

    // CUSHTY023: one sentence made of two keys, which another language may need in another order.
    [Test]
    public Task ASentenceOfTwoKeysIsFound() => Check("""
        ui.Text($"{Strings.New} {Strings.Messages}").Id(1); // CUSHTY023
        ui.Text($"{Strings.New}: {_count}").Id(2);
        """, helpers: """
        private static class Strings
        {
            private static readonly StringBook _book = null!;
            public static string New => "New";
            public static string Messages => "messages";
        }
        """);

    private sealed class Text(string path, string content) : AdditionalText
    {
        public override string Path { get; } = path;

        public override Microsoft.CodeAnalysis.Text.SourceText GetText(CancellationToken cancellationToken = default) =>
            Microsoft.CodeAnalysis.Text.SourceText.From(content);
    }

    private sealed class StringsOptions(AdditionalText strings) : AnalyzerConfigOptionsProvider
    {
        public override AnalyzerConfigOptions GlobalOptions { get; } = new Values([]);

        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => new Values([]);

        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) =>
            new Values(textFile == strings
                ? new() { ["build_metadata.AdditionalFiles.CushtyStrings"] = "Strings" }
                : []);
    }

    private sealed class Values(Dictionary<string, string> values) : AnalyzerConfigOptions
    {
        public override bool TryGetValue(
            string key, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out string? value) =>
            values.TryGetValue(key, out value);
    }

    // CUSHTY016: a window has one content, named after it; a second Content in one render is a Column meant, or a
    // page placed in another's Content.
    [Test]
    public Task ASecondContentIsFound() => Check("""
        using (ui.Content("Inbox"))
        {
            ui.Text("Mail");
        }

        using (ui.Content("Sent")) // CUSHTY016
        {
            ui.Text("Sent mail");
        }
        """);

    // Two that can't both run in one render, a branch each, are a page that shows one or the other, as a view
    // showing its loading state first does: in an if and its else, two cases of a switch, the two sides of a ?:,
    // or one before a return and one after it.
    [Test]
    public Task ContentsInAnIfAndItsElseAreLeft() => Check("""
        if (_busy)
        {
            using (ui.Content("Loading"))
            {
                ui.Text("Loading");
            }
        }
        else
        {
            using (ui.Content("Inbox"))
            {
                ui.Text("Mail");
            }
        }
        """);

    [Test]
    public Task ContentsInTwoCasesOfASwitchAreLeft() => Check("""
        switch (_count)
        {
            case 0:
                using (ui.Content("Empty"))
                {
                    ui.Text("Nothing yet");
                }

                break;
            default:
                using (ui.Content("Items"))
                {
                    ui.Text("Items");
                }

                break;
        }
        """);

    [Test]
    public Task ContentsOnTheTwoSidesOfAConditionalAreLeft() => Check("""
        using (_busy ? ui.Content("Saving") : ui.Content("Saved"))
        {
            ui.Text("Draft");
        }
        """);

    [Test]
    public Task AContentBeforeAReturnAndOneAfterItAreLeft() => Check("""
        if (_word.Length == 0)
        {
            using (ui.Content("Blank"))
            {
                ui.Text("Nothing to show");
            }

            return;
        }

        using (ui.Content("Word"))
        {
            ui.Text(_word);
        }
        """);

    // One that runs whenever another has, or after it on every path, is a second in the same render.
    [Test]
    public Task AContentInABranchAfterOneThatRanIsFound() => Check("""
        using (ui.Content("Inbox"))
        {
            ui.Text("Mail");
        }

        if (_busy)
        {
            using (ui.Content("Busy")) // CUSHTY016
            {
                ui.Text("Busy");
            }
        }
        """);

    [Test]
    public Task AContentAfterABranchThatHadOneIsFound() => Check("""
        if (_busy)
        {
            using (ui.Content("Busy"))
            {
                ui.Text("Busy");
            }
        }

        using (ui.Content("Inbox")) // CUSHTY016
        {
            ui.Text("Mail");
        }
        """);

    // A loop runs it again: one Content in a loop is a second on the second time round.
    [Test]
    public Task AContentInALoopIsFound() => Check("""
        foreach (string name in Names)
        {
            using (ui.Content(name, id: name)) // CUSHTY016
            {
                ui.Text(name);
            }
        }
        """);

    // CUSHTY012: a container kept in an Element local can't go in the using that closes it and has no RowsOnScreen.
    // Passing one where an element is asked for, or returning one after its using, is what the conversion is for.
    [Test]
    public Task AContainerKeptAsAnElementIsFound() => Check("""
        Element<M> list = ui.ListBox().Height(200); // CUSHTY012
        Element<M> leaf = ui.Box().Height(4);
        Element<M> later = leaf;
        later = ui.Row(); // CUSHTY012
        using (Container<M> kept = ui.Column())
        {
            Use(ui.Card());
            Use(kept);
        }

        Element<M> made = Made(ui);
        """, helpers: """
        private static void Use(Element<M> element) { }

        private static Element<M> Made(Ui<M> ui)
        {
            using (Container<M> made = ui.Row())
            {
                return made;
            }
        }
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
        await Assert.That(ids).IsEquivalentTo(["CUSHTY004", "CUSHTY009"]);
    }
}
