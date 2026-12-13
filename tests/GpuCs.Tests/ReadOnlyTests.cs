using GpuCs.Desktop;
using GpuCs.Diagnostics;
using GpuCs.Text;
using GpuCs.UI;

namespace GpuCs.Tests;

public class ReadOnlyTests
{
    // A Markdown task ticked in a document was a disabled checkbox, dimmed to the theme's disabled opacity and read as
    // unavailable. ReadOnly() takes no input as Disabled() does but keeps the checkbox's colours, and a screen reader
    // hears it read-only.
    [Test]
    public async Task AReadOnlyCheckboxTakesNoClickAndIsNotDimmed()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        int clicked = 0;
        var app = new SceneApp(
            ui =>
            {
                ui.Root.Pad(16).Gap(8);
                ui.Checkbox("Shipped", true, Msg.Toggle).Id(1);
                ui.Checkbox("Reviewed", true, Msg.Toggle).Id(2).ReadOnly();
                ui.Checkbox("Archived", true, Msg.Toggle).Id(3).Disabled();
            },
            message => clicked++);
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 300, Height = 200, Fonts = fonts });
        host.Settle();

        SemanticNode readOnly = host.Find("Reviewed", Role.Checkbox);
        await Assert.That(readOnly.Is(SemanticState.ReadOnly)).IsTrue();
        await Assert.That(readOnly.Is(SemanticState.Disabled)).IsFalse();
        await Assert.That(readOnly.Is(SemanticState.Checked)).IsTrue();
        await Assert.That(host.Find("Archived", Role.Checkbox).Is(SemanticState.Disabled)).IsTrue();

        host.Click(readOnly.Bounds.Center.X, readOnly.Bounds.Center.Y);
        host.Settle();
        await Assert.That(clicked).IsEqualTo(0);
        RectF live = host.Find("Shipped", Role.Checkbox).Bounds;
        host.Click(live.Center.X, live.Center.Y);
        await Assert.That(clicked).IsEqualTo(1);

        // The ticked box's fill: the same in the read-only checkbox as in the live one, fainter in the disabled one.
        RgbaImage shot = host.Capture();
        string Tick(string name)
        {
            RectF box = host.Find(name, Role.Checkbox).Bounds;
            return Convert.ToHexString(shot.Pixel((int)box.X + 6, (int)box.Center.Y));
        }

        await Assert.That(Tick("Reviewed")).IsEqualTo(Tick("Shipped"));
        await Assert.That(Tick("Archived")).IsNotEqualTo(Tick("Shipped"));
        await Assert.That(host.Check()).IsEmpty();
    }
}
