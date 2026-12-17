using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace GpuCs;

/// <summary>
/// Finds the native libraries the platform calls: SDL for the window and SDL_GPU, FreeType, HarfBuzz and the text
/// libraries for the fonts. An assembly registers one resolver, and the platform's parts are one assembly, so they
/// share this one: each part calls <see cref="Ensure"/> before its first call out.
/// </summary>
internal static class PlatformLibraries
{
    static PlatformLibraries()
    {
        NativeLibrary.SetDllImportResolver(typeof(PlatformLibraries).Assembly, Resolve);
    }

    /// <summary>Registers the resolver, once: a call out before it would look for the library by name only.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Ensure()
    {
    }

    /// <summary>
    /// Whether gpu-cs's own native build is linked into the executable (NativeAOT with <c>GpuCsStaticNative</c>): its
    /// libraries are then called directly and never loaded from the system.
    /// </summary>
    public static bool Linked => Interop.GpuCsNative.Linked;

    /// <summary>The libraries gpu-cs's native build provides: linked in, or in gpucs-native next to the app.</summary>
    public static bool Ours(string name) =>
        name is "SDL3" or "SDL3_image" or "harfbuzz" or "freetype" or "sheenbidi" or "unibreak";

    /// <summary>The library of that name: gpu-cs's own build, then a copy next to the app, then the system's.</summary>
    public static nint Resolve(string name, Assembly assembly, DllImportSearchPath? path)
    {
        if (Ours(name) && Interop.GpuCsNative.TryLoad(out nint bundled))
        {
            return bundled;
        }

        string[] candidates;
        if (OperatingSystem.IsWindows())
        {
            candidates = WindowsCandidates(name);
        }
        else if (OperatingSystem.IsMacOS())
        {
            candidates = MacCandidates(name);
        }
        else
        {
            candidates = LinuxCandidates(name);
        }

        foreach (string candidate in candidates)
        {
            string local = Path.Combine(AppContext.BaseDirectory, candidate);
            if (File.Exists(local) && NativeLibrary.TryLoad(local, out nint handle))
            {
                return handle;
            }

            if (NativeLibrary.TryLoad(candidate, out handle))
            {
                return handle;
            }
        }

        return 0;
    }

    // The file names each library goes by, on each system.
    private static string[] WindowsCandidates(string name) => name switch
    {
        "SDL3" => ["SDL3.dll"],
        "SDL3_image" => ["SDL3_image.dll"],
        "freetype" => ["freetype.dll"],
        "harfbuzz" => ["harfbuzz.dll"],
        "sheenbidi" => ["SheenBidi.dll", "sheenbidi.dll"],
        "unibreak" => ["unibreak.dll", "libunibreak-6.dll"],
        "fontconfig" => ["fontconfig-1.dll", "fontconfig.dll"],
        _ => [],
    };

    private static string[] MacCandidates(string name) => name switch
    {
        "SDL3" => ["libSDL3.dylib", "libSDL3.0.dylib"],
        "SDL3_image" => ["libSDL3_image.dylib", "libSDL3_image.0.dylib"],
        "freetype" => ["libfreetype.6.dylib", "libfreetype.dylib"],
        "harfbuzz" => ["libharfbuzz.0.dylib", "libharfbuzz.dylib"],
        "sheenbidi" => ["libSheenBidi.dylib"],
        "unibreak" => ["libunibreak.6.dylib", "libunibreak.dylib"],
        "fontconfig" => ["libfontconfig.1.dylib", "libfontconfig.dylib"],
        _ => [],
    };

    private static string[] LinuxCandidates(string name) => name switch
    {
        "SDL3" => ["libSDL3.so.0", "libSDL3.so"],
        "SDL3_image" => ["libSDL3_image.so.0", "libSDL3_image.so"],
        "freetype" => ["libfreetype.so.6", "libfreetype.so"],
        "harfbuzz" => ["libharfbuzz.so.0", "libharfbuzz.so"],
        "sheenbidi" => ["libSheenBidi.so", "libsheenbidi.so"],
        "unibreak" => ["libunibreak.so.6", "libunibreak.so.5", "libunibreak.so"],
        "fontconfig" => ["libfontconfig.so.1", "libfontconfig.so"],
        _ => [],
    };
}
