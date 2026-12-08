using GpuCs.Desktop;
using GpuCs.Graphics.SdlGpu;
using GpuCs.UI;

namespace GpuCs.Tests;

public class OffscreenDeviceTests
{
    private sealed class TestApp : UiApp<Msg>
    {
        protected override void Render(Ui<Msg> ui) { ui.Root.Fill(ui.Theme.Background); ui.Text("hi"); }
        protected override void Update(UiContext ui, Msg message) { }
    }

    // Offscreen SDL_GPU devices are pooled across closed headless hosts rather than churned per host.
    [Test]
    [NotInParallel]
    public async Task AClosedRenderersOffscreenDeviceIsReusedByTheNextOne()
    {
        int before = SdlGpuRenderer.OffscreenDeviceCount;
        for (int i = 0; i < 30; i++)
        {
            using var host = new HeadlessHost(new TestApp(), new HeadlessOptions { Width = 64, Height = 64 });
            host.Settle();
            await Assert.That(host.RendererDescription).IsNotEqualTo("none");
        }

        await Assert.That(SdlGpuRenderer.OffscreenDeviceCount - before).IsLessThanOrEqualTo(1);
    }
}
