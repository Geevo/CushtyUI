using GpuCs.Hosting;
using GpuCs.Motion;
using GpuCs.Text;
using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>What few elements have is kept beside them, for those that have it and only while they do.</summary>
public class RarePartsTests
{
    private sealed class PartsApp : App
    {
        public bool Plain = true;

        protected override void Render()
        {
            using (Column(id: "page").Gap(8).Pad(8))
            {
                for (int row = 0; row < 20; row++)
                {
                    if (Plain)
                    {
                        Box(id: row).Size(40, 10).Fill(Colors.Accent);
                    }
                    else
                    {
                        Box(id: 100 + row).Size(40, 10).Fill(Colors.Accent).Shadow(Colors.PopupShadow).Rotate(0.2f);
                    }
                }
            }
        }
    }

    [Test]
    public async Task ARemovedElementsPartsGoWithItAndItsPlaceIsTakenPlain()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new PartsApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 200, Height = 400, Fonts = fonts });
        host.Settle();
        byte[] plain = [.. host.Capture().Pixels];
        int before = app.Tree.RareParts;

        app.Plain = false;
        app.Invalidate();
        host.Settle();
        await Assert.That(app.Tree.RareParts).IsGreaterThanOrEqualTo(before + 40);
        await Assert.That(host.Capture().Pixels.AsSpan().SequenceEqual(plain)).IsFalse();

        app.Plain = true;
        app.Invalidate();
        host.Settle();
        await Assert.That(app.Tree.RareParts).IsEqualTo(before);
        await Assert.That(host.Capture().Pixels.AsSpan().SequenceEqual(plain)).IsTrue();
    }

    [Test]
    public async Task AListLetGoIsTheNextOnesAndBlank()
    {
        VirtualList? list = VirtualList.Take();
        VirtualList first = list;
        list.Count = list.DataCount = list.HeaderCount = list.First = list.End = list.RowsVersion = 3;
        list.RowHeight = list.HeaderHeight = 20;
        list.Headers = [1];
        list.Rows = new ListRows(20);
        list.ShiftedUntil = 9;
        list.RowsSwapped = true;
        list.Origin = list.SentOrigin = list.SentDocExtent = 1e6;
        VirtualList.LetGo(ref list);
        VirtualList next = VirtualList.Take(), another = VirtualList.Take();

        await Assert.That(list).IsNull();
        await Assert.That(next).IsSameReferenceAs(first);
        await Assert.That(another).IsNotSameReferenceAs(first);
        int whole = next.Count + next.DataCount + next.HeaderCount + next.First + next.End + next.RowsVersion;
        double measures = next.RowHeight + next.HeaderHeight + next.Origin + next.SentOrigin + next.SentDocExtent;
        await Assert.That(whole).IsEqualTo(0);
        await Assert.That(measures).IsEqualTo(0);
        await Assert.That(next.Headers).IsNull();
        await Assert.That(next.Rows).IsNull();
        await Assert.That(next.ShiftedUntil).IsEqualTo(0L);
        await Assert.That(next.RowsSwapped).IsFalse();
    }
}
