using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace CushtyUI;

/// <summary>
/// Finds the native libraries the platform calls: SDL for the window and SDL_GPU, fontconfig for fallback fonts. An
/// assembly
/// registers one resolver, and the platform's parts are one assembly, so they share this one: each part calls
/// <see cref="Ensure"/> before its first call out.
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
    /// Whether CushtyUI's own native build is linked into the executable (NativeAOT with <c>CushtyStaticNative</c>):
    /// its libraries are then called directly and never loaded from the system.
    /// </summary>
    public static bool Linked => Interop.CushtyNative.Linked;

    /// <summary>
    /// The libraries CushtyUI's native build provides: linked in, or in gpucs-native next to the app.
    /// </summary>
    public static bool Ours(string name) =>
        name is "SDL3";

    /// <summary>
    /// The library of that name: CushtyUI's own build, then a copy next to the app, then the system's.
    /// </summary>
    public static nint Resolve(string name, Assembly assembly, DllImportSearchPath? path)
    {
        if (Ours(name) && Interop.CushtyNative.TryLoad(out nint bundled))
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

    // The file names each library goes by, on each system. Fontconfig has names on Linux only: Windows and macOS find
    // fallback fonts themselves, and looking for it there would load whatever copy another program put on the PATH.
    private static string[] WindowsCandidates(string name) => name switch
    {
        "SDL3" => ["SDL3.dll"],
        _ => [],
    };

    private static string[] MacCandidates(string name) => name switch
    {
        "SDL3" => ["libSDL3.dylib", "libSDL3.0.dylib"],
        _ => [],
    };

    private static string[] LinuxCandidates(string name) => name switch
    {
        "SDL3" => ["libSDL3.so.0", "libSDL3.so"],
        "fontconfig" => ["libfontconfig.so.1", "libfontconfig.so"],
        _ => [],
    };
}
