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
    // A source file's text with the type a patch to PatchedApp is known by: the one round it.
    private const string PatchedText = $"public class {nameof(HotReloadTests)};";

    private sealed class PatchedApp : App<SubMsg>
    {
        // Stands in for the code a patch replaces: what Render says before and after.
        public static string Heading { get; set; } = "Before";

        // Called once, as the page is next rendered.
        public Action? AsItRenders { get; set; }

        protected override void Render()
        {
            Text(Heading);
            Action? asItRenders = AsItRenders;
            AsItRenders = null;
            asItRenders?.Invoke();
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
    public async Task APatchThatComesAsAScriptStartsIsTakenUp()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        PatchedApp.Heading = "Before";
        var app = new PatchedApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 200, Height = 100, Fonts = fonts });
        HotReload.Add(app);
        HotReload.OnlyFor.Value = app;
        host.Settle();

        // The script renders the page for the first patch, and the second comes while it does.
        HotReload.UpdateApplication(null);
        app.AsItRenders = () =>
        {
            PatchedApp.Heading = "After";
            HotReload.UpdateApplication(null);
        };
        var output = new StringWriter();
        int code = HeadlessScript.Execute(host, new StringReader("find \"After\""), output, interactive: false);

        await Assert.That(output.ToString()).Contains("note: the code was patched");
        await Assert.That(code).IsEqualTo(0);
    }

    [Test]
    public async Task ACommandSentAsAFileIsSavedWaitsForItsPatch()
    {
        if (Allocations.Measured) // NativeAOT
        {
            Skip.Test("a NativeAOT build is never patched, and has no tokens to tell an added field by");
        }

        using var page = new EditedPage();
        using HeadlessHost host = page.Open();
        page.Save(PatchedText);
        // The patch comes some time after the command is read, however long the script took to start.
        Task patch = Task.CompletedTask;
        var input = new AskingReader("find \"After\"", () => patch = Task.Run(async () =>
        {
            await Task.Delay(200);
            PatchedApp.Heading = "After";
            HotReload.UpdateApplication([typeof(PatchedApp)]);
        }));

        var output = new StringWriter();
        int code = HeadlessScript.Execute(host, input, output, interactive: true, echo: true, page.LiveEdits());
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

    // dotnet watch takes an edit saved before it looks for any as what is running, so no patch comes for it.
    [Test]
    [Arguments(1)]
    [Arguments(20)] // after the app came up, and still none was ever patched in
    [Arguments(-1)] // before it did, but after the compiler had read the file
    public async Task AnEditStartsTheAppAgainWhenNoPatchEverCame(int secondsAfter)
    {
        using var page = new EditedPage();
        using HeadlessHost host = page.Open();
        page.Save("class Page { After }", TimeSpan.FromMinutes(1));
        DateTime started = File.GetLastWriteTimeUtc(page.Path).AddSeconds(-secondsAfter);
        var output = new StringWriter();
        using var edits = new LiveEdits(page.Edits()) { CanRestart = true, Started = started };
        HeadlessScript.Execute(
            host, new StringReader("find \"Before\""), output, interactive: true, echo: true, edits);

        await Assert.That(edits.NeedsRestart).IsTrue();
        await Assert.That(output.ToString()).Contains(AskedLines.Restarts);
        await Assert.That(output.ToString()).DoesNotContain("> find");
    }

    // The patch for the second brings only the second: the page is still the one before the first.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task AnEditMissedAsTheAppCameUpStartsItAgainThoughALaterOneIsPatchedIn(bool bothPatched)
    {
        if (Allocations.Measured) // NativeAOT
        {
            Skip.Test("a NativeAOT build is never patched, and has no tokens to tell an added field by");
        }

        using var page = new EditedPage();
        using HeadlessHost host = page.Open();
        page.Save("class List { After }", TimeSpan.FromSeconds(8));
        page.SaveOther(nameof(HotReloadTests), "After", TimeSpan.FromSeconds(3));
        SourceEdits sources = page.Edits(nameof(HotReloadTests));
        HotReload.UpdateApplication(bothPatched ? [typeof(PatchedApp), typeof(List<int>)] : [typeof(PatchedApp)]);

        var output = new StringWriter();
        using var edits = new LiveEdits(sources) { CanRestart = true };
        HeadlessScript.Execute(
            host, new StringReader("find \"Before\""), output, interactive: true, echo: true, edits);
        await Assert.That(edits.NeedsRestart).IsEqualTo(!bothPatched);
        await Assert.That(output.ToString().Contains("> find")).IsEqualTo(bothPatched);
    }

    [Test]
    public async Task AFileSavedWithTheSameTextIsNoEdit()
    {
        using var page = new EditedPage();
        // Give each save its own write time so even a settled file is read again.
        page.Save("Before", TimeSpan.FromSeconds(2));
        SourceEdits edits = page.Edits();
        await Assert.That(edits.Latest).IsNull();

        page.Save("After", TimeSpan.FromSeconds(1));
        edits.Look();
        await Assert.That(edits.Latest).IsEqualTo(page.Path);

        // Undone, it may be in a patch being made: it's forgotten once none came.
        page.Save("Before");
        edits.Look();
        await Assert.That(edits.Latest).IsEqualTo(page.Path);
        await Assert.That(edits.Settle()).IsTrue();
        await Assert.That(edits.Latest).IsNull();
    }

    [Test]
    public async Task AFileMadeBesideThePageIsAnEditUntilAPatchNamesItsType()
    {
        using var page = new EditedPage();
        SourceEdits edits = page.Edits();
        page.SaveOther("Added", "", TimeSpan.FromSeconds(-1));
        edits.Look();
        await Assert.That(System.IO.Path.GetFileName(edits.Latest)).IsEqualTo("Added.cs");
        await Assert.That(edits.HasNewFile).IsTrue();

        edits.Patched(page.Now.AddSeconds(2), ["Page"]);
        await Assert.That(edits.HasNewFile).IsTrue();
        edits.Patched(page.Now.AddSeconds(3), ["Added"]);
        await Assert.That(edits.Latest).IsNull();
    }

    [Test]
    public async Task APatchBringsTheFilesWhoseTypesItNames()
    {
        using var page = new EditedPage();
        SourceEdits edits = page.Edits("Second");
        DateTime now = page.Now;
        page.Save("public partial class Page { After }", TimeSpan.FromSeconds(-10));
        page.SaveOther("Second", "After", TimeSpan.FromSeconds(-11));
        edits.Look();
        edits.Patched(now.AddSeconds(12), ["Second"]);
        await Assert.That(edits.Latest).IsEqualTo(page.Path); // saved before what is known to have been seen
        await Assert.That(edits.Settle()).IsFalse();

        edits.Patched(now.AddSeconds(13), ["Page"]);
        await Assert.That(edits.Latest).IsNull();
    }

    // A comment changes no type, so no patch names it: a later edit's patch was compiled with it.
    [Test]
    public async Task AnEditThatChangedNoTypeIsInWithTheNextOneOnceEditsAreSeen()
    {
        using var page = new EditedPage();
        SourceEdits edits = page.Edits("Second");
        DateTime now = page.Now;
        page.SaveOther("Second", "One", TimeSpan.FromSeconds(-10));
        edits.Look();
        edits.Patched(now.AddSeconds(11), ["Second"]);
        await Assert.That(edits.Latest).IsNull();

        page.Save("class Page; // a comment", TimeSpan.FromSeconds(-15));
        edits.Look();
        page.SaveOther("Second", "Two", TimeSpan.FromSeconds(-16));
        edits.Look();
        edits.Patched(now.AddSeconds(17), ["Second"]);
        await Assert.That(edits.Latest).IsNull();
    }

    // Which of its files a type's patch came from can't be told, so neither counts until edits are known to be seen.
    [Test]
    public async Task APatchToATypeInTwoSavedFilesProvesNeither()
    {
        using var page = new EditedPage();
        SourceEdits edits = page.Edits("Second");
        DateTime now = page.Now;
        page.Save("partial class Second { After }", TimeSpan.FromSeconds(-10));
        page.SaveOther("Second", "After", TimeSpan.FromSeconds(-15));
        edits.Look();
        edits.Patched(now.AddSeconds(16), ["Second"]);
        await Assert.That(edits.Latest).IsNotNull();
        await Assert.That(edits.FirstSaved).IsEqualTo(File.GetLastWriteTimeUtc(page.Path));
        await Assert.That(edits.Watched).IsFalse();
        await Assert.That(edits.Settle()).IsFalse();
    }

    // A session's log says what became of each save, so there's no waiting to see whether another patch comes, and
    // nothing is taken for in because none did.
    [Test]
    public async Task TheLogOfTheWatchSaysWhichSavesAreIn()
    {
        using var page = new EditedPage();
        using SourceEdits edits = page.Edits(log: page.Log);

        DateTime now = page.Now;
        page.Save("class Page { broken", TimeSpan.FromSeconds(-1));
        edits.Look();
        page.Say("Unable to apply changes due to compilation errors.", "updated: ./Page.cs");
        edits.Look();
        await Assert.That(edits.Failed).IsTrue();

        page.Save("class Page { }", TimeSpan.FromSeconds(-10));
        edits.Look();
        await Assert.That(edits.Failed).IsFalse();
        edits.Patched(now.AddSeconds(12), ["Page"]);
        await Assert.That(edits.Latest).IsEqualTo(page.Path);
        await Assert.That(edits.Settle()).IsFalse();
        page.Say("Hot reload succeeded.", "updated: ./Page.cs");
        edits.Look();
        await Assert.That(edits.Latest).IsNull();

        page.Save("class Page { } // a comment", TimeSpan.FromSeconds(-20));
        edits.Look();
        await Assert.That(edits.Latest).IsEqualTo(page.Path);
        page.Say("No C# changes to apply.", "updated: ./Page.cs");
        edits.Look();
        await Assert.That(edits.Latest).IsNull();
    }

    // It's told a moment before the save is read here, and could be of the save before it: known once no more comes.
    [Test]
    public async Task ASaveTheWatchSawFirstIsInOnceNothingMoreIsSaidOfIt()
    {
        using var page = new EditedPage();
        using SourceEdits edits = page.Edits(log: page.Log);

        DateTime now = page.Now;
        page.Save("class Page { }", TimeSpan.FromSeconds(-1));
        edits.Look();
        edits.Patched(now.AddSeconds(2), ["Page"]);
        await Assert.That(edits.Latest).IsNull();

        page.Save("class Page { } // a comment", TimeSpan.FromSeconds(-10));
        page.Say("No C# changes to apply.", "updated: ./Page.cs");
        edits.Look();
        edits.Look();
        await Assert.That(edits.Latest).IsEqualTo(page.Path);
        await Assert.That(edits.Settle()).IsTrue();
        edits.Look();
        await Assert.That(edits.Latest).IsNull();

        page.Save("class Page { } // another", TimeSpan.FromSeconds(-20));
        edits.Look();
        await Assert.That(edits.Settle()).IsFalse(); // all that was said is of the one before
        await Assert.That(edits.Latest).IsEqualTo(page.Path);
    }

    // dotnet watch loads the project again for a new file, and some SDKs take the edits saved with it for what is
    // running: they say it's patched in, and a later patch to that file is only what came since.
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task AnEditSavedWithANewFileIsInOnlyWhenAPatchNamesIt(bool named)
    {
        using var page = new EditedPage();
        using SourceEdits edits = page.Edits("Part", log: page.Log);

        DateTime now = page.Now;
        page.SaveOther("Part", "", TimeSpan.FromSeconds(-1));
        edits.Look();
        page.Say("Hot reload succeeded.", "updated: ./Part.cs");
        edits.Patched(now.AddSeconds(2), ["Part"]);
        await Assert.That(edits.Latest).IsNull();

        page.SaveOther("New", "", TimeSpan.FromSeconds(-10));
        page.Save("class Page { }", TimeSpan.FromSeconds(-10));
        edits.Look();
        page.Say("Hot reload succeeded.", "added: ./New.cs", "updated: ./Page.cs");
        edits.Patched(now.AddSeconds(12), named ? ["New", "Page"] : ["New"]);
        edits.Look();
        await Assert.That(edits.Latest).IsEqualTo(named ? null : page.Path);
        await Assert.That(edits.Doubtful).IsEqualTo(!named);

        page.Save("class Page { int _more; }", TimeSpan.FromSeconds(-20));
        edits.Look();
        page.Say("Hot reload succeeded.", "updated: ./Page.cs");
        edits.Patched(now.AddSeconds(22), ["Page"]);
        edits.Look();
        await Assert.That(edits.Latest).IsEqualTo(named ? null : page.Path);
    }

    // Before a patch named its type, dotnet watch can have compared it with what it read as the app came up.
    [Test]
    public async Task AnEditTheWatchFoundNoChangeInIsNotInBeforeItIsKnownToSeeEdits()
    {
        using var page = new EditedPage();
        using SourceEdits edits = page.Edits(log: page.Log);
        page.Save("class Page { }", TimeSpan.FromSeconds(-1));
        edits.Look();
        page.Say("No C# changes to apply.", "updated: ./Page.cs");
        edits.Look();
        await Assert.That(edits.Latest).IsEqualTo(page.Path);
    }

    // The patch may be the first save's alone, so the second is waited for: in with it when no other comes. One that
    // didn't compile, mended, is such a pair.
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task ASecondSaveOfAFileIsOnlyInWithTheFirstWhenNoPatchFollows(bool follows)
    {
        using var page = new EditedPage();
        SourceEdits edits = page.Edits();
        DateTime now = page.Now;
        page.Save("class Page { One }", TimeSpan.FromSeconds(-10));
        edits.Look();
        page.Save("class Page { Two }", TimeSpan.FromSeconds(-11));
        edits.Look();
        edits.Patched(now.AddSeconds(12), ["Page"]);
        await Assert.That(edits.Latest).IsEqualTo(page.Path);
        await Assert.That(edits.MayBeIn).IsTrue();

        if (follows)
        {
            edits.Patched(now.AddSeconds(13), ["Page"]);
        }
        else
        {
            await Assert.That(edits.Settle()).IsTrue();
        }

        await Assert.That(edits.Latest).IsNull();
    }

    [Test]
    public async Task ASaveIsReadAsItIsMade()
    {
        using var page = new EditedPage();
        using SourceEdits edits = page.Edits();
        edits.Watch();
        page.Save("class Page { One }");
        for (int i = 0; i < 500 && edits.Latest == null; i++)
        {
            await Task.Delay(10); // by the watcher alone
        }

        await Assert.That(edits.Latest).IsEqualTo(page.Path);
    }

    [Test]
    public async Task AnEditSavedBeforeTheBuildBeganIsInIt()
    {
        using var page = new EditedPage();
        page.Save("class Page { After }", TimeSpan.FromSeconds(10));
        DateTime now = page.Now;
        await Assert.That(page.Edits(building: now.AddSeconds(-5)).Latest).IsNull();
        await Assert.That(page.Edits(building: now.AddSeconds(-15)).Latest).IsEqualTo(page.Path);
    }

    [Test]
    public async Task APatchedTypeIsNamedAsItsFileDeclaresIt()
    {
        await Assert.That(SourceEdits.NameOf(typeof(Fields))).IsEqualTo(nameof(HotReloadTests));
        await Assert.That(SourceEdits.NameOf(typeof(List<int>.Enumerator))).IsEqualTo("List");
        await Assert.That(SourceEdits.NameOf(typeof(OnlyInThisFile))).IsEqualTo(nameof(OnlyInThisFile));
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
        // The one time a test counts its saves and patches from: read afresh for each, a busy computer stalling in
        // between put a save after the patch that should have had it.
        public DateTime Now { get; } = DateTime.UtcNow;

        private DateTime Compiled => Now.AddMinutes(-2);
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
            File.SetLastWriteTimeUtc(Path, Now - ago);
        }

        public string Picture => System.IO.Path.Combine(Folder, "changed.png");

        public LiveEdits LiveEdits() => new(Edits(), place: null, Picture);

        public WatchLog Log => new(System.IO.Path.Combine(Folder, "log.txt"), Folder);

        // What dotnet watch writes there of the files saved: each, and what became of them.
        public void Say(string outcome, params string[] files) => File.AppendAllLines(
            System.IO.Path.Combine(Folder, "log.txt"),
            [.. files.Select(file => $"dotnet watch ⌚ File {file}"), $"dotnet watch 🔥 {outcome}"]);

        // Of the page and the other type's file, both compiled holding "Before".
        public SourceEdits Edits(string? other = null, DateTime building = default, WatchLog? log = null)
        {
            byte[] hash = System.Security.Cryptography.SHA256.HashData("Before"u8);
            List<CompiledSource> sources = [new CompiledSource(Path, hash)];
            if (other != null)
            {
                string path = System.IO.Path.Combine(Folder, other + ".cs");
                if (!File.Exists(path))
                {
                    File.WriteAllText(path, "Before");
                    File.SetLastWriteTimeUtc(path, Compiled);
                }

                sources.Add(new CompiledSource(path, hash));
            }

            Directory.SetLastWriteTimeUtc(Folder, Compiled); // a file added this very moment changes it
            return new SourceEdits(sources, Compiled, building, log);
        }

        public void SaveOther(string type, string text, TimeSpan ago)
        {
            string path = System.IO.Path.Combine(Folder, type + ".cs");
            File.WriteAllText(path, $"[Test] internal partial class {type}<T> {{ {text} }}");
            File.SetLastWriteTimeUtc(path, Now - ago);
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

    // One command, and what happens as it's read.
    private sealed class AskingReader(string command, Action asked) : TextReader
    {
        private bool _read;

        public override string? ReadLine()
        {
            if (_read)
            {
                return null;
            }

            _read = true;
            asked();
            return command;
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

file sealed class OnlyInThisFile;
