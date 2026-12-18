"""Makes the OpenGL ES 3.0 / WebGL 2 (GLSL ES 3.00) shaders from the SdlGpu renderer's HLSL, which stays the one source.

GLSL ES 3.00 has no storage buffers, so each StructuredBuffer becomes an RGBA32F texture of DataWidth texels a row,
an element's float4 fields one texel each, read by a function made for it (quads[i] becomes quads_at(i)). The rest is
a rewrite of HLSL's names for GLSL's (float2 for vec2, lerp for mix, Load for texelFetch, a vector comparison for
lessThan and its kin) and a main() round the entry point that passes its struct through in and out variables.
Each output names the SHA-256 of its source, which GlesShaderTests checks, so a change to the HLSL fails the tests
until this is run again. It writes Shaders/*.glsl here and the same text for the browser in gpucs-gles-shaders.mjs.
Usage, anywhere with Python 3: python src/GpuCs.Platform/Graphics/Gles/Shaders/translate.py
"""
import hashlib
import pathlib
import re

here = pathlib.Path(__file__).parent
sources = here.parent.parent / "SdlGpu" / "Shaders"
# clear.hlsl isn't wanted: a scissored glClear clears a layer's area.
web = here.parents[3] / "GpuCs.Web" / "wwwroot" / "gpucs-gles-shaders.mjs"

DATA_WIDTH = 1024  # texels a row of a buffer's texture: GlesRenderer.DataWidth

RESERVED = {"input": "frag_in", "output": "vs_out", "step": "step_size", "sample": "sample_at"}
TYPES = {
    "float2": "vec2", "float3": "vec3", "float4": "vec4",
    "int2": "ivec2", "int3": "ivec3", "int4": "ivec4",
    "uint2": "uvec2", "uint3": "uvec3", "uint4": "uvec4",
    "bool2": "bvec2", "bool3": "bvec3", "bool4": "bvec4",
}
CALLS = {"lerp": "mix", "frac": "fract", "atan2": "atan", "rsqrt": "inversesqrt", "fmod": "hlsl_fmod"}
COMPARISONS = [("<=", "lessThanEqual"), (">=", "greaterThanEqual"), ("==", "equal"), ("!=", "notEqual"),
               ("<", "lessThan"), (">", "greaterThan")]


def source_hash(text):
    return hashlib.sha256(text.replace("\r\n", "\n").encode("utf-8")).hexdigest()


def preprocess(text, defined):
    """Keeps the lines of #ifdef/#ifndef/#else/#endif groups that are on, and drops the macros the HLSL defines."""
    out, stack = [], []
    for line in text.split("\n"):
        stripped = line.strip()
        directive = re.match(r"#\s*(ifdef|ifndef|else|endif|define)\b\s*(\w*)", stripped)
        active = all(stack)
        if directive:
            kind, name = directive.groups()
            if kind == "ifdef":
                stack.append(name in defined)
            elif kind == "ifndef":
                stack.append(name not in defined)
            elif kind == "else":
                stack[-1] = not stack[-1]
            elif kind == "endif":
                stack.pop()
            continue

        if active:
            out.append(line)

    return "\n".join(out)


def balanced(text, start):
    """The index just past the bracket that closes the one at text[start]."""
    pairs = {"(": ")", "[": "]"}
    depth, opener = 0, text[start]
    for i in range(start, len(text)):
        if text[i] == opener:
            depth += 1
        elif text[i] == pairs[opener]:
            depth -= 1
            if depth == 0:
                return i + 1

    raise ValueError("unbalanced at " + text[start:start + 40])


def split_top(text, separator=","):
    """Splits at separators outside brackets."""
    parts, depth, last = [], 0, 0
    for i, ch in enumerate(text):
        if ch in "([":
            depth += 1
        elif ch in ")]":
            depth -= 1
        elif ch == separator and depth == 0:
            parts.append(text[last:i])
            last = i + 1

    parts.append(text[last:])
    return [p.strip() for p in parts]


def rewrite_calls(text, name, make):
    """Replaces each call name(args) with make(args), innermost first so their arguments are rewritten already."""
    pattern = re.compile(r"(?<![\w.])" + re.escape(name) + r"\s*\(")
    for m in reversed(list(pattern.finditer(text))):
        open_at = m.end() - 1
        end = balanced(text, open_at)
        text = text[:m.start()] + make(text[open_at + 1:end - 1]) + text[end:]

    return text


def comparison(expr):
    """A vector comparison a < b as lessThan(a, b), and the like; anything else as it is."""
    depth = 0
    for i, ch in enumerate(expr):
        if ch in "([":
            depth += 1
        elif ch in ")]":
            depth -= 1
        elif depth == 0:
            for op, call in COMPARISONS:
                if expr.startswith(op, i):
                    return f"{call}({expr[:i].strip()}, {expr[i + len(op):].strip()})"

    return expr


def method_calls(text, method, make):
    """Replaces each obj.method(args) with make(obj, args)."""
    pattern = re.compile(r"\b(\w+)\." + method + r"\(")
    while True:
        m = pattern.search(text)
        if not m:
            return text

        open_at = m.end() - 1
        end = balanced(text, open_at)
        text = text[:m.start()] + make(m.group(1), split_top(text[open_at + 1:end - 1])) + text[end:]


def load(obj, args):
    inner = args[0]
    inner = inner[inner.index("(") + 1:inner.rindex(")")]
    parts = split_top(inner)
    coord = parts[0] if len(parts) == 2 else f"ivec2({parts[0]}, {parts[1]})"
    return f"texelFetch({obj}, {coord}, {parts[-1]})"


def dimensions(obj, args):
    lines = [f"ivec3 {obj}_size = textureSize({obj}, 0)"]
    lines += [f"{arg} = uint({obj}_size.{axis})" for arg, axis in zip(args, "xyz")]
    return "; ".join(lines)


def struct_fields(text):
    """Each struct's fields, in order, as (type, name, semantic or None)."""
    structs = {}
    for m in re.finditer(r"struct\s+(\w+)\s*\{(.*?)\};", text, re.S):
        fields = []
        for line in re.sub(r"//.*", "", m.group(2)).split(";"):
            line = line.strip()
            fm = re.match(r"(?:nointerpolation\s+)?(\w+)\s+(\w+)\s*(?::\s*(\w+))?", line)
            if fm:
                fields.append((fm.group(1), fm.group(2), fm.group(3)))

        structs[m.group(1)] = fields

    return structs


# Each structured buffer's binding as a shader storage buffer, the same in every stage.
BINDINGS = {"quads": 0, "transforms": 1, "glasses": 2, "liquids": 3}


def buffers(text, structs):
    """
    StructuredBuffer<T> name as a shader storage buffer where OpenGL ES 3.1 has them (GPUCS_DATA_BUFFERS, defined by
    the renderer), else as a texture, each with a function that reads element i.
    """
    found = []

    def declare(m):
        kind, name = m.group(1), m.group(2)
        fields = structs[kind]
        found.append(name)
        reads = "\n".join(
            f"    item.{field} = texelFetch({name}, data_texel(base + {i}u), 0);"
            for i, (_, field, _) in enumerate(fields))
        return (f"#ifdef GPUCS_DATA_BUFFERS\n"
                f"layout(std430, binding = {BINDINGS[name]}) readonly buffer {name}_buffer {{\n"
                f"    {kind} {name}_items[];\n}};\n\n"
                f"{kind} {name}_at(uint index) {{\n    return {name}_items[index];\n}}\n"
                f"#else\n"
                f"uniform highp sampler2D {name};\n\n{kind} {name}_at(uint index) {{\n    {kind} item;\n"
                f"    uint base = index * {len(fields)}u;\n{reads}\n    return item;\n}}\n"
                f"#endif")

    text = re.sub(r"StructuredBuffer<(\w+)>\s+(\w+)\s*;", declare, text)
    for name in found:
        pattern = re.compile(r"\b" + name + r"\[")
        while True:
            m = pattern.search(text)
            if not m:
                break

            end = balanced(text, m.end() - 1)
            text = text[:m.start()] + f"{name}_at(uint({text[m.end():end - 1]}))" + text[end:]

    return text


def entry(text, stage, structs):
    """The entry point kept as a function, and a main() that calls it."""
    m = re.search(r"(\w+)\s+(vs_main|fs_main)\s*\(([^)]*)\)\s*(?::\s*(\w+))?\s*\{", text)
    returns, name, params = m.group(1), m.group(2), [p.strip() for p in m.group(3).split(",") if p.strip()]
    args, lines, decls = [], [], []
    for param in params:
        pm = re.match(r"(\w+)\s+(\w+)\s*(?::\s*(\w+))?", param)
        kind, pname, semantic = pm.groups()
        if semantic == "SV_VertexID":
            args.append("uint(gl_VertexID)")
        elif semantic == "SV_InstanceID":
            args.append("uint(gl_InstanceID)")
        else:
            args.append("frag_in")
            lines.append(f"    {kind} frag_in;")
            for ftype, field, fsemantic in structs[kind]:
                if fsemantic == "SV_Position":
                    lines.append(f"    frag_in.{field} = frag_position();")
                else:
                    flat = "flat " if ftype in ("uint", "int") else ""
                    decls.append(f"{flat}in {ftype} v_{field};")
                    lines.append(f"    frag_in.{field} = v_{field};")

    signature = ", ".join(f"{p.split(':')[0].strip()}" for p in params)
    text = text[:m.start()] + f"{returns} {name}({signature}) {{" + text[m.end():]
    call = f"{name}({', '.join(args)})"
    if stage == "vert":
        if returns in structs:
            lines.append(f"    {returns} result = {call};")
            for ftype, field, fsemantic in structs[returns]:
                if fsemantic == "SV_Position":
                    lines.append(f"    gl_Position = window_position(result.{field});")
                else:
                    flat = "flat " if ftype in ("uint", "int") else ""
                    decls.append(f"{flat}out {ftype} v_{field};")
                    lines.append(f"    v_{field} = result.{field};")
        else:
            lines.append(f"    gl_Position = window_position({call});")
    else:
        decls.append("out vec4 frag_color;")
        lines.append(f"    frag_color = {call};")

    main = "\n".join(decls) + "\n\nvoid main() {\n" + "\n".join(lines) + "\n}\n"
    return text.rstrip() + "\n\n" + main


PRELUDE = """#version 300 es
// Made by translate.py from {source}; run it again after a change there, rather than edit this.
// sha256 {digest}
precision highp float;
precision highp int;
precision highp sampler2D;
precision highp sampler2DArray;

// Into the window (x = 1) the y axis is GL's, up from the bottom; into a texture (x = 0) the rows are drawn top
// down, so a texel's row is its y as D3D's and Vulkan's are. y is the target's height.
uniform vec2 gles_window;

ivec2 data_texel(uint index) {{
    return ivec2(int(index % {width}u), int(index / {width}u));
}}

float hlsl_fmod(float a, float b) {{
    return a - b * trunc(a / b);
}}
"""

VERTEX_PRELUDE = """
vec4 window_position(vec4 position) {
    return vec4(position.x, gles_window.x > 0.5 ? position.y : -position.y, position.zw);
}
"""

FRAGMENT_PRELUDE = """
vec4 frag_position() {
    float y = gles_window.x > 0.5 ? gles_window.y - gl_FragCoord.y : gl_FragCoord.y;
    return vec4(gl_FragCoord.x, y, gl_FragCoord.zw);
}
"""


def translate(name, stage):
    raw = (sources / f"{name}.hlsl").read_text(encoding="utf-8")
    define = "VERTEX" if stage == "vert" else "FRAGMENT"
    text = preprocess(raw.replace("\r\n", "\n"), {define})
    text = re.sub(r"VK_(?:BIND|COMBINED)\(\d+,\s*\d+\)\s*", "", text)
    text = re.sub(r"\s*:\s*register\([^)]*\)", "", text)
    for old, new in RESERVED.items():
        text = re.sub(r"\b" + old + r"\b", new, text)

    structs = struct_fields(text)
    text = entry(text, stage, structs)
    text = re.sub(r"\s*:\s*(SV_\w+|TEXCOORD\d+)", "", text)
    text = re.sub(r"\bnointerpolation\s+", "", text)
    text = re.sub(r"\bstatic\s+const\b", "const", text)
    text = re.sub(r"cbuffer\s+\w+\s*\{\s*(\w+)\s+(\w+);\s*\};", r"uniform \1 \2;", text)
    text = re.sub(r"\bSamplerState\s+\w+\s*;\n?", "", text)
    text = re.sub(r"\bTexture2DArray<float4>\s+(\w+)\s*;", r"uniform highp sampler2DArray \1;", text)
    text = re.sub(r"\bTexture2D<float4>\s+(\w+)\s*;", r"uniform highp sampler2D \1;", text)
    text = re.sub(r"\bTexture2D<float4>\s+", "highp sampler2D ", text)
    text = buffers(text, structs)
    text = method_calls(text, "Load", load)
    text = method_calls(text, "SampleLevel", lambda obj, a: f"textureLod({obj}, {a[1]}, {a[2]})")
    text = method_calls(text, "Sample", lambda obj, a: f"texture({obj}, {a[1]})")
    text = method_calls(text, "GetDimensions", dimensions)
    for call in ("any", "all"):
        text = rewrite_calls(text, call, lambda args, c=call: f"{c}({comparison(args)})")

    def select(args):
        condition, when_true, when_false = split_top(args)
        return f"mix({when_false}, {when_true}, {comparison(condition)})"

    text = rewrite_calls(text, "select", select)
    for old, new in {**TYPES, **CALLS}.items():
        text = re.sub(r"\b" + old + r"\b", new, text)

    text = re.sub(r"\n{3,}", "\n\n", text).strip() + "\n"
    prelude = PRELUDE.format(source=f"{name}.hlsl", digest=source_hash(raw), width=DATA_WIDTH)
    prelude += VERTEX_PRELUDE if stage == "vert" else FRAGMENT_PRELUDE
    return prelude + "\n" + text


def main():
    made = {}
    for name in ("quad", "blur"):
        for stage in ("vert", "frag"):
            text = translate(name, stage)
            (here / f"{name}.{stage}.glsl").write_text(text, encoding="utf-8", newline="\n")
            made[f"{name}.{stage}"] = text

    lines = ["// Made by src/GpuCs.Platform/Graphics/Gles/Shaders/translate.py from the shaders' HLSL; don't edit.",
             "// The WebGL 2 programs, the same GLSL ES 3.00 the desktop OpenGL ES renderer compiles.", ""]
    for key, text in made.items():
        js_name = "GLES_" + key.replace(".", "_").upper()
        lines.append(f"export const {js_name} = `{text}`;")
        lines.append("")

    web.write_text("\n".join(lines), encoding="utf-8", newline="\n")


if __name__ == "__main__":
    main()
