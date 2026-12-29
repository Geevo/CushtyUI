namespace CushtyUI.Text.FreeType;

/// <summary>
/// Where a shaper looks for the characters a font lacks: the fonts listed for it, in order, then the library's own
/// fallbacks. It keeps the font each character was found in, so it belongs to one shaper.
/// </summary>
internal sealed class FallbackFonts(int[] listed)
{
    /// <summary>The library's fonts looked in first.</summary>
    public int[] Listed { get; } = listed;

    /// <summary>The font of each character looked for; -1 where none has it. Bounded by the characters used.</summary>
    public Dictionary<uint, int> Found { get; } = [];

    /// <summary>
    /// The library's generation the misses in <see cref="Found"/> were found in: a newer one looks again.
    /// </summary>
    public int Generation { get; set; }

    /// <summary>The same for a shaper of another thread's, with the answers there are.</summary>
    public FallbackFonts Copy()
    {
        var copy = new FallbackFonts(Listed) { Generation = Generation };
        foreach ((uint codepoint, int font) in Found)
        {
            copy.Found.Add(codepoint, font);
        }

        return copy;
    }
}

/// <summary>
/// The fallbacks of a window whose fonts list some, by the id of the text's font (0 to 7). <paramref name="number"/>
/// tells one window's from another's where a shaped text is kept.
/// </summary>
internal sealed class WindowFallbacks(int number, FallbackFonts[] byFont)
{
    private const int Styles = 4;

    public int Number { get; } = number;

    /// <summary>A family asked for by name falls back as the UI's own text of its style does.</summary>
    public FallbackFonts Of(FontId font)
    {
        int id = font.Value >= FontId.FirstNamed ? (font.Value - FontId.FirstNamed) % Styles : font.Value;
        return byFont[(uint)id < (uint)byFont.Length ? id : 0];
    }

    public bool Lists(int[][] listed)
    {
        for (int id = 0; id < byFont.Length; id++)
        {
            if (!byFont[id].Listed.AsSpan().SequenceEqual(listed[id]))
            {
                return false;
            }
        }

        return true;
    }

    public WindowFallbacks Copy() => new(Number, Array.ConvertAll(byFont, fonts => fonts.Copy()));
}
