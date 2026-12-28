using CushtyUI.Scene;

namespace CushtyUI.Graphics.Gles;

internal sealed unsafe partial class GlesRenderer
{
    private SurfaceCache<Surface>? _surfaces;
    public bool SupportsSurfaces => true;

    private sealed class Surface(GlesRenderer renderer) : SurfaceTarget
    {
        private GlesTexture? _texture;
        public uint Texture => _texture!.Name;

        protected override void Create(uint width, uint height) =>
            MakeTexture(ref _texture, width, height, Gl.Rgba8, target: true);

        protected override void Draw(in SurfaceDraw draw)
        {
            try
            {
                uint framebuffer = _texture!.Framebuffers[0];
                Gl.BindFramebuffer(Gl.Framebuffer, framebuffer);
                Gl.BindVertexArray(0);
                Gl.Viewport(0, 0, draw.Width, draw.Height);
                Gl.Scissor(0, 0, draw.Width, draw.Height);
                Gl.Disable(Gl.Blend);
                Gl.ClearColor(0, 0, 0, 0);
                Gl.Clear(Gl.ColorBufferBit);
                var frame = new GpuSurfaceFrame(GpuSurfaceApi.Gles, draw, 0, renderer._context,
                    0, Texture, framebuffer);
                Drawing.Draw(frame);
            }
            finally
            {
                renderer.RestoreState();
            }
        }

        public override void Dispose()
        {
            Drawing?.Dispose();
            if (Egl.GetCurrentContext() == renderer._context)
            {
                _texture?.Release();
                renderer.RestoreState();
            }
        }
    }

    // The compositor sets its own programs, uniforms, samplers and textures. Restore the state it assumes,
    // including pixel transfers (an app's PBO binding would turn the next upload's pointer into an offset).
    private void RestoreState()
    {
        Gl.BindVertexArray(_vertexArray);
        Gl.Enable(Gl.ScissorTest);
        Gl.Disable(Gl.Dither);
        Gl.Disable(Gl.DepthTest);
        Gl.Disable(Gl.CullFace);
        Gl.Disable(0x0B90); // STENCIL_TEST
        Gl.Disable(0x8C89); // RASTERIZER_DISCARD
        Gl.Disable(0x809E); // SAMPLE_ALPHA_TO_COVERAGE
        Gl.Disable(0x80A0); // SAMPLE_COVERAGE
        Gl.ColorMask(1, 1, 1, 1);
        Gl.BlendEquation(0x8006); // FUNC_ADD
        Gl.BlendFunc(Gl.One, Gl.OneMinusSourceAlpha);
        Gl.BindBuffer(0x88EB, 0); // PIXEL_PACK_BUFFER
        Gl.BindBuffer(0x88EC, 0); // PIXEL_UNPACK_BUFFER
        Gl.PixelStorei(Gl.PackAlignment, 4);
        Gl.PixelStorei(Gl.UnpackAlignment, 4);
        Gl.PixelStorei(Gl.UnpackRowLength, 0);
        Gl.PixelStorei(0x0CF3, 0); // UNPACK_SKIP_ROWS
        Gl.PixelStorei(0x0CF4, 0); // UNPACK_SKIP_PIXELS
        Gl.PixelStorei(0x0D02, 0); // PACK_ROW_LENGTH
        Gl.PixelStorei(0x0D03, 0); // PACK_SKIP_ROWS
        Gl.PixelStorei(0x0D04, 0); // PACK_SKIP_PIXELS
    }
}
