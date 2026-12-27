using System.Diagnostics;
using System.Runtime.InteropServices;
using CushtyUI.Hosting;
using CushtyUI.Text.FreeType;

namespace CushtyUI.Tests;

// An edit dotnet watch can't patch starts the app again: a headless session goes on where it was, the command sent
// meanwhile included, and does nothing twice.
public partial class SessionPlaceTests
{
    [Test]
    public async Task ARestartedSessionIsBackAtItsSizeThemeAndTab()
    {
        using var session = new Session();
        session.Run("size 520 340\ntheme dark\nclick \"Drafts\" tab\nclick \"Send\"\n", out ViewsApp before);
        await Assert.That(before.Sent).IsEqualTo(1);

        string printed = session.Run("stats", out ViewsApp after);
        await Assert.That(printed).StartsWith(
            "note: an edit restarted the app; back to size 520 340, theme dark, \"Drafts\".");
        await Assert.That(after.View).IsEqualTo(1);
        await Assert.That(after.Size).IsEqualTo((520f, 340f));
        await Assert.That(after.Dark).IsTrue();
        await Assert.That(after.Sent).IsEqualTo(0); // an ordinary click isn't done again
    }

    // In a session --ask keeps, which starts the app again as it closes.
    [Test]
    public async Task ARestartAskedForIsBackAtItsTabWithItsDataAfresh()
    {
        using var session = new Session();
        string before = session.Run("click \"Drafts\" tab\nrestart\nclick \"Send\"", out ViewsApp app);
        await Assert.That(before).EndsWith(AskedLines.Restarts + Environment.NewLine);
        await Assert.That(app.Sent).IsEqualTo(0); // what comes after it is for the app started again

        string printed = session.Run("stats", out ViewsApp after);
        await Assert.That(printed).StartsWith("note: the app started again; back to \"Drafts\".");
        await Assert.That(printed).DoesNotContain("restart"); // once
        await Assert.That(after.View).IsEqualTo(1);
    }

    [Test]
    public async Task ATabThatWentIsSaidAndTheRestIsBack()
    {
        using var session = new Session();
        File.WriteAllText(session.File, "setting size 520 340\ntab Archive\ntab Drafts");
        string printed = session.Run("stats", out ViewsApp app);
        await Assert.That(printed).Contains("back to size 520 340, \"Drafts\"; no longer there: \"Archive\".");
        await Assert.That(app.View).IsEqualTo(1);
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)] // with nothing else of the window to keep
    public async Task TheCommandWaitingForTheEditRunsOnceAfterTheRestart(bool tabs)
    {
        using var session = new Session { Tabs = tabs };
        session.Place().Wait("click \"Send\"");
        string printed = session.Run("stats", out ViewsApp app);
        await Assert.That(app.Sent).IsEqualTo(1);
        await Assert.That(printed.IndexOf("> click \"Send\"", StringComparison.Ordinal))
            .IsLessThan(printed.IndexOf("> stats", StringComparison.Ordinal));

        session.Run("stats", out ViewsApp again);
        await Assert.That(again.Sent).IsEqualTo(0);
    }

    [Test]
    public async Task ASessionThatQuitStartsAfresh()
    {
        using var session = new Session();
        session.Run("click \"Drafts\" tab\nquit", out _);
        string printed = session.Run("stats", out ViewsApp app);
        await Assert.That(app.View).IsEqualTo(0);
        await Assert.That(printed).DoesNotContain("restarted");
    }

    [Test]
    public async Task ReadingALineLeavesTheRestInThePipe()
    {
        using var pipe = new MemoryStream("find \"Café\"\r\nstats\n\nquit"u8.ToArray());
        var lines = new PipedLines(pipe);
        await Assert.That(lines.ReadLine()).IsEqualTo("find \"Café\"");

        var nextProcess = new PipedLines(pipe);
        await Assert.That(nextProcess.ReadLine()).IsEqualTo("stats");
        await Assert.That(nextProcess.ReadLine()).IsEqualTo("");
        await Assert.That(nextProcess.ReadLine()).IsEqualTo("quit");
        await Assert.That(nextProcess.ReadLine()).IsNull();
    }

    // dotnet watch asks an app to close with a Ctrl+C in its own terminal, waits 5 s for one that doesn't get it, and
    // kills it: a window app (WinExe) that prints in a pipe isn't in the terminal unless it joins it.
    [Test]
    public async Task UnderDotnetWatchAnAppPrintingInAPipeIsInItsTerminal()
    {
        if (!OperatingSystem.IsWindows() || Processes().Length == 0)
        {
            Skip.Test("needs a Windows terminal");
        }

        if (WindowsUiaTests.GalleryExe() is not { } gallery)
        {
            Skip.Test("the Gallery is not built");
            return;
        }

        var start = new ProcessStartInfo(gallery, "--headless")
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.Environment["DOTNET_WATCH"] = "1";
        using Process app = Process.Start(start)!;
        string? printed = await app.StandardOutput.ReadLineAsync();
        uint[] inTerminal = Processes();
        await app.StandardInput.WriteLineAsync("quit");
        if (!app.WaitForExit(TimeSpan.FromSeconds(30)))
        {
            app.Kill();
        }

        await Assert.That(printed).StartsWith("[cushtyui] headless"); // still in the pipe
        await Assert.That(inTerminal.Contains((uint)app.Id)).IsTrue();
    }

    private static uint[] Processes()
    {
        uint[] ids = new uint[256];
        uint count = GetConsoleProcessList(ids, (uint)ids.Length);
        return ids[..(int)Math.Min(count, (uint)ids.Length)];
    }

    [LibraryImport("kernel32.dll")]
    private static partial uint GetConsoleProcessList([Out] uint[] ids, uint size);

    private sealed partial class ViewsApp : App
    {
        public bool HasTabs { get; init; } = true;
        public int View { get; private set; }
        public int Sent { get; private set; }
        public (float Width, float Height) Size { get; private set; }
        public bool Dark { get; private set; }

        protected override void Render()
        {
            Size = (Context.Width, Context.Height);
            Dark = Colors.IsDark;
            using (Column())
            {
                if (HasTabs)
                {
                    using (Tabs(label: "Views"))
                    {
                        Tab("Inbox", View == 0, ShowCommand(0));
                        Tab("Drafts", View == 1, ShowCommand(1));
                    }
                }

                Button("Send", SendCommand);
            }
        }

        [Command]
        private void Show(int view) => View = view;

        [Command]
        private void Send() => Sent++;
    }

    // One session's file, and the app started for each part of it.
    private sealed class Session : IDisposable
    {
        private readonly FontLibrary _fonts = Headless.BundledFonts();
        private readonly string _folder = Directory.CreateTempSubdirectory("cushtyui-session").FullName;

        public bool Tabs { get; init; } = true;

        public string File => Path.Combine(_folder, "session.txt");

        public SessionPlace Place() => new(File);

        public string Run(string script, out ViewsApp app)
        {
            app = new ViewsApp { HasTabs = Tabs };
            using var host = new HeadlessHost(
                app, new HeadlessOptions { Width = 400, Height = 300, Fonts = _fonts });
            var output = new StringWriter();
            var edits = new LiveEdits(new SourceEdits([], DateTime.UtcNow), Place()) { CanRestart = true };
            HeadlessScript.Execute(
                host, new StringReader(script), output, interactive: true, echo: true, edits);
            return output.ToString();
        }

        public void Dispose()
        {
            _fonts.Dispose();
            Directory.Delete(_folder, recursive: true);
        }
    }
}
