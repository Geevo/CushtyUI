using CushtyUI.Rendering;

namespace CushtyUI.Graphics.Vulkan;

// Layers. A group the scene fades as one (Scene.Layers) is drawn into a texture of the window's size,
// the texture of its depth, and the quad after it (QuadPrimitive.KindLayer) draws that texture at the
// group's opacity into what is drawn around it. Only the group's own area is cleared and drawn.
internal sealed partial class VulkanRenderer
{
    private const int LayerDepths = FramePlan.MaxLayerDepths;

    private readonly Texture?[] _layerTextures = new Texture?[LayerDepths + 1];
    private uint _layerWidth, _layerHeight;
    private int _layerDepths;
    private Texture? _noLayerTexture;

    public int LastLayers { get; private set; }
    public int LastPasses => _plan.PassCount;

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
            MakeTexture(ref _layerTextures[layerDepth], width, height, 1, _format, target: true);
        }

        _layerDepths = depths;
    }

    private void ReleaseLayerTextures()
    {
        foreach (Texture? texture in _layerTextures)
        {
            Retire(texture);
        }

        _layerDepths = 0;
        _layerWidth = _layerHeight = 0;
    }

    private Texture LayerSource(int layerDepth)
        => layerDepth + 1 <= _layerDepths ? _layerTextures[layerDepth + 1]! : _noLayerTexture!;
}
