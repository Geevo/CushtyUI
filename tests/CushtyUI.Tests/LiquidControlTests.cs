using CushtyUI.Hosting;
using CushtyUI.Platform;
using CushtyUI.Text.FreeType;

namespace CushtyUI.Tests;

/// <summary>Controls that go liquid: a slider's knob on glass turns into a glass droplet while it is held.</summary>
public class LiquidControlTests
{
    private static HeadlessHost Open(SliderState volume, FontLibrary fonts, out SceneApp app, bool onGlass = true)
    {
        app = new SceneApp(ui =>
        {
            Element<Msg> panel = ui.Column().Id(1).Pad(40);
            if (onGlass)
            {
                panel.Glass();
            }

            using (ui.Open(panel))
            {
                ui.Slider(volume, Msg.None).Id(1).Width(216).Label("Volume");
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
        SkipUndrawn.RequireDrawing();
        using FontLibrary fonts = Headless.BundledFonts();
        var volume = new SliderState(0, 100, 50);
        using HeadlessHost host = Open(volume, fonts, out _);
        int knob = KnobVisual(host);
        host.Capture();
        int panel = host.LastBackdropSegments; // the glass the slider is on
        await Assert.That(panel).IsEqualTo(1);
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
        await Assert.That(host.LastBackdropSegments).IsEqualTo(panel + 1); // clear: the track shows through it
        host.Compositor.TryGetOnScreen(knob, host.Now, out RectF held, out _);
        await Assert.That(held.Width).IsEqualTo(rest.Width * Ui<Msg>.DropletSwell.X).Within(0.5f);
        await Assert.That(held.Height).IsEqualTo(rest.Height * Ui<Msg>.DropletSwell.Y).Within(0.5f);

        host.PointerUp(x, y);
        host.Settle();
        host.Capture();
        await Assert.That(volume.Held).IsFalse();
        await Assert.That(host.LastBackdropSegments).IsEqualTo(panel); // solid again: none of its own
        host.Compositor.TryGetOnScreen(knob, host.Now, out RectF after, out _);
        await Assert.That(after.Width).IsEqualTo(rest.Width).Within(0.01f);
    }

    [Test]
    public async Task AHeldKnobOffGlassStaysSolid()
    {
        SkipUndrawn.RequireDrawing();
        // A slider on a plain page: a clear droplet there shows only the page behind, a dark hole in a dark theme.
        using FontLibrary fonts = Headless.BundledFonts();
        var volume = new SliderState(0, 100, 50);
        using HeadlessHost host = Open(volume, fonts, out _, onGlass: false);
        int knob = KnobVisual(host);
        host.Compositor.TryGetOnScreen(knob, host.Now, out RectF rest, out _);
        host.PointerDown(rest.X + rest.Width / 2, rest.Y + rest.Height / 2);
        host.Advance(1);
        var shot = host.Capture();
        await Assert.That(volume.Held).IsTrue();
        await Assert.That(host.LastBackdropSegments).IsEqualTo(0);
        host.Compositor.TryGetOnScreen(knob, host.Now, out RectF held, out _);
        await Assert.That(held.Width).IsEqualTo(rest.Width).Within(0.01f);
        float scale = host.Compositor.Scale;
        int middleX = (int)((held.X + held.Width / 2) * scale);
        int middleY = (int)((held.Y + held.Height / 2) * scale);
        Span<byte> middle = shot.Pixel(middleX, middleY);
        await Assert.That(middle[0]).IsGreaterThan((byte)200); // the knob's own light fill
    }

    [Test]
    public async Task WithReducedTransparencyAHeldKnobStaysSolid()
    {
        SkipUndrawn.RequireDrawing();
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

    private sealed class TabsState
    {
        public int Selected;
        public TabLook Look = TabLook.Droplet;
        public bool ShowIcon;
        public bool LeadingDecoration;
    }

    private static HeadlessHost OpenTabs(TabsState state, FontLibrary fonts, out SceneApp app)
    {
        app = new SceneApp(ui =>
        {
            using (ui.Row().Id(1).Absolute(20, 20).Pad(8).Radius(24).Glass())
            using (ui.Tabs(state.Look).Id(1).Width(400).Label("Sections"))
            {
                if (state.LeadingDecoration)
                {
                    ui.Box(id: "leading", role: Role.Decoration).Size(12, 12);
                }

                for (int i = 0; i < 4; i++)
                {
                    string name = i switch
                    {
                        0 => "One",
                        1 => "Two",
                        2 => "Three",
                        _ => "Four",
                    };
                    var icon = state.ShowIcon && i == 0 ? CushtyUI.Icons.Search : null;
                    ui.Tab(name, i == state.Selected, Msg.None, icon).Id(i + 1);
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

    // What marks the choice goes with the control, whether that jumps or springs, and slides only to a new choice.
    [Test]
    [Arguments(false, false)]
    [Arguments(false, true)]
    [Arguments(true, false)]
    [Arguments(true, true)]
    public async Task TheMarkOfTheChoiceMovesWithItsControl(bool springs, bool tabs)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        float before = 0;
        int selected = 0;
        var app = new SceneApp(ui =>
        {
            Element<Msg> row = ui.Row(id: 1).Absolute(20, 20);
            using (ui.Open(springs ? row.Animate(Theme.Dark.Spring) : row.Snap()))
            {
                ui.Box(id: 1).Size(before, 10);
                using (tabs ? ui.Tabs(TabLook.Underline, id: 2, label: "View") : ui.Segmented(id: 2, label: "View"))
                {
                    for (int choice = 0; choice < 2; choice++)
                    {
                        string name = choice == 0 ? "All" : "Loaded";
                        if (tabs)
                        {
                            ui.Tab(name, choice == selected, Msg.None, id: choice + 1);
                        }
                        else
                        {
                            ui.Segment(name, choice == selected, Msg.None).Id(choice + 1);
                        }
                    }
                }
            }
        });
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 600, Height = 80, Fonts = fonts });
        host.Settle();
        Role role = tabs ? Role.Tab : Role.RadioButton;
        int first = host.Find("All", role).VisualId;
        int second = host.Find("Loaded", role).VisualId;
        int control = host.Elements.ElementOfVisual(host.Find("View", tabs ? Role.TabList : Role.RadioGroup).VisualId);
        int mark = host.Elements.InspectFirstChild(control) + 1;

        before = 200;
        app.Rerender();
        for (int frame = 0; frame < 12; frame++)
        {
            host.Advance(1 / 60f);
            await Assert.That(OnScreen(host, mark).X).IsEqualTo(OnScreen(host, first).X).Within(0.6f);
            await Assert.That(OnScreen(host, mark).Width).IsEqualTo(OnScreen(host, first).Width).Within(0.6f);
        }

        host.Settle();
        // Moved and chosen again in one render: from under the old choice where that is now, not from where it was.
        before = 0;
        selected = 1;
        app.Rerender();
        host.Advance(1 / 60f);
        await Assert.That(OnScreen(host, mark).Right).IsLessThan(OnScreen(host, second).Right - 2);
        if (!springs)
        {
            await Assert.That(OnScreen(host, mark).X).IsEqualTo(OnScreen(host, first).X).Within(8f);
        }

        host.Settle();
        await Assert.That(OnScreen(host, mark).X).IsEqualTo(OnScreen(host, second).X).Within(0.6f);
    }

    // A count in a label changes how wide its choice is: the mark is as wide at once, and one on its way to a new
    // choice goes on from where it is.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task TheMarkOfTheChoiceIsAsWideAsItAtOnce(bool inWhatSprings)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        string firstName = "All", secondName = "Loaded";
        int selected = 0;
        float before = 0;
        var app = new SceneApp(ui =>
        {
            Element<Msg> row = ui.Row(id: 1).Absolute(20, 20);
            using (ui.Open(inWhatSprings ? row.Animate(Theme.Dark.Spring) : row))
            {
                ui.Box(id: 1).Size(before, 10);
                using (ui.Segmented(id: 2, label: "View").Snap())
                {
                    ui.Segment(firstName, selected == 0, Msg.None).Id(1);
                    ui.Segment(secondName, selected == 1, Msg.None).Id(2);
                }
            }
        });
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 600, Height = 80, Fonts = fonts });
        host.Settle();
        int first = host.Find("All", Role.RadioButton).VisualId;
        int second = host.Find("Loaded", Role.RadioButton).VisualId;
        int control = host.Elements.ElementOfVisual(host.Find("View", Role.RadioGroup).VisualId);
        int mark = host.Elements.InspectFirstChild(control) + 1;

        firstName = "All of them, 1,024";
        before = 100;
        app.Rerender();
        for (int frame = 0; frame < 6; frame++)
        {
            host.Advance(1 / 60f);
            await Assert.That(OnScreen(host, mark).X).IsEqualTo(OnScreen(host, first).X).Within(0.6f);
            await Assert.That(OnScreen(host, mark).Width).IsEqualTo(OnScreen(host, first).Width).Within(0.6f);
        }

        host.Settle();
        selected = 1;
        app.Rerender();
        host.Advance(1 / 60f);
        secondName = "Loaded, 12";
        app.Rerender();
        host.Advance(1 / 60f);
        await Assert.That(OnScreen(host, mark).X).IsLessThan(OnScreen(host, second).X - 2);
        host.Settle();

        // The one before it widens and the control moves, both in one render.
        firstName = "All";
        before = 0;
        app.Rerender();
        for (int frame = 0; frame < 6; frame++)
        {
            host.Advance(1 / 60f);
            await Assert.That(OnScreen(host, mark).X).IsEqualTo(OnScreen(host, second).X).Within(0.6f);
        }

        host.Settle();
        await Assert.That(OnScreen(host, mark).X).IsEqualTo(OnScreen(host, second).X).Within(0.6f);
        await Assert.That(OnScreen(host, mark).Width).IsEqualTo(OnScreen(host, second).Width).Within(0.6f);
    }

    // In what springs the choice widens on its spring, and the mark on it: neither jumps to its new width.
    [Test]
    public async Task TheMarkOfAChoiceThatWidensOnASpringDoesNotJump()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        string firstName = "All";
        float before = 0;
        var app = new SceneApp(ui =>
        {
            using (ui.Row(id: 1).Absolute(20, 20).Animate(Theme.Dark.Spring))
            {
                // The control moves by exactly what it is in, which alone would have the mark ride along.
                ui.Box(id: 1).Size(before, 10);
                using (ui.Segmented(id: 2, label: "View"))
                {
                    ui.Segment(firstName, true, Msg.None).Id(1);
                    ui.Segment("Loaded", false, Msg.None).Id(2);
                }
            }
        });
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 600, Height = 80, Fonts = fonts });
        host.Settle();
        int control = host.Elements.ElementOfVisual(host.Find("View", Role.RadioGroup).VisualId);
        int mark = host.Elements.InspectFirstChild(control) + 1;
        float narrow = OnScreen(host, mark).Width;

        firstName = "All of them, 1,024";
        before = 100;
        app.Rerender();
        host.Advance(1 / 60f);
        float started = OnScreen(host, mark).Width;
        host.Settle();
        float wide = OnScreen(host, mark).Width;
        await Assert.That(started).IsGreaterThan(narrow).And.IsLessThan((narrow + wide) / 2);
    }

    private static RectF OnScreen(HeadlessHost host, int visual)
    {
        host.Compositor.TryGetOnScreen(visual, host.Now, out RectF bounds, out _);
        return bounds;
    }

    [Test]
    [Arguments(TabLook.Underline)]
    [Arguments(TabLook.Droplet)]
    public async Task HorizontalTabsKeepTheirOptionalIcon(TabLook look)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var state = new TabsState { Look = look };
        using HeadlessHost host = OpenTabs(state, fonts, out SceneApp app);
        float plainWidth = host.Find("One", Role.Tab).Bounds.Width;
        float otherWidth = host.Find("Two", Role.Tab).Bounds.Width;

        state.ShowIcon = true;
        app.Rerender();
        host.Settle();

        await Assert.That(host.Find("One", Role.Tab).Bounds.Width - plainWidth).IsGreaterThanOrEqualTo(16f);
        await Assert.That(host.Find("Two", Role.Tab).Bounds.Width).IsEqualTo(otherWidth).Within(0.01f);
    }

    [Test]
    [Arguments(TabLook.Underline)]
    [Arguments(TabLook.Droplet)]
    public async Task HorizontalTabsFitTheirRowAndScrollWhenItNarrows(TabLook look)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        bool allMailSelected = false;
        var app = new SceneApp(ui =>
        {
            ui.Root.Pad(12);
            using (ui.Row(id: 1).FillWidth().Gap(8))
            {
                using (ui.Tabs(look, id: 1, label: "Folders"))
                {
                    ui.Tab("Inbox", !allMailSelected, Msg.None, id: 1);
                    ui.Tab("Drafts", false, Msg.None, id: 2);
                    ui.Tab("Archive", false, Msg.None, id: 3);
                    ui.Tab("All mail", allMailSelected, Msg.Toggle, id: 4);
                }

                ui.Button("Settings", Msg.None, id: 2).Width(88).KeepSize();
            }
        }, message => allMailSelected |= message == Msg.Toggle);
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 480, Height = 120, Fonts = fonts });
        host.Settle();

        SemanticNode list = host.Find("Folders", Role.TabList);
        SemanticNode lastTab = host.Find("All mail", Role.Tab);
        await Assert.That(lastTab.Is(SemanticState.Visible)).IsTrue();
        float edgePadding = look == TabLook.Droplet ? Ui<Msg>.DropletRoom : 0;
        await Assert.That(list.Bounds.Right).IsEqualTo(lastTab.Bounds.Right + edgePadding).Within(1f);
        await Assert.That(host.Find("Settings", Role.Button).Bounds.X).IsEqualTo(list.Bounds.Right + 8).Within(1f);

        const int NarrowWidth = 235;
        host.Resize(NarrowWidth, 120);
        host.Settle();
        SemanticNode narrowList = host.Find("Folders", Role.TabList);
        SemanticNode button = host.Find("Settings", Role.Button);
        await Assert.That(narrowList.Bounds.Width).IsLessThan(list.Bounds.Width);
        await Assert.That(button.Bounds.Width).IsEqualTo(88f).Within(1f);
        await Assert.That(button.Bounds.Right).IsEqualTo(NarrowWidth - 12f).Within(1f);
        await Assert.That(host.Find("All mail", Role.Tab).Is(SemanticState.Visible)).IsFalse();

        host.Focus("Inbox", Role.Tab);
        host.Key(Keys.End);
        host.Settle();
        lastTab = host.Find("All mail", Role.Tab);
        await Assert.That(lastTab.Is(SemanticState.Selected | SemanticState.Visible)).IsTrue();
    }

    [Test]
    [Arguments(TabLook.Underline)]
    [Arguments(TabLook.Droplet)]
    public async Task ALeadingDecorationDoesNotReplaceTheTabIndicator(TabLook look)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var state = new TabsState { Look = look, LeadingDecoration = true };
        using HeadlessHost host = OpenTabs(state, fonts, out SceneApp app);

        state.Selected = 1;
        app.Rerender();
        host.Settle();

        RectF tab = host.Find("Two", Role.Tab).Bounds;
        host.Compositor.TryGetOnScreen(IndicatorVisual(host), host.Now, out RectF indicator, out _);
        await Assert.That(indicator.X).IsEqualTo(tab.X).Within(0.5f);
        await Assert.That(indicator.Width).IsEqualTo(tab.Width).Within(0.5f);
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
