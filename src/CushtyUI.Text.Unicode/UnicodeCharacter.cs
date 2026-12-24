using System.Globalization;

namespace CushtyUI.Text.Unicode;

/// <summary>
/// What the Unicode Character Database says of a code point, from the same version as the rest of this library's
/// tables (<see cref="Version"/>), where .NET's own <see cref="CharUnicodeInfo"/> follows the runtime's.
/// </summary>
public static class UnicodeCharacter
{
    /// <summary>Zyyy: characters used with more than one script, such as spaces, digits and punctuation.</summary>
    public const uint ScriptCommon = 0x5A797979;

    /// <summary>Zinh: marks that take the script of the character they follow.</summary>
    public const uint ScriptInherited = 0x5A696E68;

    /// <summary>Zzzz: unassigned, private use and other code points of no script.</summary>
    public const uint ScriptUnknown = 0x5A7A7A7A;

    private const uint HangulFirst = 0xAC00;
    private const uint LeadingFirst = 0x1100;
    private const uint VowelFirst = 0x1161;
    private const uint TrailingFirst = 0x11A7;
    private const uint LeadingCount = 19;
    private const uint VowelCount = 21;
    private const uint TrailingCount = 28;
    private const uint VowelTrailingCount = VowelCount * TrailingCount;
    private const uint HangulCount = LeadingCount * VowelTrailingCount;

    /// <summary>The version of the Unicode Character Database the tables were written from.</summary>
    public static string Version => UnicodeTables.Version;

    /// <summary>
    /// A code point's script as its ISO 15924 code in a four-letter tag, most significant letter first: Latn is
    /// 0x4C61746E, as OpenType and HarfBuzz write a script.
    /// </summary>
    public static uint Script(uint codePoint)
    {
        return UnicodeTables.ScriptTags[UnicodeTables.ScriptIndex(codePoint)];
    }

    /// <summary>A code point's General_Category.</summary>
    public static UnicodeCategory Category(uint codePoint)
    {
        return UnicodeTables.Category(codePoint);
    }

    /// <summary>
    /// A code point's joining type as HarfBuzz's Arabic shaper numbers it: U 0, L 1, R 2, D and C 3, the Syriac
    /// groups Alaph 4 and Dalath Rish 5, T 6, and 7 where ArabicShaping.txt lists none.
    /// </summary>
    public static byte JoiningType(uint codePoint)
    {
        return UnicodeTables.JoiningTypeOf(codePoint);
    }

    /// <summary>
    /// A code point's category for HarfBuzz's Indic, Khmer and Myanmar shapers, numbered as their syllable machines
    /// number them; 0, X, for a character outside their scripts.
    /// </summary>
    public static byte IndicCategory(uint codePoint)
    {
        return UnicodeTables.IndicCategoryOf(codePoint);
    }

    /// <summary>
    /// A code point's category for HarfBuzz's Universal Shaping Engine, numbered as its syllable machine numbers
    /// them; 0, O, for a character it gives none.
    /// </summary>
    public static byte UseCategory(uint codePoint)
    {
        return UnicodeTables.UseCategoryOf(codePoint);
    }

    /// <summary>
    /// A code point's position in an Indic syllable as HarfBuzz numbers them, 14, the end, where it has none.
    /// </summary>
    public static byte IndicPosition(uint codePoint)
    {
        return UnicodeTables.IndicPositionOf(codePoint);
    }

    /// <summary>A code point's Canonical_Combining_Class, 0 for a starter.</summary>
    public static byte CombiningClass(uint codePoint)
    {
        return UnicodeTables.CombiningClassOf(codePoint);
    }

    // A bit for each character of the Basic Multilingual Plane with a canonical decomposition, and one for each that
    // is the second of a pair that composes, so that the others are passed over without a search. One beyond the
    // plane is always searched.
    private static readonly ulong[] Decomposable = FindDecomposable();
    private static readonly ulong[] ComposableSeconds = FindComposableSeconds();

    // A bit for each of the first 256 characters that is mirrored, then one for each 256-character block of the
    // Basic Multilingual Plane with a mirrored character in it, so that most characters are passed over without a
    // search.
    private static readonly ulong[] MirroredBlocks = FindMirroredBlocks();

    /// <summary>The character's Bidi_Mirroring_Glyph, or the character itself where it has none.</summary>
    public static uint Mirror(uint codePoint)
    {
        uint bit = codePoint < 256 ? codePoint : 256 + (codePoint >> 8);
        if (bit < 512 && (MirroredBlocks[(int)(bit >> 6)] & (1UL << (int)(bit & 63))) == 0)
        {
            return codePoint;
        }

        int found = UnicodeTables.Mirrored.BinarySearch(codePoint);
        return found >= 0 ? UnicodeTables.MirrorGlyphs[found] : codePoint;
    }

    private static bool MayHave(ulong[] bits, uint codePoint)
    {
        return codePoint > 0xFFFF || (bits[(int)(codePoint >> 6)] & (1UL << (int)(codePoint & 63))) != 0;
    }

    private static ulong[] FindDecomposable()
    {
        var bits = new ulong[0x10000 / 64];
        foreach (uint character in UnicodeTables.Decomposed)
        {
            SetBasicPlaneBit(bits, character);
        }

        return bits;
    }

    private static ulong[] FindComposableSeconds()
    {
        var bits = new ulong[0x10000 / 64];
        foreach (ulong pair in UnicodeTables.ComposedPairs)
        {
            SetBasicPlaneBit(bits, (uint)(pair & 0x1FFFFF));
        }

        return bits;
    }

    private static void SetBasicPlaneBit(ulong[] bits, uint character)
    {
        if (character <= 0xFFFF)
        {
            bits[character >> 6] |= 1UL << (int)(character & 63);
        }
    }

    private static ulong[] FindMirroredBlocks()
    {
        var blocks = new ulong[8];
        foreach (uint mirrored in UnicodeTables.Mirrored)
        {
            uint block = 256 + (mirrored >> 8);
            if (block < 512)
            {
                blocks[block >> 6] |= 1UL << (int)(block & 63);
            }

            if (mirrored < 256)
            {
                blocks[mirrored >> 6] |= 1UL << (int)(mirrored & 63);
            }
        }

        return blocks;
    }

    /// <summary>Whether a code point is Extended_Pictographic, as emoji sequences are told by.</summary>
    public static bool IsExtendedPictographic(uint codePoint)
    {
        return (UnicodeTables.WordBreakData(codePoint) & UnicodeTables.WordBreakPictographic) != 0;
    }

    /// <summary>
    /// One step of a character's canonical decomposition: to <paramref name="first"/> and <paramref name="second"/>,
    /// or to <paramref name="first"/> alone with a <paramref name="second"/> of 0. False, with the character in
    /// <paramref name="first"/>, where it has none. A Hangul syllable decomposes by arithmetic, as LV,T or L,V.
    /// </summary>
    public static bool TryDecompose(uint codePoint, out uint first, out uint second)
    {
        first = codePoint;
        second = 0;
        uint syllable = codePoint - HangulFirst;
        if (syllable < HangulCount)
        {
            if (syllable % TrailingCount != 0)
            {
                first = HangulFirst + (syllable / TrailingCount * TrailingCount);
                second = TrailingFirst + (syllable % TrailingCount);
            }
            else
            {
                first = LeadingFirst + (syllable / VowelTrailingCount);
                second = VowelFirst + (syllable % VowelTrailingCount / TrailingCount);
            }

            return true;
        }

        if (!MayHave(Decomposable, codePoint))
        {
            return false;
        }

        int found = UnicodeTables.Decomposed.BinarySearch(codePoint);
        if (found < 0)
        {
            return false;
        }

        first = UnicodeTables.DecompositionFirsts[found];
        second = UnicodeTables.DecompositionSeconds[found];
        return true;
    }

    /// <summary>
    /// The primary composite of two characters, Hangul by arithmetic, or false where they don't compose.
    /// </summary>
    public static bool TryCompose(uint first, uint second, out uint composed)
    {
        composed = 0;
        if (first == 0 || second == 0)
        {
            return false;
        }

        bool trailingAfterSyllable = first - HangulFirst < HangulCount
            && second - TrailingFirst - 1 < TrailingCount - 1
            && (first - HangulFirst) % TrailingCount == 0;
        if (trailingAfterSyllable)
        {
            composed = first + (second - TrailingFirst);
            return true;
        }

        if (first - LeadingFirst < LeadingCount && second - VowelFirst < VowelCount)
        {
            composed = HangulFirst + ((first - LeadingFirst) * VowelTrailingCount)
                + ((second - VowelFirst) * TrailingCount);
            return true;
        }

        if (first >= 0x200000 || second >= 0x200000 || !MayHave(ComposableSeconds, second))
        {
            return false;
        }

        int found = UnicodeTables.ComposedPairs.BinarySearch(((ulong)first << 21) | second);
        if (found < 0)
        {
            return false;
        }

        composed = UnicodeTables.Compositions[found];
        return true;
    }
}
