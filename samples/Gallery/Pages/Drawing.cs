// Drawing: shadows, gradients, borders and corners, icons, images, and transforms and opacity. Each one
// changes on the page, and each change moves on the element's spring rather than jumping.

using GpuCs;
using GpuCs.Desktop;
using GpuCs.Imaging;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.UI;

public sealed partial class GalleryApp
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

    private void DrawingPage(Ui<Command> ui)
    {
        ColorF partner = Look.Partner(_accent);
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
        using (ui.Row().Key(1).Gap(20).WrapItems(balance: true).Padding(new Edges(4, 4, 4, 24)).Begin())
        {
            for (int i = 0; i < Elevations.Length; i++)
            {
                using (ui.Column().Key(i + 1)
                    .Size(132, 96).Padding(14).Justify(Justify.End)
                    .Radius(14).Fill(theme.RaisedSurface).Shadow(Dark(ElevationShadows[i], theme))
                    .Begin())
                    ui.Text(Elevations[i]).Key(1).FontSize(Look.Small).Bold();
            }

            BoxShadow liftShadow = Dark(ElevationShadows[_lifted ? 3 : 0], theme);
            float lift = _lifted ? -8 : 0;
            using (ui.Column().Key(5).Role(Role.Switch, _lifted).Label("Raise the card")
                .Size(132, 96).Padding(14).Justify(Justify.SpaceBetween)
                .Radius(14).Fill(theme.RaisedSurface).Shadow(liftShadow).Translate(0, lift).Animate(theme.Spring)
                .OnClick(new Msg(Act.DrawLift))
                .Begin())
            {
                ui.Icon(Look.Bolt).Key(1).Role(Role.Decoration).Size(18, 18).TextColor(theme.AccentText);
                ui.Text(_lifted ? "Press to lower" : "Press to raise").Key(2)
                    .Role(Role.Decoration).FontSize(Look.Small).Bold();
            }

            ColorF glowFrom = theme.Accent.ReadableOn(theme.OnAccent);
            ColorF glowTo = partner.ReadableOn(theme.OnAccent);
            using (ui.Column().Key(6)
                .Size(132, 96).Padding(14).Justify(Justify.End)
                .Radius(14).LinearGradient(glowFrom, glowTo, 135).Shadow(0, 12, 28, theme.Accent.WithAlpha(0.45f))
                .Begin())
                ui.Text("A coloured glow").Key(1).FontSize(Look.Small).Bold().TextColor(theme.OnAccent);

            using (ui.Column().Key(7)
                .Size(132, 96).Padding(14).Justify(Justify.End)
                .Radius(14).Fill(theme.RaisedSurface).Shadow(0, 0, 0, theme.Accent.WithAlpha(0.5f), spread: 4)
                .Begin())
                ui.Text("Spread, no blur: a ring").Key(1).FontSize(Look.Small).Bold().Wrap();
        }
    }

    private void GradientsCard(Ui<Command> ui, ColorF partner)
    {
        Theme theme = ui.Theme;
        using (Card(ui, 3, "Gradients",
            "Linear at any angle, and radial from the centre to the nearest side or out to the corners. "
            + "Drag to turn the linear one."))
        {
            using (ui.Row().Key(1).Gap(16).AlignItems(Align.Center).Begin())
            {
                ui.Slider(_angle, new Msg(Act.DrawAngle)).Key(1).Label("Angle").Width(320);
                ui.Text($"{_angle.Value:0}°").Key(2).FontSize(Look.Small).TextColor(theme.MutedText);
            }
            using (ui.Grid().Key(2).Columns(3).Gap(16).Begin())
            {
                using (Swatch(ui, 1).LinearGradient(theme.Accent, partner, _angle.Value).Begin())
                    SwatchLabel(ui, "Linear");
                using (Swatch(ui, 2).RadialGradient(partner, theme.Accent.WithAlpha(0.15f)).Begin())
                    SwatchLabel(ui, "Radial, to the nearest side");
                using (Swatch(ui, 3).RadialGradient(theme.Accent, partner.WithAlpha(0.1f), toEdges: true).Begin())
                    SwatchLabel(ui, "Radial, to the corners");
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
            using (ui.Row().Key(1).Gap(16).WrapItems(balance: true).Begin())
            {
                using (Edge(ui, 1).Border(1, theme.FieldBorder).Begin())
                    EdgeLabel(ui, "1 px all round");
                using (Edge(ui, 2).Border(2, theme.Accent).BorderLine(BorderLine.Dashed).Begin())
                    EdgeLabel(ui, "2 px dashed");
                using (Edge(ui, 3).Border(3, theme.Accent).BorderLine(BorderLine.Dotted).Begin())
                    EdgeLabel(ui, "3 px dotted");
                using (Edge(ui, 4).Border(new Edges(0, 0, 0, 2), theme.Accent).Radius(0).Begin())
                    EdgeLabel(ui, "Along the bottom");
                using (Edge(ui, 5).Border(new Edges(4, 0, 0, 0), theme.Accent).Begin())
                    EdgeLabel(ui, "A bar at the start");
                using (Edge(ui, 6).Border(new Edges(0, 6, 0, 6), partner).Radius(4).Begin())
                    EdgeLabel(ui, "Thick top and bottom");
            }
            using (ui.Row().Key(2).Gap(32).AlignItems(Align.Center).WrapItems().Begin())
            {
                ColorF cornerFill = theme.Accent.WithAlpha(theme.IsDark ? 0.16f : 0.10f);
                ui.Box().Key(1).Role(Role.Image).Label(CornerLabel((int)MathF.Round(_corner.Value)))
                    .Size(120, 120)
                    .Radius(_corner.Value).Fill(cornerFill).Border(3, theme.Accent).BorderLine((BorderLine)_line)
                    .Animate(theme.Spring);
                using (ui.Column().Key(2).Gap(14).Begin())
                {
                    using (ui.Row().Key(1).Gap(16).AlignItems(Align.Center).Begin())
                    {
                        ui.Slider(_corner, new Msg(Act.DrawCorner)).Key(1).Label("Corner radius").Width(240);
                        Element<Command> radius = _corner.Value >= 60
                            ? ui.Text("60 px: a circle")
                            : ui.Text($"{_corner.Value:0} px");
                        radius.Key(2).FontSize(Look.Small).TextColor(theme.MutedText);
                    }
                    using (ui.Segmented().Key(2).Label("Line").AlignSelf(Align.Start).Begin())
                    {
                        for (int i = 0; i < Lines.Length; i++)
                            ui.Segment(_line == i, new Msg(Act.DrawLine, i), Lines[i]).Key(i + 1);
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
        using (ui.Row().Key(1).Gap(28).WrapItems().Begin())
        {
            using (ui.Grid().Key(1).Role(Role.RadioGroup).Label("Icons").Columns(9).Gap(6).Begin())
            {
                ColorF selected = theme.Accent.WithAlpha(theme.IsDark ? 0.22f : 0.12f);
                for (int i = 0; i < Icons.Length; i++)
                {
                    bool on = i == _icon;
                    ColorF fill = on ? selected : ColorF.Transparent;
                    ColorF hoverFill = on ? selected : theme.Hover;
                    using (ui.Box().Key(i + 1).Role(Role.RadioButton, on).Label(Icons[i].Name).Tooltip(Icons[i].Name)
                        .Size(44, 44).Center()
                        .Radius(Look.ControlRadius).Fill(fill).HoverFill(hoverFill)
                        .OnClick(new Msg(Act.DrawIcon, i))
                        .Begin())
                    {
                        ui.Icon(Icons[i].Path).Key(1).Role(Role.Decoration)
                            .Size(22, 22).TextColor(on ? theme.AccentText : theme.Text);
                    }
                }
            }
            using (ui.Column().Key(2).Gap(14).Begin())
            {
                VectorPath icon = Icons[_icon].Path;
                ui.Text(Icons[_icon].Name).Key(1).FontSize(Look.Heading).Bold();
                using (ui.Row().Key(2).Role(Role.Decoration).Gap(18).AlignItems(Align.End).Begin())
                {
                    ui.Icon(icon).Key(1).Size(16, 16);
                    ui.Icon(icon).Key(2).Size(24, 24);
                    ui.Icon(icon).Key(3).Size(48, 48).TextColor(theme.AccentText);
                    using (ui.Box().Key(4)
                        .Size(72, 72).Center()
                        .Radius(20).LinearGradient(theme.Accent, partner, 135)
                        .Shadow(0, 8, 20, theme.Accent.WithAlpha(0.35f))
                        .Begin())
                        ui.Icon(icon).Key(1).Size(40, 40).TextColor(theme.OnAccent);
                }
                ui.Text("16, 24 and 48 px, then on the accent. Each is drawn at its size, not scaled from a bitmap.")
                    .Key(3).Wrap().MaxWidth(300).FontSize(Look.Small).TextColor(theme.MutedText);
            }
        }
    }

    private void ImagesCard(Ui<Command> ui)
    {
        Theme theme = ui.Theme;
        using (Card(ui, 6, "Images",
            "PNG, JPEG, GIF, BMP and WebP decoded off the app's thread, or pixels made in code, fitted to their box "
            + "and clipped to its corners. Open a picture of your own to see it fitted."))
        using (ui.Row().Key(1).Gap(28).WrapItems().Begin())
        {
            using (ui.Box().Key(1)
                .Size(420, 250).Center()
                .Radius(Look.CardRadius).Clip().Fill(theme.Hover).Border(1, theme.Border)
                .Begin())
            {
                // The user's own picture is keyed apart from the drawing: a new element, not the same one changed.
                int pictureKey = _ownPicture != null ? 2 : 1;
                ui.Image(Picture).Key(pictureKey).Label(_pictureName ?? "Hills at dusk, painted in code")
                    .FillWidth().FillHeight().Fit((ImageFit)_fit).Radius(Look.CardRadius);
            }
            using (ui.Column().Key(2).Gap(14).Begin())
            {
                using (ui.Segmented().Key(1).Label("Fit").AlignSelf(Align.Start).Begin())
                {
                    for (int i = 0; i < Fits.Length; i++)
                        ui.Segment(_fit == i, new Msg(Act.DrawFit, i), Fits[i]).Key(i + 1);
                }
                ui.Text(FitNote()).Key(2).Wrap().MaxWidth(300).FontSize(Look.Small).TextColor(theme.MutedText);
                using (ui.Row().Key(3).Gap(10).Begin())
                {
                    ui.Button(new Msg(Act.DrawPick), "Open a picture…").Key(1);
                    if (_ownPicture != null)
                        ui.Button(new Msg(Act.DrawOwnClear), "Back to the drawing").Key(2);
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
            using (ui.Row().Key(1).Gap(10).WrapItems().Begin())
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
                ui.Button(new Msg(Act.DrawTurn), "Turn 30°").Key(1);
                ui.Button(new Msg(Act.DrawGrow), grow).Key(2);
                ui.Button(new Msg(Act.DrawNudge), nudge).Key(3);
                ui.Button(new Msg(Act.DrawFade), _fade == 0 ? "Fade" : "Unfade").Key(4);
                ui.Button(new Msg(Act.DrawTransformReset), "Reset").Key(5).Disabled(untouched);
            }
            using (ui.Row().Key(2).Height(240).Gap(16).Begin())
            {
                using (ui.Box().Key(1)
                    .Grow().FillHeight().Center()
                    .Radius(Look.ControlRadius).Fill(theme.Hover).Clip()
                    .OnDoubleClick(new Msg(Act.DrawTransformReset))
                    .Begin())
                using (ui.Column().Key(1)
                    .Size(220, 128).Padding(18).Gap(10)
                    .Radius(Look.CardRadius).Fill(theme.RaisedSurface).Border(1, theme.Border)
                    .Shadow(Dark(ElevationShadows[2], theme))
                    .Transform(Placed()).Opacity(_fade == 1 ? 0.35f : 1).Animate(theme.Spring)
                    .Begin())
                {
                    Element<Command> pressed = _presses switch
                    {
                        0 => ui.Text("Press the button, turned or not."),
                        1 => ui.Text("Pressed once."),
                        _ => ui.Text($"Pressed {_presses} times."),
                    };
                    pressed.Key(1).Wrap().FontSize(Look.Small).Bold();
                    ui.Button(new Msg(Act.DrawPress), "Press me", ButtonKind.Primary).Key(2).AlignSelf(Align.Start);
                }
                using (ui.Column().Key(2)
                    .Width(200).FillHeight().Padding(18).Gap(12).AlignItems(Align.Center).Justify(Justify.Center)
                    .Radius(Look.ControlRadius).Fill(theme.Hover)
                    .Begin())
                {
                    using (ui.Box().Key(1).Role(Role.Decoration)
                        .Size(72, 72).Center()
                        .Radius(22).LinearGradient(theme.Accent, partner, 135).Spin(6)
                        .Begin())
                        ui.Icon(Look.Sparkle).Key(1).Size(34, 34).TextColor(theme.OnAccent);
                    ui.Text("Spun by the compositor, so the app isn't woken for it.").Key(2)
                        .Wrap().TextAlign(TextAlign.Center).FontSize(Look.Small).TextColor(theme.MutedText);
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
        ui.Column().Key(key)
            .Height(150).Padding(14).Justify(Justify.End)
            .Radius(Look.CardRadius).Animate(ui.Theme.Spring);

    private static void SwatchLabel(Ui<Command> ui, string label) =>
        ui.Text(label).Key(1)
            .Padding(8, 4).AlignSelf(Align.Start)
            .FontSize(Look.Small).Bold().Radius(8).Fill(ui.Theme.Surface.WithAlpha(0.85f));

    private static Element<Command> Edge(Ui<Command> ui, int key) =>
        ui.Column().Key(key).Size(150, 72).Padding(12).Justify(Justify.Center).Radius(Look.ControlRadius);

    private static void EdgeLabel(Ui<Command> ui, string label) => ui.Text(label).Key(1).FontSize(Look.Small).Wrap();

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
            return ui.Text($"It couldn't be read: {picture.Error}");
        if (picture.State != ImageState.Ready)
            return ui.Text("Decoding…");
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

    private void UpdateDrawing(UiContext ctx, Msg msg)
    {
        switch (msg.Action)
        {
            case Act.DrawLift:
                _lifted = !_lifted;
                break;
            case Act.DrawLine:
                _line = msg.Id;
                break;
            case Act.DrawIcon:
                _icon = msg.Id;
                break;
            case Act.DrawFit:
                _fit = msg.Id;
                break;
            case Act.DrawPick:
                var dialog = new FileDialog
                {
                    Kind = FileDialogKind.Open,
                    Title = "Open a picture",
                    Filters = PictureFilters,
                };
                ShowFileDialog(ctx, dialog, new Msg(Act.DrawPicked));
                break;
            case Act.DrawPicked:
                FileDialogResult answer = FileDialogAnswer;
                if (answer.Cancelled || answer.Error != null || answer.Paths.Length == 0)
                    break;
                _ownPicture?.Dispose();
                _ownPicture = ImageSource.Load(answer.Paths[0]);
                _pictureName = Path.GetFileName(answer.Paths[0]);
                break;
            case Act.DrawOwnClear:
                _ownPicture?.Dispose();
                _ownPicture = null;
                _pictureName = null;
                break;
            case Act.DrawTurn:
                _turns++;
                break;
            case Act.DrawGrow:
                _scaleStep = (_scaleStep + 1) % 3;
                break;
            case Act.DrawNudge:
                _nudge = (_nudge + 1) % 3;
                break;
            case Act.DrawFade:
                _fade = 1 - _fade;
                break;
            case Act.DrawTransformReset:
                _turns = 0;
                _scaleStep = 0;
                _nudge = 0;
                _fade = 0;
                break;
            case Act.DrawPress:
                _presses++;
                break;
        }
    }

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
