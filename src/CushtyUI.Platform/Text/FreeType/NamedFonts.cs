using CushtyUI.Text.Fonts;

namespace CushtyUI.Text.FreeType;

/// <summary>Where a font is: its file, and which of the file's faces (a .ttc holds several).</summary>
internal readonly record struct FontLocation(string Path, int FaceIndex);

/// <summary>
/// The families an app asks for on an element (<c>.Font("Georgia")</c>, <c>.Font("Fonts/Lora.ttf")</c>), found and
/// opened the first time each is asked for. A family takes four ids, from <see cref="FontId.FirstNamed"/> up, one a
/// style in the order of the UI's own: an element makes its text bold by the id alone, with no font looked up. The
/// styles a family has no file for are made from those it has, as the UI's monospace ones are.
/// </summary>
internal sealed class NamedFonts(FontLibrary library)
{
    private const int Styles = 4;
    private const float RegularWeight = 400, BoldWeight = 700;

    // A run's id is kept with the face that stands for it in the 16 bits above (FontShaper's cache).
    private const int MostFaces = 0x10000 - FontId.FirstNamed;

    private readonly Lock _gate = new();

    // Each name asked for, with the family's first id; NotFound stops a missing one from being looked for each render.
    private readonly Dictionary<string, int> _families = [];
    private const int NotFound = -1;

    // The library's font each id stands for. The shaper reads it as it works, so it is replaced, not changed.
    private int[] _faces = [];

    /// <summary>The regular of the family of that name, or in that file; null where there is none.</summary>
    public FontId? Find(string name)
    {
        lock (_gate)
        {
            if (!_families.TryGetValue(name, out int id))
            {
                id = Add(name);
                _families.Add(name, id);
            }

            return id == NotFound ? null : new FontId(id);
        }
    }

    /// <summary>The library's font an id of a named family stands for.</summary>
    public int FaceOf(FontId id)
    {
        int[] faces = Volatile.Read(ref _faces);
        int index = id.Value - FontId.FirstNamed;
        return (uint)index < (uint)faces.Length ? faces[index] : 0;
    }

    private int Add(string name)
    {
        bool isFile = IsFile(name);
        string? file = isFile ? FontLibrary.Existing(name) ?? name : AndroidFonts.FileOf(name);
        FontLocation? found = file is null ? InSystem(name, bold: false, italic: false) : InFolder(file);
        if (found is not { } regular || _faces.Length + Styles > MostFaces
            || !Opens(regular, out bool leans, out bool emoji))
        {
            return NotFound;
        }

        FontLocation bold = Styled(isBold: true, isItalic: false) ?? regular;
        FontLocation italic = Styled(isBold: false, isItalic: true) ?? regular;
        FontLocation boldItalic = Styled(isBold: true, isItalic: true) ?? (italic == regular ? bold : italic);

        // A file named is drawn as it is; a family of one variable file starts at the weight of its text.
        float weight = isFile ? 0 : RegularWeight;
        bool leanItalic = !leans && italic == regular;
        bool leanBoldItalic = !leans && (boldItalic == regular || boldItalic == bold);
        int first = library.AddNamed(regular, weight, oblique: false, emoji);
        int[] added =
        [
            first,
            Face(bold, BoldWeight, oblique: false),
            Face(italic, weight, leanItalic),
            Face(boldItalic, BoldWeight, leanBoldItalic),
        ];
        int id = FontId.FirstNamed + _faces.Length;
        Volatile.Write(ref _faces, [.. _faces, .. added]);
        return id;

        FontLocation? Styled(bool isBold, bool isItalic)
        {
            FontLocation? style = file is null
                ? InSystem(name, isBold, isItalic)
                : InFolder(FontLibrary.StyleBeside(file, isBold, isItalic));
            return style is { } there && Opens(there, out _, out _) ? style : null;
        }

        int Face(FontLocation at, float faceWeight, bool oblique) =>
            library.AddNamed(at, faceWeight, oblique, emoji) is var face and >= 0 ? face : first;
    }

    private static bool IsFile(string name)
    {
        ReadOnlySpan<char> extension = Path.GetExtension(name.AsSpan());
        return extension.Equals(".ttf", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".otf", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".ttc", StringComparison.OrdinalIgnoreCase);
    }

    private static FontLocation? InFolder(string? file) => File.Exists(file) ? new FontLocation(file, 0) : null;

    private FontLocation? InSystem(string family, bool bold, bool italic)
    {
        if (OperatingSystem.IsWindows())
        {
            return DirectWriteFonts.Match(family, bold, italic);
        }

        if (OperatingSystem.IsMacOS())
        {
            return CoreTextFonts.Match(family, bold, italic, out string? path, out string? postScriptName)
                ? new FontLocation(path!, FaceNamed(path!, postScriptName))
                : null;
        }

        return library.Config?.Match(family, bold, italic);
    }

    // Whether the font can be read, as a file of that name may be anything, whether it leans already, and whether it is
    // an emoji font: one with faces that are in colour, or with no letters beside them.
    private static bool Opens(FontLocation font, out bool leans, out bool emoji)
    {
        leans = emoji = false;
        if (MappedFontFile.Open(font.Path) is not { } file)
        {
            return false;
        }

        FontFace? face = FontFace.Open(file.Memory, font.FaceIndex, out _);
        if (face is not null)
        {
            const uint GrinningFace = 0x1F600;
            leans = (face.StyleFlags & FontStyleFlags.Italic) != 0;
            emoji = face.GlyphIndex(GrinningFace) != 0
                && (face.HasColorGlyphs || face.HasColorBitmaps || face.GlyphIndex('a') == 0);
        }

        file.Release();
        return face is not null;
    }

    // Which face of a file has the name; the first where none does, as in a file of one.
    private static int FaceNamed(string path, string? postScriptName)
    {
        if (MappedFontFile.Open(path) is not { } file)
        {
            return 0;
        }

        int index = 0;
        FontFace? face = FontFace.Open(file.Memory, index, out _);
        while (face is not null && face.PostScriptName != postScriptName)
        {
            index++;
            face = FontFace.Open(file.Memory, index, out _);
        }

        file.Release();
        return face is null ? 0 : index;
    }
}
