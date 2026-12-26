using CushtyUI.Hosting;
using CushtyUI.Text.FreeType;

namespace CushtyUI.Tests;

public class PageChangesTests
{
    private static readonly VectorPath Whole = VectorPath.Parse("M0 0h16v16z", 16);
    private static readonly VectorPath Part = VectorPath.Parse("M0 0h8v8z", 16);

    // What is told of a page described one way and then another, as the code before and after an edit does.
    private static (string Told, RectF Box) Told(Action<Ui<Msg>> before, Action<Ui<Msg>> after)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        bool edited = false;
        var app = new SceneApp(ui =>
        {
            using (ui.Column().Pad(20).Gap(10))
            {
                (edited ? after : before)(ui);
            }
        });
        using var host = new HeadlessHost(app, new HeadlessOptions { Fonts = fonts, Render = false });
        host.Settle();
        PageElement was = PageElement.Of(host.Elements, host.Elements.InspectRoot)!;
        edited = true;
        app.Rerender();
        host.Settle();
        var changes = new PageChanges(was, PageElement.Of(host.Elements, host.Elements.InspectRoot)!);
        using var told = new StringWriter();
        changes.Write(told);
        return (told.ToString().ReplaceLineEndings("\n"), changes.Box);
    }

    private static int Lines(string told) => told.AsSpan().Count('\n');

    [Test]
    public async Task ATextWrittenOverIsToldAsItWasAndIs()
    {
        (string told, RectF box) = Told(
            ui => Rows(ui, "Hello", "World"),
            ui => Rows(ui, "Hello", "Everyone"));
        await Assert.That(told).StartsWith("  Text \"World\" → \"Everyone\" [20,");
        await Assert.That(told).Contains($"{nameof(PageChangesTests)}.cs:");
        await Assert.That(Lines(told)).IsEqualTo(1);
        await Assert.That(box.Y).IsGreaterThan(20);
    }

    // An element with no id is known by its line, and a line put in above moves them all: they are still the same.
    [Test]
    public async Task ALinePutInAboveIsAllThatIsNew()
    {
        (string told, _) = Told(
            ui =>
            {
                ui.Text("First");
                ui.Button("Save", Msg.Toggle);
            },
            ui =>
            {
                ui.Text("Put in");
                ui.Text("First");
                ui.Button("Save", Msg.Toggle);
            });
        await Assert.That(told).StartsWith("  new Text \"Put in\" [20,20 ");
        await Assert.That(told).Contains("more moved or resized only");
        await Assert.That(Lines(told)).IsEqualTo(2);
    }

    [Test]
    public async Task SomethingTakenOutIsGone()
    {
        (string told, _) = Told(
            ui => Rows(ui, "One", "Two", "Three"),
            ui => Rows(ui, "One", "Three"));
        await Assert.That(told).StartsWith("  gone Text \"Two\"");
        await Assert.That(told).DoesNotContain("→");
    }

    [Test]
    public async Task ALookIsToldByWhatIsSet()
    {
        (string told, _) = Told(
            ui => ui.Row().Id("bar").Label("Bar").Role(Role.Group).Gap(4).Pad(8).Radius(2).Dispose(),
            ui => ui.Row().Id("bar").Label("Bar").Role(Role.Group).Gap(6).PadX(9).PadY(8).Radius(3).Dispose());
        await Assert.That(told).Contains("'Bar' gap 4 → 6, padding 8 → 9,8,9,8, radius 2 → 3");
        await Assert.That(told).DoesNotContain("row gap");
    }

    [Test]
    public async Task AnotherIconAndColourAreSeen()
    {
        (string told, _) = Told(
            ui => ui.Icon(Whole).Decorative().Size(16).TextColor(new ColorF(1, 0, 0)),
            ui => ui.Icon(Part).Decorative().Size(16).TextColor(new ColorF(0, 0, 1)));
        await Assert.That(told).Contains("text colour #FF0000 → #0000FF, shape");
    }

    // Many rows made by one line change as one thing.
    [Test]
    public async Task RowsFromOneLineAreToldOnce()
    {
        (string told, _) = Told(ui => Boxes(ui, 10), ui => Boxes(ui, 14));
        await Assert.That(told).Contains("height 10 → 14");
        await Assert.That(told).Contains("(and 29 more from that line)");
        await Assert.That(Lines(told)).IsLessThanOrEqualTo(2);
    }

    [Test]
    public async Task NothingOtherwiseIsSaidToBeSo()
    {
        (string told, RectF box) = Told(ui => Rows(ui, "Same"), ui => Rows(ui, "Same"));
        await Assert.That(told).IsEqualTo("  no element on this page changed\n");
        await Assert.That(box.IsEmpty).IsTrue();
    }

    private static void Rows(Ui<Msg> ui, params string[] texts)
    {
        foreach (string text in texts)
        {
            ui.Text(text);
        }
    }

    private static void Boxes(Ui<Msg> ui, float height)
    {
        for (int row = 0; row < 30; row++)
        {
            ui.Box().Id(row).Height(height);
        }
    }
}
