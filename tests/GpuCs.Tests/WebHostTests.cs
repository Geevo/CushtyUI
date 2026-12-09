using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.UI;
using GpuCs.Web;

namespace GpuCs.Tests;

internal sealed class FakeWebBridge : IWebBridge
{
    public double Clock { get; set; } = 1.0;
    public int RafRequests { get; private set; }
    public int DrawCalls { get; private set; }
    public int LastQuadCount { get; private set; }
    public int GrayAtlasUploads { get; private set; }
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

    public void SetCursor(PointerCursor cursor)
    {
    }

    public void SetTitle(string title)
    {
    }

    public void SetClipboardText(string text)
    {
    }
}

internal sealed class CounterWebApp : IWebApp<int>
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

    public void Render(Ui<int> ui)
    {
        using (ui.Column().Grow().Pad(16).Gap(8).Fill(ui.Theme.Background))
        {
            ui.Button("Tap", 1, ButtonKind.Primary).Width(120).Height(40);
            ui.Text($"Clicks: {Clicks}");
        }
    }
}

public class WebHostTests
{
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
}
