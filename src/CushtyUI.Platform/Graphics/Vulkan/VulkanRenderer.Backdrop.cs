using CushtyUI.Rendering;

namespace CushtyUI.Graphics.Vulkan;

// Glass backdrops. A frame with glass draws everything before a glass segment into a target a shader can read
// (_sceneTexture in a window, _targetTexture offscreen), halves and blurs the region under the glass from it into
// a layer of _backdropTexture (RGBA16F), then goes on drawing with the glass quad reading that layer.
internal sealed unsafe partial class VulkanRenderer
{
    private uint _backdropWidth, _backdropHeight;
    private Texture? _halfTexture, _blurredXTexture, _backdropTexture;

    public int LastBackdropBlurs => _plan.Blurs;
    public int LastBackdropSegments => _plan.SegmentCount;

    private void CreateBackdropArray(uint width, uint height)
    {
        MakeTexture(
            ref _backdropTexture, width, height, FramePlan.BackdropLayers, Vk.FormatRgba16Float, target: true);
        _plan.ForgetBackdrops();
    }

    private void EnsureBackdropTextures()
    {
        uint width = FramePlan.Room(_backdropWidth, _width, MaxTextureSide);
        uint height = FramePlan.Room(_backdropHeight, _height, MaxTextureSide);
        if (_backdropWidth == width && _backdropHeight == height)
        {
            return;
        }

        _backdropWidth = width;
        _backdropHeight = height;
        uint halfWidth = FramePlan.Half(width);
        uint halfHeight = FramePlan.Half(height);
        MakeTexture(ref _halfTexture, halfWidth, halfHeight, 1, Vk.FormatRgba16Float, target: true);
        MakeTexture(ref _blurredXTexture, halfWidth, halfHeight, 1, Vk.FormatRgba16Float, target: true);
        CreateBackdropArray(halfWidth, halfHeight);
    }

    private void ReleaseBackdropTextures()
    {
        Retire(_halfTexture);
        Retire(_blurredXTexture);
        _backdropWidth = _backdropHeight = 0;
    }

    // DescribeSets wrote a set for each of the blur's passes, with the texture it reads.
    private void BlurPassDraw(
        Texture target, int layer, Texture source, int segment, int pass, int x0, int y0, int x1, int y1)
    {
        if (x1 <= x0 || y1 <= y0)
        {
            return;
        }

        FrameSlot slot = _slots[_slotCursor];
        FramePlan.BlurPass constants = _plan.BlurPassAt(segment, pass);
        uint offset = WriteConstants(&constants, (uint)sizeof(FramePlan.BlurPass));
        var area = new Rect { X = x0, Y = y0, Width = (uint)(x1 - x0), Height = (uint)(y1 - y0) };
        const int FirstFragmentSet = 2;
        const int Sets = 2;
        ulong* sets = stackalloc ulong[Sets] { slot.BlurSets[pass], slot.ConstantSet };
        LayOut(source, Vk.LayoutRead);
        LayOut(target, layer, Vk.LayoutTarget);
        BeginPass(_programs!.BlurPass, target.Framebuffers[layer], area, default);
        SetViewport(target.Width, target.Height);
        Vk.CmdBindPipeline(Commands, 0, _programs.BlurPipeline);
        Vk.CmdBindDescriptorSets(Commands, 0, _programs.BlurLayout, FirstFragmentSet, Sets, sets, 1, &offset);
        Vk.CmdDraw(Commands, 3, 1, 0, 0);
        Vk.CmdEndRenderPass(Commands);
    }

    private void EncodeBackdrop(Texture mainTarget, int segment)
    {
        int layer = _plan.SegmentAt(segment).Layer;
        FramePlan.Regions regions = _plan.SegmentAt(segment).Regions;
        BlurPassDraw(
            _halfTexture!, 0, mainTarget, segment, 0,
            regions.ReadX0, regions.ReadY0, regions.ReadX1, regions.ReadY1);
        BlurPassDraw(
            _blurredXTexture!, 0, _halfTexture!, segment, 1,
            regions.WrittenX0, regions.ReadY0, regions.WrittenX1, regions.ReadY1);
        BlurPassDraw(
            _backdropTexture!, layer, _blurredXTexture!, segment, 2,
            regions.WrittenX0, regions.WrittenY0, regions.WrittenX1, regions.WrittenY1);
    }
}
