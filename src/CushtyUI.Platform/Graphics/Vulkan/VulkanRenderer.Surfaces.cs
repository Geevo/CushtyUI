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
            nint device = renderer._gpu!.Device;
            DescriptorPoolSize* sizes = stackalloc DescriptorPoolSize[2];
            sizes[0] = new() { Type = Vk.DescriptorStorage, Count = FramesInFlight * Programs.QuadBuffers };
            sizes[1] = new() { Type = Vk.DescriptorImage, Count = FramesInFlight * Programs.QuadTextures };
            var poolInfo = new DescriptorPoolInfo { MaxSets = FramesInFlight, SizeCount = 2, Sizes = sizes };
            ulong pool;
            Vk.Check(Vk.CreateDescriptorPool(device, &poolInfo, 0, &pool), "vkCreateDescriptorPool");
            _pool = pool;
            ulong layout = renderer._programs!.QuadSetLayout;
            var info = new DescriptorSetInfo { Pool = pool, Count = 1, Layouts = &layout };
            for (int i = 0; i < _sets.Length; i++)
            {
                ulong set;
                Vk.Check(Vk.AllocateDescriptorSets(device, &info, &set), "vkAllocateDescriptorSets");
                _sets[i] = set;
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
