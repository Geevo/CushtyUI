// Glass: a music player made of glass over a picture that turns while the music plays. The tab bar's underline
// stretches between tabs; the settings card changes the glass (its look, blur and bend) and can turn it solid; the
// round button opens into the player and closes back into it; the cluster's buttons run out of the round one as one
// liquid shape; notifications stack newest first and go when clicked. Paused, nothing moves and nothing is drawn.

using GpuCs;
using GpuCs.Imaging;
using GpuCs.Motion;
using GpuCs.Text;
using GpuCs.UI;

public sealed partial class GalleryApp
{
    private static readonly string[] GlTabs = ["Listen now", "Browse", "Radio", "Library"];
    private static readonly string[] GlLooks = ["Liquid", "Frosted", "Clear"];
    private static readonly string[] GlTabLooks = ["Underline", "Droplet"];
    private static readonly string[] GlNotes =
        ["Added to your queue", "Lyrics follow along", "Synced 12 songs", "Back online", "Added to Loved songs"];
    private static readonly string[] GlCluster = ["Love", "Lyrics", "Queue"];
    // The note each cluster button sends, an index in GlNotes.
    private static readonly int[] GlClusterNote = [4, 1, 0];
    private static readonly VectorPath[] GlClusterIcons = [Look.Heart, Look.Bubble, Look.List];
    private static readonly VectorPath GlPlay =
        VectorPath.Parse("M8 5.5v13a1 1 0 0 0 1.5.86l10.6-6.5a1 1 0 0 0 0-1.72L9.5 4.64A1 1 0 0 0 8 5.5z");
    private static readonly VectorPath GlPause = VectorPath.Parse("M7 5h3.5v14H7zM13.5 5H17v14h-3.5z");
    // Seconds a turn for the two layers of the picture.
    private static readonly float[] GlTurn = [60, 45];

    private int _glTab;
    private int _glLook;
    private int _glNextNote;
    private bool _glSolid;
    private bool _glDroplet;
    private bool _glPlayer;
    private bool _glCluster;
    private bool _glPlaying;
    private readonly SliderState _glBlur = new(0, 30, Theme.Dark.Glass.Blur, step: 1);
    private readonly SliderState _glBend = new(0, 60, Theme.Dark.Glass.Depth, step: 1);
    private readonly SliderState _glVolume = new(0, 100, 60, step: 1);
    private readonly List<int> _glNotes = new(8);

    private static GlassStyle GlLook(in GlassStyle theme, int look) => look switch
    {
        1 => theme.Frosted(),
        2 => theme.Clear(),
        _ => theme,
    };

    private void GlassPage(Ui<Msg> ui)
    {
        Theme t = ui.Theme;
        Header(
            ui,
            "SHOWCASE",
            "Glass",
            "A music player made of glass over a picture that turns while the music plays. Change the glass, " +
            "open the player, run the cluster's buttons out of the round one, and send a notification.");

        GlassStyle look = GlLook(t.Glass, _glLook) with { Blur = _glBlur.Value, Depth = _glBend.Value };
        // A night sky in the dark theme, a morning one in the light.
        ColorF skyFrom = t.IsDark ? new ColorF(0.07f, 0.08f, 0.20f) : new ColorF(0.60f, 0.78f, 1f);
        ColorF skyTo = t.IsDark ? new ColorF(0.28f, 0.06f, 0.24f) : new ColorF(1f, 0.82f, 0.72f);
        using (ui.Box().Key(2).Role(Role.Group).Label("Player")
            .FillWidth().Height(680)
            .Radius(Look.CardRadius).Clip().Border(1, t.Border).LinearGradient(skyFrom, skyTo, 135)
            .Begin())
        {
            GlPicture(ui);

            using (ui.Column().Key(10).FillWidth().FillHeight().Padding(20).Gap(20).Absolute(0, 0).Begin())
            {
                // Tabs on a glass bar along the top.
                using (ui.Row().Key(1)
                    .FillWidth().Height(56).Padding(20, 0).Gap(16).AlignItems(Align.Center)
                    .Radius(28).Glass(look)
                    .Begin())
                {
                    ui.Text("Halcyon").Key(1).Bold().FontSize(Look.Heading + 2);
                    TabLook tabLook = _glDroplet ? TabLook.Droplet : TabLook.Underline;
                    using (ui.Tabs(tabLook).Key(2).Label("Sections").Grow().Begin())
                    {
                        for (int i = 0; i < GlTabs.Length; i++)
                            ui.Tab(i == _glTab, new Msg(Act.GlTab, i), GlTabs[i]).Key(i + 1);
                    }
                }

                using (ui.Row().Key(2).FillWidth().Gap(20).Begin())
                {
                    GlSettings(ui, look);

                    ui.Box().Key(2).Role(Role.Decoration).Grow();

                    GlNotifications(ui, look);
                }
            }

            GlPlayerPanel(ui, look);
            GlClusterButtons(ui, look);
        }
    }

    // What the glass is made of.
    private void GlSettings(Ui<Msg> ui, in GlassStyle look)
    {
        using (ui.Column().Key(1)
            .Width(ui.ByWidth(Wide, 270, 300)).Padding(18).Gap(10)
            .Radius(22).Glass(look)
            .Begin())
        {
            ui.Text("Glass").Key(1).Bold().FontSize(Look.Lead + 1);
            ui.Switch(_glSolid, new Msg(Act.GlSolid), "Reduce transparency").Key(2);
            // On glass a segmented control's selection is a droplet.
            using (ui.Segmented().Key(3).Label("Look").FillWidth().Begin())
            {
                for (int i = 0; i < GlLooks.Length; i++)
                    ui.Segment(i == _glLook, new Msg(Act.GlLook, i), GlLooks[i]).Key(i + 1).Share();
            }
            using (ui.Segmented().Key(7).Label("Tabs").FillWidth().Begin())
            {
                for (int i = 0; i < GlTabLooks.Length; i++)
                {
                    bool selected = _glDroplet == (i == 1);
                    ui.Segment(selected, new Msg(Act.GlTabLook, i), GlTabLooks[i]).Key(i + 1).Share();
                }
            }
            GlSlider(ui, 4, "Blur", _glBlur);
            GlSlider(ui, 5, "Bend", _glBend);
            ui.Button(new Msg(Act.GlNotify), "Notify", ButtonKind.Primary).Key(6).AlignSelf(Align.Start).Radius(16);
        }
    }

    // Notifications, newest on top.
    private void GlNotifications(Ui<Msg> ui, in GlassStyle look)
    {
        Theme t = ui.Theme;
        using (ui.Column().Key(3).Role(Role.List).Label("Notifications")
            .Width(ui.ByWidth(Wide, 240, 280)).Gap(10)
            .Animate(t.Spring)
            .Begin())
        {
            for (int i = _glNotes.Count - 1; i >= 0; i--)
            {
                int id = _glNotes[i];
                string note = GlNotes[id % GlNotes.Length];
                using (ui.Column().Key(id + 1).Role(Role.Button).Label(note).Tooltip("Click to dismiss")
                    .FillWidth().Padding(14, 10).Gap(2)
                    .Radius(18).Glass(look).Animate(t.Spring).Transition(Transition.Slide(TransitionEdge.Right))
                    .HoverFill(t.Hover)
                    .OnClick(new Msg(Act.GlDismiss, id))
                    .Begin())
                {
                    ui.Text(note).Key(1).Role(Role.Decoration).Wrap().Bold();
                    ui.Text("Just now").Key(2).Role(Role.Decoration).FontSize(Look.Caption).TextColor(t.MutedText);
                }
            }
        }
    }

    // The player: a round button that opens into a panel and closes back into it.
    private void GlPlayerPanel(Ui<Msg> ui, in GlassStyle look)
    {
        Theme t = ui.Theme;
        if (!_glPlayer)
        {
            using (ui.Box().Key(40).Role(Role.Button).Label("Now playing").Tooltip("Now playing")
                .Pin(Align.Center, Align.End, 0, -24).Size(64, 64).Center()
                .Radius(32).Glass(look)
                .Morph("gallery-player").OnClick(new Msg(Act.GlPlayer))
                .Begin())
                ui.Icon(_glPlaying ? GlPause : GlPlay).Key(1).Role(Role.Decoration).Size(24, 24).TextColor(t.Text);
            return;
        }

        using (ui.Column().Key(41).Role(Role.Group).Label("Now playing")
            .Pin(Align.Center, Align.End, 0, -20).Size(360, 250).Padding(20).Gap(10)
            .Radius(28).Glass(look).Clip()
            .Morph("gallery-player")
            .Begin())
        {
            using (ui.Row().Key(1).Gap(10).AlignItems(Align.Center).Begin())
            {
                ui.Text("Now playing").Key(1).Grow().Bold().FontSize(Look.Small).TextColor(t.MutedText);
                ui.Text("×").Key(2).Role(Role.Button).Label("Close player")
                    .Padding(9, 0)
                    .FontSize(20).Radius(14).HoverFill(t.Hover).PressedFill(t.Pressed)
                    .OnClick(new Msg(Act.GlPlayer));
            }
            ui.Text("Glass Hours").Key(2).FontSize(Look.Heading + 6).Bold();
            ui.Text("The Refractions").Key(3).TextColor(t.MutedText);
            ui.Progress(0.42f).Key(4).Label("Position");
            using (ui.Row().Key(5).Gap(12).AlignItems(Align.Center).Begin())
            {
                string play = _glPlaying ? "Pause" : "Play";
                ui.Button(new Msg(Act.GlPlay), play, ButtonKind.Primary).Key(1).Padding(18, 8).Radius(18);
                ui.Slider(_glVolume, new Msg(Act.None)).Key(2).Label("Volume").Grow();
            }
        }
    }

    // A liquid cluster: three buttons slide out of the round one and run back into it.
    private void GlClusterButtons(Ui<Msg> ui, in GlassStyle look)
    {
        Theme t = ui.Theme;
        // The round button's centre in the cluster's 260 by 300 box, and how far out the others go.
        const float CentreX = 200;
        const float CentreY = 240;
        const float Reach = 96;
        Element<Msg> cluster = ui.Box().Key(50).Pin(Align.End, Align.End).Size(260, 300).Liquid(30);
        if (!_glSolid)
            cluster.Glass(look);
        using (cluster.Begin())
        {
            ColorF buttonFill = _glSolid ? t.RaisedSurface : look.Tint;
            for (int i = 0; i < GlCluster.Length; i++)
            {
                double angle = Math.PI * (0.5 + (0.25 * i)); // up, up-left, left
                float reach = _glCluster ? Reach : 0;
                // A button is 48 px, so its corner is 24 px up and to the left of its centre.
                float x = CentreX - 24 + (reach * (float)Math.Cos(angle));
                float y = CentreY - 24 - (reach * (float)Math.Sin(angle));
                SpringSpec spring = new(0.5 + (0.08 * i), 0.15);
                using (ui.Box().Key(i + 1).Role(Role.Button).Label(GlCluster[i]).Tooltip(GlCluster[i])
                    .Absolute(x, y).Size(48, 48).Center()
                    .Radius(24).Fill(buttonFill)
                    .Animate(spring)
                    .OnClick(new Msg(Act.GlNotify, GlClusterNote[i] + 1)).Disabled(!_glCluster)
                    .Begin())
                    ui.Icon(GlClusterIcons[i]).Key(1).Role(Role.Decoration).Size(20, 20).TextColor(t.Text);
            }
            string name = _glCluster ? "Close" : "More";
            ColorF mainFill = _glSolid ? t.Accent : look.Tint;
            ColorF mainText = _glSolid ? t.OnAccent : t.Text;
            using (ui.Box().Key(4).Role(Role.Button).Label(name).Tooltip(name)
                .Absolute(CentreX - 32, CentreY - 32).Size(64, 64).Center()
                .Radius(32).Fill(mainFill)
                .OnClick(new Msg(Act.GlCluster))
                .Begin())
                ui.Text(_glCluster ? "×" : "+").Key(1).Role(Role.Decoration).FontSize(26).TextColor(mainText);
        }
    }

    private static void GlSlider(Ui<Msg> ui, int key, string label, SliderState state)
    {
        using (ui.Row().Key(key).Gap(10).AlignItems(Align.Center).Begin())
        {
            ui.Text(label).Key("label").Width(44).FontSize(Look.Small);
            ui.Slider(state, new Msg(Act.None)).Key(1).LabelledBy("label").Grow();
            ui.Text($"{state.Value:F0}").Key(2).Width(26).FontSize(Look.Small).TextAlign(TextAlign.End);
        }
    }

    // Discs and words on two layers, turning while the music plays and still while it doesn't.
    private void GlPicture(Ui<Msg> ui)
    {
        using (ui.Box().Key(1).Role(Role.Decoration)
            .Pin(Align.Center, Align.Center, 0, 120).Size(1400, 1400)
            .Spin(GlTurn[0], _glPlaying)
            .Begin())
        {
            GlDisc(ui, 1, 420, 460, 260, new ColorF(1f, 0.50f, 0.10f));
            GlDisc(ui, 2, 980, 560, 300, new ColorF(0.10f, 0.75f, 0.95f));
            GlDisc(ui, 3, 700, 1020, 280, new ColorF(0.40f, 0.90f, 0.35f));
            GlDisc(ui, 4, 1100, 1060, 220, new ColorF(0.95f, 0.25f, 0.55f));
        }
        using (ui.Box().Key(2).Role(Role.Decoration)
            .Pin(Align.Center, Align.Center, 0, 120).Size(1300, 1300)
            .Spin(GlTurn[1], _glPlaying)
            .Begin())
        {
            // Light words on the night picture, deep ones on the day picture.
            bool dark = ui.Theme.IsDark;
            ColorF refraction = dark ? new ColorF(1f, 1f, 1f, 0.75f) : new ColorF(0.10f, 0.09f, 0.30f, 0.85f);
            ColorF liquid = dark ? new ColorF(1f, 0.92f, 0.3f, 0.8f) : new ColorF(0.45f, 0.05f, 0.30f, 0.85f);
            ui.Text("refraction").Key(1).Absolute(380, 480).FontSize(88).Bold().TextColor(refraction);
            ui.Text("liquid").Key(2).Absolute(600, 700).FontSize(120).Bold().TextColor(liquid);
            ui.Box().Key(3).Absolute(0, 880).Size(1300, 22).Fill(new ColorF(1f, 1f, 1f, 0.6f));
            ui.Box().Key(4).Absolute(0, 930).Size(1300, 8).Fill(new ColorF(0.05f, 0.05f, 0.05f, 0.8f));
        }
    }

    private static void GlDisc(Ui<Msg> ui, int key, float centreX, float centreY, float diameter, ColorF color)
    {
        float radius = diameter / 2;
        ui.Box().Key(key)
            .Absolute(centreX - radius, centreY - radius).Size(diameter, diameter)
            .Radius(radius).Fill(color);
    }

    private void UpdateGlass(Msg msg)
    {
        switch (msg.Action)
        {
            case Act.GlTab:
                _glTab = msg.Id;
                break;
            case Act.GlTabLook:
                _glDroplet = msg.Id == 1;
                break;
            case Act.GlLook:
                _glLook = msg.Id;
                GlassStyle preset = GlLook(Theme.Glass, _glLook);
                _glBlur.Value = preset.Blur;
                _glBend.Value = preset.Depth;
                break;
            case Act.GlSolid:
                _glSolid = !_glSolid;
                ReducedTransparency = _glSolid;
                break;
            case Act.GlPlayer:
                _glPlayer = !_glPlayer;
                break;
            case Act.GlCluster:
                _glCluster = !_glCluster;
                break;
            case Act.GlPlay:
                _glPlaying = !_glPlaying;
                break;
            case Act.GlNotify:
                // An id new each time, whose remainder by the number of notes says which note it shows: the one a
                // cluster button asked for, or the next in turn.
                int serial = _glNextNote++;
                int note = msg.Id > 0 ? msg.Id - 1 : _glNextNote % GlNotes.Length;
                _glNotes.Add((serial * GlNotes.Length) + note);
                if (_glNotes.Count > 4)
                    _glNotes.RemoveAt(0);
                break;
            case Act.GlDismiss:
                _glNotes.Remove(msg.Id);
                break;
        }
    }
}
