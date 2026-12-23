using System.Globalization;
using GpuCs.Hosting;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>
/// Every stock control, at rest and selected, on the page and on a card, passes the check it gives the app, in both
/// themes, so check never blames an app's line for a stock control's labels, as it once did the Segmented control's.
/// </summary>
public class StockControlsCheckTests
{
    [Test]
    [Arguments(true, false)]
    [Arguments(false, false)]
    [Arguments(true, true)]
    [Arguments(false, true)]
    public async Task EveryStockControlPassesItsOwnCheck(bool dark, bool onCard)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var editor = new TextEditor();
        var empty = new TextEditor();
        var select = new SelectState(1);
        var slider = new SliderState(0, 100, 40);
        var number = new NumberState(3, 0, 10);
        var date = new DateState(new DateOnly(2026, 11, 18), culture: CultureInfo.InvariantCulture);
        var time = new TimeState(new TimeOnly(9, 30), culture: CultureInfo.InvariantCulture);
        editor.SetText("Copperleaf");
        var table = new TableState(new TableColumn("Name", 140), new TableColumn("Status", 120)) { FitRows = true };
        SelectOption[] options = ["Paid", "Shipped", "Refunded"];
        var app = new SceneApp(ui =>
        {
            Theme theme = ui.Theme;
            using (ui.Column().Id(1).Grow().Fill(theme.Background).Pad(16).Scroll())
            using (ui.Column().Id(onCard ? 2 : 3)
                .Gap(12).Pad(12)
                .Fill(onCard ? theme.Surface : default).Radius(8))
            {
                using (ui.Row().Id(1).Gap(8).Wrap())
                {
                    ui.Button("Standard", Msg.None).Id(1);
                    ui.Button("Primary", Msg.None, ButtonKind.Primary).Id(2);
                    ui.Button("Delete", Msg.None, ButtonKind.Destructive).Id(3);
                    ui.Button("Link", Msg.None, ButtonKind.Link).Id(4);
                    ui.Button("Disabled", Msg.None).Id(5).Disabled();
                    ui.Button(GpuCs.UI.Icons.Back, "Orders", Msg.None).Id(6);
                    ui.Button(GpuCs.UI.Icons.Plus, "New", Msg.None, ButtonKind.Primary).Id(7);
                    ui.Button(GpuCs.UI.Icons.Close, Msg.None, kind: ButtonKind.Link).Id(8).Label("Close");
                    ui.Button(GpuCs.UI.Icons.More, Msg.None).Id(9).Label("More actions");
                }

                using (ui.Row().Id(2).Gap(16).Wrap())
                {
                    ui.Checkbox("On", true, Msg.None).Id(1);
                    ui.Checkbox("Off", false, Msg.None).Id(2);
                    ui.Switch("Wi-Fi", true, Msg.None).Id(3);
                    ui.Switch("Bluetooth", false, Msg.None).Id(4);
                    using (ui.RadioGroup().Id(5).Label("Size"))
                    {
                        ui.Radio("Small", true, Msg.None).Id(1);
                        ui.Radio("Large", false, Msg.None).Id(2);
                    }
                }

                using (ui.Segmented().Id(3).Label("Status"))
                {
                    for (int i = 0; i < 4; i++)
                    {
                        string status = i switch
                        {
                            0 => "All",
                            1 => "Paid",
                            2 => "Shipped",
                            _ => "Refunded",
                        };
                        ui.Segment(status, i == 0, Msg.None).Id(i);
                    }
                }

                using (ui.Tabs().Id(4).Label("View"))
                {
                    for (int i = 0; i < 3; i++)
                    {
                        ui.Tab(i switch { 0 => "Orders", 1 => "Customers", _ => "Stock" }, i == 1, Msg.None).Id(i);
                    }
                }

                using (ui.Row().Id(5).Gap(8).Wrap())
                {
                    ui.TextField(editor, "Search").Id(1).Width(180).Label("Search");
                    ui.TextField(empty, "Placeholder").Id(2).Width(180).Label("Empty");
                    ui.Select(select, options, Msg.None).Id(3).Label("Status");
                    ui.NumberField(number, Msg.None).Id(4).Width(120).Label("Quantity");
                    ui.DateField(date, Msg.None).Id(5).Label("Date");
                    ui.TimeField(time, Msg.None).Id(6).Width(120).Label("Time");
                }

                ui.Slider(slider, Msg.None).Id(6).Width(200).Label("Volume");
                using (ui.Row().Id(7).Gap(8).Wrap())
                {
                    ui.Chip("Copper").Id(1);
                    NoticeKind[] kinds = [NoticeKind.Info, NoticeKind.Success, NoticeKind.Warning, NoticeKind.Error,
                        NoticeKind.Neutral];
                    for (int i = 0; i < kinds.Length; i++)
                    {
                        ui.Badge("Paid", kinds[i]).Id(10 + i);
                    }
                }

                ui.Banner(NoticeKind.Warning, "Stock is low").Id(8);
                ui.Progress(0.4f).Id(9).Width(200).Label("Upload");
                using (ui.Expander("More", false, Msg.None).Id(10))
                {
                    ui.Text("Hidden").Id(1);
                }

                using (var grid = ui.Table(table, 3, Msg.None).Id(11))
                {
                    VirtualWindow rows = grid.RowsOnScreen;
                    if (!table.IsSelected(1))
                    {
                        table.Select(1);
                    }

                    foreach (int row in rows)
                    {
                        using (ui.TableRow(table, row))
                        {
                            using (ui.Column().Id(1))
                            {
                                ui.Text("Hollis Quayle").Id(1);
                                ui.Text("hollis@gpucs.test").Id(2).TextColor(ui.Theme.MutedText).FontSize(12);
                            }

                            ui.Badge("Shipped", NoticeKind.Success).Id(2);
                        }
                    }
                }
            }
        })
        { Theme = dark ? Theme.Dark : Theme.Light };
        using var host = new HeadlessHost(app,
            new HeadlessOptions { Width = 900, Height = 900, Fonts = fonts, Render = false });
        host.Settle();
        string problems = string.Join("\n", host.Check());
        Console.WriteLine(problems);
        await Assert.That(problems).IsEqualTo("");
    }

    // Both agents drew a status pill by hand, a Row, a fill at some alpha and a colour picked until check passed. A
    // badge of each tone reads in both themes on the page and on a card, and keeps its width in a table cell.
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task ABadgeOfEachToneReadsAndKeepsItsWidth(bool dark)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        NoticeKind[] kinds = [NoticeKind.Info, NoticeKind.Success, NoticeKind.Warning, NoticeKind.Error,
            NoticeKind.Neutral];
        string[] says = ["Invited", "Active", "Pending", "Failed", "Away"];
        var table = new TableState(new TableColumn("Member", 160), new TableColumn("Status", 140))
        {
            FitRows = true,
            Selectable = false,
        };
        var app = new SceneApp(ui =>
        {
            using (ui.Column().Id(1).Grow().Fill(ui.Theme.Background).Pad(16).Gap(12))
            {
                using (ui.Row().Id(1).Gap(8))
                {
                    for (int i = 0; i < kinds.Length; i++)
                    {
                        ui.Badge(says[i], kinds[i]).Id(i);
                    }
                }

                using (ui.Column().Id(2).Pad(12).Fill(ui.Theme.Surface).Radius(8))
                using (var grid = ui.Table(table, kinds.Length, Msg.None))
                {
                    foreach (int row in grid.RowsOnScreen)
                    {
                        using (ui.TableRow(table, row))
                        {
                            ui.Text("Maya Okafor").Id(1);
                            ui.Badge(says[row], kinds[row]).Id(2);
                        }
                    }
                }
            }
        })
        { Theme = dark ? Theme.Dark : Theme.Light };
        using var host = new HeadlessHost(app,
            new HeadlessOptions { Width = 520, Height = 360, Fonts = fonts, Render = false });
        host.Settle();
        await Assert.That(string.Join("\n", host.Check())).IsEqualTo("");
        // The pill round each "Pending": the Row its text is in, as wide on the page as in the 140 px cell.
        List<float> pills = [];
        for (int id = 0; host.Elements.TryInspect(id, out ElementInfo element) || id < 4096; id++)
        {
            if (element.Text == "Pending" && host.Elements.TryInspect(element.Parent, out ElementInfo pill))
            {
                pills.Add(pill.Bounds.Width);
            }
        }

        await Assert.That(pills.Count).IsEqualTo(2);
        await Assert.That(MathF.Abs(pills[0] - pills[1])).IsLessThan(1);
        await Assert.That(pills[1]).IsLessThan(100);
    }

    // A chip was 24 px high whatever its text's size, and an expander's title ran on past its header.
    [Test]
    [Arguments(1f, 320)]
    [Arguments(1.5f, 320)]
    [Arguments(2f, 320)]
    [Arguments(1f, 160)]
    public async Task ChipsAndExpandersMakeRoomForTheirText(float textScale, int width)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SceneApp(ui =>
        {
            using (ui.Column().Id(1).Grow().Fill(ui.Theme.Background).Pad(16).Gap(12))
            {
                ui.Chip("Maya").Id("plain").SelfStart();
                ui.Chip("Noor", Msg.Inner).Id("removable").SelfStart();
                using (ui.Expander("Can more than one section be open?", false, Msg.Inner).Id("question"))
                {
                    ui.Text("Yes").Id(1);
                }
            }
        });
        using var host = new HeadlessHost(app, new HeadlessOptions
        {
            Width = width,
            Height = 360,
            Fonts = fonts,
            Render = false,
            TextScale = textScale,
        });
        host.Settle();
        await Assert.That(string.Join("\n", host.Check())).IsEqualTo("");
    }
}
