using CushtyUI.Scene;

namespace CushtyUI.Graphics.Metal;

internal sealed partial class MetalRenderer
{
    private SurfaceCache<Surface>? _surfaces;
    public bool SupportsSurfaces => true;

    private sealed class Surface(MetalRenderer renderer) : SurfaceTarget
    {
        private nint _texture;
        public nint Texture => _texture;

        protected override void Create(uint width, uint height) =>
            renderer.MakeTexture(ref _texture, width, height, 1, Mtl.FormatRgba8, target: true);

        protected override void Draw(in SurfaceDraw draw)
        {
            nint encoder = renderer.BeginPass(_texture, 0, clear: true, default);
            ObjC.Call(encoder, Sel.EndEncoding);
            var frame = new GpuSurfaceFrame(GpuSurfaceApi.Metal, draw, renderer._slot, renderer._gpu!.Device,
                renderer.Commands, (ulong)_texture, 0);
            Drawing.Draw(frame);
        }

        public override void Dispose()
        {
            Drawing?.Dispose();
            ObjC.Release(ref _texture);
        }
    }
}
