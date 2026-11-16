using GpuCs.Desktop;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

// What the Gallery's pages ran into at a narrower window and on their own colours, found by the headless check:
// text that has to stay readable on whatever it sits on, labels pushed over each other, a size read a frame late,
// table columns cut off, and a header that scrolls reported as cutting off its own titles.
public class FitTests
{
    [Test]
    public async Task ReadableOnKeepsTheHueAndReachesTheContrast()
    {
        var accent = new ColorF(0.42f, 0.36f, 0.95f, 1); // a violet that's 4.2:1 on a near-black
        var dark = new ColorF(0.07f, 0.07f, 0.09f, 1);
        var light = new ColorF(0.97f, 0.97f, 0.98f, 1);
        await Assert.That(ColorF.White.Contrast(ColorF.Black)).IsEqualTo(21f).Within(0.01f);
        await Assert.That(dark.Contrast(light)).IsEqualTo(light.Contrast(dark));

        ColorF onDark = accent.ReadableOn(dark), onLight = accent.ReadableOn(light);
        await Assert.That(onDark.Contrast(dark)).IsGreaterThanOrEqualTo(4.5f);
        await Assert.That(onLight.Contrast(light)).IsGreaterThanOrEqualTo(4.5f);
        // Only as far as it needs: lighter on the dark, darker on the light, and still violet.
        await Assert.That(onDark.Contrast(dark)).IsLessThan(4.7f);
        await Assert.That(onDark.Luminance).IsGreaterThan(accent.Luminance);
        await Assert.That(onLight.Luminance).IsLessThan(accent.Luminance);
        await Assert.That(onDark.B).IsGreaterThan(onDark.G);
        await Assert.That(onLight.B).IsGreaterThan(onLight.G);
        // A colour that already reads is left as it is; 3:1 asks for less.
        await Assert.That(ColorF.White.ReadableOn(dark)).IsEqualTo(ColorF.White);
        await Assert.That(accent.ReadableOn(dark, 3)).IsEqualTo(accent);
    }

    [Test]
    [NotInParallel] // allocation counters
    public async Task AskingEveryRenderAllocatesNothing()
    {
        // Pages ask for the same few colours every render: the answers are kept, and asking again allocates nothing.
        Theme t = Theme.Dark;
        ColorF tint = t.Accent.WithAlpha(0.14f);
        float sum = t.AccentText.R + t.Readable(t.MutedText, tint).R + t.ErrorFill.R; // warm: the table, and the search
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++)
            sum += t.AccentText.R + t.Readable(t.MutedText, tint).R + t.ErrorFill.R + t.Accent.ReadableOn(t.Background).G;
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        await Assert.That(bytes).IsEqualTo(0L);
        await Assert.That(sum).IsGreaterThan(0f);
    }

    [Test]
    public async Task TheThemesAccentTextAndDestructiveFillRead()
    {
        foreach (Theme t in new[] { Theme.Dark, Theme.Light })
        {
            await Assert.That(t.AccentText.Contrast(t.Background)).IsGreaterThanOrEqualTo(4.5f);
            await Assert.That(t.AccentText.Contrast(t.Surface)).IsGreaterThanOrEqualTo(4.5f);
            await Assert.That(t.AccentText.Contrast(t.RaisedSurface)).IsGreaterThanOrEqualTo(4.5f);
            await Assert.That(t.OnAccent.Contrast(t.ErrorFill)).IsGreaterThanOrEqualTo(4.5f);
            // A tag: accent text on a faint accent tint, over the page or a card.
            ColorF tint = t.Accent.WithAlpha(0.14f);
            ColorF tag = t.Readable(t.Accent, tint);
            await Assert.That(tag.Contrast(ColorF.Over(t.Background, tint))).IsGreaterThanOrEqualTo(4.5f);
            await Assert.That(tag.Contrast(ColorF.Over(t.Surface, tint))).IsGreaterThanOrEqualTo(4.5f);
        }
    }

    private sealed class FitApp : UiApp<SubMsg>
    {
        public float ChartWidth, BoxWidth = 300;
        public RectF Laid(string key) => Tree.TryGetLaidOutBounds(key, out RectF r) ? r : default;
        public bool Sideways;
        public readonly TableState Table = new(new TableColumn("Name", 200, 80), new TableColumn("Size", 100, 60),
            new TableColumn("Kind", 100, 60));

        protected override void Render(Ui<SubMsg> ui)
        {
            Table.ScrollSideways = Sideways;
            ui.Root.Fill(ui.Theme.Background).Padding(10).Gap(10);
            // A label that grows to push the price to the end, in a box too narrow for both.
            using (ui.Row().Key(1).Width(BoxWidth).Gap(8).Begin())
            {
                ui.Text("Estimated cost").Key("label").Grow();
                ui.Text("$1,831.70").Key("price");
            }
            ui.Box().Key("chart").FillWidth().Height(20).OnResize(new SubMsg(1));
            using (ui.Box().Key(3).Width(BoxWidth).Height(120).Begin())
            using (ChildScope<SubMsg> rows = ui.Table(Table, 3, new SubMsg(2)).Key(1).Label("Files").Begin())
                for (int r = rows.First; r < rows.End; r++)
                    using (ui.TableRow(Table, r).Begin())
                    {
                        ui.Text($"n{r}").Key(1);
                        ui.Text($"s{r}").Key(2);
                        ui.Text($"k{r}").Key(3);
                    }
        }

        protected override void Update(UiContext ui, SubMsg m)
        {
            // As a chart does: draw for the width it has now, not the one it had.
            if (m.Act == 1 && Tree.TryGetLaidOutBounds("chart", out RectF r)) ChartWidth = r.Width;
        }
    }

    private static HeadlessHost Open(FitApp app, FontLibrary fonts) =>
        new(app, new HeadlessOptions { Width = 600, Height = 400, Fonts = fonts, Render = false });

    [Test]
    public async Task GrowingTextDoesNotShrinkUnderWhatItSays()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new FitApp { BoxWidth = 120 };
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        RectF label = app.Laid("label"), price = app.Laid("price");
        // The row runs past its box, as text that doesn't wrap does, but the label's box stays as wide as what it
        // says: shrunk under it, the label's text was drawn over the price.
        await Assert.That(label.Right).IsLessThanOrEqualTo(price.X);
        await Assert.That(string.Join("\n", host.Check().FindAll(p => p.Code == "text-fit"))).IsEqualTo("");
    }

    [Test]
    public async Task OnResizeReadsTheNewSize()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new FitApp();
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        await Assert.That(app.ChartWidth).IsEqualTo(580f);
        host.Resize(400, 400);
        host.Settle();
        await Assert.That(app.ChartWidth).IsEqualTo(380f);
    }

    [Test]
    public async Task ATablesColumnsGiveWayToFitAndTheTitlesStayOverThem()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new FitApp(); // 400 px of columns in 300
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        SemanticNode table = host.Find("Files", Role.Table);
        string[] titles = ["Name", "Size", "Kind"], cells = ["n0", "s0", "k0"];
        for (int c = 0; c < 3; c++)
        {
            SemanticNode title = host.Find(titles[c], Role.ColumnHeader), cell = host.Find(cells[c], Role.TableCell);
            await Assert.That(cell.Bounds.X).IsEqualTo(title.Bounds.X).Within(0.5f).Because(titles[c]);
            await Assert.That(cell.Bounds.Width).IsEqualTo(title.Bounds.Width).Within(0.5f).Because(titles[c]);
            await Assert.That(title.Bounds.Width).IsGreaterThanOrEqualTo(app.Table.Columns[c].MinWidth).Because(titles[c]);
        }
        await Assert.That(host.Find("Kind", Role.ColumnHeader).Bounds.Right).IsLessThanOrEqualTo(table.Bounds.Right);
        // In proportion: Name stays twice Size.
        await Assert.That(host.Find("Name", Role.ColumnHeader).Bounds.Width / host.Find("Size", Role.ColumnHeader).Bounds.Width)
            .IsEqualTo(2f).Within(0.05f);
        await Assert.That(string.Join("\n", host.Check().FindAll(p => p.Code is "cut-off" or "text-fit"))).IsEqualTo("");

        // Where there's room they keep their widths.
        app.BoxWidth = 500;
        app.Post(new SubMsg(3)); // any message renders again
        host.Settle();
        await Assert.That(host.Find("Name", Role.ColumnHeader).Bounds.Width).IsEqualTo(200f);
    }

    [Test]
    public async Task AHeaderThatScrollsWithItsRowsIsNotCuttingThemOff()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new FitApp { Sideways = true };
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        // The columns keep their 400 px and scroll; the header's titles past its edge scroll with them.
        await Assert.That(host.Find("Name", Role.ColumnHeader).Bounds.Width).IsEqualTo(200f);
        await Assert.That(string.Join("\n", host.Check().FindAll(p => p.Code is "cut-off" or "off-window"))).IsEqualTo("");
    }
}
