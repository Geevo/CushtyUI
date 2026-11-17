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
    private static readonly FileFilter[] PictureFilters = [new("Pictures", "png;jpg;jpeg;webp;bmp;gif;tga;qoi"), new("Every file", "*")];

    // Two circles filled even-odd: the inner one cuts a hole.
    private static readonly VectorPath Ring = VectorPath.Parse("M12 2a10 10 0 1 1 0 20 10 10 0 0 1 0-20zM12 7a5 5 0 1 0 0 10 5 5 0 0 0 0-10z", fill: FillRule.EvenOdd);

    // Built with PathBuilder, not parsed: a rounded square with a circle cut out of its corner.
    private static readonly VectorPath Badge = new PathBuilder().Rect(3, 5, 14, 14, 3.5f).Circle(18, 6, 4).Build(24, FillRule.EvenOdd);

    private static readonly (string Name, VectorPath Path)[] Icons =
    [
        ("Home", Look.Home), ("Search", Look.Search), ("Mail", Look.Mail), ("Inbox", Look.Inbox), ("Folder", Look.Folder),
        ("Document", Look.Doc), ("Pen", Look.Pen), ("Copy", Look.Copy), ("Trash", Look.Trash), ("Link", Look.Link),
        ("Open", Look.Open), ("Undo", Look.Undo), ("Redo", Look.Redo), ("Check", Look.Check), ("Plus", Look.Plus),
        ("Heart", Look.Heart), ("Star", Look.Star), ("Bolt", Look.Bolt), ("Eye", Look.Eye), ("Palette", Look.Palette),
        ("Sliders", Look.Sliders), ("Chip", Look.Chip), ("Wave", Look.Wave), ("Drop", Look.Drop),
        ("Sparkle, filled", Look.Sparkle), ("Ring, even-odd", Ring), ("Badge, built in code", Badge),
    ];

    private bool _lifted;
    private readonly SliderState _angle = new(0, 360, 135, step: 1);
    private readonly SliderState _corner = new(0, 60, 18, step: 1);
    private int _line, _fit = 1, _icon;
    private ImageSource? _picture, _ownPicture;
    private string? _pictureName;
    private int _turns, _scaleStep, _nudge, _fade, _presses;

    private ImageSource Picture => _ownPicture ?? (_picture ??= PaintHills());

    private void DrawingPage(Ui<Msg> ui)
    {
        Theme t = ui.Theme;
        ColorF partner = Look.Partner(_accent);
        Header(ui, "COMPONENTS", "Drawing",
            "Shadows, gradients, borders, corners, icons and images, all drawn on the GPU. Each one animates with the element's spring, so a change of shadow, corner or turn moves rather than jumps.");

        using (Card(ui, 2, "Shadows", "Offset, blur, spread and colour, as CSS's box-shadow, following the corners. Press the last card to raise it."))
        using (ui.Row().Key(1).Gap(20).WrapItems(balance: true).Padding(new Edges(4, 4, 4, 24)).Begin())
        {
            for (int i = 0; i < Elevations.Length; i++)
                using (ui.Column().Key(i + 1).Size(132, 96).Padding(14).Radius(14).Fill(t.RaisedSurface).Shadow(Dark(ElevationShadows[i], t))
                    .Justify(Justify.End).Begin())
                    ui.Text(Elevations[i]).Key(1).FontSize(Look.Small).Bold();
            using (ui.Column().Key(5).Size(132, 96).Padding(14).Radius(14).Fill(t.RaisedSurface)
                .Shadow(Dark(ElevationShadows[_lifted ? 3 : 0], t)).Translate(0, _lifted ? -8 : 0).Animate(t.Spring)
                .Justify(Justify.SpaceBetween).OnClick(new Msg(Act.DrawLift)).Role(Role.Switch, _lifted).Label("Raise the card").Begin())
            {
                ui.Icon(Look.Bolt).Key(1).Size(18, 18).TextColor(t.AccentText).Role(Role.Decoration);
                ui.Text(_lifted ? "Press to lower" : "Press to raise").Key(2).FontSize(Look.Small).Bold().Role(Role.Decoration);
            }
            using (ui.Column().Key(6).Size(132, 96).Padding(14).Radius(14).LinearGradient(t.Accent.ReadableOn(t.OnAccent), partner.ReadableOn(t.OnAccent), 135)
                .Shadow(0, 12, 28, t.Accent.WithAlpha(0.45f)).Justify(Justify.End).Begin())
                ui.Text("A coloured glow").Key(1).FontSize(Look.Small).Bold().TextColor(t.OnAccent);
            using (ui.Column().Key(7).Size(132, 96).Padding(14).Radius(14).Fill(t.RaisedSurface)
                .Shadow(0, 0, 0, t.Accent.WithAlpha(0.5f), spread: 4).Justify(Justify.End).Begin())
                ui.Text("Spread, no blur: a ring").Key(1).FontSize(Look.Small).Bold().Wrap();
        }

        using (Card(ui, 3, "Gradients", "Linear at any angle, and radial from the centre to the nearest side or out to the corners. Drag to turn the linear one."))
        {
            using (ui.Row().Key(1).Gap(16).AlignItems(Align.Center).Begin())
            {
                ui.Slider(_angle, new Msg(Act.DrawAngle)).Key(1).Width(320).Label("Angle");
                ui.Text($"{_angle.Value:0}°").Key(2).FontSize(Look.Small).TextColor(t.MutedText);
            }
            using (ui.Grid().Key(2).Columns(3).Gap(16).Begin())
            {
                using (Swatch(ui, 1).LinearGradient(t.Accent, partner, _angle.Value).Begin()) SwatchLabel(ui, "Linear");
                using (Swatch(ui, 2).RadialGradient(partner, t.Accent.WithAlpha(0.15f)).Begin()) SwatchLabel(ui, "Radial, to the nearest side");
                using (Swatch(ui, 3).RadialGradient(t.Accent, partner.WithAlpha(0.1f), toEdges: true).Begin()) SwatchLabel(ui, "Radial, to the corners");
            }
        }

        using (Card(ui, 4, "Borders and corners", "A width for each side, solid, dashed or dotted, around any radius. Drag the radius from a square to a circle."))
        {
            using (ui.Row().Key(1).Gap(16).WrapItems(balance: true).Begin())
            {
                using (Edge(ui, 1).Border(1, t.FieldBorder).Begin()) EdgeLabel(ui, "1 px all round");
                using (Edge(ui, 2).Border(2, t.Accent).BorderLine(BorderLine.Dashed).Begin()) EdgeLabel(ui, "2 px dashed");
                using (Edge(ui, 3).Border(3, t.Accent).BorderLine(BorderLine.Dotted).Begin()) EdgeLabel(ui, "3 px dotted");
                using (Edge(ui, 4).Border(new Edges(0, 0, 0, 2), t.Accent).Radius(0).Begin()) EdgeLabel(ui, "Along the bottom");
                using (Edge(ui, 5).Border(new Edges(4, 0, 0, 0), t.Accent).Begin()) EdgeLabel(ui, "A bar at the start");
                using (Edge(ui, 6).Border(new Edges(0, 6, 0, 6), partner).Radius(4).Begin()) EdgeLabel(ui, "Thick top and bottom");
            }
            using (ui.Row().Key(2).Gap(32).AlignItems(Align.Center).WrapItems().Begin())
            {
                ui.Box().Key(1).Size(120, 120).Radius(_corner.Value).Fill(t.Accent.WithAlpha(t.IsDark ? 0.16f : 0.10f))
                    .Border(3, t.Accent).BorderLine((BorderLine)_line).Animate(t.Spring).Role(Role.Image)
                    .Label(CornerLabel((int)MathF.Round(_corner.Value)));
                using (ui.Column().Key(2).Gap(14).Begin())
                {
                    using (ui.Row().Key(1).Gap(16).AlignItems(Align.Center).Begin())
                    {
                        ui.Slider(_corner, new Msg(Act.DrawCorner)).Key(1).Width(240).Label("Corner radius");
                        (_corner.Value >= 60 ? ui.Text("60 px: a circle") : ui.Text($"{_corner.Value:0} px")).Key(2).FontSize(Look.Small).TextColor(t.MutedText);
                    }
                    using (ui.Segmented().Key(2).Label("Line").AlignSelf(Align.Start).Begin())
                        for (int i = 0; i < Lines.Length; i++)
                            ui.Segment(_line == i, new Msg(Act.DrawLine, i), Lines[i]).Key(i + 1);
                }
            }
        }

        using (Card(ui, 5, "Icons and SVG paths", "SVG path data, parsed or built in code with PathBuilder. Strokes have widths, caps and joins; fills are non-zero or even-odd. An icon takes the text colour, so it follows the theme and the accent."))
        using (ui.Row().Key(1).Gap(28).WrapItems().Begin())
        {
            using (ui.Grid().Key(1).Columns(9).Gap(6).Role(Role.RadioGroup).Label("Icons").Begin())
                for (int i = 0; i < Icons.Length; i++)
                {
                    bool on = i == _icon;
                    using (ui.Box().Key(i + 1).Size(44, 44).Radius(Look.ControlRadius).Center()
                        .Fill(on ? t.Accent.WithAlpha(t.IsDark ? 0.22f : 0.12f) : ColorF.Transparent).HoverFill(on ? t.Accent.WithAlpha(t.IsDark ? 0.22f : 0.12f) : t.Hover)
                        .OnClick(new Msg(Act.DrawIcon, i)).Role(Role.RadioButton, on).Label(Icons[i].Name).Tooltip(Icons[i].Name).Begin())
                        ui.Icon(Icons[i].Path).Key(1).Size(22, 22).TextColor(on ? t.AccentText : t.Text).Role(Role.Decoration);
                }
            using (ui.Column().Key(2).Gap(14).Begin())
            {
                ui.Text(Icons[_icon].Name).Key(1).FontSize(Look.Heading).Bold();
                using (ui.Row().Key(2).Gap(18).AlignItems(Align.End).Role(Role.Decoration).Begin())
                {
                    ui.Icon(Icons[_icon].Path).Key(1).Size(16, 16);
                    ui.Icon(Icons[_icon].Path).Key(2).Size(24, 24);
                    ui.Icon(Icons[_icon].Path).Key(3).Size(48, 48).TextColor(t.AccentText);
                    using (ui.Box().Key(4).Size(72, 72).Radius(20).LinearGradient(t.Accent, partner, 135).Center()
                        .Shadow(0, 8, 20, t.Accent.WithAlpha(0.35f)).Begin())
                        ui.Icon(Icons[_icon].Path).Key(1).Size(40, 40).TextColor(t.OnAccent);
                }
                ui.Text("16, 24 and 48 px, then on the accent. Each is drawn at its size, not scaled from a bitmap.")
                    .Key(3).FontSize(Look.Small).TextColor(t.MutedText).Wrap().MaxWidth(300);
            }
        }

        using (Card(ui, 6, "Images", "PNG, JPEG, GIF, BMP and WebP decoded off the app's thread, or pixels made in code, fitted to their box and clipped to its corners. Open a picture of your own to see it fitted."))
        using (ui.Row().Key(1).Gap(28).WrapItems().Begin())
        {
            using (ui.Box().Key(1).Size(420, 250).Radius(Look.CardRadius).Clip().Fill(t.Hover).Border(1, t.Border).Center().Begin())
                ui.Image(Picture).Key(_ownPicture != null ? 2 : 1).FillWidth().FillHeight().Fit((ImageFit)_fit).Radius(Look.CardRadius)
                    .Label(_pictureName ?? "Hills at dusk, painted in code");
            using (ui.Column().Key(2).Gap(14).Begin())
            {
                using (ui.Segmented().Key(1).Label("Fit").AlignSelf(Align.Start).Begin())
                    for (int i = 0; i < Fits.Length; i++)
                        ui.Segment(_fit == i, new Msg(Act.DrawFit, i), Fits[i]).Key(i + 1);
                ui.Text(FitNote()).Key(2).FontSize(Look.Small).TextColor(t.MutedText).Wrap().MaxWidth(300);
                using (ui.Row().Key(3).Gap(10).Begin())
                {
                    ui.Button(new Msg(Act.DrawPick), "Open a picture…").Key(1);
                    if (_ownPicture != null) ui.Button(new Msg(Act.DrawOwnClear), "Back to the drawing").Key(2);
                }
                PictureNote(ui).Key(4).FontSize(Look.Small).TextColor(Picture.State == ImageState.Failed ? t.Error : t.MutedText)
                    .Wrap().MaxWidth(300);
            }
        }

        using (Card(ui, 7, "Transforms and opacity", "Move, scale, turn and fade an element after layout: what is in it goes too, and still takes clicks where it is drawn. Double-click the stage to put it back."))
        {
            using (ui.Row().Key(1).Gap(10).WrapItems().Begin())
            {
                ui.Button(new Msg(Act.DrawTurn), "Turn 30°").Key(1);
                ui.Button(new Msg(Act.DrawGrow), _scaleStep == 0 ? "Grow" : _scaleStep == 1 ? "Shrink" : "Full size").Key(2);
                ui.Button(new Msg(Act.DrawNudge), _nudge == 0 ? "Move right" : _nudge == 1 ? "Move left" : "Back to the middle").Key(3);
                ui.Button(new Msg(Act.DrawFade), _fade == 0 ? "Fade" : "Unfade").Key(4);
                ui.Button(new Msg(Act.DrawTransformReset), "Reset").Key(5).Disabled(_turns == 0 && _scaleStep == 0 && _nudge == 0 && _fade == 0);
            }
            using (ui.Row().Key(2).Height(240).Gap(16).Begin())
            {
                using (ui.Box().Key(1).Grow().FillHeight().Radius(Look.ControlRadius).Fill(t.Hover).Clip().Center()
                    .OnDoubleClick(new Msg(Act.DrawTransformReset)).Begin())
                using (ui.Column().Key(1).Size(220, 128).Padding(18).Gap(10).Radius(Look.CardRadius).Fill(t.RaisedSurface).Border(1, t.Border)
                    .Shadow(Dark(ElevationShadows[2], t)).Transform(Placed())
                    .Opacity(_fade == 1 ? 0.35f : 1).Animate(t.Spring).Begin())
                {
                    (_presses == 0 ? ui.Text("Press the button, turned or not.") : _presses == 1 ? ui.Text("Pressed once.") : ui.Text($"Pressed {_presses} times."))
                        .Key(1).FontSize(Look.Small).Bold().Wrap();
                    ui.Button(new Msg(Act.DrawPress), "Press me", ButtonKind.Primary).Key(2).AlignSelf(Align.Start);
                }
                using (ui.Column().Key(2).Width(200).FillHeight().Padding(18).Gap(12).Radius(Look.ControlRadius).Fill(t.Hover).AlignItems(Align.Center).Justify(Justify.Center).Begin())
                {
                    using (ui.Box().Key(1).Size(72, 72).Radius(22).LinearGradient(t.Accent, partner, 135).Center().Spin(6).Role(Role.Decoration).Begin())
                        ui.Icon(Look.Sparkle).Key(1).Size(34, 34).TextColor(t.OnAccent);
                    ui.Text("Spun by the compositor, so the app isn't woken for it.").Key(2).FontSize(Look.Small).TextColor(t.MutedText)
                        .Wrap().TextAlign(TextAlign.Center);
                }
            }
        }
    }

    // Where the buttons have put the card: turned, scaled and moved, in one transform.
    private Transform2D Placed()
    {
        float scale = _scaleStep == 1 ? 1.25f : _scaleStep == 2 ? 0.75f : 1;
        return new Transform2D(_nudge == 1 ? 140 : _nudge == 2 ? -140 : 0, 0, scale, scale, _turns * 30);
    }

    // In dark mode shadows need more weight to show against the dark surface.
    private static BoxShadow Dark(in BoxShadow s, Theme t) =>
        t.IsDark ? s with { Color = s.Color.WithAlpha(MathF.Min(1, s.Color.A * 2.6f)) } : s;

    private static Element<Msg> Swatch(Ui<Msg> ui, int key) =>
        ui.Column().Key(key).Height(150).Radius(Look.CardRadius).Padding(14).Justify(Justify.End).Animate(ui.Theme.Spring);

    private static void SwatchLabel(Ui<Msg> ui, string label) =>
        ui.Text(label).Key(1).FontSize(Look.Small).Bold().Padding(8, 4).Radius(8).Fill(ui.Theme.Surface.WithAlpha(0.85f)).AlignSelf(Align.Start);

    private static Element<Msg> Edge(Ui<Msg> ui, int key) =>
        ui.Column().Key(key).Size(150, 72).Radius(Look.ControlRadius).Padding(12).Justify(Justify.Center);

    private static void EdgeLabel(Ui<Msg> ui, string label) => ui.Text(label).Key(1).FontSize(Look.Small).Wrap();

    private string FitNote() => _fit switch
    {
        0 => "Contain: as large as fits, all of it in view.",
        1 => "Cover: fills the box, cropping what overflows.",
        2 => "Fill: stretched to the box's shape.",
        _ => "None: its own size, centred.",
    };

    // Written straight into the text, so a render builds no string.
    private Element<Msg> PictureNote(Ui<Msg> ui)
    {
        ImageSource p = Picture;
        if (p.State == ImageState.Failed) return ui.Text($"It couldn't be read: {p.Error}");
        if (p.State != ImageState.Ready) return ui.Text("Decoding…");
        if (_ownPicture == null) return ui.Text($"Hills at dusk, painted pixel by pixel in code: {p.PixelWidth}\u00a0×\u00a0{p.PixelHeight}\u00a0px at twice the density.");
        return ui.Text($"{_pictureName}, {p.PixelWidth}\u00a0×\u00a0{p.PixelHeight}\u00a0px.");
    }

    private readonly string?[] _cornerLabels = new string?[61];

    private string CornerLabel(int r) => _cornerLabels[r] ??= $"A box with {r} px corners";

    private void UpdateDrawing(UiContext ctx, Msg msg)
    {
        switch (msg.Action)
        {
            case Act.DrawLift: _lifted = !_lifted; break;
            case Act.DrawLine: _line = msg.Id; break;
            case Act.DrawIcon: _icon = msg.Id; break;
            case Act.DrawFit: _fit = msg.Id; break;
            case Act.DrawPick:
                ShowFileDialog(ctx, new FileDialog { Kind = FileDialogKind.Open, Title = "Open a picture", Filters = PictureFilters }, new Msg(Act.DrawPicked));
                break;
            case Act.DrawPicked:
                FileDialogResult answer = FileDialogAnswer;
                if (answer.Cancelled || answer.Error != null || answer.Paths.Length == 0) break;
                _ownPicture?.Dispose();
                _ownPicture = ImageSource.Load(answer.Paths[0]);
                _pictureName = Path.GetFileName(answer.Paths[0]);
                break;
            case Act.DrawOwnClear:
                _ownPicture?.Dispose();
                _ownPicture = null;
                _pictureName = null;
                break;
            case Act.DrawTurn: _turns++; break;
            case Act.DrawGrow: _scaleStep = (_scaleStep + 1) % 3; break;
            case Act.DrawNudge: _nudge = (_nudge + 1) % 3; break;
            case Act.DrawFade: _fade = 1 - _fade; break;
            case Act.DrawTransformReset: _turns = 0; _scaleStep = 0; _nudge = 0; _fade = 0; break;
            case Act.DrawPress: _presses++; break;
        }
    }

    // Hills at dusk, painted into pixels: a sky, a low sun with a glow, three ridges, each a gradient, and stars.
    private static ImageSource PaintHills()
    {
        const int W = 640, H = 400;
        var px = new byte[W * H * 4];
        Span<float> ridge = stackalloc float[3];
        for (int y = 0; y < H; y++)
            for (int x = 0; x < W; x++)
            {
                float v = y / (float)(H - 1);
                (float r, float g, float b) = v < 0.55f ? Mix(0x2a1b5c, 0xc2508a, v / 0.55f) : Mix(0xc2508a, 0xffb36b, (v - 0.55f) / 0.45f);
                float d = MathF.Sqrt((x - 420f) * (x - 420f) + (y - 250f) * (y - 250f));
                (r, g, b) = Over((r, g, b), Rgb(0xffd27a), 0.85f * Math.Clamp(1 - d / 120f, 0, 1) * Math.Clamp(1 - d / 120f, 0, 1));
                (r, g, b) = Over((r, g, b), Rgb(0xfff1c9), Math.Clamp(46.5f - d, 0, 1));
                foreach ((float sx, float sy, float sr) in Stars)
                {
                    float sd = MathF.Sqrt((x - sx) * (x - sx) + (y - sy) * (y - sy));
                    (r, g, b) = Over((r, g, b), (1, 1, 1), 0.8f * Math.Clamp(sr + 0.5f - sd, 0, 1));
                }
                float t = x / (float)W;
                ridge[0] = 252 - 22 * MathF.Sin(t * 7.1f + 0.6f) - 12 * MathF.Sin(t * 15.3f + 2);
                ridge[1] = 296 - 16 * MathF.Sin(t * 9.4f + 2.2f) - 7 * MathF.Sin(t * 21f);
                ridge[2] = 340 - 14 * MathF.Sin(t * 5.2f + 4.1f) - 5 * MathF.Sin(t * 17.7f + 1);
                for (int i = 0; i < 3; i++)
                {
                    float k = (y - ridge[i]) / (H - ridge[i]);
                    (float, float, float) fill = i switch
                    {
                        0 => Mix(0x8a4f9e, 0x5b3a86, k),
                        1 => Mix(0x4b2f78, 0x2e2058, k),
                        _ => Mix(0x22194a, 0x120d2c, k),
                    };
                    (r, g, b) = Over((r, g, b), fill, Math.Clamp(y + 0.5f - ridge[i], 0, 1));
                }
                int o = (y * W + x) * 4;
                (px[o], px[o + 1], px[o + 2], px[o + 3]) = ((byte)(r * 255 + 0.5f), (byte)(g * 255 + 0.5f), (byte)(b * 255 + 0.5f), 255);
            }
        return ImageSource.FromPixels(W, H, px, density: 2);
    }

    private static readonly (float X, float Y, float R)[] Stars = [(80, 60, 1.6f), (150, 35, 1.2f), (230, 80, 1.4f), (560, 50, 1.5f), (600, 110, 1.1f), (330, 40, 1f)];

    private static (float, float, float) Rgb(int c) => (((c >> 16) & 255) / 255f, ((c >> 8) & 255) / 255f, (c & 255) / 255f);

    private static (float, float, float) Mix(int from, int to, float k)
    {
        k = Math.Clamp(k, 0, 1);
        var (a, b) = (Rgb(from), Rgb(to));
        return (a.Item1 + (b.Item1 - a.Item1) * k, a.Item2 + (b.Item2 - a.Item2) * k, a.Item3 + (b.Item3 - a.Item3) * k);
    }

    private static (float, float, float) Over((float, float, float) under, (float, float, float) over, float alpha) =>
        (under.Item1 + (over.Item1 - under.Item1) * alpha, under.Item2 + (over.Item2 - under.Item2) * alpha, under.Item3 + (over.Item3 - under.Item3) * alpha);
}
