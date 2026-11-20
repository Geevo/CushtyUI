using GpuCs.Desktop;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>
/// Two lists of a thousand rows side by side, one open as it's made and asked for its rows on screen, the other
/// opened by Begin() the old way: both describe the same rows.
/// </summary>
internal sealed class RowsOnScreenApp : UiApp
{
    public const int Count = 1000;
    public const float RowHeight = 30;
    public VirtualWindow Nested;
    public VirtualWindow Begun;
    public string? Refused;

    protected override void Render(Ui<Command> ui)
    {
        using (ui.Row(key: 1, fillWidth: true, height: 300))
        {
            using (Element<Command> list = ui.Column(key: 1, share: true, scrollbars: true)
                .Virtualize(Count, RowHeight))
            {
                VirtualWindow rows = list.RowsOnScreen;
                Nested = rows;
                for (int row = rows.First; row < rows.End; row++)
                    ui.Text("Nested row", key: row, height: RowHeight);
            }
            using (ChildScope<Command> rows = ui.Column(key: 2, share: true, scrollbars: true)
                .Virtualize(Count, RowHeight).Begin())
            {
                Begun = new VirtualWindow(rows.First, rows.End);
                for (int row = rows.First; row < rows.End; row++)
                    ui.Text("Begun row", key: row, height: RowHeight);
            }
            using (Element<Command> late = ui.Column(key: 3, share: true).Virtualize(Count, RowHeight))
            {
                ui.Text("Already in it", key: -1);
                try
                {
                    _ = late.RowsOnScreen;
                }
                catch (InvalidOperationException error)
                {
                    Refused = error.Message;
                }
            }
        }
    }
}

public class RowsOnScreenTests
{
    [Test]
    public async Task AListOpenAsItsMadeGivesTheRowsOnScreenAsBeginDoes()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new RowsOnScreenApp();
        using var host = new HeadlessHost(
            app,
            new HeadlessOptions { Width = 600, Height = 300, Fonts = fonts, Render = false });
        host.Settle();
        await Assert.That(app.Nested.First).IsEqualTo(0);
        await Assert.That(app.Nested.End).IsGreaterThan(9);
        await Assert.That(app.Nested.End).IsLessThan(RowsOnScreenApp.Count);
        await Assert.That(app.Nested).IsEqualTo(app.Begun);
        await Assert.That(app.Refused).Contains("before anything else goes in it");

        // Scrolled the same way, each list's own scroll, they move to the same rows.
        host.Wheel(100, 150, 0, 600);
        host.Wheel(300, 150, 0, 600);
        host.Settle();
        await Assert.That(app.Nested.First).IsGreaterThan(0);
        await Assert.That(app.Nested).IsEqualTo(app.Begun);
    }
}
