using CushtyUI.Text.Fonts.Tables;
using CushtyUI.Text.Unicode;

namespace CushtyUI.Text.Fonts;

/// <summary>
/// Shapes text: turns a buffer of characters into positioned glyphs of a font, as HarfBuzz's hb_shape with its
/// OpenType shaper (Follows HarfBuzz 14.1.0's src/hb-ot-shape.cc, src/hb-shape.cc, src/hb-ot-layout.hh and
/// src/hb-ot-shape-fallback.cc, Old MIT License). The same input gives the same glyphs, clusters and positions as
/// HarfBuzz does with its own font functions.
/// </summary>
public static class TextShaper
{
    private const uint DottedCircle = 0x25CC;
    private const uint FractionSlash = 0x2044;
    private const uint CombiningGraphemeJoiner = 0x034F;

    /// <summary>Shapes <paramref name="buffer"/> with <paramref name="font"/> and the features asked for.</summary>
    public static void Shape(ShapingFont font, ShapingBuffer buffer, ReadOnlySpan<FontFeature> features = default)
    {
        ArgumentNullException.ThrowIfNull(font);
        ArgumentNullException.ThrowIfNull(buffer);
        if (buffer.Length == 0 || buffer.ContentIsGlyphs)
        {
            return;
        }

        if (buffer.Direction == ShapingDirection.Invalid)
        {
            buffer.GuessSegmentProperties();
        }

        buffer.Enter();
        font.Refresh();
        var key = new ShapePlanKey(buffer.Direction, buffer.Script, buffer.Language, font.SubstitutionVariations,
            font.PositioningVariations);
        ShapePlan plan = font.Plan(key, features);
        ShapeInternal(plan, font, buffer, features);
        buffer.ContentIsGlyphs = true;
        buffer.Leave();
    }

    /// <summary>
    /// Whether the font could do more with <paramref name="first"/> beside <paramref name="second"/> than kern them:
    /// join them, or change one by the other. Where it couldn't between any two neighbours of a text, the text shapes
    /// to each character's own glyph, each pair as far apart as it is alone. The direction, script and language are
    /// those of <paramref name="buffer"/>, and '\0' second asks about the first alone.
    /// </summary>
    public static bool MayJoin(ShapingFont font, ShapingBuffer buffer, ReadOnlySpan<FontFeature> features, char first,
        char second)
    {
        ArgumentNullException.ThrowIfNull(font);
        ArgumentNullException.ThrowIfNull(buffer);
        font.Refresh();
        var key = new ShapePlanKey(buffer.Direction, buffer.Script, buffer.Language, font.SubstitutionVariations,
            font.PositioningVariations);
        ReadOnlySpan<byte> data = font.Face.FileSpan;
        uint secondGlyph = JoinRules.NoGlyph;
        return !font.TryGetNominalGlyph(data, first, out uint firstGlyph)
            || (second != '\0' && !font.TryGetNominalGlyph(data, second, out secondGlyph))
            || JoinRules.MayJoin(font.Plan(key, features), font, ref firstGlyph, ref secondGlyph);
    }

    // hb_ot_shape_internal.
    private static void ShapeInternal(ShapePlan plan, ShapingFont font, ShapingBuffer buffer,
        ReadOnlySpan<FontFeature> features)
    {
        ReadOnlySpan<byte> data = font.Face.FileSpan;
        ShapingDirection targetDirection = buffer.Direction;
        buffer.ResetMasks(plan.GlobalMask);
        SetUnicodeProps(buffer);
        InsertDottedCircle(buffer, font, data);
        FormClusters(buffer);
        EnsureNativeDirection(buffer);
        plan.Shaper.PreprocessText(plan, buffer, font);

        RotateCharacters(plan, font, buffer, targetDirection, data);
        Normalizer.Normalize(plan, buffer, font);
        SetupMasks(plan, buffer, font, features);
        if (plan.FallbackMarkPositioning)
        {
            FallbackMarkPositioning.RecategorizeMarks(buffer);
        }

        MapGlyphs(buffer);

        SetGlyphProps(font, buffer, data);
        if (plan.FallbackGlyphClasses)
        {
            SynthesizeGlyphClasses(buffer);
        }

        if (plan.ApplyMorx)
        {
            plan.SubstituteMorph(font, buffer, features);
            buffer.UpdateDigest();
            if (plan.ApplyGpos)
            {
                AatLayout.RemoveDeletedGlyphs(buffer);
            }
        }
        else
        {
            buffer.UpdateDigest();
            plan.Substitute(font, buffer);
        }

        Position(plan, font, buffer, data);

        if (plan.ApplyMorx && !plan.ApplyGpos)
        {
            AatLayout.RemoveDeletedGlyphs(buffer);
        }

        HideDefaultIgnorables(buffer, font, data);
        plan.Shaper.PostprocessGlyphs(plan, buffer, font);
        PropagateFlags(buffer);
        buffer.Direction = targetDirection;
    }

    /// <summary>_hb_glyph_info_set_unicode_props: a character's category, flags and combining class.</summary>
    internal static void SetUnicodeProps(ref GlyphInfo info, ShapingBuffer buffer)
    {
        uint code = info.Codepoint;
        int category = GeneralCategories.Of(code);
        int props = category;
        if (code >= 0x80)
        {
            if (IsDefaultIgnorable(code))
            {
                buffer.Scratch |= ScratchFlags.HasDefaultIgnorables;
                props |= UnicodeProperties.Ignorable;
                if (code == 0x200C)
                {
                    props |= UnicodeProperties.Zwnj;
                }
                else if (code == 0x200D)
                {
                    props |= UnicodeProperties.Zwj;
                }
                else if (code is (>= 0x180B and <= 0x180D) or 0x180F or (>= 0xE0020 and <= 0xE007F))
                {
                    props |= UnicodeProperties.Hidden;
                }
                else if (code == CombiningGraphemeJoiner)
                {
                    buffer.Scratch |= ScratchFlags.HasCgj;
                    props |= UnicodeProperties.Hidden;
                }
            }

            if (GeneralCategories.IsMark(category))
            {
                buffer.Scratch |= ScratchFlags.HasContinuations;
                props |= UnicodeProperties.Continuation;
                props |= ModifiedCombiningClass(code) << 8;
            }
        }

        info.UnicodeProps = (ushort)props;
    }

    /// <summary>hb_unicode_funcs_t::is_default_ignorable.</summary>
    internal static bool IsDefaultIgnorable(uint code)
    {
        uint plane = code >> 16;
        if (plane == 0)
        {
            return (code >> 8) switch
            {
                0x00 => code == 0x00AD,
                0x03 => code == 0x034F,
                0x06 => code == 0x061C,
                0x17 => code is >= 0x17B4 and <= 0x17B5,
                0x18 => code is >= 0x180B and <= 0x180E,
                0x20 => code is (>= 0x200B and <= 0x200F) or (>= 0x202A and <= 0x202E) or (>= 0x2060 and <= 0x206F),
                0xFE => code is (>= 0xFE00 and <= 0xFE0F) or 0xFEFF,
                0xFF => code is >= 0xFFF0 and <= 0xFFF8,
                _ => false,
            };
        }

        return plane switch
        {
            0x01 => code is >= 0x1D173 and <= 0x1D17A,
            0x0E => code is >= 0xE0000 and <= 0xE0FFF,
            _ => false,
        };
    }

    /// <summary>hb_unicode_funcs_t::modified_combining_class: the class marks are sorted by.</summary>
    internal static int ModifiedCombiningClass(uint code)
    {
        return code switch
        {
            0x1A60 => 254,
            0x0FC6 => 254,
            0x0F39 => 127,
            _ => ModifiedClasses[UnicodeCharacter.CombiningClass(code)],
        };
    }

    // _hb_modified_combining_class: Hebrew, Arabic, Syriac, Telugu, Thai, Lao and Tibetan reordered.
    private static ReadOnlySpan<byte> ModifiedClasses =>
    [
        0, 1, 2, 3, 4, 5, 6, 7, 8, 9,
        22, 15, 16, 17, 23, 18, 19, 20, 21, 14, 24, 12, 25, 13, 10, 11, 26,
        28, 29, 30, 31, 32, 33, 27, 34, 35,
        36,
        37, 38, 39, 40, 41, 42, 43, 44, 45, 46, 47, 48, 49, 50, 51, 52, 53, 54, 55, 56, 57, 58, 59,
        60, 61, 62, 63, 64, 65, 66, 67, 68, 69, 70, 71, 72, 73, 74, 75, 76, 77, 78, 79, 80, 81, 82, 83,
        4, 85, 86, 87, 88, 89, 90, 5, 92, 93, 94, 95, 96, 97, 98, 99, 100, 101, 102,
        3, 104, 105, 106, 107, 108, 109, 110, 111, 112, 113, 114, 115, 116, 117,
        118, 119, 120, 121, 122, 123, 124, 125, 126, 127, 128,
        129, 132, 131, 131, 133, 134, 135, 136, 137, 138, 139,
        140, 141, 142, 143, 144, 145, 146, 147, 148, 149, 150, 151, 152, 153, 154, 155, 156, 157, 158, 159,
        160, 161, 162, 163, 164, 165, 166, 167, 168, 169, 170, 171, 172, 173, 174, 175, 176, 177, 178, 179,
        180, 181, 182, 183, 184, 185, 186, 187, 188, 189, 190, 191, 192, 193, 194, 195, 196, 197, 198, 199,
        200, 201, 202, 203, 204, 205, 206, 207, 208, 209, 210, 211, 212, 213, 214, 215, 216, 217, 218, 219,
        220, 221, 222, 223, 224, 225, 226, 227, 228, 229, 230, 231, 232, 233, 234, 235, 236, 237, 238, 239,
        240, 241, 242, 243, 244, 245, 246, 247, 248, 249, 250, 251, 252, 253, 254, 255,
    ];

    /// <summary>hb_unicode_funcs_t::space_fallback_type: how wide a space is drawn when the font lacks it.</summary>
    internal static int SpaceFallbackType(uint code)
    {
        return code switch
        {
            0x0020 or 0x00A0 => SpaceTypes.Space,
            0x2000 or 0x2002 => SpaceTypes.Em2,
            0x2001 or 0x2003 or 0x3000 => SpaceTypes.Em,
            0x2004 => SpaceTypes.Em3,
            0x2005 => SpaceTypes.Em4,
            0x2006 => SpaceTypes.Em6,
            0x2007 => SpaceTypes.Figure,
            0x2008 => SpaceTypes.Punctuation,
            0x2009 => SpaceTypes.Em5,
            0x200A => SpaceTypes.Em16,
            0x202F => SpaceTypes.Narrow,
            0x205F => SpaceTypes.FourEm18,
            _ => SpaceTypes.NotSpace,
        };
    }

    internal static bool IsVariationSelector(uint code) =>
        code is (>= 0xFE00 and <= 0xFE0F) or (>= 0xE0100 and <= 0xE01EF);

    private static bool IsRegionalIndicator(uint code) => code is >= 0x1F1E6 and <= 0x1F1FF;

    private static void SetContinuation(ref GlyphInfo info, ShapingBuffer buffer)
    {
        buffer.Scratch |= ScratchFlags.HasContinuations;
        info.UnicodeProps |= UnicodeProperties.Continuation;
    }

    // hb_set_unicode_props: emoji modifiers, flags and ZWJ sequences joined to what they follow.
    private static void SetUnicodeProps(ShapingBuffer buffer)
    {
        GlyphInfo[] info = buffer.Info;
        int count = buffer.Length;
        for (int i = 0; i < count; i++)
        {
            SetUnicodeProps(ref info[i], buffer);
            uint code = info[i].Codepoint;
            if (code < 0x80)
            {
                continue;
            }

            int category = info[i].GeneralCategory;
            if (category is GeneralCategories.LowercaseLetter or GeneralCategories.UppercaseLetter
                or GeneralCategories.TitlecaseLetter or GeneralCategories.OtherLetter
                or GeneralCategories.SpaceSeparator)
            {
                continue;
            }

            if (category == GeneralCategories.ModifierSymbol && code is >= 0x1F3FB and <= 0x1F3FF)
            {
                SetContinuation(ref info[i], buffer);
            }
            else if (i > 0 && IsRegionalIndicator(code))
            {
                if (IsRegionalIndicator(info[i - 1].Codepoint) && !info[i - 1].IsContinuation)
                {
                    SetContinuation(ref info[i], buffer);
                }
            }
            else if (info[i].IsZwj)
            {
                SetContinuation(ref info[i], buffer);
                if (i + 1 < count && UnicodeCharacter.IsExtendedPictographic(info[i + 1].Codepoint))
                {
                    i++;
                    SetUnicodeProps(ref info[i], buffer);
                    SetContinuation(ref info[i], buffer);
                }
            }
            else if (code is (>= 0xFF9E and <= 0xFF9F) or (>= 0xE0020 and <= 0xE007F))
            {
                SetContinuation(ref info[i], buffer);
            }
            else if (code == FractionSlash)
            {
                buffer.Scratch |= ScratchFlags.HasFractionSlash;
            }
        }
    }

    // hb_insert_dotted_circle: a mark at the start of the text gets a dotted circle to sit on.
    private static void InsertDottedCircle(ShapingBuffer buffer, ShapingFont font, ReadOnlySpan<byte> data)
    {
        if (!buffer.BeginningOfText || buffer.PreContextLength > 0 || !buffer.Info[0].IsUnicodeMark)
        {
            return;
        }

        if (!font.HasGlyph(data, DottedCircle))
        {
            return;
        }

        var dottedCircle = new GlyphInfo { Codepoint = DottedCircle };
        SetUnicodeProps(ref dottedCircle, buffer);
        buffer.ClearOutput();
        buffer.Index = 0;
        dottedCircle.Cluster = buffer.Current.Cluster;
        dottedCircle.Mask = buffer.Current.Mask;
        buffer.OutputInfo(dottedCircle);
        buffer.Sync();
    }

    // hb_form_clusters: each grapheme one cluster.
    private static void FormClusters(ShapingBuffer buffer)
    {
        if ((buffer.Scratch & ScratchFlags.HasContinuations) == 0)
        {
            return;
        }

        int count = buffer.Length;
        int start = 0;
        while (start < count)
        {
            int end = start + 1;
            while (end < count && buffer.Info[end].IsContinuation)
            {
                end++;
            }

            if (end - start >= 2)
            {
                buffer.MergeClusters(start, end);
            }

            start = end;
        }
    }

    // hb_ensure_native_direction: shaping runs in the script's own direction; the buffer is turned round for it.
    private static void EnsureNativeDirection(ShapingBuffer buffer)
    {
        ShapingDirection direction = buffer.Direction;
        ShapingDirection horizontal = ScriptDirections.Horizontal(buffer.Script);
        if (horizontal == ShapingDirection.RightToLeft && direction == ShapingDirection.LeftToRight)
        {
            bool foundNumber = false;
            bool foundLetter = false;
            bool foundRegional = false;
            for (int i = 0; i < buffer.Length; i++)
            {
                int category = buffer.Info[i].GeneralCategory;
                if (GeneralCategories.IsLetter(category))
                {
                    foundLetter = true;
                    break;
                }

                if (category == GeneralCategories.DecimalNumber)
                {
                    foundNumber = true;
                }
                else if (IsRegionalIndicator(buffer.Info[i].Codepoint))
                {
                    foundRegional = true;
                }
            }

            if ((foundNumber || foundRegional) && !foundLetter)
            {
                horizontal = ShapingDirection.LeftToRight;
            }
        }

        bool horizontalMismatch = ShapingBuffer.IsHorizontal(direction) && direction != horizontal &&
            horizontal != ShapingDirection.Invalid;
        bool verticalMismatch = ShapingBuffer.IsVertical(direction) && direction != ShapingDirection.TopToBottom;
        if (horizontalMismatch || verticalMismatch)
        {
            buffer.ReverseGraphemes();
            buffer.Direction = ShapingBuffer.Reverse(buffer.Direction);
        }
    }

    // hb_ot_rotate_chars: mirrored characters for right-to-left text, vertical forms for vertical text.
    private static void RotateCharacters(ShapePlan plan, ShapingFont font, ShapingBuffer buffer,
        ShapingDirection targetDirection, ReadOnlySpan<byte> data)
    {
        GlyphInfo[] info = buffer.Info;
        int count = buffer.Length;
        if (ShapingBuffer.IsBackward(targetDirection))
        {
            uint rtlmMask = plan.RtlmMask;
            for (int i = 0; i < count; i++)
            {
                uint mirrored = UnicodeCharacter.Mirror(info[i].Codepoint);
                if (mirrored != info[i].Codepoint && font.HasGlyph(data, mirrored))
                {
                    info[i].Codepoint = mirrored;
                }
                else
                {
                    info[i].Mask |= rtlmMask;
                }
            }
        }

        if (ShapingBuffer.IsVertical(targetDirection) && !plan.HasVert)
        {
            for (int i = 0; i < count; i++)
            {
                uint vertical = VerticalCharacter(info[i].Codepoint);
                if (vertical != info[i].Codepoint && font.HasGlyph(data, vertical))
                {
                    info[i].Codepoint = vertical;
                }
            }
        }
    }

    private static uint VerticalCharacter(uint code)
    {
        return code switch
        {
            0x2013 => 0xFE32,
            0x2014 => 0xFE31,
            0x2025 => 0xFE30,
            0x2026 => 0xFE19,
            0x3001 => 0xFE11,
            0x3002 => 0xFE12,
            0x3008 => 0xFE3F,
            0x3009 => 0xFE40,
            0x300A => 0xFE3D,
            0x300B => 0xFE3E,
            0x300C => 0xFE41,
            0x300D => 0xFE42,
            0x300E => 0xFE43,
            0x300F => 0xFE44,
            0x3010 => 0xFE3B,
            0x3011 => 0xFE3C,
            0x3014 => 0xFE39,
            0x3015 => 0xFE3A,
            0x3016 => 0xFE17,
            0x3017 => 0xFE18,
            0xFE4F => 0xFE34,
            0xFF01 => 0xFE15,
            0xFF08 => 0xFE35,
            0xFF09 => 0xFE36,
            0xFF0C => 0xFE10,
            0xFF1A => 0xFE13,
            0xFF1B => 0xFE14,
            0xFF1F => 0xFE16,
            0xFF3B => 0xFE47,
            0xFF3D => 0xFE48,
            0xFF3F => 0xFE33,
            0xFF5B => 0xFE37,
            0xFF5D => 0xFE38,
            _ => code,
        };
    }

    // hb_ot_shape_setup_masks: fractions, the shaper's masks, then features over part of the text.
    private static void SetupMasks(ShapePlan plan, ShapingBuffer buffer, ShapingFont font,
        ReadOnlySpan<FontFeature> features)
    {
        SetupFractionMasks(plan, buffer);
        plan.Shaper.SetupMasks(plan, buffer, font);
        foreach (FontFeature feature in features)
        {
            if (!feature.IsGlobal)
            {
                uint mask = plan.GetMask(feature.Tag, out int shift);
                buffer.SetMasks(feature.Value << shift, mask, feature.Start, feature.End);
            }
        }
    }

    // hb_ot_shape_setup_masks_fraction: digits either side of a fraction slash become numerator and denominator.
    private static void SetupFractionMasks(ShapePlan plan, ShapingBuffer buffer)
    {
        if ((buffer.Scratch & ScratchFlags.HasFractionSlash) == 0 || !plan.HasFrac)
        {
            return;
        }

        bool forward = ShapingBuffer.IsForward(buffer.Direction);
        uint preMask = forward ? plan.NumrMask | plan.FracMask : plan.FracMask | plan.DnomMask;
        uint postMask = forward ? plan.FracMask | plan.DnomMask : plan.NumrMask | plan.FracMask;
        GlyphInfo[] info = buffer.Info;
        int count = buffer.Length;
        for (int i = 0; i < count; i++)
        {
            if (info[i].Codepoint != FractionSlash)
            {
                continue;
            }

            int start = i;
            int end = i + 1;
            while (start > 0 && info[start - 1].GeneralCategory == GeneralCategories.DecimalNumber)
            {
                start--;
            }

            while (end < count && info[end].GeneralCategory == GeneralCategories.DecimalNumber)
            {
                end++;
            }

            if (start == i || end == i + 1)
            {
                continue;
            }

            buffer.UnsafeToBreak(start, end);
            for (int j = start; j < i; j++)
            {
                info[j].Mask |= preMask;
            }

            info[i].Mask |= plan.FracMask;
            for (int j = i + 1; j < end; j++)
            {
                info[j].Mask |= postMask;
            }

            i = end - 1;
        }
    }

    // hb_ot_map_glyphs_fast: the glyph the normalizer found for each character takes its place.
    private static void MapGlyphs(ShapingBuffer buffer)
    {
        GlyphInfo[] info = buffer.Info;
        for (int i = 0; i < buffer.Length; i++)
        {
            info[i].Codepoint = info[i].Var1;
        }

        buffer.ContentIsGlyphs = true;
    }

    // _hb_ot_layout_set_glyph_props: each glyph's GDEF class, ligature properties cleared.
    private static void SetGlyphProps(ShapingFont font, ShapingBuffer buffer, ReadOnlySpan<byte> data)
    {
        GlyphInfo[] info = buffer.Info;
        GlyphDefinitions definitions = font.Definitions;
        for (int i = 0; i < buffer.Length; i++)
        {
            info[i].GlyphProps = (ushort)definitions.GlyphProps(info[i].Codepoint);
            info[i].LigProps = 0;
        }
    }

    // hb_synthesize_glyph_classes: without GDEF classes, a non-spacing mark is a mark and the rest bases.
    private static void SynthesizeGlyphClasses(ShapingBuffer buffer)
    {
        GlyphInfo[] info = buffer.Info;
        for (int i = 0; i < buffer.Length; i++)
        {
            bool mark = info[i].GeneralCategory == GeneralCategories.NonSpacingMark && !info[i].IsDefaultIgnorable;
            info[i].GlyphProps = (ushort)(mark ? GlyphProperties.Mark : GlyphProperties.BaseGlyph);
        }
    }

    // hb_ot_position.
    private static void Position(ShapePlan plan, ShapingFont font, ShapingBuffer buffer, ReadOnlySpan<byte> data)
    {
        buffer.ClearPositions();
        PositionDefault(font, buffer, data);
        PositionPlan(plan, font, buffer);
        if (ShapingBuffer.IsBackward(buffer.Direction))
        {
            buffer.Reverse();
        }
    }

    // hb_ot_position_default: the font's advances, and fallback widths for spaces it lacks.
    private static void PositionDefault(ShapingFont font, ShapingBuffer buffer, ReadOnlySpan<byte> data)
    {
        GlyphInfo[] info = buffer.Info;
        GlyphPosition[] positions = buffer.Pos;
        if (ShapingBuffer.IsHorizontal(buffer.Direction))
        {
            font.HorizontalAdvances(data, info, positions, buffer.Length);
        }

        if ((buffer.Scratch & ScratchFlags.HasSpaceFallback) != 0)
        {
            FallbackSpaces(font, buffer, data);
        }
    }

    // hb_ot_position_plan: GPOS or kern, with mark advances zeroed before or after as the shaper wants.
    private static void PositionPlan(ShapePlan plan, ShapingFont font, ShapingBuffer buffer)
    {
        bool adjustOffsets = plan.AdjustMarkPositioningWhenZeroing && ShapingBuffer.IsForward(buffer.Direction);
        GlyphPosition[] positions = buffer.Pos;
        for (int i = 0; i < buffer.Length; i++)
        {
            positions[i].AttachChain = 0;
            positions[i].AttachType = 0;
        }

        if (plan.ZeroMarks && plan.Shaper.ZeroWidthMarks == ZeroWidthMarks.ByGdefEarly)
        {
            ZeroMarkWidths(buffer, adjustOffsets);
        }

        plan.Position(font, buffer);
        if (plan.ZeroMarks && plan.Shaper.ZeroWidthMarks == ZeroWidthMarks.ByGdefLate)
        {
            ZeroMarkWidths(buffer, adjustOffsets);
        }

        ZeroWidthDefaultIgnorables(buffer);
        PositioningLookups.FinishOffsets(buffer);
        if (plan.FallbackMarkPositioning)
        {
            FallbackMarkPositioning.Position(plan, font, buffer, adjustOffsets);
        }
    }

    // zero_mark_widths_by_gdef.
    private static void ZeroMarkWidths(ShapingBuffer buffer, bool adjustOffsets)
    {
        GlyphInfo[] info = buffer.Info;
        GlyphPosition[] positions = buffer.Pos;
        for (int i = 0; i < buffer.Length; i++)
        {
            if (!info[i].IsMark)
            {
                continue;
            }

            if (adjustOffsets)
            {
                positions[i].XOffset -= positions[i].XAdvance;
                positions[i].YOffset -= positions[i].YAdvance;
            }

            positions[i].XAdvance = 0;
            positions[i].YAdvance = 0;
        }
    }

    // hb_ot_zero_width_default_ignorables.
    private static void ZeroWidthDefaultIgnorables(ShapingBuffer buffer)
    {
        if ((buffer.Scratch & ScratchFlags.HasDefaultIgnorables) == 0)
        {
            return;
        }

        bool horizontal = ShapingBuffer.IsHorizontal(buffer.Direction);
        GlyphInfo[] info = buffer.Info;
        GlyphPosition[] positions = buffer.Pos;
        for (int i = 0; i < buffer.Length; i++)
        {
            if (!info[i].IsDefaultIgnorable)
            {
                continue;
            }

            positions[i].XAdvance = 0;
            positions[i].YAdvance = 0;
            if (horizontal)
            {
                positions[i].XOffset = 0;
            }
            else
            {
                positions[i].YOffset = 0;
            }
        }
    }

    // _hb_ot_shape_fallback_spaces: widths for the spaces the normalizer drew with the ASCII space.
    private static void FallbackSpaces(ShapingFont font, ShapingBuffer buffer, ReadOnlySpan<byte> data)
    {
        GlyphInfo[] info = buffer.Info;
        GlyphPosition[] positions = buffer.Pos;
        bool horizontal = ShapingBuffer.IsHorizontal(buffer.Direction);
        for (int i = 0; i < buffer.Length; i++)
        {
            if (!info[i].IsUnicodeSpace || info[i].Ligated)
            {
                continue;
            }

            int spaceType = info[i].UnicodeProps >> 8;
            switch (spaceType)
            {
                case SpaceTypes.Em:
                case SpaceTypes.Em2:
                case SpaceTypes.Em3:
                case SpaceTypes.Em4:
                case SpaceTypes.Em5:
                case SpaceTypes.Em6:
                case SpaceTypes.Em16:
                    if (horizontal)
                    {
                        positions[i].XAdvance = (font.XScale + (spaceType / 2)) / spaceType;
                    }
                    else
                    {
                        positions[i].YAdvance = -(font.YScale + (spaceType / 2)) / spaceType;
                    }

                    break;

                case SpaceTypes.FourEm18:
                    if (horizontal)
                    {
                        positions[i].XAdvance = (int)((long)font.XScale * 4 / 18);
                    }
                    else
                    {
                        positions[i].YAdvance = (int)((long)-font.YScale * 4 / 18);
                    }

                    break;

                case SpaceTypes.Figure:
                    for (uint digit = '0'; digit <= '9'; digit++)
                    {
                        if (font.TryGetNominalGlyph(data, digit, out uint glyph))
                        {
                            if (horizontal)
                            {
                                positions[i].XAdvance = font.HorizontalAdvance(data, glyph);
                            }

                            break;
                        }
                    }

                    break;

                case SpaceTypes.Punctuation:
                    if (font.TryGetNominalGlyph(data, '.', out uint period) ||
                        font.TryGetNominalGlyph(data, ',', out period))
                    {
                        if (horizontal)
                        {
                            positions[i].XAdvance = font.HorizontalAdvance(data, period);
                        }
                    }

                    break;

                case SpaceTypes.Narrow:
                    if (horizontal)
                    {
                        positions[i].XAdvance /= 2;
                    }
                    else
                    {
                        positions[i].YAdvance /= 2;
                    }

                    break;

                default:
                    break;
            }
        }
    }

    // hb_ot_hide_default_ignorables: drawn as the space glyph, or taken out where the font has none or, joined to a
    // glyph, where the buffer asks.
    private static void HideDefaultIgnorables(ShapingBuffer buffer, ShapingFont font, ReadOnlySpan<byte> data)
    {
        if ((buffer.Scratch & ScratchFlags.HasDefaultIgnorables) == 0)
        {
            return;
        }

        if (buffer.RemoveJoinedIgnorables)
        {
            buffer.DeleteJoinedIgnorables();
        }

        if (font.TryGetNominalGlyph(data, ' ', out uint invisible))
        {
            GlyphInfo[] info = buffer.Info;
            for (int i = 0; i < buffer.Length; i++)
            {
                if (info[i].IsDefaultIgnorable)
                {
                    info[i].Codepoint = invisible;
                }
            }
        }
        else
        {
            buffer.DeleteDefaultIgnorablesInPlace();
        }
    }

    // hb_propagate_flags: every glyph of a cluster carries the flags of any of them.
    private static void PropagateFlags(ShapingBuffer buffer)
    {
        uint andMask = GlyphFlags.Defined & ~GlyphFlags.UnsafeToConcat;
        GlyphInfo[] info = buffer.Info;
        int count = buffer.Length;
        int start = 0;
        while (start < count)
        {
            int end = start + 1;
            while (end < count && info[end].Cluster == info[start].Cluster)
            {
                end++;
            }

            if (end - start == 1)
            {
                info[start].Mask &= andMask;
            }
            else
            {
                uint mask = 0;
                for (int i = start; i < end; i++)
                {
                    mask |= info[i].Mask;
                }

                mask &= andMask;
                for (int i = start; i < end; i++)
                {
                    info[i].Mask = mask;
                }
            }

            start = end;
        }
    }
}

/// <summary>The kinds of space hb_unicode_funcs_t::space_t names, each an em's fraction or a glyph to copy.</summary>
internal static class SpaceTypes
{
    public const int NotSpace = 0;
    public const int Em = 1;
    public const int Em2 = 2;
    public const int Em3 = 3;
    public const int Em4 = 4;
    public const int Em5 = 5;
    public const int Em6 = 6;
    public const int Em16 = 16;
    public const int FourEm18 = 17;
    public const int Space = 18;
    public const int Figure = 19;
    public const int Punctuation = 20;
    public const int Narrow = 21;
}
