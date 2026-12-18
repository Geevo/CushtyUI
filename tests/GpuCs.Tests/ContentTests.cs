using GpuCs.Hosting;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

// Content(title) is what the window shows: the page's own column, filling the room it's given, the window's main
// landmark named after the page, and the window's title, which follows the page placed in it.
public class ContentTests
{
    private sealed class InboxPage : Page
    {
        protected override void Render()
        {
            using (Content("Inbox").Pad(12))
            {
                Text("3 unread");
            }
        }
    }

    private sealed class SentPage : Page
    {
        protected override void Render()
        {
            using (Content("Sent").Pad(12))
            {
                Text("Nothing sent");
            }
        }
    }

    private sealed partial class MailApp : ComponentApp
    {
        public bool ShowSent;
        public bool Nested;
        private readonly InboxPage _inbox = new();
        private readonly SentPage _sent = new();

        protected override void Render()
        {
            using (Row().FillWidth().Grow())
            {
                using (Column(role: Role.Navigation, label: "Folders").Width(120))
                {
                    Text("Folders");
                }

                if (Nested)
                {
                    using (Content("Mail"))
                    {
                        Place(_inbox);
                    }
                }
                else
                {
                    Place(ShowSent ? _sent : _inbox);
                }
            }
        }
    }

    [Test]
    public async Task ThePagePlacedNamesTheWindowAndIsItsMainLandmark()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new MailApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 600, Height = 300, Fonts = fonts });
        host.Settle();
        await Assert.That(host.Title).IsEqualTo("Inbox");
        SemanticNode main = host.Find("Inbox", Role.Main);
        await Assert.That((main.Bounds.Width, main.Bounds.Height)).IsEqualTo((480f, 300f)); // all the row leaves it

        app.ShowSent = true;
        app.Invalidate();
        host.Settle();
        await Assert.That(host.Title).IsEqualTo("Sent");
        await Assert.That(host.Find("Sent", Role.Main).Name).IsEqualTo("Sent");
        await Assert.That(host.Check().Any(problem => problem.Code == "two-content")).IsFalse();
    }

    // A Content in another's, a page placed in a view that took the window's content as its own, is the check's.
    [Test]
    public async Task ASecondContentInTheWindowIsAProblem()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new MailApp { Nested = true };
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 600, Height = 300, Fonts = fonts });
        host.Settle();
        ElementProblem[] found = [.. host.Check().Where(problem => problem.Code == "two-content")];
        await Assert.That(found.Length).IsEqualTo(1);
        await Assert.That(found[0].Message).Contains("after \"Mail\"");
        await Assert.That(found[0].Where).Contains("ContentTests.cs:");
    }
}
