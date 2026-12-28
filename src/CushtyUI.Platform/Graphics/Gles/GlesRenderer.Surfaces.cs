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
        Gl.Disable(Gl.StencilTest);
        Gl.Disable(Gl.RasterizerDiscard);
        Gl.Disable(Gl.SampleAlphaToCoverage);
        Gl.Disable(Gl.SampleCoverage);
        Gl.ColorMask(1, 1, 1, 1);
        Gl.BlendEquation(Gl.FuncAdd);
        Gl.BlendFunc(Gl.One, Gl.OneMinusSourceAlpha);
        Gl.BindBuffer(Gl.PixelPackBuffer, 0);
        Gl.BindBuffer(Gl.PixelUnpackBuffer, 0);
        Gl.PixelStorei(Gl.PackAlignment, 4);
        Gl.PixelStorei(Gl.UnpackAlignment, 4);
        Gl.PixelStorei(Gl.UnpackRowLength, 0);
        Gl.PixelStorei(Gl.UnpackSkipRows, 0);
        Gl.PixelStorei(Gl.UnpackSkipPixels, 0);
        Gl.PixelStorei(Gl.PackRowLength, 0);
        Gl.PixelStorei(Gl.PackSkipRows, 0);
        Gl.PixelStorei(Gl.PackSkipPixels, 0);
    }
}
