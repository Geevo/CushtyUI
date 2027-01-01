using CushtyUI.Diagnostics;
using CushtyUI.Hosting;
using CushtyUI.Text;

namespace CushtyUI.Tests;

// New words that take the room the old ones took move nothing, so nothing else is laid out. Each way a text's box can
// still move is on the page here, and the page after a change has to be the one a new window makes. The language is the
// process's, so each test runs alone and puts English back.
[NotInParallel]
public class TextPlaceTests
{
    private const int Width = 480;
    private const int Height = 700;

    // Words of many widths, some with letters a fallback font draws, on a line of another height.
    private static readonly string[] Words =
        ["1", "11", "27.50", "99.99", "Hello", "Wg", "a longer label", "", "日本", "ไทย", "שלום", "a b c d e f g h"];

    private sealed class MixedPage(int seed) : App<SubMsg>
    {
        private const int Blocks = 14;
        public readonly int[] Said = new int[Blocks * 5];
        public float PageWidth = 440;

        public void Rerender() => Invalidate();

        protected override void Render()
        {
            var random = new Random(seed); // the same page each render, with other words
            using (Column(id: "page").Width(PageWidth).Pad(6).Gap(4).ScrollY())
            {
                for (int block = 0; block < Blocks; block++)
                {
                    using (Container(random, block))
                    {
                        for (int cell = 0; cell < 5; cell++)
                        {
                            Cell(random, block, cell);
                        }
                    }
                }
            }
        }

        private Container<SubMsg> Container(Random random, int block)
        {
            Align align = (Align)random.Next(6);
            Container<SubMsg> container = random.Next(5) switch
            {
                0 => Grid(id: block).Columns(Track.Auto, Track.Fr(1), Track.Auto).Gap(3),
                1 => Row(id: block).WrapItems().Gap(3),
                2 => Column(id: block).Gap(2).AlignItems(align == Align.Baseline ? Align.End : align),
                _ => Row(id: block).Gap(3).AlignItems(align),
            };
            if (random.Next(3) == 0)
            {
                container.SelfStart(); // as wide as what's in it
            }

            return container.Fill(Colors.Well);
        }

        private void Cell(Random random, int block, int cell)
        {
            string words = Words[Said[(block * 5) + cell] % Words.Length];
            Element<SubMsg> text = Text(words, id: cell).FontSize(10 + random.Next(8)).Fill(Colors.Surface);
            switch (random.Next(12))
            {
                case 0:
                    text.Width(40).Height(20).Center();
                    break;
                case 1:
                    text.Width(40);
                    break;
                case 2:
                    text.Height(24);
                    break;
                case 3:
                    text.WidthOfParent(0.2f);
                    break;
                case 4:
                    text.Share();
                    break;
                case 5:
                    text.Grow();
                    break;
                case 6:
                    text.Shrink().Ellipsis();
                    break;
                case 7:
                    text.MinWidth(50);
                    break;
                case 8:
                    text.MaxWidth(30).Ellipsis();
                    break;
                case 9:
                    text.Wrap().MaxWidth(60);
                    break;
                case 10:
                    text.Wrap().Width(50).Height(30);
                    break;
                default:
                    break; // as large as its words
            }
        }

        protected override void Update(UiContext ui, SubMsg message) { }
    }

    private static MixedPage Page(int seed, MixedPage? like = null)
    {
        var page = new MixedPage(seed) { Motion = MotionMode.Off };
        like?.Said.CopyTo(page.Said, 0);
        page.PageWidth = like?.PageWidth ?? page.PageWidth;
        return page;
    }

    private static HeadlessHost Window(MixedPage page, FontLibrary fonts, float textScale)
    {
        var host = new HeadlessHost(
            page, new HeadlessOptions { Width = Width, Height = Height, Fonts = fonts, TextScale = textScale });
        host.Settle();
        return host;
    }

    [Test]
    [Arguments(1, 1f, "en")]
    [Arguments(2, 1f, "en")]
    [Arguments(3, 1f, "pseudo-rtl")]
    [Arguments(4, 1.5f, "en")]
    [Arguments(5, 1.25f, "pseudo-rtl")]
    public async Task NewWordsLandWhereANewWindowPutsThem(int seed, float textScale, string language)
    {
        AppLanguage.Set(language);
        try
        {
            await CompareWithNewWindows(seed, textScale);
        }
        finally
        {
            AppLanguage.Set("en");
        }
    }

    private static async Task CompareWithNewWindows(int seed, float textScale)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        MixedPage page = Page(seed);
        using HeadlessHost host = Window(page, fonts, textScale);
        var random = new Random(seed);
        for (int step = 0; step < 25; step++)
        {
            for (int change = random.Next(1, 8); change > 0; change--)
            {
                page.Said[random.Next(page.Said.Length)] = random.Next(Words.Length);
            }

            // Now and then what it's in changes with it.
            page.PageWidth = random.Next(4) == 0 ? random.Next(250, 460) : page.PageWidth;
            page.Rerender();
            host.Settle();

            using HeadlessHost made = Window(Page(seed, page), fonts, textScale);
            ImageDiff diff = ImageDiff.Compare(made.Capture(), host.Capture(), tolerance: 0);
            await Assert.That(diff.Within).IsTrue().Because($"step {step}: {diff}");
        }
    }

    private sealed class Counter : App<SubMsg>
    {
        public double Value = 12.25;

        public void Rerender() => Invalidate();

        protected override void Render()
        {
            using (Row().Gap(4))
            {
                Text($"{Value:F2}", id: "value").Width(60).Height(20);
                for (int i = 0; i < 20; i++)
                {
                    Text("Label", id: i);
                }
            }
        }

        protected override void Update(UiContext ui, SubMsg message) { }
    }

    [Test]
    public async Task ANumberInAColumnOfItsOwnWidthLaysNothingElseOut()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new Counter { Motion = MotionMode.Off };
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 600, Height = 100, Fonts = fonts });
        host.Settle();
        app.Value = 98.75;
        app.Rerender();
        host.Pump();

        await Assert.That(app.Tree.LastMeasured).IsEqualTo(0);
        await Assert.That(app.Tree.LastArranged).IsEqualTo(1);
    }
}
