using CushtyUI.Imaging;
using CushtyUI.Platform;
using CushtyUI.Web;

namespace CushtyUI.Tests;

/// <summary>
/// A page whose words change after its input is over: by a posted command, by the rest of an awaiting one, and by an
/// image that takes its size once it's decoded.
/// </summary>
internal sealed partial class WebWakeApp : App
{
    public readonly TaskCompletionSource<string> Answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public ImageSource? Picture;
    public string Shown = "";
    public float PictureWidth;
    private string _status = "Waiting";

    public void PostArrived() => Post(ArriveCommand);

    [Command]
    private void Arrive() => _status = "Arrived";

    [Command]
    private async void Ask()
    {
        _status = "Asking";
        _status = await Answer.Task;
    }

    protected override void Render()
    {
        Shown = _status;
        Root.Pad(16).Gap(8);
        Button("Ask", AskCommand).Width(120).Height(40);
        Text(_status);
        if (Picture is { } picture)
        {
            Image(picture, label: "Picture");
            PictureWidth = picture.Size.X;
        }
    }
}

/// <summary>
/// The browser's page draws only when a frame is asked for, so work finishing with no input has to ask for one.
/// </summary>
[NotInParallel] // another test's image finishing asks every open page for a frame
public class WebWakeTests
{
    private static WebAppHost OpenAtRest(WebWakeApp app, FakeWebBridge bridge)
    {
        var host = new WebAppHost(app, bridge, 640, 480);
        host.OnFrame(bridge.Clock);
        RunUntilAtRest(host, bridge);
        return host;
    }

    private static void RunUntilAtRest(WebAppHost host, FakeWebBridge bridge)
    {
        for (int i = 0; i < 60 && host.IsFrameScheduled; i++)
        {
            bridge.Clock += 0.1;
            host.OnFrame(bridge.Clock);
        }
    }

    private static bool FrameComes(WebAppHost host) => SpinWait.SpinUntil(() => host.IsFrameScheduled, 5000);

    [Test]
    public async Task ACommandPostedWithNoInputIsRunAndDrawn()
    {
        var bridge = new FakeWebBridge();
        var app = new WebWakeApp();
        using WebAppHost host = OpenAtRest(app, bridge);
        bool atRest = !host.IsFrameScheduled;
        int drawn = bridge.DrawCalls;

        // A browser has one thread: a reply arrives on it, between frames.
        app.PostArrived();
        bool asked = host.IsFrameScheduled;
        RunUntilAtRest(host, bridge);

        await Assert.That(atRest).IsTrue();
        await Assert.That(asked).IsTrue();
        await Assert.That(app.Shown).IsEqualTo("Arrived");
        await Assert.That(bridge.DrawCalls).IsGreaterThan(drawn);
        await Assert.That(host.IsFrameScheduled).IsFalse();
    }

    [Test]
    public async Task ACommandPostedBeforeTheFirstFrameIsRun()
    {
        var bridge = new FakeWebBridge();
        var app = new WebWakeApp();
        app.PostArrived();
        using WebAppHost host = OpenAtRest(app, bridge);

        await Assert.That(app.Shown).IsEqualTo("Arrived");
    }

    [Test]
    public async Task ACommandPostedFromAnotherThreadIsRunAndDrawn()
    {
        var bridge = new FakeWebBridge();
        var app = new WebWakeApp();
        using WebAppHost host = OpenAtRest(app, bridge);

        Task.Run(app.PostArrived).Wait();
        bool asked = host.IsFrameScheduled;
        RunUntilAtRest(host, bridge);

        await Assert.That(asked).IsTrue();
        await Assert.That(app.Shown).IsEqualTo("Arrived");
    }

    [Test]
    public async Task TheRestOfAnAwaitingCommandIsRunAndDrawn()
    {
        var bridge = new FakeWebBridge();
        var app = new WebWakeApp();
        using WebAppHost host = OpenAtRest(app, bridge);
        host.OnPointerDown(60, 36, button: 0, clicks: 1, KeyModifiers.None);
        host.OnPointerUp(60, 36, button: 0, KeyModifiers.None);
        RunUntilAtRest(host, bridge);
        string whileAsking = app.Shown;

        app.Answer.SetResult("12 files");
        bool asked = FrameComes(host);
        RunUntilAtRest(host, bridge);

        await Assert.That(whileAsking).IsEqualTo("Asking");
        await Assert.That(asked).IsTrue();
        await Assert.That(app.Shown).IsEqualTo("12 files");
    }

    [Test]
    public async Task AnImageThatFinishesLoadingIsDrawn()
    {
        var bridge = new FakeWebBridge();
        var app = new WebWakeApp();
        using WebAppHost host = OpenAtRest(app, bridge);

        app.Picture = ImageSource.Load(TestImages.PathOf("badge.png"));
        bool asked = FrameComes(host);
        app.PostArrived();
        RunUntilAtRest(host, bridge);

        await Assert.That(asked).IsTrue();
        await Assert.That(app.Picture.State).IsEqualTo(ImageState.Ready);
        await Assert.That(app.PictureWidth).IsEqualTo(64);
    }

    [Test]
    public async Task AClosedPageAsksForNoMoreFrames()
    {
        var bridge = new FakeWebBridge();
        var app = new WebWakeApp();
        WebAppHost host = OpenAtRest(app, bridge);
        host.Dispose();
        int asked = bridge.RafRequests;

        app.PostArrived();
        await Task.Run(app.PostArrived);

        await Assert.That(bridge.RafRequests).IsEqualTo(asked);
    }
}
