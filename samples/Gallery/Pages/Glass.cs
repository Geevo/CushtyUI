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

public sealed partial class GalleryApp
{
    private static readonly string[] GlassTabs = ["Listen now", "Browse", "Radio", "Library"];
    private static readonly string[] GlassLooks = ["Liquid", "Frosted", "Clear"];
    private static readonly string[] GlassTabLooks = ["Underline", "Droplet"];
    private static readonly string[] GlassNotes =
        ["Added to your queue", "Lyrics follow along", "Synced 12 songs", "Back online", "Added to Loved songs"];
    private static readonly string[] GlassCluster = ["Love", "Lyrics", "Queue"];
    // The note each cluster button sends, an index in GlassNotes.
    private static readonly int[] GlassClusterNote = [4, 1, 0];
    private static readonly VectorPath[] GlassClusterIcons = [Look.Heart, Look.Bubble, Look.List];
    private static readonly VectorPath GlassPlay =
        VectorPath.Parse("M8 5.5v13a1 1 0 0 0 1.5.86l10.6-6.5a1 1 0 0 0 0-1.72L9.5 4.64A1 1 0 0 0 8 5.5z");
    private static readonly VectorPath GlassPause = VectorPath.Parse("M7 5h3.5v14H7zM13.5 5H17v14h-3.5z");
    // Seconds a turn for the two layers of the picture.
    private static readonly float[] GlassTurn = [60, 45];

    private int _glassTab;
    private int _glassLook;
    private int _glassNextNote;
    private bool _glassSolid;
    private bool _glassDroplet;
    private bool _glassPlayer;
    private bool _glassCluster;
    private bool _glassPlaying;
    private readonly SliderState _glassBlur = new(0, 30, Theme.Dark.Glass.Blur, step: 1);
    private readonly SliderState _glassBend = new(0, 60, Theme.Dark.Glass.Depth, step: 1);
    private readonly SliderState _glassVolume = new(0, 100, 60, step: 1);
    private readonly List<int> _glassNotes = new(8);

    private static GlassStyle GlassLook(in GlassStyle theme, int look) => look switch
    {
        1 => theme.Frosted(),
        2 => theme.Clear(),
        _ => theme,
    };

    private void ShowGlass(Ui<Command> ui)
    {
        Theme theme = ui.Theme;
        Header(
            ui,
            "SHOWCASE",
            "Glass",
            "A music player made of glass over a picture that turns while the music plays. Change the glass, " +
            "open the player, run the cluster's buttons out of the round one, and send a notification.");

        GlassStyle look = GlassLook(theme.Glass, _glassLook) with { Blur = _glassBlur.Value, Depth = _glassBend.Value };
        // A night sky in the dark theme, a morning one in the light.
        ColorF skyFrom = theme.IsDark ? new ColorF(0.07f, 0.08f, 0.20f) : new ColorF(0.60f, 0.78f, 1f);
        ColorF skyTo = theme.IsDark ? new ColorF(0.28f, 0.06f, 0.24f) : new ColorF(1f, 0.82f, 0.72f);
        using (ui.Column(
            key: 2,
            role: Role.Group,
            label: "Player",
            fillWidth: true,
            height: 680,
            radius: Look.CardRadius,
            clip: true,
            border: (1, theme.Border)).LinearGradient(skyFrom, skyTo, 135))
        {
            GlassPicture(ui);

            using (ui.Column(key: 10, fillWidth: true, fillHeight: true, padding: 20, gap: 20, absolute: (0, 0)))
            {
                // Tabs on a glass bar along the top.
                using (ui.Row(
                    key: 1,
                    fillWidth: true,
                    height: 56,
                    padding: (20, 0),
                    gap: 16,
                    alignItems: Align.Center,
                    radius: 28).Glass(look))
                {
                    ui.Text("Halcyon", key: 1, bold: true, fontSize: Look.Heading + 2);
                    TabLook tabLook = _glassDroplet ? TabLook.Droplet : TabLook.Underline;
                    using (ui.Tabs(tabLook, key: 2, label: "Sections", grow: true))
                    {
                        for (int i = 0; i < GlassTabs.Length; i++)
                            ui.Tab(i == _glassTab, new Msg(Act.GlassTab, i), GlassTabs[i], key: i + 1);
                    }
                }

                using (ui.Row(key: 2, fillWidth: true, gap: 20))
                {
                    GlassSettings(ui, look);

                    ui.Box(key: 2, role: Role.Decoration, grow: true);

                    GlassNotifications(ui, look);
                }
            }

            GlassPlayerPanel(ui, look);
            GlassClusterButtons(ui, look);
        }
    }

    // What the glass is made of.
    private void GlassSettings(Ui<Command> ui, in GlassStyle look)
    {
        using (ui.Column(key: 1, width: ui.ByWidth(Wide, 270, 300), padding: 18, gap: 10, radius: 22).Glass(look))
        {
            ui.Text("Glass", key: 1, bold: true, fontSize: Look.Lead + 1);
            ui.Switch(_glassSolid, new Msg(Act.GlassSolid), "Reduce transparency", key: 2);
            // On glass a segmented control's selection is a droplet.
            using (ui.Segmented(key: 3, label: "Look", fillWidth: true))
            {
                for (int i = 0; i < GlassLooks.Length; i++)
                    ui.Segment(i == _glassLook, new Msg(Act.GlassLook, i), GlassLooks[i], key: i + 1, share: true);
            }
            using (ui.Segmented(key: 7, label: "Tabs", fillWidth: true))
            {
                for (int i = 0; i < GlassTabLooks.Length; i++)
                {
                    bool selected = _glassDroplet == (i == 1);
                    ui.Segment(selected, new Msg(Act.GlassTabLook, i), GlassTabLooks[i], key: i + 1, share: true);
                }
            }
            GlassSlider(ui, 4, "Blur", _glassBlur);
            GlassSlider(ui, 5, "Bend", _glassBend);
            ui.Button(
                new Msg(Act.GlassNotify),
                "Notify",
                ButtonKind.Primary,
                key: 6,
                alignSelf: Align.Start,
                radius: 16);
        }
    }

    // Notifications, newest on top.
    private void GlassNotifications(Ui<Command> ui, in GlassStyle look)
    {
        Theme theme = ui.Theme;
        using (ui.Column(
            key: 3,
            role: Role.List,
            label: "Notifications",
            width: ui.ByWidth(Wide, 240, 280),
            gap: 10,
            animate: theme.Spring))
        {
            for (int i = _glassNotes.Count - 1; i >= 0; i--)
            {
                int id = _glassNotes[i];
                string note = GlassNotes[id % GlassNotes.Length];
                using (ui.Column(
                    key: id + 1,
                    role: Role.Button,
                    label: note,
                    tooltip: "Click to dismiss",
                    fillWidth: true,
                    padding: (14, 10),
                    gap: 2,
                    radius: 18)
                    .Glass(look)
                    .Animate(theme.Spring)
                    .Transition(Transition.Slide(TransitionEdge.Right))
                    .HoverFill(theme.Hover)
                    .OnClick(new Msg(Act.GlassDismiss, id)))
                {
                    ui.Text(note, key: 1, role: Role.Decoration, wrap: true, bold: true);
                    ui.Text(
                        "Just now",
                        key: 2,
                        role: Role.Decoration,
                        fontSize: Look.Caption,
                        textColor: theme.MutedText);
                }
            }
        }
    }

    // The player: a round button that opens into a panel and closes back into it.
    private void GlassPlayerPanel(Ui<Command> ui, in GlassStyle look)
    {
        Theme theme = ui.Theme;
        if (!_glassPlayer)
        {
            using (ui.Column(
                key: 40,
                role: Role.Button,
                label: "Now playing",
                tooltip: "Now playing",
                size: 64,
                center: true,
                radius: 32)
                .Pin(Align.Center, Align.End, 0, -24)
                .Glass(look)
                .Morph("gallery-player")
                .OnClick(new Msg(Act.GlassPlayer)))
                ui.Icon(
                    _glassPlaying ? GlassPause : GlassPlay,
                    key: 1,
                    role: Role.Decoration,
                    size: 24,
                    textColor: theme.Text);
            return;
        }

        using (ui.Column(
            key: 41,
            role: Role.Group,
            label: "Now playing",
            width: 360,
            height: 250,
            padding: 20,
            gap: 10,
            radius: 28).Pin(Align.Center, Align.End, 0, -20).Glass(look).Clip().Morph("gallery-player"))
        {
            using (ui.Row(key: 1, gap: 10, alignItems: Align.Center))
            {
                ui.Text(
                    "Now playing",
                    key: 1,
                    grow: true,
                    bold: true,
                    fontSize: Look.Small,
                    textColor: theme.MutedText);
                ui.Text(
                    "×",
                    key: 2,
                    role: Role.Button,
                    label: "Close player",
                    padding: (9, 0),
                    fontSize: 20,
                    radius: 14,
                    hoverFill: theme.Hover,
                    pressedFill: theme.Pressed,
                    onClick: new Msg(Act.GlassPlayer));
            }
            ui.Text("Glass Hours", key: 2, fontSize: Look.Heading + 6, bold: true);
            ui.Text("The Refractions", key: 3, textColor: theme.MutedText);
            ui.Progress(0.42f, key: 4, label: "Position");
            using (ui.Row(key: 5, gap: 12, alignItems: Align.Center))
            {
                string play = _glassPlaying ? "Pause" : "Play";
                ui.Button(new Msg(Act.GlassPlay), play, ButtonKind.Primary, key: 1, padding: (18, 8), radius: 18);
                ui.Slider(_glassVolume, new Msg(Act.None), key: 2, label: "Volume", grow: true);
            }
        }
    }

    // A liquid cluster: three buttons slide out of the round one and run back into it.
    private void GlassClusterButtons(Ui<Command> ui, in GlassStyle look)
    {
        Theme theme = ui.Theme;
        // The round button's centre in the cluster's 260 by 300 box, and how far out the others go.
        const float CentreX = 200;
        const float CentreY = 240;
        const float Reach = 96;
        using (Element<Command> cluster = ui.Column(key: 50, width: 260, height: 300)
            .Pin(Align.End, Align.End)
            .Liquid(30))
        {
            if (!_glassSolid)
                cluster.Glass(look);
            ColorF buttonFill = _glassSolid ? theme.RaisedSurface : look.Tint;
            for (int i = 0; i < GlassCluster.Length; i++)
            {
                double angle = Math.PI * (0.5 + (0.25 * i)); // up, up-left, left
                float reach = _glassCluster ? Reach : 0;
                // A button is 48 px, so its corner is 24 px up and to the left of its centre.
                float x = CentreX - 24 + (reach * (float)Math.Cos(angle));
                float y = CentreY - 24 - (reach * (float)Math.Sin(angle));
                SpringSpec spring = new(0.5 + (0.08 * i), 0.15);
                using (ui.Column(
                    key: i + 1,
                    role: Role.Button,
                    label: GlassCluster[i],
                    tooltip: GlassCluster[i],
                    size: 48,
                    center: true,
                    radius: 24,
                    fill: buttonFill,
                    animate: spring,
                    onClick: new Msg(Act.GlassNotify, GlassClusterNote[i] + 1),
                    disabled: !_glassCluster,
                    absolute: (x, y)))
                    ui.Icon(GlassClusterIcons[i], key: 1, role: Role.Decoration, size: 20, textColor: theme.Text);
            }
            string name = _glassCluster ? "Close" : "More";
            ColorF mainFill = _glassSolid ? theme.Accent : look.Tint;
            ColorF mainText = _glassSolid ? theme.OnAccent : theme.Text;
            using (ui.Column(
                key: 4,
                role: Role.Button,
                label: name,
                tooltip: name,
                size: 64,
                center: true,
                radius: 32,
                fill: mainFill,
                onClick: new Msg(Act.GlassCluster),
                absolute: (CentreX - 32, CentreY - 32)))
                ui.Text(_glassCluster ? "×" : "+", key: 1, role: Role.Decoration, fontSize: 26, textColor: mainText);
        }
    }

    private static void GlassSlider(Ui<Command> ui, int key, string label, SliderState state)
    {
        using (ui.Row(key: key, gap: 10, alignItems: Align.Center))
        {
            ui.Text(label, key: "label", width: 44, fontSize: Look.Small);
            ui.Slider(state, new Msg(Act.None), key: 1, grow: true).LabelledBy("label");
            ui.Text($"{state.Value:F0}", key: 2, width: 26, fontSize: Look.Small, textAlign: TextAlign.End);
        }
    }

    // Discs and words on two layers, turning while the music plays and still while it doesn't.
    private void GlassPicture(Ui<Command> ui)
    {
        using (ui.Column(
            key: 1,
            role: Role.Decoration,
            size: 1400).Pin(Align.Center, Align.Center, 0, 120).Spin(GlassTurn[0], _glassPlaying))
        {
            GlassDisc(ui, 1, 420, 460, 260, new ColorF(1f, 0.50f, 0.10f));
            GlassDisc(ui, 2, 980, 560, 300, new ColorF(0.10f, 0.75f, 0.95f));
            GlassDisc(ui, 3, 700, 1020, 280, new ColorF(0.40f, 0.90f, 0.35f));
            GlassDisc(ui, 4, 1100, 1060, 220, new ColorF(0.95f, 0.25f, 0.55f));
        }
        using (ui.Column(
            key: 2,
            role: Role.Decoration,
            size: 1300).Pin(Align.Center, Align.Center, 0, 120).Spin(GlassTurn[1], _glassPlaying))
        {
            // Light words on the night picture, deep ones on the day picture.
            bool dark = ui.Theme.IsDark;
            ColorF refraction = dark ? new ColorF(1f, 1f, 1f, 0.75f) : new ColorF(0.10f, 0.09f, 0.30f, 0.85f);
            ColorF liquid = dark ? new ColorF(1f, 0.92f, 0.3f, 0.8f) : new ColorF(0.45f, 0.05f, 0.30f, 0.85f);
            ui.Text("refraction", key: 1, fontSize: 88, bold: true, textColor: refraction, absolute: (380, 480));
            ui.Text("liquid", key: 2, fontSize: 120, bold: true, textColor: liquid, absolute: (600, 700));
            ui.Box(key: 3, width: 1300, height: 22, fill: new ColorF(1f, 1f, 1f, 0.6f), absolute: (0, 880));
            ui.Box(key: 4, width: 1300, height: 8, fill: new ColorF(0.05f, 0.05f, 0.05f, 0.8f), absolute: (0, 930));
        }
    }

    private static void GlassDisc(Ui<Command> ui, int key, float centreX, float centreY, float diameter, ColorF color)
    {
        float radius = diameter / 2;
        ui.Box(key: key, size: diameter, radius: radius, fill: color, absolute: (centreX - radius, centreY - radius));
    }

    private void UpdateGlass(Msg msg)
    {
        switch (msg.Action)
        {
            case Act.GlassTab:
                _glassTab = msg.Id;
                break;
            case Act.GlassTabLook:
                _glassDroplet = msg.Id == 1;
                break;
            case Act.GlassLook:
                _glassLook = msg.Id;
                GlassStyle preset = GlassLook(Theme.Glass, _glassLook);
                _glassBlur.Value = preset.Blur;
                _glassBend.Value = preset.Depth;
                break;
            case Act.GlassSolid:
                _glassSolid = !_glassSolid;
                ReducedTransparency = _glassSolid;
                break;
            case Act.GlassPlayer:
                _glassPlayer = !_glassPlayer;
                break;
            case Act.GlassCluster:
                _glassCluster = !_glassCluster;
                break;
            case Act.GlassPlay:
                _glassPlaying = !_glassPlaying;
                break;
            case Act.GlassNotify:
                // An id new each time, whose remainder by the number of notes says which note it shows: the one a
                // cluster button asked for, or the next in turn.
                int serial = _glassNextNote++;
                int note = msg.Id > 0 ? msg.Id - 1 : _glassNextNote % GlassNotes.Length;
                _glassNotes.Add((serial * GlassNotes.Length) + note);
                if (_glassNotes.Count > 4)
                    _glassNotes.RemoveAt(0);
                break;
            case Act.GlassDismiss:
                _glassNotes.Remove(msg.Id);
                break;
        }
    }
}
