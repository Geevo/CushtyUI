using CushtyUI.Rendering;

namespace CushtyUI.Graphics.Gles;

// Layers and glass backdrops, as the D3D11 renderer has them. A group the scene fades as one is drawn into a texture
// of the window's size, one a depth, which the quad after it draws at the group's opacity. A frame with glass draws
// what is under it into a texture that can be read, halves and blurs the region under the glass into a layer of
// the backdrop array (RGBA16F where the driver draws into half floats, else RGBA8), and goes on drawing.
internal sealed unsafe partial class GlesRenderer
{
    private const int LayerDepths = FramePlan.MaxLayerDepths;

    private readonly GlesTexture?[] _layerTextures = new GlesTexture?[LayerDepths + 1];
    private uint _layerWidth, _layerHeight;
    private int _layerDepths;
    private GlesTexture? _noLayerTexture;

    private uint _backdropWidth, _backdropHeight;
    private GlesTexture? _halfTexture, _blurredXTexture, _backdropTexture;

    public int LastLayers { get; private set; }
    public int LastPasses => _plan.PassCount;
    public int LastBackdropBlurs => _plan.Blurs;
    public int LastBackdropSegments => _plan.SegmentCount;

    private uint BackdropFormat => _halfFloatTargets ? Gl.Rgba16Float : Gl.Rgba8;

    private void EnsureLayerTextures(int depths)
    {
        uint width = FramePlan.Room(_layerWidth, _width, MaxTextureSide);
        uint height = FramePlan.Room(_layerHeight, _height, MaxTextureSide);
        if (_layerWidth != width || _layerHeight != height)
        {
            ReleaseLayerTextures();
        }

        if (depths <= _layerDepths)
        {
            return;
        }

        _layerWidth = width;
        _layerHeight = height;
        for (int layerDepth = _layerDepths + 1; layerDepth <= depths; layerDepth++)
        {
            MakeTexture(ref _layerTextures[layerDepth], width, height, Gl.Rgba8, target: true);
        }

        _layerDepths = depths;
    }

    private void ReleaseLayerTextures()
    {
        for (int layerDepth = 1; layerDepth <= LayerDepths; layerDepth++)
        {
            _layerTextures[layerDepth]?.Release();
        }

        _layerDepths = 0;
        _layerWidth = _layerHeight = 0;
    }

    private void ReleaseLayers()
    {
        ReleaseLayerTextures();
        _noLayerTexture?.Release();
    }

    private GlesTexture LayerSource(int layerDepth)
        => layerDepth + 1 <= _layerDepths ? _layerTextures[layerDepth + 1]! : _noLayerTexture!;

    private void CreateBackdropArray(uint width, uint height)
    {
        MakeTextureArray(ref _backdropTexture, width, height, FramePlan.BackdropLayers, BackdropFormat);
        _plan.ForgetBackdrops();
    }

    private void EnsureBackdropTextures()
    {
        uint width = FramePlan.Room(_backdropWidth, _width, MaxTextureSide);
        uint height = FramePlan.Room(_backdropHeight, _height, MaxTextureSide);
        if (_backdropWidth == width && _backdropHeight == height && _halfTexture is { Name: not 0 })
        {
            return;
        }

        ReleaseBackdropTextures();
        _backdropWidth = width;
        _backdropHeight = height;
        uint halfWidth = FramePlan.Half(width);
        uint halfHeight = FramePlan.Half(height);
        MakeTexture(ref _halfTexture, halfWidth, halfHeight, BackdropFormat, target: true);
        MakeTexture(ref _blurredXTexture, halfWidth, halfHeight, BackdropFormat, target: true);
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
    }

    private void BlurPassDraw(
        uint target, GlesTexture source, in FramePlan.BlurPass pass, int x0, int y0, int x1, int y1)
    {
        if (x1 <= x0 || y1 <= y0)
        {
            return;
        }

        Gl.BindFramebuffer(Gl.Framebuffer, target);
        Gl.Viewport(0, 0, (int)FramePlan.Half(_backdropWidth), (int)FramePlan.Half(_backdropHeight));
        Gl.Scissor(x0, y0, x1 - x0, y1 - y0); // a texture's rows: top down, as the plan's
        Gl.UseProgram(_blurProgram);
        Gl.Disable(Gl.Blend);
        Gl.Uniform2f(_blurUniforms.InverseSource, pass.InverseSourceWidth, pass.InverseSourceHeight);
        Gl.Uniform2f(_blurUniforms.Direction, pass.DirX, pass.DirY);
        Gl.Uniform1f(_blurUniforms.Sigma, pass.Sigma);
        Gl.Uniform1f(_blurUniforms.Radius, pass.Radius);
        Gl.Uniform2f(_blurUniforms.MaxUv, pass.MaxU, pass.MaxV);
        BindTexture(0, source.Name, _linearSampler);
        Gl.DrawArrays(Gl.Triangles, 0, 3);
    }

    private void EncodeBackdrop(GlesTexture mainTarget, int segmentIndex)
    {
        ref readonly FramePlan.Segment segment = ref _plan.SegmentAt(segmentIndex);
        FramePlan.Regions regions = segment.Regions;
        BlurPassDraw(
            _halfTexture!.Framebuffers[0], mainTarget, _plan.BlurPassAt(segmentIndex, 0),
            regions.ReadX0, regions.ReadY0, regions.ReadX1, regions.ReadY1);
        BlurPassDraw(
            _blurredXTexture!.Framebuffers[0], _halfTexture, _plan.BlurPassAt(segmentIndex, 1),
            regions.WrittenX0, regions.ReadY0, regions.WrittenX1, regions.ReadY1);
        BlurPassDraw(
            _backdropTexture!.Framebuffers[segment.Layer], _blurredXTexture, _plan.BlurPassAt(segmentIndex, 2),
            regions.WrittenX0, regions.WrittenY0, regions.WrittenX1, regions.WrittenY1);
    }
}
