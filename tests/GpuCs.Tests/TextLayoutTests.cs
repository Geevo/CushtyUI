using System.Numerics;
using GpuCs.Compositing;
using GpuCs.Desktop;
using GpuCs.Diagnostics;
using GpuCs.Motion;
using GpuCs.Platform;
using GpuCs.Scene;
using GpuCs.Text;
using GpuCs.Text.FreeType;
using GpuCs.UI;
using SceneT = GpuCs.Scene.Scene;

namespace GpuCs.Tests;

/// <summary>Text layout on its own: wrapping, breaking, ellipsis, alignment and letter spacing.</summary>
public class TextLayoutTests
{
    private static readonly FakeShaper Shaper = new();

    private static TextStyle Style(bool wrap = false, bool ellipsis = false, TextAlign align = TextAlign.Start) =>
        new() { Size = 10, Wrap = wrap, Ellipsis = ellipsis, Align = align };

    [Test]
    public async Task WrapsAtSpacesAndIgnoresTrailingSpaceWidth()
    {
        var layout = new TextLayout();
        layout.Layout(Shaper, "aaaa bbbb cc", Style(wrap: true), wrapWidth: 50); // 5 px per char
        await Assert.That(layout.LineCount).IsEqualTo(2);
        await Assert.That(layout.Lines[0].Width).IsEqualTo(45f);   // "aaaa bbbb" without the trailing space
        await Assert.That(layout.Lines[1].Width).IsEqualTo(10f);   // "cc"
        await Assert.That(layout.Height).IsEqualTo(20f);           // 2 lines × (8 + 2)
        await Assert.That(layout.Width).IsEqualTo(45f);
    }

    [Test]
    public async Task BreaksLongWordsAndHardNewlines()
    {
        var layout = new TextLayout();
        layout.Layout(Shaper, "abcdefghij\nxy", Style(wrap: true), wrapWidth: 20);
        await Assert.That(layout.LineCount).IsEqualTo(4); // abcd / efgh / ij / xy
        await Assert.That(layout.Glyphs.Length).IsEqualTo(12);
    }

    [Test]
    public async Task EllipsisTruncatesToTheBox()
    {
        var layout = new TextLayout();
        layout.Layout(Shaper, "abcdefghij", Style(ellipsis: true), 0);
        var output = new LayoutGlyph[4];
        int count = layout.Place(Shaper, contentWidth: 30, contentHeight: 10, ref output);
        // 30 px holds the ellipsis (5) plus 5 glyphs of 5 px.
        await Assert.That(count).IsEqualTo(6);
        await Assert.That(output[5].Glyph).IsEqualTo('…');
        await Assert.That(output[5].X + output[5].Advance).IsLessThanOrEqualTo(30f);
    }

    // A path cut at its end loses the folder's own name: the start can give way instead, or the middle, keeping both
    // ends. 30 px holds five 5 px glyphs and the ellipsis.
    [Test]
    [Arguments(EllipsisAt.End, "abcde…")]
    [Arguments(EllipsisAt.Start, "…fghij")]
    [Arguments(EllipsisAt.Middle, "ab…hij")]
    public async Task AnEllipsisCutsTheEndTheStartOrTheMiddle(EllipsisAt at, string shown)
    {
        var layout = new TextLayout();
        layout.Layout(Shaper, "abcdefghij", Style(ellipsis: true) with { EllipsisAt = at }, 0);
        var output = new LayoutGlyph[4];
        int count = layout.Place(Shaper, contentWidth: 30, contentHeight: 10, ref output);
        LayoutGlyph[] placed = [.. output.Take(count).OrderBy(glyph => glyph.X)];
        string text = new([.. placed.Select(glyph => (char)glyph.Glyph)]);
        await Assert.That(text).IsEqualTo(shown);
        for (int i = 0; i < placed.Length; i++)
        {
            await Assert.That(placed[i].X).IsEqualTo(i * 5f).Because($"{text} at {i}");
        }
    }

    // A tab was the font's missing glyph, one box wide: a Makefile read "□cargo build". It reaches the next stop,
    // tabSize spaces apart (8 unless set), drawn as a space. A space is 5 px here.
    [Test]
    [Arguments("a\tb", 4, 20f)]
    [Arguments("abcd\tb", 4, 40f)]
    [Arguments("abc\tb", 4, 20f)]
    [Arguments("a\tb", 0, 40f)]
    public async Task ATabReachesTheNextStop(string text, int tabSize, float lastX)
    {
        var layout = new TextLayout();
        layout.Layout(Shaper, text, Style() with { TabSize = (byte)tabSize }, 0);
        var output = new LayoutGlyph[8];
        int count = layout.Place(Shaper, contentWidth: 200, contentHeight: 10, ref output);
        LayoutGlyph last = output[count - 1];
        await Assert.That((char)last.Glyph).IsEqualTo('b');
        await Assert.That(last.X).IsEqualTo(lastX);
        await Assert.That((char)output[text.IndexOf('\t')].Glyph).IsEqualTo(' ');
    }

    [Test]
    public async Task AlignmentAndVerticalCentring()
    {
        var layout = new TextLayout();
        layout.Layout(Shaper, "ab", Style(align: TextAlign.Center), 0);
        var output = new LayoutGlyph[4];
        layout.Place(Shaper, contentWidth: 100, contentHeight: 30, ref output);
        await Assert.That(output[0].X).IsEqualTo(45f);   // (100 - 10) / 2
        await Assert.That(output[0].Y).IsEqualTo(18f);   // baseline 8 + (30 - 10) / 2
    }

    [Test]
    public async Task UnchangedInputsNeedNoLayout()
    {
        var layout = new TextLayout();
        TextStyle style = Style();
        layout.Layout(Shaper, "hello", style, 0);
        await Assert.That(layout.NeedsLayout("hello", style, 0)).IsFalse();
        await Assert.That(layout.NeedsLayout("hellp", style, 0)).IsTrue();
        await Assert.That(layout.NeedsLayout("hello", style with { Size = 11 }, 0)).IsTrue();
    }

    [Test]
    public async Task ARunsPaddingGoesBeforeItsFirstCharacterAndAfterItsLast()
    {
        var layout = new TextLayout();
        TextRun[] runs =
        [
            new(3, FontId.Regular, 10),
            new(5, FontId.Regular, 10, PadStart: 4, PadEnd: 4),
            new(8, FontId.Regular, 10),
        ];
        // "ab cd ef", 5 px a character, "cd" padded 4 px each side.
        layout.Layout(Shaper, "ab cd ef", new TextStyle { Size = 10 }, 0, runs);
        await Assert.That(layout.Width).IsEqualTo(48f);
        await Assert.That(layout.Glyphs[3].X).IsEqualTo(19f);
        await Assert.That(layout.Glyphs[5].X).IsEqualTo(33f);
    }

    [Test]
    public async Task LetterSpacingGoesAfterEveryCharacterAsInCss()
    {
        var layout = new TextLayout();
        layout.Layout(Shaper, "abcd", new TextStyle { Size = 10 }, 0); // 5 px a character
        await Assert.That(layout.Width).IsEqualTo(20f);

        layout.Layout(Shaper, "abcd", new TextStyle { Size = 10, LetterSpacing = -0.75f }, 0);
        float fourth = layout.Glyphs[3].X;
        await Assert.That(layout.Width).IsEqualTo(17f);
        await Assert.That(fourth).IsEqualTo(12.75f);
    }

    [Test]
    public async Task LetterSpacingWrapsAtTheWidthItMakes()
    {
        var layout = new TextLayout();
        // Four 5 px characters fit 20 px on one line; spaced 1 px apart they're 24 px, so the line breaks.
        layout.Layout(Shaper, "ab c", new TextStyle { Size = 10, Wrap = true }, wrapWidth: 20);
        int unspaced = layout.LineCount;
        layout.Layout(Shaper, "ab c", new TextStyle { Size = 10, Wrap = true, LetterSpacing = 1 }, wrapWidth: 20);
        await Assert.That(unspaced).IsEqualTo(1);
        await Assert.That(layout.LineCount).IsEqualTo(2);
    }

    [Test]
    public async Task ANamedLetterSpacingAndFontReachTheText()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SpacedApp { Theme = Theme.Dark };
        using var host = new HeadlessHost(app,
            new HeadlessOptions { Width = 800, Height = 600, Fonts = fonts, Render = false });
        host.Settle();

        // 20 characters at -0.75 take 15 px off, more than the question mark the spaced one adds (about 10 px at 30).
        float plain = host.Find("What should we build").Bounds.Width;
        float spaced = host.Find("What should we build?").Bounds.Width;
        await Assert.That(spaced).IsLessThan(plain + 2);

        // The same text in the bold face is wider: the setting reached the text.
        float regular = host.Find("Regular face").Bounds.Width;
        float bold = host.Find("Bold face").Bounds.Width;
        await Assert.That(bold).IsGreaterThan(regular + 2);
    }

    internal sealed class SpacedApp : UiApp<PickMsg>
    {
        public int Selected;

        protected override void Render(Ui<PickMsg> ui)
        {
            using (ui.Column(key: 1, padding: 20, gap: 8, alignItems: Align.Start))
            {
                ui.Text("What should we build", key: 2, fontSize: 30);
                ui.Text("What should we build?", key: 3, fontSize: 30, letterSpacing: -0.75f);
                ui.Text("Medium weight", key: 4, label: "Regular face", fontSize: 14);
                ui.Text("Medium weight", key: 5, label: "Bold face", fontSize: 14, font: FontId.Bold);
                using (ui.ListBox(key: 6, label: "Threads"))
                {
                    for (int i = 0; i < 3; i++)
                    {
                        using (ui.ListItem(i == Selected, new PickMsg(i), key: i, height: 40))
                        {
                            ui.Text($"Thread {i}");
                        }
                    }
                }
            }
        }

        protected override void Update(UiContext ui, PickMsg message) => Selected = message.Row;
    }
}
