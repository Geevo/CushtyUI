namespace CushtyUI.Text.Fonts;

/// <summary>
/// The shaper of Thai and Lao: Sara Am split into Nikhahit and Sara Aa with the Nikhahit moved before the above
/// marks, and for a Thai font with no GSUB script the marks moved to the font's private-use forms (Follows
/// HarfBuzz 14.1.0's src/hb-ot-shaper-thai.cc, Old MIT License).
/// </summary>
internal sealed class ThaiShaper : ComplexShaper
{
    public static readonly ThaiShaper Instance = new();

    private const uint ThaiScript = 0x54686169;

    // thai_consonant_type_t: normal, ascender, removable descender, strict descender, none.
    private const int NormalConsonant = 0;
    private const int AscenderConsonant = 1;
    private const int RemovableDescenderConsonant = 2;
    private const int DescenderConsonant = 3;
    private const int NotConsonant = 4;

    // thai_mark_type_t: above vowel, below vowel, tone, none.
    private const int AboveVowel = 0;
    private const int BelowVowel = 1;
    private const int Tone = 2;
    private const int NotMark = 3;

    // thai_action_t.
    private const int NoAction = 0;
    private const int ShiftDown = 1;
    private const int ShiftLeft = 2;
    private const int ShiftDownLeft = 3;
    private const int RemoveDescender = 4;

    // The start state of the above and below machines by consonant type.
    private static readonly int[] AboveStart = [0, 1, 0, 0, 3];
    private static readonly int[] BelowStart = [0, 0, 1, 2, 2];

    // thai_above_state_machine and thai_below_state_machine: (action, next state) by state and mark type.
    private static readonly (int Action, int Next)[] AboveMachine =
    [
        (NoAction, 3), (NoAction, 0), (ShiftDown, 3),
        (ShiftLeft, 2), (NoAction, 1), (ShiftDownLeft, 2),
        (NoAction, 3), (NoAction, 2), (ShiftLeft, 3),
        (NoAction, 3), (NoAction, 3), (NoAction, 3),
    ];

    private static readonly (int Action, int Next)[] BelowMachine =
    [
        (NoAction, 0), (NoAction, 2), (NoAction, 0),
        (NoAction, 1), (RemoveDescender, 2), (NoAction, 1),
        (NoAction, 2), (ShiftDown, 2), (NoAction, 2),
    ];

    // The private-use forms by action: (character, Windows form, Mac form).
    private static readonly (uint Code, uint Windows, uint Mac)[] ShiftDownForms =
    [
        (0x0E48, 0xF70A, 0xF88B), (0x0E49, 0xF70B, 0xF88E), (0x0E4A, 0xF70C, 0xF891), (0x0E4B, 0xF70D, 0xF894),
        (0x0E4C, 0xF70E, 0xF897), (0x0E38, 0xF718, 0xF89B), (0x0E39, 0xF719, 0xF89C), (0x0E3A, 0xF71A, 0xF89D),
    ];

    private static readonly (uint Code, uint Windows, uint Mac)[] ShiftDownLeftForms =
    [
        (0x0E48, 0xF705, 0xF88C), (0x0E49, 0xF706, 0xF88F), (0x0E4A, 0xF707, 0xF892), (0x0E4B, 0xF708, 0xF895),
        (0x0E4C, 0xF709, 0xF898),
    ];

    private static readonly (uint Code, uint Windows, uint Mac)[] ShiftLeftForms =
    [
        (0x0E48, 0xF713, 0xF88A), (0x0E49, 0xF714, 0xF88D), (0x0E4A, 0xF715, 0xF890), (0x0E4B, 0xF716, 0xF893),
        (0x0E4C, 0xF717, 0xF896), (0x0E31, 0xF710, 0xF884), (0x0E34, 0xF701, 0xF885), (0x0E35, 0xF702, 0xF886),
        (0x0E36, 0xF703, 0xF887), (0x0E37, 0xF704, 0xF888), (0x0E47, 0xF712, 0xF889), (0x0E4D, 0xF711, 0xF899),
    ];

    private static readonly (uint Code, uint Windows, uint Mac)[] RemoveDescenderForms =
    [
        (0x0E0D, 0xF70F, 0xF89A), (0x0E10, 0xF700, 0xF89E),
    ];

    private ThaiShaper()
    {
    }

    public override bool FallbackPosition => false;

    public override ShaperKind Kind => ShaperKind.Thai;

    public override void PreprocessText(ShapePlan plan, ShapingBuffer buffer, ShapingFont font)
    {
        SplitSaraAm(buffer);
        if (plan.Script == ThaiScript && !plan.FoundScript[0])
        {
            ShapeToPrivateUse(buffer, font);
        }
    }

    // Sara Am (Thai or Lao) is Nikhahit then Sara Aa; the Nikhahit goes before the above marks of its base.
    private static void SplitSaraAm(ShapingBuffer buffer)
    {
        buffer.ClearOutput();
        int count = buffer.Length;
        buffer.Index = 0;
        while (buffer.Index < count)
        {
            uint code = buffer.Current.Codepoint;
            if ((code & ~0x0080u) != 0x0E33)
            {
                if (!buffer.NextGlyph())
                {
                    break;
                }

                continue;
            }

            buffer.OutputGlyph(code - 0x0E33 + 0x0E4D);
            buffer.Previous.UnicodeProps |= UnicodeProperties.Continuation;
            buffer.Scratch |= ScratchFlags.HasContinuations;
            if (!buffer.ReplaceGlyph(code - 1))
            {
                break;
            }

            int end = buffer.OutLength;
            GlyphInfo[] outInfo = buffer.OutInfo;
            outInfo[end - 2].SetGeneralCategory(GeneralCategories.NonSpacingMark);
            int start = end - 2;
            while (start > 0 && IsAboveBaseMark(outInfo[start - 1].Codepoint))
            {
                start--;
            }

            if (start + 2 < end)
            {
                buffer.MergeOutClusters(start, end);
                GlyphInfo nikhahit = outInfo[end - 2];
                Array.Copy(outInfo, start, outInfo, start + 1, end - start - 2);
                outInfo[start] = nikhahit;
            }

            if (start > 0)
            {
                buffer.MergeOutClusters(start - 1, end);
            }
        }

        buffer.Sync();
    }

    private static bool IsAboveBaseMark(uint code)
    {
        uint folded = code & ~0x0080u;
        return folded is (>= 0x0E34 and <= 0x0E37) or (>= 0x0E47 and <= 0x0E4E) or 0x0E31 or 0x0E3B;
    }

    private static int ConsonantType(uint code)
    {
        return code switch
        {
            0x0E1B or 0x0E1D or 0x0E1F => AscenderConsonant,
            0x0E0D or 0x0E10 => RemovableDescenderConsonant,
            0x0E0E or 0x0E0F => DescenderConsonant,
            >= 0x0E01 and <= 0x0E2E => NormalConsonant,
            _ => NotConsonant,
        };
    }

    private static int MarkType(uint code)
    {
        return code switch
        {
            0x0E31 or (>= 0x0E34 and <= 0x0E37) or 0x0E47 or 0x0E4D or 0x0E4E => AboveVowel,
            >= 0x0E38 and <= 0x0E3A => BelowVowel,
            >= 0x0E48 and <= 0x0E4C => Tone,
            _ => NotMark,
        };
    }

    // do_thai_pua_shaping: each mark shifted, or its base's descender removed, as the marks before it leave room.
    private static void ShapeToPrivateUse(ShapingBuffer buffer, ShapingFont font)
    {
        int aboveState = AboveStart[NotConsonant];
        int belowState = BelowStart[NotConsonant];
        int baseGlyph = 0;
        GlyphInfo[] info = buffer.Info;
        for (int i = 0; i < buffer.Length; i++)
        {
            int mark = MarkType(info[i].Codepoint);
            if (mark == NotMark)
            {
                int consonant = ConsonantType(info[i].Codepoint);
                aboveState = AboveStart[consonant];
                belowState = BelowStart[consonant];
                baseGlyph = i;
                continue;
            }

            (int aboveAction, int aboveNext) = AboveMachine[(aboveState * 3) + mark];
            (int belowAction, int belowNext) = BelowMachine[(belowState * 3) + mark];
            aboveState = aboveNext;
            belowState = belowNext;
            int action = aboveAction != NoAction ? aboveAction : belowAction;
            buffer.UnsafeToBreak(baseGlyph, i);
            int target = action == RemoveDescender ? baseGlyph : i;
            info[target].Codepoint = PrivateUseForm(info[target].Codepoint, action, font);
        }
    }

    // thai_pua_shape: the font's Windows form, else its Mac form, else the character itself.
    private static uint PrivateUseForm(uint code, int action, ShapingFont font)
    {
        (uint Code, uint Windows, uint Mac)[] forms = action switch
        {
            ShiftDown => ShiftDownForms,
            ShiftDownLeft => ShiftDownLeftForms,
            ShiftLeft => ShiftLeftForms,
            RemoveDescender => RemoveDescenderForms,
            _ => [],
        };
        foreach ((uint form, uint windows, uint mac) in forms)
        {
            if (form != code)
            {
                continue;
            }

            if (font.TryGetNominalGlyph(font.Face.FileSpan, windows, out _))
            {
                return windows;
            }

            if (font.TryGetNominalGlyph(font.Face.FileSpan, mac, out _))
            {
                return mac;
            }

            break;
        }

        return code;
    }
}
