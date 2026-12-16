using GpuCs.Hosting;
using GpuCs.Text;
using GpuCs.UI;

namespace GpuCs.Tests;

public class ScriptSpanTests
{
    // A footnote's number was set as smaller text on the line's baseline, where a browser lifts sup and lowers sub.
    // Superscript() and Subscript() set a span three quarters of its size, a third of it up or a fifth down, and the
    // line makes room.
    [Test]
    public async Task ASuperscriptIsLiftedAndASubscriptLowered()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SceneApp(ui =>
        {
            ui.Root.Pad(16).Gap(8);
            using (ui.Paragraph(id: "plain").FontSize(20))
            {
                ui.Span("x");
                ui.Span("2");
                ui.Span("y");
            }

            using (ui.Paragraph(id: "scripts").FontSize(20))
            {
                ui.Span("x");
                ui.Span("2").Superscript();
                ui.Span("y");
                ui.Span("2").Subscript();
            }
        });
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 300, Height = 200, Fonts = fonts });
        host.Settle();
        TextLayout plain = app.Tree.GetTextLayout(host.Find("x2y", Role.Text).VisualId)!;
        TextLayout scripts = app.Tree.GetTextLayout(host.Find("x2y2", Role.Text).VisualId)!;

        // On the baseline, x sits at its line's baseline; the superscript a third of 20 px above it, the subscript a
        // fifth below.
        float baseline = scripts.Glyphs[0].Y;
        await Assert.That(scripts.Glyphs[1].Y).IsEqualTo(baseline - (20 / 3f)).Within(0.01f);
        await Assert.That(scripts.Glyphs[2].Y).IsEqualTo(baseline).Within(0.01f);
        await Assert.That(scripts.Glyphs[3].Y).IsEqualTo(baseline + 4).Within(0.01f);

        // Smaller: the scripted 2 is narrower than the plain one.
        await Assert.That(scripts.Glyphs[1].Advance).IsEqualTo(plain.Glyphs[1].Advance * 0.75f).Within(0.5f);

        // The line is no shorter, and the text one line still.
        await Assert.That(scripts.LineCount).IsEqualTo(1);
        await Assert.That(scripts.Height).IsGreaterThanOrEqualTo(plain.Height);
        await Assert.That(host.Check()).IsEmpty();
    }
}
