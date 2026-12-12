using GpuCs.Desktop;
using GpuCs.Text;
using GpuCs.UI;

namespace GpuCs.Tests;

// A page that scrolls as a whole, a long column among its other content (an app's Settings › Models: a
// heading, 700 models, then more settings), describes only the column's rows near the view: a render costs a
// screenful's worth, where describing them all made 2,184 elements and grew every table for the rest of the session.
public class RowsNearViewTests
{
    private const int Models = 1_000;

    [Test]
    public async Task OnlyTheRowsNearTheViewAreDescribedAndTheRestStandAsSpace()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var page = new ModelsPage();
        using var host = new HeadlessHost(page, new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts });
        host.Settle();

        int described = host.Semantics()
            .Count(node => node.Name?.StartsWith("Model ", StringComparison.Ordinal) == true);
        await Assert.That(described).IsGreaterThan(5).And.IsLessThan(60);
        await Assert.That(host.Find("Models").Bounds.Y).IsLessThan(40);
        await Assert.That(page.Tree.NodeCapacity).IsLessThan(1_024);

        // The end is described from the start, below the space the rows stand as: it scrolls into view.
        for (int wheel = 0; wheel < 100 && host.Find("The end").Bounds.Bottom > 300; wheel++)
        {
            host.Wheel(200, 150, 0, 4000);
            host.Settle();
        }

        SemanticNode end = host.Find("The end");
        SemanticNode last = host.Find($"Model {Models - 1}");
        await Assert.That(end.Bounds.Bottom).IsLessThanOrEqualTo(300);
        await Assert.That(end.Bounds.Y - last.Bounds.Bottom).IsEqualTo(ModelsPage.Gap).Within(1f);
        await Assert.That(page.Tree.NodeCapacity).IsLessThan(1_024);
    }

    // A virtual list placed every row at its start whatever the list's ItemsCenter said, so each row had to centre
    // a column of its own.
    [Test]
    public async Task AVirtualListPlacesANarrowRowAsItsItemsAlignSays()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var options = new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts };
        using var host = new HeadlessHost(new CentredListPage(), options);
        host.Settle();

        RectF row = host.Find("Row 0").Bounds;
        await Assert.That(row.Width).IsEqualTo(CentredListPage.RowWidth).Within(0.5f);
        await Assert.That(row.X + (row.Width / 2)).IsEqualTo(200).Within(1f);
    }
}

internal sealed class ModelsPage : ComponentApp
{
    public const int Gap = 4;
    private readonly long[] _keys = [.. Enumerable.Range(0, 1_000).Select(model => (long)model)];

    protected override void Render()
    {
        using (Column().Grow().ScrollY().Gap(Gap))
        {
            Text("Models").Heading();
            using (Container<Command> models = Column(label: "Model list").Gap(Gap))
            {
                foreach (int model in models.RowsNearView(_keys))
                {
                    Text(Format($"Model {model}"), id: model);
                }
            }

            Text("The end");
        }
    }
}

internal sealed class CentredListPage : ComponentApp
{
    public const float RowWidth = 100;

    protected override void Render()
    {
        using (Container<Command> list = Column(label: "Rows").Grow().ItemsCenter().Virtualize(50, 30))
        {
            foreach (int row in list.RowsOnScreen)
            {
                Box(id: row).Width(RowWidth).Height(30).Label($"Row {row}");
            }
        }
    }
}
