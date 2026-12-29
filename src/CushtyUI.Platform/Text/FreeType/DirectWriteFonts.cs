using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace CushtyUI.Text.FreeType;

/// <summary>
/// Finds the file of a font installed on Windows by its family's name, as font menus list it, asked through
/// DirectWrite: it knows the fonts installed for one user, those of the store and a family's name in the user's
/// language, none of which a folder of files tells. The glyphs are read and drawn by CushtyUI's own font code.
/// </summary>
[SupportedOSPlatform("windows")]
internal static unsafe partial class DirectWriteFonts
{
    // Each method's place in its interface (dwrite.h).
    private const int QueryInterface = 0, ReleaseSlot = 2;
    private const int FactoryGetGdiInterop = 17;
    private const int InteropCreateFontFromLogFont = 3;
    private const int FontCreateFontFace = 13;
    private const int FaceGetFiles = 4, FaceGetIndex = 5;
    private const int FileGetReferenceKey = 3, FileGetLoader = 4;
    private const int LoaderGetPathLength = 4, LoaderGetPath = 5;

    private const int Regular = 400, Bold = 700;
    private const byte DefaultCharset = 1;
    private const int LongestName = 31;

    private static readonly Guid FactoryId = new("b859ee5a-d838-4b5b-a2e8-1adc7d93db48");
    private static readonly Guid LocalLoaderId = new("b2d9f3ec-c9fe-4a11-a2ec-d86208f7c0a2");

    private static readonly Lock Gate = new();
    private static bool s_loaded;
    private static nint s_interop;

    [StructLayout(LayoutKind.Sequential)]
    private struct LogFont
    {
        public int Height, Width, Escapement, Orientation, Weight;
        public byte Italic, Underline, StrikeOut, Charset, OutPrecision, ClipPrecision, Quality, PitchAndFamily;
        public fixed char FaceName[LongestName + 1];
    }

    /// <summary>
    /// The font of <paramref name="family"/> nearest the style; null where none is installed. A family without
    /// the style gives the file of the one it has.
    /// </summary>
    public static FontLocation? Match(string family, bool bold, bool italic)
    {
        if (family.Length > LongestName)
        {
            return null;
        }

        lock (Gate)
        {
            if (!Load())
            {
                return null;
            }

            LogFont asked = new()
            {
                Weight = bold ? Bold : Regular,
                Italic = italic ? (byte)1 : (byte)0,
                Charset = DefaultCharset,
            };
            family.CopyTo(new Span<char>(asked.FaceName, LongestName));
            nint font;
            var create = (delegate* unmanaged<nint, LogFont*, nint*, int>)Slot(s_interop, InteropCreateFontFromLogFont);
            if (create(s_interop, &asked, &font) < 0)
            {
                return null;
            }

            nint face;
            int made = ((delegate* unmanaged<nint, nint*, int>)Slot(font, FontCreateFontFace))(font, &face);
            Release(font);
            if (made < 0)
            {
                return null;
            }

            FontLocation? found = LocationOf(face);
            Release(face);
            return found;
        }
    }

    private static FontLocation? LocationOf(nint face)
    {
        uint count = 1;
        nint file;
        if (((delegate* unmanaged<nint, uint*, nint*, int>)Slot(face, FaceGetFiles))(face, &count, &file) < 0)
        {
            return null;
        }

        string? path = PathOf(file);
        Release(file);
        uint index = ((delegate* unmanaged<nint, uint>)Slot(face, FaceGetIndex))(face);
        return path is null ? null : new FontLocation(path, (int)index);
    }

    // A file on the disk, which an installed font is; null for one that comes from anywhere else.
    private static string? PathOf(nint file)
    {
        void* key;
        uint keySize;
        nint loader, local;
        if (((delegate* unmanaged<nint, void**, uint*, int>)Slot(file, FileGetReferenceKey))(file, &key, &keySize) < 0
            || ((delegate* unmanaged<nint, nint*, int>)Slot(file, FileGetLoader))(file, &loader) < 0)
        {
            return null;
        }

        Guid localLoader = LocalLoaderId;
        var query = (delegate* unmanaged<nint, Guid*, nint*, int>)Slot(loader, QueryInterface);
        int asked = query(loader, &localLoader, &local);
        Release(loader);
        if (asked < 0)
        {
            return null;
        }

        try
        {
            uint length;
            var getLength = (delegate* unmanaged<nint, void*, uint, uint*, int>)Slot(local, LoaderGetPathLength);
            if (getLength(local, key, keySize, &length) < 0)
            {
                return null;
            }

            var path = new char[length + 1];
            fixed (char* first = path)
            {
                var getPath = (delegate* unmanaged<nint, void*, uint, char*, uint, int>)Slot(local, LoaderGetPath);
                return getPath(local, key, keySize, first, length + 1) < 0 ? null : new string(path, 0, (int)length);
            }
        }
        finally
        {
            Release(local);
        }
    }

    // Opens DirectWrite once; false where it can't be, and then on every later ask.
    private static bool Load()
    {
        if (s_loaded)
        {
            return s_interop != 0;
        }

        s_loaded = true;
        const uint Shared = 0;
        Guid factoryId = FactoryId;
        nint factory, interop;
        if (DWriteCreateFactory(Shared, &factoryId, &factory) < 0)
        {
            return false;
        }

        int got = ((delegate* unmanaged<nint, nint*, int>)Slot(factory, FactoryGetGdiInterop))(factory, &interop);
        Release(factory);
        s_interop = got < 0 ? 0 : interop;
        return s_interop != 0;
    }

    private static nint Slot(nint instance, int slot) => (*(nint**)instance)[slot];

    private static void Release(nint instance) =>
        ((delegate* unmanaged<nint, uint>)Slot(instance, ReleaseSlot))(instance);

    [LibraryImport("dwrite.dll")]
    private static partial int DWriteCreateFactory(uint kind, Guid* interfaceId, nint* factory);
}
