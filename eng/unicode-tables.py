#!/usr/bin/env python3
"""Writes src/GpuCs.Text.Unicode's tables from the Unicode Character Database.

    tests/corpus/fetch.sh && eng/unicode-tables.py [ucd-dir]

The tables are checked in, so a build needs neither the data files nor this script. Run it again when
tests/corpus/pins.sh moves to a new Unicode version; UnicodeTablesTests compares the tables with the files.
"""
import os
import re
import sys

REPO = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
UCD = sys.argv[1] if len(sys.argv) > 1 else os.path.join(REPO, "tests", "corpus", "data", "ucd")
OUT = os.path.join(REPO, "src", "GpuCs.Text.Unicode")
CODE_POINTS = 0x110000
BLOCK = 256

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


def two_stage(values):
    """Blocks of 256 values, each different block kept once, and the block of each of the 4,352 block starts."""
    blocks = {}
    index = []
    data = []
    for start in range(0, CODE_POINTS, BLOCK):
        block = tuple(values[start:start + BLOCK])
        if block not in blocks:
            blocks[block] = len(blocks)
            data.extend(block)
        index.append(blocks[block])
    return index, data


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
    index, data = two_stage([names.index(value) for value in values] if names else values)
    index_type = "byte" if len(data) // BLOCK <= 256 else "ushort"
    return f"""    /// <summary>{summary}</summary>
    public static {kind} {name}(uint codePoint)
    {{
        if (codePoint >= {CODE_POINTS:#x})
        {{
            return ({kind}){name}Blocks[0];
        }}

        int block = {name}Index[(int)(codePoint >> 8)];
        return ({kind}){name}Blocks[(block << 8) | (int)(codePoint & 0xFF)];
    }}

    // {len(index)} blocks of 256 code points, {len(data) // BLOCK} of them different.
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
    hex_form = lambda number: f"0x{number:04X}"
    write("UnicodeTables.Shaping.g.cs", f"""internal static partial class UnicodeTables
{{
{table("CombiningClassOf", "byte", "A code point's Canonical_Combining_Class.", combining)}
{table("JoiningTypeOf", "byte", "A code point's joining type for the Arabic shaper, 7 where none is listed.",
       joining_types())}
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
