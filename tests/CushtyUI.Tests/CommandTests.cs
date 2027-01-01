using System.Numerics;
using CushtyUI.Hosting;
using CushtyUI.Platform;
using CushtyUI.Text;

namespace CushtyUI.Tests;

/// <summary>
/// A page whose clicks are commands, written as the generator writes them for <c>[Command]</c> methods (this project
/// builds without it): a static delegate made once and the page it's called on.
/// </summary>
internal sealed class CommandApp : App
{
    public int Saves;
    public int Shown;
    public bool Error;

    private static readonly Action<CommandApp> SaveAction = static app => app.Save();
    private static readonly Action<CommandApp, int> ShowAction = static (app, tab) => app.Show(tab);
    private static readonly Action<CommandApp> ToggleErrorAction = static app => app.ToggleError();

    private Command SaveCommand => Command.Of(this, SaveAction);
    private Command ShowCommand(int tab) => Command.Of(this, ShowAction, tab);
    private Command ToggleErrorCommand => Command.Of(this, ToggleErrorAction);

    private void Save() => Saves++;
    private void Show(int tab) => Shown = tab;
    private void ToggleError() => Error = !Error;

    protected override void Render()
    {
        Root.Pad(16).Gap(8);
        using (Tabs().Label("Sections"))
        {
            for (int tab = 0; tab < 3; tab++)
            {
                Tab(Names[tab], tab == Shown, ShowCommand(tab)).Id(tab);
            }
        }

        if (Error)
        {
            Text("The passwords don't match.");
        }

        Button("Check", ToggleErrorCommand);
        Button("Save", SaveCommand);
    }

    private static readonly string[] Names = ["Profile", "Security", "Alerts"];
}

/// <summary>
/// A view whose command reaches the window with bare calls, as a page's render does: the clock, the clipboard, the
/// focus and whether it runs headless, with no <c>UiContext</c> handed to it.
/// </summary>
internal sealed class BareCommandView : View
{
    public readonly TextEditor Name = new();
    public double CopiedAt = -1;
    public bool CopiedHeadless;

    private static readonly Action<BareCommandView> CopyAction = static view => view.Copy();

    private Command CopyCommand => Command.Of(this, CopyAction);

    private void Copy()
    {
        CopiedAt = Now;
        CopiedHeadless = IsHeadless;
        SetClipboard("copied");
        Focus("name");
    }

    /// <summary>Now read outside a command or a render: there's no window to read it from.</summary>
    public double NowOutside() => Now;

    protected override void Render()
    {
        TextField(Name, "", id: "name", label: "Name");
        Button("Copy", CopyCommand);
    }
}

/// <summary>An app that shows <see cref="BareCommandView"/>, and reads its own clock in a command.</summary>
internal sealed class BareCommandApp : App
{
    public readonly BareCommandView View = new();
    public double TickedAt = -1;
    public double RenderedAt = -1;

    private static readonly Action<BareCommandApp> TickAction = static app => app.Tick();

    private Command TickCommand => Command.Of(this, TickAction);

    private void Tick() => TickedAt = Now;

    protected override void Render()
    {
        RenderedAt = Now;
        Root.Pad(16).Gap(8);
        Place(View);
        Button("Tick", TickCommand);
    }
}

/// <summary>A page with a field given no command: what it shows is read from the field's state as it renders.</summary>
internal sealed class QuietFieldApp : App
{
    public readonly NumberState ItemsPerPage = new(25, 10, 200, 5);
    public readonly SliderState Volume = new(0, 100, value: 40, step: 1);
    public int Renders;
    public double ShownItemsPerPage;
    public float ShownVolume;

    protected override void Render()
    {
        Renders++;
        ShownItemsPerPage = ItemsPerPage.Value;
        ShownVolume = Volume.Value;
        Root.Pad(16).Gap(8);
        NumberField(ItemsPerPage, label: "Items per page").Width(130);
        Slider(Volume, label: "Volume").Width(200);
    }
}

/// <summary>
/// A report of checksums: a table for its rows and columns, which keeps its own selection and sort, given no command.
/// </summary>
internal sealed class QuietTableApp : App
{
    public readonly TableState Checksums = new(new TableColumn("File", 160), new TableColumn("CRC32", 100));
    public int ShownSelected;

    protected override void Render()
    {
        ShownSelected = Checksums.SelectedCount;
        using (Container<Command> table = Table(Checksums, 20, id: "checksums", label: "Checksums").Grow())
        {
            foreach (int row in table.RowsOnScreen)
            {
                using (TableRow(Checksums, row))
                {
                    Text($"file {row}.txt", id: 1);
                    Text("1c291ca3", id: 2);
                }
            }
        }
    }
}

/// <summary>
/// A page whose commands do work off the app thread, as opening a file or asking a server would: one awaits it in an
/// <c>async void</c> command, one starts a task it doesn't await and tracks it, one never finishes.
/// </summary>
internal sealed class BackgroundWorkApp : App
{
    private static readonly Action<BackgroundWorkApp> OpenAction = static app => app.Open();
    private static readonly Action<BackgroundWorkApp> RefreshAction = static app => app.Refresh();
    private static readonly Action<BackgroundWorkApp> HangAction = static app => app.Hang();

    public const int WorkMilliseconds = 200;
    public string Status = "Nothing open";

    private Command OpenCommand => Command.Of(this, OpenAction);

    private Command RefreshCommand => Command.Of(this, RefreshAction);

    private Command HangCommand => Command.Of(this, HangAction);

    private async void Open()
    {
        Status = "Opening";
        Status = await Task.Run(() =>
        {
            Thread.Sleep(WorkMilliseconds);
            return "12 files";
        });
    }

    private void Refresh()
    {
        Status = "Refreshing";
        TrackWork(RefreshAsync());
    }

    private async Task RefreshAsync()
    {
        await Task.Delay(WorkMilliseconds);
        Status = "Refreshed";
    }

    private async void Hang()
    {
        await new TaskCompletionSource().Task;
    }

    // Work that stops to ask, as an extraction meeting a file that exists: a question the user answers with a button.
    public TaskCompletionSource<bool>? Question;

    private static readonly Action<BackgroundWorkApp> CopyAction = static app => app.Copy();
    private static readonly Action<BackgroundWorkApp> ReplaceAction = static app => app.Question?.TrySetResult(true);

    private Command CopyCommand => Command.Of(this, CopyAction);

    private Command ReplaceCommand => Command.Of(this, ReplaceAction);

    private void Copy()
    {
        Status = "Copying";
        TrackWork(CopyAsync());
    }

    private async Task CopyAsync()
    {
        await Task.Delay(WorkMilliseconds / 2);
        Question = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Status = "Replace notes.txt?";
        bool replace = await WaitingOnUser(Question.Task);
        Question = null;
        Status = "Copying the rest";
        await Task.Delay(WorkMilliseconds / 2);
        Status = replace ? "Copied, notes.txt replaced" : "Copied";
    }

    protected override void Render()
    {
        Root.Pad(16).Gap(8);
        Button("Open", OpenCommand);
        Button("Refresh", RefreshCommand);
        Button("Hang", HangCommand);
        Button("Copy", CopyCommand);
        if (Question != null)
        {
            Button("Replace", ReplaceCommand);
        }

        Text(Status);
    }
}

/// <summary>
/// A page whose command awaits: what it loads arrives on another thread, and the code after the await changes the
/// page, as a page would after loading from a server.
/// </summary>
internal sealed class AsyncCommandApp : App
{
    private static readonly Action<AsyncCommandApp> LoadAction = static app => app.Load();

    public readonly TaskCompletionSource<string> Loaded = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public int AppThread;
    public int ResumedOnThread;
    public string Shown = "";
    private string _status = "Not loaded";

    private Command LoadCommand => Command.Of(this, LoadAction);

    private async void Load()
    {
        AppThread = Environment.CurrentManagedThreadId;
        _status = "Loading";
        string answer = await Loaded.Task;
        ResumedOnThread = Environment.CurrentManagedThreadId;
        _status = answer;
    }

    protected override void Render()
    {
        Shown = _status;
        Root.Pad(16).Gap(8);
        Button("Load", LoadCommand);
        Text(_status);
    }
}

/// <summary>
/// A page whose timer awaits, as a search begun a moment after the last key is: what follows the await changes the
/// page, on the app's thread, and the window renders it.
/// </summary>
internal sealed partial class TimedSearchApp : App
{
    public readonly TaskCompletionSource<string> Found = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public int AppThread = -1;
    public int ResumedOnThread = -1;
    public string Shown = "";
    private string _status = "Searching";
    private double _due;

    [Command]
    private async void Search()
    {
        _due = double.PositiveInfinity;
        AppThread = Environment.CurrentManagedThreadId;
        string answer = await Found.Task;
        ResumedOnThread = Environment.CurrentManagedThreadId;
        _status = answer;
    }

    protected override void Render()
    {
        Shown = _status;
        Text(_status);
        At(_due, SearchCommand);
    }
}

/// <summary>
/// A page in a class of its own, as a large app's pages are: it isn't a <see cref="UiApp"/>, so it reaches the window
/// through the app it's given, focusing a field it has just shown and reading where an element was laid out.
/// </summary>
internal sealed class InvitePage(UiApp app)
{
    private static readonly Action<InvitePage> InviteAction = static page => page.Invite();

    private readonly TextEditor _email = new();
    private bool _inviting;
    public RectF InviteBounds;

    private Command InviteCommand => Command.Of(this, InviteAction);

    private void Invite()
    {
        _inviting = true;
        app.Focus("email");
        InviteBounds = app.BoundsOf("invite");
    }

    public void Render(Ui<Command> ui)
    {
        ui.Button("Invite", InviteCommand).Id("invite");
        if (_inviting)
        {
            ui.TextField(_email).Id("email").Label("Email");
        }
    }
}

internal sealed class InviteApp : App
{
    public readonly InvitePage Page;

    public InviteApp() => Page = new InvitePage(this);

    protected override void Render()
    {
        Root.Pad(16).Gap(8);
        Page.Render(CurrentUi);
    }
}

// Loads its first page in Started, awaiting work done elsewhere, as an app connecting to its server does.
internal sealed class LoadingApp : App
{
    public int LoadedOn = -1;
    public string Status = "Loading";

    protected override async void Started(UiContext ui)
    {
        await Task.Run(static () => Thread.Sleep(20));
        LoadedOn = Environment.CurrentManagedThreadId;
        Status = "Loaded";
    }

    protected override void Render()
    {
        Text(Status);
    }
}

/// <summary>
/// A page that awaits a file dialog in its command, as ordinary async code, the answer coming back to the line after.
/// </summary>
internal sealed class AwaitedDialogApp : App
{
    private static readonly Action<AwaitedDialogApp> OpenAction = static app => app.Open();

    public string Shown = "";
    public int Answers;
    private string _status = "None";

    private Command OpenCommand => Command.Of(this, OpenAction);

    private async void Open()
    {
        FileDialogResult answer = await ShowFileDialog(new FileDialog
        {
            Kind = FileDialogKind.Open,
            Title = "Open image",
            Filters = [new FileFilter("Images", "png;jpg")],
        });
        Answers++;
        _status = answer.Path ?? "Cancelled";
    }

    protected override void Render()
    {
        Shown = _status;
        Root.Pad(16).Gap(8);
        Button("Open", OpenCommand);
        Text(_status);
    }
}

public class CommandTests
{
    // An app began loading its sessions from the constructor, and an await there carried on on the thread
    // pool, writing state the render reads. Started runs as a command does: its await carries on on the app thread,
    // the window renders after it, and settle waits for it.
    [Test]
    public async Task AnAwaitInStartedCarriesOnOnTheAppThread()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new LoadingApp();
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        await Assert.That(app.LoadedOn).IsEqualTo(Environment.CurrentManagedThreadId);
        await Assert.That(host.Find("Loaded", Role.Text)).IsNotNull();
    }

    internal static HeadlessHost Open(UiApp app, FontLibrary fonts) =>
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

    // A command written with bare calls reaches the window it runs for, a view's as an app's: Now is the clock as
    // the command runs, not as the last render began, and the clipboard, the focus and IsHeadless are the window's.
    // Outside a command or a render a view has no window, and says so.
    [Test]
    public async Task ACommandsBareCallsReachItsWindow()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new BareCommandApp();
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        double rendered = app.RenderedAt;
        host.Clock.Set(host.Now + 5);
        host.Click("Copy", Role.Button);
        host.Settle();
        await Assert.That(app.View.CopiedAt).IsEqualTo(rendered + 5);
        await Assert.That(app.View.CopiedHeadless).IsTrue();
        await Assert.That(host.TextInput.Clipboard).IsEqualTo("copied");
        await Assert.That(host.Find("Name", Role.TextField).Is(SemanticState.Focused)).IsTrue();

        host.Clock.Set(host.Now + 3);
        double before = host.Now;
        host.Click("Tick", Role.Button);
        await Assert.That(app.TickedAt).IsEqualTo(before);
        await Assert.That(app.View.NowOutside).Throws<InvalidOperationException>();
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

    // A table had to be given a command the page kept nothing from, which couldn't be static and so needed CA1822
    // silenced: given none, it still selects and the window renders again.
    [Test]
    public async Task ATableGivenNoCommandSelectsAndRendersAgain()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new QuietTableApp();
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        host.Click("file 3.txt");
        host.Settle();
        await Assert.That(app.Checksums.IsSelected(3)).IsTrue();
        await Assert.That(app.ShownSelected).IsEqualTo(1);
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


    // settle, and so each command of a script, waits in real time for the work an app's command started: an async
    // command still awaiting, and a task the app tracks.
    [Test]
    public async Task SettleWaitsForTheAppsOwnWork()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new BackgroundWorkApp();
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        host.Click("Open", Role.Button);
        host.Settle();
        await Assert.That(app.Status).IsEqualTo("12 files");
        await Assert.That(host.WaitedForWork).IsGreaterThan(0); // the work began before the clock did

        host.Click("Refresh", Role.Button);
        host.Settle();
        await Assert.That(app.Status).IsEqualTo("Refreshed");

        // Not waited for, the page shows the work under way.
        host.Click("Open", Role.Button);
        host.Settle(work: false);
        await Assert.That(app.Status).IsEqualTo("Opening");
        host.Settle();
        await Assert.That(app.Status).IsEqualTo("12 files");

        // Work that never ends is said, as a spring that never settles is.
        host.Click("Hang", Role.Button);
        TimeoutException? hung = null;
        try
        {
            host.Settle(maxSeconds: 0.3);
        }
        catch (TimeoutException error)
        {
            hung = error;
        }

        await Assert.That(hung?.Message ?? "").Contains("1 piece(s) of the app's work");
    }
    // Tracked work waiting on the user's answer isn't running: settle returns with the question shown, and once it's
    // answered waits for the rest.
    [Test]
    public async Task SettleLeavesWorkWaitingOnTheUser()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new BackgroundWorkApp();
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        host.Click("Copy", Role.Button);
        host.Settle(maxSeconds: 2);
        await Assert.That(app.Status).IsEqualTo("Replace notes.txt?");

        host.Click("Replace", Role.Button);
        host.Settle(maxSeconds: 2);
        await Assert.That(app.Status).IsEqualTo("Copied, notes.txt replaced");
    }

    // A file dialog awaited in a command: settle doesn't wait on the user, and the answer comes back to the line
    // after the await, on the app's thread, and the window renders it.
    [Test]
    public async Task AFileDialogCanBeAwaitedInACommand()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new AwaitedDialogApp();
        using HeadlessHost host = Open(app, fonts);
        host.Click("Open", Role.Button);
        host.Settle();
        await Assert.That(host.FileDialogs.Count).IsEqualTo(1);
        await Assert.That(host.FileDialogs.Pending[0].Title).IsEqualTo("Open image");

        host.AnswerFileDialog("/tmp/a.png");
        host.Settle();
        await Assert.That((app.Answers, app.Shown)).IsEqualTo((1, "/tmp/a.png"));

        host.Click("Open", Role.Button);
        host.Settle();
        host.CancelFileDialog();
        host.Settle();
        await Assert.That((app.Answers, app.Shown, host.FileDialogs.Count)).IsEqualTo((2, "Cancelled", 0));
    }

    [Test]
    public async Task AnAsyncCommandCarriesOnOnTheAppThreadAndTheWindowRendersAgain()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new AsyncCommandApp();
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        host.Click("Load", Role.Button);
        host.Settle(work: false); // the command waits for this test, so settle mustn't wait for it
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

    [Test]
    public async Task AnAwaitInTheTimerCarriesOnOnTheAppThreadAndTheWindowRendersAgain()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new TimedSearchApp();
        using HeadlessHost host = Open(app, fonts);
        host.Settle(work: false);
        Task.Run(() => app.Found.SetResult("No matches")).Wait();
        for (int i = 0; i < 100 && app.Shown != "No matches"; i++)
        {
            Thread.Sleep(5);
            host.Settle(work: false);
        }

        await Assert.That(app.AppThread).IsEqualTo(Environment.CurrentManagedThreadId);
        await Assert.That(app.ResumedOnThread).IsEqualTo(app.AppThread);
        await Assert.That(app.Shown).IsEqualTo("No matches");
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
        {
            Round();
        }

        long bytes;
        using (NoGc.Region())
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 10; i++)
            {
                Round();
            }

            bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        }

        await Assert.That(app.Saves).IsEqualTo(20);
        await Allocations.AssertNone(bytes);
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
