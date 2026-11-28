using GpuCs.Desktop;
using GpuCs.Diagnostics;
using GpuCs.Text;
using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>
/// What grew for a busier moment is given back once the window has been quiet for ten seconds: a page that showed
/// 20,000 rows once and then ten keeps arrays for ten, not 20,000, and draws the same.
/// </summary>
public class RestTrimTests
{
    private const int ManyRows = 20_000;

    [Test]
    public async Task ABigMomentIsGivenBackAtRest()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var page = new RestTrimPage();
        using var host = new HeadlessHost(page, new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts });
        host.Settle();
        RgbaImage before = host.Capture();
        int startNodes = page.Tree.NodeCapacity;
        int startVisuals = host.Compositor.Capacity.Visuals;

        Show(host, page, ManyRows);
        await Assert.That(page.Tree.NodeCapacity).IsGreaterThan(ManyRows);
        await Assert.That(host.Compositor.Capacity.Visuals).IsGreaterThan(ManyRows);

        Show(host, page, RestTrimPage.FewRows);
        host.Advance(UiContext.RestSeconds - 1);
        await Assert.That(host.Compositor.Trims).IsEqualTo(0); // nine seconds isn't rest yet
        await Assert.That(page.Tree.NodeCapacity).IsGreaterThan(ManyRows);

        host.Advance(2);
        host.Settle();
        await Assert.That(host.Compositor.Trims).IsEqualTo(1);
        await Assert.That(page.Tree.NodeCapacity).IsLessThanOrEqualTo(Math.Max(startNodes, 256));
        await Assert.That(page.Builder.Items.Length).IsLessThanOrEqualTo(1024);
        (int visuals, int tracks, int glyphs) = host.Compositor.Capacity;
        await Assert.That(visuals).IsLessThanOrEqualTo(Math.Max(startVisuals, 256));
        await Assert.That(tracks).IsLessThanOrEqualTo(Math.Max(startVisuals, 256));
        await Assert.That(glyphs).IsLessThanOrEqualTo(4096);

        // The same page draws the same, and grows again when it's asked to.
        await Assert.That(host.Capture().Pixels.SequenceEqual(before.Pixels)).IsTrue();
        host.Advance(UiContext.RestSeconds + 1);
        await Assert.That(host.Compositor.Trims).IsEqualTo(1); // nothing happened since: once is enough
        Show(host, page, 2_000);
        await Assert.That(page.Tree.NodeCapacity).IsGreaterThan(2_000);
    }

    [Test]
    public async Task InputPutsOffTheRest()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var page = new RestTrimPage();
        using var host = new HeadlessHost(page, new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts });
        host.Settle();
        for (int i = 0; i < 4; i++)
        {
            host.Advance(UiContext.RestSeconds / 2);
            host.PointerMove(20 + i, 20);
        }

        await Assert.That(host.Compositor.Trims).IsEqualTo(0);
        host.Advance(UiContext.RestSeconds + 1);
        await Assert.That(host.Compositor.Trims).IsEqualTo(1);
    }

    // A message posted from a background task woke the window but didn't count as activity: once it had rested, a
    // refresh that grew the page and went back to a few rows was never given back.
    [Test]
    public async Task APostedMessagePutsOffTheRest()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var page = new PostedRowsPage();
        using var host = new HeadlessHost(page, new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts });
        host.Settle();
        host.Advance(UiContext.RestSeconds + 1);
        await Assert.That(host.Compositor.Trims).IsEqualTo(1);

        page.Post(ManyRows);
        host.Settle();
        await Assert.That(page.Tree.NodeCapacity).IsGreaterThan(ManyRows);
        page.Post(RestTrimPage.FewRows);
        host.Settle();
        host.Advance(UiContext.RestSeconds - 1);
        await Assert.That(host.Compositor.Trims).IsEqualTo(1);
        host.Advance(2);
        host.Settle();
        await Assert.That(host.Compositor.Trims).IsEqualTo(2);
        await Assert.That(page.Tree.NodeCapacity).IsLessThan(ManyRows);
    }

    private static void Show(HeadlessHost host, RestTrimPage page, int rows)
    {
        page.Rows = rows;
        page.Invalidate();
        host.Settle();
    }
}

internal sealed class RestTrimPage : UiApp
{
    public const int FewRows = 10;

    public int Rows = FewRows;

    protected override void Render(Ui<Command> ui)
    {
        using (ui.Column().Scroll().Begin())
        {
            for (int i = 0; i < Rows; i++)
            {
                ui.Text(ui.Format($"Row {i}"), key: i);
            }
        }
    }
}

// Shows as many rows as the last message posted to it says.
internal sealed class PostedRowsPage : UiApp<int>
{
    private int _rows = RestTrimPage.FewRows;

    protected override void Update(UiContext ui, int message)
    {
        _rows = message;
    }

    protected override void Render(Ui<int> ui)
    {
        using (ui.Column().Scroll().Begin())
        {
            for (int i = 0; i < _rows; i++)
            {
                ui.Text(ui.Format($"Row {i}"), key: i);
            }
        }
    }
}
