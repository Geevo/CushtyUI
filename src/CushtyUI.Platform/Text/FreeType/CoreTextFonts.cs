using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace CushtyUI.Text.FreeType;

/// <summary>
/// Which of a Mac's fonts its own text system draws a character with: the system font's cascade, asked through Core
/// Text for the font's file and its PostScript name, and nothing more. The glyphs are read and drawn by CushtyUI's own
/// font code, as every other font's are.
/// </summary>
[SupportedOSPlatform("macos")]
internal static unsafe class CoreTextFonts
{
    private const string CoreTextPath = "/System/Library/Frameworks/CoreText.framework/CoreText";
    private const string CoreFoundationPath = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";

    // kCTFontUIFontSystem, the font the system's own controls draw text with.
    private const uint SystemUiFont = 2;
    private const uint Utf8Encoding = 0x08000100;
    private const int PathBytes = 1024;
    private const int NameBytes = 256;

    // kCTFontTraitItalic and kCTFontTraitBold.
    private const uint ItalicTrait = 1, BoldTrait = 2;

    private static readonly Lock Gate = new();
    private static bool s_loaded;
    private static nint s_systemFont, s_urlAttribute;
    private static delegate* unmanaged<uint, double, nint, nint> s_createUiFont;
    private static delegate* unmanaged<nint, nint, CFRange, nint> s_createForString;
    private static delegate* unmanaged<nint, nint, nint> s_copyAttribute;
    private static delegate* unmanaged<nint, nint> s_copyPostScriptName;
    private static delegate* unmanaged<nint, nint> s_copyFamilyName;
    private static delegate* unmanaged<nint, double, nint, nint> s_createWithName;
    private static delegate* unmanaged<nint, double, nint, uint, uint, nint> s_createWithTraits;
    private static delegate* unmanaged<nint, char*, nint, nint> s_createString;
    private static delegate* unmanaged<nint, byte, byte*, nint, byte> s_urlPath;
    private static delegate* unmanaged<nint, byte*, nint, uint, byte> s_stringBytes;
    private static delegate* unmanaged<nint, void> s_release;

    [StructLayout(LayoutKind.Sequential)]
    private struct CFRange
    {
        public nint Location;
        public nint Length;
    }

    /// <summary>
    /// The file and PostScript name of the font the system draws <paramref name="codepoint"/> with, where it is one
    /// other than the system font itself and has a file; false otherwise.
    /// </summary>
    public static bool Match(uint codepoint, out string? path, out string? postScriptName)
    {
        path = null;
        postScriptName = null;
        lock (Gate)
        {
            if (!Load())
            {
                return false;
            }

            Span<char> units = stackalloc char[2];
            int length = new Rune(codepoint).EncodeToUtf16(units);
            nint text;
            fixed (char* first = units)
            {
                text = s_createString(0, first, length);
            }

            if (text == 0)
            {
                return false;
            }

            nint font = s_createForString(s_systemFont, text, new CFRange { Location = 0, Length = length });
            s_release(text);
            if (font == 0)
            {
                return false;
            }

            try
            {
                path = FilePath(font);
                postScriptName = PostScriptName(font);
                // The cascade's last word, a font of boxes for characters no font has, draws nothing worth having.
                bool lastResort = postScriptName == "LastResort";
                return path is not null && !lastResort;
            }
            finally
            {
                s_release(font);
            }
        }
    }

    /// <summary>
    /// The file and PostScript name of the font of <paramref name="family"/> with the style; false where no such family
    /// is installed, or it has no font of that style.
    /// </summary>
    public static bool Match(string family, bool bold, bool italic, out string? path, out string? postScriptName)
    {
        path = null;
        postScriptName = null;
        lock (Gate)
        {
            if (!Load())
            {
                return false;
            }

            nint name;
            fixed (char* first = family)
            {
                name = s_createString(0, first, family.Length);
            }

            if (name == 0)
            {
                return false;
            }

            nint font = s_createWithName(name, 0, 0);
            s_release(name);
            uint traits = (bold ? BoldTrait : 0) | (italic ? ItalicTrait : 0);
            if (font != 0 && traits != 0)
            {
                nint styled = s_createWithTraits(font, 0, 0, traits, BoldTrait | ItalicTrait);
                s_release(font);
                font = styled;
            }

            if (font == 0)
            {
                return false;
            }

            try
            {
                // A name it doesn't know gives another font, never none.
                if (!string.Equals(Text(s_copyFamilyName(font)), family, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                path = FilePath(font);
                postScriptName = PostScriptName(font);
                return path is not null;
            }
            finally
            {
                s_release(font);
            }
        }
    }

    private static string? FilePath(nint font)
    {
        nint url = s_copyAttribute(font, s_urlAttribute);
        if (url == 0)
        {
            return null;
        }

        byte* bytes = stackalloc byte[PathBytes];
        bool read = s_urlPath(url, 1, bytes, PathBytes) != 0;
        s_release(url);
        return read ? Marshal.PtrToStringUTF8((nint)bytes) : null;
    }

    private static string? PostScriptName(nint font) => Text(s_copyPostScriptName(font));

    // A string of the system's as one of .NET's, and lets go of it.
    private static string? Text(nint name)
    {
        if (name == 0)
        {
            return null;
        }

        byte* bytes = stackalloc byte[NameBytes];
        bool read = s_stringBytes(name, bytes, NameBytes, Utf8Encoding) != 0;
        s_release(name);
        return read ? Marshal.PtrToStringUTF8((nint)bytes) : null;
    }

    // Opens Core Text once; false where it can't be, and then on every later ask.
    private static bool Load()
    {
        if (s_loaded)
        {
            return s_systemFont != 0;
        }

        s_loaded = true;
        if (!NativeLibrary.TryLoad(CoreTextPath, out nint coreText)
            || !NativeLibrary.TryLoad(CoreFoundationPath, out nint foundation))
        {
            return false;
        }

        s_createUiFont = (delegate* unmanaged<uint, double, nint, nint>)
            NativeLibrary.GetExport(coreText, "CTFontCreateUIFontForLanguage");
        s_createForString = (delegate* unmanaged<nint, nint, CFRange, nint>)
            NativeLibrary.GetExport(coreText, "CTFontCreateForString");
        s_copyAttribute = (delegate* unmanaged<nint, nint, nint>)
            NativeLibrary.GetExport(coreText, "CTFontCopyAttribute");
        s_copyPostScriptName = (delegate* unmanaged<nint, nint>)
            NativeLibrary.GetExport(coreText, "CTFontCopyPostScriptName");
        s_copyFamilyName = (delegate* unmanaged<nint, nint>)
            NativeLibrary.GetExport(coreText, "CTFontCopyFamilyName");
        s_createWithName = (delegate* unmanaged<nint, double, nint, nint>)
            NativeLibrary.GetExport(coreText, "CTFontCreateWithName");
        s_createWithTraits = (delegate* unmanaged<nint, double, nint, uint, uint, nint>)
            NativeLibrary.GetExport(coreText, "CTFontCreateCopyWithSymbolicTraits");
        s_urlAttribute = *(nint*)NativeLibrary.GetExport(coreText, "kCTFontURLAttribute");
        s_createString = (delegate* unmanaged<nint, char*, nint, nint>)
            NativeLibrary.GetExport(foundation, "CFStringCreateWithCharacters");
        s_urlPath = (delegate* unmanaged<nint, byte, byte*, nint, byte>)
            NativeLibrary.GetExport(foundation, "CFURLGetFileSystemRepresentation");
        s_stringBytes = (delegate* unmanaged<nint, byte*, nint, uint, byte>)
            NativeLibrary.GetExport(foundation, "CFStringGetCString");
        s_release = (delegate* unmanaged<nint, void>)NativeLibrary.GetExport(foundation, "CFRelease");
        s_systemFont = s_createUiFont(SystemUiFont, 0, 0);
        return s_systemFont != 0;
    }
}
