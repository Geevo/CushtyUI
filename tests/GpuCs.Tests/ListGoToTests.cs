using GpuCs.Hosting;
using GpuCs.Platform;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>
/// A list whose rows are not the height it was told to expect, gone to its end, to a row and to a place.
/// </summary>
public sealed partial class UnevenListApp : App
{
    private readonly ListRows _rows = new(72);

    public UnevenListApp(int rows, int first)
    {
        _rows.Reset(rows);
        if (first > 0)
        {
            _rows.ShowAtTop(first);
        }
    }

    public bool Sticks { get; init; }

    public int Oldest { get; private set; } = 1000;

    protected override void Render()
    {
        using (Content("List"))
        {
            using (Container list = Column(id: "list", label: "Rows").Grow().Pad(8)
                .Virtualize(_rows, EdgesCommand).StickToEnd(Sticks))
            {
                foreach (int row in list.RowsOnScreen)
                {
                    int number = Oldest + row;
                    int height = number % 10 == 0 ? 60 : 20;
                    using (Row(id: number, role: Role.Article, label: $"Row {number}").Height(height))
                    {
                        Box(role: Role.Button, label: $"Open {number}").Size(80, 16).OnClick(EdgesCommand);
                    }
                }
            }
        }
    }

    [Command]
    private void Edges()
    {
    }

    public void GoToEnd() => ScrollTo("list", float.MaxValue);

    public void GoToPlace(float y) => ScrollTo("list", y);

    public void GoToRow(int row, bool centred) => ScrollToRow("list", row, centred);

    public void AddAbove(int count)
    {
        Oldest -= count;
        _rows.Insert(0, count);
        Invalidate();
    }

    public void TakeAbove(int count)
    {
        Oldest += count;
        _rows.Remove(0, count);
        Invalidate();
    }
}

public class ListGoToTests
{
    private const int Height = 400;

    private static HeadlessHost Open(UnevenListApp app, FontLibrary fonts)
    {
        var host = new HeadlessHost(
            app,
            new HeadlessOptions { Width = 500, Height = Height, Fonts = fonts, Render = false });
        host.Settle();
        return host;
    }

    // The end was that of the rows as estimated: a list opened part of the way down was left there with no rows.
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task ScrollToPastTheEndShowsTheLastRow(bool sticks)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new UnevenListApp(200, first: 100) { Sticks = sticks };
        using HeadlessHost host = Open(app, fonts);
        app.GoToEnd();
        host.Settle();
        RectF last = host.Find("Row 1199", Role.Article).Bounds;
        await Assert.That(last.Bottom).IsEqualTo(Height - 8).Within(1f);
        await Assert.That(last.Height).IsEqualTo(20f).Within(0.5f);
    }

    [Test]
    public async Task ScrollToTheStartShowsTheFirstRowUnderTheListsPadding()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new UnevenListApp(200, first: 100);
        using HeadlessHost host = Open(app, fonts);
        app.GoToPlace(0);
        host.Settle();
        await Assert.That(host.Find("Row 1000", Role.Article).Bounds.Y).IsEqualTo(8f).Within(0.5f);
    }

    // It went to where the row was estimated to be and stopped there, the row far out of view once those round it were
    // measured.
    [Test]
    [Arguments(100, 20, true)]
    [Arguments(100, 20, false)]
    [Arguments(0, 150, true)]
    [Arguments(0, 150, false)]
    public async Task ScrollToRowShowsARowNotMeasuredYet(int first, int row, bool centred)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new UnevenListApp(200, first);
        using HeadlessHost host = Open(app, fonts);
        app.GoToRow(row, centred);
        host.Settle();
        RectF shown = host.Find($"Row {1000 + row}", Role.Article).Bounds;
        await Assert.That(shown.Height).IsEqualTo(60f).Within(0.5f);
        await Assert.That(shown.Y).IsGreaterThanOrEqualTo(0f);
        await Assert.That(shown.Bottom).IsLessThanOrEqualTo(Height);
        if (centred)
        {
            await Assert.That(shown.Center.Y).IsEqualTo(Height / 2).Within(1f);
        }
    }

    // On the way to a row, the wheel has the list: rows measured after that don't take it back.
    [Test]
    public async Task ScrollingOnTheWayToARowGivesItUp()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new UnevenListApp(200, first: 100);
        using HeadlessHost host = Open(app, fonts);
        app.GoToRow(20, centred: true);
        host.Pump();
        host.Pump();
        host.Wheel(250, 200, 0, 100000);
        host.Settle();
        await Assert.That(host.Find("Row 1199", Role.Article).Bounds.Bottom).IsEqualTo(Height - 8).Within(1f);
    }

    // The rows to draw were worked out from the offset of before the rows above came: other rows altogether for that
    // render, so those on screen were made anew, and the focus went with the one that had it.
    [Test]
    public async Task RowsAddedOrTakenAboveLeaveTheFocusWhereItIs()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new UnevenListApp(200, first: 100);
        using HeadlessHost host = Open(app, fonts);
        SemanticNode open = host.Find("Open 1103", Role.Button);
        host.Click(open.Bounds.Center.X, open.Bounds.Center.Y);
        host.Settle();
        await Assert.That(host.Focused?.Name).IsEqualTo("Open 1103");
        float y = host.Find("Open 1103", Role.Button).Bounds.Y;

        app.AddAbove(200);
        host.Settle();
        await Assert.That(host.Focused?.Name).IsEqualTo("Open 1103");
        await Assert.That(host.Find("Open 1103", Role.Button).Bounds.Y).IsEqualTo(y).Within(0.5f);

        app.TakeAbove(200);
        host.Settle();
        await Assert.That(host.Focused?.Name).IsEqualTo("Open 1103");
        await Assert.That(host.Find("Open 1103", Role.Button).Bounds.Y).IsEqualTo(y).Within(0.5f);
    }
}
