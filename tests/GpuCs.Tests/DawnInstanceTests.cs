using GpuCs.Desktop;
using GpuCs.Graphics.WebGpu;
using GpuCs.UI;

namespace GpuCs.Tests;

public class DawnInstanceTests
{
    private sealed class TestApp : UiApp<Msg>
    {
        protected override void Render(Ui<Msg> ui) { ui.Root.Fill(ui.Theme.Background); ui.Text("hi"); }
        protected override void Update(UiContext ui, Msg message) { }
    }

    // On NVIDIA's Wayland driver destroying a Vulkan instance clears the driver's libwayland table for the whole
    // process: a window closing (its instance freed later by the GC) crashed the windows still open, or the next to
    // open. So instances are never destroyed; a closed window's is the next window's.
    [Test]
    [NotInParallel] // counts the instances made: another test's renderer would be counted too
    public async Task AClosedRenderersDawnInstanceIsTheNextOnesNotDestroyed()
    {
        int before = WebGpuRenderer.DawnInstanceCount;
        for (int i = 0; i < 30; i++)
        {
            using var host = new HeadlessHost(new TestApp(), new HeadlessOptions { Width = 64, Height = 64 });
            host.Settle();
            await Assert.That(host.RendererDescription).IsNotEqualTo("none");
        }
        // One made for the first renderer if no closed one's was waiting, none after: one per renderer would be 30.
        await Assert.That(WebGpuRenderer.DawnInstanceCount - before).IsLessThanOrEqualTo(1);
    }
}
