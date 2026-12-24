namespace CushtyUI.Text.Fonts;

/// <summary>What a font file holds before a face of it is opened.</summary>
public static class FontFile
{
    /// <summary>
    /// The number of faces in a font file: a collection's count, 1 for a single TrueType or OpenType font, and 0
    /// for a file that isn't one.
    /// </summary>
    public static int CountFaces(ReadOnlySpan<byte> file)
    {
        FontError error = SfntDirectory.ReadContainer(file, out long[] offsets);
        return error == FontError.None ? offsets.Length : 0;
    }
}
