// Glass: a music player made of glass over a picture that turns while the music plays. The tab bar's underline
// stretches between tabs; the settings card changes the glass (its look, blur and bend) and can turn it solid; the
// round button opens into the player and closes back into it; the cluster's buttons run out of the round one as one
// liquid shape; notifications stack newest first and go when clicked. Paused, nothing moves and nothing is drawn.

using GpuCs;
using GpuCs.Imaging;
using GpuCs.Motion;
using GpuCs.Text;
using GpuCs.UI;
using static Parts;

public sealed partial class GlassPage(GalleryApp app)
{
    private static readonly string[] Tabs = ["Listen now", "Browse", "Radio", "Library"];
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
    // Seconds a turn for the two layers of the picture.
    private static readonly float[] Turn = [60, 45];

    private readonly GalleryApp _app = app;
    private int _tab;
    private int _look;
    private int _nextNote;
    private bool _solid;
    private bool _droplet;
    private bool _player;
    private bool _cluster;
    private bool _playing;
    private readonly SliderState _blur = new(0, 30, Theme.Dark.Glass.Blur, step: 1);
    private readonly SliderState _bend = new(0, 60, Theme.Dark.Glass.Depth, step: 1);
    private readonly SliderState _volume = new(0, 100, 60, step: 1);
    private readonly List<int> _notes = new(8);

    private static GlassStyle LookOf(in GlassStyle theme, int look) => look switch
    {
        1 => theme.Frosted(),
        2 => theme.Clear(),
        _ => theme,
    };

    public void Render(Ui<Command> ui)
    {
        Theme theme = ui.Theme;
        Header(
            ui,
            "SHOWCASE",
            "Glass",
            "A music player made of glass over a picture that turns while the music plays. Change the glass, " +
            "open the player, run the cluster's buttons out of the round one, and send a notification.");

        GlassStyle look = LookOf(theme.Glass, _look) with { Blur = _blur.Value, Depth = _bend.Value };
        // A night sky in the dark theme, a morning one in the light.
        ColorF skyFrom = theme.IsDark ? new ColorF(0.07f, 0.08f, 0.20f) : new ColorF(0.60f, 0.78f, 1f);
        ColorF skyTo = theme.IsDark ? new ColorF(0.28f, 0.06f, 0.24f) : new ColorF(1f, 0.82f, 0.72f);
        using (ui.Column(key: 2, role: Role.Group, label: "Player")
            .Height(680).FillWidth()
            .Radius(Look.CardRadius).Border(1, theme.Border).Clip().LinearGradient(skyFrom, skyTo, 135))
        {
            Picture(ui);

            using (ui.Column(key: 10).FillWidth().FillHeight().Padding(20).Gap(20).Absolute(0, 0))
            {
                // Tabs on a glass bar along the top.
                using (ui.Row(key: 1)
                    .Height(56).FillWidth().Padding(20, 0).Gap(16).AlignItems(Align.Center)
                    .Radius(28).Glass(look))
                {
                    ui.Text("Halcyon", key: 1).FontSize(Look.Heading + 2).Bold();
                    TabLook tabLook = _droplet ? TabLook.Droplet : TabLook.Underline;
                    using (ui.Tabs(tabLook, key: 2, label: "Sections").Grow())
                    {
                        for (int i = 0; i < Tabs.Length; i++)
                        {
                            ui.Tab(i == _tab, PickTabCommand(i), Tabs[i], key: i + 1);
                        }
                    }
                }

                using (ui.Row(key: 2).FillWidth().Gap(20))
                {
                    Settings(ui, look);

                    ui.Box(key: 2, role: Role.Decoration).Grow();

                    Notifications(ui, look);
                }
            }

            PlayerPanel(ui, look);
            ClusterButtons(ui, look);
        }
    }

    // What the glass is made of.
    private void Settings(Ui<Command> ui, in GlassStyle look)
    {
        float width = ui.ByWidth(GalleryApp.Wide, 270, 300);
        using (ui.Column(key: 1).Width(width).Padding(18).Gap(10).Radius(22).Glass(look))
        {
            ui.Text("Glass", key: 1).FontSize(Look.Lead + 1).Bold();
            ui.Switch(_solid, ToggleSolidCommand, "Reduce transparency", key: 2);
            // On glass a segmented control's selection is a droplet.
            using (ui.Segmented(key: 3, label: "Look").FillWidth())
            {
                for (int i = 0; i < Looks.Length; i++)
                {
                    ui.Segment(i == _look, PickLookCommand(i), Looks[i], key: i + 1).Share();
                }
            }

            using (ui.Segmented(key: 7, label: "Tabs").FillWidth())
            {
                for (int i = 0; i < TabLooks.Length; i++)
                {
                    bool selected = _droplet == (i == 1);
                    ui.Segment(selected, PickTabLookCommand(i), TabLooks[i], key: i + 1).Share();
                }
            }

            LookSlider(ui, 4, "Blur", _blur);
            LookSlider(ui, 5, "Bend", _bend);
            ui.Button(NotifyCommand(0), "Notify", ButtonKind.Primary, key: 6).AlignSelf(Align.Start).Radius(16);
        }
    }

    // Notifications, newest on top.
    private void Notifications(Ui<Command> ui, in GlassStyle look)
    {
        Theme theme = ui.Theme;
        using (ui.Column(key: 3, role: Role.List, label: "Notifications")
            .Width(ui.ByWidth(GalleryApp.Wide, 240, 280)).Gap(10)
            .Animate(theme.Spring))
        {
            for (int i = _notes.Count - 1; i >= 0; i--)
            {
                int id = _notes[i];
                string note = Notes[id % Notes.Length];
                using (ui.Column(key: id + 1, role: Role.Button, label: note)
                    .FillWidth().Padding(14, 10).Gap(2)
                    .Radius(18)
                    .Tooltip("Click to dismiss")
                    .Glass(look)
                    .Animate(theme.Spring)
                    .Transition(Transition.Slide(TransitionEdge.Right))
                    .HoverFill(theme.Hover)
                    .OnClick(DismissCommand(id)))
                {
                    ui.Text(note, key: 1, role: Role.Decoration).Bold().Wrap();
                    ui.Text("Just now", key: 2, role: Role.Decoration)
                        .FontSize(Look.Caption).TextColor(theme.MutedText);
                }
            }
        }
    }

    // The player: a round button that opens into a panel and closes back into it.
    private void PlayerPanel(Ui<Command> ui, in GlassStyle look)
    {
        Theme theme = ui.Theme;
        if (!_player)
        {
            using (ui.Column(key: 40, role: Role.Button, label: "Now playing")
                .Size(64).Center()
                .Radius(32)
                .Tooltip("Now playing")
                .Pin(Align.Center, Align.End, 0, -24)
                .Glass(look)
                .Morph("gallery-player")
                .OnClick(TogglePlayerCommand))
            {
                ui.Icon(_playing ? PauseIcon : PlayIcon, key: 1, role: Role.Decoration).Size(24).TextColor(theme.Text);
            }

            return;
        }

        using (ui.Column(key: 41, role: Role.Group, label: "Now playing")
            .Width(360).Height(250).Padding(20).Gap(10)
            .Radius(28).Pin(Align.Center, Align.End, 0, -20).Glass(look).Clip().Morph("gallery-player"))
        {
            using (ui.Row(key: 1).Gap(10).AlignItems(Align.Center))
            {
                ui.Text("Now playing", key: 1).Grow().FontSize(Look.Small).Bold().TextColor(theme.MutedText);
                ui.Text("×", key: 2, role: Role.Button, label: "Close player")
                    .Padding(9, 0)
                    .HoverFill(theme.Hover).PressedFill(theme.Pressed).Radius(14).FontSize(20)
                    .OnClick(TogglePlayerCommand);
            }

            ui.Text("Glass Hours", key: 2).FontSize(Look.Heading + 6).Bold();
            ui.Text("The Refractions", key: 3).TextColor(theme.MutedText);
            ui.Progress(0.42f, key: 4, label: "Position");
            using (ui.Row(key: 5).Gap(12).AlignItems(Align.Center))
            {
                string play = _playing ? "Pause" : "Play";
                ui.Button(TogglePlayingCommand, play, ButtonKind.Primary, key: 1).Padding(18, 8).Radius(18);
                ui.Slider(_volume, key: 2, label: "Volume").Grow();
            }
        }
    }

    // A liquid cluster: three buttons slide out of the round one and run back into it.
    private void ClusterButtons(Ui<Command> ui, in GlassStyle look)
    {
        Theme theme = ui.Theme;
        // The round button's centre in the cluster's 260 by 300 box, and how far out the others go.
        const float CentreX = 200;
        const float CentreY = 240;
        const float Reach = 96;
        using (Element<Command> cluster = ui.Column(key: 50).Width(260).Height(300)
            .Pin(Align.End, Align.End)
            .Liquid(30))
        {
            if (!_solid)
            {
                cluster.Glass(look);
            }

            ColorF buttonFill = _solid ? theme.RaisedSurface : look.Tint;
            // Under the pointer the glass lightens, more so pressed. The dark theme's tint is a dark veil, so thinning
            // it lightens; the light theme's is a white one, so thickening it does.
            float hoverAlpha = theme.IsDark ? look.Tint.A * 0.8f : MathF.Min(1, look.Tint.A + 0.30f);
            float pressedAlpha = theme.IsDark ? look.Tint.A * 0.6f : MathF.Min(1, look.Tint.A + 0.45f);
            ColorF buttonHover = _solid ? theme.Hover : look.Tint with { A = hoverAlpha };
            ColorF buttonPressed = _solid ? theme.Pressed : look.Tint with { A = pressedAlpha };
            for (int i = 0; i < ClusterNames.Length; i++)
            {
                double angle = Math.PI * (0.5 + (0.25 * i)); // up, up-left, left
                float reach = _cluster ? Reach : 0;
                // A button is 48 px, so its corner is 24 px up and to the left of its centre.
                float x = CentreX - 24 + (reach * (float)Math.Cos(angle));
                float y = CentreY - 24 - (reach * (float)Math.Sin(angle));
                SpringSpec spring = new(0.5 + (0.08 * i), 0.15);
                using (ui.Column(key: i + 1, role: Role.Button, label: ClusterNames[i])
                    .Size(48).Center().Absolute(x, y)
                    // Folded into the round button they fade out: their icons would show through its glass, and a
                    // liquid shape's fill is its members' fills mixed, so they would water down the round button's
                    // hover. Gone, they are no part of the shape.
                    .Fill(buttonFill).HoverFill(buttonHover).PressedFill(buttonPressed).Radius(24)
                    .Opacity(_cluster ? 1 : 0).Animate(spring)
                    .Tooltip(ClusterNames[i]).OnClick(NotifyCommand(ClusterNote[i] + 1)).Disabled(!_cluster))
                {
                    ui.Icon(ClusterIcons[i], key: 1, role: Role.Decoration).Size(20).TextColor(theme.Text);
                }
            }

            string name = _cluster ? "Close" : "More";
            ColorF mainFill = _solid ? theme.Accent : look.Tint;
            ColorF mainHover = _solid ? theme.Accent : buttonHover;
            ColorF mainPressed = _solid ? theme.Accent : buttonPressed;
            ColorF mainText = _solid ? theme.OnAccent : theme.Text;
            using (ui.Column(key: 4, role: Role.Button, label: name)
                .Size(64).Center().Absolute(CentreX - 32, CentreY - 32)
                .Fill(mainFill).HoverFill(mainHover).PressedFill(mainPressed).Radius(32)
                .Tooltip(name).OnClick(ToggleClusterCommand))
            {
                ui.Text(_cluster ? "×" : "+", key: 1, role: Role.Decoration).FontSize(26).TextColor(mainText);
            }
        }
    }

    private static void LookSlider(Ui<Command> ui, int key, string label, SliderState state)
    {
        using (ui.Row(key: key).Gap(10).AlignItems(Align.Center))
        {
            ui.Text(label, key: "label").Width(44).FontSize(Look.Small);
            ui.Slider(state, key: 1).Grow().LabelledBy("label");
            ui.Text($"{state.Value:F0}", key: 2).Width(26).FontSize(Look.Small).TextAlign(TextAlign.End);
        }
    }

    // Discs and words on two layers, turning while the music plays and still while it doesn't.
    // The picture behind the glass: soft glows of colour that turn slowly, and over them fine rings and dots that
    // turn the other way, so the glass has both broad colour to blur and sharp lines to bend.
    private void Picture(Ui<Command> ui)
    {
        bool dark = ui.Theme.IsDark;
        using (ui.Column(key: 1, role: Role.Decoration)
            .Size(1400).Pin(Align.Center, Align.Center, 0, 120).Spin(Turn[0], _playing))
        {
            Glow(ui, 1, 420, 460, 760, dark ? new ColorF(0.95f, 0.45f, 0.20f) : new ColorF(1f, 0.62f, 0.35f));
            Glow(ui, 2, 980, 560, 820, dark ? new ColorF(0.15f, 0.55f, 0.95f) : new ColorF(0.35f, 0.70f, 1f));
            Glow(ui, 3, 700, 1020, 780, dark ? new ColorF(0.55f, 0.25f, 0.90f) : new ColorF(0.75f, 0.55f, 1f));
            Glow(ui, 4, 1100, 1060, 640, dark ? new ColorF(0.95f, 0.25f, 0.55f) : new ColorF(1f, 0.55f, 0.70f));
        }

        using (ui.Column(key: 2, role: Role.Decoration)
            .Size(1300).Pin(Align.Center, Align.Center, 0, 120).Spin(Turn[1], _playing))
        {
            ColorF line = dark ? new ColorF(1f, 1f, 1f, 0.55f) : new ColorF(0.10f, 0.12f, 0.35f, 0.55f);
            const float Middle = 650;
            for (int ring = 0; ring < 7; ring++)
            {
                float diameter = 260 + (ring * 160);
                float radius = diameter / 2;
                ui.Box(key: ring + 1)
                    .Size(diameter).Absolute(Middle - radius, Middle - radius).Radius(radius).Border(2, line);
            }

            const int DotsPerRing = 28;
            for (int ring = 0; ring < 3; ring++)
            {
                float distance = 330 + (ring * 160);
                for (int dot = 0; dot < DotsPerRing; dot++)
                {
                    float angle = (dot + (ring * 0.5f)) * MathF.Tau / DotsPerRing;
                    float x = Middle + (MathF.Cos(angle) * distance);
                    float y = Middle + (MathF.Sin(angle) * distance);
                    float size = 10 + (ring * 3);
                    ui.Box(key: 100 + (ring * DotsPerRing) + dot)
                        .Size(size).Absolute(x - (size / 2), y - (size / 2)).Radius(size / 2).Fill(line);
                }
            }
        }
    }

    private static void Glow(Ui<Command> ui, int key, float centreX, float centreY, float diameter, ColorF color)
    {
        float radius = diameter / 2;
        ui.Box(key: key)
            .Size(diameter).Absolute(centreX - radius, centreY - radius).Radius(radius)
            .RadialGradient(color, color with { A = 0 });
    }

    [Command]
    private void PickTab(int tab) => _tab = tab;

    [Command]
    private void PickTabLook(int look) => _droplet = look == 1;

    [Command]
    private void PickLook(int look)
    {
        _look = look;
        GlassStyle preset = LookOf(_app.Theme.Glass, _look);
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
    private void TogglePlayer() => _player = !_player;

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
        if (_notes.Count > 4)
        {
            _notes.RemoveAt(0);
        }
    }

    [Command]
    private void Dismiss(int id) => _notes.Remove(id);
}
