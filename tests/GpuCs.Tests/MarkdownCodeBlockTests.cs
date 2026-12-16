using GpuCs.Hosting;
using GpuCs.Text;
using GpuCs.UI;

namespace GpuCs.Tests;

public class MarkdownCodeBlockTests
{
    private const string Source =
        "Before\n\n```mermaid\nsequenceDiagram\n    A->>B: hello\n```\n\n```json\n{ \"answer\": 42 }\n```\n\nAfter";

    private sealed class DiagramsApp(bool hook) : ComponentApp
    {
        private readonly MarkdownDocument _document = MarkdownDocument.Parse(Source);
        public readonly List<string> Offered = [];

        protected override void Render()
        {
            Func<MarkdownPart, bool>? blocks = hook ? DrawBlock : null;
            Markdown(_document, codeBlocks: blocks);
        }

        // Draws a mermaid block as a stand-in for a diagram, and leaves every other block to be shown as code.
        private bool DrawBlock(MarkdownPart part)
        {
            Offered.Add(part.Language);
            if (part.Language != "mermaid")
            {
                return false;
            }

            using (Column(role: Role.Image, label: "Diagram").Pad(8))
            {
                Text("A diagram drawn by the app");
            }

            return true;
        }
    }

    // Given codeBlocks, a Markdown document offers it each fenced code block: one it draws stands in the block's place,
    // one it declines is shown as code, as every block is without it.
    [Test]
    public async Task AnAppDrawsTheCodeBlocksItWantsAndTheRestShowAsCode()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new DiagramsApp(hook: true);
        using (var host = new HeadlessHost(app, new HeadlessOptions { Width = 500, Height = 400, Fonts = fonts }))
        {
            host.Settle();
            string tree = host.Dump();
            await Assert.That(string.Join(",", app.Offered.Distinct())).IsEqualTo("mermaid,json");
            await Assert.That(host.Find("Diagram", Role.Image).Bounds.Height).IsGreaterThan(0);
            await Assert.That(tree).DoesNotContain("sequenceDiagram");
            await Assert.That(tree).Contains("answer");
            await Assert.That(host.Check()).IsEmpty();
        }

        var plain = new DiagramsApp(hook: false);
        using (var host = new HeadlessHost(plain, new HeadlessOptions { Width = 500, Height = 400, Fonts = fonts }))
        {
            host.Settle();
            string tree = host.Dump();
            await Assert.That(tree).Contains("sequenceDiagram");
            await Assert.That(tree).DoesNotContain("image \"Diagram\"");
        }
    }
}
