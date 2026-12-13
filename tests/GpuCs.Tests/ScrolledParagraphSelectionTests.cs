using GpuCs.Desktop;
using GpuCs.Text;
using GpuCs.UI;

namespace GpuCs.Tests;

public class ScrolledParagraphSelectionTests
{
    private const string Signed =
        "It signs the payload with the policy signing key, and the signature travels in a header. An ETag allows "
        + "304 Not Modified.";

    // A selectable paragraph of spans in a view scrolled down took the scroll off twice, its own presented place
    // having it already, so a double click on its first line selected a word on its last, as an editor's reading view
    // showed on a list far down a document.
    [Test]
    public async Task AScrolledParagraphSelectsTheWordClicked()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SceneApp(ui =>
        {
            ui.Root.Pad(16);
            using (ui.Column().Size(400, 300).Gap(8).ScrollY().Selectable().Label("Reading"))
            {
                for (int filler = 0; filler < 40; filler++)
                {
                    ui.Text($"Paragraph {filler} above.", id: filler);
                }

                using (ui.Paragraph(id: "signed").Wrap().Selectable())
                {
                    ui.Span("It signs the payload with the policy signing key, ");
                    ui.Span("and the signature travels in a header. ");
                    ui.Span("An ETag allows ");
                    ui.Span("304 Not Modified").Font(FontId.Monospace).PadX(5);
                    ui.Span(".");
                }
            }
        });
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 440, Height = 340, Fonts = fonts });
        host.Settle();
        RectF reading = host.Find("Reading").Bounds;
        host.Wheel(reading.Center.X, reading.Center.Y, 0, 2000);
        host.Settle();
        RectF paragraph = host.Find(Signed, Role.Text).Bounds;
        await Assert.That(paragraph.Bottom).IsLessThanOrEqualTo(reading.Bottom);

        // "signs", on the first line.
        float x = paragraph.X + 30;
        float y = paragraph.Y + 8;
        host.Click(x, y);
        host.Click(x, y, clicks: 2);
        host.Settle();
        char[] buffer = [];
        int length = app.Tree.GetSelectedText(ref buffer);
        await Assert.That(new string(buffer, 0, length).Trim()).IsEqualTo("signs");
        await Assert.That(host.Check()).IsEmpty();
    }
}
