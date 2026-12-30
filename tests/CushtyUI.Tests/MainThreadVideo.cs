using System.Runtime.CompilerServices;
using CushtyUI.Graphics.SdlGpu;

namespace CushtyUI.Tests;

/// <summary>
/// Tests make their renderers on worker threads, and on macOS SDL's video starts only on the main thread (off it,
/// there's no Metal), so it's started here, as the test runner loads, on the thread that runs Main. A Mac with no SDL
/// (CushtyUI's own window and Metal need none) runs every test but SDL's.
/// </summary>
internal static class MainThreadVideo
{
    [ModuleInitializer]
    internal static void Start()
    {
        if (!OperatingSystem.IsMacOS())
        {
            return;
        }

        OnMainThread.RunIfAsked();
        try
        {
            SdlGpuRenderer.StartVideo();
        }
        catch (DllNotFoundException)
        {
            Console.Error.WriteLine("SDL3 isn't installed: its tests fail, the rest run.");
        }
    }
}
