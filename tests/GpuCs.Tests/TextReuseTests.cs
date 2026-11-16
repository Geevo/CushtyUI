using GpuCs.Desktop;
using GpuCs.Platform;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

public class TextReuseTests
{
    // Rows of different shapes: a name, none to two short tags, and a longer date. Rows that scroll in
    // take their text layouts from the ones rows scrolling out gave back.
    private sealed class MixedRowsApp : UiApp<SubMsg>
    {
        private const int Rows = 10_000;
        protected override void Render(Ui<SubMsg> ui)
        {
            ui.Root.Fill(ui.Theme.Background).Padding(20);
            using var rows = ui.Column().Key("list").Height(400).Virtualize(Rows, 30).Scrollbars().Role(Role.List).Label("Rows").Begin();
            for (int i = rows.First; i < rows.End; i++)
            {
                using var row = ui.Row().Key(1000 + i).Height(30).Gap(8).Begin();
                ui.Text($"f-{i:D5}");
                for (int t = 0; t < i % 3; t++) ui.Text("tag");
                ui.Text($"{i % 28 + 1} Nov 2025, {i % 24:D2}:{i % 60:D2}");
            }
        }
        protected override void Update(UiContext ui, SubMsg m) { }
    }

    [Test]
    public async Task RowsScrollingInReuseLayoutsThatFitTheirText()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(new MixedRowsApp(), new HeadlessOptions { Width = 400, Height = 480, Fonts = fonts });
        host.Settle();
        void Round()
        {
            for (int i = 0; i < 40; i++) { host.Wheel(200, 200, 0, 45); host.Advance(1.0 / 240, 1.0 / 240); }
            for (int i = 0; i < 40; i++) { host.Wheel(200, 200, 0, -45); host.Advance(1.0 / 240, 1.0 / 240); }
            host.Settle();
        }
        Round();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 5; i++) Round();
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        await Assert.That(host.Find("Rows", Role.List)).IsNotNull();
        await Allocations.AssertNone(bytes);
    }
}
