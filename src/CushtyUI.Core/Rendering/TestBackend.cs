namespace CushtyUI.Rendering;

/// <summary>What only CushtyUI's own tests draw with, to compare its drawings with: no app has it.</summary>
internal static class TestBackend
{
    /// <summary>SDL3's GPU API (<c>SDL_GPU</c>), into SDL's windows (<c>CUSHTY_RENDERER=sdl</c>).</summary>
    public const RendererBackend SdlGpu = (RendererBackend)byte.MaxValue;
}
