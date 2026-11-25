using GpuCs.Desktop;
using GpuCs.Diagnostics;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>Every built-in control in one window, drawn in each theme.</summary>
internal static class ControlSampler
{
    public const int Width = 520, Height = 490;

    public static void Render(Ui<Msg> ui, ControlSamplerState state)
    {
        ui.Root.Padding(16).Gap(10).Fill(ui.Theme.Background);
        using (ui.Row().Gap(16).Begin())
        {
            using (ui.Column().Gap(8).Begin())
            {
                ui.Checkbox(true, Msg.Toggle, "Checked").Key(1);
                ui.Checkbox(false, Msg.Toggle, "Unchecked").Key(2);
                ui.Checkbox(true, Msg.Toggle, "Disabled").Key(3).Disabled();
                ui.Switch(true, Msg.Toggle, "On").Key(4);
                ui.Switch(false, Msg.Toggle, "Off").Key(5);
            }

            using (ui.Column()
                .Gap(8).Padding(10)
                .Fill(ui.Theme.Surface).Radius(ui.Theme.Radius).Border(1, ui.Theme.Border)
                .Key(6).Begin())
            {
                ui.Text("Surface").Key(7);
                ui.Text("Muted secondary text").TextColor(ui.Theme.MutedText).FontSize(12).Key(8);
                ui.Text("Error text").TextColor(ui.Theme.Error).FontSize(12).Key(9);
            }
        }

        ui.Slider(state.Volume, Msg.Inner).Key(20).Width(240);
        ui.TextField(state.Field).Key(21).Width(240);
        ui.TextField(state.Empty, "Placeholder").Key(22).Width(240);
        using (ui.Row().Gap(24).Key(30).Begin())
        {
            using (ui.RadioGroup().Key(1).Label("Size").Begin())
            {
                ui.Radio(false, Msg.Toggle, "Small").Key(1);
                ui.Radio(true, Msg.Toggle, "Medium").Key(2);
                ui.Radio(false, Msg.Toggle, "Large").Key(3).Disabled();
            }

            using (ui.Column().Gap(10).Key(2).Begin())
            {
                ui.Select(state.Country, Countries, Msg.Inner).Key(1).Width(180).Label("Country");
                ui.Progress(0.6f).Key(2).Width(180).Label("Upload");
                if (state.Loops)
                {
                    ui.Progress().Key(3).Width(180).Label("Working");
                    ui.Spinner().Key(4).Label("Loading");
                }
            }
        }

        using (ui.Tabs().Key(31).Width(360).Label("Folders").Begin())
        {
            ui.Tab(true, Msg.Toggle, "Inbox").Key(1);
            ui.Tab(false, Msg.Toggle, "Sent").Key(2);
            ui.Tab(false, Msg.Toggle, "Spam").Key(3).Disabled();
            ui.Tab(false, Msg.Toggle, "Archive").Key(4);
        }

        using (ui.TabPanel().Key(32).Label("Inbox").Begin())
        {
            ui.Text("Inbox panel").Key(1);
        }
    }

    private static readonly SelectOption[] Countries = ["Austria", "Brazil", "Canada"];
}

internal sealed class ControlSamplerState
{
    public readonly SliderState Volume = new(0, 100, 35);
    public readonly TextEditor Field = new("Selected text");
    public readonly TextEditor Empty = new();
    public readonly SelectState Country = new(1);
    // the spinner and the indeterminate bar; off where frame counts or two windows' timing matter
    public bool Loops = true;
}

public class ThemeTests
{
    private static (HeadlessHost Host, SceneApp App) Open(Theme theme, float scale, FontLibrary fonts,
        SystemTheme system = SystemTheme.Unknown, bool loops = true)
    {
        var state = new ControlSamplerState { Loops = loops };
        var app = new SceneApp(ui => ControlSampler.Render(ui, state)) { Theme = theme };
        var host = new HeadlessHost(app, new HeadlessOptions
        {
            Width = ControlSampler.Width,
            Height = ControlSampler.Height,
            Scale = scale,
            Fonts = fonts,
            SystemTheme = system,
        });
        // Focus the text field (Tab past the boxes, switches and slider) and select a word: the focus ring and
        // selection colours are the theme's too.
        for (int i = 0; i < 6; i++)
        {
            host.Key(Keys.Tab);
        }

        host.Key(Keys.Home);
        for (int i = 0; i < 8; i++)
        {
            host.Key(Keys.Right, KeyModifiers.Shift);
        }

        host.Settle();
        return (host, app);
    }

    private static string Name(Theme theme, float scale) => $"gallery-{(theme.IsDark ? "dark" : "light")}@{scale:0}x";

    [Test]
    [Arguments(false, 1f)]
    [Arguments(true, 1f)]
    [Arguments(false, 2f)]
    [Arguments(true, 2f)]
    public async Task EachThemeMatchesItsGolden(bool dark, float scale)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        Theme theme = dark ? Theme.Dark : Theme.Light;
        (HeadlessHost host, _) = Open(theme, scale, fonts);
        using (host)
        {
            ImageDiff diff = Headless.CheckGolden(host, Name(theme, scale));
            await Assert.That(diff.ToString()).IsEqualTo(diff.Within ? diff.ToString() : "match");
        }
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task SwitchingRendersTheSameAsStartingInTheTheme(bool toDark)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        Theme from = toDark ? Theme.Light : Theme.Dark, to = toDark ? Theme.Dark : Theme.Light;
        (HeadlessHost started, _) = Open(to, 1, fonts, loops: false);
        (HeadlessHost switched, SceneApp app) = Open(from, 1, fonts, loops: false);
        using (started)
        using (switched)
        {
            int frames = switched.FramesRendered;
            app.Theme = to;
            switched.Settle(); // the colours fade, then rest exactly on the new theme's
            await Assert.That(switched.FramesRendered - frames).IsGreaterThan(1);
            await Assert.That(switched.Compositor.IsAnimating).IsFalse();
            Align(started, switched);
            var diff = ImageDiff.Compare(started.Capture(), switched.Capture(), tolerance: 0);
            if (!diff.Within)
            {
                Headless.SaveFailure("theme-switch", started.Capture(), switched.Capture());
            }

            await Assert.That(diff.ToString()).IsEqualTo(diff.Within ? diff.ToString() : "match");
        }
    }

    // A fade takes time, and the caret blinks on the clock: bring the reference to the same moment.
    private static void Align(HeadlessHost reference, HeadlessHost moved)
    {
        if (moved.Now > reference.Now)
        {
            reference.Advance(moved.Now - reference.Now);
        }
    }

    [Test]
    public async Task SystemThemeFollowsTheOs()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        (HeadlessHost light, _) = Open(Theme.Light, 1, fonts, loops: false);
        (HeadlessHost dark, _) = Open(Theme.Dark, 1, fonts, loops: false);
        (HeadlessHost follows, SceneApp app) = Open(Theme.System, 1, fonts, SystemTheme.Light, loops: false);
        using (light)
        using (dark)
        using (follows)
        {
            await Assert.That(ImageDiff.Compare(light.Capture(), follows.Capture(), 0).Within).IsTrue();
            follows.SetSystemTheme(SystemTheme.Dark);
            follows.Settle();
            Align(dark, follows);
            await Assert.That(ImageDiff.Compare(dark.Capture(), follows.Capture(), 0).Within).IsTrue();
            follows.SetSystemTheme(SystemTheme.Light);
            follows.Settle();
            Align(light, follows);
            await Assert.That(ImageDiff.Compare(light.Capture(), follows.Capture(), 0).Within).IsTrue();

            // A fixed theme ignores the OS.
            app.Theme = Theme.Dark;
            follows.Settle();
            int frames = follows.FramesRendered;
            follows.SetSystemTheme(SystemTheme.Light);
            follows.Settle();
            await Assert.That(follows.FramesRendered).IsEqualTo(frames);
        }
    }

    // WithAccent copied each property by hand and missed FontSize, so a theme with bigger text lost it.
    [Test]
    public async Task WithAccentKeepsEverythingElse()
    {
        var accent = new ColorF(0.9f, 0.3f, 0.5f);
        Theme theme = Theme.Light.WithAccent(accent);
        await Assert.That(theme.Accent).IsEqualTo(accent);
        await Assert.That(theme.FocusRing).IsEqualTo(accent);
        await Assert.That(theme.Selection.A).IsEqualTo(Theme.Light.Selection.A);
        await Assert.That(theme.Background).IsEqualTo(Theme.Light.Background);
        await Assert.That(theme.KnobShadow).IsEqualTo(Theme.Light.KnobShadow);
        await Assert.That(theme.IsDark).IsFalse();

        Theme big = Theme.Dark with { FontSize = 16, Radius = 10 };
        Theme bigAccented = big.WithAccent(accent);
        await Assert.That(bigAccented.FontSize).IsEqualTo(16f);
        await Assert.That(bigAccented.Radius).IsEqualTo(10f);
        await Assert.That(bigAccented.FollowsSystem).IsFalse();
    }

    [Test]
    public async Task AnAppsOwnPairOfThemesFollowsTheOs()
    {
        Theme light = Theme.Light with { Background = new ColorF(1f, 0.9f, 0.8f), FontSize = 15 };
        Theme dark = Theme.Dark with { Background = new ColorF(0.1f, 0f, 0.2f), FontSize = 15 };
        Theme follows = Theme.Follow(light, dark);
        await Assert.That(follows.FollowsSystem).IsTrue();
        await Assert.That(follows.Resolve(SystemTheme.Light)).IsEqualTo(light);
        await Assert.That(follows.Resolve(SystemTheme.Dark)).IsEqualTo(dark);
        await Assert.That(follows.Resolve(SystemTheme.Unknown)).IsEqualTo(dark);

        // A new accent keeps it following, on both sides.
        var accent = new ColorF(0.2f, 0.8f, 0.6f);
        Theme accented = follows.WithAccent(accent);
        await Assert.That(accented.FollowsSystem).IsTrue();
        await Assert.That(accented.Resolve(SystemTheme.Light).Accent).IsEqualTo(accent);
        await Assert.That(accented.Resolve(SystemTheme.Light).Background).IsEqualTo(light.Background);
        await Assert.That(accented.Resolve(SystemTheme.Dark).Accent).IsEqualTo(accent);
        await Assert.That(accented.Resolve(SystemTheme.Dark).FontSize).IsEqualTo(15f);

        // In a window: the OS's setting picks the app's own theme, and changing it switches.
        using FontLibrary fonts = Headless.BundledFonts();
        Theme drawn = Theme.Dark;
        var app = new SceneApp(ui =>
        {
            drawn = ui.Theme;
            ui.Root.Fill(ui.Theme.Background);
        })
        { Theme = follows };
        using var host = new HeadlessHost(app,
            new HeadlessOptions { Width = 40, Height = 40, Fonts = fonts, SystemTheme = SystemTheme.Light });
        host.Settle();
        await Assert.That(drawn).IsEqualTo(light);
        host.SetSystemTheme(SystemTheme.Dark);
        host.Settle();
        await Assert.That(drawn).IsEqualTo(dark);
    }

    /// <summary>Under NativeAOT: switching theme back and forth allocates nothing once warm.</summary>
    [Test]
    [NotInParallel] // allocation counters
    public async Task SwitchingThemeAllocatesNothing()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        (HeadlessHost host, SceneApp app) = Open(Theme.Light, 1, fonts, loops: false);
        using (host)
        {
            void Round()
            {
                app.Theme = Theme.Dark;
                host.Settle();
                app.Theme = Theme.System;
                host.SetSystemTheme(SystemTheme.Light);
                host.Settle();
                host.SetSystemTheme(SystemTheme.Dark);
                host.Settle();
                app.Theme = Theme.Light;
                host.Settle();
            }

            for (int i = 0; i < 5; i++)
            {
                Round();
            }

            int frames = host.FramesRendered;
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 20; i++)
            {
                Round();
            }

            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            await Assert.That(host.FramesRendered - frames).IsGreaterThan(80); // each change fades over a few frames
            await Allocations.AssertNone(bytes);
        }
    }

    [Test]
    public async Task TheThemesAccentTextAndDestructiveFillRead()
    {
        foreach (Theme theme in new[] { Theme.Dark, Theme.Light })
        {
            await Assert.That(theme.AccentText.Contrast(theme.Background)).IsGreaterThanOrEqualTo(4.5f);
            await Assert.That(theme.AccentText.Contrast(theme.Surface)).IsGreaterThanOrEqualTo(4.5f);
            await Assert.That(theme.AccentText.Contrast(theme.RaisedSurface)).IsGreaterThanOrEqualTo(4.5f);
            await Assert.That(theme.OnAccent.Contrast(theme.ErrorFill)).IsGreaterThanOrEqualTo(4.5f);
            // A tag: accent text on a faint accent tint, over the page or a card.
            ColorF tint = theme.Accent.WithAlpha(0.14f);
            ColorF tag = theme.Readable(theme.Accent, tint);
            await Assert.That(tag.Contrast(ColorF.Over(theme.Background, tint))).IsGreaterThanOrEqualTo(4.5f);
            await Assert.That(tag.Contrast(ColorF.Over(theme.Surface, tint))).IsGreaterThanOrEqualTo(4.5f);
        }
    }
}
