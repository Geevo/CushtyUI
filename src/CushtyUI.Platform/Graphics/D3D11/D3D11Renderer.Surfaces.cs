using CushtyUI.Scene;

namespace CushtyUI.Graphics.D3D11;

internal sealed partial class D3D11Renderer
{
    private SurfaceCache<Surface>? _surfaces;
    public bool SupportsSurfaces => true;

    private sealed class Surface(D3D11Renderer renderer) : SurfaceTarget
    {
        private Texture? _texture;
        public nint Read => _texture!.Read;

        protected override void Create(uint width, uint height) =>
            renderer.MakeTexture(ref _texture, width, height, 1, Native.FormatRgba8, target: true);

        protected override void Draw(in SurfaceDraw draw)
        {
            renderer.ClearState();
            try
            {
                nint target = _texture!.Targets[0];
                renderer.SetTarget(target);
                renderer.ClearTarget(target, default);
                renderer.SetViewport(draw.Width, draw.Height);
                renderer.SetScissor(0, 0, draw.Width, draw.Height);
                var frame = new GpuSurfaceFrame(GpuSurfaceApi.D3D11, draw, 0, renderer._gpu!.Device,
                    renderer.Context, (ulong)_texture.Resource, (ulong)target);
                Drawing.Draw(frame);
            }
            finally
            {
                renderer.ClearState();
            }
        }

        public override void Dispose()
        {
            try
            {
                Drawing?.Dispose();
            }
            finally
            {
                _texture?.Release();
            }
        }
    }
}
