using System.Runtime.CompilerServices;
using CushtyUI.Hosting;
using CushtyUI.Text.FreeType;

namespace CushtyUI.Tests;

// What an agent building a page can't see: a control with no name, text past its box, content cut off or off the
// window, targets too small and close together, faint text. Each is reported with the line that described it, and
// the same page written well reports nothing, including what looks like a problem and isn't.
public class ElementChecksTests
{
    internal sealed class PageApp : App<SubMsg>
    {
        private readonly bool _broken;

        public PageApp(bool broken)
        {
            this._broken = broken;
            Theme = Theme.System;
        }

        public readonly Dictionary<string, int> Lines = [];

        // Notes the line after the call, where the element with the problem named by code is made.
        private int NextLine(string code, [CallerLineNumber] int line = 0)
        {
            if (_broken)
            {
                Lines[code] = line + 1;
            }

            return line + 1;
        }

        protected override void Render()
        {
            var dark = new ColorF(0.2f, 0.2f, 0.2f, 1);
            Root.Fill(new ColorF(0.1f, 0.1f, 0.1f, 1)).Pad(10).Gap(10);

            NextLine("unnamed");
            Box().Id(1).Size(40, 40).Role(Role.Button).Label(_broken ? "" : "Play");

            NextLine("text-fit");
            Text("A line far too long for its box").Id(2).Width(80).Ellipsis(!_broken);

            using (Column().Id(3).Width(200).Height(30).Clip())
            {
                NextLine("cut-off");
                Box().Id(1).Size(120, _broken ? 60 : 30).Role(Role.Button).Label("Tall");
            }
            // Content taller than a scroller just scrolls, and what it hides is no target to crowd the next row.
            using (Column().Id(4).Width(200).Height(30).Scroll())
            {
                Box().Id(1).Size(120, 60).Role(Role.Button).Label("Scrolled");
            }

            NextLine("off-window");
            Text("Far out").Id(5).Absolute(_broken ? 395 : 300, 10);
            // A glow past the edge is fine: nothing in it to read or use.
            Box().Id(6).Absolute(300, -100).Size(400, 400).Fill(new ColorF(1, 1, 1, 0.02f)).Role(Role.Decoration);

            using (Row().Id(7).Gap(_broken ? 2 : 30))
            {
                NextLine("small-target");
                Box().Id(1).Size(16, 16).Role(Role.Button).Label("Bold");
                Box().Id(2).Size(16, 16).Role(Role.Button).Label("Italic");
            }

            // An avatar: hidden from a screen reader, but its initials are still there to read.
            // On a gradient, so the frame leaves its colour as the app gave it (on a flat fill it's made readable).
            using (Column().Id(8).LinearGradient(dark, dark).Pad(4).Role(Role.Decoration))
            {
                NextLine("contrast");
                Text("Faint").Id(1)
                    .TextColor(_broken ? new ColorF(0.3f, 0.3f, 0.3f, 1) : new ColorF(0.9f, 0.9f, 0.9f, 1));
                // Disabled text may be faint.
                Text("Off").Id(2).TextColor(new ColorF(0.3f, 0.3f, 0.3f, 1)).Disabled();
            }

            // A row the scroller shows only half of is as big as it was, not a 15 px target crowding the row above.
            using (Column().Id(10).Width(200).Height(45).Scroll())
            {
                for (int row = 0; row < 3; row++)
                {
                    Box().Id(row + 1).Height(30).Width(Length.Fill()).Role(Role.Option).Label($"Row {row}");
                }
            }

            // Text that fits its box, in a card drawn at half size: what's on screen is smaller, the layout isn't.
            using (Column().Id(9).Width(200).Scale(0.5f))
            {
                Text("Fits when laid out").Id(1);
                // A name used twice: the script shows both rather than guessing.
                Text("Twice").Id(2);
                Text("Twice").Id(3);
            }

            // A name pressed into a letter or two by what's beside it fits, ending in …, but can't be read.
            using (Row().Id(11).Width(_broken ? 60 : 300))
            {
                Box().Id(1).Size(30, 20).Fill(dark).Role(Role.Decoration);
                NextLine("squeezed");
                Text("Kofi Park").Id(2).Ellipsis();
            }

            // No size given as NaN, meant as none: a fixed size of NaN, which places it nowhere.
            NextLine("not-a-number");
            Box().Id(12).Absolute(10, 340).Size(40, _broken ? float.NaN : 40).Role(Role.Decoration);
        }

        protected override void Update(UiContext ui, SubMsg message) { }
    }

    internal static HeadlessHost Host(PageApp app, FontLibrary fonts)
    {
        var host = new HeadlessHost(app,
            new HeadlessOptions { Width = 420, Height = 400, Fonts = fonts, Render = false });
        host.Settle();
        return host;
    }

    [Test]
    public async Task EachProblemIsFoundWithItsLine()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new PageApp(broken: true);
        using HeadlessHost host = Host(app, fonts);
        List<ElementProblem> problems = host.Check();
        foreach (ElementProblem problem in problems)
        {
            Console.WriteLine(problem);
        }

        foreach ((string code, int line) in app.Lines)
        {
            ElementProblem? problem = problems.Find(candidate => candidate.Code == code);
            await Assert.That(problem).IsNotNull().Because(code);
            await Assert.That(problem!.SourceLine).IsEqualTo(line).Because(code);
            string where = $"tests/CushtyUI.Tests/ElementChecksTests.cs:{line}";
            await Assert.That(problem.Where).IsEqualTo(where).Because(code);
            await Assert.That(problem.Fix.Length).IsGreaterThan(0);
        }
        // Bold and Italic crowd each other: both are reported.
        await Assert.That(problems.Count(problem => problem.Code == "small-target")).IsEqualTo(2);
        await Assert.That(problems.Count).IsEqualTo(app.Lines.Count + 1);
    }

    // White text on a gradient from a deep blue to a pale one, on a dark page: it reads at one end and not the other.
    // The check used to skip a gradient's fill and measure against the page, which passed it.
    private sealed class GradientApp(bool readable) : App<SubMsg>
    {
        public int GradientLine;

        protected override void Render()
        {
            ColorF deep = new(0.05f, 0.10f, 0.45f), pale = new(0.70f, 0.85f, 1f);
            Root.Fill(new ColorF(0.1f, 0.1f, 0.1f, 1)).Pad(10);
            using (Column().Id(1).Size(200, 80).Pad(12)
                .LinearGradient(deep, readable ? pale.ReadableOn(ColorF.White) : pale, 90))
            {
                GradientLine = NextLine(); // the compiler's line: NativeAOT has no line numbers in stack frames
                Text("On a gradient").Id(1).TextColor(ColorF.White);
            }
        }

        // The line after the call, where the element it marks is made.
        private static int NextLine([CallerLineNumber] int line = 0) => line + 1;

        protected override void Update(UiContext ui, SubMsg message) { }
    }

    [Test]
    public async Task TextOnAGradientReadsAgainstBothEnds()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new GradientApp(readable: false);
        using var host = new HeadlessHost(app,
            new HeadlessOptions { Width = 420, Height = 400, Fonts = fonts, Render = false });
        host.Settle();
        List<ElementProblem> problems = host.Check();
        await Assert.That(problems.Count).IsEqualTo(1).Because(string.Join("\n", problems));
        await Assert.That(problems[0].Code).IsEqualTo("contrast");
        await Assert.That(problems[0].SourceLine).IsEqualTo(app.GradientLine);
        await Assert.That(problems[0].ToString()).Contains("where its gradient is lightest or darkest");

        // The pale end made dark enough for white: nothing to report.
        using var good = new HeadlessHost(new GradientApp(readable: true),
            new HeadlessOptions { Width = 420, Height = 400, Fonts = fonts, Render = false });
        good.Settle();
        await Assert.That(string.Join("\n", good.Check())).IsEqualTo("");
    }

    [Test]
    public async Task ThePageWrittenWellHasNone()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost host = Host(new PageApp(broken: false), fonts);
        List<ElementProblem> problems = host.Check();
        await Assert.That(string.Join("\n", problems)).IsEqualTo("");
    }
}
