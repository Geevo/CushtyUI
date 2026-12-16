using System.Numerics;
using GpuCs.Compositing;
using GpuCs.Hosting;
using GpuCs.Text;
using GpuCs.UI;

namespace GpuCs.Tests;

public class FieldMarksTests
{
    // A colour as a squiggle carries it: 0xRRGGBB, each channel rounded half up.
    private static int Packed(ColorF color) => (Channel(color.R) << 16) | (Channel(color.G) << 8) | Channel(color.B);

    private static int Channel(float value) => (int)((value * 255) + 0.5f);

    // A field's marks are wavy lines under their stretches of its text, each in its kind's colour from the theme; a
    // mark that wraps onto the next line is one squiggle a line, and marks taken away take their squiggles with them.
    [Test]
    public async Task AFieldDrawsItsMarksAsSquigglesInTheirKindsColours()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        const string Source = "let total = undefinedName;\nwarn here and then a long stretch that wraps onto the next";
        var code = new TextEditor() { Multiline = true };
        code.SetText(Source);
        int wrapped = Source.IndexOf("a long", StringComparison.Ordinal);
        TextMark[]? marks =
        [
            new(Source.IndexOf("undefinedName", StringComparison.Ordinal), 13),
            new(Source.IndexOf("warn", StringComparison.Ordinal), 4, NoticeKind.Warning),
            new(wrapped, Source.Length - wrapped, NoticeKind.Info),
        ];
        ColorF error = default, warning = default, accent = default;
        var app = new SceneApp(ui =>
        {
            error = ui.Theme.Error;
            warning = ui.Theme.Warning;
            accent = ui.Theme.Accent;
            ui.Root.Pad(16);
            ui.TextField(code, "Code").Id(1).Size(300, 140).Label("Code").TextMarks(marks);
        });
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 200, Fonts = fonts });
        host.Settle();

        int visual = host.Find("Code", Role.TextField).VisualId;
        var squiggles = new Vector4[8];
        int count = host.Compositor.GetTextRects(visual, CommandKind.SpellRect, squiggles);
        int[] inks = [.. squiggles.Take(count).Select(squiggle => (int)squiggle.W - 1)];
        int[] expected = [Packed(error), Packed(warning), Packed(accent), Packed(accent)];
        await Assert.That(string.Join(",", inks)).IsEqualTo(string.Join(",", expected));
        // the wrapped mark: a squiggle on each of its two lines, the second lower
        await Assert.That(squiggles[3].Y).IsGreaterThan(squiggles[2].Y);
        await Assert.That(squiggles[0].Z).IsGreaterThan(squiggles[1].Z);

        marks = null;
        app.Rerender();
        host.Settle();
        await Assert.That(host.Compositor.GetTextRects(visual, CommandKind.SpellRect, squiggles)).IsEqualTo(0);
    }

    // A field that becomes plain text with the same words takes its squiggles and its matches with it.
    [Test]
    public async Task AFieldThatBecomesPlainTextLeavesNoMarksOnIt()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var note = new TextEditor();
        note.SetText("our synergy");
        bool editing = true;
        var app = new SceneApp(ui =>
        {
            if (editing)
            {
                ui.TextField(note, "Note").Id(1).Width(200).TextMatches([new TextMatch(0, 3)]).Spellcheck();
            }
            else
            {
                ui.Text("our synergy").Id(1);
            }
        })
        {
            Spelling = new HouseStyle(),
        };
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 100, Fonts = fonts });
        host.Settle();
        int before = Marked(host);

        editing = false;
        app.Rerender();
        host.Settle();

        await Assert.That(before).IsEqualTo(2);
        await Assert.That(Marked(host)).IsEqualTo(0);
    }

    private static int Marked(HeadlessHost host) =>
        host.Compositor.CountRects(CommandKind.SpellRect) + host.Compositor.CountRects(CommandKind.MatchRect);
}
