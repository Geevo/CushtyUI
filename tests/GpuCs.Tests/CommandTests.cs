using System.Numerics;
using GpuCs.Desktop;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>
/// A page whose clicks are commands, written as the generator writes them for <c>[Command]</c> methods (this project
/// builds without it): a static delegate made once and the page it's called on.
/// </summary>
internal sealed class CommandApp : UiApp
{
    public int Saves;
    public int Shown;
    public bool Error;

    private static readonly Action<CommandApp> s_saveCommand = static app => app.Save();
    private static readonly Action<CommandApp, int> s_showCommand = static (app, tab) => app.Show(tab);
    private static readonly Action<CommandApp> s_toggleErrorCommand = static app => app.ToggleError();

    private Command SaveCommand => Command.Of(this, s_saveCommand);
    private Command ShowCommand(int tab) => Command.Of(this, s_showCommand, tab);
    private Command ToggleErrorCommand => Command.Of(this, s_toggleErrorCommand);

    private void Save() => Saves++;
    private void Show(int tab) => Shown = tab;
    private void ToggleError() => Error = !Error;

    protected override void Render(Ui<Command> ui)
    {
        ui.Root.Padding(16).Gap(8);
        using (ui.Tabs().Label("Sections").Begin())
        {
            for (int tab = 0; tab < 3; tab++)
                ui.Tab(tab == Shown, ShowCommand(tab), Names[tab]).Key(tab);
        }
        if (Error)
            ui.Text("The passwords don't match.");
        ui.Button(ToggleErrorCommand, "Check");
        ui.Button(SaveCommand, "Save");
    }

    private static readonly string[] Names = ["Profile", "Security", "Alerts"];
}

/// <summary>A page with a field given no command: what it shows is read from the field's state as it renders.</summary>
internal sealed class QuietFieldApp : UiApp
{
    public readonly NumberState ItemsPerPage = new(25, 10, 200, 5);
    public readonly SliderState Volume = new(0, 100, value: 40, step: 1);
    public int Renders;
    public double ShownItemsPerPage;
    public float ShownVolume;

    protected override void Render(Ui<Command> ui)
    {
        Renders++;
        ShownItemsPerPage = ItemsPerPage.Value;
        ShownVolume = Volume.Value;
        ui.Root.Padding(16).Gap(8);
        ui.NumberField(ItemsPerPage, label: "Items per page", width: 130);
        ui.Slider(Volume, label: "Volume", width: 200);
    }
}

/// <summary>
/// A page whose command awaits: what it loads arrives on another thread, and the code after the await changes the
/// page, as after loading from a server.
/// </summary>
internal sealed class AsyncCommandApp : UiApp
{
    private static readonly Action<AsyncCommandApp> s_loadCommand = static app => app.Load();

    public readonly TaskCompletionSource<string> Loaded = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public int AppThread;
    public int ResumedOnThread;
    public string Shown = "";
    private string _status = "Not loaded";

    private Command LoadCommand => Command.Of(this, s_loadCommand);

    private async void Load()
    {
        AppThread = Environment.CurrentManagedThreadId;
        _status = "Loading";
        string answer = await Loaded.Task;
        ResumedOnThread = Environment.CurrentManagedThreadId;
        _status = answer;
    }

    protected override void Render(Ui<Command> ui)
    {
        Shown = _status;
        ui.Root.Padding(16).Gap(8);
        ui.Button(LoadCommand, "Load");
        ui.Text(_status);
    }
}

/// <summary>
/// A page in a class of its own, as a large app's pages are: it isn't a <see cref="UiApp"/>, so it reaches the window
/// through the app it's given, focusing a field it has just shown and reading where an element was laid out.
/// </summary>
internal sealed class InvitePage(UiApp app)
{
    private static readonly Action<InvitePage> s_inviteCommand = static page => page.Invite();

    private readonly TextEditor _email = new();
    private bool _inviting;
    public RectF InviteBounds;

    private Command InviteCommand => Command.Of(this, s_inviteCommand);

    private void Invite()
    {
        _inviting = true;
        app.Focus("email");
        InviteBounds = app.BoundsOf("invite");
    }

    public void Render(Ui<Command> ui)
    {
        ui.Button(InviteCommand, "Invite").Key("invite");
        if (_inviting)
            ui.TextField(_email).Key("email").Label("Email");
    }
}

internal sealed class InviteApp : UiApp
{
    public readonly InvitePage Page;

    public InviteApp() => Page = new InvitePage(this);

    protected override void Render(Ui<Command> ui)
    {
        ui.Root.Padding(16).Gap(8);
        Page.Render(ui);
    }
}

public class CommandTests
{
    private static HeadlessHost Open(UiApp app, FontLibrary fonts) =>
        new(app, new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts, Render = false });

    private static Vector2 Centre(SemanticNode node) =>
        new(node.Bounds.X + (node.Bounds.Width / 2), node.Bounds.Y + (node.Bounds.Height / 2));

    [Test]
    public async Task ACommandCallsItsMethodWithItsValue()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new CommandApp();
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        host.Click("Save", Role.Button);
        host.Click("Alerts", Role.Tab);
        await Assert.That(app.Saves).IsEqualTo(1);
        await Assert.That(app.Shown).IsEqualTo(2);
        await Assert.That(host.Find("Alerts", Role.Tab).Is(SemanticState.Selected)).IsTrue();
    }

    [Test]
    public async Task AFieldGivenNoCommandRendersAgainWhenItChanges()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new QuietFieldApp();
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        host.Click("Items per page", Role.SpinButton);
        int rendersBefore = app.Renders;
        host.Key(Keys.Up);
        host.Settle();
        await Assert.That(app.ItemsPerPage.Value).IsEqualTo(30);
        await Assert.That(app.Renders).IsGreaterThan(rendersBefore);
        await Assert.That(app.ShownItemsPerPage).IsEqualTo(30);
    }

    [Test]
    public async Task ASliderGivenNoCommandRendersAgainWhenItMoves()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new QuietFieldApp();
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        host.Click("Volume", Role.Slider); // a click on the track moves the knob there, its middle
        host.Settle();
        float clicked = app.Volume.Value;
        int rendersBefore = app.Renders;
        host.Key(Keys.Right);
        host.Settle();
        await Assert.That(app.Volume.Value).IsEqualTo(clicked + 1);
        await Assert.That(app.Renders).IsGreaterThan(rendersBefore);
        await Assert.That(app.ShownVolume).IsEqualTo(clicked + 1);
    }

    [Test]
    public async Task AnAsyncCommandCarriesOnOnTheAppThreadAndTheWindowRendersAgain()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new AsyncCommandApp();
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        host.Click("Load", Role.Button);
        host.Settle();
        string whileLoading = app.Shown;

        // The answer comes on a thread-pool thread, as a network reply would. The host runs on this thread, so it
        // waits here rather than awaiting, which could carry on on another.
        Task.Run(() => app.Loaded.SetResult("12 files")).Wait();
        for (int i = 0; i < 100 && app.Shown != "12 files"; i++)
        {
            Thread.Sleep(5);
            host.Settle();
        }
        int hostThread = Environment.CurrentManagedThreadId;
        await Assert.That(whileLoading).IsEqualTo("Loading");
        await Assert.That(app.AppThread).IsEqualTo(hostThread);
        await Assert.That(app.ResumedOnThread).IsEqualTo(app.AppThread);
        await Assert.That(app.Shown).IsEqualTo("12 files");
    }

    [Test, NotInParallel] // allocation counters, in a no-GC region
    public async Task ClickingCommandsAllocatesNothing()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new CommandApp();
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        Vector2 save = Centre(host.Find("Save", Role.Button));
        Vector2 alerts = Centre(host.Find("Alerts", Role.Tab));
        Vector2 profile = Centre(host.Find("Profile", Role.Tab));
        void Round()
        {
            host.Click(save.X, save.Y);
            host.Click(alerts.X, alerts.Y);
            host.Click(profile.X, profile.Y);
            host.Settle();
        }
        for (int i = 0; i < 10; i++)
            Round();
        long bytes;
        using (NoGc.Region())
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 10; i++)
                Round();
            bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        }
        await Assert.That(app.Saves).IsEqualTo(20);
        await Allocations.AssertNone(bytes);
    }

    // The error has no Key(), nor the buttons under it: shown above them, it takes none of their places, as it did
    // when an element without a key was known by its position, the error becoming the Check button's element and
    // each button the next one's.
    [Test]
    public async Task AnElementShownAboveOthersLeavesThemTheirElements()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new CommandApp();
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        int check = host.Find("Check", Role.Button).VisualId;
        int save = host.Find("Save", Role.Button).VisualId;
        host.Click("Check", Role.Button);
        host.Settle();
        await Assert.That(app.Error).IsTrue();
        await Assert.That(host.Find("Check", Role.Button).VisualId).IsEqualTo(check);
        await Assert.That(host.Find("Save", Role.Button).VisualId).IsEqualTo(save);
    }

    // UiApp kept Focus, BoundsOf, Tree, Drag, ScrollToRow and the file dialog protected, so a page of its own had the
    // app forward each: the Gallery's pages had grown a dozen forwarders under as many names.
    [Test]
    public async Task APageOfItsOwnReachesTheWindowThroughItsApp()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new InviteApp();
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        host.Click("Invite", Role.Button);
        host.Settle();
        await Assert.That(host.Focused?.Name).IsEqualTo("Email");
        await Assert.That(app.Page.InviteBounds.Width).IsGreaterThan(0);
    }
}
