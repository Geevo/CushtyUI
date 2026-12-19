using System.Runtime.CompilerServices;
using GpuCs.Graphics.SdlGpu;

namespace GpuCs.Tests;

/// <summary>
/// Tests make their renderers on worker threads, and on macOS SDL's video starts only on the main thread (off it,
/// there's no Metal), so it's started here, as the test runner loads, on the thread that runs Main.
/// </summary>
internal static class MainThreadVideo
{
    [ModuleInitializer]
    internal static void Start()
    {
        if (OperatingSystem.IsMacOS())
        {
            SdlGpuRenderer.StartVideo();
        }
    }
}
