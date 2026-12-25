using CushtyUI.Hosting;
using CushtyUI.Imaging;
using CushtyUI.Text;

namespace CushtyUI.Tests;

// A button that springs a box from narrow to wide and back.
internal sealed partial class SpringOnKeyApp : App
{
    public bool Wide;

    protected override void Render()
    {
        Root.Pad(16).Gap(12);
        Button("Grow", GrowCommand);
        Box().Size(Wide ? 200 : 40, 40).Fill(Colors.Accent).Animate(Theme.Spring);
    }

    [Command]
    private void Grow() => Wide = !Wide;
}

// Decodes as the app does, once it is let to.
internal sealed class HeldDecoder : IImageDecoder
{
    public readonly ManualResetEventSlim Go = new();

    public string Name => "held";

    public bool TryDecode(ReadOnlySpan<byte> data, out int width, out int height, out byte[] rgba, out string? error)
    {
        Go.Wait(TimeSpan.FromSeconds(10));
        return BuiltInDecoder.Instance.TryDecode(data, out width, out height, out rgba, out error);
    }
}

// Shows a photo, and opens a window that lets the photo finish loading.
internal sealed class PhotoThenWindowApp(ImageSource photo, HeldDecoder decoder) : App
{
    private bool _opened;

    protected override void Render()
    {
        Root.Pad(0).AlignItems(Align.Start);
        Image(photo, id: 1, label: "Photo").Width(150);
        if (!_opened)
        {
            _opened = true;
            OpenWindow(new FinishesPhotoApp(decoder), new WindowOptions { Title = "Second" });
        }
    }
}

// Once settle has nothing left but the photo to wait for, which is when it asks after the app's work, this renders
// again and the photo finishes in that render.
internal sealed class FinishesPhotoApp(HeldDecoder decoder) : App
{
    private bool _finish;

    internal override int RunningWork
    {
        get
        {
            if (!_finish)
            {
                _finish = true;
                Invalidate();
            }

            return 0;
        }
    }

    protected override void Render()
    {
        Text("Second");
        if (_finish)
        {
            decoder.Go.Set();
            SpinWait.SpinUntil(() => ImageSource.Pending == 0, TimeSpan.FromSeconds(10));
        }
    }
}

// Its work ends as settle asks after it, the result queued for the window just before.
internal sealed partial class EndingWorkApp : App
{
    private string _result = "Working";
    private bool _ended;

    internal override int RunningWork
    {
        get
        {
            if (!_ended)
            {
                _ended = true;
                var worker = new Thread(() => Post(FinishCommand)); // posts from its own thread, as such work does
                worker.Start();
                worker.Join();
            }

            return 0;
        }
    }

    public string Shown { get; private set; } = "";

    protected override void Render()
    {
        Text(_result);
        Shown = _result;
    }

    [Command]
    private void Finish() => _result = "Done";
}

public class ScriptSettleTests
{
    // The second window is handled after the first, so the photo finished with the first already done for that round:
    // settle returned with it laid out as if still loading, 150 x 0.
    [Test, NotInParallel]
    public async Task SettleShowsAnImageThatFinishedAfterItsWindowWasHandled()
    {
        var decoder = new HeldDecoder();
        IImageDecoder before = ImageSource.Decoder;
        ImageSource.Decoder = decoder;
        try
        {
            using ImageSource photo = ImageSource.Load(TestImages.PathOf("photo.jpg"));
            var app = new PhotoThenWindowApp(photo, decoder);
            using var host = new HeadlessHost(
                app,
                new HeadlessOptions { Width = 400, Height = 300, Render = false });
            host.Settle();
            await Assert.That(photo.State).IsEqualTo(ImageState.Ready);
            // Read from the tree: finding it by name would handle the window again first.
            RectF laidOut = app.Tree.LayoutRect(app.Tree.FindChild(ElementTree<Command>.RootVisualId, 1));
            await Assert.That((laidOut.Width, laidOut.Height)).IsEqualTo((150f, 100f));
        }
        finally
        {
            decoder.Go.Set();
            ImageSource.Decoder = before;
        }
    }

    // Alone, as the one above: an image loading in another test keeps settle going, which hides it.
    [Test, NotInParallel]
    public async Task SettleShowsTheResultOfWorkThatEndsAsItAsks()
    {
        var app = new EndingWorkApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 300, Render = false });
        host.Settle();
        await Assert.That(app.Shown).IsEqualTo("Done");
    }

    // key and type take nosettle as click does: what the key starts is left moving, to look at or film, where without
    // it the script steps frames until it stops.
    [Test]
    public async Task AKeyWithNoSettleLeavesWhatItStartsMoving()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        foreach (bool settle in new[] { true, false })
        {
            var app = new SpringOnKeyApp();
            using var host = new HeadlessHost(app, new HeadlessOptions { Width = 300, Height = 120, Fonts = fonts });
            host.Settle();
            string key = settle ? "key enter" : "key enter nosettle";
            var output = new StringWriter();
            int code = HeadlessScript.Execute(
                host,
                new StringReader($"focus \"Grow\"\n{key}\n"),
                output,
                interactive: false);
            await Assert.That(code).IsEqualTo(0).Because(output.ToString());
            await Assert.That(app.Wide).IsTrue();
            await Assert.That(host.Compositor.IsAnimating).IsEqualTo(!settle);
        }
    }
}
