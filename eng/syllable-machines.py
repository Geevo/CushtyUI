#!/usr/bin/env python3
"""Writes src/GpuCs.Text.Fonts/Shaping/SyllableMachines.g.cs from HarfBuzz's syllable machines.

    eng/syllable-machines.py [harfbuzz-src-dir]

HarfBuzz 14.1.0 finds the syllables of Indic, Khmer, Myanmar and USE text with state machines Ragel writes as
tables (src/hb-ot-shaper-*-machine.hh, Old MIT License). This reads those tables and the actions of their
transitions and writes them as C# data for SyllableMachine, which walks them as Ragel's code does. The output is
checked in, so a build needs neither HarfBuzz's source nor this script.
"""
import os
import re
import sys

REPO = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
SOURCE = sys.argv[1] if len(sys.argv) > 1 else os.path.join(REPO, "native", "src", "harfbuzz", "src")
OUT = os.path.join(REPO, "src", "GpuCs.Text.Fonts", "Shaping", "SyllableMachines.g.cs")
MACHINES = [("Indic", "indic"), ("Khmer", "khmer"), ("Myanmar", "myanmar"), ("Use", "use")]

# What a transition's action does, SyllableMachine's numbering.
MARK_END = 1           # te = p + 1, and act = n where n isn't 0
FOUND_THROUGH = 2      # te = p + 1, then the syllable ts..te
FOUND_BEFORE = 3       # te = p, p back one, then the syllable ts..te
FOUND_TO_END = 4       # p = te - 1, then the syllable ts..te
FOUND_BY_ACT = 5       # p = te - 1, then the syllable ts..te of the type act names
NO_ACT = 255           # an act FOUND_BY_ACT does nothing for


def arrays(text, prefix):
    found = {}
    pattern = r"static const [a-z ]+ _" + prefix + r"_syllable_machine_(\w+)\[\] = \{(.*?)\};"
    for name, body in re.findall(pattern, text, re.S):
        found[name] = [int(value) for value in re.findall(r"-?\d+", body)]
    return found


def single_case(text, prefix, table, statement):
    """The value of the one case of a from- or to-state action switch, which must be the given statement."""
    match = re.search(r"switch \( _" + prefix + r"_syllable_machine_" + table +
                      r"\[cs\] \) \{\s*case (\d+):\s*(?:#line[^\n]*\n\s*)?\{(.*?)\}\s*break;\s*(?:#line[^\n]*\n\s*)?\}",
                      text, re.S)
    assert match and match.group(2).strip() == statement, (prefix, table)
    return int(match.group(1))


def actions(text, prefix, types, broken):
    body = text.split("switch ( _" + prefix + "_syllable_machine_trans_actions[_trans] ) {", 1)[1]
    body = body.split("_again:", 1)[0]
    body = re.sub(r"#line[^\n]*\n", "", body)
    cases = {}
    acts = {}
    by_act = re.search(r"\n\tcase (\d+):\n\t\{\tswitch\( act \) \{(.*?)\n\t\}\n\t\}\n\tbreak;", body, re.S)
    if by_act:
        body = body[:by_act.start()] + body[by_act.end():]
    for number, case in re.findall(r"\n\tcase (\d+):\n(.*?)\n\tbreak;", body, re.S):
        cases[int(number)] = case.strip()
    if by_act:
        cases[int(by_act.group(1))] = "by act"
        found = r"case (\d+):\n\t\{\{p = \(\(te\)\)-1;\} found_syllable \((\w+)\);"
        for act, kind in re.findall(found, by_act.group(2)):
            acts[int(act)] = types.index(kind)
    count = max(cases) + 1
    kinds = [0] * count
    kind_types = [0] * count
    kind_acts = [0] * count
    for number, case in cases.items():
        syllable = re.search(r"found_syllable \((\w+)\)", case)
        if syllable:
            kind_types[number] = types.index(syllable.group(1))
            assert ("scratch_flags" in case) == (syllable.group(1) == broken), case
        mark_act = re.fullmatch(r"\{te = p\+1;\}\s*\{act = (\d+);\}", case)
        if case == "by act":
            kinds[number] = FOUND_BY_ACT
        elif mark_act:
            kinds[number] = MARK_END
            kind_acts[number] = int(mark_act.group(1))
            assert kind_acts[number] != 0
        elif case == "{te = p+1;}":
            kinds[number] = MARK_END
        elif case.startswith("{te = p+1;{ found_syllable"):
            kinds[number] = FOUND_THROUGH
        elif case.startswith("{te = p;p--;{ found_syllable"):
            kinds[number] = FOUND_BEFORE
        elif case.startswith("{{p = ((te))-1;}{ found_syllable"):
            kinds[number] = FOUND_TO_END
        else:
            raise ValueError(f"{prefix}: action {number} is {case!r}")
    act_types = [NO_ACT] * (max(acts) + 1 if acts else 1)
    for act, kind in acts.items():
        act_types[act] = kind
    return kinds, kind_types, kind_acts, act_types


def literal(numbers):
    lines = []
    line = "       "
    for number in numbers:
        item = f" {number},"
        if len(line) + len(item) > 120:
            lines.append(line)
            line = "       "
        line += item
    lines.append(line)
    return "\n".join(lines)


def span(name, kind, numbers, limit):
    assert all(0 <= number <= limit for number in numbers), name
    return f"""    private static ReadOnlySpan<{kind}> {name} =>
    [
{literal(numbers)}
    ];
"""


def machine(name, prefix):
    with open(os.path.join(SOURCE, f"hb-ot-shaper-{prefix}-machine.hh"), encoding="utf-8") as file:
        text = file.read()
    tables = arrays(text, prefix)
    types = [kind.strip() for kind in re.search(r"enum " + prefix + r"_syllable_type_t \{(.*?)\};", text,
                                                 re.S).group(1).split(",") if kind.strip()]
    broken = prefix + "_broken_cluster"
    start = int(re.search(prefix + r"_syllable_machine_start = (\d+);", text).group(1))
    from_state = single_case(text, prefix, "from_state_actions", "ts = p;")
    to_state = single_case(text, prefix, "to_state_actions", "ts = 0;")
    kinds, kind_types, kind_acts, act_types = actions(text, prefix, types, broken)
    names = "\n    /// ".join(f"{index} {kind}," for index, kind in enumerate(types))[:-1]
    parts = [
        span(f"{name}Keys", "byte", tables["trans_keys"], 255),
        span(f"{name}KeySpans", "byte", tables["key_spans"], 255),
        span(f"{name}IndexOffsets", "ushort", tables["index_offsets"], 65535),
        span(f"{name}Indices", "ushort", tables["indicies"], 65535),
        span(f"{name}Targets", "ushort", tables["trans_targs"], 65535),
        span(f"{name}Actions", "byte", tables["trans_actions"], 255),
        span(f"{name}ToStateActions", "byte", tables["to_state_actions"], 255),
        span(f"{name}FromStateActions", "byte", tables["from_state_actions"], 255),
        span(f"{name}EofTransitions", "ushort", tables["eof_trans"], 65535),
        span(f"{name}ActionKinds", "byte", kinds, 255),
        span(f"{name}ActionTypes", "byte", kind_types, 255),
        span(f"{name}ActionActs", "byte", kind_acts, 255),
        span(f"{name}ActTypes", "byte", act_types, 255),
    ]
    arguments = [f"{name}{part}" for part in ("Keys", "KeySpans", "IndexOffsets", "Indices", "Targets", "Actions",
                                               "ToStateActions", "FromStateActions", "EofTransitions",
                                               "ActionKinds", "ActionTypes", "ActionActs", "ActTypes")]
    arguments += [f"start: {start}", f"fromStateAction: {from_state}", f"toStateAction: {to_state}",
                  f"brokenType: {types.index(broken)}"]
    lines = []
    line = "       "
    for argument in arguments:
        item = f" {argument},"
        if len(line) + len(item) > 120:
            lines.append(line)
            line = "       "
        line += item
    lines.append(line[:-1] + ");")
    call = "\n".join(lines)
    tables_call = f"""    /// <summary>
    /// The {prefix} syllable machine of HarfBuzz's src/hb-ot-shaper-{prefix}-machine.hh. Its syllable types:
    /// {names}.
    /// </summary>
    public static SyllableMachine.Tables {name} => new(
{call}
"""
    return tables_call + "\n" + "\n".join(parts)


def main():
    body = "\n".join(machine(name, prefix) for name, prefix in MACHINES)
    text = f"""// <auto-generated>
// Written by eng/syllable-machines.py from HarfBuzz 14.1.0's src/hb-ot-shaper-*-machine.hh (Old MIT License).
// Don't edit: change the script and run it again.
// </auto-generated>

namespace GpuCs.Text.Fonts;

internal static class SyllableMachines
{{
{body}}}
"""
    with open(OUT, "w", encoding="utf-8", newline="\n") as file:
        file.write(text)
    print(f"{OUT}: {len(text):,} bytes")


main()
