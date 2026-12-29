using System.Numerics;
using System.Runtime.Versioning;
using CushtyUI.Compositing;
using CushtyUI.Diagnostics;
using CushtyUI.Hosting;
using CushtyUI.Imaging;
using CushtyUI.Motion;
using CushtyUI.Platform.Wayland;
using CushtyUI.Platform.Win32;
using CushtyUI.Platform;
using CushtyUI.Rendering;
using CushtyUI.Scene;
using CushtyUI.Text;

namespace CushtyUI.Tests;

// A window opened to have the blurred desktop show through it: when it does, what the app is told, and what is drawn
// where nothing is filled.
public partial class DesktopBlurTests
{
    private sealed class BlurApp : App<SubMsg>
    {
        public readonly List<WindowChanges> Heard = [];
        public bool SaidBlurred;
        public int Renders;

        public AppWindow Own => Window;

        public override void OnWindowChanged(UiContext ui, WindowChanges changes) => Heard.Add(changes);

        protected override void Render()
        {
            Renders++;
            SaidBlurred = Window.IsBlurred;
            using (Row())
            {
                Box().Width(100).Height(100).Fill(ColorF.FromRgb(0x336699));
            }
        }

        protected override void Update(UiContext ui, SubMsg message)
        {
        }
    }

    private sealed partial class PictureApp : App
    {
        public ImageSource? Taken;

        protected override void Render()
        {
            using (Column(id: "all").Size(200, 100))
            {
                Button("Take", TakeCommand);
            }
        }

        [Command]
        private async void Take() => Taken = await PictureOf("all");
    }

    private static HeadlessHost Open(AppBase app, bool asks = true, bool render = false)
    {
        var window = new WindowOptions { Width = 300, Height = 200, DesktopBlur = asks };
        return new HeadlessHost(app, new HeadlessOptions
        {
            Window = window,
            Width = 300,
            Height = 200,
            Scale = 1,
            Render = render,
        });
    }

    [Test]
    public async Task AWindowIsBlurredOnlyWhereItAsksAndTheSystemCan()
    {
        var app = new BlurApp();
        using HeadlessHost host = Open(app);
        host.Settle();
        await Assert.That(app.Own.IsBlurred).IsFalse();
        await Assert.That(host.Compositor.ClearColor.A).IsEqualTo(1f);

        host.WindowControls.CanBlurDesktop = true;
        host.Settle();
        await Assert.That(app.Own.IsBlurred).IsTrue();
        await Assert.That(host.WindowControls.DesktopBlurred).IsTrue();
        await Assert.That(host.Compositor.ClearColor.A).IsBetween(0.5f, 0.95f);

        var plain = new BlurApp();
        using HeadlessHost other = Open(plain, asks: false);
        other.WindowControls.CanBlurDesktop = true;
        other.Settle();
        await Assert.That(plain.Own.IsBlurred).IsFalse();
        await Assert.That(other.WindowControls.DesktopBlurred).IsFalse();
        await Assert.That(other.Compositor.ClearColor.A).IsEqualTo(1f);
    }

    // The user turns transparency off in the system's settings while the app runs.
    [Test]
    public async Task TheAppHearsAndRendersAgainAsTheSystemStopsBlurring()
    {
        var app = new BlurApp();
        using HeadlessHost host = Open(app);
        host.WindowControls.CanBlurDesktop = true;
        host.Settle();
        await Assert.That(app.SaidBlurred).IsTrue();
        app.Heard.Clear();
        int renders = app.Renders;

        host.WindowControls.CanBlurDesktop = false;
        host.Settle();
        await Assert.That(app.Heard.Any(change => (change & WindowChanges.Blurred) != 0)).IsTrue();
        await Assert.That(app.Renders).IsGreaterThan(renders);
        await Assert.That(app.SaidBlurred).IsFalse();
        await Assert.That(host.WindowControls.DesktopBlurred).IsFalse();
        await Assert.That(host.Compositor.ClearColor.A).IsEqualTo(1f);
    }

    [Test]
    public async Task ReducedTransparencyTurnsItOffAndBackOn()
    {
        var app = new BlurApp();
        using HeadlessHost host = Open(app);
        host.WindowControls.CanBlurDesktop = true;
        host.Settle();
        app.ReducedTransparency = true;
        host.Pump();
        host.Settle();
        await Assert.That(app.Own.IsBlurred).IsFalse();
        await Assert.That(app.SaidBlurred).IsFalse();
        await Assert.That(host.WindowControls.DesktopBlurred).IsFalse();
        await Assert.That(host.Compositor.ClearColor.A).IsEqualTo(1f);
        await Assert.That(app.Heard[^1]).IsEqualTo(WindowChanges.Blurred);

        app.ReducedTransparency = false;
        host.Pump();
        host.Settle();
        await Assert.That(app.SaidBlurred).IsTrue();
        await Assert.That(host.WindowControls.DesktopBlurred).IsTrue();
    }

    // Software drawing, or a renderer that can't leave a part of its window clear.
    [Test]
    public async Task ARendererThatCantBeSeenThroughKeepsTheWindowSolid()
    {
        var app = new BlurApp();
        using HeadlessHost host = Open(app);
        host.WindowControls.CanBlurDesktop = true;
        app.Own.CanDrawSeeThrough = false;
        host.Pump();
        host.Settle();
        await Assert.That(app.Own.IsBlurred).IsFalse();
        await Assert.That(host.WindowControls.DesktopBlurred).IsFalse();
        await Assert.That(host.Compositor.ClearColor.A).IsEqualTo(1f);
    }

    // Behind a dark window a white page, behind a light one a black: the theme's text is still read on it.
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task TextCanBeReadOverTheBrightestAndDarkestDesktop(bool dark)
    {
        Theme theme = dark ? Theme.Dark : Theme.Light;
        using HeadlessHost host = OpenBlurred(new BlurApp { Theme = theme });
        ColorF tint = host.Compositor.ClearColor;
        float behind = dark ? 1 : 0;
        ColorF seen = new(
            (tint.R * tint.A) + (behind * (1 - tint.A)),
            (tint.G * tint.A) + (behind * (1 - tint.A)),
            (tint.B * tint.A) + (behind * (1 - tint.A)));
        await Assert.That(Contrast(theme.Text, seen)).IsGreaterThan(4.5f);
    }

    [Test]
    [Arguments(0f, 0f)]
    [Arguments(0.4f, 0.4f)]
    [Arguments(1f, 1f)]
    [Arguments(-2f, 0f)]
    [Arguments(3f, 1f)]
    public async Task TheThemeSaysHowMuchOfTheDesktopIsSeen(float asked, float drawn)
    {
        Theme theme = Theme.Light with { DesktopTint = asked };
        using HeadlessHost host = OpenBlurred(new BlurApp { Theme = theme });
        await Assert.That(host.Compositor.ClearColor.A).IsEqualTo(drawn).Within(0.001f);
        await Assert.That(host.Compositor.ClearColor.R).IsEqualTo(theme.Background.R).Within(0.001f);

        host.WindowControls.CanBlurDesktop = false;
        host.Settle();
        await Assert.That(host.Compositor.ClearColor.A).IsEqualTo(1f);
    }

    // An app's theme follows the OS until it says otherwise, and draws with one of a pair, which both take the tint.
    [Test]
    public async Task AThemeThatFollowsTheSystemGivesItsTintToBoth()
    {
        Theme theme = Theme.System with { DesktopTint = 0.6f };
        await Assert.That(theme.FollowsSystem).IsTrue();
        await Assert.That(theme.Resolve(SystemTheme.Light).DesktopTint).IsEqualTo(0.6f);
        await Assert.That(theme.Resolve(SystemTheme.Dark).DesktopTint).IsEqualTo(0.6f);
        await Assert.That(theme.Resolve(SystemTheme.Light).IsDark).IsFalse();
    }

    // An app with a slider for it: the window follows the theme as any of its colours does.
    [Test]
    public async Task AnotherTintWhileTheAppRunsIsMovedTo()
    {
        var app = new BlurApp { Theme = Theme.Dark };
        using HeadlessHost host = OpenBlurred(app);
        app.Theme = Theme.Dark with { DesktopTint = 0.5f };
        host.Pump();
        host.Advance(0.05);
        await Assert.That(host.Compositor.ClearColor.A).IsBetween(0.501f, 0.849f);
        host.Settle();
        await Assert.That(host.Compositor.ClearColor.A).IsEqualTo(0.5f).Within(0.001f);
    }

    // The outline is drawn as a filled shape under the background, which would show through one that is see-through.
    [Test]
    public async Task AnOutlineRoundAFrameOfOurOwnLeavesTheInsideClear()
    {
        FrameStyle breeze = FrameStyle.Breeze([]);
        var compositor = new Compositor { FrameStyle = breeze };
        compositor.Apply(CompositorCommand.Background(new ColorF(0.9f, 0.9f, 0.9f), 0));
        compositor.Apply(CompositorCommand.Chrome(ChromeColor.WindowText, new ColorF(0.1f, 0.1f, 0.1f), 0));
        compositor.Apply(CompositorCommand.Blurred(true, 0));
        int inset = breeze.Margin;
        compositor.Apply(CompositorCommand.Viewport(800 + (2 * inset), 600 + (2 * inset), 1, 0, inset));
        compositor.Tick(0);
        var scene = new Scene.Scene();
        compositor.BuildScene(scene, 0);
        await Assert.That(compositor.ClearColor.A).IsEqualTo(0f);

        var window = new Vector4(0, 0, 800, 600);
        QuadPrimitive background = scene.Quads[..scene.QuadCount].ToArray().Single(quad => quad.Bounds == window);
        await Assert.That(background.Background.W).IsBetween(0.5f, 0.95f);
        QuadPrimitive[] outline = [.. scene.Quads[..scene.QuadCount].ToArray()
            .Where(quad => quad.Bounds == new Vector4(-1, -1, 802, 602))];
        await Assert.That(outline).IsNotEmpty();
        await Assert.That(outline.All(quad => quad.Background.W == 0 && quad.BorderWidth > 0)).IsTrue();
    }

    [Test]
    public async Task APictureOfABlurredWindowIsClearWhereNothingIsFilled()
    {
        var app = new BlurApp();
        using HeadlessHost host = Open(app, render: true);
        host.WindowControls.CanBlurDesktop = true;
        host.Settle();
        RgbaImage picture = host.Capture();
        await Assert.That((int)picture.Pixel(50, 50)[3]).IsEqualTo(255);
        await Assert.That((int)picture.Pixel(250, 150)[3]).IsBetween(128, 242);
    }

    [Test]
    public async Task APictureAnAppTakesOfItsBlurredWindowHasTheBackgroundInIt()
    {
        var app = new PictureApp();
        using HeadlessHost host = Open(app, render: true);
        host.WindowControls.CanBlurDesktop = true;
        host.Settle();
        host.Click("Take");
        host.Settle();
        await Assert.That(host.WindowControls.DesktopBlurred).IsTrue();
        byte[] unfilled = app.Taken!.ToRgba()!.Pixel(190, 90).ToArray();
        Vector4 background = host.Compositor.Background.ToVector4() * 255;
        await Assert.That((int)unfilled[3]).IsEqualTo(255);
        await Assert.That(MathF.Abs(unfilled[0] - background.X)).IsLessThan(2);
        await Assert.That(MathF.Abs(unfilled[2] - background.Z)).IsLessThan(2);
    }

    // The system lets one thing at a time draw into a window's composition: the window's own frames give it up to a web
    // page's layers as the first page opens and take it back as the last goes.
    [Test]
    [NotInParallel("windows")]
    [SupportedOSPlatform("windows")]
    public async Task ASeeThroughWindowOnWindowsDrawsWithAndWithoutAPageInIt()
    {
        OwnRendererTests.SkipWithout(RendererBackend.D3D11);
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621))
        {
            Skip.Test("needs a Windows with a backdrop to ask for");
        }

        var bounds = new WindowBounds(null, null, 400, 240);
        using var window = new Win32Window("blur test", bounds, true, WindowFrame.System, false, desktopBlur: true);
        using var plain = new Win32Window("solid test", bounds, true, WindowFrame.System, false);
        await Assert.That(window.GetNativeSurface().SeeThrough).IsTrue();
        await Assert.That(plain.GetNativeSurface().SeeThrough).IsFalse();
        await Assert.That(plain.CanBlurDesktop).IsFalse();

        using var queue = new CommandQueue();
        var snapshot = new PresentationSnapshot();
        var clock = new SystemAnimationClock();
        var ui = new UiContext(queue, snapshot, clock);
        var options = new DesktopOptions { Renderer = RendererBackend.D3D11 };
        using var presented = new AutoResetEvent(false);
        var loop = new RenderLoop(queue, snapshot, clock, window.GetNativeSurface(), options, null)
        {
            AfterPresent = () => presented.Set(),
        };
        (int width, int height) = window.PixelSize;
        WindowEvents.Resize(ui, width, height, window.Scale, 0);
        ui.Commit();
        loop.Begin(width, height);
        var timeout = TimeSpan.FromSeconds(10);
        bool drew = presented.WaitOne(timeout);
        bool seeThrough = loop.CanBeTransparent;

        bool Draw(bool blurred)
        {
            window.SetDesktopBlur(blurred);
            ui.Send(CompositorCommand.Blurred(blurred, ui.Now));
            ui.Commit();
            return presented.WaitOne(timeout);
        }

        drew &= Draw(true);
        object page = new();
        CompositionLayers layers = CompositionLayers.For(window)!;
        layers.AddView(page);
        drew &= Draw(false) && Draw(true);
        layers.RemoveView(page);
        drew &= Draw(false) && Draw(true);
        bool stopped = loop.Stop(timeout);
        await Assert.That(loop.Error).IsNull();
        await Assert.That(stopped && drew && seeThrough).IsTrue();
    }

    // The corner's rows start where the curve is, never outside it.
    [Test]
    public async Task TheBlurStaysWithinARoundedCorner()
    {
        int[] insets = [.. Enumerable.Range(0, 8).Select(row => WaylandWindow.CornerInset(8, row))];
        await Assert.That(string.Join(" ", insets)).IsEqualTo("6 4 3 2 1 1 1 1");
        await Assert.That(WaylandWindow.CornerInset(5, 0)).IsLessThanOrEqualTo(5);
    }

    private static HeadlessHost OpenBlurred(BlurApp app)
    {
        HeadlessHost host = Open(app);
        host.WindowControls.CanBlurDesktop = true;
        host.Settle();
        return host;
    }

    private static float Contrast(ColorF one, ColorF other)
    {
        float first = Luminance(one);
        float second = Luminance(other);
        return (MathF.Max(first, second) + 0.05f) / (MathF.Min(first, second) + 0.05f);
    }

    private static float Luminance(ColorF colour) =>
        (0.2126f * Linear(colour.R)) + (0.7152f * Linear(colour.G)) + (0.0722f * Linear(colour.B));

    private static float Linear(float channel) =>
        channel <= 0.04045f ? channel / 12.92f : MathF.Pow((channel + 0.055f) / 1.055f, 2.4f);
}
