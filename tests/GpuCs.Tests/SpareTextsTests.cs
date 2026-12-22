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
        await Assert.That(spares.TakeLargest()).IsSameReferenceAs(small);
        await Assert.That(spares.TakeLargest()).IsNull();
        await Assert.That(spares.Count).IsEqualTo(0);
    }

    [Test]
    public async Task ALongTextTakesTheClosestOfThoseThatHoldIt()
    {
        var spares = new SpareTexts();
        TextLayout tooShort = Holding(140), close = Holding(200), longer = Holding(240), longest = Holding(1000);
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
