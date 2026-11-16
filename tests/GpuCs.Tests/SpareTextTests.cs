using GpuCs.Desktop;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

// Text taken away leaves its layout for the next text to use. A label that outgrows its layout trades
// it for a spare that already holds the text, so rows that come and go stop allocating once warm.
public class SpareTextTests
{
    private sealed class RowsApp : UiApp<SubMsg>
    {
        // 0 long notes among many short ones, 2 rows with short names, 3 the same rows with longer names,
        // 1 and 4 nothing: a parent makes its new children before it retires the old, so each change
        // starts from the spares alone.
        public int Step;

        protected override void Render(Ui<SubMsg> ui)
        {
            ui.Root.Fill(new ColorF(0, 0, 0, 1)).Padding(10);
            ui.Box().Size(20, 20).OnClick(new SubMsg(1)).Role(Role.Button).Label("Next");
            using (ui.Column().Begin())
            {
                if (Step is 1 or 4) return;
                if (Step == 0)
                {
                    for (int i = 0; i < 8; i++) ui.Text("Harbour Street Bakery notes");
                    for (int i = 0; i < 200; i++) ui.Text("ab");
                    return;
                }
                // Short names first: the cells get the smallest spares that hold them. The longer names
                // that follow in the same cells need more.
                for (int r = 0; r < 4; r++)
                    using (ui.Row().Key(r + 1).Begin())
                    {
                        ui.Text(Step == 3 ? "Copperline Logistics Ltd" : "Northgate Vets");
                        for (int c = 0; c < 10; c++) ui.Text("ab");
                    }
            }
        }

        protected override void Update(UiContext ui, SubMsg m)
        {
            if (m.Act == 1) Step = (Step + 1) % 5;
        }
    }

    [Test]
    public async Task ACellThatOutgrowsItsLayoutTakesASpareThatFits()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new RowsApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 600, Height = 400, Fonts = fonts });
        host.Settle();
        var next = host.Find("Next", Role.Button).Bounds.Center;
        void Round()
        {
            for (int i = 0; i < 5; i++)
            {
                host.Click(next.X, next.Y);
                host.Settle();
            }
        }
        for (int i = 0; i < 3; i++) Round();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 3; i++) Round();
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        await Assert.That(app.Step).IsEqualTo(0);
        await Allocations.AssertNone(bytes);
    }
}
