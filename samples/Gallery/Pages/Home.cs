// Home: the first thing seen. A hero in the accent with live controls on glass, the app's own numbers as it runs,
// and what gpu-cs is good at, each a way into its page.

using GpuCs;
using GpuCs.Imaging;
using GpuCs.UI;

public sealed partial class HomePage(GalleryApp app) : GalleryView
{
    private readonly GalleryApp _app = app;

    private readonly record struct Feature(string Title, string Text, VectorPath Icon, Screen Page);

    private static readonly Feature[] Features =
    [
        new(
            "Springs everywhere",
            "Every change moves on a spring, on the render thread, so motion stays smooth while your code works.",
            Look.Wave,
            Screen.Motion),
        new(
            "Glass and liquid",
            "Glass bends and blurs what is behind it. Shapes run together like drops of liquid.",
            Look.Drop,
            Screen.Glass),
        new(
            "100,000 rows",
            "Virtual lists and tables scroll on the GPU, and a scrolling frame allocates nothing.",
            Look.List,
            Screen.Inbox),
        new(
            "Rich text",
            "Paragraphs and spans, links, a rich editor with HTML in and out, and spelling.",
            Look.Pen,
            Screen.Rich),
        new(
            "Made for everyone",
            "Every control has a role and a name for screen readers, and works from the keyboard.",
            Look.Eye,
            Screen.Buttons),
        new(
            "Small and native",
            "Compiled ahead of time to native code. There is no runtime to install.",
            Look.Bolt,
            Screen.Drawing),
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
                        .Body().Muted();
                }
            }

            using (Container features = Grid().Gap(16))
            {
                features.Columns(features.Below(630 * TextScale) ? 2 : 3);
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
        ColorF from = Colors.Accent.ReadableOn(white, 7f);
        ColorF to = Look.Partner(_app.Accent).ReadableOn(white, 7f);
        ColorF shadow = Colors.Accent.WithAlpha(Colors.IsDark ? 0.30f : 0.28f);
        using (Column()
            .Pad(52).PadEnd(40).Gap(40)
            .Radius(28).Clip().LinearGradient(from, to, 125).Shadow(0, 24, 60, shadow))
        {
            // Light in the gradient: a bright pool, a dark one, and two rings.
            ColorF dusk = new(0.05f, 0.02f, 0.2f, 0.35f);
            Box().Decorative()
                .Size(420).Absolute(560, -140)
                .Radius(210).RadialGradient(white.WithAlpha(0.45f), white.WithAlpha(0), RadialExtent.Edges);
            Box().Decorative()
                .Size(260).Absolute(820, 170)
                .Radius(130).RadialGradient(dusk, dusk.WithAlpha(0), RadialExtent.Edges);
            Box().Decorative()
                .Size(320).Absolute(640, 40)
                .Radius(160).Border(1.5f, white.WithAlpha(0.28f));
            Box().Decorative()
                .Size(200).Absolute(700, 100)
                .Radius(100).Border(1.5f, white.WithAlpha(0.18f));

            using (Column().Grow().Gap(20))
            {
                using (Row()
                    .PadX(10).PadY(5).Gap(6).ItemsCenter().SelfStart()
                    .Fill(white.WithAlpha(0.18f)).Pill().Border(1, white.WithAlpha(0.25f)))
                {
                    Icon(Look.Sparkle).Decorative().Size(13).TextColor(white);
                    Text("The gpu-cs gallery").Caption().Bold().TextColor(white);
                }

                Text("Every pixel,\non the GPU.")
                    .Display().Bold().TextColor(white).LineHeight(1.04f);
                Text(
                    "A C# UI toolkit with springs on the render thread, glass that bends what is behind it, "
                        + "and lists that scroll 100,000 rows without allocating a byte.")
                    .MaxWidth(500)
                    .FontSize(Look.Lead + 1).TextColor(white.WithAlpha(0.88f)).Wrap().LineHeight(1.5f);
                using (Row().PadTop(8).Gap(12))
                {
                    ColorF darkAccent = Colors.Accent.Mix(new ColorF(0, 0, 0), 0.15f);
                    PillButton(1, "Explore components", Look.Arrow, GoCommand(Screen.Text), white, darkAccent);
                    PillButton(
                        2,
                        "Showcase apps",
                        null,
                        GoCommand(Screen.Board),
                        white.WithAlpha(0.16f),
                        white,
                        white.WithAlpha(0.35f));
                }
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
            .PadX(20).PadY(11).Gap(8).ItemsCenter()
            .Fill(fill).HoverFill(fill.Mix(text, 0.08f)).PressedFill(fill.Mix(text, 0.16f)).Pill()
            .Border(borderWidth, border)
            .OnClick(click))
        {
            Text(label).Decorative().Bold().TextColor(text);
            if (icon != null)
            {
                Icon(icon).Decorative().Size(16).TextColor(text);
            }
        }
    }

    // The app's own numbers, read from its stats as it runs: nothing here is made up.
    private void Numbers()
    {
        using (Grid().Gap(16).Columns(ByWidth(GalleryApp.Wide * TextScale, 2, 4)))
        {
            Number(1, GalleryApp.Pages.Length - 1, "pages to explore", Look.Layout);
            NumberRenders();
            NumberLastRender();
            NumberBytes();
        }
    }

    private Container Tile(int key, VectorPath icon)
    {
        Container tile = Column(id: key)
            .Pad(20).Gap(6)
            .Fill(Colors.Surface).Radius(Look.CardRadius).Border(1, Colors.Border);
        ColorF iconFill = Colors.Tint(Colors.Accent);
        using (Column().Decorative().Size(32).Center().Fill(iconFill).Radius(9))
        {
            Icon(icon).Size(17).TextColor(Colors.AccentText);
        }

        return tile;
    }

    private static void Figure(Element text) => text.PadTop(8).FontSize(28).Bold();

    private void Number(int key, int value, string caption, VectorPath icon)
    {
        using (Tile(key, icon))
        {
            Figure(Text($"{value}"));
            Text(caption).Small().Muted().Wrap();
        }
    }

    private void NumberRenders()
    {
        using (Tile(2, Look.Wave))
        {
            Figure(Text($"{_app.RenderStats.RenderCount + 1}"));
            Text("renders so far, this one too").Small().Muted().Wrap();
        }
    }

    private void NumberLastRender()
    {
        using (Tile(3, Look.Bolt))
        {
            // In seconds from a tenth of one: a slow render's milliseconds are wider than the tile.
            double milliseconds = _app.RenderStats.LastUpdateMs;
            if (milliseconds < 100)
            {
                Figure(Text($"{milliseconds:0.00} ms", id: "figure"));
            }
            else
            {
                Figure(Text($"{milliseconds / 1000:0.00} s", id: "figure"));
            }

            Text("to build and lay out the last one")
                .Small().Muted().Wrap();
        }
    }

    private void NumberBytes()
    {
        using (Tile(4, Look.Chip))
        {
            long bytes = _app.RenderStats.LastUpdateAllocatedBytes;
            if (bytes < 1_000_000)
            {
                Figure(Text($"{bytes:N0} B", id: "figure"));
            }
            else
            {
                Figure(Text($"{bytes / 1e6:0.0} MB", id: "figure"));
            }

            Text("allocated by the last one").Small().Muted().Wrap();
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
                using (Column().Decorative()
                    .Size(40).Center()
                    .Radius(12).LinearGradient(Colors.Accent, Look.Partner(_app.Accent), 135))
                {
                    Icon(feature.Icon).Size(20).TextColor(Colors.OnAccent);
                }

                Spacer();
                Icon(Look.Arrow).Decorative().Size(16).Muted();
            }

            Text(feature.Title).PadTop(6).Lead().Bold().Wrap();
            Text(feature.Text).Small().Muted().Wrap().LineHeight(1.45f);
        }
    }

    [Command]
    private void Go(Screen page) => _app.Go(page);
}
