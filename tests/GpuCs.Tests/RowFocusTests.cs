using GpuCs.Desktop;
using GpuCs.Platform;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

public class RowFocusTests
{
    // A long virtual list whose rows take the focus; End on a row scrolls to the last row and focuses it.
    private sealed class ListApp : UiApp<SubMsg>
    {
        private const int Rows = 100_000;
        private readonly KeyState _key = new();
        protected override void Render(Ui<SubMsg> ui)
        {
            ui.Root.Fill(ui.Theme.Background).Padding(20);
            using var rows = ui.Column().Key("list").Height(400).Virtualize(Rows, 40).Scrollbars().Role(Role.List).Label("Rows").Begin();
            for (int i = rows.First; i < rows.End; i++)
                ui.Text($"Row {i}").Key(1000 + i).Height(40).OnKey(_key, new SubMsg(1, i)).Focusable().Role(Role.Option).Label($"Row {i}");
        }
        protected override void Update(UiContext ui, SubMsg m)
        {
            int to = _key.Is(Keys.End) ? Rows - 1 : _key.Is(Keys.Home) ? 0 : -1;
            if (to < 0) { _key.Handled = false; return; }
            ScrollToRow("list", to);
            Focus(1000 + to);
        }
    }

    [Test]
    public async Task FocusingARowThatScrollsInFocusesItOnceItIsThere()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(new ListApp(), new HeadlessOptions { Width = 400, Height = 480, Fonts = fonts });
        host.Settle();
        host.Click("Row 1", Role.Option);
        host.Settle();
        await Assert.That(host.Focused?.Name).IsEqualTo("Row 1");
        host.Key(Keys.End);
        host.Settle();
        await Assert.That(host.Focused?.Name).IsEqualTo("Row 99999");
        host.Key(Keys.Home);
        host.Settle();
        await Assert.That(host.Focused?.Name).IsEqualTo("Row 0");
    }
}
