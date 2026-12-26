using System.Reflection;
using System.Reflection.Metadata;
using CushtyUI.Hosting;
using CushtyUI.Text.FreeType;

namespace CushtyUI.Tests;

// When hot reload patches a page's code, the window renders again with it, keeping the page's state: the runtime
// finds the handler by the assembly's MetadataUpdateHandler attribute and calls it on its own thread.
[NotInParallel(nameof(HotReloadTests))] // PatchedApp.Heading is one for both tests
public class HotReloadTests
{
    private sealed class PatchedApp : App<SubMsg>
    {
        // Stands in for the code a patch replaces: what Render says before and after.
        public static string Heading { get; set; } = "Before";

        protected override void Render()
        {
            Text(Heading);
            if (Heading == "Faint")
            {
                Text("Too faint to read").TextColor(Colors.Tint(Colors.Text));
            }
        }

        protected override void Update(UiContext ui, SubMsg message)
        {
        }
    }

    [Test]
    public async Task APatchRendersEveryWindowAgainFromAnotherThread()
    {
        if (Allocations.Measured) // NativeAOT
        {
            Skip.Test("NativeAOT is never patched, and its build leaves the handler out");
        }

        using FontLibrary fonts = Headless.BundledFonts();
        var options = new HeadlessOptions { Width = 200, Height = 100, Fonts = fonts };
        PatchedApp.Heading = "Before";
        var app = new PatchedApp();
        using var host = new HeadlessHost(app, options);
        // A test process is never patched, so its apps don't add themselves (HotReload.On): this one is added.
        HotReload.Add(app);
        HotReload.OnlyFor.Value = app;
        host.Settle();
        await Assert.That(host.Find("Before", Role.Text)).IsNotNull();

        MetadataUpdateHandlerAttribute[] handlers =
            [.. typeof(HotReload).Assembly.GetCustomAttributes<MetadataUpdateHandlerAttribute>()];
        await Assert.That(handlers.Length).IsEqualTo(1);

        PatchedApp.Heading = "After";
        MethodInfo update =
            handlers[0].HandlerType.GetMethod("UpdateApplication", BindingFlags.Public | BindingFlags.Static)!;
        await Task.Run(() => update.Invoke(null, [null]));
        host.Settle();

        await Assert.That(host.Find("After", Role.Text)).IsNotNull();
    }

    [Test]
    public async Task AScriptWaitingForItsNextLineReadsThePatchedPage()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var options = new HeadlessOptions { Width = 200, Height = 100, Fonts = fonts };
        PatchedApp.Heading = "Before";
        var app = new PatchedApp();
        using var host = new HeadlessHost(app, options);
        // A test process is never patched, so its apps don't add themselves (HotReload.On): this one is added.
        HotReload.Add(app);
        HotReload.OnlyFor.Value = app;
        host.Settle();

        // dotnet watch patches the code from its own thread while the script waits on its second line.
        var input = new PatchingReader("find \"Before\"", "find \"After\"");
        var output = new StringWriter();
        int code = HeadlessScript.Execute(host, input, output, interactive: false);

        await Assert.That(output.ToString()).Contains("note: the code was patched");
        await Assert.That(code).IsEqualTo(0);
    }

    [Test]
    public async Task ACommandSentAsAFileIsSavedWaitsForItsPatch()
    {
        using var page = new EditedPage();
        using HeadlessHost host = page.Open();
        page.Save("After");
        var patch = Task.Run(async () =>
        {
            await Task.Delay(200);
            PatchedApp.Heading = "After";
            HotReload.UpdateApplication(null);
        });

        var output = new StringWriter();
        int code = Run(host, page, "find \"After\"", output);
        await patch;

        await Assert.That(output.ToString()).Contains("note: the code was patched");
        await Assert.That(output.ToString()).Contains("Text \"Before\" → \"After\"");
        await Assert.That(output.ToString().Contains("picture of it")).IsEqualTo(host.Draws);
        await Assert.That(File.Exists(page.Picture)).IsEqualTo(host.Draws);
        await Assert.That(code).IsEqualTo(0);
    }

    [Test]
    public async Task ACommandSaysTheWindowIsOlderThanAnEditThatNeverArrives()
    {
        using var page = new EditedPage();
        using HeadlessHost host = page.Open();
        page.Save("After, not compiling", TimeSpan.FromMinutes(1)); // longer ago than any patch takes
        var output = new StringWriter();
        int code = Run(host, page, "find \"Before\"\nfind \"Before\"", output);

        string[] lines = output.ToString().ReplaceLineEndings("\n").Split('\n');
        await Assert.That(lines[1]).StartsWith("error: the window is older than Page.cs, saved ");
        await Assert.That(lines[2]).IsEqualTo("> find \"Before\"");
        await Assert.That(lines[3]).StartsWith("note: the window is older than Page.cs, saved ");
        await Assert.That(lines[^3]).IsEqualTo("ok");
        await Assert.That(code).IsEqualTo(1);
    }

    [Test]
    public async Task AFileSavedWithTheSameTextIsNoEdit()
    {
        using var page = new EditedPage();
        page.Save("Before");
        SourceEdits edits = page.Edits();
        await Assert.That(edits.Latest).IsNull();

        page.Save("After");
        edits.Look();
        await Assert.That(edits.Latest).IsEqualTo(page.Path);

        page.Save("Before");
        edits.Look();
        await Assert.That(edits.Latest).IsNull();
    }

    [Test]
    public async Task AFileMadeBesideThePageIsAnEditUntilAPatch()
    {
        using var page = new EditedPage();
        SourceEdits edits = page.Edits();
        string added = System.IO.Path.Combine(page.Folder, "Added.cs");
        File.WriteAllText(added, "class Added;");
        edits.Look();
        await Assert.That(edits.Latest).IsEqualTo(added);
        await Assert.That(edits.HasNewFile).IsTrue();

        edits.Patched(DateTime.UtcNow.AddSeconds(1), first: false);
        await Assert.That(edits.Latest).IsNull();
    }

    [Test]
    public async Task ASecondFileSavedWhileTheFirstWasCompiledOnlyMayBeInItsPatch()
    {
        using var page = new EditedPage();
        SourceEdits edits = page.Edits();
        page.Save("After");
        string added = System.IO.Path.Combine(page.Folder, "Added.cs");
        File.WriteAllText(added, "class Added;");
        File.SetLastWriteTimeUtc(added, DateTime.UtcNow.AddSeconds(1));

        edits.Patched(DateTime.UtcNow.AddSeconds(2), first: false);
        await Assert.That(edits.Latest).IsEqualTo(added);
        await Assert.That(edits.LatestMayBeIn).IsTrue();

        edits.NothingFollowed();
        await Assert.That(edits.Latest).IsNull();
    }

    [Test]
    public async Task AnEditSaysWhichProblemsItBrought()
    {
        using var page = new EditedPage();
        using HeadlessHost host = page.Open();
        var output = new StringWriter();
        HeadlessScript.Execute(
            host, new PatchingReader("find \"Before\"", "stats") { Heading = "Faint" }, output,
            interactive: true, echo: true, page.LiveEdits());
        await Assert.That(output.ToString()).Contains("  a new problem:");
        await Assert.That(output.ToString()).Contains(": contrast: Text \"Too faint to read\"");

        // The same page patched again: nothing it brought.
        output = new StringWriter();
        HeadlessScript.Execute(
            host, new PatchingReader("stats", "stats") { Heading = "Faint" }, output,
            interactive: true, echo: true, page.LiveEdits());
        await Assert.That(output.ToString()).Contains("the code was patched");
        await Assert.That(output.ToString()).DoesNotContain("new problem");
    }

    [Test]
    public async Task AProblemMovedOrRenamedByAnEditIsNotNew()
    {
        var save = new ElementProblem("contrast", 4, "button \"Save\"", "", "", "Page.cs", 10, "Render");
        var rename = save with { Element = "button \"Keep\"", SourceLine = 12 };
        var other = save with { Element = "button \"Close\"", SourceLine = 20 };
        await Assert.That(HeadlessScript.NewProblems([save], [save with { SourceLine = 14 }]).Count).IsEqualTo(0);
        await Assert.That(HeadlessScript.NewProblems([save], [rename]).Count).IsEqualTo(0);
        await Assert.That(HeadlessScript.NewProblems([save], [other, save]).Single()).IsEqualTo(other);
        await Assert.That(HeadlessScript.NewProblems([], [save]).Single()).IsEqualTo(save);
    }

    // What a patch adds with a value is what the app starts again for; a field with none works on the page as it is.
    [Test]
    public async Task AFieldWithAValueIsToldFromOneWithNone()
    {
        if (Allocations.Measured) // NativeAOT
        {
            Skip.Test("a NativeAOT build is never patched, and has no IL to read");
        }

        const System.Reflection.BindingFlags Any = System.Reflection.BindingFlags.Instance
            | System.Reflection.BindingFlags.NonPublic
            | System.Reflection.BindingFlags.Public;
        System.Reflection.ConstructorInfo made = typeof(Fields).GetConstructors(Any).Single();
        await Assert.That(AddedFields.Sets(made, typeof(Fields).GetField("_editor", Any)!)).IsTrue();
        await Assert.That(AddedFields.Sets(made, typeof(Fields).GetField("_presses", Any)!)).IsFalse();
        await Assert.That(AddedFields.In([typeof(Fields)])).IsNull(); // compiled with the assembly, not added
    }

    private sealed class Fields
    {
        private readonly TextEditor _editor = new();
        private int _presses;

        public string Press() => $"{++_presses} {_editor.Value}";
    }

    [Test]
    public async Task TheRunningAppsSourcesComeFromItsDebugFiles()
    {
        if (Allocations.Measured) // NativeAOT
        {
            Skip.Test("a NativeAOT build is never patched, so it looks for no sources");
        }

        const string ThisFile = nameof(HotReloadTests) + ".cs";
        CompiledSource source = SourceEdits.CompiledInto(Path.Combine(AppContext.BaseDirectory, "CushtyUI.Tests.dll"))
            .Single(source => source.Path.EndsWith(ThisFile, StringComparison.Ordinal));
        byte[] text = File.ReadAllBytes(Path.Combine(Headless.ProjectDir, ThisFile));
        await Assert.That(source.Sha256.AsSpan().SequenceEqual(System.Security.Cryptography.SHA256.HashData(text)))
            .IsTrue();
    }

    private static int Run(HeadlessHost host, EditedPage page, string script, TextWriter output) =>
        HeadlessScript.Execute(
            host, new StringReader(script), output, interactive: true, echo: true, page.LiveEdits());

    // A page's source file, as it was compiled and as it is saved over.
    private sealed class EditedPage : IDisposable
    {
        private readonly DateTime _compiled = DateTime.UtcNow.AddMinutes(-2);
        private readonly FontLibrary _fonts = Headless.BundledFonts();

        public EditedPage()
        {
            Folder = Directory.CreateTempSubdirectory("cushtyui-edits").FullName;
            Path = System.IO.Path.Combine(Folder, "Page.cs");
            Save("Before", TimeSpan.FromMinutes(3));
            PatchedApp.Heading = "Before";
        }

        public string Folder { get; }
        public string Path { get; }

        public void Save(string text, TimeSpan ago = default)
        {
            File.WriteAllText(Path, text);
            File.SetLastWriteTimeUtc(Path, DateTime.UtcNow - ago);
        }

        public string Picture => System.IO.Path.Combine(Folder, "changed.png");

        public LiveEdits LiveEdits() => new(Edits(), place: null, Picture);

        public SourceEdits Edits()
        {
            Directory.SetLastWriteTimeUtc(Folder, _compiled); // a file added this very moment changes it
            byte[] hash = System.Security.Cryptography.SHA256.HashData("Before"u8);
            return new SourceEdits([new CompiledSource(Path, hash)], _compiled);
        }

        public HeadlessHost Open()
        {
            var app = new PatchedApp();
            var host = new HeadlessHost(app, new HeadlessOptions { Width = 200, Height = 100, Fonts = _fonts });
            HotReload.Add(app);
            HotReload.OnlyFor.Value = app;
            host.Settle();
            return host;
        }

        public void Dispose()
        {
            _fonts.Dispose();
            Directory.Delete(Folder, recursive: true);
        }
    }

    // Gives its lines one at a time, and before the second patches what the page says from another thread.
    private sealed class PatchingReader(params string[] lines) : TextReader
    {
        private int _line;

        public string Heading { get; init; } = "After";

        public override string? ReadLine()
        {
            if (_line == 1)
            {
                PatchedApp.Heading = Heading;
                Task.Run(() => HotReload.UpdateApplication(null)).Wait();
            }

            return _line < lines.Length ? lines[_line++] : null;
        }
    }
}
