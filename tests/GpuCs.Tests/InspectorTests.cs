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

    // The line after the call, where the element it marks is made.
    private static int NextLine([CallerLineNumber] int line = 0) => line + 1;

    protected override void Render(Ui<InsMsg> ui)
    {
        ui.Root.Padding(20).Gap(10).Fill(new ColorF(0.1f, 0.1f, 0.1f, 1));
        RowLine = NextLine();
        using (ui.Row().Key(1).Gap(8).Begin())
        {
            SaveLine = NextLine();
            ui.Button(new InsMsg(InsAct.Save), "Save").Key(1).Width(120).Height(40);
            TextLine = NextLine();
            ui.Text("Plain words").Key(2);
            CheckLine = NextLine();
            ui.Checkbox(false, new InsMsg(InsAct.None), "Remember").Key(3);
        }

        CountLine = NextLine();
        ui.Text($"Saved {Saves} times").Key(2);
        Badge(ui);
    }

    private void Badge(Ui<InsMsg> ui)
    {
        BadgeLine = NextLine();
        ui.Box().Key(3).Morph(5).Padding(12, 4).Width(Length.Fill(2)).Height(10).Scale(1.03f)
            .Fill(new ColorF(1, 0, 0, 0.5f)).Label("Badge");
    }

    protected override void Update(UiContext ui, InsMsg message)
    {
        if (message.Act == InsAct.Save)
        {
            Saves++;
        }
    }
}

public class InspectorTests
{
    private static IElementInspector Elements(InspectedApp app) => (IElementInspector)app.SemanticTree!;

    private static int Find(IElementInspector elements, Func<ElementInfo, bool> match)
    {
        for (int id = 0; id < 4096; id++)
        {
            if (elements.TryInspect(id, out ElementInfo info) && match(info))
            {
                return id;
            }
        }

        return -1;
    }

    private static int ElementAt(HeadlessHost host, InspectedApp app, string name, Role role)
    {
        SemanticNode node = host.Find(name, role);
        return Elements(app).ElementOfVisual(node.VisualId);
    }

    [Test]
    public async Task EachElementKnowsTheAppLineThatDescribedIt()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new InspectedApp();
        using var host = new HeadlessHost(app,
            new HeadlessOptions { Width = 400, Height = 200, Fonts = fonts, Render = false });
        host.Settle();
        IElementInspector elements = Elements(app);

        // The button is described at its line, though Button makes it with Row and Box inside the framework.
        int button = ElementAt(host, app, "Save", Role.Button);
        await Assert.That(elements.TryInspect(button, out ElementInfo buttonInfo)).IsTrue();
        await Assert.That(buttonInfo.SourceLine).IsEqualTo(app.SaveLine);
        await Assert.That(buttonInfo.SourceShort).IsEqualTo("tests/GpuCs.Tests/InspectorTests.cs");
        await Assert.That(buttonInfo.KeyText).IsEqualTo("#1");

        // Row() calls Box() inside: the row keeps the app's line, not the framework's.
        await Assert.That(elements.TryInspect(buttonInfo.Parent, out ElementInfo row)).IsTrue();
        await Assert.That(row.Kind).IsEqualTo("Row");
        await Assert.That(row.SourceLine).IsEqualTo(app.RowLine);

        // Plain and interpolated text both carry theirs.
        int plain = Find(elements, element => element.Text == "Plain words");
        await Assert.That(elements.TryInspect(plain, out ElementInfo plainInfo)).IsTrue();
        await Assert.That(plainInfo.SourceLine).IsEqualTo(app.TextLine);
        int count = Find(elements, element => element.Text == "Saved 0 times");
        await Assert.That(elements.TryInspect(count, out ElementInfo countInfo)).IsTrue();
        await Assert.That(countInfo.SourceLine).IsEqualTo(app.CountLine);

        // A checkbox's label is a part of the control: no line of its own; the checkbox has the app's.
        int label = Find(elements, element => element.Text == "Remember");
        await Assert.That(elements.TryInspect(label, out ElementInfo labelInfo)).IsTrue();
        await Assert.That(labelInfo.SourceFile).IsNull();
        int owner = labelInfo.Parent;
        while (owner >= 0 && elements.TryInspect(owner, out ElementInfo ownerInfo) && ownerInfo.SourceFile == null)
        {
            owner = ownerInfo.Parent;
        }

        await Assert.That(elements.TryInspect(owner, out ElementInfo check)).IsTrue();
        await Assert.That(check.Kind).IsEqualTo("Checkbox");
        await Assert.That(check.SourceLine).IsEqualTo(app.CheckLine);
        await Assert.That(buttonInfo.Kind).IsEqualTo("Button");

        // No build machine path: Release maps the repository to /_/.
        await Assert.That(buttonInfo.SourceFile!.Contains("/home/", StringComparison.Ordinal)).IsFalse();
    }

    [Test]
    public async Task CtrlShiftIOpensTheInspectorAndPickingKeepsWhatWasClicked()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new InspectedApp();
        using var host = new HeadlessHost(app,
            new HeadlessOptions { Title = "Main", Width = 400, Height = 200, Fonts = fonts, Render = false });
        host.Settle();
        host.Key(Keys.I, KeyModifiers.Ctrl | KeyModifiers.Shift);
        host.Settle();
        await Assert.That(string.Join(",", host.Windows.Select(openWindow => openWindow.Title)))
            .IsEqualTo("Main,Inspector");
        Inspector inspector = app.Inspector!;
        await Assert.That(inspector.RowCount > 3).IsTrue();
        HeadlessHost window = host.Windows.First(openWindow => openWindow.Title == "Inspector");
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
        bool showsButton = hovered == button
            || Elements(app).TryInspect(hovered, out ElementInfo hoveredInfo) && hoveredInfo.Parent == button;
        await Assert.That(showsButton).IsTrue();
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
        await Assert.That(string.Join(",", host.Windows.Select(openWindow => openWindow.Title))).IsEqualTo("Main");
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
        using var host = new HeadlessHost(app,
            new HeadlessOptions { Width = 400, Height = 200, Fonts = fonts, Render = false });
        host.Settle();
        IElementInspector elements = Elements(app);

        // A row says what the element is and what it shows; after it, muted, its key, the app's method and its line.
        int badge = Find(elements, element => element.Label == "Badge");
        await Assert.That(elements.TryInspect(badge, out ElementInfo badgeInfo)).IsTrue();
        await Assert.That(Inspector.RowLabel(in badgeInfo)).IsEqualTo("Box 'Badge'");
        await Assert.That(Inspector.RowDetail(in badgeInfo))
            .IsEqualTo($"#3 · Badge · InspectorTests.cs:{app.BadgeLine}");
        int count = Find(elements, element => element.Text == "Saved 0 times");
        await Assert.That(elements.TryInspect(count, out ElementInfo countInfo)).IsTrue();
        await Assert.That(Inspector.RowLabel(in countInfo)).IsEqualTo("Text \"Saved 0 times\"");
        await Assert.That(Inspector.RowDetail(in countInfo))
            .IsEqualTo($"#2 · Render · InspectorTests.cs:{app.CountLine}");

        // Values as they were written, not as records print: sizes, insets, colours, transforms and morph keys.
        Inspector inspector = app.OpenInspector();
        host.Settle();
        inspector.Select(badge);
        var details = inspector.Details.ToDictionary(detail => detail.Name, detail => detail.Value);
        await Assert.That(details["Source"])
            .IsEqualTo($"tests/GpuCs.Tests/InspectorTests.cs:{app.BadgeLine}, in Badge");
        await Assert.That(details["Key"]).IsEqualTo("#3");
        await Assert.That(details["Layout.Width"]).IsEqualTo("Fill 2");
        await Assert.That(details["Layout.Height"]).IsEqualTo("10");
        await Assert.That(details["Layout.Padding"]).IsEqualTo("4 top and bottom, 12 left and right");
        await Assert.That(details["Paint.Fill"]).IsEqualTo("#FF000080");
        await Assert.That(details["Paint.Transform"]).IsEqualTo("scale 1.03");
        await Assert.That(details["Paint.Morph"]).IsEqualTo("#5");

        // The tree shows the detail beside the label.
        HeadlessHost window = host.Windows.First(openWindow => openWindow.Title == "Inspector");
        window.Settle();
        await Assert.That(window.Dump()).Contains("#2 · Render · InspectorTests.cs:" + app.CountLine);
    }
}
