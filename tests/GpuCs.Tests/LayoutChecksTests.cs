using System.Runtime.CompilerServices;
using GpuCs.Desktop;
using GpuCs.Diagnostics;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

// What only looking at a page showed before: items from a loop with no keys, a tile alone on a wrapped line, a grid
// child that doesn't fill its cell, text against a card's edge and text running past it. Each is found at its line,
// and the page written well reports none. Then the script's sweep, diff and alloc, balanced wrapping, and a key on a
// control that hands back its body.
[NotInParallel]
public class LayoutChecksTests
{
    private sealed class PageApp(bool broken) : UiApp<SubMsg>
    {
        public readonly Dictionary<string, int> Lines = [];
        public bool Allocate;
        private static readonly string[] Names = ["Ada", "Grace", "Edsger"];

        private int Here(string code, [CallerLineNumber] int line = 0)
        {
            if (broken) Lines[code] = line;
            return line;
        }

        protected override void Render(Ui<SubMsg> ui)
        {
            Theme t = ui.Theme;
            ui.Root.Padding(10).Gap(10);
            if (Allocate) ui.Text(DateTime.Now.Ticks.ToString()).Key(99); // a string made each render

            using (ui.Row().Key(1).Gap(8).Begin())
                for (int i = 0; i < Names.Length; i++) { Here("unkeyed"); Element<SubMsg> n = ui.Text(Names[i]); if (!broken) n.Key(Names[i]); }

            using (ui.Row().Key(2).Width(300).Gap(10).WrapItems(balance: !broken).Begin())
                for (int i = 0; i < 4; i++) { Here("lone-item"); ui.Box().Key(i + 1).Size(80, 50); }

            using (ui.Grid().Key(3).Width(300).Columns(2).Gap(10).Begin())
            {
                ui.Box().Key(1).FillWidth().Height(20);
                Here("cell-fill"); Element<SubMsg> b = ui.Box().Key(2).Height(20); if (broken) b.Width(60); else b.FillWidth();
            }

            Here("no-padding"); using (ui.Column().Key(4).Width(200).Fill(t.Surface).Border(1, t.Border).Padding(broken ? 0 : 12).MinHeight(60).Begin())
                ui.Text("Card title").Key(1);

            // In a row, which takes its children's width: the text fits its own box, the box runs past the card.
            using (ui.Column().Key(5).Width(160).Fill(t.Surface).Border(1, t.Border).Padding(12).Begin())
            using (ui.Row().Key(1).Begin())
            {
                Here("spills"); Element<SubMsg> s = ui.Text("A caption far longer than its card is wide").Key(1); if (!broken) s.Wrap();
            }
        }

        protected override void Update(UiContext ui, SubMsg m) { }
    }

    private static HeadlessHost Host(PageApp app, FontLibrary fonts, bool render = false)
    {
        var host = new HeadlessHost(app, new HeadlessOptions { Width = 600, Height = 500, MinWidth = 400, MinHeight = 400, Fonts = fonts, Render = render });
        host.Settle();
        return host;
    }

    [Test]
    public async Task EachLayoutProblemIsFoundWithItsLine()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new PageApp(broken: true);
        using HeadlessHost host = Host(app, fonts);
        List<ElementProblem> problems = host.Check();
        foreach (ElementProblem p in problems) Console.WriteLine(p);
        foreach ((string code, int line) in app.Lines)
        {
            ElementProblem? p = problems.Find(q => q.Code == code);
            await Assert.That(p).IsNotNull().Because(code);
            await Assert.That(p!.SourceLine).IsEqualTo(line).Because(code);
        }
        await Assert.That(problems.Count).IsEqualTo(app.Lines.Count);
    }

    [Test]
    public async Task ThePageWrittenWellHasNone()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost host = Host(new PageApp(broken: false), fonts);
        await Assert.That(string.Join("\n", host.Check())).IsEqualTo("");
    }

    // Seven 80 px tiles in 600 px fit six to a line; balanced, they go four and three, every line as short as it can be.
    [Test]
    public async Task BalancedLinesSplitEvenly()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        foreach (bool balance in (bool[])[false, true])
        {
            var app = new SceneApp(ui =>
            {
                using (ui.Row().Key(1).Width(560).Gap(10).WrapItems(balance: balance).Begin())
                    for (int i = 0; i < 7; i++) ui.Box().Key(i + 1).Size(80, 40).Role(Role.Button).Label($"Tile {i}");
            });
            using var host = new HeadlessHost(app, new HeadlessOptions { Width = 600, Height = 300, Fonts = fonts, Render = false });
            host.Settle();
            float firstTop = host.Find("Tile 0").Bounds.Y;
            int onFirst = Enumerable.Range(0, 7).Count(i => host.Find($"Tile {i}").Bounds.Y == firstTop);
            await Assert.That(onFirst).IsEqualTo(balance ? 4 : 6);
            // Still two lines: balancing never adds one.
            await Assert.That(host.Find("Tile 6").Bounds.Y).IsEqualTo(firstTop + 50);
        }
    }

    // Three cards with one, three and nine words: Share() splits the row by weight alone, as CSS's flex: 1, where Grow()
    // starts from each one's text and gives the longest the most.
    [Test]
    public async Task ShareSplitsTheRowByWeightAlone()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        foreach (bool share in (bool[])[false, true])
        {
            var app = new SceneApp(ui =>
            {
                using (ui.Row().Key(1).Width(620).Gap(10).Begin())
                    for (int i = 0; i < 3; i++)
                    {
                        Element<Msg> card = ui.Column().Key(i + 1).Role(Role.Group).Label($"Card {i}");
                        using ((share ? card.Share(i == 2 ? 2 : 1) : card.Grow(i == 2 ? 2 : 1)).Begin())
                            ui.Text(i switch { 0 => "One", 1 => "One two three", _ => "One two three four five six seven eight nine" }).Key(1);
                    }
            });
            using var host = new HeadlessHost(app, new HeadlessOptions { Width = 700, Height = 200, Fonts = fonts, Render = false });
            host.Settle();
            float[] w = [.. Enumerable.Range(0, 3).Select(i => host.Find($"Card {i}").Bounds.Width)];
            if (share)
            {
                await Assert.That(w[0]).IsEqualTo(150);
                await Assert.That(w[1]).IsEqualTo(150);
                await Assert.That(w[2]).IsEqualTo(300);
            }
            else await Assert.That(w[1]).IsGreaterThan(w[0] + 20);
        }
    }

    // Two Share()d columns side by side when wide and stacked when narrow, in a page that scrolls: stacked, the column
    // is only as tall as the two need, so each takes its own height, where sharing it equally left the short one empty
    // below its text and cut the tall one short (a fourth agent trial's 110 px gap, which check and sweep passed). In a
    // column taller than its content they still share it equally.
    [Test]
    public async Task ShareInAColumnSizedToItsContentGivesEachItsOwnHeight()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        foreach (bool fixedHeight in (bool[])[false, true])
        {
            var app = new SceneApp(ui =>
            {
                using (ui.Column().Key(1).Scroll().Grow().Padding(10).Begin())
                using ((fixedHeight ? ui.Column().Key(1).Height(400) : ui.Column().Key(1)).Gap(10).Begin())
                {
                    using (ui.Column().Key(1).Share().Role(Role.Group).Label("Short").Begin())
                        ui.Text("One line").Key(1);
                    using (ui.Column().Key(2).Share().Role(Role.Group).Label("Tall").Begin())
                        for (int i = 0; i < 8; i++) ui.Text(i == 7 ? "Last line" : "Another line").Key(i);
                }
            });
            using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 600, Fonts = fonts, Render = false });
            host.Settle();
            RectF shortBox = host.Find("Short").Bounds, tall = host.Find("Tall").Bounds;
            RectF line = host.Find("One line").Bounds, last = host.Find("Last line").Bounds;
            if (fixedHeight) await Assert.That(shortBox.Height).IsEqualTo(tall.Height).Within(0.5f);
            else
            {
                await Assert.That(shortBox.Height).IsEqualTo(line.Height).Within(0.5f);
                await Assert.That(tall.Bottom).IsGreaterThanOrEqualTo(last.Bottom - 0.5f);
            }
        }
    }

    // A label made with ui.Format reads as the string would, and describing it again allocates nothing, where $"..."
    // alone makes a string each render.
    [Test]
    public async Task FormatGivesACallTakingASpanTextWithNothingAllocated()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        int files = 3;
        var app = new SceneApp(ui => ui.Button(Msg.Inner, ui.Format($"Save {files} files")).Key(1));
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 300, Height = 100, Fonts = fonts, Render = false });
        host.Settle();
        await Assert.That(host.Find("Save 3 files").Role).IsEqualTo(Role.Button);
        files = 12;
        for (int i = 0; i < 5; i++) { app.Rerender(); host.Advance(1.0 / 60); }
        await Assert.That(host.Find("Save 12 files").Role).IsEqualTo(Role.Button);
        long before = host.AllocatedBytes;
        for (int i = 0; i < 20; i++) { app.Rerender(); host.Advance(1.0 / 60); }
        await Assert.That(host.AllocatedBytes - before).IsEqualTo(0);
    }

    // Text with a culture of the app's own formats each hole for it, a date's day and month names and a number's
    // separators, with nothing allocated, where {date.ToString(format, culture)} in a hole makes a string each render.
    [Test]
    public async Task TextFormatsForACultureWithNothingAllocated()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        // The tests run with invariant globalization, so the culture is one of the test's own.
        var french = (System.Globalization.CultureInfo)System.Globalization.CultureInfo.InvariantCulture.Clone();
        french.DateTimeFormat.DayNames = ["dimanche", "lundi", "mardi", "mercredi", "jeudi", "vendredi", "samedi"];
        french.DateTimeFormat.MonthNames = ["janvier", "février", "mars", "avril", "mai", "juin", "juillet", "août", "septembre", "octobre", "novembre", "décembre", ""];
        french.DateTimeFormat.MonthGenitiveNames = french.DateTimeFormat.MonthNames;
        french.NumberFormat.NumberGroupSeparator = " ";
        french.NumberFormat.NumberDecimalSeparator = ",";
        var date = new DateOnly(2026, 11, 17);
        var app = new SceneApp(ui =>
        {
            ui.Text(french, $"{date:dddd d MMMM}, {1234.5:N1}").Key(1);
            ui.Button(Msg.Inner, ui.Format(french, $"Le {date:d MMMM}")).Key(2);
        });
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 100, Fonts = fonts, Render = false });
        host.Settle();
        await Assert.That(host.Semantics().Any(n => n.Name == "mardi 17 novembre, 1 234,5")).IsTrue();
        await Assert.That(host.Find("Le 17 novembre").Role).IsEqualTo(Role.Button);
        for (int i = 0; i < 5; i++) { app.Rerender(); host.Advance(1.0 / 60); }
        long before = host.AllocatedBytes;
        for (int i = 0; i < 20; i++) { app.Rerender(); host.Advance(1.0 / 60); }
        await Assert.That(host.AllocatedBytes - before).IsEqualTo(0);
    }

    // Expander and Table hand back their body: a key on it keys the whole control, so a section removed from the
    // middle doesn't hand its open state to the next.
    [Test]
    public async Task AKeyOnAControlsBodyKeysTheControl()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var state = new MorphState();
        var app = new SceneApp(ui =>
        {
            using (ui.Column().Key(1).Begin())
                foreach (int i in state.Open ? (int[])[2, 3] : [1, 2, 3])
                    using (ui.Expander(i == 2, Msg.Inner, $"Section {i}").Key(i).Begin())
                        ui.Text($"Body {i}").Key(1);
        });
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts, Render = false });
        host.Settle();
        int column = app.Tree.FindChild(ElementTree<Msg>.RootVisualId, 1);
        int second = app.Tree.FindChild(column, 2);
        await Assert.That(second).IsGreaterThan(0);
        state.Open = true;
        app.Rerender();
        host.Settle();
        await Assert.That(app.Tree.FindChild(column, 2)).IsEqualTo(second);
    }

    [Test]
    public async Task SweepChecksEachSizeAndThemeAndGoesBack()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        string dir = Path.Combine(Path.GetTempPath(), $"gpucs-sweep-{Environment.ProcessId}");
        try
        {
            using HeadlessHost host = Host(new PageApp(broken: false) { Theme = Theme.System }, fonts, render: true);
            var output = new StringWriter();
            int code = HeadlessScript.Execute(host, new StringReader($"sweep shots={dir}\n"), output, interactive: false);
            string text = output.ToString();
            Console.WriteLine(text);
            await Assert.That(code).IsEqualTo(0);
            // The smallest the window allows and its own size, light and dark.
            foreach (string label in (string[])["400x400 light", "400x400 dark", "600x500 light", "600x500 dark"])
                await Assert.That(text).Contains($"{label}: no problems");
            await Assert.That(File.Exists(Path.Combine(dir, "400x400-dark.png"))).IsTrue();
            await Assert.That(host.Ui.Width).IsEqualTo(600);

            // Broken at 300 px only: the label says where.
            using HeadlessHost broken = Host(new PageApp(broken: true) { Theme = Theme.System }, fonts);
            output = new StringWriter();
            code = HeadlessScript.Execute(broken, new StringReader("sweep 300x400 light spills\n"), output, interactive: false);
            Console.WriteLine(output);
            await Assert.That(code).IsEqualTo(1);
            await Assert.That(output.ToString()).Contains("[300x400 light] tests/GpuCs.Tests/LayoutChecksTests.cs:");
            await Assert.That(output.ToString()).Contains(": spills: ");
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    // An app with a theme of its own looks the same whatever the system says: sweep checks it once a size and says so,
    // where it used to label one theme light and dark both, and theme stops the script rather than change nothing.
    [Test]
    public async Task SweepAndThemeSayWhenTheAppKeepsItsOwnTheme()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new PageApp(broken: false) { Theme = Theme.Dark };
        using HeadlessHost host = Host(app, fonts);
        await Assert.That(host.FollowsSystemTheme).IsFalse();
        var output = new StringWriter();
        int code = HeadlessScript.Execute(host, new StringReader("sweep\n"), output, interactive: false);
        string text = output.ToString();
        Console.WriteLine(text);
        await Assert.That(code).IsEqualTo(0);
        await Assert.That(text).Contains("the app keeps a theme of its own");
        await Assert.That(text).Contains("600x500 own theme: no problems");
        await Assert.That(text).DoesNotContain("light");

        output = new StringWriter();
        code = HeadlessScript.Execute(host, new StringReader("theme light\n"), output, interactive: false);
        await Assert.That(code).IsEqualTo(1);
        await Assert.That(output.ToString()).Contains("Theme.Follow(light, dark)");

        app.Theme = Theme.Follow(Theme.Light, Theme.Dark);
        await Assert.That(host.FollowsSystemTheme).IsTrue();
    }

    // A page that stacks below 500 px: Below remembers the width, and sweep with no sizes checks 499 and 500 as well as
    // the smallest and its own size, where a layout written for one side of the line breaks on the other.
    [Test]
    public async Task SweepChecksEachSideOfABreakpoint()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SceneApp(ui =>
        {
            bool narrow = ui.Below(500);
            using (ui.Row().Key(1).Gap(8).Begin())
                ui.Text(ui.ByWidth(450, "S", 700, "M", "L")).Key(narrow ? 2 : 1);
        }) { Theme = Theme.System };
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 600, Height = 300, MinWidth = 400, MinHeight = 200, Fonts = fonts, Render = false });
        host.Settle();
        await Assert.That(string.Join(",", host.Breakpoints.ToArray())).IsEqualTo("450,500,700");
        // Asked again each render, it is remembered once.
        for (int i = 0; i < 5; i++) { app.Rerender(); host.Advance(1.0 / 60); }
        await Assert.That(string.Join(",", host.Breakpoints.ToArray())).IsEqualTo("450,500,700");

        var output = new StringWriter();
        HeadlessScript.Execute(host, new StringReader("sweep light\n"), output, interactive: false);
        string text = output.ToString();
        Console.WriteLine(text);
        foreach (string label in (string[])["400x200", "449x300", "450x300", "499x300", "500x300", "699x300", "700x300", "600x300"])
            await Assert.That(text).Contains($"{label} light: no problems");
        await Assert.That(host.Ui.Width).IsEqualTo(600);
    }

    // An element 1,500 px down a 300 px window: shot scrolls it into view and keeps it and 10 px round it.
    [Test]
    public async Task ShotOfAnElementScrollsToItAndCutsToIt()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SceneApp(ui =>
        {
            using (ui.Column().Key(1).FillWidth().FillHeight().Scroll().Begin())
            {
                ui.Box().Key(1).Size(100, 1500);
                ui.Box().Key(2).Size(120, 40).Fill(ColorF.FromRgb(0xFF0000)).Role(Role.Button).Label("Far down");
                ui.Box().Key(3).Size(100, 400);
            }
        });
        string path = Path.Combine(Path.GetTempPath(), $"gpucs-shot-{Environment.ProcessId}.png");
        try
        {
            using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts });
            host.Settle();
            await Assert.That(host.Find("Far down").Bounds.Y).IsGreaterThan(300);
            var output = new StringWriter();
            int code = HeadlessScript.Execute(host, new StringReader($"shot {path} \"Far down\" pad=10\n"), output, interactive: false);
            Console.WriteLine(output);
            await Assert.That(code).IsEqualTo(0);
            RectF b = host.Find("Far down").Bounds;
            await Assert.That(b.Y >= 0 && b.Bottom <= 300).IsTrue();
            RgbaImage shot = Png.Load(path);
            await Assert.That((shot.Width, shot.Height)).IsEqualTo((140, 60));
            // The middle is the element's red.
            int mid = (30 * shot.Width + 70) * 4;
            await Assert.That(shot.Pixels[mid] > 200 && shot.Pixels[mid + 1] < 40).IsTrue();

            // What a screen reader asks for (AT-SPI's ScrollTo) does the same.
            using var again = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts, Render = false });
            again.Settle();
            await Assert.That(((ISemanticActions)app).ScrollIntoView(again.Find("Far down").VisualId)).IsTrue();
            again.Settle();
            await Assert.That(again.Find("Far down").Bounds.Bottom).IsLessThanOrEqualTo(300);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test]
    public async Task DiffSaysWhereTwoPicturesDiffer()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        string a = Path.Combine(Path.GetTempPath(), $"gpucs-diff-a-{Environment.ProcessId}.png");
        string b = Path.Combine(Path.GetTempPath(), $"gpucs-diff-b-{Environment.ProcessId}.png");
        string d = Path.Combine(Path.GetTempPath(), $"gpucs-diff-d-{Environment.ProcessId}.png");
        try
        {
            var one = new RgbaImage(40, 30);
            var two = new RgbaImage(40, 30);
            for (int y = 10; y < 14; y++)
                for (int x = 5; x < 12; x++) two.Pixels[(y * 40 + x) * 4] = 200;
            Png.Save(one, a);
            Png.Save(two, b);
            using HeadlessHost host = Host(new PageApp(broken: false), fonts);
            var output = new StringWriter();
            HeadlessScript.Execute(host, new StringReader($"diff {a} {a}\ndiff {a} {b} out={d}\n"), output, interactive: false);
            Console.WriteLine(output);
            await Assert.That(output.ToString()).Contains("same");
            await Assert.That(output.ToString()).Contains("28 px differ by more than 2 (largest 200), within [5,10 7x4]");
            await Assert.That(File.Exists(d)).IsTrue();
        }
        finally
        {
            File.Delete(a);
            File.Delete(b);
            File.Delete(d);
        }
    }

    [Test]
    public async Task AllocSaysWhatTheFramesAllocated()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new PageApp(broken: false) { Theme = Theme.System }; // so `theme dark` renders it again
        using HeadlessHost host = Host(app, fonts);
        var output = new StringWriter();
        HeadlessScript.Execute(host, new StringReader("alloc advance 0.5\n"), output, interactive: false);
        await Assert.That(output.ToString()).Contains("allocated 0 B in 0 of ");
        // A Render that formats a string each time it runs, run again by a change of theme: the report says it
        // allocated, and that the app's Render did.
        app.Allocate = true;
        output = new StringWriter();
        HeadlessScript.Execute(host, new StringReader("alloc theme dark\n"), output, interactive: false);
        string report = output.ToString();
        await Assert.That(report).DoesNotContain("allocated 0 B");
        await Assert.That(report).Contains(" B of it in the app's Render");
        await Assert.That(report).DoesNotContain("; 0 B of it in the app's Render");
    }
}
