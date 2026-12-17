using System.Globalization;

namespace GpuCs.Text.Unicode;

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
}
