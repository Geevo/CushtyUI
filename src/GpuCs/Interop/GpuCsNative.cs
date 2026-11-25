using System.Runtime.InteropServices;

namespace GpuCs.Interop;

/// <summary>
/// gpu-cs's own native build as one shared library next to the app (the JIT dev loop and tests):
/// HarfBuzz with harfbuzz-raster, FreeType, SDL3 and SDL3_image. NativeAOT links the same code in instead.
/// </summary>
public static class GpuCsNative
{
    /// <summary>
    /// Whether the native build is linked into the executable (NativeAOT with <c>GpuCsStaticNative</c>, which
    /// sets the <c>GpuCs.NativeLinked</c> switch): its libraries are then called directly, never loaded.
    /// </summary>
    public static readonly bool Linked = AppContext.TryGetSwitch("GpuCs.NativeLinked", out bool linked) && linked;

    private static nint s_handle;
    private static int s_tried;

    public static string FileName
    {
        get
        {
            if (OperatingSystem.IsWindows())
            {
                return "gpucs-native.dll";
            }

            return OperatingSystem.IsMacOS() ? "libgpucs-native.dylib" : "libgpucs-native.so";
        }
    }

    public static bool TryLoad(out nint handle)
    {
        if (Volatile.Read(ref s_tried) == 0)
        {
            string path = Path.Combine(AppContext.BaseDirectory, FileName);
            if (File.Exists(path) && NativeLibrary.TryLoad(path, out nint library))
            {
                s_handle = library;
            }

            Volatile.Write(ref s_tried, 1);
        }

        handle = s_handle;
        return handle != 0;
    }
}
