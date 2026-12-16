using GpuCs.Hosting;
using GpuCs.Platform;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

public class TextReuseTests
{
    // Rows of different shapes: a name, none to two short tags, and a longer date. Rows that scroll in
    // take their text layouts from the ones rows scrolling out gave back.
    private sealed class MixedRowsApp : ComponentApp<SubMsg>
    {
        private const int Rows = 10_000;
        protected override void Render()
        {
            Root.Fill(Colors.Background).Pad(20);
            using var list = Column().Id("list").Role(Role.List).Label("Rows")
                .Height(400).Virtualize(Rows, 30).Scrollbars();
            foreach (int item in list.RowsOnScreen)
            {
                using var row = Row().Id(1000 + item).Height(30).Gap(8);
                Text($"f-{item:D5}");
                for (int tag = 0; tag < item % 3; tag++)
                {
                    Text("tag");
                }

                Text($"{item % 28 + 1} Nov 2025, {item % 24:D2}:{item % 60:D2}");
            }
        }
        protected override void Update(UiContext ui, SubMsg message) { }
    }

    [Test, NotInParallel] // allocation counters
    public async Task RowsScrollingInReuseLayoutsThatFitTheirText()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(new MixedRowsApp(),
            new HeadlessOptions { Width = 400, Height = 480, Fonts = fonts });
        host.Settle();
        void Round()
        {
            for (int i = 0; i < 40; i++)
            {
                host.Wheel(200, 200, 0, 45);
                host.Advance(1.0 / 240, 1.0 / 240);
            }

            for (int i = 0; i < 40; i++)
            {
                host.Wheel(200, 200, 0, -45);
                host.Advance(1.0 / 240, 1.0 / 240);
            }

            host.Settle();
        }

        Round();
        using NoGc region = NoGc.Region();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 5; i++)
        {
            Round();
        }

        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        await Assert.That(host.Find("Rows", Role.List)).IsNotNull();
        await Allocations.AssertNone(bytes);
    }

    [Test, NotInParallel] // allocation counters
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

        for (int i = 0; i < 3; i++)
        {
            Round();
        }

        using NoGc region = NoGc.Region();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 3; i++)
        {
            Round();
        }

        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        await Assert.That(app.Step).IsEqualTo(0);
        await Allocations.AssertNone(bytes);
    }

    private sealed class RowsApp : ComponentApp<SubMsg>
    {
        // 0 long notes among many short ones, 2 rows with short names, 3 the same rows with longer names,
        // 1 and 4 nothing: a parent makes its new children before it retires the old, so each change
        // starts from the spares alone.
        public int Step;

        protected override void Render()
        {
            Root.Fill(new ColorF(0, 0, 0, 1)).Pad(10);
            Box().Size(20, 20).OnClick(new SubMsg(1)).Role(Role.Button).Label("Next");
            using (Column())
            {
                if (Step is 1 or 4)
                {
                    return;
                }

                if (Step == 0)
                {
                    for (int i = 0; i < 8; i++)
                    {
                        Text("Harbour Street Bakery notes");
                    }

                    for (int i = 0; i < 200; i++)
                    {
                        Text("ab");
                    }

                    return;
                }
                // Short names first: the cells get the smallest spares that hold them. The longer names
                // that follow in the same cells need more.
                for (int row = 0; row < 4; row++)
                {
                    using (Row().Id(row + 1))
                    {
                        Text(Step == 3 ? "Copperline Logistics Ltd" : "Northgate Vets");
                        for (int cell = 0; cell < 10; cell++)
                        {
                            Text("ab");
                        }
                    }
                }
            }
        }

        protected override void Update(UiContext ui, SubMsg message)
        {
            if (message.Act == 1)
            {
                Step = (Step + 1) % 5;
            }
        }
    }
}
