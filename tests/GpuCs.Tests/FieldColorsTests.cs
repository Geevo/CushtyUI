using GpuCs.Hosting;
using GpuCs.Text;
using GpuCs.UI;

namespace GpuCs.Tests;

public class FieldColorsTests
{
    private static readonly ColorF Keyword = ColorF.FromRgb(0xC0_30_30);
    private static readonly ColorF Number = ColorF.FromRgb(0x20_60_D0);
    private static readonly ColorF Name = ColorF.FromRgb(0x20_A0_40);

    // A text field colours stretches of its text in its own glyphs: each glyph has the colour of the run holding the
    // character it came from, so the Hebrew word on a mixed-direction line is coloured as the Latin ones are, and
    // text in no run, or in a run past the colours given, has the field's own colour.
    [Test]
    public async Task AFieldColoursEachGlyphByTheRunItsCharacterIsIn()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        const string Source = "let x = 1;\nname שלום abc";
        var code = new TextEditor() { Multiline = true };
        code.SetText(Source);
        StyledRun[] runs =
        [
            new(0, 3, 0),   // let
            new(8, 1, 1),   // 1
            new(11, 4, 3),  // name: a look past the colours given
            new(16, 4, 2),  // the Hebrew word
            new(21, 3, 2),  // abc
        ];
        var app = new SceneApp(ui =>
        {
            ui.Root.Pad(16);
            ui.TextField(code, "Code").Id(1).Size(300, 100).Label("Code").TextColors(runs, [Keyword, Number, Name]);
        });
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 200, Fonts = fonts });
        host.Settle();

        int visual = host.Find("Code", Role.TextField).VisualId;
        (int glyphs, _, _) = host.Compositor.GetTextRun(visual);
        var inks = Enumerable.Range(0, glyphs).Select(glyph => host.Compositor.GetGlyphInk(visual, glyph)).ToList();
        await Assert.That(inks.Count(ink => ink == 0xC03030)).IsEqualTo(3);
        await Assert.That(inks.Count(ink => ink == 0x2060D0)).IsEqualTo(1);
        await Assert.That(inks.Count(ink => ink == 0x20A040)).IsEqualTo(7);

        // The line does run both ways: the Hebrew word's glyphs, and only they, are right to left.
        LayoutGlyph[] laid = app.Tree.GetTextLayout(visual)!.Glyphs.ToArray();
        bool rightToLeftIsHebrew = laid.All(glyph => glyph.Level % 2 == 1 == glyph.Cluster is >= 16 and < 20);
        await Assert.That(rightToLeftIsHebrew).IsTrue();

        await Assert.That(inks.Count(ink => ink >= 0)).IsEqualTo(11);
        await Assert.That(host.Find("Code", Role.TextField).Value).IsEqualTo(Source);
    }

    // A multiline field numbers its lines in a gutter at its left: one number a line of its text however many rows
    // it wraps onto, the caret's line in the accent colour as the caret moves (no render needed), the text moved right
    // to make room. The numbers are glyphs of the field's text drawn with it, not text: its value is unchanged.
    [Test]
    public async Task AFieldNumbersItsLinesAndTheCaretsLineIsTheAccentColour()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        string wrapped = string.Concat(Enumerable.Repeat("a line long enough to wrap in the field ", 3));
        string source = $"first\n{wrapped}\nthird";
        var code = new TextEditor() { Multiline = true };
        code.SetText(source);
        bool numbered = false;
        ColorF accent = default, muted = default;
        var app = new SceneApp(ui =>
        {
            accent = ui.Theme.Accent;
            muted = ui.Theme.MutedText;
            ui.Root.Pad(16);
            ui.TextField(code, "Code").Id(1).Size(300, 200).Label("Code").LineNumbers(numbered);
        });
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 260, Fonts = fonts });
        host.Settle();
        int visual = host.Find("Code", Role.TextField).VisualId;
        host.TypeInto("Code", "");
        host.Key(Keys.End, KeyModifiers.Ctrl);
        host.Settle();
        (int plain, _, _) = host.Compositor.GetTextRun(visual);
        RectF caretPlain = CaretAt(host);

        numbered = true;
        app.Rerender();
        host.Settle();
        TextLayout layout = app.Tree.GetTextLayout(visual)!;
        await Assert.That(layout.LineCount).IsGreaterThan(3);
        (int glyphs, _, _) = host.Compositor.GetTextRun(visual);
        await Assert.That(glyphs).IsEqualTo(plain + 3);
        await Assert.That(CaretAt(host).X).IsGreaterThan(caretPlain.X + 12);
        await Assert.That(host.Find("Code", Role.TextField).Value).IsEqualTo(source);

        // The numbers come after the text, line 1's first: the run's last three glyphs, one digit each.
        int first = glyphs - 3, second = glyphs - 2, third = glyphs - 1;
        int Ink(int glyph) => host.Compositor.GetGlyphInk(visual, glyph);
        int accentInk = Pack(accent), mutedInk = Pack(muted);
        await Assert.That(code.Caret).IsEqualTo(source.Length);
        await Assert.That((Ink(first), Ink(second), Ink(third))).IsEqualTo((mutedInk, mutedInk, accentInk));
        await Assert.That(Ink(0)).IsEqualTo(-1);

        host.Key(Keys.Home, KeyModifiers.Ctrl);
        host.Settle();
        await Assert.That((Ink(first), Ink(second), Ink(third))).IsEqualTo((accentInk, mutedInk, mutedInk));
        await Assert.That(host.Check()).IsEmpty();
    }

    // Numbers in the padding leave the text where the padding puts it, as a page of the same text beside it without
    // numbers: the caret at the start of a line is where it was with none. A padding too narrow for them grows to fit
    // them, with room before them.
    [Test]
    public async Task NumbersInThePaddingLeaveTheTextWhereItWas()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var code = new TextEditor() { Multiline = true };
        code.SetText("one\ntwo\nthree");
        bool numbered = false;
        float start = 60;
        var app = new SceneApp(ui =>
        {
            ui.TextField(code, "Code").Id(1).Size(300, 200).Label("Code").PadStart(start)
                .LineNumbers(numbered, inPadding: true);
        });
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 260, Fonts = fonts });
        host.Settle();
        host.TypeInto("Code", "");
        host.Key(Keys.Home, KeyModifiers.Ctrl);
        host.Settle();
        float plain = CaretAt(host).X;

        numbered = true;
        app.Rerender();
        host.Settle();
        await Assert.That(CaretAt(host).X).IsEqualTo(plain);

        start = 2;
        app.Rerender();
        host.Settle();
        float field = host.Find("Code", Role.TextField).Bounds.X;
        await Assert.That(CaretAt(host).X - field).IsGreaterThan(20f);
    }

    private static RectF CaretAt(HeadlessHost host)
    {
        host.Compositor.TryGetCaret(out _, out System.Numerics.Vector3 caret);
        return new RectF(caret.X, caret.Y, 1, caret.Z);
    }

    private static int Pack(ColorF color)
    {
        static int Channel(float value) => (int)((Math.Clamp(value, 0, 1) * 255) + 0.5f);

        return (Channel(color.R) << 16) | (Channel(color.G) << 8) | Channel(color.B);
    }
}
