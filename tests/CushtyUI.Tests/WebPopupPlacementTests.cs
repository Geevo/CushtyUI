using CushtyUI.Platform.Linux;

namespace CushtyUI.Tests;

// A web page's popups (a select's list, a right-click menu) are drawn over the page, so the page is their screen: a
// list under a select near the page's foot opened past it and was cut off. They're placed as a compositor places
// one on a screen, from the anchors and gravities the toolkit asks for. The numbers are a GTK 3 page's on Linux.
public class WebPopupPlacementTests
{
    private const uint BottomLeft = 6, BottomRight = 8;
    private const int PageWidth = 936, PageHeight = 420;

    private static WebCompositor.Positioner Under((int X, int Y, int Width, int Height) anchor, int width,
        int height, (int X, int Y) offset = default) =>
        new()
        {
            Width = width,
            Height = height,
            Anchor = anchor,
            AnchorEdge = BottomLeft,
            Gravity = BottomRight,
            Offset = offset,
        };

    [Test]
    public async Task AListThatFitsUnderItsSelectGoesThere()
    {
        var place = Under((40, 80, 200, 30), 200, 177);

        await Assert.That(place.Within(0, 0, PageWidth, PageHeight)).IsEqualTo((40, 110, 200, 177));
    }

    [Test]
    public async Task AListThatWouldRunOffThePageFootOpensAboveItsSelect()
    {
        var place = Under((40, 370, 200, 30), 200, 152);

        await Assert.That(place.Within(0, 0, PageWidth, PageHeight)).IsEqualTo((40, 218, 200, 152));
    }

    [Test]
    public async Task AFlipFlipsTheOffsetToo()
    {
        var place = Under((40, 370, 200, 30), 200, 152, offset: (0, 4));

        await Assert.That(place.Within(0, 0, PageWidth, PageHeight)).IsEqualTo((40, 214, 200, 152));
    }

    [Test]
    public async Task AMenuAtThePageEndOpensBackwards()
    {
        var place = Under((900, 100, 1, 1), 117, 108);

        await Assert.That(place.Within(0, 0, PageWidth, PageHeight)).IsEqualTo((784, 101, 117, 108));
    }

    [Test]
    public async Task AMenuFittingNeitherWaySlidesAlong()
    {
        var place = Under((60, 10, 1, 1), 117, 108);

        await Assert.That(place.Within(0, 0, 150, PageHeight)).IsEqualTo((33, 11, 117, 108));
    }

    [Test]
    public async Task APopupTallerThanThePageIsCutToIt()
    {
        var place = Under((40, 80, 200, 30), 200, 600);

        await Assert.That(place.Within(0, 0, PageWidth, PageHeight)).IsEqualTo((40, 0, 200, 420));
    }

    [Test]
    public async Task ASubmenuIsKeptInsideThePageFromWhereItsMenuIs()
    {
        var place = Under((100, 20, 117, 22), 117, 108);

        // Its menu is at (800, 300) in the page: it runs off the end either way, so slides back, and opens upwards.
        (int x, int y, _, _) = place.Within(800, 300, PageWidth, PageHeight);

        await Assert.That((800 + x, 300 + y)).IsEqualTo((819, 212));
    }
}
