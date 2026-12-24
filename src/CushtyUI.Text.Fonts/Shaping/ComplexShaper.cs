using CushtyUI.Text.Fonts.Tables;
using CushtyUI.Text.Unicode;

namespace CushtyUI.Text.Fonts;

/// <summary>When a shaper wants the advances of marks made zero, hb_ot_shape_zero_width_marks_type_t.</summary>
internal enum ZeroWidthMarks
{
    None,
    ByGdefEarly,
    ByGdefLate,
}

/// <summary>How a shaper wants the text normalized, hb_ot_shape_normalization_mode_t.</summary>
internal enum NormalizationMode
{
    None,
    Decomposed,
    ComposedDiacritics,
    ComposedDiacriticsNoShortCircuit,
    Auto,
}

/// <summary>Which of HarfBuzz's shapers a script is shaped by.</summary>
internal enum ShaperKind
{
    Default,
    Arabic,
    Thai,
    Hangul,
    Hebrew,
    Indic,
    Khmer,
    Myanmar,
    MyanmarZawgyi,
    UniversalShapingEngine,

    /// <summary>The shaper a script's own gives way to where morx shapes the text: no hooks, no mark zeroing.</summary>
    Dumber,
}

/// <summary>
/// What a script's shaper adds to the plan and the pipeline, hb_ot_shaper_t (Follows HarfBuzz 14.1.0's
/// src/hb-ot-shaper.hh and src/hb-ot-shaper-default.cc, Old MIT License). The default shaper adds nothing; each
/// script's shaper overrides the steps it takes part in.
/// </summary>
internal class ComplexShaper
{
    /// <summary>
    /// The shaper of the scripts that need nothing of their own: Latin, Greek, Cyrillic, CJK and more.
    /// </summary>
    public static readonly ComplexShaper Default = new();

    /// <summary>
    /// The shaper of a font that morx shapes, _hb_ot_shaper_dumber: a script's own shaper would undo what morx does.
    /// </summary>
    public static readonly ComplexShaper Dumber = new DumberShaper();

    /// <summary>Whether <see cref="CollectFeatures"/> adds features, which makes the map sort them.</summary>
    public virtual bool CollectsFeatures => false;

    /// <summary>The script GPOS must be chosen under for the shaper to use it, 0 for any.</summary>
    public virtual uint GposTag => 0;

    public virtual NormalizationMode Normalization => NormalizationMode.Auto;

    public virtual ZeroWidthMarks ZeroWidthMarks => ZeroWidthMarks.ByGdefLate;

    /// <summary>Whether marks may be placed by fallback positioning and the kern table applied.</summary>
    public virtual bool FallbackPosition => true;

    /// <summary>Whether <see cref="ReorderMarks"/> does anything.</summary>
    public virtual bool ReordersMarks => false;

    /// <summary>Which shaper this is.</summary>
    public virtual ShaperKind Kind => ShaperKind.Default;

    /// <summary>The shaper for a script; the default one for a script whose own is not written yet.</summary>
    public static ComplexShaper Categorize(uint script, ShapingDirection direction, uint chosenScript)
    {
        return KindOf(script, direction, chosenScript) switch
        {
            ShaperKind.Arabic => ArabicShaper.Instance,
            ShaperKind.Hebrew => HebrewShaper.Instance,
            ShaperKind.Thai => ThaiShaper.Instance,
            ShaperKind.Hangul => HangulShaper.Instance,
            ShaperKind.Indic => IndicShaper.Instance,
            ShaperKind.Khmer => KhmerShaper.Instance,
            ShaperKind.Myanmar => MyanmarShaper.Instance,
            ShaperKind.MyanmarZawgyi => MyanmarZawgyiShaper.Instance,
            ShaperKind.UniversalShapingEngine => UseShaper.Instance,
            _ => Default,
        };
    }

    /// <summary>Which shaper HarfBuzz shapes a script with, hb_ot_shaper_categorize.</summary>
    public static ShaperKind KindOf(uint script, ShapingDirection direction, uint chosenScript)
    {
        const uint DefaultScript = 0x44464C54;
        const uint LatinScript = 0x6C61746E;
        const uint MyanmarScript = 0x6D796D72;
        bool designedForDefault = chosenScript is DefaultScript or LatinScript;
        switch (script)
        {
            case 0x41726162 or 0x53797263:
                bool arabic = (chosenScript != DefaultScript || script == 0x41726162) &&
                    ShapingBuffer.IsHorizontal(direction);
                return arabic ? ShaperKind.Arabic : ShaperKind.Default;
            case 0x54686169 or 0x4C616F6F:
                return ShaperKind.Thai;
            case 0x48616E67:
                return ShaperKind.Hangul;
            case 0x48656272:
                return ShaperKind.Hebrew;
            case 0x42656E67 or 0x44657661 or 0x47756A72 or 0x47757275 or 0x4B6E6461 or 0x4D6C796D or 0x4F727961
                or 0x54616D6C or 0x54656C75:
                if (designedForDefault)
                {
                    return ShaperKind.Default;
                }

                return (chosenScript & 0xFF) == '3' ? ShaperKind.UniversalShapingEngine : ShaperKind.Indic;
            case 0x4B686D72:
                return ShaperKind.Khmer;
            case 0x4D796D72:
                return designedForDefault || chosenScript == MyanmarScript ? ShaperKind.Default : ShaperKind.Myanmar;
            case 0x51616167:
                return ShaperKind.MyanmarZawgyi;
            default:
                if (UniversalScripts.Contains(script))
                {
                    return designedForDefault ? ShaperKind.Default : ShaperKind.UniversalShapingEngine;
                }

                return ShaperKind.Default;
        }
    }

    // The scripts the Universal Shaping Engine shapes, in hb_ot_shaper_categorize's order.
    private static ReadOnlySpan<uint> UniversalScripts =>
    [
        0x54696274, 0x4D6F6E67, 0x53696E68, 0x42756864, 0x48616E6F, 0x54676C67, 0x54616762, 0x4C696D62,
        0x54616C65, 0x42756769, 0x4B686172, 0x53796C6F, 0x54666E67, 0x42616C69, 0x4E6B6F6F, 0x50686167,
        0x4368616D, 0x4B616C69, 0x4C657063, 0x526A6E67, 0x53617572, 0x53756E64, 0x45677970, 0x4A617661,
        0x4B746869, 0x4D746569, 0x4C616E61, 0x54617674, 0x4261746B, 0x42726168, 0x4D616E64, 0x43616B6D,
        0x506C7264, 0x53687264, 0x54616B72, 0x4475706C, 0x4772616E, 0x4B686F6A, 0x53696E64, 0x4D61686A,
        0x4D616E69, 0x4D6F6469, 0x486D6E67, 0x50686C70, 0x53696464, 0x54697268, 0x41686F6D, 0x4D756C74,
        0x41646C6D, 0x42686B73, 0x4D617263, 0x4E657761, 0x476F6E6D, 0x536F796F, 0x5A616E62, 0x446F6772,
        0x476F6E67, 0x526F6867, 0x4D616B61, 0x4D656466, 0x536F676F, 0x536F6764, 0x456C796D, 0x4E616E64,
        0x486D6E70, 0x5763686F, 0x43687273, 0x4469616B, 0x4B697473, 0x59657A69, 0x43706D6E, 0x4F756772,
        0x546E7361, 0x546F746F, 0x56697468, 0x4B617769, 0x4E61676D, 0x47617261, 0x47756B68, 0x4B726169,
        0x4F6E616F, 0x53756E75, 0x546F6472, 0x54757467, 0x42657266, 0x53696474, 0x5461796F, 0x546F6C73,
    ];

    public virtual void CollectFeatures(ShapePlan.PlanBuilder builder)
    {
    }

    public virtual void OverrideFeatures(ShapePlan.PlanBuilder builder)
    {
    }

    public virtual object? CreateData(ShapePlan plan, ShapingFont font) => null;

    public virtual void PreprocessText(ShapePlan plan, ShapingBuffer buffer, ShapingFont font)
    {
    }

    public virtual void PostprocessGlyphs(ShapePlan plan, ShapingBuffer buffer, ShapingFont font)
    {
    }

    public virtual void SetupMasks(ShapePlan plan, ShapingBuffer buffer, ShapingFont font)
    {
    }

    public virtual void ReorderMarks(ShapePlan plan, ShapingBuffer buffer, int start, int end)
    {
    }

    /// <summary>One step of a character's decomposition, Unicode's unless the script's shaper knows better.</summary>
    public virtual bool Decompose(ShapePlan plan, ShapingFont font, uint composite, out uint first, out uint second)
    {
        return UnicodeCharacter.TryDecompose(composite, out first, out second);
    }

    /// <summary>Two characters' composite, Unicode's unless the script's shaper knows better.</summary>
    public virtual bool Compose(ShapePlan plan, uint first, uint second, out uint composite)
    {
        return UnicodeCharacter.TryCompose(first, second, out composite);
    }
}

/// <summary>_hb_ot_shaper_dumber (Follows HarfBuzz 14.1.0's src/hb-ot-shaper-default.cc, Old MIT License).</summary>
internal sealed class DumberShaper : ComplexShaper
{
    public override ZeroWidthMarks ZeroWidthMarks => ZeroWidthMarks.None;

    public override bool FallbackPosition => false;

    public override ShaperKind Kind => ShaperKind.Dumber;
}
