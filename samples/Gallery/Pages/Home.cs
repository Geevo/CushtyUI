// Home: the first thing seen. A hero in the accent with live controls on glass, the app's own numbers as it runs,
// and what gpu-cs is good at, each a way into its page.

using GpuCs;
using GpuCs.Imaging;
using GpuCs.UI;

public sealed partial class GalleryApp
{
    private readonly SliderState _heroLevel = new(0, 100, 68, step: 1);
    private bool _heroOn = true;

    private readonly record struct Feature(string Title, string Text, VectorPath Icon, Page Page);

    private static readonly Feature[] Features =
    [
        new(
            "Springs everywhere",
            "Every change moves on a spring, on the render thread, so motion stays smooth while your code works.",
            Look.Wave,
            Page.Motion),
        new(
            "Glass and liquid",
            "Glass bends and blurs what is behind it. Shapes run together like drops of liquid.",
            Look.Drop,
            Page.Glass),
        new(
            "100,000 rows",
            "Virtual lists and tables scroll on the GPU, and a scrolling frame allocates nothing.",
            Look.List,
            Page.Inbox),
        new(
            "Rich text",
            "Paragraphs and spans, links, a rich editor with HTML in and out, and spelling.",
            Look.Pen,
            Page.Rich),
        new(
            "Made for everyone",
            "Every control has a role and a name for screen readers, and works from the keyboard.",
            Look.Eye,
            Page.Buttons),
        new(
            "Small and native",
            "Compiled ahead of time to native code. There is no runtime to install.",
            Look.Bolt,
            Page.Drawing),
    ];

    private void HomePage(Ui<Command> ui)
    {
        Hero(ui);
        Numbers(ui);
        using (ui.Column().Key(4).Gap(16).Begin())
        {
            using (ui.Row().Key(1).AlignItems(Align.End).Begin())
            {
                using (ui.Column().Key(1).Grow().Gap(4).Begin())
                {
                    ui.Text("What it does well").Key(1).FontSize(Look.Heading + 4).Bold();
                    ui.Text("Each card opens a page that shows it working.").Key(2)
                        .FontSize(Look.Body).TextColor(ui.Theme.MutedText);
                }
            }
            using (ui.Grid().Key(2).Columns(3).Gap(16).Begin())
            {
                for (int i = 0; i < Features.Length; i++)
                    FeatureCard(ui, i, Features[i]);
            }
        }
    }

    private void Hero(Ui<Command> ui)
    {
        Theme theme = ui.Theme;
        ColorF white = new(1, 1, 1);
        Axis direction = ui.ByWidth(Wide, Axis.Column, Axis.Row);
        Align align = ui.ByWidth(Wide, Align.Start, Align.Center);
        ColorF from = theme.Accent.ReadableOn(white, 7f);
        ColorF to = Look.Partner(_accent).ReadableOn(white, 7f);
        ColorF shadow = theme.Accent.WithAlpha(theme.IsDark ? 0.30f : 0.28f);
        using (ui.Box().Key(2)
            .Direction(direction).Gap(40).AlignItems(align).Padding(new Edges(52, 52, 40, 52))
            .Radius(28).Clip().LinearGradient(from, to, 125).Shadow(0, 24, 60, shadow)
            .Begin())
        {
            // Light in the gradient, for the glass to bend: a bright pool, a dark one, and two rings.
            ColorF dusk = new(0.05f, 0.02f, 0.2f, 0.35f);
            ui.Box().Key(1).Role(Role.Decoration)
                .Absolute(560, -140).Size(420, 420)
                .Radius(210).RadialGradient(white.WithAlpha(0.45f), white.WithAlpha(0), toEdges: true);
            ui.Box().Key(2).Role(Role.Decoration)
                .Absolute(820, 170).Size(260, 260)
                .Radius(130).RadialGradient(dusk, dusk.WithAlpha(0), toEdges: true);
            ui.Box().Key(3).Role(Role.Decoration)
                .Absolute(640, 40).Size(320, 320)
                .Radius(160).Border(1.5f, white.WithAlpha(0.28f));
            ui.Box().Key(4).Role(Role.Decoration)
                .Absolute(700, 100).Size(200, 200)
                .Radius(100).Border(1.5f, white.WithAlpha(0.18f));

            using (ui.Column().Key(10).Grow().Gap(20).Begin())
            {
                using (ui.Row().Key(1)
                    .Gap(6).AlignItems(Align.Center).Padding(10, 5).AlignSelf(Align.Start)
                    .Radius(99).Fill(white.WithAlpha(0.18f)).Border(1, white.WithAlpha(0.25f))
                    .Begin())
                {
                    ui.Icon(Look.Sparkle).Key(1).Role(Role.Decoration).Size(13, 13).TextColor(white);
                    ui.Text("The gpu-cs gallery").Key(2).FontSize(Look.Caption).Bold().TextColor(white);
                }
                ui.Text("Every pixel,\non the GPU.").Key(2)
                    .FontSize(Look.Display).Bold().LineHeight(1.04f).TextColor(white);
                ui.Text("A C# UI toolkit with springs on the render thread, glass that bends what is behind it, " +
                        "and lists that scroll 100,000 rows without allocating a byte.").Key(3)
                    .Wrap().MaxWidth(500)
                    .FontSize(Look.Lead + 1).LineHeight(1.5f).TextColor(white.WithAlpha(0.88f));
                using (ui.Row().Key(4).Gap(12).Padding(new Edges(0, 8, 0, 0)).Begin())
                {
                    ColorF darkAccent = theme.Accent.Mix(new ColorF(0, 0, 0), 0.15f);
                    PillButton(
                        ui, 1, "Explore components", Look.Arrow, new Msg(Act.Go, (int)Page.Text), white, darkAccent);
                    PillButton(
                        ui,
                        2,
                        "Showcase apps",
                        null,
                        new Msg(Act.Go, (int)Page.Board),
                        white.WithAlpha(0.16f),
                        white,
                        white.WithAlpha(0.35f));
                }
            }

            // Real controls on glass: they work, and the glass bends the light behind them.
            GlassStyle heroGlass = theme.Glass with
            {
                Tint = new ColorF(1, 1, 1, 0.14f),
                Rim = new ColorF(1, 1, 1, 0.6f),
                Shadow = new BoxShadow(0, 18, 40, new ColorF(0.05f, 0.02f, 0.15f, 0.30f)),
            };
            using (ui.Column().Key(11).Width(300).Gap(18).Padding(22).Radius(24).Glass(heroGlass).Begin())
            {
                using (ui.Row().Key(1).AlignItems(Align.Center).Gap(12).Begin())
                {
                    using (ui.Box().Key(1).Role(Role.Decoration)
                        .Size(40, 40).Center()
                        .Radius(12).Fill(white.WithAlpha(0.22f))
                        .Begin())
                        ui.Icon(Look.Bolt).Key(1).Size(20, 20).TextColor(white);
                    using (ui.Column().Key(2).Grow().Gap(2).Begin())
                    {
                        ui.Text("Boost").Key(1).Bold().TextColor(white);
                        string state = _heroOn ? "On, at full speed" : "Off";
                        ui.Text(state).Key(2).FontSize(Look.Caption).TextColor(white.WithAlpha(0.9f));
                    }
                    ui.Switch(_heroOn, new Msg(Act.HeroSwitch)).Key(3).Label("Boost");
                }
                using (ui.Column().Key(2).Gap(10).Begin())
                {
                    using (ui.Row().Key(1).Begin())
                    {
                        ui.Text("Level").Key(1).Grow().FontSize(Look.Small).TextColor(white.WithAlpha(0.92f));
                        ui.Text($"{_heroLevel.Value:0}%").Key(2).FontSize(Look.Small).Bold().TextColor(white);
                    }
                    ui.Slider(_heroLevel, new Msg(Act.HeroSlider)).Key(2).FillWidth().Label("Level");
                }
                ui.Progress((float)(_heroLevel.Value / 100)).Key(3).FillWidth().Label("Level shown as progress");
            }
        }
    }

    private static void PillButton(
        Ui<Command> ui,
        int key,
        string label,
        VectorPath? icon,
        Msg click,
        ColorF fill,
        ColorF text,
        ColorF border = default)
    {
        float borderWidth = border.A > 0 ? 1 : 0;
        using (ui.Row().Key(key).Role(Role.Button).Label(label)
            .Gap(8).Padding(20, 11).AlignItems(Align.Center)
            .Radius(99).Fill(fill).HoverFill(fill.Mix(text, 0.08f)).PressedFill(fill.Mix(text, 0.16f))
            .Border(borderWidth, border)
            .OnClick(click)
            .Begin())
        {
            ui.Text(label).Key(1).Role(Role.Decoration).Bold().TextColor(text);
            if (icon != null)
                ui.Icon(icon).Key(2).Role(Role.Decoration).Size(16, 16).TextColor(text);
        }
    }

    // The app's own numbers, read from its stats as it runs: nothing here is made up.
    private void Numbers(Ui<Command> ui)
    {
        using (ui.Grid().Key(3).Columns(ui.ByWidth(Wide, 2, 4)).Gap(16).Begin())
        {
            Number(ui, 1, Pages.Length - 1, "pages to explore", Look.Layout);
            NumberRenders(ui);
            NumberLastRender(ui);
            NumberBytes(ui);
        }
    }

    private static ChildScope<Command> Tile(Ui<Command> ui, int key, VectorPath icon)
    {
        Theme theme = ui.Theme;
        ChildScope<Command> tile = ui.Column().Key(key)
            .Gap(6).Padding(20)
            .Radius(Look.CardRadius).Fill(theme.Surface).Border(1, theme.Border)
            .Begin();
        ColorF iconFill = theme.Accent.WithAlpha(theme.IsDark ? 0.18f : 0.10f);
        using (ui.Box().Key(100).Role(Role.Decoration).Size(32, 32).Center().Radius(9).Fill(iconFill).Begin())
            ui.Icon(icon).Key(1).Size(17, 17).TextColor(theme.AccentText);
        return tile;
    }

    private static void Number(Ui<Command> ui, int key, int value, string caption, VectorPath icon)
    {
        using (Tile(ui, key, icon))
        {
            ui.Text($"{value}").Key(1).FontSize(28).Bold().Padding(new Edges(0, 8, 0, 0));
            ui.Text(caption).Key(2).FontSize(Look.Small).TextColor(ui.Theme.MutedText);
        }
    }

    private void NumberRenders(Ui<Command> ui)
    {
        using (Tile(ui, 2, Look.Wave))
        {
            ui.Text($"{RenderStats.RenderCount + 1}").Key(1).FontSize(28).Bold().Padding(new Edges(0, 8, 0, 0));
            ui.Text("renders so far, this one too").Key(2).FontSize(Look.Small).Wrap().TextColor(ui.Theme.MutedText);
        }
    }

    private void NumberLastRender(Ui<Command> ui)
    {
        using (Tile(ui, 3, Look.Bolt))
        {
            ui.Text($"{RenderStats.LastUpdateMs:0.00} ms").Key(1).FontSize(28).Bold().Padding(new Edges(0, 8, 0, 0));
            ui.Text("to build and lay out the last one").Key(2)
                .Wrap()
                .FontSize(Look.Small).TextColor(ui.Theme.MutedText);
        }
    }

    private void NumberBytes(Ui<Command> ui)
    {
        using (Tile(ui, 4, Look.Chip))
        {
            ui.Text($"{RenderStats.LastUpdateAllocatedBytes:N0} B").Key(1)
                .Padding(new Edges(0, 8, 0, 0))
                .FontSize(28).Bold();
            ui.Text("allocated by the last one").Key(2).FontSize(Look.Small).Wrap().TextColor(ui.Theme.MutedText);
        }
    }

    private void FeatureCard(Ui<Command> ui, int card, in Feature feature)
    {
        Theme theme = ui.Theme;
        ColorF hoverFill = theme.IsDark ? theme.RaisedSurface : theme.Surface.Mix(theme.Accent, 0.03f);
        using (ui.Column().Key(card + 1).Role(Role.Link).Label(feature.Title)
            .Gap(10).Padding(22)
            .Radius(Look.CardRadius).Fill(theme.Surface).Border(1, theme.Border)
            .HoverFill(hoverFill).PressedFill(theme.RaisedSurface)
            .OnClick(new Msg(Act.Go, (int)feature.Page))
            .Begin())
        {
            using (ui.Row().Key(1).AlignItems(Align.Center).Begin())
            {
                using (ui.Box().Key(1).Role(Role.Decoration)
                    .Size(40, 40).Center()
                    .Radius(12).LinearGradient(theme.Accent, Look.Partner(_accent), 135)
                    .Begin())
                    ui.Icon(feature.Icon).Key(1).Size(20, 20).TextColor(theme.OnAccent);
                ui.Spacer().Key(2);
                ui.Icon(Look.Arrow).Key(3).Role(Role.Decoration).Size(16, 16).TextColor(theme.MutedText);
            }
            ui.Text(feature.Title).Key(2).Padding(new Edges(0, 6, 0, 0)).FontSize(Look.Lead).Bold();
            ui.Text(feature.Text).Key(3).Wrap().FontSize(Look.Small).TextColor(theme.MutedText).LineHeight(1.45f);
        }
    }

    private void UpdateHome(Msg msg)
    {
        switch (msg.Action)
        {
            case Act.HeroSwitch:
                _heroOn = !_heroOn;
                break;
        }
    }
}
