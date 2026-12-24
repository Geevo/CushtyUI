// Glass: real controls made of glass over a painted landscape, dusk in the dark theme and morning in the light. A
// toolbar with tabs and the look's picker, a now-playing card, a menu, the card that changes the glass (its blur and
// bend, or solid), notifications that stack newest first and go when clicked, and a cluster whose buttons run out of
// the round one as one liquid shape.

using GpuCs;
using GpuCs.Imaging;
using GpuCs.Motion;
using GpuCs.Text;
using GpuCs.UI;

public sealed partial class GlassPage(GalleryApp app) : GalleryView
{
    private static readonly string[] TabNames = ["Listen now", "Browse", "Library"];
    private static readonly string[] Looks = ["Liquid", "Frosted", "Clear"];
    private static readonly string[] TabLooks = ["Underline", "Droplet"];
    private static readonly string[] Notes =
        ["Added to your queue", "Lyrics follow along", "Synced 12 songs", "Back online", "Added to Loved songs"];
    private static readonly string[] ClusterNames = ["Love", "Lyrics", "Queue"];
    // The note each cluster button sends, an index in Notes.
    private static readonly int[] ClusterNote = [4, 1, 0];
    private static readonly VectorPath[] ClusterIcons = [Look.Heart, Look.Bubble, Look.List];
    private static readonly VectorPath PlayIcon =
        VectorPath.Parse("M8 5.5v13a1 1 0 0 0 1.5.86l10.6-6.5a1 1 0 0 0 0-1.72L9.5 4.64A1 1 0 0 0 8 5.5z");
    private static readonly VectorPath PauseIcon = VectorPath.Parse("M7 5h3.5v14H7zM13.5 5H17v14h-3.5z");
    private static readonly string[] MenuNames = ["Love this song", "Show lyrics", "Add to queue"];
    // The glass's distance from the picture's edge, the tab bar's height, and where what hangs under the bar starts.
    private const float Edge = 20;
    private const float BarHeight = 56;
    private const float UnderBar = Edge + BarHeight + Edge;

    private readonly GalleryApp _app = app;
    private int _tab;
    private int _look;
    private int _nextNote;
    private bool _solid;
    private bool _droplet;
    private ImageSource? _dusk;
    private ImageSource? _morning;
    private bool _cluster;
    private bool _playing;
    private readonly SliderState _blur = new(0, 30, Theme.Dark.Glass.Blur, step: 1);
    private readonly SliderState _bend = new(0, 60, Theme.Dark.Glass.Depth, step: 1);
    private readonly SliderState _volume = new(0, 100, 60, step: 1);
    private readonly List<int> _notes = new(8);

    // The Gallery's own glass is its sidebar's, thick and dark; the page shows the framework's.
    private static GlassStyle Liquid(Theme theme) =>
        theme.IsDark ? Theme.Dark.Glass : Theme.Light.Glass;

    private static GlassStyle LookOf(in GlassStyle theme, int look) => look switch
    {
        1 => theme.Frosted(),
        2 => theme.Clear(),
        _ => theme,
    };

    protected override void Render()
    {
        Header(
            "SHOWCASE",
            "Glass",
            "Real controls made of glass over a painted landscape. Pick a look in the toolbar, change its blur " +
            "and bend, hold the volume's knob, run the cluster's buttons out of the round one, and send a " +
            "notification.");

        GlassStyle look = LookOf(Liquid(Colors), _look) with { Blur = _blur.Value, Depth = _bend.Value };
        ImageSource picture = Colors.IsDark ? (_dusk ??= PaintHills(Dusk)) : (_morning ??= PaintHills(Morning));
        using (Column(role: Role.Group, label: "Player")
            .Height(640).FillWidth()
            .Radius(Look.CardRadius).Border(1, Colors.Border).Clip())
        {
            Image(picture).Decorative()
                .FillWidth().FillHeight().Absolute(0, 0).Fit(ImageFit.Cover);

            // Each piece of glass is pinned on its own, so the picture between them is the picture.
            using (Row().FillWidth().Pad(Edge).Pin(Align.Start, Align.Start))
            using (Row()
                .Height(BarHeight).Grow().PadX(20).Gap(16).ItemsCenter()
                .Radius(BarHeight / 2).Glass(look))
            {
                Text("Halcyon").FontSize(Look.Heading + 2).Bold();
                TabLook tabLook = _droplet ? TabLook.Droplet : TabLook.Underline;
                using (Tabs(tabLook, label: "Sections").Grow())
                {
                    for (int i = 0; i < TabNames.Length; i++)
                    {
                        Tab(TabNames[i], i == _tab, PickTabCommand(i), id: i + 1);
                    }
                }

                // On glass a segmented control's selection is a droplet.
                using (Segmented(label: "Look").Width(230))
                {
                    for (int i = 0; i < Looks.Length; i++)
                    {
                        Segment(Looks[i], i == _look, PickLookCommand(i), id: i + 1).Share();
                    }
                }
            }

            // The cluster's box reaches up behind the notifications, so it comes first: what is made later is on
            // top, and a click on a notification is the notification's.
            ClusterButtons(look);

            using (Column().Width(300).Gap(14).Pin(Align.Start, Align.Start, Edge, UnderBar))
            {
                NowPlaying(look);
                SongMenu(look);
            }

            using (Column().Width(280).Gap(14).Pin(Align.End, Align.Start, -Edge, UnderBar))
            {
                Settings(look);
                Notifications(look);
            }
        }
    }

    // What the glass is made of.
    private void Settings(in GlassStyle look)
    {
        using (Column().FillWidth().Pad(18).Gap(10).Radius(22).Glass(look))
        {
            Text("Glass").FontSize(Look.Lead + 1).Bold();
            Switch("Reduce transparency", _solid, ToggleSolidCommand);
            // On glass a segmented control's selection is a droplet.
            using (Segmented(label: "Tabs").FillWidth())
            {
                for (int i = 0; i < TabLooks.Length; i++)
                {
                    bool selected = _droplet == (i == 1);
                    Segment(TabLooks[i], selected, PickTabLookCommand(i), id: i + 1).Share();
                }
            }

            LookSlider(4, "Blur", _blur);
            LookSlider(5, "Bend", _bend);
            Button("Notify", NotifyCommand(0), ButtonKind.Primary).Radius(16);
        }
    }

    // Notifications, newest on top.
    private void Notifications(in GlassStyle look)
    {
        using (Column(role: Role.List, label: "Notifications")
            .FillWidth().Gap(10)
            .Animate(Colors.Spring))
        {
            for (int i = _notes.Count - 1; i >= 0; i--)
            {
                int id = _notes[i];
                string note = Notes[id % Notes.Length];
                using (Column(id: id + 1, role: Role.Button, label: note)
                    .FillWidth().PadX(14).PadY(10).Gap(2)
                    .Radius(18)
                    .Tooltip("Click to dismiss")
                    .Glass(look)
                    .Animate(Colors.Spring)
                    .Transition(Transition.Slide(TransitionEdge.End))
                    .HoverFill(Colors.Hover)
                    .OnClick(DismissCommand(id)))
                {
                    Text(note).Decorative().Bold().Wrap();
                    Text("Just now").Decorative().Caption();
                }
            }
        }
    }

    // What is playing: its name, how far in it is, and the volume, whose knob is a droplet while held.
    private void NowPlaying(in GlassStyle look)
    {
        using (Column(role: Role.Group, label: "Now playing")
            .FillWidth().Pad(20).Gap(10)
            .Radius(26).Glass(look))
        {
            Text("Now playing").Small().Bold();
            Text("Glass Hours").FontSize(Look.Heading + 6).Bold();
            Text("The Refractions").Small();
            Progress(0.42f, label: "Position");
            using (Row().Gap(12).ItemsCenter())
            {
                string play = _playing ? "Pause" : "Play";
                Button(play, TogglePlayingCommand, ButtonKind.Primary).PadX(18).PadY(8).Radius(18);
                Slider(_volume, label: "Volume").Grow();
            }
        }
    }

    // A menu of glass: each row sends its notification.
    private void SongMenu(in GlassStyle look)
    {
        using (Column(role: Role.Group, label: "Song")
            .Width(220).Pad(6).Gap(2)
            .Radius(16).Glass(look))
        {
            for (int i = 0; i < MenuNames.Length; i++)
            {
                using (Row(id: i + 1, role: Role.Button, label: MenuNames[i])
                    .FillWidth().PadX(12).PadY(9).Gap(12).ItemsCenter()
                    .Radius(10).HoverFill(Colors.Hover).PressedFill(Colors.Pressed)
                    .OnClick(NotifyCommand(ClusterNote[i] + 1)))
                {
                    Icon(ClusterIcons[i]).Decorative().Size(18).TextColor(Colors.Text);
                    Text(MenuNames[i]).Decorative();
                }
            }
        }
    }

    // A liquid cluster: three buttons slide out of the round one and run back into it.
    private void ClusterButtons(in GlassStyle look)
    {
        // The round button's centre in the cluster's 260 by 300 box, and how far out the others go.
        const float CentreX = 200;
        const float CentreY = 240;
        const float Reach = 96;
        using (Container cluster = Column().Width(260).Height(300)
            .Pin(Align.End, Align.End)
            .Liquid(30))
        {
            if (!_solid)
            {
                cluster.Glass(look);
            }

            ColorF buttonFill = _solid ? Colors.RaisedSurface : look.Tint;
            // Under the pointer the glass lightens, more so pressed: a veil of white over it, which is the light
            // theme's tint made thicker and the dark theme's text colour laid thin, its own tint being too thin a
            // dark veil for thinning it to show.
            ColorF veil = Colors.IsDark ? Colors.Text : look.Tint;
            float veilAlpha = Colors.IsDark ? 0 : look.Tint.A;
            ColorF glassHover = veil with { A = MathF.Min(1, veilAlpha + 0.22f) };
            ColorF glassPressed = veil with { A = MathF.Min(1, veilAlpha + 0.36f) };
            ColorF buttonHover = _solid ? Colors.Hover : glassHover;
            ColorF buttonPressed = _solid ? Colors.Pressed : glassPressed;
            for (int i = 0; i < ClusterNames.Length; i++)
            {
                double angle = Math.PI * (0.5 + (0.25 * i)); // up, up-left, left
                float reach = _cluster ? Reach : 0;
                // A button is 48 px, so its corner is 24 px up and to the left of its centre.
                float x = CentreX - 24 + (reach * (float)Math.Cos(angle));
                float y = CentreY - 24 - (reach * (float)Math.Sin(angle));
                SpringSpec spring = new(0.5 + (0.08 * i), 0.15);
                // Folded into the round button they fade out: their icons would show through its glass, and a
                // liquid shape's fill is its members' fills mixed, so they would water down the round button's
                // hover. Gone, they are no part of the shape.
                using (Column(id: i + 1, role: Role.Button)
                    .Size(48).Center().Absolute(x, y)
                    .Fill(buttonFill).HoverFill(buttonHover).PressedFill(buttonPressed).Radius(24)
                    .Opacity(_cluster ? 1 : 0).Animate(spring)
                    .Tooltip(ClusterNames[i]).OnClick(NotifyCommand(ClusterNote[i] + 1)).Disabled(!_cluster))
                {
                    Icon(ClusterIcons[i]).Decorative().Size(20).TextColor(Colors.Text);
                }
            }

            string name = _cluster ? "Close" : "More";
            ColorF mainFill = _solid ? Colors.Accent : look.Tint;
            ColorF mainHover = _solid ? Colors.Accent : buttonHover;
            ColorF mainPressed = _solid ? Colors.Accent : buttonPressed;
            ColorF mainText = _solid ? Colors.OnAccent : Colors.Text;
            using (Column(role: Role.Button)
                .Size(64).Center().Absolute(CentreX - 32, CentreY - 32)
                .Fill(mainFill).HoverFill(mainHover).PressedFill(mainPressed).Radius(32)
                .Tooltip(name).OnClick(ToggleClusterCommand))
            {
                Text(_cluster ? "×" : "+").Decorative().FontSize(26).TextColor(mainText);
            }
        }
    }

    private void LookSlider(int key, string label, SliderState state)
    {
        using (Row(id: key).Gap(10).ItemsCenter())
        {
            Text(label, id: "label").Width(44 * TextScale).Small();
            Slider(state).Grow().LabelledBy("label");
            Text($"{state.Value:F0}").Width(26 * TextScale).Small().TextAlign(TextAlign.End);
        }
    }

    // A landscape's colours, 0xRRGGBB: the sky from its top through its middle to the horizon, the sun's glow and
    // disc, each of three ridges from its crest to the picture's foot, and how bright the stars are.
    private readonly record struct Palette(
        int SkyTop, int SkyMiddle, int Horizon, int Glow, int Sun,
        int FarCrest, int FarFoot, int MidCrest, int MidFoot, int NearCrest, int NearFoot, float Stars);

    private static readonly Palette Dusk = new(
        0x2a1b5c, 0xc2508a, 0xffb36b, 0xffa862, 0xffc27c,
        0x8a4f9e, 0x5b3a86, 0x4b2f78, 0x2e2058, 0x22194a, 0x120d2c, 0.8f);

    private static readonly Palette Morning = new(
        0x6fa8e8, 0xb9d8f2, 0xffe3bd, 0xfff0c2, 0xfffdf2,
        0x9cc0cf, 0x7aa6b8, 0x5b8ea0, 0x3f7386, 0x2c5b6c, 0x173c4a, 0f);

    private static readonly (float X, float Y, float Radius)[] Stars =
    [
        (80, 60, 1.6f), (150, 35, 1.2f), (230, 80, 1.4f), (560, 50, 1.5f), (600, 110, 1.1f), (330, 40, 1f),
        (470, 90, 1.2f), (40, 130, 1f), (280, 150, 1.1f),
    ];

    private const int HillsDetail = 2;
    private const int HillsWidth = 640 * HillsDetail;
    private const int HillsHeight = 400 * HillsDetail;

    // Painted when first drawn, so the page described for the sidebar's search doesn't paint it.
    private static ImageSource PaintHills(Palette palette) =>
        ImageSource.Paint(HillsWidth, HillsHeight, () => HillPixels(palette), density: 2 * HillsDetail);

    // Hills under a low sun, painted into pixels: a sky, the sun with its glow, three ridges and the stars. Laid out
    // on a 640 by 400 picture and painted at twice that, so it stays sharp filling the page.
    private static byte[] HillPixels(Palette palette)
    {
        const int Detail = HillsDetail;
        const int Width = HillsWidth;
        const int Height = HillsHeight;
        const float SunX = 185f;
        const float SunY = 235f;
        const float GlowRadius = 150f;
        var pixels = new byte[Width * Height * 4];
        (float Far, float Mid, float Near)[] ridges = Ridges(Width, Detail);
        Span<float> ridge = stackalloc float[3];
        for (int row = 0; row < Height; row++)
        {
            float y = row / (float)Detail;
            float down = y / 400f;
            (float, float, float) sky = down < 0.55f
                ? Mix(palette.SkyTop, palette.SkyMiddle, down / 0.55f)
                : Mix(palette.SkyMiddle, palette.Horizon, (down - 0.55f) / 0.45f);
            for (int column = 0; column < Width; column++)
            {
                float x = column / (float)Detail;
                (float red, float green, float blue) = sky;

                float sunDistance = MathF.Sqrt(((x - SunX) * (x - SunX)) + ((y - SunY) * (y - SunY)));
                float glow = Math.Clamp(1 - (sunDistance / GlowRadius), 0, 1);
                (red, green, blue) = Over((red, green, blue), Rgb(palette.Glow), 0.85f * glow * glow);
                float disc = Math.Clamp((46.5f - sunDistance) * Detail, 0, 1);
                (red, green, blue) = Over((red, green, blue), Rgb(palette.Sun), disc);

                foreach ((float starX, float starY, float starRadius) in Stars)
                {
                    if (MathF.Abs(y - starY) > starRadius + 1)
                    {
                        continue;
                    }

                    float starDistance = MathF.Sqrt(((x - starX) * (x - starX)) + ((y - starY) * (y - starY)));
                    float starLight = palette.Stars * Math.Clamp((starRadius + 0.5f - starDistance) * Detail, 0, 1);
                    (red, green, blue) = Over((red, green, blue), (1, 1, 1), starLight);
                }

                (ridge[0], ridge[1], ridge[2]) = ridges[column];
                for (int i = 0; i < 3; i++)
                {
                    float cover = Math.Clamp((y + 0.5f - ridge[i]) * Detail, 0, 1);
                    if (cover == 0)
                    {
                        continue;
                    }

                    float depth = (y - ridge[i]) / (400 - ridge[i]);
                    (float, float, float) fill = i switch
                    {
                        0 => Mix(palette.FarCrest, palette.FarFoot, depth),
                        1 => Mix(palette.MidCrest, palette.MidFoot, depth),
                        _ => Mix(palette.NearCrest, palette.NearFoot, depth),
                    };
                    (red, green, blue) = Over((red, green, blue), fill, cover);
                }

                int offset = ((row * Width) + column) * 4;
                pixels[offset] = (byte)((red * 255) + 0.5f);
                pixels[offset + 1] = (byte)((green * 255) + 0.5f);
                pixels[offset + 2] = (byte)((blue * 255) + 0.5f);
                pixels[offset + 3] = 255;
            }
        }

        return pixels;
    }

    // Each ridge's height at every column: a base line with two sine waves on it. Worked out once a column, as the
    // page paints the picture while it opens.
    private static (float Far, float Mid, float Near)[] Ridges(int width, int detail)
    {
        var ridges = new (float Far, float Mid, float Near)[width];
        for (int column = 0; column < width; column++)
        {
            float across = column / (float)detail / 640f;
            ridges[column] = (
                252 - (22 * MathF.Sin((across * 7.1f) + 0.6f)) - (12 * MathF.Sin((across * 15.3f) + 2)),
                296 - (16 * MathF.Sin((across * 9.4f) + 2.2f)) - (7 * MathF.Sin(across * 21f)),
                340 - (14 * MathF.Sin((across * 5.2f) + 4.1f)) - (5 * MathF.Sin((across * 17.7f) + 1)));
        }

        return ridges;
    }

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

    [Command]
    private void PickTab(int tab) => _tab = tab;

    [Command]
    private void PickTabLook(int look) => _droplet = look == 1;

    [Command]
    private void PickLook(int look)
    {
        _look = look;
        GlassStyle preset = LookOf(Liquid(_app.Theme), _look);
        _blur.Value = preset.Blur;
        _bend.Value = preset.Depth;
    }

    [Command]
    private void ToggleSolid()
    {
        _solid = !_solid;
        _app.ReducedTransparency = _solid;
    }

    [Command]
    private void ToggleCluster() => _cluster = !_cluster;

    [Command]
    private void TogglePlaying() => _playing = !_playing;

    // A notification: asked is 0 for the next note in turn, or one more than the note a cluster button sends.
    [Command]
    private void Notify(int asked)
    {
        // An id new each time, whose remainder by the number of notes says which note it shows: the one a
        // cluster button asked for, or the next in turn.
        int serial = _nextNote++;
        int note = asked > 0 ? asked - 1 : _nextNote % Notes.Length;
        _notes.Add((serial * Notes.Length) + note);
        if (_notes.Count > 2) // Two fit above the cluster.
        {
            _notes.RemoveAt(0);
        }
    }

    [Command]
    private void Dismiss(int id) => _notes.Remove(id);
}
