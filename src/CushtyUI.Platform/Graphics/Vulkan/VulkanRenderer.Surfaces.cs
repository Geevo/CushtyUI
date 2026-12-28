using CushtyUI.Scene;

namespace CushtyUI.Graphics.Vulkan;

internal sealed unsafe partial class VulkanRenderer
{
    private SurfaceCache<Surface>? _surfaces;
    public bool SupportsSurfaces => true;

    private sealed class Surface(VulkanRenderer renderer) : SurfaceTarget
    {
        private Texture? _colour;
        private ulong _pool;
        private readonly ulong[] _sets = new ulong[FramesInFlight];

        public Texture Colour => _colour!;
        public ulong Set => _sets[renderer._slotCursor];

        protected override void Create(uint width, uint height)
        {
            renderer.MakeTexture(ref _colour, width, height, 1, renderer._format, target: true);
            _pool = MakeQuadPool(renderer._gpu!, FramesInFlight);
            ulong layout = renderer._programs!.QuadSetLayout;
            for (int i = 0; i < _sets.Length; i++)
            {
                _sets[i] = renderer.MakeSet(_pool, layout);
            }
        }

        protected override void Draw(in SurfaceDraw draw)
        {
            Gpu gpu = renderer._gpu!;
            renderer.LayOut(Colour, Vk.LayoutTarget);
            var area = new Rect { Width = Colour.Width, Height = Colour.Height };
            renderer.BeginPass(renderer._programs!.ClearPass, Colour.Framebuffers[0], area, default);
            Vk.CmdEndRenderPass(renderer.Commands);
            renderer.LayOut(Colour, Vk.LayoutTarget); // order the clear before the app's attachment writes
            var frame = new GpuSurfaceFrame(GpuSurfaceApi.Vulkan, draw, renderer._slotCursor, gpu.Device,
                renderer.Commands, Colour.Image, Colour.Views[0], gpu.Physical, gpu.Family)
            {
                Format = renderer._format,
            };
            Drawing.Draw(frame);
            renderer.LayOut(Colour, Vk.LayoutRead);
        }

        public override void Dispose()
        {
            FrameSlot slot = renderer._slots[renderer._slotCursor];
            (slot.RetiredSurfaces ??= []).Add((Drawing, _pool));
            renderer.Retire(_colour);
        }
    }

    // Framebuffers and pipelines made by the app may still be in use. Dispose them before their attachment views.
    private void ReleaseRetired(FrameSlot slot)
    {
        if (slot.RetiredSurfaces is { Count: > 0 } retired)
        {
            foreach ((IGpuSurface drawing, ulong pool) in retired)
            {
                drawing?.Dispose();
                Vk.DestroyDescriptorPool(_gpu!.Device, pool, 0);
            }

            retired.Clear();
        }

        _gpu!.Destroy(slot.Retired);
    }
}
