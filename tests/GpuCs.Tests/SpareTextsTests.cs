using System.Diagnostics;
using GpuCs.Text;
using GpuCs.UI;

namespace GpuCs.Tests;

public class SpareTextsTests
{
    // A layout that holds exactly this many characters, a multiple of four: its first text takes what it needs.
    private static TextLayout Holding(int length)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var shaper = new FontShaper(fonts);
        return Holding(shaper, length);
    }

    private static TextLayout Holding(ITextShaper shaper, int length)
    {
        var layout = new TextLayout();
        layout.Layout(shaper, new string('a', length), new TextStyle { Size = 14 }, 0);
        return layout;
    }

    [Test]
    public async Task ATextTakesTheSmallestThatHoldsIt()
    {
        var spares = new SpareTexts();
        TextLayout small = Holding(8), middle = Holding(20), large = Holding(100);
        spares.Add(middle);
        spares.Add(large);
        spares.Add(small);

        await Assert.That(spares.TakeFitting(12)).IsSameReferenceAs(middle);
        await Assert.That(spares.TakeFitting(12)).IsSameReferenceAs(large);
        await Assert.That(spares.TakeFitting(12)).IsNull();
        await Assert.That(spares.TakeLargest(200)).IsSameReferenceAs(small);
        await Assert.That(spares.TakeLargest(200)).IsNull();
        await Assert.That(spares.Count).IsEqualTo(0);
    }

    [Test]
    public async Task ALongTextTakesTheClosestOfThoseThatHoldIt()
    {
        var spares = new SpareTexts();
        TextLayout tooShort = Holding(140), close = Holding(200), longer = Holding(240), longest = Holding(700);
        spares.Add(longest);
        spares.Add(longer);
        spares.Add(close);
        spares.Add(tooShort);

        await Assert.That(spares.TakeFitting(180)).IsSameReferenceAs(close);
        await Assert.That(spares.TakeFitting(180)).IsSameReferenceAs(longer);
        await Assert.That(spares.TakeFitting(180)).IsSameReferenceAs(longest);
        await Assert.That(spares.TakeFitting(180)).IsNull();
        await Assert.That(spares.TakeFitting(130)).IsSameReferenceAs(tooShort);
    }

    private static string RowText(int row) => $"Row {row}, with more to say than a label has";

    [Test]
    public async Task ATextIsGivenTheSpareThatHeldIt()
    {
        var spares = new SpareTexts();
        using FontLibrary fonts = Headless.BundledFonts();
        using var shaper = new FontShaper(fonts);
        var style = new TextStyle { Size = 14 };
        var layouts = new TextLayout[200];
        for (int i = 0; i < layouts.Length; i++)
        {
            layouts[i] = new TextLayout();
            layouts[i].Layout(shaper, RowText(i), style, 0);
            spares.Add(layouts[i]);
        }

        const string UnshapedText = "Kept as text alone, with no fonts to shape it";
        var unshaped = new TextLayout();
        unshaped.KeepText(UnshapedText);
        spares.Add(unshaped);

        await Assert.That(spares.TakeSame(RowText(7), style with { Size = 15 })).IsNull();
        await Assert.That(spares.TakeSame(UnshapedText, style)).IsNull();
        await Assert.That(spares.TakeSame(RowText(200), style)).IsNull();
        // From the middle, the newest and the oldest, and those taken by size meanwhile are no longer found.
        foreach (int row in new[] { 100, 199, 0, 57 })
        {
            await Assert.That(spares.TakeSame(RowText(row), style)).IsSameReferenceAs(layouts[row]);
            await Assert.That(spares.TakeSame(RowText(row), style)).IsNull();
        }

        int left = spares.Count;
        var bySize = new HashSet<TextLayout>();
        while (spares.TakeFitting(0) is { } taken)
        {
            bySize.Add(taken);
        }

        await Assert.That(bySize.Count).IsEqualTo(left);
        await Assert.That(left).IsEqualTo(layouts.Length + 1 - 4);
        await Assert.That(spares.TakeSame(RowText(8), style)).IsNull();

        spares.Add(layouts[3]);
        await Assert.That(spares.TakeSame(RowText(3), style)).IsSameReferenceAs(layouts[3]);
    }

    [Test]
    public async Task ALongTextIsLeftForItselfByAShortOne()
    {
        var spares = new SpareTexts();
        TextLayout body = Holding(400);
        spares.Add(body);

        await Assert.That(spares.TakeFitting(6)).IsNull();
        await Assert.That(spares.TakeFitting(90)).IsNull();
        await Assert.That(spares.TakeLargest(6)).IsNull();
        await Assert.That(spares.TakeFitting(300)).IsSameReferenceAs(body);
    }

    [Test]
    public async Task ATrimKeepsWhatIsLeftFoundByText()
    {
        var spares = new SpareTexts();
        for (int length = 36; length <= 112; length += 4)
        {
            spares.Add(Holding(length));
        }

        spares.Trim(kept: 5, ofEach: 1);

        var style = new TextStyle { Size = 14 };
        await Assert.That(spares.TakeSame(new string('a', 112), style)).IsNull();
        await Assert.That(spares.TakeSame(new string('a', 40), style)).IsNotNull();
        await Assert.That(spares.Count).IsEqualTo(4);
    }

    private const string Body =
        "A message long enough to be broken into several lines at the widths it is shown at here.";

    private enum Shown { Messages, Nothing }

    private static void Render(ElementTree<Msg> tree, Ui<Msg> ui, Shown page, float width, float size = 14)
    {
        ui.Reset(width, 400);
        if (page == Shown.Messages)
        {
            using (ui.Column(id: "messages").FillWidth())
            {
                for (int row = 0; row < 20; row++)
                {
                    ui.Text(Body, id: row).Wrap().FontSize(size);
                }

                using (ui.Paragraph(id: "styled").Wrap())
                {
                    ui.Span("Some of it is ");
                    ui.Span("bold, and all of it wraps as the rest does").Bold();
                }
            }
        }
        else
        {
            ui.Box(id: "nothing").Height(20);
        }

        tree.Update(ui, 0);
    }

    // Where every element of the page is, to compare with a page shown for the first time.
    private static string Places(ElementTree<Msg> tree)
    {
        var places = new System.Text.StringBuilder();
        for (int row = 0; row < 20; row++)
        {
            tree.TryGetLaidOutBounds(row, out RectF bounds);
            places.Append(bounds).Append(' ');
        }

        tree.TryGetLaidOutBounds("styled", out RectF styled);
        return places.Append(styled).ToString();
    }

    [Test]
    public async Task APageComeBackToIsNotShapedAgainAndLooksTheSame()
    {
        var shaper = new FakeShaper();
        var sink = new RecordingSink();
        var tree = new ElementTree<Msg>(sink) { Motion = MotionMode.Off, Shaper = shaper };
        var ui = new Ui<Msg>();
        Render(tree, ui, Shown.Messages, 300);
        string before = Places(tree);
        tree.TryGetLaidOutBounds(0, out RectF first);
        await Assert.That(first.Height).IsGreaterThan(30); // broken into lines
        int glyphs = sink.Glyphs;
        Render(tree, ui, Shown.Nothing, 300);

        shaper.ShapeCalls = 0;
        sink.Reset();
        Render(tree, ui, Shown.Messages, 300);
        await Assert.That(shaper.ShapeCalls).IsEqualTo(0);
        await Assert.That(sink.Glyphs).IsEqualTo(glyphs);
        await Assert.That(Places(tree)).IsEqualTo(before);
    }

    [Test]
    public async Task APageComeBackToAtAnotherWidthOrSizeIsLaidOutForIt()
    {
        var shaper = new FakeShaper();
        foreach ((float width, float size) in new[] { (180f, 14f), (900f, 14f), (300f, 20f) })
        {
            var tree = new ElementTree<Msg>(new RecordingSink()) { Motion = MotionMode.Off, Shaper = shaper };
            var ui = new Ui<Msg>();
            Render(tree, ui, Shown.Messages, 300);
            Render(tree, ui, Shown.Nothing, 300);
            Render(tree, ui, Shown.Messages, width, size);

            var first = new ElementTree<Msg>(new RecordingSink()) { Motion = MotionMode.Off, Shaper = shaper };
            Render(first, new Ui<Msg>(), Shown.Messages, width, size);
            await Assert.That(Places(tree)).IsEqualTo(Places(first));
        }
    }

    [Test]
    public async Task ATrimKeepsAFewOfEachSize()
    {
        var spares = new SpareTexts();
        for (int i = 0; i < 20; i++)
        {
            spares.Add(Holding(8));
            spares.Add(Holding(40));
            spares.Add(Holding(200));
        }

        spares.Trim(kept: 10, ofEach: 4);

        await Assert.That(spares.Count).IsEqualTo(10);
        await Assert.That(spares.TakeFitting(100)).IsNotNull();
        await Assert.That(spares.TakeFitting(100)).IsNotNull();
        await Assert.That(spares.TakeFitting(100)).IsNull();
        for (int i = 0; i < 8; i++)
        {
            await Assert.That(spares.TakeFitting(1)).IsNotNull();
        }

        await Assert.That(spares.TakeFitting(1)).IsNull();
        await Assert.That(spares.Count).IsEqualTo(0);
    }

    // A page of thousands of texts replaced by another: each new text once looked through every spare. That took
    // 1.6 billion looks here, seconds of them; a lookup by size takes a few milliseconds in all.
    [Test, NotInParallel] // timed
    public async Task FindingOneCostsTheSameHoweverManyThereAre()
    {
        const int Texts = 40_000;
        var spares = new SpareTexts();
        using FontLibrary fonts = Headless.BundledFonts();
        using var shaper = new FontShaper(fonts);
        for (int i = 0; i < Texts; i++)
        {
            spares.Add(Holding(shaper, 4));
        }

        int found = 0;
        long start = Stopwatch.GetTimestamp();
        for (int i = 0; i < Texts; i++)
        {
            found += spares.TakeFitting(30) == null ? 0 : 1;
        }

        double milliseconds = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        await Assert.That(found).IsEqualTo(0);
        await Assert.That(milliseconds).IsLessThan(200);
    }
}
