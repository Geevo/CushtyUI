using System.Numerics;
using CushtyUI.Compositing;
using CushtyUI.Diagnostics;
using CushtyUI.Hosting;
using CushtyUI.Motion;
using CushtyUI.Platform;
using CushtyUI.Scene;
using CushtyUI.Text;
using CushtyUI.Text.FreeType;
using SceneT = CushtyUI.Scene.Scene;

namespace CushtyUI.Tests;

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

    // A space hangs past the line's end, wherever the line broke: it never starts the next line, makes one of its own,
    // or sends a word that fits to the next line.
    [Test]
    [Arguments("abcdefgh ij", 20, "abcd|efgh |ij")]
    [Arguments("abcdefghi jk", 15, "abc|def|ghi |jk")]
    [Arguments("aaaa bbbb cc", 45, "aaaa bbbb |cc")]
    [Arguments("abcd   ef", 20, "abcd   |ef")]
    [Arguments("abcd ", 20, "abcd ")]
    public async Task ASpaceHangsPastTheLinesEnd(string text, float width, string lines)
    {
        var layout = new TextLayout();
        layout.Layout(Shaper, text, Style(wrap: true), width);
        var broken = new List<string>();
        for (int line = 0; line < layout.LineCount; line++)
        {
            int end = line + 1 < layout.LineCount ? layout.Lines[line + 1].CharStart : text.Length;
            broken.Add(text[layout.Lines[line].CharStart..end]);
        }

        await Assert.That(string.Join("|", broken)).IsEqualTo(lines);
        await Assert.That(layout.Width).IsLessThanOrEqualTo(width);
    }

    [Test]
    public async Task TheCaretStaysInAFieldAfterSpacesThatHangPastIt()
    {
        var layout = new TextLayout();
        layout.Layout(Shaper, "abcd     ", Style(wrap: true), 20);
        await Assert.That(layout.CaretX(9, 0)).IsGreaterThan(20f);
        await Assert.That(Marks.CaretPlace(layout, 9, 0, 0, 20).X).IsEqualTo(20f);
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

    // Labels are placed in one window they share; what another has laid out for a caret or a selection stays its own.
    [Test]
    public async Task PlacingOneTextLeavesAnothersGlyphsAsTheyWere()
    {
        var read = new TextLayout();
        var placed = new TextLayout();
        read.Layout(Shaper, "abc", Style(), 0);
        placed.Layout(Shaper, "wxyz", Style(), 0);
        var output = new LayoutGlyph[4];
        read.Place(Shaper, 100, 10, ref output);
        LayoutGlyph[] before = [.. read.Glyphs];
        int count = placed.Place(Shaper, 100, 10, ref output);
        await Assert.That(count).IsEqualTo(4);
        await Assert.That(output[3].Glyph).IsEqualTo('z');
        await Assert.That(read.Glyphs.SequenceEqual(before)).IsTrue();
        await Assert.That(read.Glyphs[0].Glyph).IsEqualTo('a');
    }

    // A long text wrapped again at each width of a window being resized kept a copy of every glyph it had placed, 24
    // bytes each, which nothing read: they're laid out where the caller wants them.
    [Test, NotInParallel] // allocation counters
    public async Task PlacingALongTextKeepsNoCopyOfItsGlyphs()
    {
        var layout = new TextLayout();
        string text = string.Join(' ', Enumerable.Repeat("words enough to wrap", 500));
        layout.Layout(Shaper, text, Style(wrap: true), 200);
        var output = new LayoutGlyph[text.Length * 2];
        long before = GC.GetAllocatedBytesForCurrentThread();
        int count = layout.Place(Shaper, contentWidth: 200, contentHeight: 0, ref output);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        await Assert.That(count).IsEqualTo(text.Length);
        await Allocations.AssertNone(allocated);
    }

    // Where a line goes in its box is the same whether its glyphs are laid out there or were read before.
    [Test]
    [Arguments(TextAlign.Start, 0f, 0f)]
    [Arguments(TextAlign.Center, 40f, 10f)]
    [Arguments(TextAlign.End, 0f, 10f)]
    public async Task GlyphsArePlacedAsTheyWouldBeRead(TextAlign align, float wider, float taller)
    {
        var layout = new TextLayout();
        layout.Layout(Shaper, "aaaa bbbb cc\nd  ee", Style(wrap: true, align: align), 50);
        float width = 50 + wider;
        float height = layout.Height + taller;
        var output = new LayoutGlyph[4];
        int[]? lineEnds = [];
        int count = layout.Place(Shaper, width, height, ref output, ref lineEnds);
        LayoutGlyph[] read = [.. layout.Glyphs];
        await Assert.That(count).IsEqualTo(read.Length);
        for (int line = 0; line < layout.LineCount; line++)
        {
            TextLine textLine = layout.Lines[line];
            await Assert.That(lineEnds![line]).IsEqualTo(textLine.Start + textLine.Count);
            for (int i = textLine.Start; i < lineEnds[line]; i++)
            {
                LayoutGlyph expected = read[i];
                expected.X += layout.AlignOffset(line, width);
                expected.Y += layout.PlaceOffsetY(height);
                await Assert.That(output[i]).IsEqualTo(expected);
            }
        }
    }

    [Test]
    public async Task RichTextWithNoCharactersIsAsTallAsItsFirstRun()
    {
        var layout = new TextLayout();
        layout.Layout(Shaper, "", Style(), 0, [new TextRun(0, default, 20)]);
        await Assert.That((layout.LineCount, layout.Height)).IsEqualTo((1, 20f));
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

    [Test, NotInParallel("fonts")] // it asks what needs a new layout, as a font change does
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

    internal sealed class SpacedApp : App<PickMsg>
    {
        public int Selected;

        protected override void Render()
        {
            using (Column(id: 1).Pad(20).Gap(8).AlignItems(Align.Start))
            {
                Text("What should we build", id: 2).FontSize(30);
                Text("What should we build?", id: 3).FontSize(30).LetterSpacing(-0.75f);
                Text("Medium weight", id: 4, label: "Regular face").FontSize(14);
                Text("Medium weight", id: 5, label: "Bold face").FontSize(14).Font(FontId.Bold);
                using (ListBox(id: 6, label: "Threads"))
                {
                    for (int i = 0; i < 3; i++)
                    {
                        using (ListItem(i == Selected, new PickMsg(i), id: i).Height(40))
                        {
                            Text($"Thread {i}");
                        }
                    }
                }
            }
        }

        protected override void Update(UiContext ui, PickMsg message) => Selected = message.Row;
    }
}
