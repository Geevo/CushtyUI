using System.Globalization;
using GpuCs.Desktop;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>
/// Every stock control, at rest and selected, on the page and on a card, passes the check it gives the app, in both
/// themes. Both agents of the third trial found the Segmented control's labels under 4.5:1 and check blaming their line.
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
            Theme t = ui.Theme;
            using (ui.Column().Key(1).Grow().Fill(t.Background).Padding(16).Scroll().Begin())
            using (ui.Column().Key(onCard ? 2 : 3).Gap(12).Padding(12).Fill(onCard ? t.Surface : default).Radius(8).Begin())
            {
                using (ui.Row().Key(1).Gap(8).Wrap().Begin())
                {
                    ui.Button(Msg.None, "Standard").Key(1);
                    ui.Button(Msg.None, "Primary", ButtonKind.Primary).Key(2);
                    ui.Button(Msg.None, "Delete", ButtonKind.Destructive).Key(3);
                    ui.Button(Msg.None, "Link", ButtonKind.Link).Key(4);
                    ui.Button(Msg.None, "Disabled").Key(5).Disabled();
                    ui.Button(Msg.None, GpuCs.UI.Icons.Back, "Orders").Key(6);
                    ui.Button(Msg.None, GpuCs.UI.Icons.Plus, "New", ButtonKind.Primary).Key(7);
                    ui.Button(Msg.None, GpuCs.UI.Icons.Close, kind: ButtonKind.Link).Key(8).Label("Close");
                    ui.Button(Msg.None, GpuCs.UI.Icons.More).Key(9).Label("More actions");
                }
                using (ui.Row().Key(2).Gap(16).Wrap().Begin())
                {
                    ui.Checkbox(true, Msg.None, "On").Key(1);
                    ui.Checkbox(false, Msg.None, "Off").Key(2);
                    ui.Switch(true, Msg.None, "Wi-Fi").Key(3);
                    ui.Switch(false, Msg.None, "Bluetooth").Key(4);
                    using (ui.RadioGroup().Key(5).Label("Size").Begin())
                    {
                        ui.Radio(true, Msg.None, "Small").Key(1);
                        ui.Radio(false, Msg.None, "Large").Key(2);
                    }
                }
                using (ui.Segmented().Key(3).Label("Status").Begin())
                    for (int i = 0; i < 4; i++) ui.Segment(i == 0, Msg.None, i switch { 0 => "All", 1 => "Paid", 2 => "Shipped", _ => "Refunded" }).Key(i);
                using (ui.Tabs().Key(4).Label("View").Begin())
                    for (int i = 0; i < 3; i++) ui.Tab(i == 1, Msg.None, i switch { 0 => "Orders", 1 => "Customers", _ => "Stock" }).Key(i);
                using (ui.Row().Key(5).Gap(8).Wrap().Begin())
                {
                    ui.TextField(editor, "Search").Key(1).Width(180).Label("Search");
                    ui.TextField(empty, "Placeholder").Key(2).Width(180).Label("Empty");
                    ui.Select(select, options, Msg.None).Key(3).Label("Status");
                    ui.NumberField(number, Msg.None).Key(4).Width(120).Label("Quantity");
                    ui.DateField(date, Msg.None).Key(5).Label("Date");
                }
                ui.Slider(slider, Msg.None).Key(6).Width(200).Label("Volume");
                using (ui.Row().Key(7).Gap(8).Wrap().Begin())
                {
                    ui.Chip("Copper").Key(1);
                    NoticeKind[] kinds = [NoticeKind.Info, NoticeKind.Success, NoticeKind.Warning, NoticeKind.Error, NoticeKind.Neutral];
                    for (int i = 0; i < kinds.Length; i++) ui.Badge("Paid", kinds[i]).Key(10 + i);
                }
                ui.Banner(NoticeKind.Warning, "Stock is low").Key(8);
                ui.Progress(0.4f).Key(9).Width(200).Label("Upload");
                using (ui.Expander(false, Msg.None, "More").Key(10).Begin()) ui.Text("Hidden").Key(1);
                using (var rows = ui.Table(table, 3, Msg.None).Key(11).Begin())
                {
                    if (!table.IsSelected(1)) table.Select(1);
                    for (int r = rows.First; r < rows.End; r++)
                        using (ui.TableRow(table, r).Begin())
                        {
                            using (ui.Column().Key(1).Begin())
                            {
                                ui.Text("Hollis Quayle").Key(1);
                                ui.Text("hollis@example.com").Key(2).TextColor(ui.Theme.MutedText).FontSize(12);
                            }
                            ui.Badge("Shipped", NoticeKind.Success).Key(2);
                        }
                }
            }
        }) { Theme = dark ? Theme.Dark : Theme.Light };
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 900, Height = 900, Fonts = fonts, Render = false });
        host.Settle();
        string problems = string.Join("\n", host.Check());
        Console.WriteLine(problems);
        await Assert.That(problems).IsEqualTo("");
    }
}

/// <summary>
/// The fourth trial's drag handle, <c>ui.Icon(Icons.Menu)</c> with no colour, drew nothing while find and check
/// passed it: an icon takes the theme's Text, and check finds one that can't be seen.
/// </summary>
public class IconColourTests
{
    [Test]
    public async Task AnIconWithNoColourSetDrawsInTheTextColourAndAFaintOneIsFound()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        ColorF? set = null;
        var app = new SceneApp(ui =>
        {
            ui.Root.Padding(20).Gap(8).Fill(ui.Theme.Background);
            ui.Icon(GpuCs.UI.Icons.Menu).Key(1).Size(24, 24).Label("Drag to reorder");
            Element<Msg> faint = ui.Icon(GpuCs.UI.Icons.Close).Key(2).Size(24, 24).Label("Close");
            if (set is { } c) faint.TextColor(c);
        }) { Theme = Theme.Light };
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 200, Height = 120, Fonts = fonts });
        host.Settle();
        RectF handle = host.Find("Drag to reorder").Bounds;
        var img = host.Capture();
        int dark = 0;
        for (int y = (int)handle.Y; y < (int)handle.Bottom; y++)
            for (int x = (int)handle.X; x < (int)handle.Right; x++)
                if (img.Pixel(x, y)[0] < 100) dark++;
        await Assert.That(dark).IsGreaterThan(20); // drawn, in the light theme's dark text
        await Assert.That(host.Check().Count).IsEqualTo(0);

        set = ColorF.Transparent;
        app.Rerender(); host.Settle();
        await Assert.That(host.Check().Exists(p => p.Code == "contrast" && p.Message.Contains("draws nothing"))).IsTrue();
        set = new ColorF(0.9f, 0.9f, 0.9f, 1);
        app.Rerender(); host.Settle();
        await Assert.That(host.Check().Exists(p => p.Code == "contrast" && p.Message.Contains("for an icon"))).IsTrue();
    }
}
