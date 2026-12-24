using CushtyUI.Rendering;
using CushtyUI.Scene;

namespace CushtyUI.Graphics.D3D11;

// Glass backdrops. A frame with glass draws everything before a glass segment into a sampleable main target
// (_sceneTexture in windowed mode, _targetTexture in offscreen mode), then halves and blurs the region under
// the glass directly from that target (no separate capture copy!) into a layer of _backdropTexture (RGBA16F),
// then resumes drawing with the glass quad sampling that layer.
internal sealed unsafe partial class D3D11Renderer
{
    private nint _blurVertex, _blurPixel;
    private StructuredBuffer _glassBuffer;
    private uint _glassCapacity;
    private StructuredBuffer _liquidBuffer;
    private uint _liquidCapacity;

    private uint _backdropWidth, _backdropHeight;
    private Texture? _halfTexture, _blurredXTexture, _backdropTexture;

    public int LastBackdropBlurs => _plan.Blurs;
    public int LastBackdropSegments => _plan.SegmentCount;

    private void CreateBackdropBasics()
    {
        _blurVertex = CreateShader("blur.vert", vertex: true);
        _blurPixel = CreateShader("blur.frag", vertex: false);
        EnsureGlassCapacity(4);
        EnsureLiquidCapacity(8);
        CreateBackdropArray(1, 1);
    }

    private void EnsureGlassCapacity(int count)
    {
        if ((uint)count <= _glassCapacity)
        {
            return;
        }

        uint capacity = Math.Max(4u, _glassCapacity);
        while (capacity < (uint)count)
        {
            capacity *= 2;
        }

        if (_glassCapacity > 0)
        {
            QuadBufferGrowths++;
        }

        _glassBuffer.Release();
        _glassCapacity = capacity;
        _glassBuffer = CreateStructuredBuffer(capacity, GlassPrimitive.SizeInBytes);
    }

    private void EnsureLiquidCapacity(int count)
    {
        if ((uint)count <= _liquidCapacity)
        {
            return;
        }

        uint capacity = Math.Max(8u, _liquidCapacity);
        while (capacity < (uint)count)
        {
            capacity *= 2;
        }

        if (_liquidCapacity > 0)
        {
            QuadBufferGrowths++;
        }

        _liquidBuffer.Release();
        _liquidCapacity = capacity;
        _liquidBuffer = CreateStructuredBuffer(capacity, LiquidShape.SizeInBytes);
    }

    private void CreateBackdropArray(uint width, uint height)
    {
        MakeTexture(
            ref _backdropTexture, width, height, FramePlan.BackdropLayers, Native.FormatRgba16Float, target: true);
        _plan.ForgetBackdrops();
    }

    private void EnsureBackdropTextures()
    {
        uint width = FramePlan.Room(_backdropWidth, _width, MaxTextureSide);
        uint height = FramePlan.Room(_backdropHeight, _height, MaxTextureSide);
        if (_backdropWidth == width && _backdropHeight == height && _halfTexture != null)
        {
            return;
        }

        ReleaseBackdropTextures();
        _backdropWidth = width;
        _backdropHeight = height;
        uint halfWidth = FramePlan.Half(width);
        uint halfHeight = FramePlan.Half(height);
        MakeTexture(ref _halfTexture, halfWidth, halfHeight, 1, Native.FormatRgba16Float, target: true);
        MakeTexture(ref _blurredXTexture, halfWidth, halfHeight, 1, Native.FormatRgba16Float, target: true);
        CreateBackdropArray(halfWidth, halfHeight);
    }

    private void ReleaseBackdropTextures()
    {
        _halfTexture?.Release();
        _blurredXTexture?.Release();
        _backdropWidth = _backdropHeight = 0;
    }

    private void ReleaseBackdrop()
    {
        ReleaseBackdropTextures();
        _backdropTexture?.Release();
        _glassBuffer.Release();
        _glassCapacity = 0;
        _liquidBuffer.Release();
        _liquidCapacity = 0;
        Native.Release(ref _blurVertex);
        Native.Release(ref _blurPixel);
    }

    private void BlurPassDraw(
        nint target, Texture source, in FramePlan.BlurPass pass, int x0, int y0, int x1, int y1)
    {
        if (x1 <= x0 || y1 <= y0)
        {
            return;
        }

        SetTarget(target);
        SetViewport(FramePlan.Half(_backdropWidth), FramePlan.Half(_backdropHeight));
        SetScissor(x0, y0, x1, y1);
        FramePlan.BlurPass constants = pass;
        SetConstants(&constants, (uint)sizeof(FramePlan.BlurPass));
        SetProgram(_blurVertex, _blurPixel, blend: false, Native.TriangleList);
        nint view = source.Read;
        PixelResources(0, &view, 1);
        nint sampler = _linearSampler;
        PixelSamplers(&sampler, 1);
        Draw(3, 1);
    }

    private void EncodeBackdrop(Texture mainTarget, int segmentIndex)
    {
        ref readonly FramePlan.Segment segment = ref _plan.SegmentAt(segmentIndex);
        FramePlan.Regions regions = segment.Regions;
        BlurPassDraw(
            _halfTexture!.Targets[0], mainTarget, _plan.BlurPassAt(segmentIndex, 0),
            regions.ReadX0, regions.ReadY0, regions.ReadX1, regions.ReadY1);
        BlurPassDraw(
            _blurredXTexture!.Targets[0], _halfTexture, _plan.BlurPassAt(segmentIndex, 1),
            regions.WrittenX0, regions.ReadY0, regions.WrittenX1, regions.ReadY1);
        BlurPassDraw(
            _backdropTexture!.Targets[segment.Layer], _blurredXTexture, _plan.BlurPassAt(segmentIndex, 2),
            regions.WrittenX0, regions.WrittenY0, regions.WrittenX1, regions.WrittenY1);
    }
}
