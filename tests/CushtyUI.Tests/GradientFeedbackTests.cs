using CushtyUI.Hosting;
using CushtyUI.Text.FreeType;

namespace CushtyUI.Tests;

// A button given a gradient keeps its colours under the pointer: the hover and press of a plain button replaced the
// gradient's start, and that end of it went grey.
public class GradientFeedbackTests
{
    private static readonly ColorF From = ColorF.FromRgb(0x1F74E0);
    private static readonly ColorF To = ColorF.FromRgb(0x7A3DF0);
    private static readonly ColorF Given = ColorF.FromRgb(0x20C060);

    [Test]
    [Arguments(ButtonKind.Standard, false)]
    [Arguments(ButtonKind.Primary, false)]
    [Arguments(ButtonKind.Ghost, false)]
    [Arguments(ButtonKind.Standard, true)]
    public async Task AButtonsGradientKeepsItsColourHoveredAndPressed(ButtonKind kind, bool radial)
    {
        PaintStyle paint = PaintOf(ui =>
        {
            Element<Msg> button = ui.Button("Go", Msg.None, kind, id: 1);
            return radial ? button.RadialGradient(From, To) : button.LinearGradient(From, To, 90);
        });
        await Assert.That(paint.HasHoverFill && paint.HasPressedFill).IsTrue();
        await Assert.That(paint.HoverFill).IsEqualTo(ColorF.Over(From, Theme.Dark.Hover));
        await Assert.That(paint.PressedFill).IsEqualTo(ColorF.Over(From, Theme.Dark.Pressed));
    }

    // The app's own hover fill is what it asked for, given before the gradient or after it.
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task AHoverFillTheAppGaveIsLeftAlone(bool before)
    {
        PaintStyle paint = PaintOf(ui =>
        {
            Element<Msg> button = ui.Button("Go", Msg.None, id: 1);
            return before
                ? button.HoverFill(Given).LinearGradient(From, To)
                : button.LinearGradient(From, To).HoverFill(Given);
        });
        await Assert.That(paint.HoverFill).IsEqualTo(Given);
    }

    private static PaintStyle PaintOf(Func<Ui<Msg>, Element<Msg>> button)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SceneApp(Page) { Theme = Theme.Dark };
        using var host = new HeadlessHost(
            app, new HeadlessOptions { Width = 200, Height = 100, Fonts = fonts, Render = false });
        host.Settle();
        int element = host.Elements.ElementOfVisual(host.Find("Go", Role.Button).VisualId);
        return host.Elements.TryInspect(element, out ElementInfo info)
            ? info.Paint
            : throw new InvalidOperationException("no button");

        void Page(Ui<Msg> ui)
        {
            using (ui.Column().Pad(20))
            {
                button(ui);
            }
        }
    }
}
