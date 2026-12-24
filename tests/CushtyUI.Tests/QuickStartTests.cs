using CushtyUI.Hosting;
using CushtyUI.Text.FreeType;

namespace CushtyUI.Tests;

// The first app a person writes is copied from the quick start or made by `dotnet new cushtyui`: each keeps to the
// smallest window its Program.cs allows once it holds what an app really does (a list longer than the window, an
// item too long for a line), and the quick start's code here is the doc's, so what the doc teaches is what passes.
public class QuickStartTests
{
    // Both apps' Program.cs: the window and the smallest it goes.
    private static readonly WindowOptions Window = new()
    {
        Width = 900,
        Height = 600,
        MinWidth = 360,
        MinHeight = 400,
    };

    private const string LongItem =
        "A very long item name that goes on and on past the width of a small window without a break";

    [Test]
    public async Task TheQuickStartsAppIsTheDocs()
    {
        string doc = File.ReadAllText(Path.Combine(Repository.RootOrSkip(), "docs", "quick-start.md"));
        string app = File.ReadAllText(Path.Combine(Repository.RootOrSkip(), "tests", "CushtyUI.Tests", "QuickStart",
            "NotesApp.cs"));
        string code = app[app.IndexOf("public sealed", StringComparison.Ordinal)..].ReplaceLineEndings("\n");
        await Assert.That(doc.ReplaceLineEndings("\n")).Contains(code)
            .Because("tests/CushtyUI.Tests/QuickStart/NotesApp.cs is the quick start's NotesApp.cs, word for word");
    }

    // A console app waits about half a second for Windows to make its console before its first line runs.
    [Test]
    [Arguments("docs/quick-start.md")]
    [Arguments("templates/app/CushtyApp.csproj")]
    [Arguments("samples/Gallery/Gallery.csproj")]
    public async Task AnAppOpensWithNoConsole(string file)
    {
        string project = File.ReadAllText(Path.Combine(Repository.RootOrSkip(), file));

        await Assert.That(project).Contains("<OutputType>WinExe</OutputType>");
        await Assert.That(project).DoesNotContain("<OutputType>Exe</OutputType>");
    }

    [Test]
    public async Task TheQuickStartsAppKeepsToASmallWindowWithSevenNotes()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new NotesApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Window = Window, Fonts = fonts });
        host.Resize(Window.MinWidth, Window.MinHeight);
        host.Settle();
        for (int note = 0; note < 6; note++)
        {
            host.Click("Add note", Role.Button);
            host.Settle();
        }

        await Assert.That(host.Find("Remove Note 7", Role.Button)).IsNotNull();
        await AssertClean(host);
    }

    [Test]
    public async Task TheTemplatesAppKeepsToASmallWindowWithALongItem()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new MainApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Window = Window, Fonts = fonts });
        host.Resize(Window.MinWidth, Window.MinHeight);
        host.Settle();
        foreach (string item in (string[])["Second", "Third", "Fourth", LongItem])
        {
            host.TypeInto("Name", item);
            host.Click("Add", Role.Button);
            host.Settle();
        }

        await Assert.That(host.Find($"Remove {LongItem}", Role.Button)).IsNotNull();
        await AssertClean(host);
    }

    // check at the smallest size, then sweep: each size, light and dark, and scales 1.5 and 2.
    private static async Task AssertClean(HeadlessHost host)
    {
        await Assert.That(string.Join("\n", host.Check())).IsEqualTo("");
        var output = new StringWriter();
        int code = HeadlessScript.Execute(host, new StringReader("sweep\n"), output, interactive: false);
        await Assert.That(code).IsEqualTo(0).Because(output.ToString());
    }
}
