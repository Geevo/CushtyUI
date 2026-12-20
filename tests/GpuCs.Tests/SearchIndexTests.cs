using GpuCs.Hosting;
using GpuCs.Imaging;
using GpuCs.Text;
using GpuCs.UI;

namespace GpuCs.Tests;

// A page not shown, with a heading, a picture painted in code, a slider far down it with more below, and a line of
// text that says the same word.
internal sealed class MixerPage : Page
{
    public readonly SliderState Volume = new(0, 10, 4);
    public readonly ImageSource Cover;
    public int CoverPaints;

    public MixerPage() => Cover = ImageSource.Paint(4, 4, PaintCover);

    private byte[] PaintCover()
    {
        CoverPaints++;
        return new byte[4 * 4 * 4];
    }

    protected override void Render()
    {
        Text("Mixer").Title().HeadingLevel(1);
        Image(Cover, label: "Cover").Size(40, 40);
        for (int row = 0; row < 40; row++)
        {
            Text($"Track {row}", id: row + 1).Height(30);
        }

        Text("Drag the volume to hear it.");
        Slider(Volume, label: "Volume").Width(200);
        // A take in a frame that clips it, as a picture's frame does.
        using (Row().PadStart(24))
        using (Column().Size(160, 40).PadStart(20).Clip())
        {
            Text("Solo take").FillWidth().FillHeight();
        }

        for (int row = 0; row < 10; row++)
        {
            Text($"Send {row}", id: row + 100).Height(30);
        }
    }
}

// Two pages, one shown at a time; the other searched without being shown, and a match picked opens it and shows the
// match.
internal sealed partial class SearchApp : App
{
    public readonly SearchIndex Words = new();
    public readonly List<SearchHit> Hits = [];
    public readonly MixerPage Mixer = new();
    public string Query = "volume";
    private bool _mixer;

    protected override void Render()
    {
        using (Row().Gap(8).Pad(8))
        {
            Button("Find volume", FindCommand);
            Button("Open first", OpenCommand);
        }

        using (Content("Search").ScrollY())
        {
            if (_mixer)
            {
                Place(Mixer);
            }
            else
            {
                Text("Nothing open");
            }
        }
    }

    [Command]
    private void Find()
    {
        Index(Mixer, Words, group: 1);
        Hits.Clear();
        Words.Find(Query, Hits);
    }

    [Command]
    private void Open()
    {
        _mixer = true;
        Reveal(Hits[0].Element);
    }
}

public class SearchIndexTests
{
    // A view that was never placed is described off screen: the slider is found by its label, ranked as a name above
    // the line of text that says the same word, and found by what it is too.
    [Test]
    public async Task AViewNotShownIsFoundByWhatItSays()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SearchApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts });
        host.Settle();
        host.Click("Find volume", Role.Button);
        await Assert.That(app.Hits.Count).IsEqualTo(2);
        await Assert.That(app.Hits[0].Text).IsEqualTo("Volume");
        await Assert.That(app.Hits[0].Role).IsEqualTo(Role.Slider);
        await Assert.That(app.Hits[0].Rank).IsEqualTo(SearchRank.Name);
        await Assert.That(app.Hits[1].Rank).IsEqualTo(SearchRank.Text);
        await Assert.That(app.Hits[1].At).IsEqualTo(9);

        var found = new List<SearchHit>();
        app.Words.Find("SLIDER", found);
        await Assert.That(found.Count).IsEqualTo(1);
        await Assert.That(found[0].At).IsEqualTo(-1).Because("what it is matched, not its words");
        found.Clear();
        app.Words.Find("mixer", found);
        await Assert.That(found[0].Rank).IsEqualTo(SearchRank.Title);
        await Assert.That(host.Semantics().Any(node => node.Name == "Mixer")).IsFalse().Because("never placed");
        await Assert.That(app.Mixer.CoverPaints).IsEqualTo(0).Because("a picture is painted when drawn, not searched");
    }

    // Picked, the match's page is placed and the slider, 40 rows down it, is scrolled into the window and lit; the
    // light goes once its time is up, and the window rests.
    [Test]
    public async Task AMatchPickedIsScrolledIntoViewAndLitAWhile()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SearchApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts });
        host.Settle();
        host.Click("Find volume", Role.Button);
        host.Click("Open first", Role.Button);
        host.Settle();
        SemanticNode slider = host.Find("Volume", Role.Slider);
        float middle = slider.Bounds.Y + (slider.Bounds.Height / 2);
        await Assert.That(middle).IsGreaterThan(150).And.IsLessThan(200)
            .Because($"scrolled to the middle of the page under the bar, at {slider.Bounds}");
        await Assert.That(app.Mixer.CoverPaints).IsEqualTo(1).Because("placed, the picture is drawn and so painted");
        int marked = app.Tree.MarkedElement;
        await Assert.That(marked).IsEqualTo(app.Tree.Locate(app.Hits[0].Element));
        await Assert.That(marked).IsGreaterThanOrEqualTo(0);

        host.Advance(UiComponents.FoundSeconds + 0.5);
        host.Settle();
        await Assert.That(app.Tree.MarkedElement).IsEqualTo(-1);
        int frames = host.FramesRendered;
        host.Advance(2);
        await Assert.That(host.FramesRendered - frames).IsEqualTo(0).Because("nothing is left to draw");
    }

    // A match in a box that clips it is lit round the box: the glow shows past the box's edge while it's lit, and
    // is gone after.
    [Test]
    public async Task AMatchInABoxThatClipsItIsLitRoundTheBox()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SearchApp { Query = "solo" };
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts });
        host.Settle();
        host.Click("Find volume", Role.Button);
        host.Click("Open first", Role.Button);
        host.Settle();
        host.Advance(0.5);
        host.Settle();
        RectF take = host.Find("Solo take").Bounds;
        int x = (int)take.X - 20 - 3; // the frame's edge is 20 before the text
        int y = (int)(take.Y + (take.Height / 2));
        byte[] lit = host.Capture().Pixel(x, y).ToArray();

        host.Advance(UiComponents.FoundSeconds + 0.5);
        host.Settle();
        byte[] after = host.Capture().Pixel(x, y).ToArray();
        int difference = Math.Abs(lit[0] - after[0]) + Math.Abs(lit[1] - after[1]) + Math.Abs(lit[2] - after[2]);
        await Assert.That(difference).IsGreaterThan(30).Because($"lit {string.Join(',', lit)}, after "
            + string.Join(',', after));
    }

    // Finding allocates nothing once the list has room.
    [Test]
    [NotInParallel]
    public async Task FindingAllocatesNothing()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SearchApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts });
        host.Settle();
        host.Click("Find volume", Role.Button);
        var found = new List<SearchHit>(8);
        app.Words.Find("track", found);
        found.Clear();
        long before = GC.GetAllocatedBytesForCurrentThread();
        app.Words.Find("track", found);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        await Assert.That(found.Count).IsEqualTo(40);
        await Assert.That(allocated).IsEqualTo(0);
    }
}
