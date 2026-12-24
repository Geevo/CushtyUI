using CushtyUI.Text.Fonts.Tables;
using System.Runtime.CompilerServices;
namespace CushtyUI.Text.Fonts;

/// <summary>
/// One entry of a shaping buffer as HarfBuzz keeps it, hb_glyph_info_t (Follows HarfBuzz 14.1.0's src/hb-buffer.h
/// and src/hb-ot-layout.hh, Old MIT License): a character, then a glyph, with its mask, cluster and two words of
/// scratch the stages share, laid out the same so each stage reads them as HarfBuzz does.
/// </summary>
internal struct GlyphInfo
{
    public uint Codepoint;
    public uint Mask;
    public uint Cluster;
    public uint Var1;
    public uint Var2;

    /// <summary>
    /// The Unicode properties, var2.u16[0]: general category, flags and combining class or space kind.
    /// </summary>
    public ushort UnicodeProps
    {
        readonly get => (ushort)Var2;
        set => Var2 = (Var2 & 0xFFFF0000u) | value;
    }

    /// <summary>GDEF's class of the glyph and what substitution did to it, var1.u16[0].</summary>
    public ushort GlyphProps
    {
        readonly get => (ushort)Var1;
        set => Var1 = (Var1 & 0xFFFF0000u) | value;
    }

    /// <summary>The ligature a glyph belongs to and its component, var1.u8[2].</summary>
    public byte LigProps
    {
        readonly get => (byte)(Var1 >> 16);
        set => Var1 = (Var1 & 0xFF00FFFFu) | ((uint)value << 16);
    }

    /// <summary>The syllable a complex shaper put the glyph in, var1.u8[3].</summary>
    public byte Syllable
    {
        readonly get => (byte)(Var1 >> 24);
        set => Var1 = (Var1 & 0x00FFFFFFu) | ((uint)value << 24);
    }

    /// <summary>A complex shaper's category of the character, var2.u8[2].</summary>
    public byte ShaperCategory
    {
        readonly get => (byte)(Var2 >> 16);
        set => Var2 = (Var2 & 0xFF00FFFFu) | ((uint)value << 16);
    }

    /// <summary>
    /// A complex shaper's second byte, var2.u8[3]: position for Indic, the shaping action for Arabic.
    /// </summary>
    public byte ShaperAuxiliary
    {
        readonly get => (byte)(Var2 >> 24);
        set => Var2 = (Var2 & 0x00FFFFFFu) | ((uint)value << 24);
    }

    public readonly int GeneralCategory => UnicodeProps & UnicodeProperties.GeneralCategoryMask;

    public readonly bool IsUnicodeMark
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => GeneralCategories.IsMark(GeneralCategory);
    }

    public readonly bool IsUnicodeSpace => GeneralCategory == GeneralCategories.SpaceSeparator;

    public readonly bool IsUnicodeFormat => GeneralCategory == GeneralCategories.Format;

    public readonly int ModifiedCombiningClass => IsUnicodeMark ? UnicodeProps >> 8 : 0;

    public readonly bool IsZwnj
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => IsUnicodeFormat && (UnicodeProps & UnicodeProperties.Zwnj) != 0;
    }

    public readonly bool IsZwj
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => IsUnicodeFormat && (UnicodeProps & UnicodeProperties.Zwj) != 0;
    }

    public readonly bool IsHidden => (UnicodeProps & UnicodeProperties.Hidden) != 0;

    public readonly bool IsContinuation => (UnicodeProps & UnicodeProperties.Continuation) != 0;

    public readonly bool IsDefaultIgnorable
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => (UnicodeProps & UnicodeProperties.Ignorable) != 0 && !Substituted;
    }

    /// <summary>Whether morx deleted the glyph, _hb_glyph_info_is_aat_deleted.</summary>
    public readonly bool IsAatDeleted => IsUnicodeFormat && (UnicodeProps & UnicodeProperties.AatDeleted) != 0;

    public readonly bool IsVariationSelector =>
        IsUnicodeFormat && (UnicodeProps & UnicodeProperties.VariationSelector) != 0;

    public readonly bool IsBaseGlyph => (GlyphProps & GlyphProperties.BaseGlyph) != 0;

    public readonly bool IsLigature => (GlyphProps & GlyphProperties.Ligature) != 0;

    public readonly bool IsMark => (GlyphProps & GlyphProperties.Mark) != 0;

    public readonly bool Substituted => (GlyphProps & GlyphProperties.Substituted) != 0;

    public readonly bool Ligated => (GlyphProps & GlyphProperties.Ligated) != 0;

    public readonly bool Multiplied => (GlyphProps & GlyphProperties.Multiplied) != 0;

    public readonly int LigId => LigProps >> 5;

    public readonly bool LigatedInternal => (LigProps & LigatureProperties.IsLigatureBase) != 0;

    public readonly int LigComp
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => LigatedInternal ? 0 : LigProps & 0x0F;
    }

    public readonly int LigNumComps
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => (GlyphProps & GlyphProperties.Ligature) != 0 && LigatedInternal ? LigProps & 0x0F : 1;
    }

    public void SetGeneralCategory(int category)
    {
        UnicodeProps = (ushort)(category | (UnicodeProps & (0xFF & ~UnicodeProperties.GeneralCategoryMask)));
    }

    public void SetModifiedCombiningClass(int combiningClass)
    {
        if (!IsUnicodeMark)
        {
            return;
        }

        UnicodeProps = (ushort)((combiningClass << 8) | (UnicodeProps & 0xFF));
    }

    public void SetLigPropsForLigature(int ligatureId, int componentCount)
    {
        LigProps = (byte)((ligatureId << 5) | LigatureProperties.IsLigatureBase | (componentCount & 0x0F));
    }

    public void SetLigPropsForMark(int ligatureId, int component)
    {
        LigProps = (byte)((ligatureId << 5) | (component & 0x0F));
    }

    public void SetVariationSelector(bool customize)
    {
        if (customize)
        {
            SetGeneralCategory(GeneralCategories.Format);
            UnicodeProps |= UnicodeProperties.VariationSelector;
        }
        else
        {
            SetGeneralCategory(GeneralCategories.NonSpacingMark);
        }
    }
}

/// <summary>A glyph's place, hb_glyph_position_t, with the two fields GPOS keeps its attachments in.</summary>
internal struct GlyphPosition
{
    public int XAdvance;
    public int YAdvance;
    public int XOffset;
    public int YOffset;
    public short AttachChain;
    public byte AttachType;
}

/// <summary>The flags of <see cref="GlyphInfo.UnicodeProps"/>, HarfBuzz's hb_unicode_props_flags_t.</summary>
internal static class UnicodeProperties
{
    public const int GeneralCategoryMask = 0x001F;
    public const ushort Ignorable = 0x0020;
    public const ushort Hidden = 0x0040;
    public const ushort Continuation = 0x0080;
    public const ushort Zwj = 0x0100;
    public const ushort Zwnj = 0x0200;
    public const ushort VariationSelector = 0x0400;
    public const ushort AatDeleted = 0x0800;
}

/// <summary>The flags of <see cref="GlyphInfo.GlyphProps"/>, HarfBuzz's hb_ot_layout_glyph_props_flags_t.</summary>
internal static class GlyphProperties
{
    public const int BaseGlyph = 0x02;
    public const int Ligature = 0x04;
    public const int Mark = 0x08;
    public const int ClassMask = BaseGlyph | Ligature | Mark;
    public const int Substituted = 0x10;
    public const int Ligated = 0x20;
    public const int Multiplied = 0x40;
    public const int Preserve = Substituted | Ligated | Multiplied;
}

/// <summary>The ligature-base flag of <see cref="GlyphInfo.LigProps"/>.</summary>
internal static class LigatureProperties
{
    public const int IsLigatureBase = 0x10;
}

/// <summary>The flags a glyph's mask carries out of shaping, hb_glyph_flags_t.</summary>
internal static class GlyphFlags
{
    public const uint UnsafeToBreak = 0x1;
    public const uint UnsafeToConcat = 0x2;
    public const uint SafeToInsertTatweel = 0x4;
    public const uint Defined = 0x7;
}

/// <summary>What a buffer has met while shaping, HarfBuzz's hb_buffer_scratch_flags_t.</summary>
internal static class ScratchFlags
{
    public const uint HasFractionSlash = 0x01;
    public const uint HasDefaultIgnorables = 0x02;
    public const uint HasSpaceFallback = 0x04;
    public const uint HasGposAttachment = 0x08;
    public const uint HasCgj = 0x10;
    public const uint HasBrokenSyllable = 0x20;
    public const uint HasVariationSelectorFallback = 0x40;
    public const uint HasContinuations = 0x80;
    public const uint Shaper0 = 0x01000000;
    public const uint Shaper1 = 0x02000000;
}

/// <summary>
/// The modified combining classes HarfBuzz gives Hebrew points, sorted as they are drawn, and two it gives
/// reordered Arabic marks: HB_MODIFIED_COMBINING_CLASS_CCC*.
/// </summary>
internal static class ModifiedCombiningClasses
{
    public const int Ccc10 = 22;
    public const int Ccc14 = 23;
    public const int Ccc17 = 20;
    public const int Ccc18 = 21;
    public const int Ccc22 = 25;
    public const int Ccc26 = 26;
    public const int Below = 220;
}

/// <summary>Unicode's general categories numbered as HarfBuzz numbers them, hb_unicode_general_category_t.</summary>
internal static class GeneralCategories
{
    public const int Control = 0;
    public const int Format = 1;
    public const int Unassigned = 2;
    public const int PrivateUse = 3;
    public const int Surrogate = 4;
    public const int LowercaseLetter = 5;
    public const int ModifierLetter = 6;
    public const int OtherLetter = 7;
    public const int TitlecaseLetter = 8;
    public const int UppercaseLetter = 9;
    public const int SpacingMark = 10;
    public const int EnclosingMark = 11;
    public const int NonSpacingMark = 12;
    public const int DecimalNumber = 13;
    public const int LetterNumber = 14;
    public const int OtherNumber = 15;
    public const int ConnectPunctuation = 16;
    public const int DashPunctuation = 17;
    public const int ClosePunctuation = 18;
    public const int FinalPunctuation = 19;
    public const int InitialPunctuation = 20;
    public const int OtherPunctuation = 21;
    public const int OpenPunctuation = 22;
    public const int CurrencySymbol = 23;
    public const int ModifierSymbol = 24;
    public const int MathSymbol = 25;
    public const int OtherSymbol = 26;
    public const int LineSeparator = 27;
    public const int ParagraphSeparator = 28;
    public const int SpaceSeparator = 29;

    // .NET's UnicodeCategory in its order, each to HarfBuzz's number.
    private static ReadOnlySpan<byte> FromUnicodeCategory =>
    [
        UppercaseLetter, LowercaseLetter, TitlecaseLetter, ModifierLetter, OtherLetter, NonSpacingMark,
        SpacingMark, EnclosingMark, DecimalNumber, LetterNumber, OtherNumber, SpaceSeparator, LineSeparator,
        ParagraphSeparator, Control, Format, Surrogate, PrivateUse, ConnectPunctuation, DashPunctuation,
        OpenPunctuation, ClosePunctuation, InitialPunctuation, FinalPunctuation, OtherPunctuation, MathSymbol,
        CurrencySymbol, ModifierSymbol, OtherSymbol, Unassigned,
    ];

    /// <summary>A code point's general category, numbered as HarfBuzz numbers it.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Of(uint codePoint)
    {
        return FromUnicodeCategory[(int)Unicode.UnicodeCharacter.Category(codePoint)];
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsMark(int category) =>
        category is SpacingMark or EnclosingMark or NonSpacingMark;

    public static bool IsLetter(int category) =>
        category is LowercaseLetter or ModifierLetter or OtherLetter or TitlecaseLetter or UppercaseLetter;
}

/// <summary>How GPOS attached a glyph to another, in <see cref="GlyphPosition.AttachType"/>.</summary>
internal static class AttachTypes
{
    public const byte Mark = 1;
    public const byte Cursive = 2;
}
