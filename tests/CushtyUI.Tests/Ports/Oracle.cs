using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using CushtyUI.Interop;

namespace CushtyUI.Tests.Ports;

/// <summary>
/// The native libraries as the tests bind them, to compare a C# port with (docs/architecture.md). The bindings
/// are the tests' own, so they outlive CushtyUI's when a port takes a library's place in the product: only
/// native/out is needed then. Each library gets a nested class as its first comparison is written.
/// </summary>
internal static partial class Oracle
{
    private const string HarfBuzzLibrary = "harfbuzz";
    private const string SheenBidiLibrary = "sheenbidi";
    private const string UniBreakLibrary = "unibreak";
    private const string FreeTypeLibrary = "freetype";
    private const string SdlImageLibrary = "SDL3_image";
    private const string OracleLibrary = "libgpucs-oracle.so";

    // Before any test: a nested class's first call doesn't run this class's static constructor.
    [ModuleInitializer]
    internal static void Register()
    {
        NativeLibrary.SetDllImportResolver(typeof(Oracle).Assembly, Resolve);
    }

    /// <summary>
    /// Whether the oracle can be called: linked into a NativeAOT executable, or CushtyUI's native build next to the
    /// tests, one library or on Windows a DLL each. A system library of another version would answer differently,
    /// so none is looked for.
    /// </summary>
    public static bool Available { get; } = CushtyNative.Linked || CushtyNative.TryLoad(out _)
        || (OperatingSystem.IsWindows() && File.Exists(NextToTests(HarfBuzzLibrary)));

    /// <summary>Skips the running test when there is no oracle to compare with.</summary>
    public static void Require()
    {
        if (!Available)
        {
            Skip.Test("no native libraries to compare with: only those who work on CushtyUI have them (eng/native.cs)");
        }
    }

    /// <summary>
    /// Skips the running test where SDL can't be loaded: its windows and renderer are in CushtyUI's tests alone, and
    /// only those who work on CushtyUI have the library.
    /// </summary>
    public static void RequireSdl()
    {
        bool here = CushtyNative.Linked
            || PlatformLibraries.Resolve("SDL3", typeof(Oracle).Assembly, null) != 0;
        if (!here)
        {
            Skip.Test("no SDL3 to load, which only those who work on CushtyUI have (eng/native.cs)");
        }
    }

    private static nint Resolve(string name, Assembly assembly, DllImportSearchPath? path)
    {
        bool ours = name is HarfBuzzLibrary or SheenBidiLibrary or UniBreakLibrary or FreeTypeLibrary
            or SdlImageLibrary;
        if (!ours)
        {
            return 0;
        }

        // On Linux the replaced libraries are libgpucs-oracle.so, which no app ships, beside libgpucs-native.so;
        // a native build from before the ports had them in libgpucs-native.so, FreeType and HarfBuzz until the font
        // and shaping ports.
        bool replaced = name is SdlImageLibrary or SheenBidiLibrary or UniBreakLibrary or FreeTypeLibrary
            or HarfBuzzLibrary;
        bool inOracle = replaced && !OperatingSystem.IsWindows();
        if (inOracle && NativeLibrary.TryLoad(NextToTests(OracleLibrary), out nint oracle) && Exports(oracle, name))
        {
            return oracle;
        }

        if (CushtyNative.TryLoad(out nint bundled))
        {
            return bundled;
        }

        // On Windows the native build is a DLL a library, copied next to the tests from native/out.
        if (OperatingSystem.IsWindows() && NativeLibrary.TryLoad(NextToTests(name), out nint own))
        {
            return own;
        }

        return 0;
    }

    // Whether the oracle library has what was asked for: one from before a port lacks that port's library.
    private static bool Exports(nint oracle, string name) => name switch
    {
        FreeTypeLibrary => NativeLibrary.TryGetExport(oracle, "FT_Init_FreeType", out _),
        HarfBuzzLibrary => NativeLibrary.TryGetExport(oracle, "hb_shape", out _),
        _ => true,
    };

    private static string NextToTests(string name)
    {
        string file = name switch
        {
            SheenBidiLibrary => "SheenBidi.dll",
            OracleLibrary => OracleLibrary,
            _ => name + ".dll",
        };
        return Path.Combine(AppContext.BaseDirectory, file);
    }

    /// <summary>HarfBuzz 14.1.0, whose character data is Unicode 17.0.0.</summary>
    public static partial class HarfBuzz
    {
        [LibraryImport(HarfBuzzLibrary, EntryPoint = "hb_unicode_funcs_get_default")]
        private static partial nint DefaultUnicodeFunctions();

        [LibraryImport(HarfBuzzLibrary, EntryPoint = "hb_unicode_general_category")]
        private static partial int GeneralCategory(nint functions, uint codePoint);

        [LibraryImport(HarfBuzzLibrary, EntryPoint = "hb_unicode_script")]
        private static partial uint Script(nint functions, uint codePoint);

        /// <summary>A code point's script, as its ISO 15924 tag.</summary>
        public static uint Script(uint codePoint)
        {
            return Script(DefaultUnicodeFunctions(), codePoint);
        }

        /// <summary>A code point's general category, as <c>hb_unicode_general_category_t</c> numbers it.</summary>
        public static int GeneralCategory(uint codePoint)
        {
            return GeneralCategory(DefaultUnicodeFunctions(), codePoint);
        }
    }

    /// <summary>SheenBidi 3.0.0, whose character data is Unicode 17.0.0.</summary>
    public static unsafe partial class SheenBidi
    {
        private const uint EncodingUtf32 = 2;

        /// <summary>The base level that asks for the first strong character's direction, else left to right.</summary>
        public const byte LevelDefaultLeftToRight = 0xFE;

        [StructLayout(LayoutKind.Sequential)]
        private struct CodepointSequence
        {
            public uint Encoding;
            public void* Buffer;
            public nuint Length;
        }

        [LibraryImport(SheenBidiLibrary, EntryPoint = "SBCodepointGetBidiType")]
        public static partial byte BidiType(uint codePoint);

        [LibraryImport(SheenBidiLibrary, EntryPoint = "SBAlgorithmCreate")]
        private static partial nint AlgorithmCreate(CodepointSequence* sequence);

        [LibraryImport(SheenBidiLibrary, EntryPoint = "SBAlgorithmRelease")]
        private static partial void AlgorithmRelease(nint algorithm);

        [LibraryImport(SheenBidiLibrary, EntryPoint = "SBAlgorithmCreateParagraph")]
        private static partial nint CreateParagraph(nint algorithm, nuint offset, nuint length, byte baseLevel);

        [LibraryImport(SheenBidiLibrary, EntryPoint = "SBParagraphRelease")]
        private static partial void ParagraphRelease(nint paragraph);

        [LibraryImport(SheenBidiLibrary, EntryPoint = "SBParagraphGetLength")]
        private static partial nuint ParagraphLength(nint paragraph);

        [LibraryImport(SheenBidiLibrary, EntryPoint = "SBParagraphGetBaseLevel")]
        private static partial byte ParagraphBaseLevel(nint paragraph);

        [LibraryImport(SheenBidiLibrary, EntryPoint = "SBParagraphGetLevelsPtr")]
        private static partial byte* ParagraphLevels(nint paragraph);

        /// <summary>
        /// The paragraph at <paramref name="offset"/> of <paramref name="text"/>: its length, with its levels
        /// written to <paramref name="levels"/>, or 0 when SheenBidi makes none.
        /// </summary>
        public static int ResolveParagraph(
            ReadOnlySpan<uint> text, int offset, byte requestedLevel, Span<sbyte> levels, out sbyte baseLevel)
        {
            baseLevel = 0;
            fixed (uint* codePoints = text)
            {
                var sequence = new CodepointSequence
                {
                    Encoding = EncodingUtf32,
                    Buffer = codePoints,
                    Length = (nuint)text.Length,
                };
                nint algorithm = AlgorithmCreate(&sequence);
                if (algorithm == 0)
                {
                    return 0;
                }

                nuint remaining = (nuint)(text.Length - offset);
                nint paragraph = CreateParagraph(algorithm, (nuint)offset, remaining, requestedLevel);
                int length = 0;
                if (paragraph != 0)
                {
                    length = (int)ParagraphLength(paragraph);
                    baseLevel = (sbyte)ParagraphBaseLevel(paragraph);
                    new ReadOnlySpan<sbyte>(ParagraphLevels(paragraph), length).CopyTo(levels);
                    ParagraphRelease(paragraph);
                }

                AlgorithmRelease(algorithm);
                return length;
            }
        }
    }

    /// <summary>libunibreak 6.1: line breaking by Unicode 15.0's data and rules, word breaking by 15.1's.</summary>
    public static unsafe partial class UniBreak
    {
        private static readonly Lock InitLock = new();
        private static bool s_ready;

        [LibraryImport(UniBreakLibrary, EntryPoint = "init_linebreak")]
        private static partial void InitLineBreak();

        [LibraryImport(UniBreakLibrary, EntryPoint = "init_wordbreak")]
        private static partial void InitWordBreak();

        [LibraryImport(UniBreakLibrary, EntryPoint = "set_linebreaks_utf16")]
        private static partial void SetLineBreaks(char* text, nuint length, byte* language, byte* breaks);

        [LibraryImport(UniBreakLibrary, EntryPoint = "set_wordbreaks_utf16")]
        private static partial void SetWordBreaks(char* text, nuint length, byte* language, byte* breaks);

        private static void Ready()
        {
            lock (InitLock)
            {
                if (!s_ready)
                {
                    InitLineBreak();
                    InitWordBreak();
                    s_ready = true;
                }
            }
        }

        /// <summary>After each UTF-16 code unit: 0 must break, 1 may, 2 may not, 3 inside a surrogate pair.</summary>
        public static void LineBreaks(ReadOnlySpan<char> text, Span<byte> breaks)
        {
            Ready();
            fixed (char* chars = text)
            fixed (byte* breakBytes = breaks)
            {
                SetLineBreaks(chars, (nuint)text.Length, null, breakBytes);
            }
        }

        /// <summary>After each UTF-16 code unit: 0 a word boundary, 1 none, 2 inside a surrogate pair.</summary>
        public static void WordBreaks(ReadOnlySpan<char> text, Span<byte> breaks)
        {
            Ready();
            fixed (char* chars = text)
            fixed (byte* breakBytes = breaks)
            {
                SetWordBreaks(chars, (nuint)text.Length, null, breakBytes);
            }
        }
    }
}
