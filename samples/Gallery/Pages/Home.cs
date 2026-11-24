// Home: the first thing seen. A hero in the accent with live controls on glass, the app's own numbers as it runs,
// and what gpu-cs is good at, each a way into its page.

using GpuCs;
using GpuCs.Imaging;
using GpuCs.UI;
using static Parts;

public sealed partial class HomePage(GalleryApp app)
{
    private readonly GalleryApp _app = app;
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

    public void Render(Ui<Command> ui)
    {
        Hero(ui);
        Numbers(ui);
        using (ui.Column(key: 4, gap: 16))
        {
            using (ui.Row(key: 1, alignItems: Align.End))
            {
                using (ui.Column(key: 1, grow: true, gap: 4))
                {
                    ui.Text("What it does well", key: 1, fontSize: Look.Heading + 4, bold: true);
                    ui.Text(
                        "Each card opens a page that shows it working.",
                        key: 2,
                        fontSize: Look.Body,
                        textColor: ui.Theme.MutedText);
                }
            }
            using (ui.Grid(key: 2, gap: 16, columns: 3))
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
        Axis direction = ui.ByWidth(GalleryApp.Wide, Axis.Column, Axis.Row);
        Align align = ui.ByWidth(GalleryApp.Wide, Align.Start, Align.Center);
        ColorF from = theme.Accent.ReadableOn(white, 7f);
        ColorF to = Look.Partner(_app.Accent).ReadableOn(white, 7f);
        ColorF shadow = theme.Accent.WithAlpha(theme.IsDark ? 0.30f : 0.28f);
        using (ui.Column(
            key: 2,
            padding: new Edges(52, 52, 40, 52),
            gap: 40,
            alignItems: align,
            radius: 28,
            clip: true).Direction(direction).LinearGradient(from, to, 125).Shadow(0, 24, 60, shadow))
        {
            // Light in the gradient, for the glass to bend: a bright pool, a dark one, and two rings.
            ColorF dusk = new(0.05f, 0.02f, 0.2f, 0.35f);
            ui.Box(
                key: 1,
                role: Role.Decoration,
                size: 420,
                radius: 210,
                absolute: (560, -140)).RadialGradient(white.WithAlpha(0.45f), white.WithAlpha(0), toEdges: true);
            ui.Box(
                key: 2,
                role: Role.Decoration,
                size: 260,
                radius: 130,
                absolute: (820, 170)).RadialGradient(dusk, dusk.WithAlpha(0), toEdges: true);
            ui.Box(
                key: 3,
                role: Role.Decoration,
                size: 320,
                radius: 160,
                border: (1.5f, white.WithAlpha(0.28f)),
                absolute: (640, 40));
            ui.Box(
                key: 4,
                role: Role.Decoration,
                size: 200,
                radius: 100,
                border: (1.5f, white.WithAlpha(0.18f)),
                absolute: (700, 100));

            using (ui.Column(key: 10, grow: true, gap: 20))
            {
                using (ui.Row(
                    key: 1,
                    gap: 6,
                    alignItems: Align.Center,
                    padding: (10, 5),
                    alignSelf: Align.Start,
                    radius: 99,
                    fill: white.WithAlpha(0.18f),
                    border: (1, white.WithAlpha(0.25f))))
                {
                    ui.Icon(Look.Sparkle, key: 1, role: Role.Decoration, size: 13, textColor: white);
                    ui.Text("The gpu-cs gallery", key: 2, fontSize: Look.Caption, bold: true, textColor: white);
                }
                ui.Text(
                    "Every pixel,\non the GPU.",
                    key: 2,
                    fontSize: Look.Display,
                    bold: true,
                    lineHeight: 1.04f,
                    textColor: white);
                ui.Text(
                    "A C# UI toolkit with springs on the render thread, glass that bends what is behind it, " +
                    "and lists that scroll 100,000 rows without allocating a byte.",
                    key: 3,
                    maxWidth: 500,
                    fontSize: Look.Lead + 1,
                    textColor: white.WithAlpha(0.88f),
                    wrap: true,
                    lineHeight: 1.5f);
                using (ui.Row(key: 4, gap: 12, padding: new Edges(0, 8, 0, 0)))
                {
                    ColorF darkAccent = theme.Accent.Mix(new ColorF(0, 0, 0), 0.15f);
                    PillButton(ui, 1, "Explore components", Look.Arrow, GoCommand(Page.Text), white, darkAccent);
                    PillButton(
                        ui,
                        2,
                        "Showcase apps",
                        null,
                        GoCommand(Page.Board),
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
            using (ui.Column(key: 11, width: 300, gap: 18, padding: 22, radius: 24).Glass(heroGlass))
            {
                using (ui.Row(key: 1, alignItems: Align.Center, gap: 12))
                {
                    using (ui.Column(
                        key: 1,
                        role: Role.Decoration,
                        size: 40,
                        center: true,
                        radius: 12,
                        fill: white.WithAlpha(0.22f)))
                        ui.Icon(Look.Bolt, key: 1, size: 20, textColor: white);
                    using (ui.Column(key: 2, grow: true, gap: 2))
                    {
                        ui.Text("Boost", key: 1, bold: true, textColor: white);
                        string state = _heroOn ? "On, at full speed" : "Off";
                        ui.Text(state, key: 2, fontSize: Look.Caption, textColor: white.WithAlpha(0.9f));
                    }
                    ui.Switch(_heroOn, BoostCommand, key: 3, label: "Boost");
                }
                using (ui.Column(key: 2, gap: 10))
                {
                    using (ui.Row(key: 1))
                    {
                        ui.Text("Level", key: 1, grow: true, fontSize: Look.Small, textColor: white.WithAlpha(0.92f));
                        ui.Text($"{_heroLevel.Value:0}%", key: 2, fontSize: Look.Small, bold: true, textColor: white);
                    }
                    ui.Slider(_heroLevel, key: 2, fillWidth: true, label: "Level");
                }
                ui.Progress((float)(_heroLevel.Value / 100), key: 3, fillWidth: true, label: "Level shown as progress");
            }
        }
    }

    private static void PillButton(
        Ui<Command> ui,
        int key,
        string label,
        VectorPath? icon,
        Command click,
        ColorF fill,
        ColorF text,
        ColorF border = default)
    {
        float borderWidth = border.A > 0 ? 1 : 0;
        using (ui.Row(
            key: key,
            role: Role.Button,
            label: label,
            gap: 8,
            padding: (20, 11),
            alignItems: Align.Center,
            radius: 99,
            fill: fill,
            hoverFill: fill.Mix(text, 0.08f),
            pressedFill: fill.Mix(text, 0.16f),
            border: (borderWidth, border),
            onClick: click))
        {
            ui.Text(label, key: 1, role: Role.Decoration, bold: true, textColor: text);
            if (icon != null)
                ui.Icon(icon, key: 2, role: Role.Decoration, size: 16, textColor: text);
        }
    }

    // The app's own numbers, read from its stats as it runs: nothing here is made up.
    private void Numbers(Ui<Command> ui)
    {
        using (ui.Grid(key: 3, gap: 16, columns: ui.ByWidth(GalleryApp.Wide, 2, 4)))
        {
            Number(ui, 1, GalleryApp.Pages.Length - 1, "pages to explore", Look.Layout);
            NumberRenders(ui);
            NumberLastRender(ui);
            NumberBytes(ui);
        }
    }

    private static Element<Command> Tile(Ui<Command> ui, int key, VectorPath icon)
    {
        Theme theme = ui.Theme;
        Element<Command> tile = ui.Column(
            key: key,
            gap: 6,
            padding: 20,
            radius: Look.CardRadius,
            fill: theme.Surface,
            border: (1, theme.Border));
        ColorF iconFill = theme.Accent.WithAlpha(theme.IsDark ? 0.18f : 0.10f);
        using (ui.Column(key: 100, role: Role.Decoration, size: 32, center: true, radius: 9, fill: iconFill))
            ui.Icon(icon, key: 1, size: 17, textColor: theme.AccentText);
        return tile;
    }

    private static void Number(Ui<Command> ui, int key, int value, string caption, VectorPath icon)
    {
        using (Tile(ui, key, icon))
        {
            ui.Text($"{value}", key: 1, fontSize: 28, bold: true, padding: new Edges(0, 8, 0, 0));
            ui.Text(caption, key: 2, fontSize: Look.Small, textColor: ui.Theme.MutedText);
        }
    }

    private void NumberRenders(Ui<Command> ui)
    {
        using (Tile(ui, 2, Look.Wave))
        {
            ui.Text(
                $"{_app.RenderStats.RenderCount + 1}",
                key: 1,
                fontSize: 28,
                bold: true,
                padding: new Edges(0, 8, 0, 0));
            ui.Text(
                "renders so far, this one too",
                key: 2,
                fontSize: Look.Small,
                wrap: true,
                textColor: ui.Theme.MutedText);
        }
    }

    private void NumberLastRender(Ui<Command> ui)
    {
        using (Tile(ui, 3, Look.Bolt))
        {
            ui.Text(
                $"{_app.RenderStats.LastUpdateMs:0.00} ms",
                key: 1,
                fontSize: 28,
                bold: true,
                padding: new Edges(0, 8, 0, 0));
            ui.Text(
                "to build and lay out the last one",
                key: 2,
                wrap: true,
                fontSize: Look.Small,
                textColor: ui.Theme.MutedText);
        }
    }

    private void NumberBytes(Ui<Command> ui)
    {
        using (Tile(ui, 4, Look.Chip))
        {
            ui.Text(
                $"{_app.RenderStats.LastUpdateAllocatedBytes:N0} B",
                key: 1,
                padding: new Edges(0, 8, 0, 0),
                fontSize: 28,
                bold: true);
            ui.Text(
                "allocated by the last one",
                key: 2,
                fontSize: Look.Small,
                wrap: true,
                textColor: ui.Theme.MutedText);
        }
    }

    private void FeatureCard(Ui<Command> ui, int card, in Feature feature)
    {
        Theme theme = ui.Theme;
        ColorF hoverFill = theme.IsDark ? theme.RaisedSurface : theme.Surface.Mix(theme.Accent, 0.03f);
        using (ui.Column(
            key: card + 1,
            role: Role.Link,
            label: feature.Title,
            gap: 10,
            padding: 22,
            radius: Look.CardRadius,
            fill: theme.Surface,
            border: (1, theme.Border),
            hoverFill: hoverFill,
            pressedFill: theme.RaisedSurface,
            onClick: GoCommand(feature.Page)))
        {
            using (ui.Row(key: 1, alignItems: Align.Center))
            {
                using (ui.Column(
                    key: 1,
                    role: Role.Decoration,
                    size: 40,
                    center: true,
                    radius: 12).LinearGradient(theme.Accent, Look.Partner(_app.Accent), 135))
                    ui.Icon(feature.Icon, key: 1, size: 20, textColor: theme.OnAccent);
                ui.Spacer(key: 2);
                ui.Icon(Look.Arrow, key: 3, role: Role.Decoration, size: 16, textColor: theme.MutedText);
            }
            ui.Text(feature.Title, key: 2, padding: new Edges(0, 6, 0, 0), fontSize: Look.Lead, bold: true);
            ui.Text(
                feature.Text,
                key: 3,
                wrap: true,
                fontSize: Look.Small,
                textColor: theme.MutedText,
                lineHeight: 1.45f);
        }
    }

    [Command]
    private void Go(Page page) => _app.Go(page);

    [Command]
    private void Boost() => _heroOn = !_heroOn;
}

// Until every page is a class of its own, the shell reaches this one through these.
public sealed partial class GalleryApp
{
    private HomePage? _homePage;

    private void ShowHome(Ui<Command> ui) => (_homePage ??= new(this)).Render(ui);

    private static void UpdateHome(Msg msg)
    {
    }
}
