using GpuCs.Hosting;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

// A page's ids are its own. A control in the framework numbers its parts from 1 inside the element the page made (a
// badge's pill, dot and text), so Focus(1), BoundsOf(1), FocusIsIn(1) and LabelledBy(2) on a page found the first
// control's part rather than the page's element. And two of the page's own elements with one id are noted when a lookup
// takes the first.
public partial class PageIdTests
{
    private sealed partial class CardsApp : App
    {
        private readonly TextEditor _title = new();

        public bool SecondCardHasId { get; set; }

        public bool FocusIsInCard { get; private set; }

        public RectF CardBounds { get; private set; }

        [Command]
        private void Edit()
        {
            Focus(1);
        }

        [Command]
        private void Look()
        {
            FocusIsInCard = FocusIsIn(1);
            CardBounds = BoundsOf(1);
        }

        protected override void Render()
        {
            using (Content("Cards").Pad(16).Gap(12))
            {
                Badge("Draft", NoticeKind.Warning);
                Text("Title", id: 2);
                using (Card(id: 1).Pad(12).Gap(8))
                {
                    Badge("New", NoticeKind.Success);
                    TextField(_title).LabelledBy(2);
                }

                if (SecondCardHasId)
                {
                    using (Row())
                    {
                        Text("Another card", id: 1);
                    }
                }

                Button("Edit", EditCommand);
                Button("Look", LookCommand);
            }
        }
    }

    private static HeadlessHost Host(CardsApp app, FontLibrary fonts)
    {
        var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 400, Fonts = fonts });
        host.Settle();
        return host;
    }

    [Test]
    public async Task FocusByIdFindsThePagesElementNotAControlsPart()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new CardsApp();
        using HeadlessHost host = Host(app, fonts);
        host.Click("Edit", Role.Button);
        host.Settle();
        await Assert.That(host.Focused?.Role).IsEqualTo(Role.TextField);
        await Assert.That(host.TakeNotes()).IsEmpty();
        host.Click("Look", Role.Button);
        await Assert.That(app.FocusIsInCard).IsFalse(); // the click moved the focus to the button
        await Assert.That(app.CardBounds.Height).IsGreaterThan(40);
    }

    [Test]
    public async Task AControlsPartsAreNoIdOfThePages()
    {
        // The badge's text is its part 2: the dump and a screen reader's automation id said id=2, and the field
        // labelled by the page's text 2 was named by the badge beside it, nearer.
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost host = Host(new CardsApp(), fonts);
        SemanticNode badge = host.Find("New", Role.Text);
        await Assert.That(badge.Key).IsNull();
        await Assert.That(host.Find("Title", Role.TextField)).IsNotNull();
    }

    [Test]
    public async Task AnIdTwoElementsShareIsNoted()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new CardsApp { SecondCardHasId = true };
        using HeadlessHost host = Host(app, fonts);
        host.Click("Edit", Role.Button);
        host.Settle();
        IReadOnlyList<string> notes = host.TakeNotes();
        await Assert.That(notes.Count).IsEqualTo(1);
        await Assert.That(notes[0])
            .Contains("Focus(1): more than one element has that id (tests/GpuCs.Tests/PageIdTests.cs:");
    }
}
