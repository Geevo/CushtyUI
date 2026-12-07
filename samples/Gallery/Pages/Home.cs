// Home: the first thing seen. A hero in the accent with live controls on glass, the app's own numbers as it runs,
// and what gpu-cs is good at, each a way into its page.

using GpuCs;
using GpuCs.Desktop;
using GpuCs.Imaging;
using GpuCs.UI;

public sealed partial class HomePage(GalleryApp app) : GalleryView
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

    protected override void Render()
    {
        Hero();
        Numbers();
        using (Column().Gap(16))
        {
            using (Row().ItemsEnd())
            {
                using (Column().Grow().Gap(4))
                {
                    Text("What it does well").FontSize(Look.Heading + 4).Bold();
                    Text("Each card opens a page that shows it working.")
                        .FontSize(Look.Body).TextColor(Colors.MutedText);
                }
            }

            using (Grid().Gap(16).Columns(3))
            {
                for (int i = 0; i < Features.Length; i++)
                {
                    FeatureCard(i, Features[i]);
                }
            }
        }
    }

    private void Hero()
    {
        ColorF white = new(1, 1, 1);
        Axis direction = ByWidth(GalleryApp.Wide, Axis.Column, Axis.Row);
        Align align = ByWidth(GalleryApp.Wide, Align.Start, Align.Center);
        ColorF from = Colors.Accent.ReadableOn(white, 7f);
        ColorF to = Look.Partner(_app.Accent).ReadableOn(white, 7f);
        ColorF shadow = Colors.Accent.WithAlpha(Colors.IsDark ? 0.30f : 0.28f);
        using (Column()
            .Pad(52, 52, 40, 52).Gap(40).AlignItems(align)
            .Radius(28).Clip().Direction(direction).LinearGradient(from, to, 125).Shadow(0, 24, 60, shadow))
        {
            // Light in the gradient, for the glass to bend: a bright pool, a dark one, and two rings.
            ColorF dusk = new(0.05f, 0.02f, 0.2f, 0.35f);
            Box(role: Role.Decoration)
                .Size(420).Absolute(560, -140)
                .Radius(210).RadialGradient(white.WithAlpha(0.45f), white.WithAlpha(0), toEdges: true);
            Box(role: Role.Decoration)
                .Size(260).Absolute(820, 170)
                .Radius(130).RadialGradient(dusk, dusk.WithAlpha(0), toEdges: true);
            Box(role: Role.Decoration)
                .Size(320).Absolute(640, 40)
                .Radius(160).Border(1.5f, white.WithAlpha(0.28f));
            Box(role: Role.Decoration)
                .Size(200).Absolute(700, 100)
                .Radius(100).Border(1.5f, white.WithAlpha(0.18f));

            using (Column().Grow().Gap(20))
            {
                using (Row()
                    .Pad(10, 5).Gap(6).ItemsCenter().SelfStart()
                    .Fill(white.WithAlpha(0.18f)).Radius(99).Border(1, white.WithAlpha(0.25f)))
                {
                    Icon(Look.Sparkle, role: Role.Decoration).Size(13).TextColor(white);
                    Text("The gpu-cs gallery").FontSize(Look.Caption).Bold().TextColor(white);
                }

                Text("Every pixel,\non the GPU.")
                    .FontSize(Look.Display).Bold().TextColor(white).LineHeight(1.04f);
                Text(
                    "A C# UI toolkit with springs on the render thread, glass that bends what is behind it, "
                        + "and lists that scroll 100,000 rows without allocating a byte.")
                    .MaxWidth(500)
                    .FontSize(Look.Lead + 1).TextColor(white.WithAlpha(0.88f)).Wrap().LineHeight(1.5f);
                using (Row().Pad(0, 8, 0, 0).Gap(12))
                {
                    ColorF darkAccent = Colors.Accent.Mix(new ColorF(0, 0, 0), 0.15f);
                    PillButton(1, "Explore components", Look.Arrow, GoCommand(Page.Text), white, darkAccent);
                    PillButton(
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
            GlassStyle heroGlass = Colors.Glass with
            {
                Tint = new ColorF(1, 1, 1, 0.14f),
                Rim = new ColorF(1, 1, 1, 0.6f),
                Shadow = new BoxShadow(0, 18, 40, new ColorF(0.05f, 0.02f, 0.15f, 0.30f)),
            };
            using (Column().Width(300).Pad(22).Gap(18).Radius(24).Glass(heroGlass))
            {
                using (Row().Gap(12).ItemsCenter())
                {
                    using (Column(role: Role.Decoration)
                        .Size(40).Center()
                        .Fill(white.WithAlpha(0.22f)).Radius(12))
                    {
                        Icon(Look.Bolt).Size(20).TextColor(white);
                    }

                    using (Column().Grow().Gap(2))
                    {
                        Text("Boost").Bold().TextColor(white);
                        string state = _heroOn ? "On, at full speed" : "Off";
                        Text(state).FontSize(Look.Caption).TextColor(white.WithAlpha(0.9f));
                    }

                    Switch(_heroOn, BoostCommand, label: "Boost");
                }

                using (Column().Gap(10))
                {
                    using (Row())
                    {
                        Text("Level").Grow().FontSize(Look.Small).TextColor(white.WithAlpha(0.92f));
                        Text($"{_heroLevel.Value:0}%").FontSize(Look.Small).Bold().TextColor(white);
                    }

                    Slider(_heroLevel, label: "Level").FillWidth();
                }

                Progress((float)(_heroLevel.Value / 100), label: "Level shown as progress").FillWidth();
            }
        }
    }

    private void PillButton(
        int key,
        string label,
        VectorPath? icon,
        Command click,
        ColorF fill,
        ColorF text,
        ColorF border = default)
    {
        float borderWidth = border.A > 0 ? 1 : 0;
        using (Row(id: key, role: Role.Button, label: label)
            .Pad(20, 11).Gap(8).ItemsCenter()
            .Fill(fill).HoverFill(fill.Mix(text, 0.08f)).PressedFill(fill.Mix(text, 0.16f)).Radius(99)
            .Border(borderWidth, border)
            .OnClick(click))
        {
            Text(label, role: Role.Decoration).Bold().TextColor(text);
            if (icon != null)
            {
                Icon(icon, role: Role.Decoration).Size(16).TextColor(text);
            }
        }
    }

    // The app's own numbers, read from its stats as it runs: nothing here is made up.
    private void Numbers()
    {
        using (Grid().Gap(16).Columns(ByWidth(GalleryApp.Wide, 2, 4)))
        {
            Number(1, GalleryApp.Pages.Length - 1, "pages to explore", Look.Layout);
            NumberRenders();
            NumberLastRender();
            NumberBytes();
        }
    }

    private Element<Command> Tile(int key, VectorPath icon)
    {
        Element<Command> tile = Column(id: key)
            .Pad(20).Gap(6)
            .Fill(Colors.Surface).Radius(Look.CardRadius).Border(1, Colors.Border);
        ColorF iconFill = Colors.Accent.WithAlpha(Colors.IsDark ? 0.18f : 0.10f);
        using (Column(role: Role.Decoration).Size(32).Center().Fill(iconFill).Radius(9))
        {
            Icon(icon).Size(17).TextColor(Colors.AccentText);
        }

        return tile;
    }

    private void Number(int key, int value, string caption, VectorPath icon)
    {
        using (Tile(key, icon))
        {
            Text($"{value}").Pad(0, 8, 0, 0).FontSize(28).Bold();
            Text(caption).FontSize(Look.Small).TextColor(Colors.MutedText);
        }
    }

    private void NumberRenders()
    {
        using (Tile(2, Look.Wave))
        {
            Text($"{_app.RenderStats.RenderCount + 1}").Pad(0, 8, 0, 0).FontSize(28).Bold();
            Text("renders so far, this one too").FontSize(Look.Small).TextColor(Colors.MutedText).Wrap();
        }
    }

    private void NumberLastRender()
    {
        using (Tile(3, Look.Bolt))
        {
            Text($"{_app.RenderStats.LastUpdateMs:0.00} ms")
                .Pad(0, 8, 0, 0)
                .FontSize(28).Bold();
            Text("to build and lay out the last one")
                .FontSize(Look.Small).TextColor(Colors.MutedText).Wrap();
        }
    }

    private void NumberBytes()
    {
        using (Tile(4, Look.Chip))
        {
            Text($"{_app.RenderStats.LastUpdateAllocatedBytes:N0} B")
                .Pad(0, 8, 0, 0)
                .FontSize(28).Bold();
            Text("allocated by the last one").FontSize(Look.Small).TextColor(Colors.MutedText).Wrap();
        }
    }

    private void FeatureCard(int card, in Feature feature)
    {
        ColorF hoverFill = Colors.IsDark ? Colors.RaisedSurface : Colors.Surface.Mix(Colors.Accent, 0.03f);
        using (Column(id: card + 1, role: Role.Link, label: feature.Title)
            .Pad(22).Gap(10)
            .Fill(Colors.Surface).HoverFill(hoverFill).PressedFill(Colors.RaisedSurface).Radius(Look.CardRadius)
            .Border(1, Colors.Border)
            .OnClick(GoCommand(feature.Page)))
        {
            using (Row().ItemsCenter())
            {
                using (Column(role: Role.Decoration)
                    .Size(40).Center()
                    .Radius(12).LinearGradient(Colors.Accent, Look.Partner(_app.Accent), 135))
                {
                    Icon(feature.Icon).Size(20).TextColor(Colors.OnAccent);
                }

                Spacer();
                Icon(Look.Arrow, role: Role.Decoration).Size(16).TextColor(Colors.MutedText);
            }

            Text(feature.Title).Pad(0, 6, 0, 0).FontSize(Look.Lead).Bold();
            Text(feature.Text).FontSize(Look.Small).TextColor(Colors.MutedText).Wrap().LineHeight(1.45f);
        }
    }

    [Command]
    private void Go(Page page) => _app.Go(page);

    [Command]
    private void Boost() => _heroOn = !_heroOn;
}
