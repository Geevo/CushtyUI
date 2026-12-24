using CushtyUI.Text.Unicode;

namespace CushtyUI.Text.Fonts;

/// <summary>
/// The shaper of Hebrew: presentation forms composed for a font that cannot place the points itself, a meteg
/// moved after the vowel it belongs to, and GPOS used only where the font has it for Hebrew (Follows HarfBuzz
/// 14.1.0's src/hb-ot-shaper-hebrew.cc, Old MIT License).
/// </summary>
internal sealed class HebrewShaper : ComplexShaper
{
    public static readonly HebrewShaper Instance = new();

    private HebrewShaper()
    {
    }

    /// <summary>The presentation forms with dagesh of U+05D0 to U+05EA, 0 for a letter with none.</summary>
    private static ReadOnlySpan<ushort> DageshForms =>
    [
        0xFB30, 0xFB31, 0xFB32, 0xFB33, 0xFB34, 0xFB35, 0xFB36, 0x0000, 0xFB38, 0xFB39, 0xFB3A, 0xFB3B, 0xFB3C,
        0x0000, 0xFB3E, 0x0000, 0xFB40, 0xFB41, 0x0000, 0xFB43, 0xFB44, 0x0000, 0xFB46, 0xFB47, 0xFB48, 0xFB49,
        0xFB4A,
    ];

    public override uint GposTag => 0x68656272;

    public override bool ReordersMarks => true;

    public override ShaperKind Kind => ShaperKind.Hebrew;

    // compose_hebrew: Unicode's composition, and for a font without GPOS mark positioning the presentation forms
    // normalization leaves out.
    public override bool Compose(ShapePlan plan, uint first, uint second, out uint composite)
    {
        if (UnicodeCharacter.TryCompose(first, second, out composite))
        {
            return true;
        }

        if (plan.HasGposMark)
        {
            return false;
        }

        composite = (second, first) switch
        {
            (0x05B4, 0x05D9) => 0xFB1D,
            (0x05B7, 0x05F2) => 0xFB1F,
            (0x05B7, 0x05D0) => 0xFB2E,
            (0x05B8, 0x05D0) => 0xFB2F,
            (0x05B9, 0x05D5) => 0xFB4B,
            (0x05BC, >= 0x05D0 and <= 0x05EA) => DageshForms[(int)(first - 0x05D0)],
            (0x05BC, 0xFB2A) => 0xFB2C,
            (0x05BC, 0xFB2B) => 0xFB2D,
            (0x05BF, 0x05D1) => 0xFB4C,
            (0x05BF, 0x05DB) => 0xFB4D,
            (0x05BF, 0x05E4) => 0xFB4E,
            (0x05C1, 0x05E9) => 0xFB2A,
            (0x05C1, 0xFB49) => 0xFB2C,
            (0x05C2, 0x05E9) => 0xFB2B,
            (0x05C2, 0xFB49) => 0xFB2D,
            _ => 0,
        };
        return composite != 0;
    }

    // reorder_marks_hebrew: patah or qamats, then sheva or hiriq, then meteg or a mark below: the last two swap.
    public override void ReorderMarks(ShapePlan plan, ShapingBuffer buffer, int start, int end)
    {
        GlyphInfo[] info = buffer.Info;
        for (int i = start + 2; i < end; i++)
        {
            int first = info[i - 2].ModifiedCombiningClass;
            int second = info[i - 1].ModifiedCombiningClass;
            int third = info[i].ModifiedCombiningClass;
            if (first is ModifiedCombiningClasses.Ccc17 or ModifiedCombiningClasses.Ccc18 &&
                second is ModifiedCombiningClasses.Ccc10 or ModifiedCombiningClasses.Ccc14 &&
                third is ModifiedCombiningClasses.Ccc22 or ModifiedCombiningClasses.Below)
            {
                buffer.MergeClusters(i - 1, i + 1);
                (info[i - 1], info[i]) = (info[i], info[i - 1]);
                break;
            }
        }
    }
}
