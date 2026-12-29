using CushtyUI.Hosting;
using CushtyUI.Platform;
using CushtyUI.Text;
using CushtyUI.Web;

namespace CushtyUI.Tests;

internal sealed class FakeWebBridge : IWebBridge
{
    public double Clock { get; set; } = 1.0;
    public List<uint> Drawn { get; } = [];
    public int RafRequests { get; private set; }
    public int DrawCalls { get; private set; }
    public int LastQuadCount { get; private set; }
    public int GrayAtlasUploads { get; private set; }
    /// <summary>True once the host uploads image data beyond the initial empty atlas.</summary>
    public bool UploadedImagePixels { get; private set; }
    public int SurfaceWidth { get; private set; }
    public int SurfaceHeight { get; private set; }

    public double NowSeconds() => Clock;

    public void RequestAnimationFrame() => RafRequests++;

    public bool InitWebGpu(int pixelWidth, int pixelHeight, out string adapterName, out string surfaceFormat)
    {
        SurfaceWidth = pixelWidth;
        SurfaceHeight = pixelHeight;
        adapterName = "FakeWebGPU";
        surfaceFormat = "bgra8unorm";
        return true;
    }

    public void ResizeSurface(int pixelWidth, int pixelHeight)
    {
        SurfaceWidth = pixelWidth;
        SurfaceHeight = pixelHeight;
    }

    public void UploadGrayAtlas(int atlasSize, int x, int y, int width, int height, ReadOnlySpan<byte> pixels) =>
        GrayAtlasUploads++;

    public void UploadColorAtlas(int atlasSize, int x, int y, int width, int height, ReadOnlySpan<byte> pixels)
    {
    }

    public void UploadImageAtlas(int atlasSize, int x, int y, int width, int height, ReadOnlySpan<byte> pixels)
    {
        UploadedImagePixels |= pixels.ContainsAnyExcept((byte)0);
    }

    public void DrawFrame(
        int pixelWidth,
        int pixelHeight,
        float scale,
        ColorF clear,
        int quadCount,
        ReadOnlySpan<byte> quads,
        int transformCount,
        ReadOnlySpan<byte> transforms,
        int glassCount,
        ReadOnlySpan<byte> glasses,
        int liquidCount,
        ReadOnlySpan<byte> liquids,
        int firstGlassQuad)
    {
        DrawCalls++;
        LastQuadCount = quadCount;
    }

    public FontMetrics MeasureFont(FontId font, float size) => new(size * 0.8f, size * 0.2f, size * 0.2f);

    public float MeasureCodepoint(FontId font, float size, uint codepoint) => size * 0.6f;

    public bool RasterizeCodepoint(
        FontId font,
        uint codepoint,
        float pixelSize,
        float subpixelX,
        Span<byte> destination,
        out WebGlyphMetrics metrics)
    {
        Drawn.Add(codepoint);
        if (codepoint <= ' ')
        {
            metrics = default;
            return false;
        }

        int width = Math.Max(4, (int)MathF.Ceiling(pixelSize * 0.5f));
        int height = Math.Max(6, (int)MathF.Ceiling(pixelSize * 0.8f));
        destination[..(width * height)].Fill(255);
        metrics = new WebGlyphMetrics(width, height, 0, height, false);
        return true;
    }

    public bool TextInputActive { get; private set; }
    public string LastClipboard { get; private set; } = "";
    public PointerCursor LastCursor { get; private set; }

    public void SetCursor(PointerCursor cursor) => LastCursor = cursor;

    public void SetTitle(string title)
    {
    }

    // None: the language is the process's, and a test that sets it runs alone.
    public string PreferredLanguages() => "";

    public (string Tag, bool RightToLeft) LastLanguage { get; private set; }

    public void SetLanguage(string tag, bool rightToLeft) => LastLanguage = (tag, rightToLeft);

    public void SetClipboardText(string text) => LastClipboard = text;

    public void SetTextInputActive(bool active) => TextInputActive = active;

    public bool MirrorsSemantics { get; set; }
    public List<string> SemanticUpdates { get; } = [];
    public List<byte[]> SemanticMoves { get; } = [];

    public void UpdateSemantics(string changes) => SemanticUpdates.Add(changes);

    public void MoveSemantics(ReadOnlySpan<byte> moves) => SemanticMoves.Add(moves.ToArray());
}

internal sealed class CounterWebApp : View<int>, IWebApp<int>
{
    public int Clicks { get; private set; }

    public Theme Theme => Theme.Dark;

    public void Update(int message)
    {
        if (message == 1)
        {
            Clicks++;
        }
    }

    protected override void Render()
    {
        using (Column().Grow().Pad(16).Gap(8).Fill(Colors.Background))
        {
            Button("Tap", 1, ButtonKind.Primary).Width(120).Height(40);
            Text($"Clicks: {Clicks}");
        }
    }
}

internal sealed class WritingWebApp : App
{
    public TextEditor Editor { get; } = new();

    protected override void Render()
    {
        using (Column())
        {
            Text("\U0001F600 \U0001F680");
            TextField(Editor, "hint");
        }
    }
}

public class WebHostTests
{
    private sealed class DragApp : View<int>, IWebApp<int>
    {
        public readonly PointerDrag DragState = new(PointerButton.Right);

        protected override void Render() => Box().Size(100).OnDrag(DragState, 1);

        public void Update(int message) { }
    }

    [Test]
    public async Task WebDragKeepsTheBrowserButtonThatPressedIt()
    {
        var bridge = new FakeWebBridge();
        var app = new DragApp();
        using var host = new WebHost<int>(app, bridge, 640, 480);
        host.OnFrame(bridge.Clock);
        host.OnPointerDown(40, 40, button: 0, clicks: 1, KeyModifiers.None);
        host.OnPointerUp(40, 40, button: 0, KeyModifiers.None);
        await Assert.That(app.DragState.Button).IsEqualTo(PointerButton.None);

        host.OnPointerDown(40, 40, button: 2, clicks: 1, KeyModifiers.None);
        host.OnPointerUp(40, 40, button: 0, KeyModifiers.None);
        host.OnPointerMove(80, 80);
        await Assert.That(app.DragState.Phase).IsEqualTo(DragPhase.Move);
        host.OnPointerUp(80, 80, button: 2, KeyModifiers.None);
        await Assert.That(app.DragState.Phase).IsEqualTo(DragPhase.Up);
        await Assert.That(app.DragState.Button).IsEqualTo(PointerButton.Right);
    }

    [Test]
    public async Task EmojiAreDrawnAsThemselves()
    {
        var bridge = new FakeWebBridge();
        using var host = new WebAppHost(new WritingWebApp(), bridge, 640, 480, scale: 1f, darkMode: true);
        host.OnFrame(bridge.Clock);

        await Assert.That(bridge.Drawn).Contains(0x1F600u);
        await Assert.That(bridge.Drawn).Contains(0x1F680u);
        await Assert.That(bridge.Drawn.Exists(character => character is >= 0xD800 and < 0xE000)).IsFalse();
    }

    [Test]
    public async Task TextLongerThanAnEventIsTypedWhole()
    {
        var bridge = new FakeWebBridge();
        var app = new WritingWebApp();
        using var host = new WebAppHost(app, bridge, 640, 480, scale: 1f, darkMode: true);
        host.OnFrame(bridge.Clock);
        host.OnPointerDown(60, 40, button: 0, clicks: 1, KeyModifiers.None);
        host.OnPointerUp(60, 40, button: 0, KeyModifiers.None);

        // An emoji lies across the end of the first piece, which must not cut it in half.
        string dictated = new string('a', PlatformEvent.MaxText - 1) + "\U0001F600" + new string('b', 100);
        host.OnTextInput(dictated);

        await Assert.That(app.Editor.Value.ToString()).IsEqualTo(dictated);
    }

    [Test]
    public async Task RendersQuadsUploadsAtlasAndStopsSchedulingWhenIdle()
    {
        var bridge = new FakeWebBridge();
        var app = new CounterWebApp();
        using var host = new WebHost<int>(app, bridge, 640, 480, scale: 2f);

        await Assert.That(host.IsFrameScheduled).IsTrue();
        await Assert.That(bridge.SurfaceWidth).IsEqualTo(1280);
        await Assert.That(bridge.SurfaceHeight).IsEqualTo(960);

        host.OnFrame(bridge.Clock);
        await Assert.That(bridge.DrawCalls).IsEqualTo(1);
        await Assert.That(bridge.LastQuadCount).IsGreaterThan(0);
        await Assert.That(bridge.GrayAtlasUploads).IsGreaterThan(0);

        // Advance time until springs settle: once idle, no further rAF callbacks are scheduled.
        for (int step = 0; step < 30 && host.IsFrameScheduled; step++)
        {
            bridge.Clock += 0.1;
            host.OnFrame(bridge.Clock);
        }

        await Assert.That(host.IsFrameScheduled).IsFalse();
        int rafAtIdle = bridge.RafRequests;

        // Clicking the button dispatches Update, marks dirty, and schedules a new frame.
        host.OnPointerDown(60, 36, button: 0, clicks: 1, KeyModifiers.None);
        host.OnPointerUp(60, 36, button: 0, KeyModifiers.None);
        await Assert.That(app.Clicks).IsEqualTo(1);
        await Assert.That(bridge.RafRequests).IsGreaterThan(rafAtIdle);

        bridge.Clock += 0.016;
        host.OnFrame(bridge.Clock);
        await Assert.That(bridge.DrawCalls).IsGreaterThan(1);

        // Resizing updates the WebGPU surface dimensions on the next frame.
        host.OnResize(800, 600, 1.5f);
        bridge.Clock += 0.016;
        host.OnFrame(bridge.Clock);
        await Assert.That(bridge.SurfaceWidth).IsEqualTo(1200);
        await Assert.That(bridge.SurfaceHeight).IsEqualTo(900);
    }

    [Test]
    public async Task WebAppHostDispatchesPlatformHooks()
    {
        var bridge = new FakeWebBridge();
        var app = new HookRecorderApp();
        using var host = new WebAppHost(app, bridge, 640, 480, scale: 1f, darkMode: true);
        host.OnFrame(bridge.Clock);

        host.OnSystemThemeChanged(darkMode: false);
        await Assert.That(app.LastTheme).IsEqualTo(SystemTheme.Light);

        host.OnPointerLeave();
        await Assert.That(app.SawPointerLeave).IsTrue();

        host.OnWindowFocus(false);
        await Assert.That(app.Active).IsFalse();

        host.OnWindowFocus(true);
        await Assert.That(app.Active).IsTrue();

        host.OnTextEditing("ni", 2);
        await Assert.That(app.LastComposition).IsEqualTo("ni");

        host.OnPaste("hello world");
        await Assert.That(app.LastPastedClipboard).IsEqualTo("hello world");

        // Requesting a wake delivers PresentationChanged on the next frame (used by virtualised lists like Chat).
        app.RequestWakeOnNextEvent = true;
        host.OnPointerMove(10, 10);
        bridge.Clock += 0.016;
        host.OnFrame(bridge.Clock);
        await Assert.That(app.SawPresentationChanged).IsTrue();
    }

    private sealed class HookRecorderApp : AppBase
    {
        public SystemTheme LastTheme { get; private set; } = SystemTheme.Dark;
        public bool SawPointerLeave { get; private set; }
        public bool Active { get; private set; } = true;
        public string LastComposition { get; private set; } = "";
        public string LastPastedClipboard { get; private set; } = "";
        public bool RequestWakeOnNextEvent { get; set; }
        public bool SawPresentationChanged { get; private set; }

        public override void OnEvent(UiContext ui, in PlatformEvent platformEvent)
        {
            if (RequestWakeOnNextEvent)
            {
                RequestWakeOnNextEvent = false;
                ui.Snapshot.RequestWake();
            }

            switch (platformEvent.Kind)
            {
                case PlatformEventKind.PresentationChanged:
                    SawPresentationChanged = true;
                    break;
                case PlatformEventKind.SystemThemeChanged:
                    LastTheme = platformEvent.SystemTheme;
                    break;
                case PlatformEventKind.PointerLeave:
                    SawPointerLeave = true;
                    break;
                case PlatformEventKind.Activated:
                    Active = true;
                    break;
                case PlatformEventKind.Deactivated:
                    Active = false;
                    break;
                case PlatformEventKind.TextEditing:
                    LastComposition = PlatformEvent.GetText(in platformEvent).ToString();
                    break;
                case PlatformEventKind.KeyDown when platformEvent.Key == 'v'
                    && platformEvent.Modifiers == KeyModifiers.Ctrl:
                    char[] buf = new char[64];
                    int len = ui.TextInput?.GetClipboardText(ref buf) ?? 0;
                    LastPastedClipboard = new string(buf, 0, len);
                    break;
            }
        }
    }
}
