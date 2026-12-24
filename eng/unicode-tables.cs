// Writes src/CushtyUI.Text.Unicode's tables from the Unicode Character Database.
//
// The tables are checked in, so a build needs neither the data files nor this script. Run it again when
// tests/corpus/pins.sh moves to a new Unicode version; BidiTests and BreakTests then hold the tables to Unicode's own
// conformance files. From the repository root:
//   dotnet run eng/native.cs -- scripts     (once, for native/fetch.sh)
//   tests/corpus/fetch.sh && native/fetch.sh && dotnet run eng/unicode-tables.cs [ucd-dir] [ms-use-dir]
// ms-use-dir holds the Universal Shaping Engine's additions to the Indic categories, HarfBuzz's src/ms-use.
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

const string Output = "src/CushtyUI.Text.Unicode";
const int Columns = 120;
const int CodePoints = 0x110000;

// Bits of the line and word breakers' table bytes, above the class.
const byte EastAsian = 0x40;
const byte Pictographic = 0x80;

string database = args.Length > 0 ? args[0] : "tests/corpus/data/ucd";
string shapingEngine = args.Length > 1 ? args[1] : "native/src/harfbuzz/src/ms-use";
string version = Regex.Match(File.ReadAllText(Path.Combine(database, "ReadMe.txt")), @"Version (\d+\.\d+\.\d+)")
    .Groups[1].Value;

// The order of CushtyUI.Text.Unicode.BidiClass.
string[] bidiClasses =
[
    "L", "R", "AL", "EN", "ES", "ET", "AN", "CS", "NSM", "BN", "B", "S", "WS", "ON", "LRE", "LRO", "RLE", "RLO", "PDF",
    "LRI", "RLI", "FSI", "PDI",
];
Dictionary<string, string> bidiLongNames = new()
{
    ["Left_To_Right"] = "L", ["Right_To_Left"] = "R", ["Arabic_Letter"] = "AL", ["European_Number"] = "EN",
    ["European_Separator"] = "ES", ["European_Terminator"] = "ET", ["Arabic_Number"] = "AN",
    ["Common_Separator"] = "CS", ["Nonspacing_Mark"] = "NSM", ["Boundary_Neutral"] = "BN",
    ["Paragraph_Separator"] = "B", ["Segment_Separator"] = "S", ["White_Space"] = "WS", ["Other_Neutral"] = "ON",
};

// General_Category's abbreviations in the order of .NET's System.Globalization.UnicodeCategory.
string[] generalCategories =
[
    "Lu", "Ll", "Lt", "Lm", "Lo", "Mn", "Mc", "Me", "Nd", "Nl", "No", "Zs", "Zl", "Zp", "Cc", "Cf", "Cs", "Co", "Pc",
    "Pd", "Ps", "Pe", "Pi", "Pf", "Po", "Sm", "Sc", "Sk", "So", "Cn",
];

// HarfBuzz's hb_arabic_joining_type_t: C joins as D does; 7, X, for a character ArabicShaping.txt doesn't list.
const byte JoiningUnlisted = 7;
Dictionary<string, byte> joiningTypes = new()
{
    ["U"] = 0, ["L"] = 1, ["R"] = 2, ["D"] = 3, ["C"] = 3, ["ALAPH"] = 4, ["DALATH RISH"] = 5, ["T"] = 6,
};

// HarfBuzz's gen-indic-table.py: the Indic, Khmer and Myanmar shapers' category of each character, numbered as their
// syllable machines number them, and its position in a syllable, as ot_position_t numbers them.
Dictionary<string, byte> indicCategories = new()
{
    ["X"] = 0, ["C"] = 1, ["V"] = 2, ["N"] = 3, ["H"] = 4, ["ZWNJ"] = 5, ["ZWJ"] = 6, ["M"] = 7, ["SM"] = 8, ["A"] = 9,
    ["VD"] = 9, ["PLACEHOLDER"] = 10, ["DOTTEDCIRCLE"] = 11, ["RS"] = 12, ["MPst"] = 13, ["Repha"] = 14, ["Ra"] = 15,
    ["CM"] = 16, ["Symbol"] = 17, ["CS"] = 18, ["SMPst"] = 57, ["VAbv"] = 20, ["VBlw"] = 21, ["VPre"] = 22,
    ["VPst"] = 23, ["Robatic"] = 25, ["Xgroup"] = 26, ["Ygroup"] = 27, ["IV"] = 2, ["As"] = 32, ["DB"] = 3, ["GB"] = 10,
    ["MH"] = 35, ["MR"] = 36, ["MW"] = 37, ["MY"] = 38, ["PT"] = 39, ["VS"] = 40, ["ML"] = 41,
};
Dictionary<string, byte> indicPositions = new()
{
    ["START"] = 0, ["RA_TO_BECOME_REPH"] = 1, ["PRE_M"] = 2, ["PRE_C"] = 3, ["BASE_C"] = 4, ["AFTER_MAIN"] = 5,
    ["ABOVE_C"] = 6, ["BEFORE_SUB"] = 7, ["BELOW_C"] = 8, ["AFTER_SUB"] = 9, ["BEFORE_POST"] = 10, ["POST_C"] = 11,
    ["AFTER_POST"] = 12, ["SMVD"] = 13, ["END"] = 14,
};
int[] indicSingles = [0x00A0, 0x25CC];
string[] indicBlocks =
[
    "Basic Latin", "Latin-1 Supplement", "Devanagari", "Bengali", "Gurmukhi", "Gujarati", "Oriya", "Tamil", "Telugu",
    "Kannada", "Malayalam", "Myanmar", "Khmer", "Vedic Extensions", "General Punctuation",
    "Superscripts and Subscripts", "Devanagari Extended", "Myanmar Extended-B", "Myanmar Extended-A",
    "Myanmar Extended-C",
];
Dictionary<string, string> indicCategoryOf = new()
{
    ["Other"] = "X", ["Avagraha"] = "Symbol", ["Bindu"] = "SM", ["Brahmi_Joining_Number"] = "PLACEHOLDER",
    ["Cantillation_Mark"] = "A", ["Consonant"] = "C", ["Consonant_Dead"] = "C", ["Consonant_Final"] = "CM",
    ["Consonant_Head_Letter"] = "C", ["Consonant_Initial_Postfixed"] = "C", ["Consonant_Killer"] = "M",
    ["Consonant_Medial"] = "CM", ["Consonant_Placeholder"] = "PLACEHOLDER", ["Consonant_Preceding_Repha"] = "Repha",
    ["Consonant_Prefixed"] = "X", ["Consonant_Subjoined"] = "CM", ["Consonant_Succeeding_Repha"] = "CM",
    ["Consonant_With_Stacker"] = "CS", ["Gemination_Mark"] = "SM", ["Invisible_Stacker"] = "H", ["Joiner"] = "ZWJ",
    ["Modifying_Letter"] = "X", ["Non_Joiner"] = "ZWNJ", ["Nukta"] = "N", ["Number"] = "PLACEHOLDER",
    ["Number_Joiner"] = "PLACEHOLDER", ["Pure_Killer"] = "M", ["Register_Shifter"] = "RS", ["Syllable_Modifier"] = "SM",
    ["Tone_Letter"] = "X", ["Tone_Mark"] = "N", ["Virama"] = "H", ["Visarga"] = "SM", ["Vowel"] = "V",
    ["Vowel_Dependent"] = "M", ["Vowel_Independent"] = "V",
};
Dictionary<string, string> indicPositionOf = new()
{
    ["Not_Applicable"] = "END", ["Left"] = "PRE_C", ["Top"] = "ABOVE_C", ["Bottom"] = "BELOW_C", ["Right"] = "POST_C",
    ["Bottom_And_Right"] = "POST_C", ["Left_And_Right"] = "POST_C", ["Top_And_Bottom"] = "BELOW_C",
    ["Top_And_Bottom_And_Left"] = "BELOW_C", ["Top_And_Bottom_And_Right"] = "POST_C", ["Top_And_Left"] = "ABOVE_C",
    ["Top_And_Left_And_Right"] = "POST_C", ["Top_And_Right"] = "POST_C", ["Overstruck"] = "AFTER_MAIN",
    ["Visual_order_left"] = "PRE_M",
};

// The characters whose category gen-indic-table.py gives itself, a later line over an earlier.
(string Category, int[] CodePoints)[] indicOverrides =
[
    ("VS", [.. Enumerable.Range(0xFE00, 16)]),
    ("PLACEHOLDER", [0x2015, 0x2022, 0x25FB, 0x25FC, 0x25FD, 0x25FE]),
    ("Ra", [0x0930, 0x09B0, 0x09F0, 0x0A30, 0x0AB0, 0x0B30, 0x0BB0, 0x0C30, 0x0CB0, 0x0D30]),
    ("SM", [0x0953, 0x0954]),
    ("MPst", [0x0A40]),
    ("C", [0x0A72, 0x0A73, 0x1CF5, 0x1CF6]),
    ("A", [0x1CE2, 0x1CE3, 0x1CE4, 0x1CE5, 0x1CE6, 0x1CE7, 0x1CE8, 0x1CED]),
    ("Symbol", [0xA8F2, 0xA8F3, 0xA8F4, 0xA8F5, 0xA8F6, 0xA8F7, 0x1CE9, 0x1CEA, 0x1CEB, 0x1CEC, 0x1CEE,
                0x1CEF, 0x1CF0, 0x1CF1]),
    ("M", [0x0A51]),
    ("SM", [0x11301, 0x11302, 0x11303]),
    ("N", [0x1133B, 0x1133C, 0x0AFB, 0x0B55]),
    ("PLACEHOLDER", [0x09FC, 0x0C80, 0x0D04]),
    ("DOTTEDCIRCLE", [0x25CC]),
    ("Ra", [0x179A]),
    ("Robatic", [0x17CC, 0x17C9, 0x17CA]),
    ("Xgroup", [0x17C6, 0x17CB, 0x17CD, 0x17CE, 0x17CF, 0x17D0, 0x17D1]),
    ("Ygroup", [0x17C7, 0x17C8, 0x17DD, 0x17D3]),
    ("PLACEHOLDER", [0x17D9]),
    ("C", [0x104E]),
    ("Ra", [0x1004, 0x101B, 0x105A]),
    ("A", [0x1032, 0x1036]),
    ("As", [0x103A]),
    ("MH", [0x103E]),
    ("ML", [0x1060]),
    ("MR", [0x103C]),
    ("MW", [0x103D, 0x1082]),
    ("MY", [0x103B, 0x105E, 0x105F]),
    ("PT", [0x1063, 0x1064, 0x1069, 0x106A, 0x106B, 0x106C, 0x106D, 0xAA7B]),
    ("SM", [0x1038, 0x1087, 0x1088, 0x1089, 0x108A, 0x108B, 0x108C, 0x108D, 0x108F, 0x109A, 0x109B, 0x109C]),
    ("PLACEHOLDER", [0x104A]),
];

// Where a matra goes in a syllable of its script, as gen-indic-table.py's matra_pos_* place it: by its position,
// then its block, AFTER_SUB for any other. Telugu's and Kannada's on the right go by the character too.
Dictionary<string, Dictionary<string, string>> matraPositions = new()
{
    ["POST_C"] = new()
    {
        ["Bengali"] = "AFTER_POST", ["Gurmukhi"] = "AFTER_POST", ["Gujarati"] = "AFTER_POST",
        ["Oriya"] = "AFTER_POST", ["Tamil"] = "AFTER_POST", ["Malayalam"] = "AFTER_POST",
    },
    ["ABOVE_C"] = new()
    {
        ["Gurmukhi"] = "AFTER_POST", ["Oriya"] = "AFTER_MAIN", ["Telugu"] = "BEFORE_SUB", ["Kannada"] = "BEFORE_SUB",
    },
    ["BELOW_C"] = new()
    {
        ["Gurmukhi"] = "AFTER_POST", ["Gujarati"] = "AFTER_POST", ["Tamil"] = "AFTER_POST",
        ["Telugu"] = "BEFORE_SUB", ["Kannada"] = "BEFORE_SUB", ["Malayalam"] = "AFTER_POST",
    },
};

// The Universal Shaping Engine's categories, numbered as HarfBuzz's hb-ot-shaper-use-machine.hh numbers them.
Dictionary<string, byte> useCategories = new()
{
    ["O"] = 0, ["B"] = 1, ["N"] = 4, ["GB"] = 5, ["CGJ"] = 6, ["SUB"] = 11, ["H"] = 12, ["HN"] = 13, ["ZWNJ"] = 14,
    ["WJ"] = 16, ["R"] = 18, ["VPre"] = 22, ["VMPre"] = 23, ["FAbv"] = 24, ["FBlw"] = 25, ["FPst"] = 26, ["MAbv"] = 27,
    ["MBlw"] = 28, ["MPst"] = 29, ["MPre"] = 30, ["CMAbv"] = 31, ["CMBlw"] = 32, ["VAbv"] = 33, ["VBlw"] = 34,
    ["VPst"] = 35, ["VMAbv"] = 37, ["VMBlw"] = 38, ["VMPst"] = 39, ["SMAbv"] = 41, ["SMBlw"] = 42, ["CS"] = 43,
    ["IS"] = 44, ["FMAbv"] = 45, ["FMBlw"] = 46, ["FMPst"] = 47, ["Sk"] = 48, ["G"] = 49, ["J"] = 50, ["SB"] = 51,
    ["SE"] = 52, ["HVM"] = 53, ["HM"] = 54, ["HR"] = 55, ["RK"] = 56,
};

// Where each category with positions goes by the Indic_Positional_Category, as gen-use-table.py's use_positions.
Dictionary<string, (string Place, string[] Positions)[]> usePositions = new()
{
    ["F"] = [("Abv", ["Top"]), ("Blw", ["Bottom"]), ("Pst", ["Right"])],
    ["M"] =
    [
        ("Abv", ["Top"]), ("Blw", ["Bottom", "Bottom_And_Left", "Bottom_And_Right"]), ("Pst", ["Right"]),
        ("Pre", ["Left", "Top_And_Bottom_And_Left"]),
    ],
    ["CM"] = [("Abv", ["Top"]), ("Blw", ["Bottom", "Overstruck"])],
    ["V"] =
    [
        ("Abv", ["Top", "Top_And_Bottom", "Top_And_Bottom_And_Right", "Top_And_Right"]),
        ("Blw", ["Bottom", "Overstruck", "Bottom_And_Right"]), ("Pst", ["Right"]),
        ("Pre", ["Left", "Top_And_Left", "Top_And_Left_And_Right", "Left_And_Right"]),
    ],
    ["VM"] = [("Abv", ["Top"]), ("Blw", ["Bottom", "Overstruck"]), ("Pst", ["Right"]), ("Pre", ["Left"])],
    ["SM"] = [("Abv", ["Top"]), ("Blw", ["Bottom"])],
    ["FM"] = [("Abv", ["Top"]), ("Blw", ["Bottom"]), ("Pst", ["Not_Applicable"])],
};

// The scripts with shapers of their own.
string[] useDisabledScripts = ["Arabic", "Lao", "Samaritan", "Syriac", "Thai"];

WriteShaping();
WriteScriptsAndCategories();
WriteLineBreak();
WriteWordBreak();
WriteBidi();

// What a shaper asks of a character beyond its script and category, as HarfBuzz's gen-ucd-table.py takes it: the
// combining class, the mirrored character and the canonical one- and two-character decompositions, Hangul syllables
// left to arithmetic, with the pairs that compose back (neither excluded nor a non-starter).
void WriteShaping()
{
    const int HangulFirst = 0xAC00;
    const int HangulCount = 11172;
    byte[] combining = new byte[CodePoints];
    var decompositions = new SortedDictionary<int, int[]>();
    foreach (string[] fields in Records("UnicodeData.txt"))
    {
        int codePoint = Hex(fields[0]);
        combining[codePoint] = byte.Parse(fields[3], CultureInfo.InvariantCulture);
        string mapping = fields[5];
        bool isHangul = codePoint is >= HangulFirst and < HangulFirst + HangulCount;
        // One in <angle brackets> is a compatibility decomposition.
        if (mapping != "" && !mapping.StartsWith('<') && !isHangul)
        {
            decompositions[codePoint] = [.. mapping.Split(' ').Select(Hex)];
        }
    }

    HashSet<int> excluded = Members("DerivedNormalizationProps.txt", "Full_Composition_Exclusion");
    (int CodePoint, int Mirror)[] mirrors =
    [
        .. Records("BidiMirroring.txt").Select(fields => (Hex(fields[0]), Hex(fields[1]))).Order(),
    ];
    (ulong Pair, int CodePoint)[] compositions =
    [
        .. decompositions
            .Where(item => item.Value.Length == 2 && !excluded.Contains(item.Key) && combining[item.Key] == 0)
            .Select(item => (((ulong)item.Value[0] << 21) | (uint)item.Value[1], item.Key))
            .Order(),
    ];
    (byte[] indicCategory, byte[] indicPosition) = IndicCategories();
    Write("UnicodeTables.Shaping.g.cs", $$"""
        internal static partial class UnicodeTables
        {
        {{Table("CombiningClassOf", "byte", "A code point's Canonical_Combining_Class.", combining)}}

        {{Table(
            "JoiningTypeOf",
            "byte",
            "A code point's joining type for the Arabic shaper, 7 where none is listed.",
            JoiningTypes())}}

        {{Table(
            "IndicCategoryOf",
            "byte",
            "A code point's category for the Indic, Khmer and Myanmar shapers.",
            indicCategory)}}

        {{Table(
            "IndicPositionOf", "byte", "A code point's position in a syllable for the Indic shaper.", indicPosition)}}

        {{Table(
            "UseCategoryOf",
            "byte",
            "A code point's category for the Universal Shaping Engine.",
            UseCategories())}}

        {{List(
            "Mirrored",
            "uint",
            "The characters with a Bidi_Mirroring_Glyph, in code point order.",
            HexLiteral(mirrors.Select(mirror => mirror.CodePoint)))}}

        {{List(
            "MirrorGlyphs",
            "uint",
            "Each mirrored character's Bidi_Mirroring_Glyph, in the order of <see cref=\"Mirrored\"/>.",
            HexLiteral(mirrors.Select(mirror => mirror.Mirror)))}}

        {{List(
            "Decomposed",
            "uint",
            "The characters with a canonical decomposition, Hangul syllables apart, in code point order.",
            HexLiteral(decompositions.Keys))}}

        {{List(
            "DecompositionFirsts",
            "uint",
            "The first character each of <see cref=\"Decomposed\"/> decomposes to.",
            HexLiteral(decompositions.Values.Select(parts => parts[0])))}}

        {{List(
            "DecompositionSeconds",
            "uint",
            "The second character each of <see cref=\"Decomposed\"/> decomposes to, or 0 for one alone.",
            HexLiteral(decompositions.Values.Select(parts => parts.ElementAtOrDefault(1))))}}

        {{List(
            "ComposedPairs",
            "ulong",
            "The pairs that compose, the first character shifted 21 bits over the second, in order.",
            Literal(compositions.Select(composition => $"0x{composition.Pair:X}")))}}

        {{List(
            "Compositions",
            "uint",
            "What each of <see cref=\"ComposedPairs\"/> composes to.",
            HexLiteral(compositions.Select(composition => composition.CodePoint)))}}
        }

        """);
}

// Script as an index into the scripts' ISO 15924 codes, and General_Category as .NET numbers it.
void WriteScriptsAndCategories()
{
    // `sc ; Latn ; Latin` gives Latin: Latn.
    var codes = Records("PropertyValueAliases.txt").Where(fields => fields[0] == "sc")
        .ToDictionary(fields => fields[2], fields => fields[1]);
    string[] order = [.. codes.Values.Distinct().Order(StringComparer.Ordinal)];
    string[] scripts = Property("Scripts.txt", "Unknown");
    string[] categories = Property("extracted/DerivedGeneralCategory.txt", "Cn");
    IEnumerable<string> tags = order.Select(code => $"0x{Convert.ToHexString(Encoding.ASCII.GetBytes(code))}");
    Write("UnicodeTables.Script.g.cs", $$"""
        internal static partial class UnicodeTables
        {
            /// <summary>
            /// The scripts' ISO 15924 codes as four-letter tags, most significant letter first as OpenType writes them,
            /// in the order <see cref="ScriptIndex"/> counts in.
            /// </summary>
            internal static ReadOnlySpan<uint> ScriptTags =>
            [
        {{Literal(tags)}}
            ];

        {{Table(
            "ScriptIndex",
            "byte",
            "A code point's Script, as an index into <see cref=\"ScriptTags\"/>.",
            Indices([.. scripts.Select(script => codes[script])], order))}}

        {{Table(
            "Category",
            "System.Globalization.UnicodeCategory",
            "A code point's General_Category.",
            Indices(categories, generalCategories))}}
        }

        """);
}

// Line_Break with rule LB1 applied and the quotation marks split by General_Category, as the rules use them; bit 6 for
// East Asian width F, W or H, bit 7 for an unassigned Extended_Pictographic (LB30b).
void WriteLineBreak()
{
    // LineBreak.txt's header says unassigned code points of some blocks default to ID or PR. The file lists those it
    // means, and LineBreakTest.txt takes the rest as XX (U+1F8FF, an unassigned pictograph), so the file is taken as
    // it stands.
    string[] classes = Property("LineBreak.txt", "XX");
    string[] categories = Property("extracted/DerivedGeneralCategory.txt", "Cn");
    string[] widths = Property("EastAsianWidth.txt", "N");
    HashSet<int> pictographic = Members("emoji/emoji-data.txt", "Extended_Pictographic");

    // `lb ; BA ; Break_After` gives BA: BreakAfter.
    var names = Records("PropertyValueAliases.txt").Where(fields => fields[0] == "lb")
        .ToDictionary(fields => fields[1], fields => fields[2].Replace("_", ""));
    string[] resolvedAway = ["AI", "SG", "XX", "SA", "CJ"];
    string[] order = [.. names.Keys.Except(resolvedAway).Order(StringComparer.Ordinal), "QU_Pi", "QU_Pf"];
    string[] resolved = new string[CodePoints];
    for (int codePoint = 0; codePoint < CodePoints; codePoint++)
    {
        string category = categories[codePoint];
        resolved[codePoint] = classes[codePoint] switch
        {
            "SA" when category is "Mn" or "Mc" => "CM",
            "AI" or "SG" or "XX" or "SA" => "AL",
            "CJ" => "NS",
            "QU" when category is "Pi" or "Pf" => $"QU_{category}",
            string lineClass => lineClass,
        };
    }

    byte[] values = Indices(resolved, order);
    for (int codePoint = 0; codePoint < CodePoints; codePoint++)
    {
        if (widths[codePoint] is "F" or "W" or "H")
        {
            values[codePoint] |= EastAsian;
        }

        if (pictographic.Contains(codePoint) && categories[codePoint] == "Cn")
        {
            values[codePoint] |= Pictographic;
        }
    }

    string[] members = [.. order[..^2].Select(name => names[name]), "QuotationInitial", "QuotationFinal"];
    if (members.Length > EastAsian)
    {
        throw new InvalidDataException($"{members.Length} line breaking classes leave no room for the bits above.");
    }

    const string LineBreakSummary =
        "Line_Break (UAX #14) after rule LB1: ambiguous, surrogate and unknown are Alphabetic, complex context";
    const string Unassigned = "an unassigned Extended_Pictographic code point";
    Write("UnicodeTables.LineBreak.g.cs", $$"""
        /// <summary>{{LineBreakSummary}}
        /// a mark or Alphabetic, conditional starters Nonstarter. Quotation is split by General_Category Pi
        /// and Pf, which rules LB15a to LB19 ask for.</summary>
        internal enum LineBreakClass : byte
        {
        {{string.Join("\n", members.Select(member => $"    {member},"))}}
        }

        internal static partial class UnicodeTables
        {
            /// <summary>The bits of <see cref="LineBreakData"/> holding the <see cref="LineBreakClass"/>.</summary>
            public const byte LineBreakClassMask = 0x{{EastAsian - 1:x}};

            /// <summary>Set in <see cref="LineBreakData"/> for East_Asian_Width F, W or H.</summary>
            public const byte LineBreakEastAsian = 0x{{EastAsian:x}};

            /// <summary>Set in <see cref="LineBreakData"/> for {{Unassigned}}.</summary>
            public const byte LineBreakUnassignedPictographic = 0x{{Pictographic:x}};

        {{Table("LineBreakData", "byte", "A code point's line breaking class and the two bits above.", values)}}
        }

        """);
}

// Word_Break, with bit 7 for Extended_Pictographic (rule WB3c).
void WriteWordBreak()
{
    string[] classes = Property("auxiliary/WordBreakProperty.txt", "Other");
    string[] members = ["Other", .. classes.Distinct().Where(name => name != "Other").Order(StringComparer.Ordinal)];
    byte[] values = Indices(classes, members);
    foreach (int codePoint in Members("emoji/emoji-data.txt", "Extended_Pictographic"))
    {
        values[codePoint] |= Pictographic;
    }

    Write("UnicodeTables.WordBreak.g.cs", $$"""
        /// <summary>Word_Break (UAX #29).</summary>
        internal enum WordBreakClass : byte
        {
        {{string.Join("\n", members.Select(member => $"    {member.Replace("_", "")},"))}}
        }

        internal static partial class UnicodeTables
        {
            /// <summary>The bits of <see cref="WordBreakData"/> holding the <see cref="WordBreakClass"/>.</summary>
            public const byte WordBreakClassMask = 0x{{Pictographic - 1:x}};

            /// <summary>Set in <see cref="WordBreakData"/> for an Extended_Pictographic code point.</summary>
            public const byte WordBreakPictographic = 0x{{Pictographic:x}};

        {{Table("WordBreakData", "byte", "A code point's word breaking class and the bit above.", values)}}
        }

        """);
}

// Bidi_Class, and the paired brackets.
void WriteBidi()
{
    string[] classes = Property("extracted/DerivedBidiClass.txt", "L", bidiLongNames);
    (int CodePoint, int Pair, bool Opens)[] brackets =
    [
        .. Records("BidiBrackets.txt").Select(fields => (Hex(fields[0]), Hex(fields[1]), fields[2] == "o")).Order(),
    ];
    Write("UnicodeTables.Bidi.g.cs", $$"""
        internal static partial class UnicodeTables
        {
            /// <summary>The Unicode version the tables were written from.</summary>
            public const string Version = "{{version}}";

        {{Table("BidiClassOf", "BidiClass", "A code point's Bidi_Class.", Indices(classes, bidiClasses))}}

        {{List(
            "Brackets",
            "uint",
            "The paired brackets (Bidi_Paired_Bracket), in code point order.",
            HexLiteral(brackets.Select(bracket => bracket.CodePoint)))}}

        {{List(
            "BracketPairs",
            "uint",
            "Each bracket's other half, in the order of <see cref=\"Brackets\"/>.",
            HexLiteral(brackets.Select(bracket => bracket.Pair)))}}

        {{List(
            "BracketOpens",
            "byte",
            "Whether each of <see cref=\"Brackets\"/> opens (1) or closes (0).",
            Literal(brackets.Select(bracket => bracket.Opens ? "1" : "0")))}}
        }

        """);
}

// Each code point's joining type as gen-arabic-table.py reads ArabicShaping.txt: the Syriac groups Alaph and Dalath
// Rish over their type, the @missing lines left out.
byte[] JoiningTypes()
{
    byte[] values = new byte[CodePoints];
    Array.Fill(values, JoiningUnlisted);
    foreach (string[] fields in Records("ArabicShaping.txt"))
    {
        string kind = fields[3] is "ALAPH" or "DALATH RISH" ? fields[3] : fields[2];
        values[Hex(fields[0])] = joiningTypes[kind];
    }

    return values;
}

// Each code point's category and position for the Indic, Khmer and Myanmar shapers, as gen-indic-table.py works them
// out; X and END for a character outside their blocks.
(byte[] Categories, byte[] Positions) IndicCategories()
{
    Dictionary<int, string> syllabic = Listed("IndicSyllabicCategory.txt");
    Dictionary<int, string> positional = Listed("IndicPositionalCategory.txt");
    Dictionary<int, string> blocks = Listed("Blocks.txt");
    var characters = new Dictionary<int, (string Category, string Position)>();
    foreach (int codePoint in syllabic.Keys.Union(positional.Keys))
    {
        if (!indicSingles.Contains(codePoint) && !indicBlocks.Contains(BlockOf(codePoint)))
        {
            continue;
        }

        string category = indicCategoryOf[syllabic.GetValueOrDefault(codePoint, "Other")];
        string position = positional.GetValueOrDefault(codePoint, "Not_Applicable");
        bool isSpacing = category == "SM" && position == "Not_Applicable";
        characters[codePoint] = (isSpacing ? "SMPst" : category, indicPositionOf[position]);
    }

    foreach ((string category, int[] codePoints) in indicOverrides)
    {
        foreach (int codePoint in codePoints)
        {
            string position = characters.TryGetValue(codePoint, out var character) ? character.Position : "END";
            characters[codePoint] = (category, position);
        }
    }

    byte[] categories = new byte[CodePoints];
    byte[] positions = new byte[CodePoints];
    Array.Fill(categories, indicCategories["X"]);
    Array.Fill(positions, indicPositions["END"]);
    foreach ((int codePoint, (string category, string position)) in characters)
    {
        (string placedCategory, string placedPosition) = Placed(codePoint, category, position, BlockOf(codePoint));
        categories[codePoint] = indicCategories[placedCategory];
        positions[codePoint] = indicPositions[placedPosition];
    }

    positions[0x0A51] = indicPositions["BELOW_C"];
    positions[0x0B01] = indicPositions["BEFORE_SUB"];
    return (categories, positions);

    string BlockOf(int codePoint) => blocks.GetValueOrDefault(codePoint, "No_Block");
}

// A character's category and position once its place in a syllable is worked out.
(string Category, string Position) Placed(int codePoint, string category, string position, string block)
{
    switch (category)
    {
        case "C" or "CS" or "Ra" or "CM" or "V" or "PLACEHOLDER" or "DOTTEDCIRCLE":
            return (category, "BASE_C");
        case "SM" or "SMPst" or "VD" or "A" or "Symbol":
            return (category, "SMVD");
        case "RS" or "H":
            return (category, position);
        case "M" or "MPst" when block.StartsWith("Khmer") || block.StartsWith("Myanmar"):
            string vowel = position switch
            {
                "PRE_C" => "VPre",
                "ABOVE_C" => "VAbv",
                "BELOW_C" => "VBlw",
                "POST_C" => "VPst",
                _ => throw new InvalidDataException($"U+{codePoint:X4} has no vowel for {position}."),
            };
            return (vowel, position);
        case "M" or "MPst":
            return (category, MatraPosition(codePoint, position, block));
        default:
            return (category, "END");
    }
}

string MatraPosition(int codePoint, string position, string block) => (position, block) switch
{
    ("PRE_C", _) => "PRE_M",
    ("POST_C", "Telugu") => codePoint <= 0x0C42 ? "BEFORE_SUB" : "AFTER_SUB",
    ("POST_C", "Kannada") => codePoint is < 0x0CC3 or > 0x0CD6 ? "BEFORE_SUB" : "AFTER_SUB",
    _ => matraPositions[position].GetValueOrDefault(block, "AFTER_SUB"),
};

// Each code point's Universal Shaping Engine category as gen-use-table.py works it out from the Indic categories with
// Microsoft's additions, the joining types, Default_Ignorable_Code_Point and the general category; O for a character
// none of those files lists and for the scripts with shapers of their own.
byte[] UseCategories()
{
    Dictionary<int, string> syllabic = Listed("IndicSyllabicCategory.txt");
    Dictionary<int, string> positional = Listed("IndicPositionalCategory.txt");
    Dictionary<int, string> joining = Listed("ArabicShaping.txt", field: 2);
    HashSet<int> ignorable = Members("DerivedCoreProperties.txt", "Default_Ignorable_Code_Point");
    foreach ((int codePoint, string value) in Listed(Addition("IndicSyllabicCategory-Additional.txt")))
    {
        syllabic[codePoint] = value == "Consonant_Final_Modifier" ? "Syllable_Modifier" : value;
    }

    foreach ((int codePoint, string value) in Listed(Addition("IndicPositionalCategory-Additional.txt")))
    {
        positional[codePoint] = value == "NA" ? "Not_Applicable" : value;
    }

    var general = Records("UnicodeData.txt").ToDictionary(fields => Hex(fields[0]), fields => fields[2]);
    Dictionary<int, string> scripts = Listed("Scripts.txt");
    byte[] categories = new byte[CodePoints];
    Array.Fill(categories, useCategories["O"]);
    foreach (int codePoint in syllabic.Keys.Union(positional.Keys).Union(joining.Keys).Union(ignorable))
    {
        if (useDisabledScripts.Contains(scripts.GetValueOrDefault(codePoint, "Unknown")))
        {
            continue;
        }

        string syllabicCategory = codePoint switch
        {
            >= 0x1CE2 and <= 0x1CE8 => "Cantillation_Mark",
            0x0F18 or 0x0F19 or 0x0F3E or 0x0F3F => "Vowel_Dependent",
            0x1CED => "Tone_Mark",
            _ => syllabic.GetValueOrDefault(codePoint, "Other"),
        };
        string category = UseCategory(
            codePoint,
            syllabicCategory,
            general.GetValueOrDefault(codePoint, "Cn"),
            ignorable.Contains(codePoint),
            joining.GetValueOrDefault(codePoint, "X"));
        if (usePositions.TryGetValue(category, out var places))
        {
            string position = codePoint is 0x11302 or 0x11303 or 0x114C1
                ? "Top"
                : positional.GetValueOrDefault(codePoint, "Not_Applicable");
            category += places.Single(place => place.Positions.Contains(position)).Place;
        }

        categories[codePoint] = useCategories[category];
    }

    return categories;

    string Addition(string file) => Path.GetFullPath(Path.Combine(shapingEngine, file));
}

// gen-use-table.py's map_to_use: the one category whose test a character passes, before its position.
static string UseCategory(int codePoint, string syllabic, string general, bool isIgnorable, string joining)
{
    bool isLetter = general == "Lo";
    bool isBase = syllabic is "Number" or "Consonant" or "Consonant_Head_Letter" or "Tone_Letter"
            or "Vowel_Independent"
        || (joining is "C" or "D" or "L" or "R" && syllabic != "Joiner")
        || (isLetter && syllabic is "Avagraha" or "Bindu" or "Consonant_Final" or "Consonant_Medial"
            or "Consonant_Subjoined" or "Vowel" or "Vowel_Dependent");
    bool isOtherBase = syllabic == "Consonant_Placeholder"
        || codePoint is 0x2015 or 0x2022 or 0x25FB or 0x25FC or 0x25FD or 0x25FE;
    bool isJoiner = syllabic == "Joiner" || (isIgnorable && general is "Mc" or "Me" or "Mn");
    bool isSymbolModifier = syllabic == "Symbol_Modifier";
    bool isSakot = codePoint == 0x1A60;
    // Hangul's fillers and the shorthand format controls are ignorable and join no words.
    bool isFiller = codePoint is 0x115F or 0x1160 or 0x3164 or 0xFFA0 or (>= 0x1BCA0 and <= 0x1BCA3);
    bool isWordJoiner = general == "Cn" || (isIgnorable && !isFiller && syllabic == "Other" && !isJoiner);
    bool isOther = !isBase && !isOtherBase && !isJoiner && !isSymbolModifier && !isWordJoiner
        && (general == "Po" || syllabic is "Consonant_Dead" or "Joiner" or "Modifying_Letter" or "Other");
    (string Category, bool Passes)[] tests =
    [
        ("B", isBase),
        ("N", syllabic == "Brahmi_Joining_Number"),
        ("GB", isOtherBase),
        ("CGJ", isJoiner),
        ("F", (syllabic == "Consonant_Final" && !isLetter) || syllabic == "Consonant_Succeeding_Repha"),
        ("FM", syllabic == "Syllable_Modifier"),
        ("M", (syllabic == "Consonant_Medial" && !isLetter) || syllabic == "Consonant_Initial_Postfixed"),
        ("CM", syllabic is "Nukta" or "Gemination_Mark" or "Consonant_Killer"),
        ("SUB", syllabic == "Consonant_Subjoined" && !isLetter),
        ("CS", syllabic == "Consonant_With_Stacker"),
        ("H", syllabic == "Virama" && codePoint != 0x0DCA),
        ("HVM", codePoint == 0x0DCA),
        ("HN", syllabic == "Number_Joiner"),
        ("IS", syllabic == "Invisible_Stacker" && !isSakot),
        ("G", syllabic == "Hieroglyph"),
        ("HM", syllabic == "Hieroglyph_Modifier"),
        ("HR", syllabic == "Hieroglyph_Mirror"),
        ("J", syllabic == "Hieroglyph_Joiner"),
        ("SB", syllabic is "Hieroglyph_Mark_Begin" or "Hieroglyph_Segment_Begin"),
        ("SE", syllabic is "Hieroglyph_Mark_End" or "Hieroglyph_Segment_End"),
        ("ZWNJ", syllabic == "Non_Joiner"),
        ("O", isOther),
        ("RK", syllabic == "Reordering_Killer"),
        ("R", syllabic is "Consonant_Preceding_Repha" or "Consonant_Prefixed"),
        ("Sk", isSakot),
        ("SM", isSymbolModifier),
        ("V", syllabic == "Pure_Killer" || (!isLetter && syllabic is "Vowel" or "Vowel_Dependent")),
        ("VM", syllabic is "Tone_Mark" or "Cantillation_Mark" or "Register_Shifter" or "Visarga"
            || (!isLetter && syllabic == "Bindu")),
        ("WJ", isWordJoiner),
    ];
    string[] passed = [.. tests.Where(test => test.Passes).Select(test => test.Category)];
    return passed.Length == 1
        ? passed[0]
        : throw new InvalidDataException($"U+{codePoint:X4} is {string.Join(" and ", passed)}, not one category.");
}

// The lines of a data file with something on them, a comment apart, as their fields. An absolute path is a file
// outside the database.
IEnumerable<string[]> Records(string file) =>
    File.ReadLines(Path.Combine(database, file)).Select(FieldsOf).Where(fields => fields.Length > 1);

static string[] FieldsOf(string line) => line.Split('#')[0].Split(';', StringSplitOptions.TrimEntries);

// A property's value for every code point, from a file of `range ; value` lines. `# @missing:` lines give the value of
// the code points the file doesn't list, later ones over earlier.
string[] Property(string file, string defaultValue, Dictionary<string, string>? longNames = null)
{
    const string Missing = "# @missing:";
    string[] values = new string[CodePoints];
    Array.Fill(values, defaultValue);
    IEnumerable<string[]> missing = File.ReadLines(Path.Combine(database, file))
        .Where(line => line.StartsWith(Missing, StringComparison.Ordinal))
        .Select(line => FieldsOf(line[Missing.Length..]));
    foreach (string[] fields in missing.Concat(Records(file)))
    {
        (int first, int last) = Range(fields[0]);
        string value = longNames?.GetValueOrDefault(fields[1]) ?? fields[1];
        values.AsSpan(first..(last + 1)).Fill(value);
    }

    return values;
}

// The values a file of `range ; value` lines lists, by code point, the unlisted left out.
Dictionary<int, string> Listed(string file, int field = 1)
{
    var values = new Dictionary<int, string>();
    foreach (string[] fields in Records(file))
    {
        (int first, int last) = Range(fields[0]);
        for (int codePoint = first; codePoint <= last; codePoint++)
        {
            values[codePoint] = fields[field];
        }
    }

    return values;
}

// The code points a file of `range ; property` lines gives the named property.
HashSet<int> Members(string file, string property)
{
    var members = new HashSet<int>();
    foreach (string[] fields in Records(file).Where(fields => fields[1] == property))
    {
        (int first, int last) = Range(fields[0]);
        members.UnionWith(Enumerable.Range(first, last - first + 1));
    }

    return members;
}

static (int First, int Last) Range(string field)
{
    string[] ends = field.Split("..");
    return (Hex(ends[0]), Hex(ends[^1]));
}

static int Hex(string number) => int.Parse(number, NumberStyles.HexNumber, CultureInfo.InvariantCulture);

// Each value's place in the order, a byte.
static byte[] Indices(string[] values, string[] order)
{
    var places = order.Select((name, index) => (name, index)).ToDictionary(item => item.name, item => (byte)item.index);
    return [.. values.Select(value => places[value])];
}

// A C# lookup of a property over all code points, `Type Name(uint codePoint)`, in two stages: blocks of values, each
// different block kept once, and the block of each block start.
static string Table(string name, string type, string summary, byte[] values)
{
    (int shift, int[] index, byte[] blocks) = SmallestCut(values);
    int size = 1 << shift;
    int different = blocks.Length / size;
    string indexType = different <= 256 ? "byte" : "ushort";
    return $$"""
            /// <summary>{{summary}}</summary>
            public static {{type}} {{name}}(uint codePoint)
            {
                if (codePoint >= 0x{{CodePoints:x}})
                {
                    return ({{type}}){{name}}Blocks[0];
                }

                int block = {{name}}Index[(int)(codePoint >> {{shift}})];
                return ({{type}}){{name}}Blocks[(block << {{shift}}) | (int)(codePoint & 0x{{size - 1:X}})];
            }

            // {{index.Length}} blocks of {{size}} code points, {{different}} of them different.
            private static ReadOnlySpan<{{indexType}}> {{name}}Index =>
            [
        {{Literal(index.Select(block => $"{block}"))}}
            ];

            private static ReadOnlySpan<byte> {{name}}Blocks =>
            [
        {{Literal(blocks.Select(value => $"{value}"))}}
            ];
        """;
}

// A list in code point order, or beside one, as a span.
static string List(string name, string type, string summary, string literal) => $$"""
        /// <summary>{{summary}}</summary>
        internal static ReadOnlySpan<{{type}}> {{name}} =>
        [
    {{literal}}
        ];
    """;

// The cut of the values into blocks of 1 << shift whose index and blocks take the fewest bytes.
static (int Shift, int[] Index, byte[] Blocks) SmallestCut(byte[] values)
{
    int[] shifts = [6, 7, 8, 9, 10];
    return shifts.Select(shift => Cut(values, shift)).MinBy(cut =>
    {
        int indexBytes = cut.Blocks.Length >> cut.Shift <= 256 ? 1 : 2;
        return (cut.Index.Length * indexBytes) + cut.Blocks.Length;
    });
}

static (int Shift, int[] Index, byte[] Blocks) Cut(byte[] values, int shift)
{
    var places = new Dictionary<string, int>();
    var index = new List<int>();
    var blocks = new List<byte>();
    foreach (byte[] block in values.Chunk(1 << shift))
    {
        string key = Encoding.Latin1.GetString(block);
        if (places.TryAdd(key, places.Count))
        {
            blocks.AddRange(block);
        }

        index.Add(places[key]);
    }

    return (shift, [.. index], [.. blocks]);
}

static string HexLiteral(IEnumerable<int> numbers) => Literal(numbers.Select(number => $"0x{number:X4}"));

// The numbers as lines of a collection expression, each as full as 120 columns allow.
static string Literal(IEnumerable<string> numbers)
{
    const string Indent = "       ";
    var lines = new List<string>();
    string line = Indent;
    foreach (string number in numbers)
    {
        if (line.Length + number.Length + 2 > Columns)
        {
            lines.Add(line);
            line = Indent;
        }

        line += $" {number},";
    }

    lines.Add(line);
    return string.Join("\n", lines);
}

void Write(string file, string body)
{
    string text = $"""
        // <auto-generated>
        // Written by eng/unicode-tables.cs from the Unicode Character Database {version}. Do not edit.
        // </auto-generated>

        namespace CushtyUI.Text.Unicode;

        {body}
        """.ReplaceLineEndings("\n");
    File.WriteAllText(Path.Combine(Output, file), text);
    Console.WriteLine($"{Output}/{file}: {text.Length:N0} bytes");
}
