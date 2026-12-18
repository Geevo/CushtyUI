#!/usr/bin/env python3
# Writes src/GpuCs.Text.Fonts/Hinting/AutoHinterTables.g.cs from FreeType's auto-hinter sources:
# the blue strings and stringsets (afblue.c, afblue.h), the scripts (afscript.h) with their character
# ranges (afranges.c), the styles (afstyles.h) and the adjustment database (afadjust.c). The build's
# options are applied: AF_CONFIG_OPTION_CJK and AF_CONFIG_OPTION_INDIC on, AF_CONFIG_OPTION_CJK_BLUE_HANI_VERT
# and FT_CONFIG_OPTION_USE_HARFBUZZ off.
#
#   python3 eng/autofit-tables.py native/src/freetype/src/autofit src/GpuCs.Text.Fonts/Hinting/AutoHinterTables.g.cs

import re
import sys

DEFINED = {"AF_CONFIG_OPTION_CJK", "AF_CONFIG_OPTION_INDIC"}


def preprocess(text):
    """Keeps the lines a C preprocessor with DEFINED set would keep (#if 0 is false)."""
    out = []
    stack = []
    for line in text.splitlines():
        stripped = line.strip()
        directive = re.match(r"#\s*(ifdef|ifndef|if|else|endif|elif)\b\s*(.*)", stripped)
        if directive:
            kind, arg = directive.group(1), directive.group(2).split("/*")[0].strip()
            if kind == "ifdef":
                stack.append(arg in DEFINED)
            elif kind == "ifndef":
                stack.append(arg not in DEFINED)
            elif kind == "if":
                stack.append(arg != "0")
            elif kind == "else":
                stack[-1] = not stack[-1]
            elif kind == "endif":
                if stack:
                    stack.pop()
            continue
        if all(stack):
            out.append(line)
    return "\n".join(out)


def strip_comments(text):
    return re.sub(r"/\*.*?\*/", "", text, flags=re.S)


def c_bytes(literal_body):
    """The bytes of a C string literal's body."""
    result = bytearray()
    i = 0
    while i < len(literal_body):
        ch = literal_body[i]
        if ch == "\\":
            nxt = literal_body[i + 1]
            if nxt == "x":
                match = re.match(r"[0-9A-Fa-f]{1,2}", literal_body[i + 2:])
                result.append(int(match.group(0), 16))
                i += 2 + len(match.group(0))
                continue
            simple = {"0": 0, "n": 10, "t": 9, "\\": 92, "'": 39, '"': 34}
            result.append(simple[nxt])
            i += 2
            continue
        result.extend(ch.encode("utf-8"))
        i += 1
    return bytes(result)


def blue_strings(folder):
    body = preprocess(open(f"{folder}/afblue.c", encoding="utf-8").read())
    strings_part = body.split("af_blue_strings[] =", 1)[1].split("};", 1)[0]
    strings_part = strip_comments(strings_part)
    chars = re.findall(r"'((?:\\.|[^'\\])+)'", strings_part)
    data = b"".join(c_bytes(ch) for ch in chars)
    header = preprocess(open(f"{folder}/afblue.h", encoding="utf-8").read())
    enum_part = header.split("typedef enum  AF_Blue_String_", 1)[1].split("} AF_Blue_String;", 1)[0]
    names = re.findall(r"\b(AF_BLUE_STRING_[A-Z0-9_]+)\s*=", enum_part)
    explicit = dict(re.findall(r"\b(AF_BLUE_STRING_[A-Z0-9_]+)\s*=\s*(\d+)\s*,", enum_part))
    offsets = {}
    start = 0
    for name in names:
        offsets[name] = start
        start = data.index(0, start) + 1
    for name, value in explicit.items():
        assert offsets[name] == int(value), (name, offsets[name], value)
    offsets["AF_BLUE_STRING_MAX"] = len(data)
    sets_part = body.split("af_blue_stringsets[] =", 1)[1].split("};", 1)[0]
    sets_part = strip_comments(sets_part)
    entries = re.findall(r"\{\s*(AF_BLUE_STRING_[A-Z0-9_]+)\s*,\s*([^}]*)\}", sets_part)
    properties = dict(re.findall(r"#define (AF_BLUE_PROPERTY_[A-Z_]+)\s+\(\s*1U\s*<<\s*(\d)\s*\)", header))
    properties = {name: 1 << int(shift) for name, shift in properties.items()}
    properties["AF_BLUE_PROPERTY_CJK_RIGHT"] = properties["AF_BLUE_PROPERTY_CJK_TOP"]
    pairs = []
    for name, props in entries:
        value = 0
        for part in props.split("|"):
            part = part.strip()
            if part and part != "0":
                value |= properties[part]
        pairs.append((offsets[name], value))
    set_enum = header.split("typedef enum  AF_Blue_Stringset_", 1)[1].split("} AF_Blue_Stringset;", 1)[0]
    set_names = re.findall(r"\b(AF_BLUE_STRINGSET_[A-Z0-9_]+)\s*=", set_enum)
    set_explicit = dict(re.findall(r"\b(AF_BLUE_STRINGSET_[A-Z0-9_]+)\s*=\s*(\d+)\s*,", set_enum))
    set_offsets = {}
    index = 0
    for name in set_names:
        set_offsets[name] = index
        while pairs[index][0] != offsets["AF_BLUE_STRING_MAX"]:
            index += 1
        index += 1
    for name, value in set_explicit.items():
        assert set_offsets[name] == int(value), (name, set_offsets[name], value)
    return data, pairs, set_offsets


def scripts(folder):
    text = preprocess(open(f"{folder}/afscript.h", encoding="utf-8").read())
    text = strip_comments(text)
    found = re.findall(
        r"SCRIPT\(\s*(\w+)\s*,\s*(\w+)\s*,\s*\"[^\"]*\"\s*,\s*\w+\s*,\s*(HINTING_\w+)\s*,\s*((?:\"(?:\\.|[^\"\\])*\"\s*)+)\)",
        text)
    result = []
    for lower, upper, direction, literal in found:
        parts = re.findall(r"\"((?:\\.|[^\"\\])*)\"", literal)
        standard = b"".join(c_bytes(part) for part in parts)
        result.append((lower, upper, direction == "HINTING_TOP_TO_BOTTOM", standard))
    return result


def ranges(folder):
    text = strip_comments(preprocess(open(f"{folder}/afranges.c", encoding="utf-8").read()))
    tables = {}
    for name, body in re.findall(r"af_(\w+)_uniranges\[\]\s*=\s*\{(.*?)\};", text, flags=re.S):
        pairs = re.findall(r"AF_UNIRANGE_REC\(\s*(\w+)\s*,\s*(\w+)\s*\)", body)
        tables[name] = [(int(first, 0), int(last, 0)) for first, last in pairs]
    return tables


def calls(text, names):
    """Each call to one of names, with its arguments split at top-level commas."""
    kept = []
    in_define = False
    for line in text.splitlines():
        if line.lstrip().startswith("#define") or line.lstrip().startswith("#undef"):
            in_define = line.rstrip().endswith("\\")
            continue
        if in_define:
            in_define = line.rstrip().endswith("\\")
            continue
        kept.append(line)
    text = "\n".join(kept)
    pattern = re.compile(r"\b(" + "|".join(names) + r")\s*\(")
    position = 0
    while True:
        match = pattern.search(text, position)
        if not match:
            return
        depth = 1
        index = match.end()
        args = []
        current = ""
        in_string = False
        while depth:
            ch = text[index]
            if in_string:
                current += ch
                if ch == "\\":
                    current += text[index + 1]
                    index += 1
                elif ch == '"':
                    in_string = False
            elif ch == '"':
                in_string = True
                current += ch
            elif ch == "(":
                depth += 1
                current += ch
            elif ch == ")":
                depth -= 1
                if depth:
                    current += ch
            elif ch == "," and depth == 1:
                args.append(current.strip())
                current = ""
            else:
                current += ch
            index += 1
        args.append(current.strip())
        yield match.group(1), args
        position = index


def styles(folder):
    text = strip_comments(preprocess(open(f"{folder}/afstyles.h", encoding="utf-8").read()))
    result = []
    meta = "c2cp c2sc ordn pcap sinf smcp subs sups titl dflt".split()
    for kind, parts in calls(text, ["META_STYLE_LATIN", "STYLE_DEFAULT_INDIC", "STYLE"]):
        if kind == "META_STYLE_LATIN":
            upper = parts[1]
            for feature in meta:
                coverage = "DEFAULT" if feature == "dflt" else feature.upper()
                result.append((f"{parts[0]}_{feature}", "LATIN", upper, upper, coverage))
        elif kind == "STYLE_DEFAULT_INDIC":
            result.append((f"{parts[0]}_dflt", "INDIC", parts[1], None, "DEFAULT"))
        else:
            system = parts[3].replace("AF_WRITING_SYSTEM_", "")
            script = parts[4].replace("AF_SCRIPT_", "")
            stringset = parts[5].replace("AF_BLUE_STRINGSET_", "")
            coverage = parts[6].replace("AF_COVERAGE_", "")
            result.append((parts[0], system, script, stringset, coverage))
    return result


def adjustments(folder):
    text = preprocess(open(f"{folder}/afadjust.c", encoding="utf-8").read())
    body = text.split("adjustment_database[] =", 1)[1].split("};", 1)[0]
    body = strip_comments(body)
    header = open(f"{folder}/afadjust.h", encoding="utf-8").read()
    flags = {name: int(value, 0) for name, value in
             re.findall(r"#define\s+(AF_(?:ADJUST|IGNORE)_\w+)\s+(0x[0-9A-Fa-f]+|\d+)", header)}
    result = []
    for codepoint, value in re.findall(r"\{\s*(0x[0-9A-Fa-f]+|\d+)\s*,\s*([^}]*)\}", body):
        total = 0
        for part in value.split("|"):
            total |= flags[part.strip()]
        result.append((int(codepoint, 0), total))
    return result


def byte_rows(data, indent="        "):
    lines = []
    for start in range(0, len(data), 16):
        chunk = data[start:start + 16]
        lines.append(indent + ", ".join(f"0x{b:02X}" for b in chunk) + ",")
    return lines


def main():
    folder, output = sys.argv[1], sys.argv[2]
    data, pairs, set_offsets = blue_strings(folder)
    script_list = scripts(folder)
    range_tables = ranges(folder)
    style_list = styles(folder)
    adjust = adjustments(folder)
    script_index = {upper: i for i, (_, upper, _, _) in enumerate(script_list)}
    systems = {"DUMMY": 0, "LATIN": 1, "CJK": 2, "INDIC": 3}
    coverages = ["PETITE_CAPITALS_FROM_CAPITALS", "SMALL_CAPITALS_FROM_CAPITALS", "ORDINALS", "PETITE_CAPITALS",
                 "SCIENTIFIC_INFERIORS", "SMALL_CAPITALS", "SUBSCRIPT", "SUPERSCRIPT", "TITLING", "DEFAULT"]
    coverage_names = {name: name for name in coverages}
    coverage_names.update({"C2CP": "PETITE_CAPITALS_FROM_CAPITALS", "C2SC": "SMALL_CAPITALS_FROM_CAPITALS",
                           "ORDN": "ORDINALS", "PCAP": "PETITE_CAPITALS", "SINF": "SCIENTIFIC_INFERIORS",
                           "SMCP": "SMALL_CAPITALS", "SUBS": "SUBSCRIPT", "SUPS": "SUPERSCRIPT", "TITL": "TITLING"})
    out = []
    out.append("// <auto-generated>")
    out.append("// Written by eng/autofit-tables.py from FreeType 2.14.3's src/autofit/afblue.c, afblue.h, afscript.h,")
    out.append("// afranges.c, afstyles.h and afadjust.c (FreeType License; David Turner, Robert Wilhelm and Werner")
    out.append("// Lemberg). Do not edit.")
    out.append("// </auto-generated>")
    out.append("")
    out.append("namespace GpuCs.Text.Fonts;")
    out.append("")
    out.append("internal static partial class AutoHinterTables")
    out.append("{")
    out.append("    /// <summary>The blue strings, each ended by a 0: af_blue_strings.</summary>")
    out.append("    public static ReadOnlySpan<byte> BlueStrings =>")
    out.append("    [")
    out.extend(byte_rows(data))
    out.append("    ];")
    out.append("")
    out.append(f"    /// <summary>AF_BLUE_STRING_MAX, the offset that ends a stringset.</summary>")
    out.append(f"    public const int BlueStringEnd = {len(data)};")
    out.append("")
    out.append("    /// <summary>af_blue_stringsets: an offset into BlueStrings and its properties, a set ended by")
    out.append("    /// BlueStringEnd.</summary>")
    out.append("    public static ReadOnlySpan<int> BlueStringsets =>")
    out.append("    [")
    for offset, value in pairs:
        out.append(f"        {offset}, {value},")
    out.append("    ];")
    out.append("")
    out.append("    /// <summary>Each script's standard characters, joined, each ended by a 0.</summary>")
    out.append("    public static ReadOnlySpan<byte> StandardCharacters =>")
    out.append("    [")
    standard_offsets = []
    standard_data = bytearray()
    for _, _, _, standard in script_list:
        standard_offsets.append(len(standard_data))
        standard_data.extend(standard + b"\0")
    out.extend(byte_rows(bytes(standard_data)))
    out.append("    ];")
    out.append("")
    all_ranges = []
    range_starts = []
    for lower, _, _, _ in script_list:
        start = len(all_ranges)
        all_ranges.extend(range_tables[lower])
        base_end = len(all_ranges)
        all_ranges.extend(range_tables[f"{lower}_nonbase"])
        range_starts.append((start, base_end))
    out.append("    /// <summary>Each script's character ranges then its nonbase ranges, first and last, each list")
    out.append("    /// ended by a range from 0 (af_xxxx_uniranges, af_xxxx_nonbase_uniranges).</summary>")
    out.append("    public static ReadOnlySpan<uint> ScriptRanges =>")
    out.append("    [")
    for first, last in all_ranges:
        out.append(f"        0x{first:X}, 0x{last:X},")
    out.append("    ];")
    out.append("")
    out.append("    /// <summary>The scripts in afscript.h's order: the offset of its ranges and nonbase ranges")
    out.append("    /// (in pairs), whether it hints top to bottom, and its standard characters' offset.</summary>")
    out.append("    public static readonly AutoHinterScript[] Scripts =")
    out.append("    [")
    for i, (lower, upper, top_down, _) in enumerate(script_list):
        start, nonbase = range_starts[i]
        flag = "true" if top_down else "false"
        out.append(f"        new(\"{lower}\", {start * 2}, {nonbase * 2}, {flag}, {standard_offsets[i]}),")
    out.append("    ];")
    out.append("")
    out.append("    /// <summary>The styles in afstyles.h's order: name, writing system, script, blue stringset")
    out.append("    /// (an index into BlueStringsets' pairs) and coverage.</summary>")
    out.append("    public static readonly AutoHinterStyle[] Styles =")
    out.append("    [")
    for name, system, script, stringset, coverage in style_list:
        set_index = set_offsets[f"AF_BLUE_STRINGSET_{stringset}"] if stringset else 0
        cov = coverage_names[coverage]
        is_default = "true" if cov == "DEFAULT" else "false"
        out.append(f"        new(\"{name}\", WritingSystem.{system.capitalize()}, {script_index[script]}, {set_index}, "
                   f"{is_default}),")
    out.append("    ];")
    out.append("")
    for name in ("NONE_DFLT", "HANI_DFLT", "LATN_DFLT"):
        index = [s[0].upper() for s in style_list].index(name)
        pascal = "".join(part.capitalize() for part in name.split("_"))
        out.append(f"    public const int Style{pascal} = {index};")
    out.append("")
    out.append("    /// <summary>afadjust.c's adjustment_database in its own order, which is not quite sorted:")
    out.append("    /// a code point and its flags.</summary>")
    out.append("    public static ReadOnlySpan<uint> Adjustments =>")
    out.append("    [")
    for codepoint, flags in adjust:
        out.append(f"        0x{codepoint:X}, 0x{flags:X},")
    out.append("    ];")
    out.append("}")
    with open(output, "w", encoding="utf-8", newline="\n") as handle:
        handle.write("\n".join(out) + "\n")
    print(f"{len(data)} blue string bytes, {len(pairs)} stringset entries, {len(script_list)} scripts, "
          f"{len(style_list)} styles, {len(adjust)} adjustments")


main()
