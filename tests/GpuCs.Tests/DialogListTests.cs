using GpuCs.Diagnostics;
using GpuCs.Hosting;
using GpuCs.Text;
using GpuCs.UI;

namespace GpuCs.Tests;

// A dialog with more rows than its window has room for, and a button under them.
internal sealed partial class LongDialogApp(bool grow, int rows) : App
{
    public const float Share = 0.8f;

    protected override void Render()
    {
        using (Content("Page"))
        {
            using (Dialog(label: "Shortcuts").MaxHeightOfParent(Share).Gap(8))
            {
                Text("Shortcuts").Heading();
                Container<Command> list = Column(label: "List", role: Role.Group).ScrollY();
                if (grow)
                {
                    list.Grow();
                }
                else
                {
                    list.Shrink();
                }

                using (list)
                {
                    for (int row = 0; row < rows; row++)
                    {
                        Text($"Row {row}", id: row);
                    }
                }

                Button("Done", DoneCommand);
            }
        }
    }

    [Command]
    private void Done()
    {
    }
}

// A list told to grow in a column with no height to give: it is 0 px high.
internal sealed partial class NoRoomApp(bool closed) : App
{
    protected override void Render()
    {
        using (Content("Page").ItemsStart())
        {
            using (Column().Width(200))
            {
                Container<Command> list = Column(label: "List", role: Role.Group).ScrollY();
                if (closed)
                {
                    list.Height(0);
                }
                else
                {
                    list.Grow();
                }

                using (list)
                {
                    Text("One");
                    Text("Two");
                }
            }
        }
    }
}

public class DialogListTests
{
    private const int WindowHeight = 400;

    private static HeadlessHost Open(App app, FontLibrary fonts)
    {
        var host = new HeadlessHost(
            app,
            new HeadlessOptions { Width = 500, Height = WindowHeight, Fonts = fonts, Render = false });
        host.Settle();
        return host;
    }

    // The dialog is as tall as it may be, its list scrolls in what's left, and the button under it is in view.
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task ALongListScrollsInsideItsDialog(bool grow)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost host = Open(new LongDialogApp(grow, rows: 60), fonts);
        SemanticNode dialog = host.Find("Shortcuts", Role.Dialog);
        SemanticNode list = host.Find("List");
        SemanticNode title = host.Find("Shortcuts", Role.Text);
        SemanticNode done = host.Find("Done", Role.Button);
        await Assert.That(dialog.Bounds.Height).IsEqualTo(WindowHeight * LongDialogApp.Share).Within(1);
        await Assert.That(list.Bounds.Height).IsGreaterThan(100);
        await Assert.That(title.Bounds.Y).IsGreaterThan(dialog.Bounds.Y);
        await Assert.That(done.Bounds.Y).IsGreaterThan(list.Bounds.Bottom);
        await Assert.That(done.Bounds.Bottom).IsLessThan(dialog.Bounds.Bottom);
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task AShortListTakesOnlyItsRows(bool grow)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost host = Open(new LongDialogApp(grow, rows: 3), fonts);
        SemanticNode list = host.Find("List");
        await Assert.That(list.Bounds.Bottom).IsEqualTo(host.Find("Row 2").Bounds.Bottom).Within(1);
        await Assert.That(host.Find("Shortcuts", Role.Dialog).Bounds.Height).IsLessThan(WindowHeight / 2);
    }

    [Test]
    public async Task CheckNamesAListWithNoHeight()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost host = Open(new NoRoomApp(closed: false), fonts);
        List<ElementProblem> problems = host.Check();
        await Assert.That(problems.Count(problem => problem.Code == "cut-off")).IsEqualTo(1)
            .Because(HeadlessScriptTests.Run(host, "dump all"));
        await Assert.That(string.Join("\n", problems)).Contains("0 px high");

        using HeadlessHost shut = Open(new NoRoomApp(closed: true), fonts);
        await Assert.That(shut.Check().Where(problem => problem.Code == "cut-off")).IsEmpty();
    }
}
