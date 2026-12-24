using GpuCs.Hosting;
using GpuCs.Text;
using GpuCs.UI;

namespace GpuCs.Tests;

// Saves in two steps, each ending when the test says, and can save once more as its window closes.
internal sealed partial class SlowSaveApp : App
{
    public readonly TaskCompletionSource Written = new();
    public readonly List<string> Steps = [];
    public bool SavesOnClose;
    public SlowSaveApp? Opens;

    protected override void Render()
    {
        using (Content("Notes").Pad(12).Gap(8))
        {
            Button("Save", SaveCommand);
            Button("Open", OpenCommand);
            Button("Close", CloseCommand);
        }
    }

    public override void OnClosed(UiContext ui)
    {
        Steps.Add("closed");
        if (SavesOnClose)
        {
            Save();
        }
    }

    [Command]
    private async void Save()
    {
        await Written.Task;
        await Task.Delay(20);
        // What a command does to its page as it ends: no window is there to show it.
        Focus("name");
        SetClipboard("saved");
        WindowTitle("Saved");
        Steps.Add("saved");
    }

    [Command]
    private void Open() => OpenWindow(Opens!, new WindowOptions { Title = "Second" });

    [Command]
    private void Close() => CloseWindow();
}

/// <summary>A command still running as its window closes, a save, goes on to its end.</summary>
public class ClosingWorkTests
{
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task QuittingWaitsForASave(bool begunAsItCloses)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SlowSaveApp { SavesOnClose = begunAsItCloses };
        using HeadlessHost host = CommandTests.Open(app, fonts);
        host.UnfinishedLimit = TimeSpan.FromMinutes(2); // the save ends on the thread pool, late on a busy machine
        host.Pump();
        if (!begunAsItCloses)
        {
            host.Click("Save");
        }

        _ = Task.Run(async () =>
        {
            await Task.Delay(50);
            app.Written.SetResult();
        });
        host.Close();
        await Assert.That(string.Join(" ", app.Steps)).IsEqualTo("closed saved");
    }

    [Test]
    public async Task ASecondWindowsSaveGoesOnWhileTheAppDoes()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var second = new SlowSaveApp();
        using HeadlessHost host = CommandTests.Open(new SlowSaveApp { Opens = second }, fonts);
        host.Click("Open");
        host.Pump();
        HeadlessHost window = host.Windows.Single(open => open != host);
        window.Click("Save");
        window.Click("Close");
        host.Pump();
        await Assert.That(string.Join(" ", second.Steps)).IsEqualTo("closed");
        second.Written.SetResult();
        host.Settle();
        await Assert.That(string.Join(" ", second.Steps)).IsEqualTo("closed saved");
    }

    // A loop with no end mustn't keep a closed app's process.
    [Test]
    public async Task TheWaitHasALimit()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SlowSaveApp();
        using HeadlessHost host = CommandTests.Open(app, fonts);
        host.Click("Save");
        var work = new UnfinishedWork();
        work.Add(app);
        await Assert.That(work.Finish(TimeSpan.FromMilliseconds(30))).IsFalse();
        app.Written.SetResult();
        await Assert.That(work.Finish(TimeSpan.FromSeconds(5))).IsTrue();
    }
}
