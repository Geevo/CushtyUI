using System.Globalization;
using GpuCs.Desktop;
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
        editor.SetText("Copperleaf");
        var table = new TableState(new TableColumn("Name", 140), new TableColumn("Status", 120)) { FitRows = true };
        SelectOption[] options = ["Paid", "Shipped", "Refunded"];
        var app = new SceneApp(ui =>
        {
            Theme theme = ui.Theme;
            using (ui.Column().Id(1).Grow().Fill(theme.Background).Padding(16).Scroll().Begin())
            using (ui.Column().Id(onCard ? 2 : 3)
                .Gap(12).Padding(12)
                .Fill(onCard ? theme.Surface : default).Radius(8)
                .Begin())
            {
                using (ui.Row().Id(1).Gap(8).Wrap().Begin())
                {
                    ui.Button(Msg.None, "Standard").Id(1);
                    ui.Button(Msg.None, "Primary", ButtonKind.Primary).Id(2);
                    ui.Button(Msg.None, "Delete", ButtonKind.Destructive).Id(3);
                    ui.Button(Msg.None, "Link", ButtonKind.Link).Id(4);
                    ui.Button(Msg.None, "Disabled").Id(5).Disabled();
                    ui.Button(Msg.None, GpuCs.UI.Icons.Back, "Orders").Id(6);
                    ui.Button(Msg.None, GpuCs.UI.Icons.Plus, "New", ButtonKind.Primary).Id(7);
                    ui.Button(Msg.None, GpuCs.UI.Icons.Close, kind: ButtonKind.Link).Id(8).Label("Close");
                    ui.Button(Msg.None, GpuCs.UI.Icons.More).Id(9).Label("More actions");
                }

                using (ui.Row().Id(2).Gap(16).Wrap().Begin())
                {
                    ui.Checkbox(true, Msg.None, "On").Id(1);
                    ui.Checkbox(false, Msg.None, "Off").Id(2);
                    ui.Switch(true, Msg.None, "Wi-Fi").Id(3);
                    ui.Switch(false, Msg.None, "Bluetooth").Id(4);
                    using (ui.RadioGroup().Id(5).Label("Size").Begin())
                    {
                        ui.Radio(true, Msg.None, "Small").Id(1);
                        ui.Radio(false, Msg.None, "Large").Id(2);
                    }
                }

                using (ui.Segmented().Id(3).Label("Status").Begin())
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
                        ui.Segment(i == 0, Msg.None, status).Id(i);
                    }
                }

                using (ui.Tabs().Id(4).Label("View").Begin())
                {
                    for (int i = 0; i < 3; i++)
                    {
                        ui.Tab(i == 1, Msg.None, i switch { 0 => "Orders", 1 => "Customers", _ => "Stock" }).Id(i);
                    }
                }

                using (ui.Row().Id(5).Gap(8).Wrap().Begin())
                {
                    ui.TextField(editor, "Search").Id(1).Width(180).Label("Search");
                    ui.TextField(empty, "Placeholder").Id(2).Width(180).Label("Empty");
                    ui.Select(select, options, Msg.None).Id(3).Label("Status");
                    ui.NumberField(number, Msg.None).Id(4).Width(120).Label("Quantity");
                    ui.DateField(date, Msg.None).Id(5).Label("Date");
                }

                ui.Slider(slider, Msg.None).Id(6).Width(200).Label("Volume");
                using (ui.Row().Id(7).Gap(8).Wrap().Begin())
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
                using (ui.Expander(false, Msg.None, "More").Id(10).Begin())
                {
                    ui.Text("Hidden").Id(1);
                }

                using (var rows = ui.Table(table, 3, Msg.None).Id(11).Begin())
                {
                    if (!table.IsSelected(1))
                    {
                        table.Select(1);
                    }

                    for (int row = rows.First; row < rows.End; row++)
                    {
                        using (ui.TableRow(table, row).Begin())
                        {
                            using (ui.Column().Id(1).Begin())
                            {
                                ui.Text("Hollis Quayle").Id(1);
                                ui.Text("hollis@example.com").Id(2).TextColor(ui.Theme.MutedText).FontSize(12);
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
            using (ui.Column().Id(1).Grow().Fill(ui.Theme.Background).Padding(16).Gap(12).Begin())
            {
                using (ui.Row().Id(1).Gap(8).Begin())
                {
                    for (int i = 0; i < kinds.Length; i++)
                    {
                        ui.Badge(says[i], kinds[i]).Id(i);
                    }
                }

                using (ui.Column().Id(2).Padding(12).Fill(ui.Theme.Surface).Radius(8).Begin())
                using (var rows = ui.Table(table, kinds.Length, Msg.None).Begin())
                {
                    for (int row = rows.First; row < rows.End; row++)
                    {
                        using (ui.TableRow(table, row).Begin())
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
}
