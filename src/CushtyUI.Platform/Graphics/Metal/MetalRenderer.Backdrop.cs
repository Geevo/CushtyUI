using CushtyUI.Rendering;
using CushtyUI.Scene;

namespace CushtyUI.Graphics.Metal;

// Glass backdrops. A frame with glass draws everything before a glass segment into a sampleable main target
// (_sceneTexture in windowed mode, _targetTexture in offscreen mode), then halves and blurs the region under
// the glass directly from that target into a layer of _backdropTexture (RGBA16F), then resumes drawing with the
// glass quad sampling that layer.
internal sealed unsafe partial class MetalRenderer
{
    private readonly nint[] _glassBuffers = new nint[FramesInFlight];
    private uint _glassCapacity;
    private readonly nint[] _liquidBuffers = new nint[FramesInFlight];
    private uint _liquidCapacity;

    private uint _backdropWidth, _backdropHeight;
    private nint _halfTexture, _blurredXTexture, _backdropTexture;

    public int LastBackdropBlurs => _plan.Blurs;
    public int LastBackdropSegments => _plan.SegmentCount;

    private void CreateBackdropBasics()
    {
        EnsureGlassCapacity(4);
        EnsureLiquidCapacity(8);
        CreateBackdropArray(1, 1);
    }

    private void EnsureGlassCapacity(int count) =>
        EnsureCapacity(_glassBuffers, ref _glassCapacity, 4, count, GlassPrimitive.SizeInBytes);

    private void EnsureLiquidCapacity(int count) =>
        EnsureCapacity(_liquidBuffers, ref _liquidCapacity, 8, count, LiquidShape.SizeInBytes);

    private void CreateBackdropArray(uint width, uint height)
    {
        MakeTexture(
            ref _backdropTexture, width, height, FramePlan.BackdropLayers, Mtl.FormatRgba16Float, target: true);
        _plan.ForgetBackdrops();
    }

    private void EnsureBackdropTextures()
    {
        uint width = FramePlan.Room(_backdropWidth, _width, MaxTextureSide);
        uint height = FramePlan.Room(_backdropHeight, _height, MaxTextureSide);
        if (_backdropWidth == width && _backdropHeight == height && _halfTexture != 0)
        {
            return;
        }

        ReleaseBackdropTextures();
        _backdropWidth = width;
        _backdropHeight = height;
        uint halfWidth = FramePlan.Half(width);
        uint halfHeight = FramePlan.Half(height);
        MakeTexture(ref _halfTexture, halfWidth, halfHeight, 1, Mtl.FormatRgba16Float, target: true);
        MakeTexture(ref _blurredXTexture, halfWidth, halfHeight, 1, Mtl.FormatRgba16Float, target: true);
        CreateBackdropArray(halfWidth, halfHeight);
    }

    private void ReleaseBackdropTextures()
    {
        ObjC.Release(ref _halfTexture);
        ObjC.Release(ref _blurredXTexture);
        _backdropWidth = _backdropHeight = 0;
    }

    private void ReleaseBackdrop()
    {
        ReleaseBackdropTextures();
        ObjC.Release(ref _backdropTexture);
        ReleaseBuffers(_glassBuffers, ref _glassCapacity);
        ReleaseBuffers(_liquidBuffers, ref _liquidCapacity);
    }

    private void BlurPassDraw(
        nint target, int slice, nint source, in FramePlan.BlurPass pass, int x0, int y0, int x1, int y1)
    {
        uint width = FramePlan.Half(_backdropWidth);
        uint height = FramePlan.Half(_backdropHeight);
        x0 = Math.Max(x0, 0);
        y0 = Math.Max(y0, 0);
        x1 = Math.Min(x1, (int)width);
        y1 = Math.Min(y1, (int)height);
        if (x1 <= x0 || y1 <= y0)
        {
            return;
        }

        nint encoder = BeginPass(target, slice, clear: false, default);
        SetViewport(encoder, width, height);
        SetScissor(encoder, x0, y0, x1 - x0, y1 - y0);
        FramePlan.BlurPass constants = pass;
        ObjC.Call(encoder, Sel.SetPipeline, _gpu!.Pipeline(Shader.Blur, Mtl.FormatRgba16Float));
        ObjC.Call(encoder, Sel.SetFragmentBytes, (nint)(&constants), sizeof(FramePlan.BlurPass), 0);
        ObjC.Call(encoder, Sel.SetFragmentTexture, source, 0);
        ObjC.Call(encoder, Sel.SetFragmentSampler, _gpu.LinearSampler, 0);
        ObjC.Call(encoder, Sel.Draw, Mtl.Triangles, 0, 3, 1);
        ObjC.Call(encoder, Sel.EndEncoding);
    }

    private void EncodeBackdrop(nint mainTarget, int segmentIndex)
    {
        ref readonly FramePlan.Segment segment = ref _plan.SegmentAt(segmentIndex);
        FramePlan.Regions regions = segment.Regions;
        BlurPassDraw(
            _halfTexture, 0, mainTarget, _plan.BlurPassAt(segmentIndex, 0),
            regions.ReadX0, regions.ReadY0, regions.ReadX1, regions.ReadY1);
        BlurPassDraw(
            _blurredXTexture, 0, _halfTexture, _plan.BlurPassAt(segmentIndex, 1),
            regions.WrittenX0, regions.ReadY0, regions.WrittenX1, regions.ReadY1);
        BlurPassDraw(
            _backdropTexture, segment.Layer, _blurredXTexture, _plan.BlurPassAt(segmentIndex, 2),
            regions.WrittenX0, regions.WrittenY0, regions.WrittenX1, regions.WrittenY1);
    }
}
