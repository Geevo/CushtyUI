namespace CushtyUI.Text;

/// <summary>
/// The language text is shaped in, as an OpenType language system tag: a font may draw a letter differently in
/// one language than another (Serbian's italic Cyrillic, Urdu's digits, Turkish's dotted i before f). 0 is the
/// font's default forms.
/// </summary>
public static class TextLanguage
{
    /// <summary>
    /// A language CushtyUI has no tag for: the font's default forms, as 0, but a language of its own.
    /// </summary>
    public static readonly uint Default = Tag("dflt");

    /// <summary>The app's language, which text with no language of its own is shaped in (set as it changes).</summary>
    public static uint App { get; set; }

    /// <summary>
    /// The OpenType tag of a language's BCP 47 tag (<c>ar</c>, <c>sr-Latn</c>, <c>zh-Hant</c>), 0 for one CushtyUI
    /// doesn't know, whose text then takes the font's default forms.
    /// </summary>
    public static uint TagOf(ReadOnlySpan<char> language)
    {
        int dash = language.IndexOfAny('-', '_');
        ReadOnlySpan<char> primary = dash < 0 ? language : language[..dash];
        if (primary is "zh")
        {
            bool traditional = language.Contains("Hant", StringComparison.OrdinalIgnoreCase)
                || language.EndsWith("TW", StringComparison.OrdinalIgnoreCase)
                || language.EndsWith("HK", StringComparison.OrdinalIgnoreCase);
            return Tag(traditional ? "ZHT " : "ZHS ");
        }

        // A two-letter language and its tag, five letters each: a table, not a switch, as it is small to carry.
        const string Tags = "enENG frFRA deDEU esESP itITA ptPTG nlNLD svSVE daDAN nbNOR noNOR nnNOR fiFIN etETI isISL "
            + "elELL huHUN trTRK azAZE bgBGR plPLK ruRUS ukUKR csCSY skSKY srSRB mkMKD hrHRV slSLV roROM ltLTH lvLVI "
            + "caCAT gaIRI cyWEL arARA heIWR iwIWR faFAR urURD hiHIN thTHA viVIT jaJAN koKOR idIND msMLY kkKAZ ";
        if (primary.Length != 2)
        {
            return 0;
        }

        for (int at = 0; at + 5 <= Tags.Length; at += 6)
        {
            if (Tags[at] == char.ToLowerInvariant(primary[0]) && Tags[at + 1] == char.ToLowerInvariant(primary[1]))
            {
                return ((uint)Tags[at + 2] << 24) | ((uint)Tags[at + 3] << 16) | ((uint)Tags[at + 4] << 8) | ' ';
            }
        }

        return 0;
    }

    // Four characters packed big-endian, as a font's tables hold them.
    private static uint Tag(ReadOnlySpan<char> tag) =>
        ((uint)tag[0] << 24) | ((uint)tag[1] << 16) | ((uint)tag[2] << 8) | tag[3];
}
