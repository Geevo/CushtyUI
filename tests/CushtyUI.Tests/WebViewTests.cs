using CushtyUI.Compositing;
using CushtyUI.Hosting;
using CushtyUI.Motion;
using CushtyUI.Platform;
using CushtyUI.Platform.Linux;
using CushtyUI.Scene;
using CushtyUI.Text.FreeType;

namespace CushtyUI.Tests;

/// <summary>
/// The web view: what it shows with no engine (headless, or none on the system), and with a stand-in engine where its
/// native view is placed, cut round the popups over it, hidden with the window, given the keyboard and handing it
/// back. No test loads a page off the network.
/// </summary>
public class WebViewTests
{
    private enum Act { Show, Toggle, Changed, Pick, Ask }

    private sealed class BrowserApp : App<Act>
    {
        public readonly WebViewState Web = new("https://cushtyui.test/start");
        public bool Shown = true;
        public bool MenuOpen;
        public bool Badges;
        public bool Scrolled; // all of it in a scroller, a screen down
        public bool Asking; // a dialog open over the page
        public bool AskOnChange; // the page's news opens the dialog, the pointer where it was
        public int Changes;

        protected override void Render()
        {
            Root.Pad(16).Gap(8);
            using var page = Column(id: "page").Gap(8).Grow();
            if (Scrolled)
            {
                page.ScrollY();
                Box(role: Role.Decoration).Height(500);
            }

            if (Badges)
            {
                Box(role: Role.Image, label: "Glow under").Absolute(20, 60).Size(40, 40); // drawn before: under it
            }

            using (Row().Gap(8))
            {
                Button("Show", Act.Show, id: 1);
                using (Within(Button("Places", Act.Toggle, id: 2)))
                {
                    if (MenuOpen)
                    {
                        using (Menu(id: "menu").OnDismiss(Act.Toggle))
                        {
                            MenuItem("Home", Act.Pick, id: 1);
                            MenuItem("Away", Act.Pick, id: 2);
                        }
                    }
                }
            }

            if (Shown)
            {
                WebView(Web, Act.Changed, id: "web").FillWidth().Height(200);
            }

            Button("After", Act.Pick, id: 3);
            Button("Ask", Act.Ask, id: 4);
            if (Scrolled)
            {
                Box(role: Role.Decoration).Height(500);
            }

            if (Badges)
            {
                Box(role: Role.Image, label: "Badge over").Absolute(100, 80).Size(30, 30); // drawn after: over it
            }

            if (Asking)
            {
                using (Dialog().OnDismiss(Act.Ask).Label("Asked"))
                {
                    Button("Close", Act.Ask);
                }
            }
        }

        protected override void Update(UiContext ui, Act message)
        {
            switch (message)
            {
                case Act.Show:
                    Shown = !Shown;
                    break;
                case Act.Toggle:
                    MenuOpen = !MenuOpen;
                    break;
                case Act.Changed:
                    Changes++;
                    Asking |= AskOnChange;
                    break;
                case Act.Ask:
                    Asking = !Asking;
                    break;
            }
        }
    }

    private class FakeView : INativeView, IWebView
    {
        public RectF Bounds, Shown;
        public RectF[] Covers = [];
        public bool Visible;
        public int Places, Visual;
        public bool UnderModal;
        public readonly List<string> Calls = [];
        public NativeViewNews News;
        public INativeViewSite? Site;

        public NativeViewPresentation Presentation { get; set; }

        public void Place(int visual, RectF bounds, RectF shown, ReadOnlySpan<RectF> covers, bool visible)
        {
            Visual = visual;
            Bounds = bounds;
            Shown = shown;
            Covers = covers.ToArray();
            Visible = visible;
            Places++;
        }

        void INativeView.UnderModal(bool under) => UnderModal = under;

        public void TakeFocus(bool forward) => Calls.Add(forward ? "focus forward" : "focus backward");

        public void GiveUpFocus() => Calls.Add("give up");


        public void UseSite(INativeViewSite site) => Site = site;

        // What the engine says happened, as it would on the app thread.
        public void Tell(NativeViewNews news)
        {
            News |= news;
            Site?.HasNews();
        }

        public NativeViewNews TakeNews()
        {
            NativeViewNews news = News;
            News = NativeViewNews.None;
            return news;
        }

        public void Navigate(string address) => Calls.Add("go " + address);

        public void ShowHtml(string html) => Calls.Add("html");

        public void GoBack() => Calls.Add("back");

        public void GoForward() => Calls.Add("forward");

        public void Reload() => Calls.Add("reload");

        public void Stop() => Calls.Add("stop");

        public virtual void PostMessage(ReadOnlySpan<char> text) => Calls.Add("post " + text.ToString());

        public void RunScript(string script) => Calls.Add("script");

        public void SetDark(bool? dark) => Calls.Add("dark " + dark);

        public WebViewFeatures Features { get; set; } = (WebViewFeatures)ushort.MaxValue;

        public void Find(string text, bool matchCase) => Calls.Add("find " + text);

        public void FindNext(bool forward) => Calls.Add(forward ? "find next" : "find previous");

        public void SetZoom(double zoom) => Calls.Add(FormattableString.Invariant($"zoom {zoom}"));

        public void Print() => Calls.Add("print");

        public void SaveAsPdf(string path) => Calls.Add("pdf " + path);

        public void SetMuted(bool muted) => Calls.Add("muted " + muted);

        public void ReadCookies(string? address) => Calls.Add("read cookies " + address);

        public void SetCookie(WebCookie cookie) => Calls.Add("set cookie " + cookie.Name);

        public void DeleteCookies(string? name, string? address) => Calls.Add("delete cookies " + name);

        public void ClearData(WebData data) => Calls.Add("clear " + data);

        public void Dispose() => Calls.Add("dispose");
    }

    // A view drawn from its frames, which the window hands its input.
    private sealed class FramesView : FakeView, INativeViewInput
    {
        public readonly List<string> Input = [];
        public bool Takes;
        public RectF CaretAt;

        public FramesView() => Presentation = NativeViewPresentation.Frames;

        // Where in the page, to the px: the semantics' bounds the test aims by are rounded, the layout isn't.
        public void Pointer(in PlatformEvent input, float x, float y) =>
            Input.Add(FormattableString.Invariant($"{input.Kind} {MathF.Round(x)} {MathF.Round(y)} {input.DeltaY}"));

        public void Key(in PlatformEvent input) => Input.Add($"{input.Kind} {input.Key}");

        public void Text(in PlatformEvent input) => Input.Add($"{input.Kind} {PlatformEvent.GetText(in input)}");

        public bool TakesText(out RectF caret)
        {
            caret = CaretAt;
            return Takes;
        }
    }

    private sealed class FakeHost(string? unavailable = null, FakeView? view = null) : IWebViewHost
    {
        public readonly FakeView View = view ?? new FakeView();
        public IWebViewEvents? Events;
        public int Made;

        public IWebView? CreateWebView(IWebViewEvents events, WebViewSettings settings, out string? why)
        {
            Made++;
            Events = events;
            why = unavailable;
            return unavailable == null ? View : null;
        }
    }

    // A host given a stand-in engine, the web view made with it (its element shown again so the page renders).
    private static HeadlessHost WithEngine(BrowserApp app, FakeHost engine, FontLibrary fonts)
    {
        var host = new HeadlessHost(app, new HeadlessOptions { Width = 600, Height = 400, Fonts = fonts });
        host.Ui.WebViews = engine;
        host.Click("Show", Role.Button);
        host.Click("Show", Role.Button);
        host.Settle();
        return host;
    }

    // Layout's fraction of a pixel against the rounded bounds the semantics report.
    private static bool Near(RectF laidOut, RectF reported) =>
        MathF.Abs(laidOut.X - reported.X) < 0.5f && MathF.Abs(laidOut.Y - reported.Y) < 0.5f
        && MathF.Abs(laidOut.Width - reported.Width) < 0.5f && MathF.Abs(laidOut.Height - reported.Height) < 0.5f;

    [Test]
    public async Task HeadlessItIsUnavailableSaysWhyAndShowsItsAddress()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new BrowserApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 600, Height = 400, Fonts = fonts });
        host.Settle();
        List<ElementProblem> problems = host.Check();
        await Assert.That(string.Join("\n", problems.Select(problem => problem.ToString()))).IsEqualTo("");
        await Assert.That(app.Web.Status).IsEqualTo(WebViewStatus.Unavailable);
        await Assert.That(app.Web.Problem).IsEqualTo("Web pages can't be shown here");
        await Assert.That(host.Find("Web pages can't be shown here", Role.None).Bounds.Width).IsGreaterThan(0);
        SemanticNode page = host.Find("Web page", Role.Group);
        await Assert.That(page.Is(SemanticState.Focusable)).IsTrue();
        await Assert.That(host.Find("https://cushtyui.test/start", Role.None).Bounds.Width).IsGreaterThan(0);
    }

    [Test]
    public async Task WithNoEngineItSaysWhyAndTheAppGoesOn()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new BrowserApp();
        var engine = new FakeHost("No web engine here.");
        using HeadlessHost host = WithEngine(app, engine, fonts);
        await Assert.That(app.Web.Status).IsEqualTo(WebViewStatus.Unavailable);
        await Assert.That(engine.Made).IsEqualTo(1);
        await Assert.That(host.Find("No web engine here.", Role.None).Bounds.Width).IsGreaterThan(0);
        host.Click("After", Role.Button);
        await Assert.That(engine.Made).IsEqualTo(1);
    }

    [Test]
    public async Task ItIsPlacedOnItsElementAndHiddenWhenTheElementGoes()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new BrowserApp();
        var engine = new FakeHost();
        using HeadlessHost host = WithEngine(app, engine, fonts);
        FakeView view = engine.View;
        RectF element = host.Find("Web page", Role.Group).Bounds;
        await Assert.That(view.Visible).IsTrue();
        await Assert.That(Near(view.Bounds, element)).IsTrue().Because($"{view.Bounds} on {element}");
        await Assert.That(Near(view.Shown, element)).IsTrue().Because($"{view.Shown} on {element}");
        await Assert.That(view.Covers.Length).IsEqualTo(0);
        await Assert.That(view.Site).IsNotNull();

        host.Click("Show", Role.Button);
        host.Settle();
        await Assert.That(view.Visible).IsFalse();
    }

    // Where the frame drawn now leaves the system to draw (the page between the window's layers).
    private static HolePrimitive[] Holes(HeadlessHost host)
    {
        var scene = new CushtyUI.Scene.Scene();
        host.Compositor.BuildScene(scene, host.Now);
        return scene.Holes?.Of(scene).ToArray() ?? [];
    }

    [Test]
    public async Task APageDrawnBetweenTheWindowsLayersIsAHoleInTheFrameWhileItsElementShowsIt()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new BrowserApp();
        var engine = new FakeHost();
        engine.View.Presentation = NativeViewPresentation.Layered;
        using HeadlessHost host = WithEngine(app, engine, fonts);
        FakeView view = engine.View;
        HolePrimitive[] holes = Holes(host);
        RectF element = host.Find("Web page", Role.Group).Bounds;
        await Assert.That(holes.Length).IsEqualTo(1);
        await Assert.That(holes[0].Id).IsEqualTo(view.Visual).Because("the view is told the visual it's drawn in");
        var hole = new RectF(holes[0].Bounds.X, holes[0].Bounds.Y, holes[0].Bounds.Z, holes[0].Bounds.W);
        await Assert.That(Near(hole, element)).IsTrue().Because($"{hole} on {element}");

        // Its engine draws it some other way now (or failed): the element is drawn as any other again.
        view.Presentation = NativeViewPresentation.Window;
        host.Click("Places", Role.Button);
        host.Settle();
        await Assert.That(Holes(host).Length).IsEqualTo(0);
    }

    [Test]
    public async Task APageDrawnFromFramesIsHandedThePointerTheKeysAndTheTypingAndSaysWhatItShows()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new BrowserApp();
        var view = new FramesView();
        var engine = new FakeHost(view: view);
        using HeadlessHost host = WithEngine(app, engine, fonts);
        RectF element = host.Find("Web page", Role.Group).Bounds;
        engine.Events!.CursorChanged(PointerCursor.Text); // over a field in the page
        view.Tell(NativeViewNews.Changed);
        host.Settle();

        // A click in it: the page has it where it is in the page, and the element the focus, so the keyboard.
        host.Click(element.X + 30, element.Y + 40);
        await Assert.That(view.Input).Contains("PointerDown 30 40 0").And.Contains("PointerUp 30 40 0");
        await Assert.That(view.Calls).Contains("focus forward");
        await Assert.That(host.TextInput.Cursor).IsEqualTo(PointerCursor.Text).Because("the page's own pointer");

        // The wheel is the page's, and so are keys and typing while it has the keyboard.
        host.Wheel(element.X + 30, element.Y + 40, 0, 120);
        host.Key('a');
        host.Type("hi");
        await Assert.That(view.Input).Contains("Wheel 30 40 120");
        await Assert.That(view.Input).Contains("KeyDown 97").And.Contains("KeyUp 97").And.Contains("TextInput hi");

        // A field in the page takes text: the window's input method is turned on, at the page's caret.
        view.Takes = true;
        view.CaretAt = new RectF(10, 20, 2, 18);
        view.Site!.HasNews();
        host.Settle();
        await Assert.That(host.TextInput.Active).IsTrue();
        await Assert.That(Near(host.TextInput.Area, new RectF(element.X + 10, element.Y + 20, 2, 18))).IsTrue()
            .Because($"{host.TextInput.Area}");

        // The focus elsewhere: the keys are the window's again, and the pointer leaving the page is told so.
        host.Click("After", Role.Button);
        view.Input.Clear();
        host.Key('b');
        await Assert.That(view.Input).DoesNotContain("KeyDown 98");
        await Assert.That(view.Calls).Contains("give up");
    }

    [Test]
    public async Task UnderADialogThePageHasNoPointerOrKeysTillItCloses()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new BrowserApp { AskOnChange = true };
        var view = new FramesView();
        var engine = new FakeHost(view: view);
        using HeadlessHost host = WithEngine(app, engine, fonts);
        RectF element = host.Find("Web page", Role.Group).Bounds;
        float x = element.X + 30;
        float y = element.Y + 40;
        host.Click(x, y); // the pointer over the page, and the keyboard in it

        // The page asks for a dialog: it opens with the pointer still over the page, which is told it left.
        view.Input.Clear();
        view.Tell(NativeViewNews.Changed);
        host.Settle();
        await Assert.That(app.Asking).IsTrue();
        await Assert.That(view.UnderModal).IsTrue();
        await Assert.That(string.Join(", ", view.Input)).IsEqualTo("PointerLeave 0 0 0");

        // Moves, presses, the wheel and keys over it while the dialog is open: none reach the page.
        view.Input.Clear();
        host.PointerMove(x + 5, y);
        host.Click(x, y);
        host.Wheel(x, y, 0, 120);
        host.Key('a');
        await Assert.That(view.Input).IsEmpty();

        // Closed: the next move over the page is the page's again.
        host.Click("Close", Role.Button);
        host.Settle();
        await Assert.That(view.UnderModal).IsFalse();
        host.PointerMove(x, y);
        await Assert.That(view.Input).Contains("PointerMove 30 40 0");
    }

    [Test]
    public async Task APageLeftFadesWithItsElementAsTheHoleItWasDrawnIn()
    {
        Compositor.DrawHoles();
        var compositor = new Compositor();
        var scene = new CushtyUI.Scene.Scene();
        compositor.Apply(CompositorCommand.Viewport(800, 600, 1, 0));
        compositor.Apply(CompositorCommand.Create(7, 0));
        compositor.Apply(CompositorCommand.Set(7, VisualProperty.Bounds, new(0, 0, 400, 300), 0));
        compositor.Apply(CompositorCommand.Hole(7, true, 0));
        compositor.Tick(0);

        // Its element goes with a fade, as a page left does, and the view lets go of its hole after.
        compositor.Apply(CompositorCommand.Retire(7, 0, new SpringSpec(0.2, 0), fadeOut: true));
        compositor.Apply(CompositorCommand.Hole(7, false, 0));
        double time = 0.05;
        compositor.Tick(time);
        compositor.BuildScene(scene, time);
        HolePrimitive[] fading = scene.Holes?.Of(scene).ToArray() ?? [];
        for (int frame = 0; frame < 200 && compositor.RetiringVisualCount > 0; frame++)
        {
            time += 1 / 60.0;
            compositor.Tick(time);
            compositor.BuildScene(scene, time);
        }

        scene = new CushtyUI.Scene.Scene();
        compositor.BuildScene(scene, time);
        await Assert.That(fading.Length).IsEqualTo(1);
        await Assert.That(fading[0].Id).IsEqualTo(7).Because("the view knows its hole by the id it was given");
        await Assert.That(fading[0].Opacity).IsGreaterThan(0f).And.IsLessThan(1f);
        await Assert.That(scene.Holes?.Of(scene).Length ?? 0).IsEqualTo(0);
    }

    [Test]
    public async Task AFadingGroupWithAPageInItFadesEachPartRatherThanSplittingALayerAcrossThePage()
    {
        static bool Faded(bool page)
        {
            var scene = new CushtyUI.Scene.Scene();
            int group = scene.BeginLayer();
            scene.AddQuad() = Quad(0, 0, 200, 200, 0) with { Clip = new(0, 0, 800, 600) };
            if (page)
            {
                (scene.Holes ??= new SceneHoles()).Add(scene, new HolePrimitive { Id = 1, Opacity = 1 });
            }

            scene.AddQuad() = Quad(20, 20, 100, 30, 0) with { Clip = new(0, 0, 800, 600) }; // a bar over the page
            return scene.EndLayer(group, 0.5f) || scene.Quads[1].Opacity != 0.5f;
        }

        await Assert.That(Faded(page: false)).IsTrue().Because("overlapping parts fade as one layer");
        await Assert.That(Faded(page: true)).IsFalse().Because("the bar over the page stays over it, faded");
    }

    [Test]
    public async Task ASignInSaysTheSitesRealmNotItsWholeChallenge()
    {
        await Assert.That(WebSignInRequest.RealmOf("Basic realm=\"Staff only\"")).IsEqualTo("Staff only");
        await Assert.That(WebSignInRequest.RealmOf("Digest REALM=\"a\", nonce=\"b\"")).IsEqualTo("a");
        await Assert.That(WebSignInRequest.RealmOf("Negotiate")).IsEqualTo("Negotiate");
    }

    [Test]
    public async Task TheLayerOverThePageIsLeftAsItIsWhileWhatsDrawnInItStaysTheSame()
    {
        var layer = new CushtyUI.Graphics.D3D11.D3D11Renderer.OverLayer();
        QuadPrimitive[] bar = [Quad(0, 0, 200, 40, 0), Quad(10, 10, 60, 20, 1)];
        TransformPrimitive[] transforms = [default, Moved(0), Moved(0)];
        (int, int, int) atlases = (1, 1, 1);

        bool first = layer.Same(bar, transforms, 1, atlases);
        bool again = layer.Same(bar, transforms, 1, atlases);
        transforms[2] = Moved(30); // the page's own transform moves under the bar: not one the bar is drawn in
        bool pageMoved = layer.Same(bar, transforms, 1, atlases);
        transforms[1] = Moved(5);
        bool barMoved = layer.Same(bar, transforms, 1, atlases);
        bar[0].Background = new System.Numerics.Vector4(1, 0, 0, 1);
        bool recoloured = layer.Same(bar, transforms, 1, atlases);
        bool rescaled = layer.Same(bar, transforms, 2, atlases);
        bool newGlyphs = layer.Same(bar, transforms, 2, (2, 1, 1));
        layer.Forget();
        bool forgotten = layer.Same(bar, transforms, 2, (2, 1, 1));
        bar[1].Glass = 1;
        bool glass = layer.Same(bar, transforms, 2, (2, 1, 1)) || layer.Same(bar, transforms, 2, (2, 1, 1));

        await Assert.That(first).IsFalse();
        await Assert.That(again).IsTrue();
        await Assert.That(pageMoved).IsTrue();
        await Assert.That(barMoved).IsFalse();
        await Assert.That(recoloured).IsFalse();
        await Assert.That(rescaled).IsFalse();
        await Assert.That(newGlyphs).IsFalse();
        await Assert.That(forgotten).IsFalse();
        await Assert.That(glass).IsFalse(); // glass blurs the page changing under it: drawn every frame
    }

    private static QuadPrimitive Quad(float x, float y, float width, float height, int transform) => new()
    {
        Bounds = new System.Numerics.Vector4(x, y, width, height),
        Background = new System.Numerics.Vector4(0, 0, 0, 1),
        Opacity = 1,
        Transform = transform,
    };

    private static TransformPrimitive Moved(float y) =>
        TransformPrimitive.From(System.Numerics.Matrix3x2.CreateTranslation(0, y), new RectF(0, 0, 800, 600));

    [Test]
    public async Task APageInAWindowOfItsOwnLeavesNoHole()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new BrowserApp();
        var engine = new FakeHost();
        using HeadlessHost host = WithEngine(app, engine, fonts);
        await Assert.That(engine.View.Visible).IsTrue();
        await Assert.That(Holes(host).Length).IsEqualTo(0);
    }

    [Test]
    public async Task AMenuOverItIsCutOut()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new BrowserApp();
        var engine = new FakeHost();
        using HeadlessHost host = WithEngine(app, engine, fonts);
        host.Click("Places", Role.Button);
        host.Settle();
        RectF item = host.Find("Away", Role.MenuItem).Bounds;
        await Assert.That(engine.View.Covers.Length).IsEqualTo(1);
        RectF cover = engine.View.Covers[0];
        bool coversItem = cover.X <= item.X && cover.Right >= item.Right && cover.Bottom >= item.Bottom;
        await Assert.That(coversItem).IsTrue().Because($"{cover} round {item}");
        await Assert.That(cover.Y).IsEqualTo(engine.View.Shown.Y).Because("cut where it meets the page");

        host.Key(Keys.Escape);
        host.Settle();
        await Assert.That(engine.View.Covers.Length).IsEqualTo(0);
    }

    // A menu in a scrolled page is cut where it's drawn, scrolled as the page is, not where its layout put it.
    [Test]
    public async Task AMenuInAScrolledPageIsCutWhereItIsDrawn()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new BrowserApp { Scrolled = true };
        var engine = new FakeHost();
        using HeadlessHost host = WithEngine(app, engine, fonts);
        host.Wheel(100, 300, 0, 450);
        host.Settle();
        host.Click("Places", Role.Button);
        host.Settle();
        RectF item = host.Find("Away", Role.MenuItem).Bounds;
        await Assert.That(engine.View.Covers.Length).IsEqualTo(1);
        RectF cover = engine.View.Covers[0];
        bool coversItem = cover.X <= item.X && cover.Right >= item.Right && cover.Bottom >= item.Bottom
            && cover.Y <= item.Bottom;
        await Assert.That(coversItem).IsTrue().Because($"{cover} round {item}");
    }

    [Test]
    public async Task ADialogOverThePageTakesItsInputTillItCloses()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new BrowserApp();
        var engine = new FakeHost();
        using HeadlessHost host = WithEngine(app, engine, fonts);
        await Assert.That(engine.View.UnderModal).IsFalse();
        host.Click("Ask", Role.Button);
        host.Settle();
        await Assert.That(engine.View.UnderModal).IsTrue();
        host.Click("Close", Role.Button);
        host.Settle();
        await Assert.That(engine.View.UnderModal).IsFalse();
    }

    [Test]
    public async Task OnlyWhatIsPinnedOverItIsCutOutNotWhatIsUnder()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new BrowserApp { Badges = true };
        var engine = new FakeHost();
        using HeadlessHost host = WithEngine(app, engine, fonts);
        RectF badge = host.Find("Badge over", Role.Image).Bounds;
        await Assert.That(engine.View.Covers.Length).IsEqualTo(1);
        await Assert.That(Near(engine.View.Covers[0], badge)).IsTrue().Because($"{engine.View.Covers[0]}");
    }

    [Test]
    public async Task ItIsHiddenWhileTheWindowIsMinimized()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new BrowserApp();
        var engine = new FakeHost();
        using HeadlessHost host = WithEngine(app, engine, fonts);
        host.Window.State = WindowState.Minimized;
        host.Settle();
        await Assert.That(engine.View.Visible).IsFalse();

        host.Window.State = WindowState.Normal;
        host.Settle();
        await Assert.That(engine.View.Visible).IsTrue();
    }

    [Test]
    public async Task TabGivesItTheKeyboardAndItHandsItBackAtItsEnds()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new BrowserApp();
        var engine = new FakeHost();
        using HeadlessHost host = WithEngine(app, engine, fonts);
        FakeView view = engine.View;
        host.Click("Places", Role.Button);
        host.Key(Keys.Escape);
        host.Settle();
        view.Calls.Clear();

        host.Key(Keys.Tab);
        host.Settle();
        await Assert.That(host.Focused?.Name).IsEqualTo("Web page");
        await Assert.That(string.Join(", ", view.Calls)).IsEqualTo("focus forward");

        // Tab past the page's last link: the view says so, and the focus goes on to the next control.
        view.Tell(NativeViewNews.LeftForward);
        host.Pump();
        host.Settle();
        await Assert.That(host.Focused?.Name).IsEqualTo("After");

        host.Key(Keys.Tab, KeyModifiers.Shift);
        host.Settle();
        await Assert.That(view.Calls[^1]).IsEqualTo("focus backward");

        host.Key(Keys.Tab, KeyModifiers.Shift);
        host.Settle();
        await Assert.That(view.Calls[^1]).IsEqualTo("give up");
    }

    [Test]
    public async Task AClickInThePageMovesTheFocusToItAndItsNewsRendersThePage()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new BrowserApp();
        var engine = new FakeHost();
        using HeadlessHost host = WithEngine(app, engine, fonts);
        engine.View.Tell(NativeViewNews.Focused | NativeViewNews.Changed);
        host.Pump();
        host.Settle();
        await Assert.That(host.Focused?.Name).IsEqualTo("Web page");
        await Assert.That(app.Changes).IsEqualTo(1);
    }

    [Test]
    public async Task AShortcutOfTheWindowIsOneTheViewPassesOn()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new BrowserApp();
        var engine = new FakeHost();
        using HeadlessHost host = WithEngine(app, engine, fonts);
        INativeViewSite site = engine.View.Site!;
        await Assert.That(site.IsShortcut('q', KeyModifiers.Ctrl)).IsFalse();
    }

    [Test]
    public async Task WhatTheAppAsksBeforeTheEngineStartsIsDoneAsItStarts()
    {
        var state = new WebViewState();
        var engine = new FakeHost();
        state.Navigate("https://cushtyui.test/first");
        await Assert.That(state.Address).IsEqualTo("https://cushtyui.test/first");
        state.Start(engine, dark: false);
        await Assert.That(state.Status).IsEqualTo(WebViewStatus.Starting);
        await Assert.That(engine.View.Calls).DoesNotContain("go https://cushtyui.test/first");

        ((IWebViewEvents)state).Started();
        await Assert.That(state.Status).IsEqualTo(WebViewStatus.Running);
        await Assert.That(engine.View.Calls).Contains("go https://cushtyui.test/first");

        state.ShowHtml("<p>hi</p>");
        state.PostMessage("ping");
        await Assert.That(engine.View.Calls).Contains("html");
        await Assert.That(engine.View.Calls).Contains("post ping");
    }

    [Test, NotInParallel] // allocation counters
    public async Task AMessageFormattedForThePageIsWrittenInPlaceWithNoStringMade()
    {
        var state = new WebViewState();
        var engine = new QuietHost();
        state.Start(engine, dark: false);
        ((IWebViewEvents)state).Started();
        for (int count = 0; count < 3; count++)
        {
            state.PostMessage($"Heard you {count} times, {count / 2.0:F1} a second."); // warm-up
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int count = 0; count < 100; count++)
        {
            state.PostMessage($"Heard you {count} times, {count / 2.0:F1} a second.");
        }

        long made = GC.GetAllocatedBytesForCurrentThread() - before;
        state.PostMessage($"Heard you {7} times and {"more"} besides, {new string('x', 300)}.");
        string expected = "Heard you 7 times and more besides, " + new string('x', 300) + ".";
        await Assert.That(engine.View.Last).IsEqualTo(expected);
        await Assert.That(made).IsEqualTo(0);
    }

    // An engine whose view keeps only the last message, as characters, so posting makes nothing.
    private sealed class QuietHost : IWebViewHost
    {
        public readonly QuietView View = new();

        public IWebView? CreateWebView(IWebViewEvents events, WebViewSettings settings, out string? why)
        {
            why = null;
            return View;
        }
    }

    private sealed class QuietView : FakeView
    {
        private readonly char[] _last = new char[1024];
        private int _length;

        public string Last => new(_last, 0, _length);

        public override void PostMessage(ReadOnlySpan<char> text)
        {
            text.CopyTo(_last);
            _length = text.Length;
        }
    }

    [Test]
    public async Task ThePageSaysWhatHappensAndTheAppReadsItBack()
    {
        var state = new WebViewState();
        IWebViewEvents events = state;
        state.Start(new FakeHost(), dark: true);
        events.Started();
        events.LoadingChanged(true, null);
        await Assert.That(state.IsLoading).IsTrue();
        events.AddressChanged("https://cushtyui.test/page");
        events.TitleChanged("A page");
        events.HistoryChanged(true, false);
        events.LoadingChanged(false, "The site can't be reached.");
        await Assert.That(state.Address).IsEqualTo("https://cushtyui.test/page");
        await Assert.That(state.Title).IsEqualTo("A page");
        await Assert.That(state.CanGoBack).IsTrue();
        await Assert.That(state.CanGoForward).IsFalse();
        await Assert.That(state.IsLoading).IsFalse();
        await Assert.That(state.Error).IsEqualTo("The site can't be reached.");

        events.MessageReceived("one");
        events.MessageReceived("two");
        await Assert.That(state.TryTakeMessage(out string first)).IsTrue();
        await Assert.That(first).IsEqualTo("one");
        await Assert.That(state.TryTakeMessage(out string second)).IsTrue();
        await Assert.That(second).IsEqualTo("two");
        await Assert.That(state.TryTakeMessage(out _)).IsFalse();

        events.Failed("The engine stopped.");
        await Assert.That(state.Status).IsEqualTo(WebViewStatus.Unavailable);
        await Assert.That(state.Problem).IsEqualTo("The engine stopped.");
    }

    [Test]
    public async Task TheAppDecidesWhereThePageGoes()
    {
        var state = new WebViewState
        {
            AllowNavigation = address => !address.Contains("blocked", StringComparison.Ordinal),
        };
        IWebViewEvents events = state;
        await Assert.That(events.NavigationStarting("https://cushtyui.test/fine", true, WebNavigationKind.New))
            .IsTrue();
        await Assert.That(events.NavigationStarting("https://cushtyui.test/blocked", true, WebNavigationKind.New))
            .IsFalse();
        await Assert.That(events.NewWindowRequested("https://cushtyui.test/popup")).IsFalse();
        state.NewWindow = address => true;
        await Assert.That(events.NewWindowRequested("https://cushtyui.test/popup")).IsTrue();
    }

    [Test]
    public async Task OnlyWebAddressesAreShownUnlessTheAppSaysSo()
    {
        var plain = new WebViewSettings();
        await Assert.That(plain.Allows("https://cushtyui.test/")).IsTrue();
        await Assert.That(plain.Allows("HTTP://cushtyui.test/")).IsTrue();
        await Assert.That(plain.Allows("about:blank")).IsTrue();
        await Assert.That(plain.Allows("data:text/html,hi")).IsTrue();
        await Assert.That(plain.Allows("file:///C:/secret.txt")).IsFalse();
        await Assert.That(plain.Allows("ms-settings:privacy")).IsFalse();
        await Assert.That(plain.Allows("javascript:alert(1)")).IsFalse();
        await Assert.That(plain.Allows("myapp://open")).IsFalse();
        await Assert.That(plain.Allows("no scheme")).IsFalse();

        var opened = new WebViewSettings { Files = true, Schemes = ["myapp"] };
        await Assert.That(opened.Allows("file:///C:/page.html")).IsTrue();
        await Assert.That(opened.Allows("myapp://open")).IsFalse();
        await Assert.That(opened.IsOwnScheme("MyApp://open")).IsTrue();
        await Assert.That(opened.IsOwnScheme("https://cushtyui.test/")).IsFalse();
    }

    // A state with a running stand-in engine, and the engine's side of it.
    private static (WebViewState State, IWebViewEvents Events, FakeView View) Running(WebViewSettings? settings = null)
    {
        var state = new WebViewState("https://cushtyui.test/start", settings);
        var engine = new FakeHost();
        state.Start(engine, dark: false);
        ((IWebViewEvents)state).Started();
        return (state, state, engine.View);
    }

    // A page opening as the engine says it: starting, then its address and title.
    private static void Opens(IWebViewEvents events, string address, WebNavigationKind kind, string title)
    {
        _ = events.NavigationStarting(address, false, kind);
        events.AddressChanged(address);
        events.TitleChanged(title);
    }

    [Test]
    public async Task TheHistoryFollowsThePagesOpenedAndTheStepsThroughThem()
    {
        (WebViewState state, IWebViewEvents events, FakeView view) = Running();
        Opens(events, "https://cushtyui.test/one", WebNavigationKind.New, "One");
        Opens(events, "https://cushtyui.test/two", WebNavigationKind.New, "Two");
        Opens(events, "https://cushtyui.test/three", WebNavigationKind.New, "Three");
        await Assert.That(state.History.Count).IsEqualTo(3);
        await Assert.That(state.HistoryIndex).IsEqualTo(2);
        await Assert.That(state.History[1]).IsEqualTo(new WebHistoryEntry("https://cushtyui.test/two", "Two"));

        state.GoBack();
        Opens(events, "https://cushtyui.test/two", WebNavigationKind.BackOrForward, "Two");
        await Assert.That(state.HistoryIndex).IsEqualTo(1);
        Opens(events, "https://cushtyui.test/two", WebNavigationKind.Reload, "Two");
        await Assert.That(state.History.Count).IsEqualTo(3);

        state.GoTo(0);
        await Assert.That(view.Calls).Contains("script");
        Opens(events, "https://cushtyui.test/one", WebNavigationKind.BackOrForward, "One");
        await Assert.That(state.HistoryIndex).IsEqualTo(0);

        // A new page from the middle drops those after it, as a browser does.
        Opens(events, "https://cushtyui.test/four", WebNavigationKind.New, "Four");
        await Assert.That(string.Join(", ", state.History.Select(entry => entry.Title))).IsEqualTo("One, Four");
        await Assert.That(state.HistoryIndex).IsEqualTo(1);
    }

    [Test]
    public async Task ADownloadWaitsForTheAppToSayWhereItGoes()
    {
        (WebViewState state, IWebViewEvents events, _) = Running(new WebViewSettings { Asks = WebAsks.Downloads });
        string? answered = "none yet";
        var download = new WebDownload("https://cushtyui.test/report.csv", "report.csv", "text/csv", 120, "")
        {
            Status = WebDownloadStatus.Asking,
            Answer = (_, path) => answered = path,
        };
        events.DownloadStarted(download);
        await Assert.That(state.Downloads.Count).IsEqualTo(1);
        await Assert.That(state.Downloads[0].Name).IsEqualTo("report.csv");

        download.SaveTo("C:/saved/report.csv");
        await Assert.That(answered).IsEqualTo("C:/saved/report.csv");
        await Assert.That(download.Status).IsEqualTo(WebDownloadStatus.Running);

        state.ForgetDownload(download); // still running: kept
        await Assert.That(state.Downloads.Count).IsEqualTo(1);
        download.Status = WebDownloadStatus.Done;
        events.DownloadChanged(download);
        state.ForgetDownload(download);
        await Assert.That(state.Downloads.Count).IsEqualTo(0);
    }

    [Test]
    public async Task WhatThePageAsksWaitsForTheAppAndIsRefusedWhenTheViewGoes()
    {
        (WebViewState state, IWebViewEvents events, _) = Running();
        var answers = new List<string>();
        var camera = new WebPermissionRequest(
            "https://cushtyui.test/", WebPermission.Camera, true, allow => answers.Add("camera " + allow));
        var location = new WebPermissionRequest(
            "https://cushtyui.test/", WebPermission.Location, false, allow => answers.Add("location " + allow));
        events.PermissionRequested(camera);
        events.PermissionRequested(location);
        await Assert.That(state.PermissionRequests.Count).IsEqualTo(2);
        state.PermissionRequests[0].Allow();
        await Assert.That(state.PermissionRequests.Count).IsEqualTo(1);
        await Assert.That(state.PermissionRequests[0].Kind).IsEqualTo(WebPermission.Location);

        events.CertificateError(new WebCertificateError(
            "https://self-signed.cushtyui.test/", "The certificate isn't trusted.", null, null,
            goOn => answers.Add("certificate " + goOn)));
        events.SignInRequested(new WebSignInRequest(
            "https://cushtyui.test/private", "Staff", (name, _) => answers.Add("sign in " + name)));
        var menu = new WebContextMenu(
            10, 20, WebMenuTarget.Link, "https://cushtyui.test/a", null, null,
            [new WebMenuCommand(7, "copyLinkLocation", "Copy link", true, false, false)],
            command => answers.Add("menu " + command));
        events.ContextMenuRequested(menu);
        await Assert.That(state.SignIn!.Realm).IsEqualTo("Staff");
        state.SignIn!.SignIn("ada", "secret");
        await Assert.That(state.SignIn).IsNull();
        state.ContextMenu!.Run(state.ContextMenu.Commands[0]);
        await Assert.That(state.ContextMenu).IsNull();

        state.Dispose(); // what still waits is refused, not left hanging in the engine
        await Assert.That(string.Join("; ", answers))
            .IsEqualTo("camera True; sign in ada; menu 7; location False; certificate False");
    }

    [Test]
    public async Task TheAppsCallsReachTheEngineAndWhatItSaysBackIsKept()
    {
        (WebViewState state, IWebViewEvents events, FakeView view) = Running();
        state.Find("gpu");
        state.FindNext();
        state.FindPrevious();
        events.FindChanged(4, 2);
        await Assert.That(state.FindMatches).IsEqualTo(4);
        await Assert.That(state.FindActive).IsEqualTo(2);
        state.StopFinding();
        await Assert.That(state.FindMatches).IsEqualTo(0);
        state.FindNext(); // nothing found: nothing asked

        state.SetZoom(9);
        await Assert.That(state.Zoom).IsEqualTo(5);
        state.SaveAsPdf("C:/out/page.pdf");
        await Assert.That(state.PdfStatus).IsEqualTo(WebPdfStatus.Saving);
        events.PdfSaved("C:/out/page.pdf", true);
        await Assert.That(state.PdfStatus).IsEqualTo(WebPdfStatus.Saved);
        state.SetMuted(true);
        state.Print();
        state.ReadCookies("https://cushtyui.test/");
        events.CookiesRead([new WebCookie("theme", "dark", "cushtyui.test")]);
        await Assert.That(state.Cookies[0].Value).IsEqualTo("dark");
        state.SetCookie(new WebCookie("lang", "en", "cushtyui.test"));
        state.DeleteCookie("lang", "https://cushtyui.test/");
        state.ClearData(WebData.Cache | WebData.Cookies);
        await Assert.That(state.IsClearingData).IsTrue();
        events.DataCleared();
        await Assert.That(state.IsClearingData).IsFalse();
        await Assert.That(string.Join("; ", view.Calls)).IsEqualTo(
            "go https://cushtyui.test/start; find gpu; find next; find previous; find ; zoom 5; pdf C:/out/page.pdf; "
            + "muted True; print; read cookies https://cushtyui.test/; set cookie lang; delete cookies lang; "
            + "clear Cookies, Cache");

        events.AudioChanged(true, true);
        events.FullScreenChanged(true);
        events.FaviconChanged("https://cushtyui.test/icon.png", [1, 2]);
        await Assert.That(state.IsPlayingAudio).IsTrue();
        await Assert.That(state.IsFullScreen).IsTrue();
        await Assert.That(state.FaviconAddress).IsEqualTo("https://cushtyui.test/icon.png");
    }

    // A page that crashed on Linux stood still for 14 s while its core was written, before WebKit told of it: a reload
    // in that time was lost, and took a second press.
    [Test]
    public async Task AReloadLostToACrashNotYetToldIsAskedAgainOnce()
    {
        (WebViewState state, IWebViewEvents events, FakeView view) = Running();
        state.Reload();
        events.PageCrashed();
        await Assert.That(view.Calls.Count(call => call == "reload")).IsEqualTo(2);
        await Assert.That(state.IsCrashed).IsFalse();

        events.PageCrashed(); // the one asked again: told, not tried for ever
        await Assert.That(view.Calls.Count(call => call == "reload")).IsEqualTo(2);
        await Assert.That(state.IsCrashed).IsTrue();

        state.Reload();
        events.LoadingChanged(true, null);
        events.PageCrashed(); // a crash of the page it loaded
        await Assert.That(view.Calls.Count(call => call == "reload")).IsEqualTo(3);
        await Assert.That(state.IsCrashed).IsTrue();
    }

    [Test]
    public async Task ACrashedPageReloadsAndAGoneEngineStartsAgain()
    {
        (WebViewState state, IWebViewEvents events, FakeView view) = Running();
        events.AddressChanged("https://cushtyui.test/work");
        events.PageCrashed();
        await Assert.That(state.IsCrashed).IsTrue();
        await Assert.That(state.Error).IsNotNull();
        state.Reload();
        await Assert.That(state.IsCrashed).IsFalse();
        await Assert.That(view.Calls).Contains("reload");

        events.Failed("The web view's engine stopped.");
        await Assert.That(state.Status).IsEqualTo(WebViewStatus.Unavailable);
        state.Restart();
        await Assert.That(view.Calls).Contains("dispose");
        await Assert.That(state.Status).IsEqualTo(WebViewStatus.NotStarted);
        var again = new FakeHost();
        state.Start(again, dark: false);
        events.Started();
        await Assert.That(again.View.Calls).Contains("go https://cushtyui.test/work");
    }

    [Test]
    public async Task TheAppsOwnPagesHaveAnAddressOfTheirOwn()
    {
        string page = WebViewSettings.AppAddress("/docs/index.html");
        await Assert.That(page).IsEqualTo(WebViewSettings.AppOrigin + "docs/index.html");
        var served = new WebViewSettings { AppPages = request => WebResource.FromText(request.Path) };
        await Assert.That(served.IsAppPage(page)).IsTrue();
        await Assert.That(served.Allows(page)).IsTrue();
        await Assert.That(new WebViewSettings().IsAppPage(page)).IsFalse();
        await Assert.That(served.IsAppPage("https://cushtyui.test/")).IsFalse();
        byte[] bytes = WebResource.FromStream(new MemoryStream([1, 2, 3]), "application/octet-stream").ReadAll();
        await Assert.That(bytes.Length).IsEqualTo(3);
        await Assert.That(WebResource.NotFound().Status).IsEqualTo(404);
    }

    [Test]
    public async Task OnLinuxAWindowNotCushtyOwnSaysSoRatherThanMakingAnEngine()
    {
        if (!OperatingSystem.IsLinux())
        {
            Skip.Test("Linux only");
        }

        var host = new LinuxWebViews(window: null);
        IWebView? view = host.CreateWebView(new WebViewState(), new WebViewSettings(), out string? why);
        await Assert.That(view).IsNull();
        await Assert.That(why).Contains("own window");
    }

    // Only Vulkan draws an engine's frames: with OpenGL ES the engine ran and the element stayed blank, saying nothing.
    // Asked of the renderer picked, not of the device: a view on an app's first page is made before there is one.
    [Test, NotInParallel("nested-kwin")]
    [Arguments("gles", true)]
    [Arguments("vulkan", false)]
    public async Task OnLinuxAWindowDrawnWithOpenGlEsSaysWebPagesNeedVulkan(string renderer, bool says)
    {
        var settings = new Dictionary<string, string>
        {
            ["ACTION"] = "open",
            ["WAIT"] = "30",
            ["STRESS_WEB"] = "1",
            ["CUSHTY_RENDERER"] = renderer,
        };
        string printed = await WaylandResizeTests.RunNested("samples/Stress/bin/Release/net10.0/Stress.dll", settings);
        if (!printed.Contains("web view:", StringComparison.Ordinal))
        {
            Skip.Test("no window came up in the nested KWin: " + printed);
        }

        await Assert.That(printed.Contains("need Vulkan", StringComparison.Ordinal)).IsEqualTo(says).Because(printed);
    }
}
