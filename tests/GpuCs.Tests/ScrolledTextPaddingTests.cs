using GpuCs.Desktop;
using GpuCs.Diagnostics;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>
/// A code view scrolling sideways, an editor ported: a line longer than the view runs past its right edge
/// as it should, and check called the view a card with no padding, the line's end 0 px from its edge (less than 0).
/// </summary>
public class ScrolledTextPaddingTests
{
    internal sealed class CodeApp : UiApp<int>
    {
        private const string LongLine = "string names = string.Join(\", \", projects.Select(project => project.Name));";

        protected override void Render(Ui<int> ui)
        {
            using (ui.Column(
                key: 1,
                role: Role.ScrollView,
                label: "Program.cs",
                width: 240,
                height: 120,
                padding: (0, 6),
                fill: ui.Theme.Surface,
                border: (1, ui.Theme.Border),
                scroll: ScrollMode.Both))
            {
                for (int line = 0; line < 2; line++)
                {
                    using (ui.Row(key: line, fillWidth: true, height: 20, alignItems: Align.Center))
                    {
                        ui.Text(ui.Format($"{line + 1}"), role: Role.Decoration, width: 32, textAlign: TextAlign.End);
                        using (ui.Paragraph(key: "text", grow: true, wrap: false))
                        {
                            ui.Span(line == 0 ? "short line" : LongLine, key: 0);
                        }
                    }
                }
            }
        }

        protected override void Update(UiContext ui, int message)
        {
        }
    }

    [Test]
    public async Task ALineScrolledPastTheViewsEdgeIsntTextAtItsEdge()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(
            new CodeApp { Theme = Theme.Light },
            new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts, Render = false });
        host.Settle();
        string[] found = [.. host.Check().Select(problem => problem.Code)];
        await Assert.That(found).DoesNotContain("no-padding");
    }
}
