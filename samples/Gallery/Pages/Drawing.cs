// Drawing: shadows, gradients, borders and corners, icons, images, and transforms and opacity. Each one
// changes on the page, and each change moves on the element's spring rather than jumping.

using System.Buffers.Binary;
using GpuCs;
using GpuCs.Imaging;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.UI;

public sealed partial class DrawingPage(GalleryApp app) : GalleryView
{
    private static readonly string[] Elevations = ["Flat", "Raised", "Floating", "Lifted"];
    private static readonly BoxShadow[] ElevationShadows =
    [
        new(0, 1, 2, new ColorF(0, 0, 0, 0.10f)),
        new(0, 4, 10, new ColorF(0, 0, 0, 0.12f)),
        new(0, 10, 24, new ColorF(0, 0, 0, 0.16f)),
        new(0, 20, 44, new ColorF(0, 0, 0, 0.22f)),
    ];
    private static readonly string[] Lines = ["Solid", "Dashed", "Dotted"];
    private static readonly string[] Fits = ["Contain", "Cover", "Fill", "None"];
    private static readonly FileFilter[] PictureFilters =
    [
        new("Pictures", "png;jpg;jpeg;webp;bmp;gif;tga;qoi"),
        new("Every file", "*"),
    ];

    // Two circles filled even-odd: the inner one cuts a hole.
    private static readonly VectorPath Ring = VectorPath.Parse(
        "M12 2a10 10 0 1 1 0 20 10 10 0 0 1 0-20zM12 7a5 5 0 1 0 0 10 5 5 0 0 0 0-10z",
        fill: FillRule.EvenOdd);

    // Built with PathBuilder, not parsed: a rounded square with a circle cut out of its corner.
    private static readonly VectorPath BadgeIcon = new PathBuilder()
        .Rect(3, 5, 14, 14, 3.5f)
        .Circle(18, 6, 4)
        .Build(24, FillRule.EvenOdd);

    private static readonly (string Name, VectorPath Path)[] Icons =
    [
        ("Home", Look.Home), ("Search", Look.Search), ("Mail", Look.Mail), ("Inbox", Look.Inbox),
        ("Folder", Look.Folder), ("Document", Look.Doc), ("Pen", Look.Pen), ("Copy", Look.Copy),
        ("Trash", Look.Trash), ("Link", Look.Link), ("Open", Look.Open), ("Undo", Look.Undo),
        ("Redo", Look.Redo), ("Check", Look.Check), ("Plus", Look.Plus), ("Heart", Look.Heart),
        ("Star", Look.Star), ("Bolt", Look.Bolt), ("Eye", Look.Eye), ("Palette", Look.Palette),
        ("Sliders", Look.Sliders), ("Chip", Look.Chip), ("Wave", Look.Wave), ("Drop", Look.Drop),
        ("Sparkle, filled", Look.Sparkle), ("Ring, even-odd", Ring), ("Badge, built in code", BadgeIcon),
    ];

    private readonly GalleryApp _app = app;
    private bool _lifted;
    private readonly SliderState _angle = new(0, 360, 135, step: 1);
    private readonly SliderState _corner = new(0, 60, 18, step: 1);
    private int _line;
    private int _fit = 1;
    private int _icon;
    private ImageSource? _picture;
    private ImageSource? _ownPicture;
    private string? _pictureName;
    private ImageSource? _heart;
    private int _turns;
    private int _scaleStep;
    private int _nudge;
    private int _fade;
    private int _presses;

    private ImageSource Picture => _ownPicture ?? (_picture ??= PaintHills());

    protected override void Render()
    {
        ColorF partner = Look.Partner(_app.Accent);
        Header("COMPONENTS", "Drawing",
            "Shadows, gradients, borders, corners, icons and images, all drawn on the GPU. Each one animates with "
            + "the element's spring, so a change of shadow, corner or turn moves rather than jumps.");

        ShadowsCard(partner);
        GradientsCard(partner);
        BordersCard(partner);
        IconsCard(partner);
        ImagesCard();
        TransformsCard(partner);
    }

    private void ShadowsCard(ColorF partner)
    {
        using (Card(2, "Shadows",
            "Offset, blur, spread and colour, as CSS's box-shadow, following the corners. "
            + "Press the last card to raise it."))
        using (Row().Pad(4).PadBottom(24).Gap(20).WrapItems(Wrapping.Balanced))
        {
            for (int i = 0; i < Elevations.Length; i++)
            {
                using (Column(id: i + 1)
                    .Width(132 * TextScale).Height(96 * TextScale).Pad(14).Justify(Justify.End)
                    .Fill(Colors.RaisedSurface).Radius(14).Shadow(Dark(ElevationShadows[i], Colors)))
                {
                    Text(Elevations[i]).Small().Bold();
                }
            }

            BoxShadow liftShadow = Dark(ElevationShadows[_lifted ? 3 : 0], Colors);
            float lift = _lifted ? -8 : 0;
            using (Column(label: "Raise the card")
                .Width(132 * TextScale).Height(96 * TextScale).Pad(14).Justify(Justify.SpaceBetween)
                .Fill(Colors.RaisedSurface).Radius(14).Shadow(liftShadow).Animate(Colors.Spring)
                .OnClick(ToggleLiftCommand).Role(Role.Switch, _lifted).Translate(0, lift))
            {
                Icon(Look.Bolt).Decorative().Size(18).TextColor(Colors.AccentText);
                Text(_lifted ? "Press to lower" : "Press to raise").Decorative()
                    .Small().Bold().Wrap();
            }

            ColorF glowFrom = Colors.Accent.ReadableOn(Colors.OnAccent);
            ColorF glowTo = partner.ReadableOn(Colors.OnAccent);
            using (Column()
                .Width(132 * TextScale).Height(96 * TextScale).Pad(14).Justify(Justify.End)
                .Radius(14).LinearGradient(glowFrom, glowTo, 135).Shadow(0, 12, 28, Colors.Accent.WithAlpha(0.45f)))
            {
                Text("A coloured glow").Small().Bold().Wrap().TextColor(Colors.OnAccent);
            }

            using (Column()
                .Width(132 * TextScale).Height(96 * TextScale).Pad(14).Justify(Justify.End)
                .Fill(Colors.RaisedSurface).Radius(14).Shadow(0, 0, 0, Colors.Accent.WithAlpha(0.5f), spread: 4))
            {
                Text("Spread, no blur: a ring").Small().Bold().Wrap();
            }
        }
    }

    private void GradientsCard(ColorF partner)
    {
        using (Card(3, "Gradients",
            "Linear at any angle, and radial from the centre to the nearest side or out to the corners. "
            + "Drag to turn the linear one."))
        {
            using (Row().Gap(16).ItemsCenter())
            {
                Slider(_angle, label: "Angle").Width(320);
                Text($"{_angle.Value:0}°").Small().Muted();
            }

            using (Grid().Gap(16).Columns(3))
            {
                using (Swatch(1).LinearGradient(Colors.Accent, partner, _angle.Value))
                {
                    SwatchLabel("Linear");
                }

                using (Swatch(2).RadialGradient(partner, Colors.Accent.WithAlpha(0.15f)))
                {
                    SwatchLabel("Radial, to the nearest side");
                }

                using (Swatch(3).RadialGradient(Colors.Accent, partner.WithAlpha(0.1f), RadialExtent.Edges))
                {
                    SwatchLabel("Radial, to the corners");
                }
            }
        }
    }

    private void BordersCard(ColorF partner)
    {
        using (Card(4, "Borders and corners",
            "A width for each side, solid, dashed or dotted, around any radius. "
            + "Drag the radius from a square to a circle."))
        {
            using (Row().Gap(16).WrapItems(Wrapping.Balanced))
            {
                using (Edge(1).Border(1, Colors.FieldBorder))
                {
                    EdgeLabel("1 px all round");
                }

                using (Edge(2).Border(2, Colors.Accent).BorderLine(BorderLine.Dashed))
                {
                    EdgeLabel("2 px dashed");
                }

                using (Edge(3).Border(3, Colors.Accent).BorderLine(BorderLine.Dotted))
                {
                    EdgeLabel("3 px dotted");
                }

                using (Edge(4).BorderBottom(2, Colors.Accent).Radius(0))
                {
                    EdgeLabel("Along the bottom");
                }

                using (Edge(5).BorderStart(4, Colors.Accent))
                {
                    EdgeLabel("A bar at the start");
                }

                using (Edge(6).Border(new Edges(0, 6, 0, 6), partner).Radius(4))
                {
                    EdgeLabel("Thick top and bottom");
                }
            }

            using (Row().Gap(32).ItemsCenter().WrapItems())
            {
                ColorF cornerFill = Colors.Tint(Colors.Accent);
                Box(role: Role.Image, label: CornerLabel((int)MathF.Round(_corner.Value)))
                    .Size(120)
                    .Fill(cornerFill).Radius(_corner.Value).Border(3, Colors.Accent).BorderLine((BorderLine)_line)
                    .Animate(Colors.Spring);
                using (Column().Gap(14))
                {
                    using (Row().Gap(16).ItemsCenter())
                    {
                        Slider(_corner, label: "Corner radius").Width(240);
                        Element radius = _corner.Value >= 60
                            ? Text("60 px: a circle")
                            : Text($"{_corner.Value:0} px");
                        radius.Small().Muted();
                    }

                    using (Segmented(label: "Line").SelfStart())
                    {
                        for (int i = 0; i < Lines.Length; i++)
                        {
                            Segment(Lines[i], _line == i, PickLineCommand(i), id: i + 1);
                        }
                    }
                }
            }
        }
    }

    private void IconsCard(ColorF partner)
    {
        using (Card(5, "Icons and SVG paths",
            "SVG path data, parsed or built in code with PathBuilder. Strokes have widths, caps and joins; "
            + "fills are non-zero or even-odd. An icon takes the text colour, so it follows the theme and the accent."))
        using (Row().Gap(28).WrapItems())
        {
            using (Grid(role: Role.RadioGroup, label: "Icons").Gap(6).Columns(9))
            {
                ColorF selected = Colors.Tint(Colors.Accent, 0.12f);
                for (int i = 0; i < Icons.Length; i++)
                {
                    bool on = i == _icon;
                    ColorF fill = on ? selected : ColorF.Transparent;
                    ColorF hoverFill = on ? selected : Colors.Hover;
                    using (Column(id: i + 1)
                        .Size(44).Center()
                        .Fill(fill).HoverFill(hoverFill).Radius(Look.ControlRadius)
                        .Tooltip(Icons[i].Name).OnClick(PickIconCommand(i)).Role(Role.RadioButton, on))
                    {
                        Icon(Icons[i].Path).Decorative()
                            .Size(22)
                            .TextColor(on ? Colors.AccentText : Colors.Text);
                    }
                }
            }

            using (Column().Gap(14))
            {
                VectorPath icon = Icons[_icon].Path;
                Text(Icons[_icon].Name).Heading().Bold();
                using (Row().Decorative().Gap(18).ItemsEnd())
                {
                    Icon(icon).Size(16);
                    Icon(icon).Size(24);
                    Icon(icon).Size(48).TextColor(Colors.AccentText);
                    using (Column().Size(72).Center().Radius(20)
                        .LinearGradient(Colors.Accent, partner, 135)
                        .Shadow(0, 8, 20, Colors.Accent.WithAlpha(0.35f)))
                    {
                        Icon(icon).Size(40).TextColor(Colors.OnAccent);
                    }
                }

                Text(
                    "16, 24 and 48 px, then on the accent. Each is drawn at its size, not scaled from a bitmap.")
                    .MaxWidth(300)
                    .Small().Muted().Wrap();
            }
        }
    }

    private void ImagesCard()
    {
        using (Card(6, "Images",
            "PNG, JPEG, GIF, BMP and WebP decoded off the app's thread, or pixels made in code, fitted to their box "
            + "and clipped to its corners. Open a picture of your own to see it fitted."))
        using (Row().Gap(28).WrapItems())
        {
            using (Column()
                .Width(420).Height(250).Center()
                .Fill(Colors.Hover).Radius(Look.CardRadius).Border(1, Colors.Border).Clip())
            {
                // The user's own picture is keyed apart from the drawing: a new element, not the same one changed.
                int pictureKey = _ownPicture != null ? 2 : 1;
                Image(Picture, id: pictureKey, label: _pictureName ?? "Hills at dusk, painted in code")
                    .FillWidth().FillHeight()
                    .Radius(Look.CardRadius).Fit((ImageFit)_fit);
            }

            using (Column().Gap(14))
            {
                using (Segmented(label: "Fit").SelfStart())
                {
                    for (int i = 0; i < Fits.Length; i++)
                    {
                        Segment(Fits[i], _fit == i, PickFitCommand(i), id: i + 1);
                    }
                }

                Text(FitNote()).MaxWidth(300).Small().Muted().Wrap();
                using (Row().Gap(10))
                {
                    Button("Open a picture…", OpenPictureCommand);
                    Button("Copy", CopyPictureCommand, label: "Copy the picture");
                    if (_ownPicture != null)
                    {
                        Button("Back to the drawing", BackToDrawingCommand);
                    }
                }

                ColorF noteColor = _ownPicture?.State == ImageState.Failed ? Colors.Error : Colors.MutedText;
                PictureNote().Wrap().MaxWidth(300).Small().TextColor(noteColor);
                using (Row().Gap(20))
                {
                    EnlargedHeart("Smoothed", pixelated: false);
                    EnlargedHeart("Pixelated", pixelated: true);
                }
            }
        }
    }

    // Eight pixels across, drawn at twelve times that.
    private void EnlargedHeart(string caption, bool pixelated)
    {
        using (Column().Gap(6).ItemsCenter())
        {
            Image(_heart ??= PaintHeart()).Decorative().Width(96).Pixelated(pixelated);
            Text(caption).Small().Muted();
        }
    }

    private void TransformsCard(ColorF partner)
    {
        using (Card(7, "Transforms and opacity",
            "Move, scale, turn and fade an element after layout: what is in it goes too, and still takes clicks "
            + "where it is drawn. Double-click the stage to put it back."))
        {
            using (Row().Gap(10).WrapItems())
            {
                string grow = _scaleStep switch
                {
                    0 => "Grow",
                    1 => "Shrink",
                    _ => "Full size",
                };
                string nudge = _nudge switch
                {
                    0 => "Move right",
                    1 => "Move left",
                    _ => "Back to the middle",
                };
                bool untouched = _turns == 0 && _scaleStep == 0 && _nudge == 0 && _fade == 0;
                Button("Turn 30°", TurnCommand);
                Button(grow, GrowCommand);
                Button(nudge, NudgeCommand);
                Button(_fade == 0 ? "Fade" : "Unfade", FadeCommand);
                Button("Reset", ResetTransformCommand).Disabled(untouched);
            }

            using (Row().Height(240).Gap(16))
            {
                using (Column()
                    .FillHeight().Grow().Center()
                    .Fill(Colors.Hover).Radius(Look.ControlRadius).Clip().OnDoubleClick(ResetTransformCommand))
                using (Column()
                    .Width(220).Height(128).Pad(18).Gap(10)
                    .Fill(Colors.RaisedSurface).Radius(Look.CardRadius).Border(1, Colors.Border)
                    .Shadow(Dark(ElevationShadows[2], Colors))
                    .Transform(Placed())
                    .Opacity(_fade == 1 ? 0.35f : 1)
                    .Animate(Colors.Spring))
                {
                    Element pressed = _presses switch
                    {
                        0 => Text("Press the button, turned or not."),
                        1 => Text("Pressed once."),
                        _ => Text($"Pressed {_presses} times."),
                    };
                    pressed.Wrap().Small().Bold();
                    Button("Press me", PressCommand, ButtonKind.Primary);
                }

                using (Column()
                    .Width(200).FillHeight().Pad(18).Gap(12).ItemsCenter().Justify(Justify.Center)
                    .Fill(Colors.Hover).Radius(Look.ControlRadius))
                {
                    using (Column().Decorative()
                        .Size(72).Center()
                        .Radius(22).LinearGradient(Colors.Accent, partner, 135).Spin(6))
                    {
                        Icon(Look.Sparkle).Size(34).TextColor(Colors.OnAccent);
                    }

                    Text("Spun by the compositor, so the app isn't woken for it.")
                        .Small().Muted().Wrap().TextAlign(TextAlign.Center);
                }
            }
        }
    }

    // Where the buttons have put the card: turned, scaled and moved, in one transform.
    private Transform2D Placed()
    {
        float scale = _scaleStep switch
        {
            1 => 1.25f,
            2 => 0.75f,
            _ => 1,
        };
        float offset = _nudge switch
        {
            1 => 140,
            2 => -140,
            _ => 0,
        };
        return new Transform2D(offset, 0, scale, scale, _turns * 30);
    }

    // In dark mode shadows need more weight to show against the dark surface.
    private static BoxShadow Dark(in BoxShadow shadow, Theme theme) =>
        theme.IsDark ? shadow with { Color = shadow.Color.WithAlpha(MathF.Min(1, shadow.Color.A * 2.6f)) } : shadow;

    private Container Swatch(int key) =>
        Column(id: key)
            .Height(150).Pad(14).Justify(Justify.End)
            .Radius(Look.CardRadius).Animate(Colors.Spring);

    private void SwatchLabel(string label) =>
        Text(label)
            .PadX(8).PadY(4).SelfStart()
            .Fill(Colors.Surface.WithAlpha(0.85f)).Radius(8).Small().Bold().Wrap();

    private Container Edge(int key) =>
        Column(id: key).Width(150).Height(72).Pad(12).Justify(Justify.Center).Radius(Look.ControlRadius);

    private void EdgeLabel(string label) => Text(label).Small().Wrap();

    private string FitNote() => _fit switch
    {
        0 => "Contain: as large as fits, all of it in view.",
        1 => "Cover: fills the box, cropping what overflows.",
        2 => "Fill: stretched to the box's shape.",
        _ => "None: its own size, centred.",
    };

    // Written straight into the text, so a render builds no string. The drawing's size is known before it's painted,
    // so the note doesn't paint it.
    private Element PictureNote()
    {
        if (_ownPicture is not { } picture)
        {
            return Text($"Hills at dusk, painted pixel by pixel in code: "
                + $"{HillsWidth} × {HillsHeight} px at twice the density.");
        }

        if (picture.State == ImageState.Failed)
        {
            return Text($"It couldn't be read: {picture.Error}");
        }

        if (picture.State != ImageState.Ready)
        {
            return Text("Decoding…");
        }

        return Text($"{_pictureName}, {picture.PixelWidth} × {picture.PixelHeight} px.");
    }

    private readonly string?[] _cornerLabels = new string?[61];

    // Made once for each radius and kept, so a render builds no string.
    private string CornerLabel(int radius) => _cornerLabels[radius] ??= $"A box with {radius} px corners";

    [Command]
    private void ToggleLift() => _lifted = !_lifted;

    [Command]
    private void PickLine(int line) => _line = line;

    [Command]
    private void PickIcon(int icon) => _icon = icon;

    [Command]
    private void PickFit(int fit) => _fit = fit;

    [Command]
    private void OpenPicture()
    {
        var dialog = new FileDialog
        {
            Kind = FileDialogKind.Open,
            Title = "Open a picture",
            Filters = PictureFilters,
        };
        ShowFileDialog(dialog, PictureOpenedCommand);
    }

    [Command]
    private void PictureOpened()
    {
        FileDialogResult answer = FileDialogAnswer;
        if (answer.Cancelled || answer.Error != null || answer.Paths.Length == 0)
        {
            return;
        }

        _ownPicture?.Dispose();
        _ownPicture = ImageSource.Load(answer.Paths[0]);
        _pictureName = Path.GetFileName(answer.Paths[0]);
    }

    [Command]
    private void CopyPicture()
    {
        bool copied = SetClipboard(Picture);
        _app.Notices.Show(copied ? "Copied the picture." : "The picture hasn't loaded.",
            copied ? NoticeKind.Success : NoticeKind.Error, timeout: 2);
    }

    [Command]
    private void BackToDrawing()
    {
        _ownPicture?.Dispose();
        _ownPicture = null;
        _pictureName = null;
    }

    [Command]
    private void Turn() => _turns++;

    [Command]
    private void Grow() => _scaleStep = (_scaleStep + 1) % 3;

    [Command]
    private void Nudge() => _nudge = (_nudge + 1) % 3;

    [Command]
    private void Fade() => _fade = 1 - _fade;

    [Command]
    private void ResetTransform()
    {
        _turns = 0;
        _scaleStep = 0;
        _nudge = 0;
        _fade = 0;
    }

    [Command]
    private void Press() => _presses++;

    private static readonly string[] HeartRows =
    [
        ".##..##.",
        "#oo##oo#",
        "#owoooo#",
        "#oooooo#",
        ".#oooo#.",
        "..#oo#..",
        "...##...",
    ];

    // The heart above, a pixel a letter.
    private static ImageSource PaintHeart()
    {
        byte[] pixels = new byte[HeartRows.Length * HeartRows[0].Length * 4];
        int next = 0;
        foreach (char letter in string.Concat(HeartRows))
        {
            uint colour = letter switch
            {
                '#' => 0x7A1230FF,
                'o' => 0xF0436BFF,
                'w' => 0xFFFFFFFF,
                _ => 0,
            };
            BinaryPrimitives.WriteUInt32BigEndian(pixels.AsSpan(next), colour);
            next += 4;
        }

        return ImageSource.FromPixels(HeartRows[0].Length, HeartRows.Length, pixels);
    }

    private const int HillsWidth = 640;
    private const int HillsHeight = 400;

    // Painted when first drawn, so the page described for the sidebar's search doesn't paint it.
    private static ImageSource PaintHills() => ImageSource.Paint(HillsWidth, HillsHeight, HillPixels, density: 2);

    // Hills at dusk, painted into pixels: a sky, a low sun with a glow, three ridges, each a gradient, and stars.
    private static byte[] HillPixels()
    {
        const int Width = HillsWidth;
        const int Height = HillsHeight;
        const float SunX = 420f;
        const float SunY = 250f;
        const float GlowRadius = 120f;
        var pixels = new byte[Width * Height * 4];
        Span<float> ridge = stackalloc float[3];
        for (int y = 0; y < Height; y++)
        {
            for (int x = 0; x < Width; x++)
            {
                // The sky: violet at the top to pink at 55% down, then pink to orange at the horizon.
                float down = y / (float)(Height - 1);
                (float red, float green, float blue) = down < 0.55f
                    ? Mix(0x2a1b5c, 0xc2508a, down / 0.55f)
                    : Mix(0xc2508a, 0xffb36b, (down - 0.55f) / 0.45f);

                // The sun: a glow fading out over 120 px, then a disc of radius 46 with a 1 px soft edge.
                float sunDistance = MathF.Sqrt(((x - SunX) * (x - SunX)) + ((y - SunY) * (y - SunY)));
                float glow = Math.Clamp(1 - (sunDistance / GlowRadius), 0, 1);
                (red, green, blue) = Over((red, green, blue), Rgb(0xffd27a), 0.85f * glow * glow);
                (red, green, blue) = Over((red, green, blue), Rgb(0xfff1c9), Math.Clamp(46.5f - sunDistance, 0, 1));

                foreach ((float starX, float starY, float starRadius) in Stars)
                {
                    float starDistance = MathF.Sqrt(((x - starX) * (x - starX)) + ((y - starY) * (y - starY)));
                    float starLight = 0.8f * Math.Clamp(starRadius + 0.5f - starDistance, 0, 1);
                    (red, green, blue) = Over((red, green, blue), (1, 1, 1), starLight);
                }

                // Each ridge's height at this column: a base line with two sine waves on it, back to front.
                float across = x / (float)Width;
                ridge[0] = 252 - (22 * MathF.Sin((across * 7.1f) + 0.6f)) - (12 * MathF.Sin((across * 15.3f) + 2));
                ridge[1] = 296 - (16 * MathF.Sin((across * 9.4f) + 2.2f)) - (7 * MathF.Sin(across * 21f));
                ridge[2] = 340 - (14 * MathF.Sin((across * 5.2f) + 4.1f)) - (5 * MathF.Sin((across * 17.7f) + 1));
                for (int i = 0; i < 3; i++)
                {
                    float depth = (y - ridge[i]) / (Height - ridge[i]);
                    (float, float, float) fill = i switch
                    {
                        0 => Mix(0x8a4f9e, 0x5b3a86, depth),
                        1 => Mix(0x4b2f78, 0x2e2058, depth),
                        _ => Mix(0x22194a, 0x120d2c, depth),
                    };
                    (red, green, blue) = Over((red, green, blue), fill, Math.Clamp(y + 0.5f - ridge[i], 0, 1));
                }

                int offset = ((y * Width) + x) * 4;
                pixels[offset] = (byte)((red * 255) + 0.5f);
                pixels[offset + 1] = (byte)((green * 255) + 0.5f);
                pixels[offset + 2] = (byte)((blue * 255) + 0.5f);
                pixels[offset + 3] = 255;
            }
        }

        return pixels;
    }

    private static readonly (float X, float Y, float R)[] Stars =
    [
        (80, 60, 1.6f), (150, 35, 1.2f), (230, 80, 1.4f), (560, 50, 1.5f), (600, 110, 1.1f), (330, 40, 1f),
    ];

    // 0xRRGGBB to red, green and blue from 0 to 1.
    private static (float, float, float) Rgb(int rgb) =>
        (((rgb >> 16) & 255) / 255f, ((rgb >> 8) & 255) / 255f, (rgb & 255) / 255f);

    private static (float, float, float) Mix(int from, int to, float amount)
    {
        amount = Math.Clamp(amount, 0, 1);
        (float, float, float) start = Rgb(from);
        (float, float, float) end = Rgb(to);
        return (
            start.Item1 + ((end.Item1 - start.Item1) * amount),
            start.Item2 + ((end.Item2 - start.Item2) * amount),
            start.Item3 + ((end.Item3 - start.Item3) * amount));
    }

    private static (float, float, float) Over(
        (float, float, float) under, (float, float, float) over, float alpha) =>
        (
            under.Item1 + ((over.Item1 - under.Item1) * alpha),
            under.Item2 + ((over.Item2 - under.Item2) * alpha),
            under.Item3 + ((over.Item3 - under.Item3) * alpha));
}
