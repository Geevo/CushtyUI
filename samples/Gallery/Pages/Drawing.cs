// Drawing: shadows, gradients, borders and corners, icons, images, and transforms and opacity. Each one
// changes on the page, and each change moves on the element's spring rather than jumping.

using GpuCs;
using GpuCs.Desktop;
using GpuCs.Imaging;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.UI;
using static Parts;

public sealed partial class DrawingPage(GalleryApp app)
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
    private static readonly VectorPath Badge = new PathBuilder()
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
        ("Sparkle, filled", Look.Sparkle), ("Ring, even-odd", Ring), ("Badge, built in code", Badge),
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
    private int _turns;
    private int _scaleStep;
    private int _nudge;
    private int _fade;
    private int _presses;

    private ImageSource Picture => _ownPicture ?? (_picture ??= PaintHills());

    public void Render(Ui<Command> ui)
    {
        ColorF partner = Look.Partner(_app.Accent);
        Header(ui, "COMPONENTS", "Drawing",
            "Shadows, gradients, borders, corners, icons and images, all drawn on the GPU. Each one animates with "
            + "the element's spring, so a change of shadow, corner or turn moves rather than jumps.");

        ShadowsCard(ui, partner);
        GradientsCard(ui, partner);
        BordersCard(ui, partner);
        IconsCard(ui, partner);
        ImagesCard(ui);
        TransformsCard(ui, partner);
    }

    private void ShadowsCard(Ui<Command> ui, ColorF partner)
    {
        Theme theme = ui.Theme;
        using (Card(ui, 2, "Shadows",
            "Offset, blur, spread and colour, as CSS's box-shadow, following the corners. "
            + "Press the last card to raise it."))
        using (ui.Row(key: 1, gap: 20, padding: new Edges(4, 4, 4, 24)).WrapItems(balance: true))
        {
            for (int i = 0; i < Elevations.Length; i++)
            {
                using (ui.Column(
                    key: i + 1,
                    width: 132,
                    height: 96,
                    padding: 14,
                    justify: Justify.End,
                    radius: 14,
                    fill: theme.RaisedSurface,
                    shadow: Dark(ElevationShadows[i], theme)))
                {
                    ui.Text(Elevations[i], key: 1, fontSize: Look.Small, bold: true);
                }
            }

            BoxShadow liftShadow = Dark(ElevationShadows[_lifted ? 3 : 0], theme);
            float lift = _lifted ? -8 : 0;
            using (ui.Column(
                key: 5,
                label: "Raise the card",
                width: 132,
                height: 96,
                padding: 14,
                justify: Justify.SpaceBetween,
                radius: 14,
                fill: theme.RaisedSurface,
                shadow: liftShadow,
                animate: theme.Spring,
                onClick: ToggleLiftCommand).Role(Role.Switch, _lifted).Translate(0, lift))
            {
                ui.Icon(Look.Bolt, key: 1, role: Role.Decoration, size: 18, textColor: theme.AccentText);
                ui.Text(
                    _lifted ? "Press to lower" : "Press to raise",
                    key: 2,
                    role: Role.Decoration,
                    fontSize: Look.Small,
                    bold: true);
            }

            ColorF glowFrom = theme.Accent.ReadableOn(theme.OnAccent);
            ColorF glowTo = partner.ReadableOn(theme.OnAccent);
            using (ui.Column(
                key: 6,
                width: 132,
                height: 96,
                padding: 14,
                justify: Justify.End,
                radius: 14).LinearGradient(glowFrom, glowTo, 135).Shadow(0, 12, 28, theme.Accent.WithAlpha(0.45f)))
            {
                ui.Text("A coloured glow", key: 1, fontSize: Look.Small, bold: true, textColor: theme.OnAccent);
            }

            using (ui.Column(
                key: 7,
                width: 132,
                height: 96,
                padding: 14,
                justify: Justify.End,
                radius: 14,
                fill: theme.RaisedSurface).Shadow(0, 0, 0, theme.Accent.WithAlpha(0.5f), spread: 4))
            {
                ui.Text("Spread, no blur: a ring", key: 1, fontSize: Look.Small, bold: true, wrap: true);
            }
        }
    }

    private void GradientsCard(Ui<Command> ui, ColorF partner)
    {
        Theme theme = ui.Theme;
        using (Card(ui, 3, "Gradients",
            "Linear at any angle, and radial from the centre to the nearest side or out to the corners. "
            + "Drag to turn the linear one."))
        {
            using (ui.Row(key: 1, gap: 16, alignItems: Align.Center))
            {
                ui.Slider(_angle, key: 1, label: "Angle", width: 320);
                ui.Text($"{_angle.Value:0}°", key: 2, fontSize: Look.Small, textColor: theme.MutedText);
            }

            using (ui.Grid(key: 2, gap: 16, columns: 3))
            {
                using (Swatch(ui, 1).LinearGradient(theme.Accent, partner, _angle.Value))
                {
                    SwatchLabel(ui, "Linear");
                }

                using (Swatch(ui, 2).RadialGradient(partner, theme.Accent.WithAlpha(0.15f)))
                {
                    SwatchLabel(ui, "Radial, to the nearest side");
                }

                using (Swatch(ui, 3).RadialGradient(theme.Accent, partner.WithAlpha(0.1f), toEdges: true))
                {
                    SwatchLabel(ui, "Radial, to the corners");
                }
            }
        }
    }

    private void BordersCard(Ui<Command> ui, ColorF partner)
    {
        Theme theme = ui.Theme;
        using (Card(ui, 4, "Borders and corners",
            "A width for each side, solid, dashed or dotted, around any radius. "
            + "Drag the radius from a square to a circle."))
        {
            using (ui.Row(key: 1, gap: 16).WrapItems(balance: true))
            {
                using (Edge(ui, 1).Border(1, theme.FieldBorder))
                {
                    EdgeLabel(ui, "1 px all round");
                }

                using (Edge(ui, 2).Border(2, theme.Accent).BorderLine(BorderLine.Dashed))
                {
                    EdgeLabel(ui, "2 px dashed");
                }

                using (Edge(ui, 3).Border(3, theme.Accent).BorderLine(BorderLine.Dotted))
                {
                    EdgeLabel(ui, "3 px dotted");
                }

                using (Edge(ui, 4).Border(new Edges(0, 0, 0, 2), theme.Accent).Radius(0))
                {
                    EdgeLabel(ui, "Along the bottom");
                }

                using (Edge(ui, 5).Border(new Edges(4, 0, 0, 0), theme.Accent))
                {
                    EdgeLabel(ui, "A bar at the start");
                }

                using (Edge(ui, 6).Border(new Edges(0, 6, 0, 6), partner).Radius(4))
                {
                    EdgeLabel(ui, "Thick top and bottom");
                }
            }

            using (ui.Row(key: 2, gap: 32, alignItems: Align.Center, wrapItems: true))
            {
                ColorF cornerFill = theme.Accent.WithAlpha(theme.IsDark ? 0.16f : 0.10f);
                ui.Box(
                    key: 1,
                    role: Role.Image,
                    label: CornerLabel((int)MathF.Round(_corner.Value)),
                    size: 120,
                    radius: _corner.Value,
                    fill: cornerFill,
                    border: (3, theme.Accent)).BorderLine((BorderLine)_line).Animate(theme.Spring);
                using (ui.Column(key: 2, gap: 14))
                {
                    using (ui.Row(key: 1, gap: 16, alignItems: Align.Center))
                    {
                        ui.Slider(_corner, key: 1, label: "Corner radius", width: 240);
                        Element<Command> radius = _corner.Value >= 60
                            ? ui.Text("60 px: a circle")
                            : ui.Text($"{_corner.Value:0} px");
                        radius.Key(2).FontSize(Look.Small).TextColor(theme.MutedText);
                    }

                    using (ui.Segmented(key: 2, label: "Line", alignSelf: Align.Start))
                    {
                        for (int i = 0; i < Lines.Length; i++)
                        {
                            ui.Segment(_line == i, PickLineCommand(i), Lines[i], key: i + 1);
                        }
                    }
                }
            }
        }
    }

    private void IconsCard(Ui<Command> ui, ColorF partner)
    {
        Theme theme = ui.Theme;
        using (Card(ui, 5, "Icons and SVG paths",
            "SVG path data, parsed or built in code with PathBuilder. Strokes have widths, caps and joins; "
            + "fills are non-zero or even-odd. An icon takes the text colour, so it follows the theme and the accent."))
        using (ui.Row(key: 1, gap: 28, wrapItems: true))
        {
            using (ui.Grid(key: 1, role: Role.RadioGroup, label: "Icons", gap: 6, columns: 9))
            {
                ColorF selected = theme.Accent.WithAlpha(theme.IsDark ? 0.22f : 0.12f);
                for (int i = 0; i < Icons.Length; i++)
                {
                    bool on = i == _icon;
                    ColorF fill = on ? selected : ColorF.Transparent;
                    ColorF hoverFill = on ? selected : theme.Hover;
                    using (ui.Column(
                        key: i + 1,
                        label: Icons[i].Name,
                        tooltip: Icons[i].Name,
                        size: 44,
                        center: true,
                        radius: Look.ControlRadius,
                        fill: fill,
                        hoverFill: hoverFill,
                        onClick: PickIconCommand(i)).Role(Role.RadioButton, on))
                    {
                        ui.Icon(
                            Icons[i].Path,
                            key: 1,
                            role: Role.Decoration,
                            size: 22,
                            textColor: on ? theme.AccentText : theme.Text);
                    }
                }
            }

            using (ui.Column(key: 2, gap: 14))
            {
                VectorPath icon = Icons[_icon].Path;
                ui.Text(Icons[_icon].Name, key: 1, fontSize: Look.Heading, bold: true);
                using (ui.Row(key: 2, role: Role.Decoration, gap: 18, alignItems: Align.End))
                {
                    ui.Icon(icon, key: 1, size: 16);
                    ui.Icon(icon, key: 2, size: 24);
                    ui.Icon(icon, key: 3, size: 48, textColor: theme.AccentText);
                    using (ui.Column(
                        key: 4,
                        size: 72,
                        center: true,
                        radius: 20)
                        .LinearGradient(theme.Accent, partner, 135)
                        .Shadow(0, 8, 20, theme.Accent.WithAlpha(0.35f)))
                    {
                        ui.Icon(icon, key: 1, size: 40, textColor: theme.OnAccent);
                    }
                }

                ui.Text(
                    "16, 24 and 48 px, then on the accent. Each is drawn at its size, not scaled from a bitmap.",
                    key: 3,
                    wrap: true,
                    maxWidth: 300,
                    fontSize: Look.Small,
                    textColor: theme.MutedText);
            }
        }
    }

    private void ImagesCard(Ui<Command> ui)
    {
        Theme theme = ui.Theme;
        using (Card(ui, 6, "Images",
            "PNG, JPEG, GIF, BMP and WebP decoded off the app's thread, or pixels made in code, fitted to their box "
            + "and clipped to its corners. Open a picture of your own to see it fitted."))
        using (ui.Row(key: 1, gap: 28, wrapItems: true))
        {
            using (ui.Column(
                key: 1,
                width: 420,
                height: 250,
                center: true,
                radius: Look.CardRadius,
                clip: true,
                fill: theme.Hover,
                border: (1, theme.Border)))
            {
                // The user's own picture is keyed apart from the drawing: a new element, not the same one changed.
                int pictureKey = _ownPicture != null ? 2 : 1;
                ui.Image(
                    Picture,
                    key: pictureKey,
                    label: _pictureName ?? "Hills at dusk, painted in code",
                    fillWidth: true,
                    fillHeight: true,
                    radius: Look.CardRadius).Fit((ImageFit)_fit);
            }

            using (ui.Column(key: 2, gap: 14))
            {
                using (ui.Segmented(key: 1, label: "Fit", alignSelf: Align.Start))
                {
                    for (int i = 0; i < Fits.Length; i++)
                    {
                        ui.Segment(_fit == i, PickFitCommand(i), Fits[i], key: i + 1);
                    }
                }

                ui.Text(FitNote(), key: 2, wrap: true, maxWidth: 300, fontSize: Look.Small, textColor: theme.MutedText);
                using (ui.Row(key: 3, gap: 10))
                {
                    ui.Button(OpenPictureCommand, "Open a picture…", key: 1);
                    if (_ownPicture != null)
                    {
                        ui.Button(BackToDrawingCommand, "Back to the drawing", key: 2);
                    }
                }

                ColorF noteColor = Picture.State == ImageState.Failed ? theme.Error : theme.MutedText;
                PictureNote(ui).Key(4).Wrap().MaxWidth(300).FontSize(Look.Small).TextColor(noteColor);
            }
        }
    }

    private void TransformsCard(Ui<Command> ui, ColorF partner)
    {
        Theme theme = ui.Theme;
        using (Card(ui, 7, "Transforms and opacity",
            "Move, scale, turn and fade an element after layout: what is in it goes too, and still takes clicks "
            + "where it is drawn. Double-click the stage to put it back."))
        {
            using (ui.Row(key: 1, gap: 10, wrapItems: true))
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
                ui.Button(TurnCommand, "Turn 30°", key: 1);
                ui.Button(GrowCommand, grow, key: 2);
                ui.Button(NudgeCommand, nudge, key: 3);
                ui.Button(FadeCommand, _fade == 0 ? "Fade" : "Unfade", key: 4);
                ui.Button(ResetTransformCommand, "Reset", key: 5, disabled: untouched);
            }

            using (ui.Row(key: 2, height: 240, gap: 16))
            {
                using (ui.Column(
                    key: 1,
                    grow: true,
                    fillHeight: true,
                    center: true,
                    radius: Look.ControlRadius,
                    fill: theme.Hover,
                    clip: true).OnDoubleClick(ResetTransformCommand))
                using (ui.Column(
                    key: 1,
                    width: 220,
                    height: 128,
                    padding: 18,
                    gap: 10,
                    radius: Look.CardRadius,
                    fill: theme.RaisedSurface,
                    border: (1, theme.Border),
                    shadow: Dark(ElevationShadows[2], theme))
                    .Transform(Placed())
                    .Opacity(_fade == 1 ? 0.35f : 1)
                    .Animate(theme.Spring))
                {
                    Element<Command> pressed = _presses switch
                    {
                        0 => ui.Text("Press the button, turned or not."),
                        1 => ui.Text("Pressed once."),
                        _ => ui.Text($"Pressed {_presses} times."),
                    };
                    pressed.Key(1).Wrap().FontSize(Look.Small).Bold();
                    ui.Button(PressCommand, "Press me", ButtonKind.Primary, key: 2, alignSelf: Align.Start);
                }

                using (ui.Column(
                    key: 2,
                    width: 200,
                    fillHeight: true,
                    padding: 18,
                    gap: 12,
                    alignItems: Align.Center,
                    justify: Justify.Center,
                    radius: Look.ControlRadius,
                    fill: theme.Hover))
                {
                    using (ui.Column(
                        key: 1,
                        role: Role.Decoration,
                        size: 72,
                        center: true,
                        radius: 22).LinearGradient(theme.Accent, partner, 135).Spin(6))
                    {
                        ui.Icon(Look.Sparkle, key: 1, size: 34, textColor: theme.OnAccent);
                    }

                    ui.Text(
                        "Spun by the compositor, so the app isn't woken for it.",
                        key: 2,
                        wrap: true,
                        textAlign: TextAlign.Center,
                        fontSize: Look.Small,
                        textColor: theme.MutedText);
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

    private static Element<Command> Swatch(Ui<Command> ui, int key) =>
        ui.Column(
            key: key,
            height: 150,
            padding: 14,
            justify: Justify.End,
            radius: Look.CardRadius,
            animate: ui.Theme.Spring);

    private static void SwatchLabel(Ui<Command> ui, string label) =>
        ui.Text(
            label,
            key: 1,
            padding: (8, 4),
            alignSelf: Align.Start,
            fontSize: Look.Small,
            bold: true,
            radius: 8,
            fill: ui.Theme.Surface.WithAlpha(0.85f));

    private static Element<Command> Edge(Ui<Command> ui, int key) =>
        ui.Column(key: key, width: 150, height: 72, padding: 12, justify: Justify.Center, radius: Look.ControlRadius);

    private static void EdgeLabel(Ui<Command> ui, string label) => ui.Text(
        label,
        key: 1,
        fontSize: Look.Small,
        wrap: true);

    private string FitNote() => _fit switch
    {
        0 => "Contain: as large as fits, all of it in view.",
        1 => "Cover: fills the box, cropping what overflows.",
        2 => "Fill: stretched to the box's shape.",
        _ => "None: its own size, centred.",
    };

    // Written straight into the text, so a render builds no string.
    private Element<Command> PictureNote(Ui<Command> ui)
    {
        ImageSource picture = Picture;
        if (picture.State == ImageState.Failed)
        {
            return ui.Text($"It couldn't be read: {picture.Error}");
        }

        if (picture.State != ImageState.Ready)
        {
            return ui.Text("Decoding…");
        }

        if (_ownPicture == null)
        {
            return ui.Text($"Hills at dusk, painted pixel by pixel in code: "
                + $"{picture.PixelWidth} × {picture.PixelHeight} px at twice the density.");
        }

        return ui.Text($"{_pictureName}, {picture.PixelWidth} × {picture.PixelHeight} px.");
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
    private void OpenPicture(UiContext ui)
    {
        var dialog = new FileDialog
        {
            Kind = FileDialogKind.Open,
            Title = "Open a picture",
            Filters = PictureFilters,
        };
        _app.ShowFileDialog(ui, dialog, PictureOpenedCommand);
    }

    [Command]
    private void PictureOpened()
    {
        FileDialogResult answer = _app.FileDialogAnswer;
        if (answer.Cancelled || answer.Error != null || answer.Paths.Length == 0)
        {
            return;
        }

        _ownPicture?.Dispose();
        _ownPicture = ImageSource.Load(answer.Paths[0]);
        _pictureName = Path.GetFileName(answer.Paths[0]);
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

    // Hills at dusk, painted into pixels: a sky, a low sun with a glow, three ridges, each a gradient, and stars.
    private static ImageSource PaintHills()
    {
        const int Width = 640;
        const int Height = 400;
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

        return ImageSource.FromPixels(Width, Height, pixels, density: 2);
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
