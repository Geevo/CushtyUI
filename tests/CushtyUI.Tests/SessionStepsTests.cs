using CushtyUI.Hosting;
using CushtyUI.Text.FreeType;

namespace CushtyUI.Tests;

// save: what a session did, kept as a script that runs again as a test. The app starts again to run it first.
public partial class SessionStepsTests
{
    [Test]
    public async Task WhatWorkedIsSavedOnceItWorksFromAFreshStart()
    {
        using var session = new Session();
        string asked = session.Run(
            $"""
            size 520 340
            check
            typeinto "New item" "Oat milk"
            click "Nothing by this name"
            find "Add"
            click "Add"
            expect "Remove Oat milk" present
            save {session.Script}
            """,
            out _);
        await Assert.That(asked).Contains(
            "note: left out 1 command that failed, the last click \"Nothing by this name\"");
        await Assert.That(asked).EndsWith(AskedLines.Restarts + Environment.NewLine);
        await Assert.That(File.Exists(session.Script)).IsFalse(); // not before it has run

        string printed = session.Run("expect \"Remove Oat milk\" present", out ShoppingApp again);
        await Assert.That(printed).Contains($"saved {session.Script}: 4 commands, which worked from a fresh start.");
        await Assert.That(printed).DoesNotContain("note:");
        await Assert.That(printed).DoesNotContain("error:"); // the session goes on where the script ends
        await Assert.That(again.Items).IsEqualTo(1);

        string[] lines = await File.ReadAllLinesAsync(session.Script);
        await Assert.That(lines[0]).EndsWith("dotnet run -- --headless " + session.Script);
        await Assert.That(string.Join('|', lines[1..])).IsEqualTo(
            "size 520 340|typeinto \"New item\" \"Oat milk\"|click \"Add\"|expect \"Remove Oat milk\" present");
        await Assert.That(session.RunScript(new ShoppingApp())).IsEqualTo(0);
        await Assert.That(session.RunScript(new ShoppingApp { Adds = false })).IsEqualTo(1);
    }

    [Test]
    public async Task WhatFailsFromAFreshStartIsNotSavedAndSaysWhere()
    {
        using var session = new Session();
        session.Run($"typeinto \"New item\" \"Oat milk\"\nclick \"Add\"\nsave {session.Script}", out _);

        session.HasButton = false; // as an app does that keeps what it was told from one start to the next
        string printed = session.Run("stats", out _);
        await Assert.That(printed).Contains(
            $"error: {session.Script} isn't saved: from a fresh start, command 2 of 2 failed, click \"Add\": ");
        await Assert.That(File.Exists(session.Script)).IsFalse();
    }

    [Test]
    public async Task AScriptThatExpectsNothingSaysSo()
    {
        using var session = new Session();
        session.Run($"typeinto \"New item\" \"Oat milk\"\nsave {session.Script}", out _);
        string printed = session.Run("stats", out _);
        await Assert.That(printed).Contains("1 command, which worked from a fresh start");
        await Assert.That(printed).Contains("note: it only fails where a command can't be done");

        // One it wrote is written over, with what was missing.
        session.Run($"expect \"Add\" present\nsave {session.Script}", out _);
        await Assert.That(session.Run("stats", out _)).Contains("saved ");
    }

    // The steps after an edit restarted the app start from what was put back.
    [Test]
    public async Task WhatWasPutBackAfterARestartIsSavedFirst()
    {
        using var session = new Session();
        session.Run("theme dark\ntypeinto \"New item\" \"Tea\"\nrestart", out _);
        session.Run($"expect \"Add\" present\nsave {session.Script}", out _);
        session.Run("stats", out _);
        string[] lines = await File.ReadAllLinesAsync(session.Script);
        await Assert.That(string.Join('|', lines[1..])).IsEqualTo("theme dark|expect \"Add\" present");
    }

    [Test]
    public async Task AFileSaveDidNotWriteIsLeftAlone()
    {
        using var session = new Session();
        await File.WriteAllTextAsync(session.Script, "click \"Add\"\n");
        string printed = session.Run($"click \"Add\"\nsave {session.Script}\nstats", out _);
        await Assert.That(printed).Contains("is there already and save didn't write it: name another file");
        await Assert.That(printed).Contains("> stats"); // the session goes on, not started again
        await Assert.That(await File.ReadAllTextAsync(session.Script)).IsEqualTo("click \"Add\"\n");
    }

    [Test]
    public async Task WithNothingDoneThereIsNothingToSave()
    {
        using var session = new Session();
        string printed = session.Run($"check\nsave {session.Script}", out _);
        await Assert.That(printed).Contains("error: nothing to save");
    }

    [Test]
    [Arguments("click \"Add\" #2", "click \"Add\" #2")]
    [Arguments("expect \"Milk\" present", "expect \"Milk\" present")]
    [Arguments("wait \"Reply\" 5", "wait \"Reply\" 5")]
    [Arguments("alloc scroll \"Inbox\" 600", "scroll \"Inbox\" 600")]
    [Arguments("alloc check", null)]
    [Arguments("film sheet.png pad=8 0.3 \"Add\"", "advance 0.3")]
    [Arguments("clipboard \"Tea\"", "clipboard \"Tea\"")]
    [Arguments("clipboard", null)]
    [Arguments("tree \"Add\" depth=2", null)]
    [Arguments("shot page.png", null)]
    [Arguments("sweep", null)]
    public async Task AScriptKeepsWhatDidSomething(string command, string? kept)
    {
        await Assert.That(SessionSteps.Kept(command)).IsEqualTo(kept);
    }

    private sealed partial class ShoppingApp : App
    {
        private readonly TextEditor _name = new();
        private readonly List<string> _items = [];

        public bool Adds { get; init; } = true;
        public bool HasButton { get; init; } = true;
        public int Items => _items.Count;

        protected override void Render()
        {
            using (Column().Pad(12).Gap(8))
            {
                TextField(_name, label: "New item");
                if (HasButton)
                {
                    Button("Add", AddCommand);
                }

                foreach (string item in _items)
                {
                    Text($"Remove {item}", id: item);
                }
            }
        }

        [Command]
        private void Add()
        {
            if (Adds)
            {
                _items.Add(_name.Text.ToString());
            }
        }
    }

    // A session's files, and the app started for each part of it.
    private sealed class Session : IDisposable
    {
        private readonly FontLibrary _fonts = Headless.BundledFonts();
        private readonly string _folder = Directory.CreateTempSubdirectory("cushtyui-steps").FullName;

        public bool HasButton { get; set; } = true;

        public string Script => Path.Combine(_folder, "add-milk.txt");

        public string Run(string script, out ShoppingApp app)
        {
            app = new ShoppingApp { HasButton = HasButton };
            var output = new StringWriter();
            var place = new SessionPlace(Path.Combine(_folder, "session.txt"));
            using var edits = new LiveEdits(new SourceEdits([], DateTime.UtcNow), place)
            {
                CanRestart = true,
                Steps = new SessionSteps(Path.Combine(_folder, "steps.txt")),
            };
            using HeadlessHost host = Start(app);
            HeadlessScript.Execute(host, new StringReader(script), output, interactive: true, echo: true, edits);
            return output.ToString();
        }

        public int RunScript(ShoppingApp app)
        {
            using HeadlessHost host = Start(app);
            using StreamReader script = File.OpenText(Script);
            return HeadlessScript.Execute(host, script, TextWriter.Null, interactive: false);
        }

        private HeadlessHost Start(ShoppingApp app) =>
            new(app, new HeadlessOptions { Width = 400, Height = 300, Fonts = _fonts });

        public void Dispose()
        {
            _fonts.Dispose();
            Directory.Delete(_folder, recursive: true);
        }
    }
}
