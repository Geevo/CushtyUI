using GpuCs.Hosting;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

// The quick start's two-page app with a header of tabs, a field round a picker and an optional date: it builds and
// checks clean as written there.
public partial class LlmsSampleTests
{
    private sealed partial class ShopApp : App
    {
        private readonly OrdersPage _orders = new();
        private readonly StockPage _stock = new();
        private int _tab;

        protected override void Render()
        {
            using (Tabs(label: "Sections").PadX(16))
            {
                Tab("Orders", _tab == 0, ShowCommand(0));
                Tab("Stock", _tab == 1, ShowCommand(1));
            }

            using (TabPanel())
            {
                Place(_tab == 0 ? _orders : _stock);
            }
        }

        [Command]
        private void Show(int tab) => _tab = tab;
    }

    private sealed partial class OrdersPage : Page
    {
        private readonly SelectState _priority = new();
        private readonly DateState _due = new(null);   // no date until one is picked

        protected override void Render()
        {
            using (Content("Orders").Pad(24).Gap(12))
            {
                using (Field("Priority"))
                {
                    Select(_priority, ["Low", "Normal", "High"]);
                }

                using (Field("Due", hint: "Optional"))
                {
                    DateField(_due);
                }
            }
        }
    }

    private sealed partial class StockPage : Page
    {
        protected override void Render()
        {
            using (Content("Stock").Pad(24))
            {
                Text("12 lines in stock");
            }
        }
    }

    [Test]
    public async Task TheTwoPageSampleChecksClean()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var options = new HeadlessOptions { Width = 600, Height = 400, Fonts = fonts };
        using var host = new HeadlessHost(new ShopApp(), options);
        host.Settle();
        await Assert.That(host.Check()).IsEmpty();
        await Assert.That(host.Find("Priority", Role.ComboBox)).IsNotNull();
        await Assert.That(host.Find("Due", Role.ComboBox).Value).IsEqualTo("");
        host.Click("Stock", Role.Tab);
        host.Settle();
        await Assert.That(host.Title).IsEqualTo("Stock");
        await Assert.That(host.Check()).IsEmpty();
    }
}
