using GpuCs.Desktop;
using GpuCs.Text;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

// A rich editor taller than its box: finding scrolls the current match into view without taking the focus,
// and ScrollRichToBlock brings a block to the top.
public class RichScrollTests
{
    private sealed class LongDocApp : UiApp<SubMsg>
    {
        public readonly RichTextState Rich;

        public LongDocApp()
        {
            var html = new System.Text.StringBuilder();
            for (int i = 0; i < 40; i++) html.Append("<p>Line ").Append(i).Append(" of the long document.</p>");
            html.Append("<p>The <a href=\"https://example.org\">zebra</a> at the end.</p>");
            Rich = RichTextState.FromHtml(html.ToString());
        }

        protected override void Render(Ui<SubMsg> ui)
        {
            ui.Root.Fill(ui.Theme.Background).Padding(20).Gap(8);
            ui.Button(new SubMsg(1), "Find").Key(1);
            ui.Button(new SubMsg(2), "Top").Key(2);
            ui.Button(new SubMsg(3), "Last").Key(3);
            ui.RichTextEditor(Rich, new SubMsg(0), new SubMsg(0)).Key("doc").Label("Doc").Height(200).FillWidth();
        }

        protected override void Update(UiContext ui, SubMsg m)
        {
            switch (m.Act)
            {
                case 1: Rich.Find("zebra"); break;
                case 2: Tree.ScrollRichToBlock("doc", 0, ui.Now); break;
                case 3: Tree.ScrollRichToBlock("doc", Rich.BlockCount - 1, ui.Now); break;
            }
        }
    }

    private static bool LinkShows(HeadlessHost host) =>
        host.Semantics().FirstOrDefault(n => n.Role == Role.Link && n.Name == "zebra") is { } link && link.Is(SemanticState.Visible) && link.Bounds.Height > 0;

    [Test]
    public async Task FindScrollsToTheMatchAndTheOutlineScrollsToABlock()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new LongDocApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 640, Height = 480, Fonts = fonts });
        host.Settle();
        await Assert.That(LinkShows(host)).IsFalse();

        host.Click("Find", Role.Button);
        host.Settle();
        await Assert.That(app.Rich.CurrentMatch).IsEqualTo(0);
        await Assert.That(LinkShows(host)).IsTrue();
        await Assert.That(host.Focused?.Name).IsNotEqualTo("Doc");

        host.Click("Top", Role.Button);
        host.Settle();
        await Assert.That(LinkShows(host)).IsFalse();

        host.Click("Last", Role.Button);
        host.Settle();
        await Assert.That(LinkShows(host)).IsTrue();
    }
}
