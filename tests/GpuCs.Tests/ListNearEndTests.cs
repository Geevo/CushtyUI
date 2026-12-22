using GpuCs.Hosting;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>A list that loads its next page as the reader nears its end.</summary>
public class ListNearEndTests
{
    private const int Page = 8;

    private sealed class FeedApp : App<SubMsg>
    {
        public readonly ListRows Rows = new(20);
        public int Loads;

        public FeedApp() => Rows.Reset(Page);

        protected override void Render()
        {
            using (var list = Column(id: "feed").Width(200).Height(300).Virtualize(Rows, new SubMsg(1)))
            {
                foreach (int row in list.RowsOnScreen)
                {
                    Text($"Row {row}", id: row).Height(20);
                }
            }
        }

        protected override void Update(UiContext ui, SubMsg message)
        {
            if (Rows.NearEnd && Rows.Count < Page * 20)
            {
                Loads++;
                Rows.Add(Page);
            }
        }
    }

    [Test]
    public async Task PagesLoadUntilTheScreenIsFullAndAgainNearTheEnd()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new FeedApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 200, Height = 300, Fonts = fonts });
        host.Settle();

        // 8 rows are 160 px: pages come until there's a screen (300 px) and more below the one shown.
        await Assert.That(app.Rows.Count).IsEqualTo(32);
        await Assert.That(app.Rows.NearEnd).IsFalse();

        host.Wheel(100, 100, 0, 200);
        host.Settle();
        await Assert.That(app.Rows.Count).IsEqualTo(48);

        host.Wheel(100, 100, 0, 5);
        host.Settle();
        await Assert.That(app.Loads).IsEqualTo(5); // not once a move
    }
}
