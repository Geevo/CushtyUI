using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace CushtyUI.Text.FreeType;

// Hand-written bindings for the small fontconfig surface we use. All signatures are blittable (no marshalling
// stubs), so they are NativeAOT-safe.

/// <summary>Fontconfig, for finding a fallback font that covers a character (Linux).</summary>
internal static unsafe partial class Fc
{
    private const string Lib = "fontconfig";
    public const int MatchPattern = 0;
    public const int ResultMatch = 0;

    static Fc()
    {
        NativeResolver.Ensure();
    }

    [LibraryImport(Lib)]
    public static partial nint FcInitLoadConfigAndFonts();

    [LibraryImport(Lib)]
    public static partial nint FcConfigCreate();

    [LibraryImport(Lib)]
    public static partial int FcConfigParseAndLoad(nint config, byte* file, int complain);

    [LibraryImport(Lib)]
    public static partial int FcConfigBuildFonts(nint config);

    [LibraryImport(Lib)]
    public static partial int FcConfigUptoDate(nint config);

    [LibraryImport(Lib)]
    public static partial void FcConfigDestroy(nint config);

    [LibraryImport(Lib)]
    public static partial nint FcPatternCreate();

    [LibraryImport(Lib)]
    public static partial void FcPatternDestroy(nint pattern);

    [LibraryImport(Lib)]
    public static partial int FcPatternAddString(nint pattern, byte* property, byte* value);

    [LibraryImport(Lib)]
    public static partial int FcPatternAddInteger(nint pattern, byte* property, int value);

    [LibraryImport(Lib)]
    public static partial int FcPatternAddBool(nint pattern, byte* property, int value);

    [LibraryImport(Lib)]
    public static partial int FcPatternAddCharSet(nint pattern, byte* property, nint charset);

    [LibraryImport(Lib)]
    public static partial int FcPatternGetString(nint pattern, byte* property, int index, byte** value);

    [LibraryImport(Lib)]
    public static partial int FcPatternGetInteger(nint pattern, byte* property, int index, int* value);

    [LibraryImport(Lib)]
    public static partial int FcPatternGetCharSet(nint pattern, byte* property, int index, nint* charset);

    [LibraryImport(Lib)]
    public static partial nint FcCharSetCreate();

    [LibraryImport(Lib)]
    public static partial void FcCharSetDestroy(nint charset);

    [LibraryImport(Lib)]
    public static partial int FcCharSetAddChar(nint charset, uint codepoint);

    [LibraryImport(Lib)]
    public static partial int FcCharSetHasChar(nint charset, uint codepoint);

    [LibraryImport(Lib)]
    public static partial int FcConfigSubstitute(nint config, nint pattern, int kind);

    [LibraryImport(Lib)]
    public static partial void FcDefaultSubstitute(nint pattern);

    [LibraryImport(Lib)]
    public static partial nint FcFontMatch(nint config, nint pattern, int* result);
}

internal static class NativeResolver
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Ensure() => PlatformLibraries.Ensure();

    private static readonly Dictionary<string, bool> Availability = [];

    /// <summary>
    /// Whether CushtyUI's own native build is linked into the executable (NativeAOT with
    /// <c>CushtyStaticNative</c>): its libraries are then called directly and never loaded from the system.
    /// </summary>
    public static bool Linked => PlatformLibraries.Linked;

    /// <summary>Whether an optional native library (fontconfig) can be loaded.</summary>
    public static bool Has(string name)
    {
        if (Linked && PlatformLibraries.Ours(name))
        {
            return true;
        }

        lock (Availability)
        {
            if (!Availability.TryGetValue(name, out bool ok))
            {
                Availability[name] = ok = PlatformLibraries.Resolve(name, typeof(NativeResolver).Assembly, null) != 0;
            }

            return ok;
        }
    }

    /// <summary>Whether a native library loads and exports <paramref name="symbol"/>.</summary>
    public static bool HasExport(string name, string symbol)
    {
        if (Linked && PlatformLibraries.Ours(name))
        {
            return true; // linked in: the build has every symbol CushtyUI binds
        }

        nint handle = PlatformLibraries.Resolve(name, typeof(NativeResolver).Assembly, null);
        return handle != 0 && NativeLibrary.TryGetExport(handle, symbol, out _);
    }
}

/// <summary>
/// ICU's word break iterator, used for the scripts written without spaces whose words come from a
/// dictionary (UAX #14 class SA): Thai, Lao, Khmer and Myanmar. ICU ships with the OS: <c>icu.dll</c> on
/// Windows 10+, <c>libicucore</c> on macOS, <c>libicuuc.so.NN</c> on Linux, where the exports carry the version as a
/// suffix (<c>ubrk_open_77</c>), so everything is resolved at run time.
/// </summary>
internal static unsafe class Icu
{
    public const int UbrkWord = 1;
    public const int UbrkDone = -1;

    private static readonly Lock LoadLock = new();
    private static delegate* unmanaged<int, byte*, char*, int, int*, nint> s_open;
    private static delegate* unmanaged<nint, char*, int, int*, void> s_setText;
    private static delegate* unmanaged<nint, int> s_first;
    private static delegate* unmanaged<nint, int> s_next;
    private static delegate* unmanaged<nint, void> s_close;

    public static bool Available
    {
        get
        {
            lock (LoadLock)
            {
                if (!field)
                {
                    field = true;
                    Load();
                }

                return s_open != null;
            }
        }
    }

    private static void Load()
    {
        if (Environment.GetEnvironmentVariable("CUSHTY_ICU") == "0")
        {
            return;
        }

        if (OperatingSystem.IsWindows())
        {
            // Windows' own ICU, from System32 only: not a copy planted in the app's folder, the current directory or
            // on PATH.
            foreach (string name in (string[])["icu.dll", "icuuc.dll"])
            {
                const DllImportSearchPath System32 = DllImportSearchPath.System32;
                bool loaded = NativeLibrary.TryLoad(name, typeof(Icu).Assembly, System32, out nint handle);
                if (loaded && Bind(handle, ""))
                {
                    return;
                }
            }
        }
        else if (OperatingSystem.IsMacOS())
        {
            foreach (string name in (string[])["libicucore.A.dylib", "/usr/lib/libicucore.A.dylib", "libicucore.dylib"])
            {
                if (NativeLibrary.TryLoad(name, out nint handle) && Bind(handle, ""))
                {
                    return;
                }
            }
        }
        else
        {
            if (NativeLibrary.TryLoad("libicuuc.so", out nint any))
            {
                if (Bind(any, ""))
                {
                    return;
                }

                for (int version = 99; version >= 50; version--)
                {
                    if (Bind(any, "_" + version))
                    {
                        return;
                    }
                }
            }

            for (int version = 99; version >= 50; version--)
            {
                bool loaded = NativeLibrary.TryLoad("libicuuc.so." + version, out nint handle);
                if (loaded && (Bind(handle, "_" + version) || Bind(handle, "")))
                {
                    return;
                }
            }
        }
    }

    private static bool Bind(nint library, string suffix)
    {
        if (!NativeLibrary.TryGetExport(library, "ubrk_open" + suffix, out nint open)
            || !NativeLibrary.TryGetExport(library, "ubrk_setText" + suffix, out nint setText)
            || !NativeLibrary.TryGetExport(library, "ubrk_first" + suffix, out nint first)
            || !NativeLibrary.TryGetExport(library, "ubrk_next" + suffix, out nint next)
            || !NativeLibrary.TryGetExport(library, "ubrk_close" + suffix, out nint close))
        {
            return false;
        }

        s_setText = (delegate* unmanaged<nint, char*, int, int*, void>)setText;
        s_first = (delegate* unmanaged<nint, int>)first;
        s_next = (delegate* unmanaged<nint, int>)next;
        s_close = (delegate* unmanaged<nint, void>)close;
        s_open = (delegate* unmanaged<int, byte*, char*, int, int*, nint>)open;
        return true;
    }

    /// <summary>A root-locale word iterator (dictionaries are chosen by script), or 0.</summary>
    public static nint OpenWordIterator()
    {
        if (!Available)
        {
            return 0;
        }

        int status = 0;
        byte* locale = stackalloc byte[1];
        locale[0] = 0;
        nint iterator = s_open(UbrkWord, locale, null, 0, &status);
        return status > 0 ? 0 : iterator; // U_FAILURE(status) is status > 0
    }

    public static bool SetText(nint iterator, char* text, int length)
    {
        int status = 0;
        s_setText(iterator, text, length, &status);
        return status <= 0;
    }

    public static int First(nint iterator) => s_first(iterator);
    public static int Next(nint iterator) => s_next(iterator);
    public static void Close(nint iterator)
    {
        if (iterator != 0)
        {
            s_close(iterator);
        }
    }
}
