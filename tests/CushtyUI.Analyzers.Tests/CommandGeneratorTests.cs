using System.Collections.Immutable;
using CushtyUI.Analyzers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace CushtyUI.Analyzers.Tests;

// [Command] Save() gives the page SaveCommand, Select(Section section) SelectCommand(section) and
// Move(int card, int by) MoveCommand(card, by): compiled with the generator, then called, so a command that builds
// but calls the wrong method, or with the wrong values, fails here.
public class CommandGeneratorTests
{
    private const string Page = """
        using CushtyUI;
        public enum Section { Profile, Security, Preferences }
        public sealed partial class SettingsPage
        {
            public int Saves;
            public Section Shown;
            public double Size;
            public string Word = "";
            [Command] private void Save() => Saves++;
            [Command] private void Select(Section section) => Shown = section;
            [Command] public void Resize(double size) => Size = size;
            [Command] internal void Say(string word) => Word = word;
            [Command] private void Toast(UiContext ui) { }
            [Command] private void Focus(UiContext ui, int row) { }
            public string Moves = "";
            [Command] private void Move(int card, int by) => Moves += $"{card}:{by} ";
            [Command] private void Tag(byte level, int @event) => Moves += $"{level}/{@event} ";
            [Command] private void File(string word, Section section) => Moves += $"{word} in {section} ";
            [Command] private void Note(UiContext ui, Section section, string word) { }
            public Command[] Commands() =>
            [
                SaveCommand, SelectCommand(Section.Preferences), ResizeCommand(13.5), SayCommand("hello"),
                MoveCommand(7, -1), TagCommand(200, -5), FileCommand("draft", Section.Security),
            ];
            public bool SameValuesAreEqual() =>
                MoveCommand(7, -1) == MoveCommand(7, -1) && MoveCommand(7, -1) != MoveCommand(-1, 7)
                && TagCommand(1, 2) == TagCommand(1, 2);
        }
        """;

    [Test]
    public async Task EachMarkedMethodGetsACommandThatCallsIt()
    {
        (Compilation compiled, ImmutableArray<Diagnostic> found) = Run(Page);
        await Assert.That(found).IsEmpty();

        using var image = new MemoryStream();
        var emitted = compiled.Emit(image);
        await Assert.That(emitted.Success).IsTrue().Because(string.Join("\n", emitted.Diagnostics));
        System.Reflection.Assembly assembly = System.Reflection.Assembly.Load(image.ToArray());
        Type type = assembly.GetType("SettingsPage")!;
        object page = Activator.CreateInstance(type)!;
        var commands = (Command[])type.GetMethod("Commands")!.Invoke(page, null)!;
        foreach (Command command in commands)
        {
            command.Invoke(null!, page);
        }

        await Assert.That((int)type.GetField("Saves")!.GetValue(page)!).IsEqualTo(1);
        await Assert.That((int)type.GetField("Shown")!.GetValue(page)!).IsEqualTo(2);
        await Assert.That((double)type.GetField("Size")!.GetValue(page)!).IsEqualTo(13.5);
        await Assert.That((string)type.GetField("Word")!.GetValue(page)!).IsEqualTo("hello");
        await Assert.That((string)type.GetField("Moves")!.GetValue(page)!)
            .IsEqualTo("7:-1 200/-5 draft in Security ");
        await Assert.That((bool)type.GetMethod("SameValuesAreEqual")!.Invoke(page, null)!).IsTrue();
    }

    [Test]
    public async Task ACommandTakesNullWhereItsMethodDoes()
    {
        const string Rooms = """
            using CushtyUI;
            public sealed partial class RoomsPage
            {
                public string? Shown = "Kitchen";
                [Command] private void Show(string? room) => Shown = room;
                [Command] private void Move(UiContext ui, string? room, int by) { }
                public Command[] Commands() => [MoveCommand(null, 1), ShowCommand(null)];
            }
            """;
        (Compilation compiled, ImmutableArray<Diagnostic> found) = Run(Rooms);
        await Assert.That(found).IsEmpty();
        // CS8625, null given to a string, is a warning, and the error an app with warnings as errors sees.
        await Assert.That(string.Join("\n", compiled.GetDiagnostics()
            .Where(diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning))).IsEqualTo("");

        using var image = new MemoryStream();
        compiled.Emit(image);
        Type type = System.Reflection.Assembly.Load(image.ToArray()).GetType("RoomsPage")!;
        object page = Activator.CreateInstance(type)!;
        var commands = (Command[])type.GetMethod("Commands")!.Invoke(page, null)!;
        commands[1].Invoke(null!, page);
        await Assert.That(type.GetField("Shown")!.GetValue(page)).IsNull();
    }

    [Test]
    public async Task ACommandNeedsNoConstructorToRun()
    {
        // A hot reload that adds one runs neither the page's constructor nor its static one.
        const string Counter = """
            using CushtyUI;
            public sealed partial class CounterPage
            {
                [Command] private void Add() { }
                [Command] private void Set(int count) { }
            }
            """;
        (Compilation compiled, _) = Run(Counter);
        INamedTypeSymbol page = compiled.GetTypeByMetadataName("CounterPage")!;
        await Assert.That(page.GetMembers("AddCommand").Length).IsEqualTo(1);
        await Assert.That(page.StaticConstructors.Length).IsEqualTo(0);
    }

    [Test]
    public async Task AMethodThatCantBeACommandIsAnError()
    {
        const string Wrong = """
            using CushtyUI;
            using System.Threading.Tasks;
            public sealed class NotPartial
            {
                [Command] private void Save() { }
            }
            public sealed partial class Page
            {
                [Command] private static void Static() { }
                [Command] private int Returns() => 1;
                [Command] private void Three(int row, int column, int span) { }
                [Command] private void Words(string first, string second) { }
                [Command] private void Wide(long at, int by) { }
                [Command] private async Task Load() => await Task.Yield();
            }
            """;
        (_, ImmutableArray<Diagnostic> found) = Run(Wrong);
        string[] messages =
        [
            .. found
                .Where(diagnostic => diagnostic.Id == "CUSHTY006")
                .Select(diagnostic => diagnostic.GetMessage()),
        ];
        await Assert.That(messages.Length).IsEqualTo(7).Because(string.Join("\n", messages));
        await Assert.That(messages.Any(message => message.Contains("isn't partial"))).IsTrue();
        await Assert.That(messages.Any(message => message.Contains("static"))).IsTrue();
        await Assert.That(messages.Any(message => message.Contains("returns a value"))).IsTrue();
        await Assert.That(messages.Any(message => message.Contains("more than two values"))).IsTrue();
        await Assert.That(messages.Any(message => message.Contains("both its values are references"))).IsTrue();
        await Assert.That(messages.Any(message => message.Contains("more than 8 bytes together"))).IsTrue();
        await Assert.That(messages.Any(message => message.Contains("returns a Task; make it async void"))).IsTrue();
    }

    // Each compiled, and threw as the page was first drawn.
    [Test]
    public async Task AValueACommandCantHoldIsAnError()
    {
        const string Wrong = """
            using System;
            using CushtyUI;
            public record struct Size(int Width, int Height);
            public record struct Box(Size Size, int Depth);
            public record struct Named(int Id, string Name);
            public sealed partial class Page
            {
                [Command] private void Ask(Command then) { }
                [Command] private void Open(Named item) { }
                [Command] private void Pair((int Id, string Name) item) { }
                [Command] private void Pack(Box box) { }
                [Command] private void Find(Guid id) { }
                [Command] private void Pay(decimal amount) { }
                [Command] private void Both(Size size, int by) { }
                [Command] private void Resize(Size size) { }
                [Command] private void Go(DateTime when) { }
                [Command] private void Day(DateOnly day) { }
                [Command] private void Set(int? value) { }
                [Command] private void Swap((short From, short To) rows, int by) { }
                [Command] private void Say(string word, Size size) { }
            }
            """;
        (_, ImmutableArray<Diagnostic> found) = Run(Wrong);
        string[] messages =
        [
            .. found
                .Where(diagnostic => diagnostic.Id == "CUSHTY006")
                .Select(diagnostic => diagnostic.GetMessage()),
        ];
        await Assert.That(messages.Length).IsEqualTo(7).Because(string.Join("\n", messages));
        await Assert.That(messages.Count(message => message.Contains("a struct with references in it"))).IsEqualTo(3);
        await Assert.That(messages.Count(message => message.Contains("keep the command in a field"))).IsEqualTo(1);
        await Assert.That(messages.Count(message => message.Contains("more than the 8 bytes"))).IsEqualTo(3);
        await Assert.That(messages.Count(message => message.Contains("more than 8 bytes together"))).IsEqualTo(1);
    }

    // C# reports a constant and a method of one name as CS0102 at whichever it meets second, which names the
    // constant: the command's own error says which two clash and what to name the command instead.
    [Test]
    public async Task ACommandSharingItsNameWithAMemberSaysWhich()
    {
        const string Clash = """
            using CushtyUI;
            public sealed partial class Page
            {
                private const string ListKey = "list";
                [Command] private void ListKey() { }
                private int SaveCommand;
                [Command] private void Save() { }
            }
            """;
        (_, ImmutableArray<Diagnostic> found) = Run(Clash);
        string[] messages =
        [
            .. found
                .Where(diagnostic => diagnostic.Id == "CUSHTY006")
                .Select(diagnostic => diagnostic.GetMessage()),
        ];
        await Assert.That(messages.Length).IsEqualTo(2).Because(string.Join("\n", messages));
        await Assert.That(messages.Any(message => message.Contains("a constant named ListKey too"))).IsTrue();
        await Assert.That(messages.Any(message => message.Contains("a field named SaveCommand"))).IsTrue();
    }

    private static (Compilation Compiled, ImmutableArray<Diagnostic> Found) Run(string source)
    {
        string[] platform = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator);
        List<MetadataReference> references =
        [
            .. platform
                .Where(path => Path.GetFileName(path).StartsWith("System.", StringComparison.Ordinal)
                    || Path.GetFileName(path) is "netstandard.dll" or "mscorlib.dll")
                .Select(path => MetadataReference.CreateFromFile(path)),
            MetadataReference.CreateFromFile(typeof(CushtyUI.Ui<>).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(Command).Assembly.Location),
        ];
        var options = new CSharpParseOptions(LanguageVersion.Preview);
        var compilation = CSharpCompilation.Create(
            "Page",
            [CSharpSyntaxTree.ParseText(source, options)],
            references,
            new CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary,
                nullableContextOptions: NullableContextOptions.Enable));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            [new CommandGenerator().AsSourceGenerator()],
            parseOptions: options);
        driver.RunGeneratorsAndUpdateCompilation(
            compilation,
            out Compilation compiled,
            out ImmutableArray<Diagnostic> found);
        ImmutableArray<Diagnostic> errors =
        [
            .. compiled.GetDiagnostics().Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error),
        ];
        return (compiled, found.AddRange(errors.Where(diagnostic => diagnostic.Id != "CUSHTY006")));
    }
}
