using GpuCs.Hosting;
using GpuCs.Platform;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

public readonly record struct ControlMsg(int Kind);

// A control with a timer, as an app writes one: it counts down while nothing is inside it.
internal sealed class Countdown : ControlState
{
    public readonly List<string> Heard = [];
    private double _left = 2;

    public void Start(double seconds) => _left = seconds;

    protected override void OnRendered()
    {
        if (double.IsPositiveInfinity(Due) && _left > 0 && !Inside)
        {
            Due = Now + _left;
        }
    }

    protected override void OnInside()
    {
        Heard.Add(Inside ? "in" : "out");
        if (Inside)
        {
            _left = Due - Now;
            Due = double.PositiveInfinity;
        }
        else
        {
            Due = Now + _left;
        }
    }

    protected override void OnTimer()
    {
        Heard.Add("time");
        _left = 0;
        Due = double.PositiveInfinity;
        Send();
    }

    protected override void OnClick(int part) => Heard.Add($"part {part}");
}

// Written on the primitives alone: no component is used.
internal sealed class ControlApp : UiApp<ControlMsg>
{
    public const int TimeUp = 1, Clicked = 2;
    public const int Width = 600, Height = 400;

    public readonly Countdown Countdown = new();
    public readonly List<int> Messages = [];
    public Align Across = Align.End, Down = Align.End;

    protected override void Render()
    {
        Root.Fill(Colors.Background).Pad(16).Gap(8);
        Press("Page");
        using (Column().Label("First pane").Role(Role.Group).FocusKey(new KeyChord(Keys.F6)))
        {
            Press("First a");
            Press("First b");
        }

        Element<ControlMsg> notices = Box(id: "notices", role: Role.Group, label: "Notices")
            .Direction(Axis.Column)
            .Width(120)
            .OverWindow(10)
            .Pin(Across, Down, 0, 5)
            .FocusKey(new KeyChord(Keys.F6), last: true)
            .Control(Countdown, new ControlMsg(TimeUp));
        using (CurrentUi.Open(notices))
        {
            using (Column(id: 1))
            {
                Press("Old").ClickPart(1);
            }

            using (Column(id: 2))
            {
                Press("New").ClickPart(2);
                Press("New more");
            }
        }
    }

    private Element<ControlMsg> Press(string name) =>
        Box(id: name, role: Role.Button, label: name)
            .Size(100, 24)
            .Fill(Colors.Surface)
            .OnClick(new ControlMsg(Clicked));

    protected override void Update(UiContext ctx, ControlMsg msg) => Messages.Add(msg.Kind);
}

public class ControlStateTests
{
    private static HeadlessHost Open(ControlApp app, FontLibrary fonts)
    {
        var host = new HeadlessHost(
            app, new HeadlessOptions { Width = ControlApp.Width, Height = ControlApp.Height, Fonts = fonts });
        host.Settle();
        return host;
    }

    private static string? Focused(HeadlessHost host)
    {
        foreach (SemanticNode node in host.Semantics())
        {
            if (node.Is(SemanticState.Focused))
            {
                return node.Name;
            }
        }

        return null;
    }

    [Test]
    public async Task AControlsTimerRunsAndWaitsWhileThePointerOrTheFocusIsInside()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ControlApp();
        using HeadlessHost host = Open(app, fonts);
        host.Advance(1);
        RectF shown = host.Find("New").Bounds;
        host.PointerMove(shown.X + 4, shown.Y + 4);
        host.Advance(5);
        await Assert.That(app.Messages).IsEmpty();
        host.PointerMove(300, 200);
        host.Focus("New");
        host.Advance(5);
        await Assert.That(app.Messages).IsEmpty();
        host.Focus("Page");
        host.Advance(0.5);
        await Assert.That(app.Messages).IsEmpty();
        host.Advance(1);
        await Assert.That(string.Join(", ", app.Messages)).IsEqualTo($"{ControlApp.TimeUp}");
        await Assert.That(app.Countdown.Heard[^1]).IsEqualTo("time");
        host.Advance(5);
        await Assert.That(app.Messages.Count).IsEqualTo(1);
    }

    [Test]
    public async Task AClickSaysWhichPartItWasHoweverItWasMade()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ControlApp();
        using HeadlessHost host = Open(app, fonts);
        host.Click("Old");
        host.Focus("New");
        host.Key(Keys.Space);
        host.Click("New more"); // a button of the control's that says nothing
        host.Click("Page");     // and one outside it
        string parts = string.Join(", ", app.Countdown.Heard.Where(heard => heard.StartsWith("part ")));
        await Assert.That(parts).IsEqualTo("part 1, part 2");
        await Assert.That(app.Messages.Count(message => message == ControlApp.Clicked)).IsEqualTo(4);
    }

    [Test]
    public async Task AFocusKeyGoesRoundTheAreasAndBack()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ControlApp();
        using HeadlessHost host = Open(app, fonts);
        host.Focus("Page");
        var order = new List<string?>();
        for (int i = 0; i < 4; i++)
        {
            host.Key(Keys.F6);
            order.Add(Focused(host));
        }

        // The notices take the last one's first button; from the last area the focus goes back where it was.
        await Assert.That(string.Join(", ", order)).IsEqualTo("First a, New, Page, First a");
    }

    [Test]
    [Arguments(Align.End, Align.End, 470, 323)]
    [Arguments(Align.Start, Align.Start, 10, 15)]
    [Arguments(Align.Center, Align.Start, 240, 15)]
    public async Task AnElementOverTheWindowIsWhereItsPinSays(Align across, Align down, float x, float y)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ControlApp { Across = across, Down = down };
        using HeadlessHost host = Open(app, fonts);
        RectF bounds = host.Find("Notices").Bounds;
        await Assert.That((bounds.X, bounds.Y, bounds.Width, bounds.Height)).IsEqualTo((x, y, 120f, 72f));
    }
}
