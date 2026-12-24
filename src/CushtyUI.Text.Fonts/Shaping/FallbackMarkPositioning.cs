namespace CushtyUI.Text.Fonts;

/// <summary>
/// Places marks without GPOS, from the glyphs' extents and the marks' combining classes, as HarfBuzz's fallback
/// mark positioning (Follows HarfBuzz 14.1.0's src/hb-ot-shape-fallback.cc, Old MIT License).
/// </summary>
internal static class FallbackMarkPositioning
{
    private const int AttachedBelowLeft = 200;
    private const int AttachedBelow = 202;
    private const int AttachedAbove = 214;
    private const int AttachedAboveRight = 216;
    private const int BelowLeft = 218;
    private const int Below = 220;
    private const int BelowRight = 222;
    private const int AboveLeft = 228;
    private const int Above = 230;
    private const int AboveRight = 232;
    private const int DoubleBelow = 233;
    private const int DoubleAbove = 234;

    /// <summary>
    /// _hb_ot_shape_fallback_mark_position_recategorize_marks: each non-spacing mark's modified class turned into
    /// the position it takes, for the Hebrew, Arabic, Syriac, Thai, Lao and Tibetan classes that name no position.
    /// </summary>
    public static void RecategorizeMarks(ShapingBuffer buffer)
    {
        GlyphInfo[] info = buffer.Info;
        for (int i = 0; i < buffer.Length; i++)
        {
            if (info[i].GeneralCategory == GeneralCategories.NonSpacingMark)
            {
                int combiningClass = Recategorize(info[i].Codepoint, info[i].ModifiedCombiningClass);
                info[i].SetModifiedCombiningClass(combiningClass);
            }
        }
    }

    // recategorize_combining_class; the comments name the Unicode class each modified one stands for.
    private static int Recategorize(uint code, int combiningClass)
    {
        if (combiningClass >= 200)
        {
            return combiningClass;
        }

        if ((code & ~0xFFu) == 0x0E00)
        {
            if (combiningClass == 0)
            {
                combiningClass = code switch
                {
                    0x0E31 or 0x0E34 or 0x0E35 or 0x0E36 or 0x0E37 or 0x0E47 or 0x0E4C or 0x0E4D or 0x0E4E =>
                        AboveRight,
                    0x0EB1 or 0x0EB4 or 0x0EB5 or 0x0EB6 or 0x0EB7 or 0x0EBB or 0x0ECC or 0x0ECD => Above,
                    0x0EBC => Below,
                    _ => combiningClass,
                };
            }
            else if (code == 0x0E3A)
            {
                combiningClass = BelowRight;
            }
        }

        return combiningClass switch
        {
            // Hebrew: sheva to qubuts and meteg (10 to 18, 20, 22) below, rafe (23) attached above, shin dot (24)
            // above right, sin dot and holam (25, 19) above left, varika (26) above; dagesh (21) stays.
            22 or 15 or 16 or 17 or 23 or 18 or 19 or 20 or 21 or 24 or 25 => Below,
            13 => AttachedAbove,
            10 => AboveRight,
            11 or 14 => AboveLeft,
            26 => Above,

            // Arabic and Syriac: kasratan and kasra (29, 32) below, the other harakat (27 to 36) above.
            28 or 29 or 31 or 32 or 27 or 34 or 35 or 36 => Above,
            30 or 33 => Below,

            // Thai sara u (103) and mai (107), Lao sign u (118) and mai (122), Tibetan aa, i and u (129, 130, 132).
            3 => BelowRight,
            107 => AboveRight,
            118 => Below,
            122 => Above,
            129 => Below,
            132 => Above,
            131 => Below,
            _ => combiningClass,
        };
    }

    /// <summary>_hb_ot_shape_fallback_mark_position: each run of a base and its marks placed around the base.</summary>
    public static void Position(ShapePlan plan, ShapingFont font, ShapingBuffer buffer, bool adjustOffsets)
    {
        int start = 0;
        int count = buffer.Length;
        GlyphInfo[] info = buffer.Info;
        for (int i = 1; i < count; i++)
        {
            if (!info[i].IsUnicodeMark && !info[i].IsHidden && !info[i].IsDefaultIgnorable)
            {
                PositionCluster(plan, font, buffer, start, i, adjustOffsets);
                start = i;
            }
        }

        PositionCluster(plan, font, buffer, start, count, adjustOffsets);
    }

    private static void PositionCluster(ShapePlan plan, ShapingFont font, ShapingBuffer buffer, int start, int end,
        bool adjustOffsets)
    {
        if (end - start < 2)
        {
            return;
        }

        GlyphInfo[] info = buffer.Info;
        for (int i = start; i < end; i++)
        {
            if (info[i].IsUnicodeMark)
            {
                continue;
            }

            int after;
            for (after = i + 1; after < end; after++)
            {
                if (info[after].IsHidden || info[after].IsDefaultIgnorable)
                {
                    continue;
                }

                if (!info[after].IsUnicodeMark)
                {
                    break;
                }
            }

            PositionAroundBase(plan, font, buffer, i, after, adjustOffsets);
            i = after - 1;
        }
    }

    private static void ZeroMarkAdvances(ShapingBuffer buffer, int start, int end, bool adjustOffsets)
    {
        GlyphInfo[] info = buffer.Info;
        GlyphPosition[] positions = buffer.Pos;
        for (int i = start; i < end; i++)
        {
            if (info[i].GeneralCategory != GeneralCategories.NonSpacingMark)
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

    private static void PositionAroundBase(ShapePlan plan, ShapingFont font, ShapingBuffer buffer, int baseIndex,
        int end, bool adjustOffsets)
    {
        ReadOnlySpan<byte> data = font.Face.FileSpan;
        ShapingDirection horizontalDirection = ShapingDirection.Invalid;
        buffer.UnsafeToBreak(baseIndex, end);
        GlyphInfo[] info = buffer.Info;
        GlyphPosition[] positions = buffer.Pos;
        if (!font.TryGetGlyphExtents(data, info[baseIndex].Codepoint, out GlyphExtents baseExtents))
        {
            ZeroMarkAdvances(buffer, baseIndex + 1, end, adjustOffsets);
            return;
        }

        baseExtents.YBearing += positions[baseIndex].YOffset;
        baseExtents.XBearing = 0;
        baseExtents.Width = font.HorizontalAdvance(data, info[baseIndex].Codepoint);
        int ligatureId = info[baseIndex].LigId;
        int componentCount = info[baseIndex].LigNumComps;
        int xOffset = 0;
        int yOffset = 0;
        if (ShapingBuffer.IsForward(buffer.Direction))
        {
            xOffset -= positions[baseIndex].XAdvance;
            yOffset -= positions[baseIndex].YAdvance;
        }

        GlyphExtents componentExtents = baseExtents;
        int lastComponent = -1;
        int lastCombiningClass = 255;
        GlyphExtents clusterExtents = baseExtents;
        for (int i = baseIndex + 1; i < end; i++)
        {
            if (info[i].ModifiedCombiningClass == 0)
            {
                if (ShapingBuffer.IsForward(buffer.Direction))
                {
                    xOffset -= positions[i].XAdvance;
                    yOffset -= positions[i].YAdvance;
                }
                else
                {
                    xOffset += positions[i].XAdvance;
                    yOffset += positions[i].YAdvance;
                }

                continue;
            }

            if (componentCount > 1)
            {
                int thisLigatureId = info[i].LigId;
                int thisComponent = info[i].LigComp - 1;
                if (ligatureId == 0 || ligatureId != thisLigatureId || thisComponent >= componentCount)
                {
                    thisComponent = componentCount - 1;
                }

                if (lastComponent != thisComponent)
                {
                    lastComponent = thisComponent;
                    lastCombiningClass = 255;
                    componentExtents = baseExtents;
                    if (horizontalDirection == ShapingDirection.Invalid)
                    {
                        horizontalDirection = ShapingBuffer.IsHorizontal(plan.Direction)
                            ? plan.Direction
                            : ScriptDirections.Horizontal(plan.Script);
                    }

                    int componentsBefore = horizontalDirection == ShapingDirection.LeftToRight
                        ? thisComponent
                        : componentCount - 1 - thisComponent;
                    componentExtents.XBearing += componentsBefore * componentExtents.Width / componentCount;
                    componentExtents.Width /= componentCount;
                }
            }

            int thisCombiningClass = info[i].ModifiedCombiningClass;
            if (lastCombiningClass != thisCombiningClass)
            {
                lastCombiningClass = thisCombiningClass;
                clusterExtents = componentExtents;
            }

            PositionMark(font, buffer, data, ref clusterExtents, i, thisCombiningClass);
            positions[i].XAdvance = 0;
            positions[i].YAdvance = 0;
            positions[i].XOffset += xOffset;
            positions[i].YOffset += yOffset;
        }
    }

    private static void PositionMark(ShapingFont font, ShapingBuffer buffer, ReadOnlySpan<byte> data,
        ref GlyphExtents baseExtents, int index, int combiningClass)
    {
        if (!font.TryGetGlyphExtents(data, buffer.Info[index].Codepoint, out GlyphExtents mark))
        {
            return;
        }

        int yGap = font.YScale / 16;
        ref GlyphPosition position = ref buffer.Pos[index];
        position.XOffset = 0;
        position.YOffset = 0;
        bool doubleMark = combiningClass is DoubleBelow or DoubleAbove;
        if (doubleMark && buffer.Direction == ShapingDirection.LeftToRight)
        {
            position.XOffset += baseExtents.XBearing + baseExtents.Width - (mark.Width / 2) - mark.XBearing;
        }
        else if (doubleMark && buffer.Direction == ShapingDirection.RightToLeft)
        {
            position.XOffset += baseExtents.XBearing - (mark.Width / 2) - mark.XBearing;
        }
        else
        {
            position.XOffset += combiningClass switch
            {
                AttachedBelowLeft or BelowLeft or AboveLeft => baseExtents.XBearing - mark.XBearing,
                AttachedAboveRight or BelowRight or AboveRight =>
                    baseExtents.XBearing + baseExtents.Width - mark.Width - mark.XBearing,
                _ => baseExtents.XBearing + ((baseExtents.Width - mark.Width) / 2) - mark.XBearing,
            };
        }

        switch (combiningClass)
        {
            case DoubleBelow:
            case BelowLeft:
            case Below:
            case BelowRight:
            case AttachedBelowLeft:
            case AttachedBelow:
                if (combiningClass is not (AttachedBelowLeft or AttachedBelow))
                {
                    baseExtents.Height -= yGap;
                }

                position.YOffset = baseExtents.YBearing + baseExtents.Height - mark.YBearing;
                if ((yGap > 0) == (position.YOffset > 0))
                {
                    baseExtents.Height -= position.YOffset;
                    position.YOffset = 0;
                }

                baseExtents.Height += mark.Height;
                break;

            case DoubleAbove:
            case AboveLeft:
            case Above:
            case AboveRight:
            case AttachedAbove:
            case AttachedAboveRight:
                if (combiningClass is not (AttachedAbove or AttachedAboveRight))
                {
                    baseExtents.YBearing += yGap;
                    baseExtents.Height -= yGap;
                }

                position.YOffset = baseExtents.YBearing - (mark.YBearing + mark.Height);
                if ((yGap > 0) != (position.YOffset > 0))
                {
                    int correction = -position.YOffset / 2;
                    baseExtents.YBearing += correction;
                    baseExtents.Height -= correction;
                    position.YOffset += correction;
                }

                baseExtents.YBearing -= mark.Height;
                baseExtents.Height += mark.Height;
                break;

            default:
                break;
        }
    }
}
