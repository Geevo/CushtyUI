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

    private static readonly NativeLibraryFile Library = new(Path.Combine(AppContext.BaseDirectory, FileName));

    /// <summary>
    /// Loads the library and returns a handle holding its own reference, as a DllImport resolver's must be.
    /// </summary>
    public static bool TryLoad(out nint handle)
    {
        return Library.TryLoad(out handle);
    }
}

/// <summary>
/// A native library at one path, loaded with a reference of its own on every call. NativeAOT frees the handle a
/// DllImport resolver returned when another thread fixed up the same import first, so a handle shared between
/// calls was closed while still in use: parallel first calls into FreeType unmapped the library and the process
/// crashed in dlsym, the plain (not statically linked) NativeAOT build at start.
/// </summary>
internal sealed class NativeLibraryFile(string path)
{
    private int _tried;
    private bool _exists;

    public bool TryLoad(out nint handle)
    {
        if (Volatile.Read(ref _tried) == 0)
        {
            _exists = File.Exists(path);
            Volatile.Write(ref _tried, 1);
        }

        handle = 0;
        return _exists && NativeLibrary.TryLoad(path, out handle);
    }
}
