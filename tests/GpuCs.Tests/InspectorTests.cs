using System.Runtime.CompilerServices;
using GpuCs.Desktop;
using GpuCs.Diagnostics;
using GpuCs.Platform;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

public enum InsAct : byte { None, Save }

public readonly record struct InsMsg(InsAct Act);

/// <summary>A small window whose lines the tests know: each builder call notes the line it is on.</summary>
internal sealed class InspectedApp : UiApp<InsMsg>
{
    public int Saves;
    public int SaveLine, RowLine, TextLine, CountLine, CheckLine, BadgeLine;

    private static int Here([CallerLineNumber] int line = 0) => line;

    protected override void Render(Ui<InsMsg> ui)
    {
        ui.Root.Padding(20).Gap(10).Fill(new ColorF(0.1f, 0.1f, 0.1f, 1));
        RowLine = Here(); using (ui.Row().Key(1).Gap(8).Begin())
        {
            SaveLine = Here(); ui.Button(new InsMsg(InsAct.Save), "Save").Key(1).Width(120).Height(40);
            TextLine = Here(); ui.Text("Plain words").Key(2);
            CheckLine = Here(); ui.Checkbox(false, new InsMsg(InsAct.None), "Remember").Key(3);
        }
        CountLine = Here(); ui.Text($"Saved {Saves} times").Key(2);
        Badge(ui);
    }

    private void Badge(Ui<InsMsg> ui)
    {
        BadgeLine = Here(); ui.Box().Key(3).Morph(5).Padding(12, 4).Width(Length.Fill(2)).Height(10).Scale(1.03f)
            .Fill(new ColorF(1, 0, 0, 0.5f)).Label("Badge");
    }

    protected override void Update(UiContext ui, InsMsg message)
    {
        if (message.Act == InsAct.Save) Saves++;
    }
}

public class InspectorTests
{
    private static IElementInspector Elements(InspectedApp app) => (IElementInspector)app.SemanticTree!;

    private static int Find(IElementInspector e, Func<ElementInfo, bool> match)
    {
        for (int id = 0; id < 4096; id++)
            if (e.TryInspect(id, out ElementInfo info) && match(info)) return id;
        return -1;
    }

    private static int ElementAt(HeadlessHost host, InspectedApp app, string name, Role role)
    {
        SemanticNode n = host.Find(name, role);
        return Elements(app).ElementOfVisual(n.VisualId);
    }

    [Test]
    public async Task EachElementKnowsTheAppLineThatDescribedIt()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new InspectedApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 200, Fonts = fonts, Render = false });
        host.Settle();
        IElementInspector e = Elements(app);

        // The button is described at its line, though Button makes it with Row and Box inside the framework.
        int button = ElementAt(host, app, "Save", Role.Button);
        await Assert.That(e.TryInspect(button, out ElementInfo b)).IsTrue();
        await Assert.That(b.SourceLine).IsEqualTo(app.SaveLine);
        await Assert.That(b.SourceShort).IsEqualTo("tests/GpuCs.Tests/InspectorTests.cs");
        await Assert.That(b.KeyText).IsEqualTo("#1");

        // Row() calls Box() inside: the row keeps the app's line, not the framework's.
        await Assert.That(e.TryInspect(b.Parent, out ElementInfo row)).IsTrue();
        await Assert.That(row.Kind).IsEqualTo("Row");
        await Assert.That(row.SourceLine).IsEqualTo(app.RowLine);

        // Plain and interpolated text both carry theirs.
        int plain = Find(e, i => i.Text == "Plain words");
        await Assert.That(e.TryInspect(plain, out ElementInfo p)).IsTrue();
        await Assert.That(p.SourceLine).IsEqualTo(app.TextLine);
        int count = Find(e, i => i.Text == "Saved 0 times");
        await Assert.That(e.TryInspect(count, out ElementInfo c)).IsTrue();
        await Assert.That(c.SourceLine).IsEqualTo(app.CountLine);

        // A checkbox's label is a part of the control: no line of its own; the checkbox has the app's.
        int label = Find(e, i => i.Text == "Remember");
        await Assert.That(e.TryInspect(label, out ElementInfo l)).IsTrue();
        await Assert.That(l.SourceFile).IsNull();
        int owner = l.Parent;
        while (owner >= 0 && e.TryInspect(owner, out ElementInfo o) && o.SourceFile == null) owner = o.Parent;
        await Assert.That(e.TryInspect(owner, out ElementInfo check)).IsTrue();
        await Assert.That(check.Kind).IsEqualTo("Checkbox");
        await Assert.That(check.SourceLine).IsEqualTo(app.CheckLine);
        await Assert.That(b.Kind).IsEqualTo("Button");

        // No build machine path: Release maps the repository to /_/.
        await Assert.That(b.SourceFile!.Contains("/home/", StringComparison.Ordinal)).IsFalse();
    }

    [Test]
    public async Task CtrlShiftIOpensTheInspectorAndPickingKeepsWhatWasClicked()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new InspectedApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Title = "Main", Width = 400, Height = 200, Fonts = fonts, Render = false });
        host.Settle();
        host.Key(Keys.I, KeyModifiers.Ctrl | KeyModifiers.Shift);
        host.Settle();
        await Assert.That(string.Join(",", host.Windows.Select(w => w.Title))).IsEqualTo("Main,Inspector");
        Inspector inspector = app.Inspector!;
        await Assert.That(inspector.RowCount > 3).IsTrue();
        HeadlessHost window = host.Windows.First(w => w.Title == "Inspector");
        await Assert.That(window.Find("Elements", Role.Tree).Role).IsEqualTo(Role.Tree);

        window.Click("Pick", Role.Button);
        window.Settle();
        await Assert.That(inspector.Picking).IsTrue();

        // Pointing at the button shows it; the click keeps it and never reaches the app.
        RectF save = host.Find("Save", Role.Button).Bounds;
        int button = ElementAt(host, app, "Save", Role.Button);
        host.PointerMove(save.X + 6, save.Y + 6);
        host.Settle();
        int hovered = inspector.Selected;
        await Assert.That(hovered == button || Elements(app).TryInspect(hovered, out ElementInfo h) && h.Parent == button).IsTrue();
        host.Click(save.X + 6, save.Y + 6);
        host.Settle();
        await Assert.That(app.Saves).IsEqualTo(0);
        await Assert.That(inspector.Picking).IsFalse();
        await Assert.That(inspector.Source).IsEqualTo($"tests/GpuCs.Tests/InspectorTests.cs:{app.SaveLine}");
        await Assert.That(inspector.RowIds.IndexOf(inspector.Selected) >= 0).IsTrue(); // its rows opened down to it
        window.Settle();
        await Assert.That(window.Dump()).Contains("InspectorTests.cs:" + app.SaveLine);

        // Picking over, clicks reach the app again; the inspector follows its renders.
        host.Click(save.Center.X, save.Center.Y);
        host.Settle();
        window.Advance(0.3); // it reads the window again at most five times a second
        await Assert.That(app.Saves).IsEqualTo(1);
        await Assert.That(window.Dump()).Contains("Saved 1 times");

        // Ctrl+Shift+I again closes it.
        host.Key(Keys.I, KeyModifiers.Ctrl | KeyModifiers.Shift);
        host.Settle();
        await Assert.That(string.Join(",", host.Windows.Select(w => w.Title))).IsEqualTo("Main");
        await Assert.That(app.Inspector).IsNull();
    }

    [Test]
    public async Task TheOutlineIsDrawnOverItsElementAndNeverTakesTheClick()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new InspectedApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 200, Fonts = fonts });
        host.Settle();
        RectF save = host.Find("Save", Role.Button).Bounds;
        RectF count = host.Find("Saved 0 times").Bounds;
        int inside = (int)save.X + 4, y = (int)save.Center.Y;
        byte[] before = host.Capture().Pixel(inside, y).ToArray();
        byte[] away = host.Capture().Pixel(5, 195).ToArray();

        Inspector inspector = app.OpenInspector();
        host.Settle();
        inspector.Select(ElementAt(host, app, "Save", Role.Button));
        host.Settle();
        RgbaImage shot = host.Capture();
        byte[] after = shot.Pixel(inside, y).ToArray();
        // Tinted blue over the button, the window elsewhere untouched.
        await Assert.That(after[2] > before[2] + 10).IsTrue();
        await Assert.That(shot.Pixel(5, 195).SequenceEqual(away)).IsTrue();
        // The outline's edge is drawn on the button's edge.
        byte[] edge = shot.Pixel((int)save.X, y).ToArray();
        await Assert.That(edge[2] > 150 && edge[2] > edge[0] + 60).IsTrue();

        // Over everything, and the button under it still takes the click.
        host.Click(save.Center.X, save.Center.Y);
        host.Settle();
        await Assert.That(app.Saves).IsEqualTo(1);
        await Assert.That(host.Find("Saved 1 times").Bounds).IsEqualTo(count);

        // Closing the inspector takes the outline away.
        host.PointerMove(5, 195);
        host.Settle();
        app.CloseInspector();
        host.Settle();
        await Assert.That(host.Capture().Pixel(inside, y).ToArray().AsSpan().SequenceEqual(before)).IsTrue();
    }

    [Test]
    public async Task RowsAndDetailsReadTheWayTheyWereWritten()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new InspectedApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 200, Fonts = fonts, Render = false });
        host.Settle();
        IElementInspector e = Elements(app);

        // A row says what the element is and what it shows; after it, muted, its key, the app's method and its line.
        int badge = Find(e, i => i.Label == "Badge");
        await Assert.That(e.TryInspect(badge, out ElementInfo b)).IsTrue();
        await Assert.That(Inspector.RowLabel(in b)).IsEqualTo("Column 'Badge'");
        await Assert.That(Inspector.RowDetail(in b)).IsEqualTo($"#3 · Badge · InspectorTests.cs:{app.BadgeLine}");
        int count = Find(e, i => i.Text == "Saved 0 times");
        await Assert.That(e.TryInspect(count, out ElementInfo c)).IsTrue();
        await Assert.That(Inspector.RowLabel(in c)).IsEqualTo("Text \"Saved 0 times\"");
        await Assert.That(Inspector.RowDetail(in c)).IsEqualTo($"#2 · Render · InspectorTests.cs:{app.CountLine}");

        // Values as they were written, not as records print: sizes, insets, colours, transforms and morph keys.
        Inspector inspector = app.OpenInspector();
        host.Settle();
        inspector.Select(badge);
        var details = inspector.Details.ToDictionary(d => d.Name, d => d.Value);
        await Assert.That(details["Source"]).IsEqualTo($"tests/GpuCs.Tests/InspectorTests.cs:{app.BadgeLine}, in Badge");
        await Assert.That(details["Key"]).IsEqualTo("#3");
        await Assert.That(details["Layout.Width"]).IsEqualTo("Fill 2");
        await Assert.That(details["Layout.Height"]).IsEqualTo("10");
        await Assert.That(details["Layout.Padding"]).IsEqualTo("4 top and bottom, 12 left and right");
        await Assert.That(details["Paint.Fill"]).IsEqualTo("#FF000080");
        await Assert.That(details["Paint.Transform"]).IsEqualTo("scale 1.03");
        await Assert.That(details["Paint.Morph"]).IsEqualTo("#5");

        // The tree shows the detail beside the label.
        HeadlessHost window = host.Windows.First(w => w.Title == "Inspector");
        window.Settle();
        await Assert.That(window.Dump()).Contains("#2 · Render · InspectorTests.cs:" + app.CountLine);
    }
}
