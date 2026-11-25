using GpuCs.Desktop;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>Controls that go liquid: a slider's knob turns into a glass droplet while it is held.</summary>
public class LiquidControlTests
{
    private static HeadlessHost Open(SliderState volume, FontLibrary fonts, out SceneApp app)
    {
        app = new SceneApp(ui =>
        {
            using (ui.Column().Key(1).Padding(40).Begin())
            {
                ui.Slider(volume, Msg.None).Key(1).Width(216).Label("Volume");
            }
        })
        { Theme = Theme.Dark };
        var host = new HeadlessHost(app, new HeadlessOptions { Width = 320, Height = 120, Fonts = fonts });
        host.Settle();
        return host;
    }

    // The slider's knob: the row's second child.
    private static int KnobVisual(HeadlessHost host)
    {
        int slider = host.Elements.ElementOfVisual(host.Find("Volume", Role.Slider).VisualId);
        return host.Elements.InspectNextSibling(host.Elements.InspectFirstChild(slider)) + 1;
    }

    [Test]
    public async Task AHeldKnobSwellsIntoGlassAndSettlesBackSolid()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var volume = new SliderState(0, 100, 50);
        using HeadlessHost host = Open(volume, fonts, out _);
        int knob = KnobVisual(host);
        host.Capture();
        await Assert.That(host.LastBackdropSegments).IsEqualTo(0); // solid at rest: no backdrop
        host.Compositor.TryGetOnScreen(knob, host.Now, out RectF rest, out _);
        await Assert.That(rest.Width).IsEqualTo(Ui<Msg>.SliderKnob).Within(0.01f);

        float x = rest.X + rest.Width / 2, y = rest.Y + rest.Height / 2;
        host.PointerDown(x, y);
        host.Advance(0.05);
        host.Compositor.TryGetOnScreen(knob, host.Now, out RectF growing, out _);
        // On its way, not there at once.
        await Assert.That(growing.Width).IsGreaterThan(rest.Width + 1);
        await Assert.That(growing.Width).IsLessThan(rest.Width * Ui<Msg>.DropletSwell.X - 1);
        host.Advance(1);
        host.Capture();
        await Assert.That(volume.Held).IsTrue();
        await Assert.That(host.LastBackdropSegments).IsEqualTo(1); // clear: the track shows through it
        host.Compositor.TryGetOnScreen(knob, host.Now, out RectF held, out _);
        await Assert.That(held.Width).IsEqualTo(rest.Width * Ui<Msg>.DropletSwell.X).Within(0.5f);
        await Assert.That(held.Height).IsEqualTo(rest.Height * Ui<Msg>.DropletSwell.Y).Within(0.5f);

        host.PointerUp(x, y);
        host.Settle();
        host.Capture();
        await Assert.That(volume.Held).IsFalse();
        await Assert.That(host.LastBackdropSegments).IsEqualTo(0);
        host.Compositor.TryGetOnScreen(knob, host.Now, out RectF after, out _);
        await Assert.That(after.Width).IsEqualTo(rest.Width).Within(0.01f);
    }

    [Test]
    public async Task WithReducedTransparencyAHeldKnobStaysSolid()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var volume = new SliderState(0, 100, 50);
        using HeadlessHost host = Open(volume, fonts, out SceneApp app);
        host.Ui.ReducedTransparency = true;
        app.Rerender();
        host.Settle();
        int knob = KnobVisual(host);
        host.Compositor.TryGetOnScreen(knob, host.Now, out RectF rest, out _);
        host.PointerDown(rest.X + rest.Width / 2, rest.Y + rest.Height / 2);
        host.Advance(1);
        host.Capture();
        await Assert.That(host.LastBackdropSegments).IsEqualTo(0);
        host.Compositor.TryGetOnScreen(knob, host.Now, out RectF held, out _);
        await Assert.That(held.Width).IsEqualTo(rest.Width).Within(0.01f);
    }

    private sealed class TabsState { public int Selected; public TabLook Look = TabLook.Droplet; }

    private static HeadlessHost OpenTabs(TabsState state, FontLibrary fonts, out SceneApp app)
    {
        app = new SceneApp(ui =>
        {
            using (ui.Row().Key(1).Absolute(20, 20).Padding(8).Radius(24).Glass().Begin())
            using (ui.Tabs(state.Look).Key(1).Label("Sections").Begin())
            {
                for (int i = 0; i < 4; i++)
                {
                    string name = i switch
                    {
                        0 => "One",
                        1 => "Two",
                        2 => "Three",
                        _ => "Four",
                    };
                    ui.Tab(i == state.Selected, Msg.None, name).Key(i + 1);
                }
            }
        })
        { Theme = Theme.Dark };
        var host = new HeadlessHost(app, new HeadlessOptions { Width = 480, Height = 120, Fonts = fonts });
        host.Settle();
        return host;
    }

    private static int IndicatorVisual(HeadlessHost host)
    {
        int tabList = host.Elements.ElementOfVisual(host.Find("Sections", Role.TabList).VisualId);
        return host.Elements.InspectFirstChild(tabList) + 1;
    }

    [Test]
    public async Task ADropletCoversTheSelectedTabAndThinsAsItStretchesToTheNext()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var state = new TabsState();
        using HeadlessHost host = OpenTabs(state, fonts, out SceneApp app);
        int drop = IndicatorVisual(host);
        SemanticNode one = host.Find("One", Role.Tab);
        host.Compositor.TryGetOnScreen(drop, host.Now, out RectF rest, out _);
        // Over the whole tab, not a line under it.
        await Assert.That(rest.Height).IsEqualTo(one.Bounds.Height).Within(0.5f);
        await Assert.That(rest.X).IsEqualTo(one.Bounds.X).Within(0.5f);

        state.Selected = 3;
        app.Rerender();
        host.Advance(0.08);
        host.Compositor.TryGetOnScreen(drop, host.Now, out RectF mid, out _);
        await Assert.That(mid.Width).IsGreaterThan(rest.Width * 1.5f);   // stretched between the two
        await Assert.That(mid.Height).IsLessThan(rest.Height - 1);       // and thinner for it
        host.Settle();
        SemanticNode four = host.Find("Four", Role.Tab);
        host.Compositor.TryGetOnScreen(drop, host.Now, out RectF there, out _);
        await Assert.That(there.X).IsEqualTo(four.Bounds.X).Within(0.5f);
        await Assert.That(there.Height).IsEqualTo(rest.Height).Within(0.01f);
    }

    [Test]
    public async Task AnUnderlineStaysALineUnderTheTab()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var state = new TabsState { Look = TabLook.Underline };
        using HeadlessHost host = OpenTabs(state, fonts, out _);
        host.Compositor.TryGetOnScreen(IndicatorVisual(host), host.Now, out RectF line, out _);
        await Assert.That(line.Height).IsEqualTo(2).Within(0.01f);
    }
}
