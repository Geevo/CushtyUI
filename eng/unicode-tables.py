#!/usr/bin/env python3
"""Writes src/GpuCs.Text.Unicode's tables from the Unicode Character Database.

    tests/corpus/fetch.sh && eng/unicode-tables.py [ucd-dir] [ms-use-dir]

ms-use-dir holds the Universal Shaping Engine's additions to the Indic categories, HarfBuzz's src/ms-use
(native/src/harfbuzz/src/ms-use once native/fetch.sh has run).

The tables are checked in, so a build needs neither the data files nor this script. Run it again when
tests/corpus/pins.sh moves to a new Unicode version; UnicodeTablesTests compares the tables with the files.
"""
import os
import re
import sys

REPO = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
UCD = sys.argv[1] if len(sys.argv) > 1 else os.path.join(REPO, "tests", "corpus", "data", "ucd")
MS_USE = sys.argv[2] if len(sys.argv) > 2 else os.path.join(REPO, "native", "src", "harfbuzz", "src", "ms-use")
OUT = os.path.join(REPO, "src", "GpuCs.Text.Unicode")
CODE_POINTS = 0x110000
# The sizes of block a table may be cut into: each table takes the one that makes it smallest.
BLOCK_SHIFTS = range(6, 11)

# The order of GpuCs.Text.Unicode.BidiClass.
BIDI_CLASSES = ["L", "R", "AL", "EN", "ES", "ET", "AN", "CS", "NSM", "BN", "B", "S", "WS", "ON",
                "LRE", "LRO", "RLE", "RLO", "PDF", "LRI", "RLI", "FSI", "PDI"]
BIDI_LONG_NAMES = {
    "Left_To_Right": "L", "Right_To_Left": "R", "Arabic_Letter": "AL", "European_Number": "EN",
    "European_Separator": "ES", "European_Terminator": "ET", "Arabic_Number": "AN", "Common_Separator": "CS",
    "Nonspacing_Mark": "NSM", "Boundary_Neutral": "BN", "Paragraph_Separator": "B", "Segment_Separator": "S",
    "White_Space": "WS", "Other_Neutral": "ON",
}


def version():
    with open(os.path.join(UCD, "ReadMe.txt"), encoding="utf-8") as readme:
        return re.search(r"Version (\d+\.\d+\.\d+)", readme.read()).group(1)


def parse_range(field):
    first, _, last = field.strip().partition("..")
    return int(first, 16), int(last or first, 16)


def property_file(path, default, long_names=None):
    """A property's value for every code point, from a file of `range ; value` lines. `# @missing:` lines give
    the value of the code points the file doesn't list, later ones over earlier."""
    values = [default] * CODE_POINTS
    listed = []
    with open(os.path.join(UCD, path), encoding="utf-8") as lines:
        for line in lines:
            missing = line.startswith("# @missing:")
            if missing:
                line = line[len("# @missing:"):]
            line = line.split("#")[0].strip()
            if not line:
                continue
            fields = [field.strip() for field in line.split(";")]
            first, last = parse_range(fields[0])
            value = fields[1]
            if long_names:
                value = long_names.get(value, value)
            if missing:
                for code_point in range(first, last + 1):
                    values[code_point] = value
            else:
                listed.append((first, last, value))
    for first, last, value in listed:
        for code_point in range(first, last + 1):
            values[code_point] = value
    return values


def property_set(path, name):
    """The code points a file of `range ; property` lines gives the named property."""
    members = set()
    with open(os.path.join(UCD, path), encoding="utf-8") as lines:
        for line in lines:
            line = line.split("#")[0].strip()
            if not line:
                continue
            fields = [field.strip() for field in line.split(";")]
            if fields[1] == name:
                first, last = parse_range(fields[0])
                members.update(range(first, last + 1))
    return members


def long_names(prefix):
    """A property's value names by abbreviation, as C# names: `lb ; BA ; Break_After` gives BA: BreakAfter."""
    names = {}
    with open(os.path.join(UCD, "PropertyValueAliases.txt"), encoding="utf-8") as lines:
        for line in lines:
            fields = [field.strip() for field in line.split("#")[0].split(";")]
            if len(fields) >= 3 and fields[0] == prefix:
                names[fields[1]] = fields[2].replace("_", "")
    return names


def enum(name, summary, members):
    body = "\n".join(f"    {member}," for member in members)
    return f"""/// <summary>{summary}</summary>
internal enum {name} : byte
{{
{body}
}}
"""


def two_stage(values, shift):
    """Blocks of 1 << shift values, each different block kept once, and the block of each block start."""
    size = 1 << shift
    blocks = {}
    index = []
    data = []
    for start in range(0, CODE_POINTS, size):
        block = tuple(values[start:start + size])
        if block not in blocks:
            blocks[block] = len(blocks)
            data.extend(block)
        index.append(blocks[block])
    return index, data


def smallest_two_stage(values):
    """The two_stage cut of the values whose index and blocks take the fewest bytes, and its shift."""
    best = None
    for shift in BLOCK_SHIFTS:
        index, data = two_stage(values, shift)
        index_bytes = 1 if len(data) >> shift <= 256 else 2
        size = (len(index) * index_bytes) + len(data)
        if best is None or size < best[0]:
            best = (size, shift, index, data)
    return best[1], best[2], best[3]


def literal(numbers, form):
    """The numbers as lines of a collection expression, each as full as 120 columns allow."""
    lines = []
    line = "       "
    for number in numbers:
        item = " " + form(number) + ","
        if len(line) + len(item) > 120:
            lines.append(line)
            line = "       "
        line += item
    lines.append(line)
    return "\n".join(lines)


def table(name, kind, summary, values, names=None):
    """A C# lookup of a property over all code points: `Kind Name(uint codePoint)`. With names, the values are
    names and Kind an enum in their order; without, the values are the bytes themselves."""
    shift, index, data = smallest_two_stage([names.index(value) for value in values] if names else values)
    size = 1 << shift
    index_type = "byte" if len(data) // size <= 256 else "ushort"
    return f"""    /// <summary>{summary}</summary>
    public static {kind} {name}(uint codePoint)
    {{
        if (codePoint >= {CODE_POINTS:#x})
        {{
            return ({kind}){name}Blocks[0];
        }}

        int block = {name}Index[(int)(codePoint >> {shift})];
        return ({kind}){name}Blocks[(block << {shift}) | (int)(codePoint & 0x{size - 1:X})];
    }}

    // {len(index)} blocks of {size} code points, {len(data) // size} of them different.
    private static ReadOnlySpan<{index_type}> {name}Index =>
    [
{literal(index, str)}
    ];

    private static ReadOnlySpan<byte> {name}Blocks =>
    [
{literal(data, str)}
    ];
"""


def brackets():
    rows = []
    with open(os.path.join(UCD, "BidiBrackets.txt"), encoding="utf-8") as lines:
        for line in lines:
            line = line.split("#")[0].strip()
            if line:
                bracket, pair, kind = [field.strip() for field in line.split(";")]
                rows.append((int(bracket, 16), int(pair, 16), kind == "o"))
    rows.sort()
    return f"""    /// <summary>The paired brackets (Bidi_Paired_Bracket), in code point order.</summary>
    internal static ReadOnlySpan<uint> Brackets =>
    [
{literal([row[0] for row in rows], lambda number: f"0x{number:04X}")}
    ];

    /// <summary>Each bracket's other half, in the order of <see cref="Brackets"/>.</summary>
    internal static ReadOnlySpan<uint> BracketPairs =>
    [
{literal([row[1] for row in rows], lambda number: f"0x{number:04X}")}
    ];

    /// <summary>Whether each of <see cref="Brackets"/> opens (1) or closes (0).</summary>
    internal static ReadOnlySpan<byte> BracketOpens =>
    [
{literal([int(row[2]) for row in rows], str)}
    ];
"""


def write(name, body):
    path = os.path.join(OUT, name)
    text = f"""// <auto-generated>
// Written by eng/unicode-tables.py from the Unicode Character Database {version()}. Do not edit.
// </auto-generated>

namespace GpuCs.Text.Unicode;

{body}"""
    with open(path, "w", encoding="utf-8", newline="\n") as out:
        out.write(text)
    print(f"{os.path.relpath(path, REPO)}: {len(text):,} bytes")


# Bits of the line and word breakers' table bytes, above the class.
EAST_ASIAN = 0x40
PICTOGRAPHIC = 0x80

def line_break():
    """Line_Break with rule LB1 applied and the quotation marks split by General_Category, as the rules use
    them; bit 6 for East Asian width F, W or H, bit 7 for an unassigned Extended_Pictographic (LB30b)."""
    # LineBreak.txt's header says unassigned code points of some blocks default to ID or PR. The file lists those
    # it means, and LineBreakTest.txt takes the rest as XX (U+1F8FF, an unassigned pictograph), so the file is
    # taken as it stands.
    classes = property_file("LineBreak.txt", "XX")
    categories = property_file("extracted/DerivedGeneralCategory.txt", "Cn")
    widths = property_file("EastAsianWidth.txt", "N")
    pictographic = property_set("emoji/emoji-data.txt", "Extended_Pictographic")

    names = long_names("lb")
    resolved_away = ["AI", "SG", "XX", "SA", "CJ"]
    order = [abbreviation for abbreviation in sorted(names) if abbreviation not in resolved_away]
    members = [names[abbreviation] for abbreviation in order] + ["QuotationInitial", "QuotationFinal"]
    values = []
    for code_point in range(CODE_POINTS):
        line_class = classes[code_point]
        category = categories[code_point]
        if line_class in ("AI", "SG", "XX"):
            line_class = "AL"
        elif line_class == "SA":
            line_class = "CM" if category in ("Mn", "Mc") else "AL"
        elif line_class == "CJ":
            line_class = "NS"
        value = order.index(line_class)
        if line_class == "QU" and category == "Pi":
            value = len(order)
        elif line_class == "QU" and category == "Pf":
            value = len(order) + 1
        if widths[code_point] in ("F", "W", "H"):
            value |= EAST_ASIAN
        if code_point in pictographic and category == "Cn":
            value |= PICTOGRAPHIC
        values.append(value)
    assert len(members) <= EAST_ASIAN
    summary = ("Line_Break (UAX #14) after rule LB1: ambiguous, surrogate and unknown are Alphabetic, complex context"
               "\n/// a mark or Alphabetic, conditional starters Nonstarter. Quotation is split by General_Category Pi"
               "\n/// and Pf, which rules LB15a to LB19 ask for.")
    write("UnicodeTables.LineBreak.g.cs", f"""{enum("LineBreakClass", summary, members)}
internal static partial class UnicodeTables
{{
    /// <summary>The bits of <see cref="LineBreakData"/> holding the <see cref="LineBreakClass"/>.</summary>
    public const byte LineBreakClassMask = {EAST_ASIAN - 1:#x};

    /// <summary>Set in <see cref="LineBreakData"/> for East_Asian_Width F, W or H.</summary>
    public const byte LineBreakEastAsian = {EAST_ASIAN:#x};

    /// <summary>Set in <see cref="LineBreakData"/> for an unassigned Extended_Pictographic code point.</summary>
    public const byte LineBreakUnassignedPictographic = {PICTOGRAPHIC:#x};

{table("LineBreakData", "byte", "A code point's line breaking class and the two bits above.", values)}}}
""")


def word_break():
    """Word_Break, with bit 7 for Extended_Pictographic (rule WB3c)."""
    classes = property_file("auxiliary/WordBreakProperty.txt", "Other")
    pictographic = property_set("emoji/emoji-data.txt", "Extended_Pictographic")
    members = ["Other"] + sorted(set(classes) - {"Other"})
    values = []
    for code_point in range(CODE_POINTS):
        value = members.index(classes[code_point])
        if code_point in pictographic:
            value |= PICTOGRAPHIC
        values.append(value)
    names = [member.replace("_", "") for member in members]
    write("UnicodeTables.WordBreak.g.cs", f"""{enum("WordBreakClass", "Word_Break (UAX #29).", names)}
internal static partial class UnicodeTables
{{
    /// <summary>The bits of <see cref="WordBreakData"/> holding the <see cref="WordBreakClass"/>.</summary>
    public const byte WordBreakClassMask = {PICTOGRAPHIC - 1:#x};

    /// <summary>Set in <see cref="WordBreakData"/> for an Extended_Pictographic code point.</summary>
    public const byte WordBreakPictographic = {PICTOGRAPHIC:#x};

{table("WordBreakData", "byte", "A code point's word breaking class and the bit above.", values)}}}
""")


# General_Category's abbreviations in the order of .NET's System.Globalization.UnicodeCategory.
CATEGORIES = ["Lu", "Ll", "Lt", "Lm", "Lo", "Mn", "Mc", "Me", "Nd", "Nl", "No", "Zs", "Zl", "Zp", "Cc", "Cf", "Cs",
              "Co", "Pc", "Pd", "Ps", "Pe", "Pi", "Pf", "Po", "Sm", "Sc", "Sk", "So", "Cn"]


def script_codes():
    """Each script's ISO 15924 code by its long name: `sc ; Latn ; Latin` gives Latin: Latn."""
    codes = {}
    with open(os.path.join(UCD, "PropertyValueAliases.txt"), encoding="utf-8") as lines:
        for line in lines:
            fields = [field.strip() for field in line.split("#")[0].split(";")]
            if len(fields) >= 3 and fields[0] == "sc":
                codes[fields[2]] = fields[1]
    return codes


def scripts_and_categories():
    """Script as an index into the scripts' ISO 15924 codes, and General_Category as .NET numbers it."""
    codes = script_codes()
    scripts = property_file("Scripts.txt", "Unknown")
    order = sorted(set(codes.values()))
    script_values = [order.index(codes[script]) for script in scripts]
    assert len(order) <= 256
    tags = [int.from_bytes(code.encode("ascii"), "big") for code in order]
    listed = ", ".join(order)
    categories = property_file("extracted/DerivedGeneralCategory.txt", "Cn")
    write("UnicodeTables.Script.g.cs", f"""internal static partial class UnicodeTables
{{
    /// <summary>
    /// The scripts' ISO 15924 codes as four-letter tags, most significant letter first as OpenType writes them,
    /// in the order <see cref="ScriptIndex"/> counts in.
    /// </summary>
    internal static ReadOnlySpan<uint> ScriptTags =>
    [
{literal(tags, lambda number: f"0x{number:08X}")}
    ];

{table("ScriptIndex", "byte", "A code point's Script, as an index into <see cref=\"ScriptTags\"/>.", script_values)}
{table("Category", "System.Globalization.UnicodeCategory", "A code point's General_Category.", categories,
       CATEGORIES)}}}
""")
    return listed


HANGUL_FIRST = 0xAC00
HANGUL_COUNT = 11172


def unicode_data():
    """Canonical_Combining_Class and the canonical decompositions of UnicodeData.txt, ranges filled in."""
    combining = [0] * CODE_POINTS
    decompositions = {}
    with open(os.path.join(UCD, "UnicodeData.txt"), encoding="utf-8") as lines:
        for line in lines:
            fields = line.split(";")
            code_point = int(fields[0], 16)
            combining[code_point] = int(fields[3])
            mapping = fields[5].strip()
            if mapping and not mapping.startswith("<"):
                decompositions[code_point] = tuple(int(part, 16) for part in mapping.split())
    return combining, decompositions


# HarfBuzz's hb_arabic_joining_type_t: C joins as D does; 7, X, for a character ArabicShaping.txt doesn't list.
JOINING_TYPES = {"U": 0, "L": 1, "R": 2, "D": 3, "C": 3, "ALAPH": 4, "DALATH RISH": 5, "T": 6}
JOINING_UNLISTED = 7


def joining_types():
    """Each code point's joining type as gen-arabic-table.py reads ArabicShaping.txt: the Syriac groups Alaph and
    Dalath Rish over their type, the @missing lines left out."""
    values = [JOINING_UNLISTED] * CODE_POINTS
    with open(os.path.join(UCD, "ArabicShaping.txt"), encoding="utf-8") as lines:
        for line in lines:
            if line.startswith("#"):
                continue
            fields = [field.strip() for field in line.split(";")]
            if len(fields) < 4:
                continue
            group = fields[3].split("#")[0].strip()
            kind = group if group in ("ALAPH", "DALATH RISH") else fields[2]
            values[int(fields[0], 16)] = JOINING_TYPES[kind]
    return values


# HarfBuzz's gen-indic-table.py: the Indic, Khmer and Myanmar shapers' category of each character, numbered as their
# syllable machines number them, and its position in a syllable, as ot_position_t numbers them.
INDIC_CATEGORIES = {
    "X": 0, "C": 1, "V": 2, "N": 3, "H": 4, "ZWNJ": 5, "ZWJ": 6, "M": 7, "SM": 8, "A": 9, "VD": 9,
    "PLACEHOLDER": 10, "DOTTEDCIRCLE": 11, "RS": 12, "MPst": 13, "Repha": 14, "Ra": 15, "CM": 16, "Symbol": 17,
    "CS": 18, "SMPst": 57, "VAbv": 20, "VBlw": 21, "VPre": 22, "VPst": 23, "Robatic": 25, "Xgroup": 26,
    "Ygroup": 27, "IV": 2, "As": 32, "DB": 3, "GB": 10, "MH": 35, "MR": 36, "MW": 37, "MY": 38, "PT": 39,
    "VS": 40, "ML": 41,
}
INDIC_POSITIONS = {
    "START": 0, "RA_TO_BECOME_REPH": 1, "PRE_M": 2, "PRE_C": 3, "BASE_C": 4, "AFTER_MAIN": 5, "ABOVE_C": 6,
    "BEFORE_SUB": 7, "BELOW_C": 8, "AFTER_SUB": 9, "BEFORE_POST": 10, "POST_C": 11, "AFTER_POST": 12, "SMVD": 13,
    "END": 14,
}
INDIC_SINGLES = [0x00A0, 0x25CC]
INDIC_BLOCKS = [
    "Basic Latin", "Latin-1 Supplement", "Devanagari", "Bengali", "Gurmukhi", "Gujarati", "Oriya", "Tamil",
    "Telugu", "Kannada", "Malayalam", "Myanmar", "Khmer", "Vedic Extensions", "General Punctuation",
    "Superscripts and Subscripts", "Devanagari Extended", "Myanmar Extended-B", "Myanmar Extended-A",
    "Myanmar Extended-C",
]
INDIC_CATEGORY_MAP = {
    "Other": "X", "Avagraha": "Symbol", "Bindu": "SM", "Brahmi_Joining_Number": "PLACEHOLDER",
    "Cantillation_Mark": "A", "Consonant": "C", "Consonant_Dead": "C", "Consonant_Final": "CM",
    "Consonant_Head_Letter": "C", "Consonant_Initial_Postfixed": "C", "Consonant_Killer": "M",
    "Consonant_Medial": "CM", "Consonant_Placeholder": "PLACEHOLDER", "Consonant_Preceding_Repha": "Repha",
    "Consonant_Prefixed": "X", "Consonant_Subjoined": "CM", "Consonant_Succeeding_Repha": "CM",
    "Consonant_With_Stacker": "CS", "Gemination_Mark": "SM", "Invisible_Stacker": "H", "Joiner": "ZWJ",
    "Modifying_Letter": "X", "Non_Joiner": "ZWNJ", "Nukta": "N", "Number": "PLACEHOLDER",
    "Number_Joiner": "PLACEHOLDER", "Pure_Killer": "M", "Register_Shifter": "RS", "Syllable_Modifier": "SM",
    "Tone_Letter": "X", "Tone_Mark": "N", "Virama": "H", "Visarga": "SM", "Vowel": "V", "Vowel_Dependent": "M",
    "Vowel_Independent": "V",
}
INDIC_POSITION_MAP = {
    "Not_Applicable": "END", "Left": "PRE_C", "Top": "ABOVE_C", "Bottom": "BELOW_C", "Right": "POST_C",
    "Bottom_And_Right": "POST_C", "Left_And_Right": "POST_C", "Top_And_Bottom": "BELOW_C",
    "Top_And_Bottom_And_Left": "BELOW_C", "Top_And_Bottom_And_Right": "POST_C", "Top_And_Left": "ABOVE_C",
    "Top_And_Left_And_Right": "POST_C", "Top_And_Right": "POST_C", "Overstruck": "AFTER_MAIN",
    "Visual_order_left": "PRE_M",
}


def indic_category_overrides():
    overrides = {code_point: "VS" for code_point in range(0xFE00, 0xFE10)}
    groups = [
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
    ]
    for category, code_points in groups:
        for code_point in code_points:
            overrides[code_point] = category
    return overrides


def indic_matra_position(code_point, position, block):
    """Where a matra goes in a syllable of its script, as gen-indic-table.py's matra_pos_* place it."""
    if position == "PRE_C":
        return "PRE_M"
    if position == "POST_C":
        right = {"Devanagari": "AFTER_SUB", "Bengali": "AFTER_POST", "Gurmukhi": "AFTER_POST",
                 "Gujarati": "AFTER_POST", "Oriya": "AFTER_POST", "Tamil": "AFTER_POST", "Malayalam": "AFTER_POST",
                 "Telugu": "BEFORE_SUB" if code_point <= 0x0C42 else "AFTER_SUB",
                 "Kannada": "BEFORE_SUB" if code_point < 0x0CC3 or code_point > 0x0CD6 else "AFTER_SUB"}
        return right.get(block, "AFTER_SUB")
    if position == "ABOVE_C":
        top = {"Devanagari": "AFTER_SUB", "Gurmukhi": "AFTER_POST", "Gujarati": "AFTER_SUB", "Oriya": "AFTER_MAIN",
               "Tamil": "AFTER_SUB", "Telugu": "BEFORE_SUB", "Kannada": "BEFORE_SUB"}
        return top.get(block, "AFTER_SUB")
    if position == "BELOW_C":
        bottom = {"Devanagari": "AFTER_SUB", "Bengali": "AFTER_SUB", "Gurmukhi": "AFTER_POST",
                  "Gujarati": "AFTER_POST", "Oriya": "AFTER_SUB", "Tamil": "AFTER_POST", "Telugu": "BEFORE_SUB",
                  "Kannada": "BEFORE_SUB", "Malayalam": "AFTER_POST"}
        return bottom.get(block, "AFTER_SUB")
    raise ValueError(f"no matra position {position} for {code_point:04X}")


def explicit_values(path, field=1):
    """The values a file of `range ; value` lines lists, by code point, the unlisted left out; the field gives
    which column the value is in. A relative path is in the UCD."""
    values = {}
    with open(os.path.join(UCD, path), encoding="utf-8") as lines:
        for line in lines:
            line = line.split("#")[0].strip()
            if not line:
                continue
            fields = [field.strip() for field in line.split(";")]
            first, last = parse_range(fields[0])
            for code_point in range(first, last + 1):
                values[code_point] = fields[field]
    return values


def indic_categories():
    """Each code point's category and position for the Indic, Khmer and Myanmar shapers, as gen-indic-table.py
    works them out; X and END for a character outside their blocks."""
    syllabic = explicit_values("IndicSyllabicCategory.txt")
    positional = explicit_values("IndicPositionalCategory.txt")
    blocks = explicit_values("Blocks.txt")
    combined = {}
    for code_point in set(syllabic) | set(positional):
        block = blocks.get(code_point, "No_Block")
        if code_point in INDIC_SINGLES or block in INDIC_BLOCKS:
            combined[code_point] = (syllabic.get(code_point, "Other"),
                                    positional.get(code_point, "Not_Applicable"), block)
    data = {}
    for code_point, (category, position, block) in combined.items():
        category = INDIC_CATEGORY_MAP[category]
        if category == "SM" and position == "Not_Applicable":
            category = "SMPst"
        data[code_point] = (category, INDIC_POSITION_MAP[position], block)
    for code_point, category in indic_category_overrides().items():
        _, position, _ = data.get(code_point, ("X", "END", "No_Block"))
        data[code_point] = (category, position, blocks.get(code_point, "No_Block"))
    categories = [INDIC_CATEGORIES["X"]] * CODE_POINTS
    positions = [INDIC_POSITIONS["END"]] * CODE_POINTS
    for code_point, (category, position, block) in data.items():
        if category not in ("CM", "SM", "RS", "H", "M", "MPst"):
            position = "END"
        if category in ("C", "CS", "Ra", "CM", "V", "PLACEHOLDER", "DOTTEDCIRCLE"):
            position = "BASE_C"
        elif category in ("M", "MPst"):
            if block.startswith("Khmer") or block.startswith("Myanmar"):
                category = {"PRE_C": "VPre", "ABOVE_C": "VAbv", "BELOW_C": "VBlw", "POST_C": "VPst"}[position]
            else:
                position = indic_matra_position(code_point, position, block)
        elif category in ("SM", "SMPst", "VD", "A", "Symbol"):
            position = "SMVD"
        categories[code_point] = INDIC_CATEGORIES[category]
        positions[code_point] = INDIC_POSITIONS[position]
    positions[0x0A51] = INDIC_POSITIONS["BELOW_C"]
    positions[0x0B01] = INDIC_POSITIONS["BEFORE_SUB"]
    return categories, positions


# The Universal Shaping Engine's categories, numbered as HarfBuzz's hb-ot-shaper-use-machine.hh numbers them.
USE_CATEGORIES = {
    "O": 0, "B": 1, "N": 4, "GB": 5, "CGJ": 6, "SUB": 11, "H": 12, "HN": 13, "ZWNJ": 14, "WJ": 16, "R": 18,
    "VPre": 22, "VMPre": 23, "FAbv": 24, "FBlw": 25, "FPst": 26, "MAbv": 27, "MBlw": 28, "MPst": 29, "MPre": 30,
    "CMAbv": 31, "CMBlw": 32, "VAbv": 33, "VBlw": 34, "VPst": 35, "VMAbv": 37, "VMBlw": 38, "VMPst": 39,
    "SMAbv": 41, "SMBlw": 42, "CS": 43, "IS": 44, "FMAbv": 45, "FMBlw": 46, "FMPst": 47, "Sk": 48, "G": 49,
    "J": 50, "SB": 51, "SE": 52, "HVM": 53, "HM": 54, "HR": 55, "RK": 56,
}

# Where each category with positions goes by the Indic_Positional_Category, as gen-use-table.py's use_positions.
USE_POSITIONS = {
    "F": {"Abv": ["Top"], "Blw": ["Bottom"], "Pst": ["Right"]},
    "M": {"Abv": ["Top"], "Blw": ["Bottom", "Bottom_And_Left", "Bottom_And_Right"], "Pst": ["Right"],
          "Pre": ["Left", "Top_And_Bottom_And_Left"]},
    "CM": {"Abv": ["Top"], "Blw": ["Bottom", "Overstruck"]},
    "V": {"Abv": ["Top", "Top_And_Bottom", "Top_And_Bottom_And_Right", "Top_And_Right"],
          "Blw": ["Bottom", "Overstruck", "Bottom_And_Right"], "Pst": ["Right"],
          "Pre": ["Left", "Top_And_Left", "Top_And_Left_And_Right", "Left_And_Right"]},
    "VM": {"Abv": ["Top"], "Blw": ["Bottom", "Overstruck"], "Pst": ["Right"], "Pre": ["Left"]},
    "SM": {"Abv": ["Top"], "Blw": ["Bottom"]},
    "FM": {"Abv": ["Top"], "Blw": ["Bottom"], "Pst": ["Not_Applicable"]},
}

USE_DISABLED_SCRIPTS = {"Arabic", "Lao", "Samaritan", "Syriac", "Thai"}


def use_category(code_point, syllabic, general, ignorable, joining):
    """gen-use-table.py's map_to_use: the one category whose test a character passes, before its position."""
    isc = syllabic
    is_base = (isc in ("Number", "Consonant", "Consonant_Head_Letter", "Tone_Letter", "Vowel_Independent")
               or (joining in ("jt_C", "jt_D", "jt_L", "jt_R") and isc != "Joiner")
               or (general == "Lo" and isc in ("Avagraha", "Bindu", "Consonant_Final", "Consonant_Medial",
                                               "Consonant_Subjoined", "Vowel", "Vowel_Dependent")))
    is_base_other = isc == "Consonant_Placeholder" or code_point in (0x2015, 0x2022, 0x25FB, 0x25FC, 0x25FD, 0x25FE)
    is_cgj = isc == "Joiner" or (bool(ignorable) and general in ("Mc", "Me", "Mn"))
    is_sym_mod = isc == "Symbol_Modifier"
    is_sakot = code_point == 0x1A60
    is_word_joiner = ((bool(ignorable) and code_point not in (0x115F, 0x1160, 0x3164, 0xFFA0, 0x1BCA0, 0x1BCA1,
                                                               0x1BCA2, 0x1BCA3)
                       and isc == "Other" and not is_cgj) or general == "Cn")
    tests = {
        "B": is_base,
        "N": isc == "Brahmi_Joining_Number",
        "GB": is_base_other,
        "CGJ": is_cgj,
        "F": (isc == "Consonant_Final" and general != "Lo") or isc == "Consonant_Succeeding_Repha",
        "FM": isc == "Syllable_Modifier",
        "M": (isc == "Consonant_Medial" and general != "Lo") or isc == "Consonant_Initial_Postfixed",
        "CM": isc in ("Nukta", "Gemination_Mark", "Consonant_Killer"),
        "SUB": isc == "Consonant_Subjoined" and general != "Lo",
        "CS": isc == "Consonant_With_Stacker",
        "H": isc == "Virama" and code_point != 0x0DCA,
        "HVM": code_point == 0x0DCA,
        "HN": isc == "Number_Joiner",
        "IS": isc == "Invisible_Stacker" and not is_sakot,
        "G": isc == "Hieroglyph",
        "HM": isc == "Hieroglyph_Modifier",
        "HR": isc == "Hieroglyph_Mirror",
        "J": isc == "Hieroglyph_Joiner",
        "SB": isc in ("Hieroglyph_Mark_Begin", "Hieroglyph_Segment_Begin"),
        "SE": isc in ("Hieroglyph_Mark_End", "Hieroglyph_Segment_End"),
        "ZWNJ": isc == "Non_Joiner",
        "O": ((general == "Po" or isc in ("Consonant_Dead", "Joiner", "Modifying_Letter", "Other"))
              and not is_base and not is_base_other and not is_cgj and not is_sym_mod and not is_word_joiner),
        "RK": isc == "Reordering_Killer",
        "R": isc in ("Consonant_Preceding_Repha", "Consonant_Prefixed"),
        "Sk": is_sakot,
        "SM": is_sym_mod,
        "V": isc == "Pure_Killer" or (general != "Lo" and isc in ("Vowel", "Vowel_Dependent")),
        "VM": (isc in ("Tone_Mark", "Cantillation_Mark", "Register_Shifter", "Visarga")
               or (general != "Lo" and isc == "Bindu")),
        "WJ": is_word_joiner,
    }
    passed = [name for name, test in tests.items() if test]
    assert len(passed) == 1, (hex(code_point), passed)
    return passed[0]


def use_categories():
    """Each code point's Universal Shaping Engine category as gen-use-table.py works it out from the Indic
    categories with Microsoft's additions, the joining types, Default_Ignorable_Code_Point and the general
    category; O for a character none of those files lists and for the scripts with shapers of their own."""
    syllabic = explicit_values("IndicSyllabicCategory.txt")
    positional = explicit_values("IndicPositionalCategory.txt")
    joining = {code_point: "jt_" + value for code_point, value in explicit_values("ArabicShaping.txt", 2).items()}
    ignorable = property_set("DerivedCoreProperties.txt", "Default_Ignorable_Code_Point")
    for code_point, value in explicit_values(os.path.join(MS_USE, "IndicSyllabicCategory-Additional.txt")).items():
        syllabic[code_point] = "Syllable_Modifier" if value == "Consonant_Final_Modifier" else value
    for code_point, value in explicit_values(os.path.join(MS_USE, "IndicPositionalCategory-Additional.txt")).items():
        positional[code_point] = "Not_Applicable" if value == "NA" else value
    general = {}
    with open(os.path.join(UCD, "UnicodeData.txt"), encoding="utf-8") as lines:
        for line in lines:
            fields = line.split(";")
            general[int(fields[0], 16)] = fields[2]
    scripts = explicit_values("Scripts.txt")
    categories = [USE_CATEGORIES["O"]] * CODE_POINTS
    for code_point in set(syllabic) | set(positional) | set(joining) | ignorable:
        if scripts.get(code_point, "Unknown") in USE_DISABLED_SCRIPTS:
            continue
        isc = syllabic.get(code_point, "Other")
        if 0x1CE2 <= code_point <= 0x1CE8:
            isc = "Cantillation_Mark"
        if 0x0F18 <= code_point <= 0x0F19 or 0x0F3E <= code_point <= 0x0F3F:
            isc = "Vowel_Dependent"
        if code_point == 0x1CED:
            isc = "Tone_Mark"
        category = use_category(code_point, isc, general.get(code_point, "Cn"),
                                code_point in ignorable, joining.get(code_point, "jt_X"))
        position = positional.get(code_point, "Not_Applicable")
        if code_point in (0x11302, 0x11303, 0x114C1):
            position = "Top"
        places = USE_POSITIONS.get(category)
        if places:
            matches = [place for place, members in places.items() if position in members]
            assert len(matches) == 1, (hex(code_point), category, position)
            category += matches[0]
        categories[code_point] = USE_CATEGORIES[category]
    return categories


def shaping():
    """What a shaper asks of a character beyond its script and category, as HarfBuzz's gen-ucd-table.py takes it:
    the combining class, the mirrored character and the canonical one- and two-character decompositions, Hangul
    syllables left to arithmetic, with the pairs that compose back (neither excluded nor a non-starter)."""
    combining, decompositions = unicode_data()
    syllables = [code_point for code_point in decompositions
                  if HANGUL_FIRST <= code_point < HANGUL_FIRST + HANGUL_COUNT]
    for code_point in syllables:
        del decompositions[code_point]
    assert all(len(parts) in (1, 2) for parts in decompositions.values())
    excluded = property_set("DerivedNormalizationProps.txt", "Full_Composition_Exclusion")
    mirrors = []
    with open(os.path.join(UCD, "BidiMirroring.txt"), encoding="utf-8") as lines:
        for line in lines:
            line = line.split("#")[0].strip()
            if line:
                code_point, mirror = [int(field.strip(), 16) for field in line.split(";")]
                mirrors.append((code_point, mirror))
    mirrors.sort()
    decomposed = sorted(decompositions)
    compositions = sorted(
        ((parts[0] << 21) | parts[1], code_point) for code_point, parts in decompositions.items()
        if len(parts) == 2 and code_point not in excluded and combining[code_point] == 0)
    indic_category, indic_position = indic_categories()
    hex_form = lambda number: f"0x{number:04X}"
    write("UnicodeTables.Shaping.g.cs", f"""internal static partial class UnicodeTables
{{
{table("CombiningClassOf", "byte", "A code point's Canonical_Combining_Class.", combining)}
{table("JoiningTypeOf", "byte", "A code point's joining type for the Arabic shaper, 7 where none is listed.",
       joining_types())}
{table("IndicCategoryOf", "byte", "A code point's category for the Indic, Khmer and Myanmar shapers.",
       indic_category)}
{table("IndicPositionOf", "byte", "A code point's position in a syllable for the Indic shaper.", indic_position)}
{table("UseCategoryOf", "byte", "A code point's category for the Universal Shaping Engine.", use_categories())}
    /// <summary>The characters with a Bidi_Mirroring_Glyph, in code point order.</summary>
    internal static ReadOnlySpan<uint> Mirrored =>
    [
{literal([row[0] for row in mirrors], hex_form)}
    ];

    /// <summary>Each mirrored character's Bidi_Mirroring_Glyph, in the order of <see cref="Mirrored"/>.</summary>
    internal static ReadOnlySpan<uint> MirrorGlyphs =>
    [
{literal([row[1] for row in mirrors], hex_form)}
    ];

    /// <summary>The characters with a canonical decomposition, Hangul syllables apart, in code point order.</summary>
    internal static ReadOnlySpan<uint> Decomposed =>
    [
{literal(decomposed, hex_form)}
    ];

    /// <summary>The first character each of <see cref="Decomposed"/> decomposes to.</summary>
    internal static ReadOnlySpan<uint> DecompositionFirsts =>
    [
{literal([decompositions[code_point][0] for code_point in decomposed], hex_form)}
    ];

    /// <summary>The second character each of <see cref="Decomposed"/> decomposes to, or 0 for one alone.</summary>
    internal static ReadOnlySpan<uint> DecompositionSeconds =>
    [
{literal([(decompositions[code_point] + (0,))[1] for code_point in decomposed], hex_form)}
    ];

    /// <summary>The pairs that compose, the first character shifted 21 bits over the second, in order.</summary>
    internal static ReadOnlySpan<ulong> ComposedPairs =>
    [
{literal([row[0] for row in compositions], lambda number: f"0x{number:X}")}
    ];

    /// <summary>What each of <see cref="ComposedPairs"/> composes to.</summary>
    internal static ReadOnlySpan<uint> Compositions =>
    [
{literal([row[1] for row in compositions], hex_form)}
    ];
}}
""")


def main():
    shaping()
    scripts_and_categories()
    line_break()
    word_break()
    bidi = property_file("extracted/DerivedBidiClass.txt", "L", BIDI_LONG_NAMES)
    write("UnicodeTables.Bidi.g.cs", f"""internal static partial class UnicodeTables
{{
    /// <summary>The Unicode version the tables were written from.</summary>
    public const string Version = "{version()}";

{table("BidiClassOf", "BidiClass", "A code point's Bidi_Class.", bidi, BIDI_CLASSES)}
{brackets()}}}
""")


if __name__ == "__main__":
    main()
