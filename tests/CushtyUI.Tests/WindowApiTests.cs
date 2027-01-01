using System.Reflection;
using CushtyUI.Hosting;
using CushtyUI.Platform;

namespace CushtyUI.Tests;

// The window as a view or an app reaches it: its state, bounds and the rest asked for and confirmed after the batch,
// what changed told once to OnWindowChanged, and no way to it but from a view or an app.
public class WindowApiTests
{
    private sealed class WatchingApp : App<SubMsg>
    {
        public readonly List<WindowChanges> Heard = [];
        public readonly List<CloseReason> CloseReasons = [];
        public readonly List<string> Opened = [];
        public bool KeepOpen;
        public int Renders;
        public float BoxWidth = 300, BoxHeight = 200;

        public AppWindow Own => Window;

        public override void OnWindowChanged(UiContext ui, WindowChanges changes) => Heard.Add(changes);

        public override bool OnCloseRequested(UiContext ui, CloseReason reason)
        {
            CloseReasons.Add(reason);
            return !KeepOpen;
        }

        public override void OnOpenRequested(UiContext ui, string address) => Opened.Add(address);

        protected override void Render()
        {
            Renders++;
            Root.Pad(10);
            Box().Width(BoxWidth).Height(BoxHeight);
        }

        protected override void Update(UiContext ui, SubMsg message)
        {
        }
    }

    private static HeadlessHost Open(WatchingApp app, WindowOptions? window = null)
    {
        window ??= new WindowOptions { Width = 800, Height = 600 };
        return new HeadlessHost(app, new HeadlessOptions { Window = window, Render = false });
    }

    // A close refused to ask about unsaved changes: the question showed only with the next key or click.
    [Test]
    public async Task ACloseTurnedDownRendersAgain()
    {
        var app = new WatchingApp { KeepOpen = true };
        using HeadlessHost host = Open(app);
        host.Settle();
        int renders = app.Renders;
        app.Own.RequestClose();
        host.Settle();
        await Assert.That(app.CloseReasons).IsNotEmpty();
        await Assert.That(app.Renders).IsGreaterThan(renders);
    }

    [Test]
    public async Task AStateAskedForLandsAfterTheBatchAndIsToldOnce()
    {
        var app = new WatchingApp();
        using HeadlessHost host = Open(app);
        host.Settle();
        int renders = app.Renders;

        app.Own.State = WindowState.Maximized;
        await Assert.That(app.Own.State).IsEqualTo(WindowState.Normal); // not confirmed yet

        host.Settle();
        await Assert.That(app.Own.State).IsEqualTo(WindowState.Maximized);
        await Assert.That(app.Heard).Contains(WindowChanges.State);
        await Assert.That(app.Renders).IsGreaterThan(renders); // a view may show the state: it renders again

        app.Own.State = WindowState.FullScreen;
        host.Settle();
        await Assert.That(app.Own.State).IsEqualTo(WindowState.FullScreen);
        app.Own.State = WindowState.Normal;
        host.Settle();
        await Assert.That(app.Own.State).IsEqualTo(WindowState.Normal);
    }

    [Test]
    public async Task BoundsAndKeptOnTopAreAskedForAndReadBack()
    {
        var app = new WatchingApp();
        using HeadlessHost host = Open(app);
        host.Settle();

        app.Own.Bounds = new WindowBounds(40, 30, 640, 480);
        app.Own.TopMost = true;
        host.Settle();
        await Assert.That(app.Own.Bounds).IsEqualTo(new WindowBounds(40, 30, 640, 480));
        await Assert.That(host.Ui.Width).IsEqualTo(640);
        await Assert.That(app.Own.TopMost).IsTrue();
        WindowChanges heard = app.Heard.Aggregate(WindowChanges.None, (all, one) => all | one);
        await Assert.That(heard & WindowChanges.Size).IsEqualTo(WindowChanges.Size);
        await Assert.That(heard & WindowChanges.Position).IsEqualTo(WindowChanges.Position);
        await Assert.That(heard & WindowChanges.TopMost).IsEqualTo(WindowChanges.TopMost);
    }

    [Test]
    public async Task AnotherScaleRendersAgainAtTheSameLogicalSizeAndSaysScale()
    {
        var app = new WatchingApp();
        using HeadlessHost host = Open(app);
        host.Settle();
        app.Heard.Clear();
        int renders = app.Renders;

        host.SetScale(2);
        host.Settle();
        await Assert.That(host.Ui.Width).IsEqualTo(800);
        await Assert.That(host.Ui.Scale).IsEqualTo(2);
        await Assert.That(app.Own.Scale).IsEqualTo(2);
        await Assert.That(app.Heard.SequenceEqual([WindowChanges.Scale])).IsTrue();
        await Assert.That(app.Renders).IsGreaterThan(renders);
    }

    [Test]
    public async Task TheScreenIsAskedForOnlyWhenTheWindowMovedOrWasScaled()
    {
        var app = new WatchingApp();
        using HeadlessHost host = Open(app);
        host.Settle();
        int asked = host.WindowControls.ScreenAsked;

        for (int step = 0; step < 20; step++)
        {
            host.PointerMove(100 + step, 100);
        }

        await Assert.That(host.WindowControls.ScreenAsked).IsEqualTo(asked);
        app.Own.Bounds = new WindowBounds(40, 30, 640, 480);
        host.Settle();
        await Assert.That(host.WindowControls.ScreenAsked).IsGreaterThan(asked);
        await Assert.That(app.Heard.Contains(WindowChanges.Size | WindowChanges.Position)).IsTrue();
    }

    private sealed class QuietApp : App
    {
        protected override void Render()
        {
            Text("Nothing to save");
        }
    }

    [Test]
    public async Task OnlyAnAppThatCanActOnShutdownHoldsItUp()
    {
        await Assert.That(DesktopLoop.WatchesShutdown(new QuietApp(), new DesktopOptions())).IsFalse();
        var asked = new DesktopOptions { WatchShutdown = true };
        await Assert.That(DesktopLoop.WatchesShutdown(new QuietApp(), asked)).IsTrue();
        await Assert.That(DesktopLoop.WatchesShutdown(new WatchingApp(), new DesktopOptions())).IsTrue();
    }

    [Test]
    public async Task AResizeByTheFrameIsToldAsItStartsAndEnds()
    {
        var app = new WatchingApp();
        using HeadlessHost host = Open(app);
        host.Settle();
        app.Heard.Clear();

        host.SetResizing(true);
        await Assert.That(app.Own.IsResizing).IsTrue();
        host.SetResizing(false);
        await Assert.That(app.Own.IsResizing).IsFalse();
        await Assert.That(app.Heard.SequenceEqual([WindowChanges.Resizing, WindowChanges.Resizing])).IsTrue();
    }

    [Test]
    public async Task AttentionIsAskedOnlyWhileTheWindowIsNotActive()
    {
        var app = new WatchingApp();
        using HeadlessHost host = Open(app);
        host.Settle();

        app.Own.RequestAttention();
        await Assert.That(host.WindowControls.AttentionRequests).IsEqualTo(0);

        host.SetWindowActive(false);
        host.Settle();
        app.Own.RequestAttention();
        await Assert.That(host.WindowControls.AttentionRequests).IsEqualTo(1);
    }

    [Test]
    public async Task ATokenForAnAppItStartsComesFromTheDesktop()
    {
        var app = new WatchingApp();
        using HeadlessHost host = Open(app);
        host.Settle();
        await Assert.That(app.Own.GetActivationToken()).IsNull(); // a desktop that has none

        host.WindowControls.ActivationToken = "token";
        await Assert.That(app.Own.GetActivationToken()).IsEqualTo("token");
    }

    [Test]
    public async Task ACloseRequestSaysWhoAsksAndTheAnswerIsKept()
    {
        var app = new WatchingApp { KeepOpen = true };
        using HeadlessHost host = Open(app);
        host.Settle();

        host.RequestClose(CloseReason.Shutdown);
        app.Own.RequestClose();
        host.Settle();
        await Assert.That(app.CloseReasons.SequenceEqual([CloseReason.Shutdown, CloseReason.App])).IsTrue();
        await Assert.That(host.WindowControls.CloseAnswers.SequenceEqual([false, false])).IsTrue();
        await Assert.That(app.Own.IsOpen).IsTrue();

        app.KeepOpen = false;
        host.RequestClose(CloseReason.LogOff);
        await Assert.That(host.WindowControls.CloseAnswers[^1]).IsTrue();
    }

    // An event carries 64 characters: a longer address comes in pieces, and is heard whole.
    [Test]
    public async Task AnAddressTheSystemAsksTheAppToOpenIsHeardWholeAndRendersAgain()
    {
        var app = new WatchingApp();
        using HeadlessHost host = Open(app);
        host.Settle();
        int renders = app.Renders;
        string link = "notes://open?token=" + new string('a', 150);
        host.RequestOpen(link);
        host.RequestOpen("file:///tmp/a.txt");
        await Assert.That(app.Opened.SequenceEqual([link, "file:///tmp/a.txt"])).IsTrue();
        await Assert.That(app.Renders).IsGreaterThan(renders);
    }

    [Test]
    public async Task AWindowSizedToContentOpensAtWhatItsViewsLayOut()
    {
        var app = new WatchingApp();
        var window = new WindowOptions { Width = 800, Height = 600, SizeToContent = SizeToContent.WidthAndHeight };
        using HeadlessHost host = Open(app, window);
        host.Settle();
        await Assert.That(host.Ui.Width).IsEqualTo(320); // the box and the padding round it
        await Assert.That(host.Ui.Height).IsEqualTo(220);

        var narrow = new WatchingApp();
        var heightOnly = new WindowOptions { Width = 500, Height = 600, SizeToContent = SizeToContent.Height };
        using HeadlessHost other = Open(narrow, heightOnly);
        other.Settle();
        await Assert.That(other.Ui.Width).IsEqualTo(500);
        await Assert.That(other.Ui.Height).IsEqualTo(220);

        var bounded = new WatchingApp();
        var withMax = window with { MaxWidth = 200, MinHeight = 300 };
        using HeadlessHost third = Open(bounded, withMax);
        third.Settle();
        await Assert.That(third.Ui.Width).IsEqualTo(200);
        await Assert.That(third.Ui.Height).IsEqualTo(300);
    }

    [Test]
    public async Task AButtonLeftOutIsNotOffered()
    {
        var app = new WatchingApp();
        using HeadlessHost host = Open(app, new WindowOptions { MinimizeButton = false });
        host.Settle();
        await Assert.That(app.Own.Can(WindowCapabilities.Minimize)).IsFalse();
        await Assert.That(app.Own.Can(WindowCapabilities.Maximize)).IsTrue();
        await Assert.That(host.WindowControls.Buttons).IsEqualTo((false, true));
    }

    // Only a view or an app reaches the window, through its own protected Window: nothing static or ambient hands
    // it, or the context that holds it, to any other class. Reflection over the framework's public types, which
    // the JIT run keeps whole (trimming would hide members, so the NativeAOT run proves less).
    [Test]
    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2026")]
    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2070")]
    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2075")]
    public async Task OnlyViewsAndAppsReachTheWindow()
    {
        Assembly[] framework =
        [
            typeof(AppWindow).Assembly, typeof(App).Assembly, typeof(HeadlessHost).Assembly,
            typeof(IWindowControls).Assembly,
        ];
        var leaks = new List<string>();
        foreach (Type type in framework.Distinct().SelectMany(assembly => assembly.GetExportedTypes()))
        {
            if (type.Name == "CommandScope")
            {
                leaks.Add("CommandScope is public");
            }

            const BindingFlags Statics = BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly;
            foreach (MemberInfo member in type.GetMembers(Statics))
            {
                Type? handed = member switch
                {
                    MethodInfo method => method.ReturnType,
                    PropertyInfo property => property.PropertyType,
                    FieldInfo field => field.FieldType,
                    _ => null,
                };
                if (handed == typeof(AppWindow) || handed == typeof(UiContext))
                {
                    leaks.Add($"{type.Name}.{member.Name}");
                }
            }
        }

        await Assert.That(leaks).IsEmpty();
        const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        PropertyInfo contextWindow = typeof(UiContext).GetProperty("Window", Instance)!;
        await Assert.That(contextWindow.GetMethod!.IsPublic).IsFalse();
        PropertyInfo appWindow = typeof(AppBase).GetProperty("Window", Instance)!;
        await Assert.That(appWindow.GetMethod!.IsFamily).IsTrue();
        PropertyInfo viewWindow = typeof(UiView<>).GetProperty("Window", Instance)!;
        await Assert.That(viewWindow.GetMethod!.IsFamily).IsTrue();
    }
}
