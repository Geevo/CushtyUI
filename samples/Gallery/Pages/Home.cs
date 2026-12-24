// Home: the first thing seen. A hero in the accent with live controls on glass, the app's own numbers as it runs,
// and what CushtyUI is good at, each a way into its page.

using CushtyUI;
using CushtyUI.Imaging;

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

    // The chip in the hero, on a square this big: its body, its face, and side by side its pins and the traces from
    // them, some to a solder pad and some off the card. Each side is a small picture of its own: one of them all would
    // be as big as the card.
    private const float BoardSize = 440;
    private const float ChipStart = 135, ChipTop = 125, ChipSize = 190, ChipCorner = 46, ChipLine = 1.5f;
    private static readonly VectorPath[] ChipPins =
    [
        Drawn("M175 118v-6M212 118v-6M248 118v-6M285 118v-6", 14),
        Drawn("M175 322v6M212 322v6M248 322v6M285 322v6", 14),
        Drawn("M128 165h-6M128 202h-6M128 238h-6M128 275h-6", 14),
        Drawn("M332 165h6M332 202h6M332 238h6M332 275h6", 14),
    ];
    private static readonly VectorPath[] ChipTraces =
    [
        Drawn(
            "M175 105V82L150 57V44M212 105V0M248 105V74L270 52V0M285 105V92L318 59V44"
                + "M145 39a5 5 0 1 0 10 0a5 5 0 1 0-10 0M313 39a5 5 0 1 0 10 0a5 5 0 1 0-10 0",
            ChipLine),
        Drawn(
            "M175 335v23L145 388V440M212 335v44M248 335V440M285 335v15L320 385V440"
                + "M207 384a5 5 0 1 0 10 0a5 5 0 1 0-10 0",
            ChipLine),
        Drawn(
            "M115 165H98L74 141H56M115 202H46M115 238H84M115 275H98L68 305H42"
                + "M46 141a5 5 0 1 0 10 0a5 5 0 1 0-10 0M36 202a5 5 0 1 0 10 0a5 5 0 1 0-10 0"
                + "M74 238a5 5 0 1 0 10 0a5 5 0 1 0-10 0M32 305a5 5 0 1 0 10 0a5 5 0 1 0-10 0",
            ChipLine),
        Drawn(
            "M345 165h15L386 139H440M345 202H440M345 238h25M345 275h12L386 304H440"
                + "M370 238a5 5 0 1 0 10 0a5 5 0 1 0-10 0",
            ChipLine),
    ];
    private static readonly VectorPath ChipSmile = Drawn("M188 233v11a42 42 0 0 0 84 0v-11", 22);
    private static readonly VectorPath ChipWink = Drawn("M252 197q12-12 24 0", 12);
    private static readonly VectorPath ChipEye = Drawn("M197 194h0.01", 27);

    private static VectorPath Drawn(string path, float width) =>
        VectorPath.Parse(path, BoardSize).WithStroke(width, LineCap.Round, LineJoin.Round).Directional();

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
        using (Container hero = Column()
            .Pad(52).PadEnd(40).Gap(40)
            .Radius(28).Clip().LinearGradient(from, to, 125).Shadow(0, 24, 60, shadow))
        {
            // Light in the gradient: a bright pool and a dark one.
            ColorF dusk = new(0.05f, 0.02f, 0.2f, 0.35f);
            Box().Decorative()
                .Size(420).Absolute(560, -140)
                .Radius(210).RadialGradient(white.WithAlpha(0.45f), white.WithAlpha(0), RadialExtent.Edges);
            Box().Decorative()
                .Size(260).Absolute(820, 170)
                .Radius(130).RadialGradient(dusk, dusk.WithAlpha(0), RadialExtent.Edges);
            const float RoomForChip = 930;
            if (!hero.Below(RoomForChip * TextScale))
            {
                Chip(white);
            }

            using (Column().Grow().Gap(20))
            {
                using (Row()
                    .PadX(10).PadY(5).Gap(6).ItemsCenter().SelfStart()
                    .Fill(white.WithAlpha(0.18f)).Pill().Border(1, white.WithAlpha(0.25f)))
                {
                    Icon(Look.Sparkle).Decorative().Size(13).TextColor(white);
                    Text("The CushtyUI gallery").Caption().Bold().TextColor(white);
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

    private void Chip(ColorF ink)
    {
        using (Column().Decorative().Size(BoardSize).Absolute(528, -60))
        {
            Box()
                .Absolute(ChipStart, ChipTop).Size(ChipSize)
                .Radius(ChipCorner).Fill(ink.WithAlpha(0.14f)).Border(ChipLine, ink.WithAlpha(0.5f));
            for (int side = 0; side < ChipPins.Length; side++)
            {
                Part(ChipTraces[side], 0.34f, id: side);
                Part(ChipPins[side], 0.5f, id: ChipPins.Length + side);
            }

            Part(ChipSmile, 0.95f, id: "smile");
            Part(ChipWink, 0.95f, id: "wink");
            Part(ChipEye, 0.95f, id: "eye");
        }

        void Part(VectorPath path, float strength, ElementId id) =>
            Icon(path, id: id).Size(BoardSize).Absolute(0, 0).TextColor(ink.WithAlpha(strength));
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
