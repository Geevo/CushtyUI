using GpuCs.Desktop;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>A form whose "Save" button and options group can be turned off.</summary>
internal sealed class DisabledApp : UiApp<SMsg>
{
    public bool SaveOff, GroupOff;
    public int Saves, Cancels, Toggles, Slides;
    public bool Wifi;
    public readonly SliderState Volume = new(0, 10, 5, step: 1);
    public readonly TextEditor Name = new("Ada");


    public void Set(bool saveOff, bool groupOff)
    {
        (SaveOff, GroupOff) = (saveOff, groupOff);
        Invalidate();
    }

    protected override void Render(Ui<SMsg> ui)
    {
        ui.Root.Padding(8).Gap(6).AlignItems(Align.Start);
        using (ui.Row().Gap(8).Begin())
        {
            ui.Text("Save")
                .Key(1)
                .Padding(8, 4)
                .Fill(Scenes.Accent)
                .OnClick(new SMsg(Act.Save))
                .Disabled(SaveOff)
                .Tooltip("Writes to disk");
            ui.Text("Cancel").Key(2).Padding(8, 4).Fill(Scenes.Panel).OnClick(new SMsg(Act.Dark));
        }

        using (ui.Column().Key(3).Gap(6).Disabled(GroupOff).Begin())
        {
            ui.Checkbox(Wifi, new SMsg(Act.Wifi), "Wi-Fi").Key(4);
            ui.Slider(Volume, new SMsg(Act.Volume)).Key(5).Width(160).Label("Volume");
            ui.TextField(Name).Key(6).Width(160).Label("Name");
        }

        ui.Image(TestImages.Badge).Key(7).Size(24, 24).Label("Logo");
    }

    protected override void Update(UiContext ui, SMsg message)
    {
        switch (message.Act)
        {
            case Act.Save:
                Saves++;
                break;
            case Act.Dark:
                Cancels++;
                break;
            case Act.Wifi:
                Wifi = !Wifi;
                Toggles++;
                break;
            case Act.Volume:
                Slides++;
                break;
        }
    }
}

public class DisabledTests
{
    /// <summary>
    /// Over AT-SPI, from another process: no enabled or sensitive state, actions refused, and the image role.
    /// </summary>
    [Test, NotInParallel("atspi")]
    public async Task AScreenReaderSeesDisabledControlsAndCantUseThem()
    {
        if (!OperatingSystem.IsLinux())
        {
            Skip.Test("AT-SPI is Linux only");
        }

        using FontLibrary fonts = Headless.BundledFonts();
        var app = new DisabledApp { SaveOff = true, GroupOff = true };
        using var host = new HeadlessHost(app, new HeadlessOptions
        {
            Width = 320,
            Height = 240,
            Fonts = fonts,
            Render = false,
            Accessibility = true,
        });
        var (code, log) = AccessibilityTests.RunAtSpi(host, "disabled");
        await Assert.That(code).IsEqualTo(0).Because(log);
        await Assert.That(log).Contains("OK");
        await Assert.That(app.Saves).IsEqualTo(0);
        await Assert.That(app.Volume.Value).IsEqualTo(5f);
    }

    private static (HeadlessHost Host, DisabledApp App) Make(
        FontLibrary fonts,
        bool saveOff = true,
        bool groupOff = true)
    {
        var app = new DisabledApp { SaveOff = saveOff, GroupOff = groupOff };
        var host = new HeadlessHost(
            app,
            new HeadlessOptions { Width = 320, Height = 240, Fonts = fonts, Render = false });
        host.Settle();
        return (host, app);
    }

    [Test]
    public async Task PointerKeyboardAndAssistiveInputAreIgnored()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var (host, app) = Make(fonts);
        using (host)
        {
            host.Click("Save");
            host.Click("Wi-Fi");
            SemanticNode slider = host.Find("Volume", Role.Slider);
            host.Click(slider.Bounds.X + slider.Bounds.Width - 2, slider.Bounds.Y + slider.Bounds.Height / 2);
            host.Click("Name", Role.TextField);
            host.Type("x");
            host.Settle();
            await Assert.That(app.Saves).IsEqualTo(0);
            await Assert.That(app.Toggles).IsEqualTo(0);
            await Assert.That(app.Slides).IsEqualTo(0);
            await Assert.That(app.Volume.Value).IsEqualTo(5f);
            await Assert.That(app.Name.Text.ToString()).IsEqualTo("Ada");

            // Tab only ever reaches Cancel.
            for (int i = 0; i < 6; i++)
            {
                host.Key(Keys.Tab);
                await Assert.That(host.Focused?.Name).IsEqualTo("Cancel");
            }

            // What a screen reader would do is refused too.
            ISemanticActions actions = app.SemanticActions!;
            await Assert.That(actions.Activate(host.Find("Save").VisualId)).IsFalse();
            await Assert.That(actions.Focus(host.Find("Save").VisualId)).IsFalse();
            await Assert.That(actions.SetValue(slider.VisualId, 9)).IsFalse();
            await Assert.That(actions.SetText(host.Find("Name", Role.TextField).VisualId, "Bob")).IsFalse();
            await Assert.That(app.Saves).IsEqualTo(0);
            await Assert.That(app.Volume.Value).IsEqualTo(5f);
            await Assert.That(app.Name.Text.ToString()).IsEqualTo("Ada");

            // Turned back on, the same input works.
            app.Set(false, false);
            host.Settle();
            host.Click("Save");
            host.Click("Wi-Fi");
            host.Click(slider.Bounds.X + slider.Bounds.Width - 2, slider.Bounds.Y + slider.Bounds.Height / 2);
            await Assert.That(app.Saves).IsEqualTo(1);
            await Assert.That(app.Toggles).IsEqualTo(1);
            await Assert.That(app.Volume.Value).IsEqualTo(10f);
        }
    }

    [Test]
    public async Task DisablingTheFocusedControlDropsFocusAndDims()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var (host, app) = Make(fonts, saveOff: false, groupOff: false);
        using (host)
        {
            host.Focus("Save");
            host.PointerMove(30, 14);
            await Assert.That(host.Find("Save").Opacity).IsEqualTo(1f);

            app.Set(true, true);
            host.Settle();
            await Assert.That(host.Focused).IsNull();
            SemanticNode save = host.Find("Save");
            await Assert.That(save.Is(SemanticState.Disabled)).IsTrue();
            await Assert.That(save.Is(SemanticState.Focusable)).IsFalse();
            await Assert.That(save.Is(SemanticState.Hovered)).IsFalse();
            await Assert.That(save.Opacity).IsEqualTo(Theme.Dark.DisabledOpacity).Within(0.001f);
            // The group is dimmed once, not once per level: the checkbox inside inherits the group's opacity.
            await Assert.That(host.Find("Wi-Fi").Opacity).IsEqualTo(Theme.Dark.DisabledOpacity).Within(0.001f);
            await Assert.That(host.Find("Cancel").Opacity).IsEqualTo(1f);

            string dump = host.Dump();
            await Assert.That(dump)
                .Contains("button \"Save\" description=\"Writes to disk\" disabled opacity=0.4 key=1");
            await Assert.That(dump).Contains("checkbox \"Wi-Fi\" unchecked disabled opacity=0.4 key=4");
            await Assert.That(dump).Contains("slider \"Volume\" value=5 range=0..10 disabled opacity=0.4 key=5");
            await Assert.That(dump).Contains("button \"Cancel\" focusable key=2");

            // Tooltips still explain a disabled control.
            host.PointerMove(30, 14);
            host.Advance(1.5);
            await Assert.That(host.Find("Writes to disk", Role.Tooltip)).IsNotNull();
        }
    }

    // A page that scrolls holding a pane that scrolls, which can be disabled.
    private sealed class DisabledPaneApp : UiApp<int>
    {
        public bool PaneOff = true;
        public bool AskOpen;

        protected override void Render(Ui<int> ui)
        {
            ui.Root.Fill(ui.Theme.Background);
            using (ui.Column(key: 1, label: "Page").Width(400).Height(400).Scroll(ScrollMode.Vertical))
            {
                using (ui.Column(key: 1, label: "Pane")
                    .Width(200).Height(300).Shrink(false)
                    .Scroll(ScrollMode.Vertical)
                    .Scrollbars()
                    .Disabled(PaneOff))
                {
                    for (int row = 0; row < 100; row++)
                    {
                        ui.Text("Row").Key(row).Height(30);
                    }
                }

                ui.Box(key: 2).Height(1000).Shrink(false);
            }

            if (AskOpen)
            {
                using (ui.Dialog(key: 2, label: "Discard changes?").OnDismiss(0))
                {
                    ui.Text("Your edits will be lost.").Key(1);
                }
            }
        }

        protected override void Update(UiContext ui, int message)
        {
        }
    }

    private static float ScrolledY(HeadlessHost host, string name)
    {
        host.Snapshot.TryGetScrollOffset(host.Find(name).VisualId, out System.Numerics.Vector2 offset);
        return offset.Y;
    }

    // A disabled pane took the wheel and its thumb as an enabled one does: it scrolls no more than it can be typed
    // in, and the wheel over it goes on to the page around it.
    [Test]
    public async Task ADisabledPaneTakesNeitherTheWheelNorItsThumb()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new DisabledPaneApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 400, Fonts = fonts });
        host.Settle();
        host.Wheel(100, 100, 0, 200);
        host.Settle();
        await Assert.That(ScrolledY(host, "Pane")).IsEqualTo(0f);
        await Assert.That(ScrolledY(host, "Page")).IsGreaterThan(0f);

        host.Wheel(100, 100, 0, -10_000);
        host.Settle();
        host.PointerMove(196, 10);
        host.PointerDown(196, 10);
        host.PointerMove(196, 100);
        host.PointerUp(196, 100);
        host.Settle();
        await Assert.That(ScrolledY(host, "Pane")).IsEqualTo(0f);

        // Enabled, the same wheel moves the pane.
        app.PaneOff = false;
        app.Invalidate();
        host.Settle();
        host.Wheel(100, 100, 0, 200);
        host.Settle();
        await Assert.That(ScrolledY(host, "Pane")).IsGreaterThan(0f);
    }

    // The drag went on checking only that its pane was still there: a pane turned off with its thumb held scrolled on.
    [Test]
    public async Task APaneDisabledWhileItsThumbIsHeldScrollsNoFurther()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new DisabledPaneApp { PaneOff = false };
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 400, Fonts = fonts });
        host.Settle();
        host.PointerMove(196, 10);
        host.PointerDown(196, 10);
        host.PointerMove(196, 40);
        host.Settle();
        float held = ScrolledY(host, "Pane");
        await Assert.That(held).IsGreaterThan(0f);

        app.PaneOff = true;
        app.Invalidate();
        host.Settle();
        host.PointerMove(196, 200);
        host.PointerUp(196, 200);
        host.Settle();
        await Assert.That(ScrolledY(host, "Pane")).IsEqualTo(held);
    }

    // The drag checked the pane was there and on, not whether a modal had opened over it: a dialog opened with the
    // thumb held left the pane under it scrolling with the pointer.
    [Test]
    public async Task APaneUnderAModalOpenedWhileItsThumbIsHeldScrollsNoFurther()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new DisabledPaneApp { PaneOff = false };
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 400, Fonts = fonts });
        host.Settle();
        host.PointerMove(196, 10);
        host.PointerDown(196, 10);
        host.PointerMove(196, 40);
        host.Settle();
        float held = ScrolledY(host, "Pane");
        await Assert.That(held).IsGreaterThan(0f);

        app.AskOpen = true;
        app.Invalidate();
        host.Settle();
        await Assert.That(host.Find("Discard changes?", Role.Dialog)).IsNotNull();
        host.PointerMove(196, 200);
        host.PointerUp(196, 200);
        host.Settle();
        await Assert.That(ScrolledY(host, "Pane")).IsEqualTo(held);
    }
}
