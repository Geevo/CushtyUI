#:property GpuCsUsings=false
#:property GpuCsAnalyzers=false
// Makes the OpenGL ES 3.0 and WebGL 2 shaders (GLSL ES 3.00) from the HLSL the other renderers compile, the one source.
//
// GLSL ES 3.00 has no storage buffers, so each StructuredBuffer becomes an RGBA32F texture of DataWidth texels a row,
// an element's float4 fields one texel each, read by a function made for it (quads[i] becomes quads_at(i)). The rest is
// a rewrite of HLSL's names for GLSL's (float2 for vec2, lerp for mix, Load for texelFetch, a vector comparison for
// lessThan and its kin) and a main() round the entry point that passes its struct through in and out variables.
// Each output names the SHA-256 of its source, which GlesShaderTests checks, so a change to the HLSL fails the tests
// until this is run again. It writes Gles/Shaders/*.glsl and the same text for the browser. From the repository root:
//   dotnet run eng/gles-shaders.cs
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

const string Sources = "src/GpuCs.Platform/Graphics/SdlGpu/Shaders";
const string Output = "src/GpuCs.Platform/Graphics/Gles/Shaders";
const string WebOutput = "src/GpuCs.Web/wwwroot/gpucs-gles-shaders.mjs";

// Texels a row of a buffer's texture: GlesRenderer.DataWidth.
const int DataWidth = 1024;
const string Position = "SV_Position";

// Names the HLSL uses that GLSL keeps for itself.
(string Hlsl, string Glsl)[] reserved =
    [("input", "frag_in"), ("output", "vs_out"), ("step", "step_size"), ("sample", "sample_at")];
(string Hlsl, string Glsl)[] names =
[
    ("float2", "vec2"), ("float3", "vec3"), ("float4", "vec4"), ("int2", "ivec2"), ("int3", "ivec3"),
    ("int4", "ivec4"), ("uint2", "uvec2"), ("uint3", "uvec3"), ("uint4", "uvec4"), ("bool2", "bvec2"),
    ("bool3", "bvec3"), ("bool4", "bvec4"), ("lerp", "mix"), ("frac", "fract"), ("atan2", "atan"),
    ("rsqrt", "inversesqrt"), ("fmod", "hlsl_fmod"),
];

// Each structured buffer's binding as a shader storage buffer, the same in every stage.
Dictionary<string, int> bindings = new() { ["quads"] = 0, ["transforms"] = 1, ["glasses"] = 2, ["liquids"] = 3 };

// clear.hlsl isn't wanted: a scissored glClear clears a layer's area.
string[] shaders = ["quad", "blur"];
var web = new StringBuilder("""
    // Made by eng/gles-shaders.cs from the shaders' HLSL; don't edit.
    // The WebGL 2 programs, the same GLSL ES 3.00 the desktop OpenGL ES renderer compiles.


    """.ReplaceLineEndings("\n"));
foreach (string shader in shaders)
{
    foreach (string stage in (string[])["vert", "frag"])
    {
        string glsl = Translate(shader, stage);
        File.WriteAllText($"{Output}/{shader}.{stage}.glsl", glsl);
        web.Append($"export const GLES_{shader.ToUpperInvariant()}_{stage.ToUpperInvariant()} = `{glsl}`;\n");
        web.Append(shader == shaders[^1] && stage == "frag" ? "" : "\n");
        Console.WriteLine($"{Output}/{shader}.{stage}.glsl: {glsl.Length:N0} bytes");
    }
}

File.WriteAllText(WebOutput, web.ToString());
Console.WriteLine($"{WebOutput}: {web.Length:N0} bytes");

string Translate(string shader, string stage)
{
    string hlsl = File.ReadAllText($"{Sources}/{shader}.hlsl").ReplaceLineEndings("\n");
    bool isVertex = stage == "vert";
    string text = Preprocessed(hlsl, isVertex ? "VERTEX" : "FRAGMENT");
    text = Regex.Replace(text, @"VK_(?:BIND|COMBINED)\(\d+,\s*\d+\)\s*", "");
    text = Regex.Replace(text, @"\s*:\s*register\([^)]*\)", "");
    text = Renamed(text, reserved);

    Dictionary<string, Field[]> structs = Structs(text);
    text = WithMain(text, isVertex, structs);
    text = Regex.Replace(text, @"\s*:\s*(SV_\w+|TEXCOORD\d+)", "");
    text = Regex.Replace(text, @"\bnointerpolation\s+", "");
    text = Regex.Replace(text, @"[ \t]*\[branch\]\n", "");
    text = Regex.Replace(text, @"\bstatic\s+const\b", "const");
    text = Regex.Replace(text, @"cbuffer\s+\w+\s*\{\s*(\w+)\s+(\w+);\s*\};", "uniform $1 $2;");
    text = Regex.Replace(text, @"\bSamplerState\s+\w+\s*;\n?", "");
    text = Regex.Replace(text, @"\bTexture2DArray<float4>\s+(\w+)\s*;", "uniform highp sampler2DArray $1;");
    text = Regex.Replace(text, @"\bTexture2D<float4>\s+(\w+)\s*;", "uniform highp sampler2D $1;");
    text = Regex.Replace(text, @"\bTexture2D<float4>\s+", "highp sampler2D ");
    text = WithBuffers(text, structs);

    text = WithMethods(text, "Load", TexelFetch);
    text = WithMethods(text, "SampleLevel", (texture, args) => $"textureLod({texture}, {args[1]}, {args[2]})");
    text = WithMethods(text, "Sample", (texture, args) => $"texture({texture}, {args[1]})");
    text = WithMethods(text, "GetDimensions", TextureSize);
    text = WithCalls(text, "any", args => $"any({Comparison(args)})");
    text = WithCalls(text, "all", args => $"all({Comparison(args)})");
    text = WithCalls(text, "select", Mix);
    text = Renamed(text, names);

    text = Regex.Replace(text, @"\n{3,}", "\n\n").Trim();
    return $"{Prelude($"{shader}.hlsl", hlsl, isVertex)}\n{text}\n";
}

static string Renamed(string text, (string Hlsl, string Glsl)[] names)
{
    foreach ((string hlsl, string glsl) in names)
    {
        text = Regex.Replace(text, $@"\b{hlsl}\b", glsl);
    }

    return text;
}

// The lines of the #ifdef, #ifndef and #else groups that are on, without the macros the HLSL defines.
static string Preprocessed(string text, string defined)
{
    var kept = new List<string>();
    var conditions = new Stack<bool>();
    foreach (string line in text.Split('\n'))
    {
        Match directive = Regex.Match(line.Trim(), @"^#\s*(ifdef|ifndef|else|endif|define)\b\s*(\w*)");
        string name = directive.Groups[2].Value;
        switch (directive.Groups[1].Value)
        {
            case "ifdef":
                conditions.Push(name == defined);
                break;
            case "ifndef":
                conditions.Push(name != defined);
                break;
            case "else":
                conditions.Push(!conditions.Pop());
                break;
            case "endif":
                conditions.Pop();
                break;
            case "define":
                break;
            default:
                if (conditions.All(isOn => isOn))
                {
                    kept.Add(line);
                }

                break;
        }
    }

    return string.Join("\n", kept);
}

// Each struct's fields, in order.
static Dictionary<string, Field[]> Structs(string text)
{
    var structs = new Dictionary<string, Field[]>();
    foreach (Match found in Regex.Matches(text, @"struct\s+(\w+)\s*\{(.*?)\};", RegexOptions.Singleline))
    {
        structs[found.Groups[1].Value] =
        [
            .. Regex.Replace(found.Groups[2].Value, "//.*", "").Split(';')
                .Select(line => Regex.Match(
                    line.Trim(), @"^(nointerpolation\s+)?(\w+)\s+(\w+)\s*(?::\s*(\w+))?"))
                .Where(field => field.Success)
                .Select(field => new Field(
                    Type: field.Groups[2].Value,
                    Name: field.Groups[3].Value,
                    Semantic: field.Groups[4].Value,
                    Flat: field.Groups[1].Success ? "flat " : "")),
        ];
    }

    return structs;
}

// The entry point kept as a function, and a main() that calls it.
static string WithMain(string text, bool isVertex, Dictionary<string, Field[]> structs)
{
    Match entry = Regex.Match(text, @"(\w+)\s+(vs_main|fs_main)\s*\(([^)]*)\)\s*(?::\s*(\w+))?\s*\{");
    string returns = entry.Groups[1].Value;
    string name = entry.Groups[2].Value;
    string[] parameters = entry.Groups[3].Value
        .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
    var arguments = new List<string>();
    var lines = new List<string>();
    var declarations = new List<string>();
    foreach (string parameter in parameters)
    {
        Match parts = Regex.Match(parameter, @"^(\w+)\s+\w+\s*(?::\s*(\w+))?");
        switch (parts.Groups[2].Value)
        {
            case "SV_VertexID":
                arguments.Add("uint(gl_VertexID)");
                break;
            case "SV_InstanceID":
                arguments.Add("uint(gl_InstanceID)");
                break;
            default:
                arguments.Add("frag_in");
                TakeIn(parts.Groups[1].Value);
                break;
        }
    }

    string call = $"{name}({string.Join(", ", arguments)})";
    if (!isVertex)
    {
        declarations.Add("out vec4 frag_color;");
        lines.Add($"    frag_color = {call};");
    }
    else if (structs.TryGetValue(returns, out Field[]? results))
    {
        lines.Add($"    {returns} result = {call};");
        PassOut(results);
    }
    else
    {
        lines.Add($"    gl_Position = window_position({call});");
    }

    string signature = string.Join(", ", parameters.Select(parameter => parameter.Split(':')[0].Trim()));
    string body = text[(entry.Index + entry.Length)..].TrimEnd();
    return $$"""
        {{text[..entry.Index]}}{{returns}} {{name}}({{signature}}) {{{body}}

        {{string.Join("\n", declarations)}}

        void main() {
        {{string.Join("\n", lines)}}
        }

        """.ReplaceLineEndings("\n");

    void TakeIn(string type)
    {
        lines.Add($"    {type} frag_in;");
        foreach (Field field in structs[type])
        {
            if (field.Semantic == Position)
            {
                lines.Add($"    frag_in.{field.Name} = frag_position();");
                continue;
            }

            declarations.Add($"{field.Flat}in {field.Type} v_{field.Name};");
            lines.Add($"    frag_in.{field.Name} = v_{field.Name};");
        }
    }

    void PassOut(Field[] fields)
    {
        foreach (Field field in fields)
        {
            if (field.Semantic == Position)
            {
                lines.Add($"    gl_Position = window_position(result.{field.Name});");
                continue;
            }

            declarations.Add($"{field.Flat}out {field.Type} v_{field.Name};");
            lines.Add($"    v_{field.Name} = result.{field.Name};");
        }
    }
}

// StructuredBuffer<T> name as a shader storage buffer where OpenGL ES 3.1 has them (GPUCS_DATA_BUFFERS, defined by the
// renderer), else as a texture, each with a function that reads element i.
string WithBuffers(string text, Dictionary<string, Field[]> structs)
{
    var found = new List<string>();
    text = Regex.Replace(text, @"StructuredBuffer<(\w+)>\s+(\w+)\s*;", declaration =>
    {
        string type = declaration.Groups[1].Value;
        string name = declaration.Groups[2].Value;
        Field[] fields = structs[type];
        found.Add(name);
        IEnumerable<string> reads = fields.Select((field, index) =>
            $"    item.{field.Name} = texelFetch({name}, data_texel(base + {index}u), 0);");
        return $$"""
            #ifdef GPUCS_DATA_BUFFERS
            layout(std430, binding = {{bindings[name]}}) readonly buffer {{name}}_buffer {
                {{type}} {{name}}_items[];
            };

            {{type}} {{name}}_at(uint index) {
                return {{name}}_items[index];
            }
            #else
            uniform highp sampler2D {{name}};

            {{type}} {{name}}_at(uint index) {
                {{type}} item;
                uint base = index * {{fields.Length}}u;
            {{string.Join("\n", reads)}}
                return item;
            }
            #endif
            """.ReplaceLineEndings("\n");
    });
    foreach (string name in found)
    {
        text = Replaced(text, $@"\b{name}\[", (_, index) => $"{name}_at(uint({index}))");
    }

    return text;
}

// Each texture.method(args) made anew from the texture and the arguments.
static string WithMethods(string text, string method, Func<string, string[], string> make) =>
    Replaced(text, $@"\b(\w+)\.{method}\(", (call, args) => make(call.Groups[1].Value, SplitTop(args)));

// Replaces each match of a pattern that ends at an opening bracket, and what's in the bracket, one after another until
// none is left.
static string Replaced(string text, string pattern, Func<Match, string, string> make)
{
    for (Match match = Regex.Match(text, pattern); match.Success; match = Regex.Match(text, pattern))
    {
        text = WithBracket(text, match, make);
    }

    return text;
}

// Replaces each call name(args) with make(args), the last first so that arguments are rewritten already.
static string WithCalls(string text, string name, Func<string, string> make)
{
    foreach (Match match in Regex.Matches(text, $@"(?<![\w.]){name}\s*\(").Reverse())
    {
        text = WithBracket(text, match, (_, args) => make(args));
    }

    return text;
}

static string WithBracket(string text, Match match, Func<Match, string, string> make)
{
    int open = match.Index + match.Length - 1;
    int end = BracketEnd(text, open);
    return text[..match.Index] + make(match, text[(open + 1)..(end - 1)]) + text[end..];
}

// texture.Load(int3(coordinate, level)) or texture.Load(int3(x, y, level)).
static string TexelFetch(string texture, string[] args)
{
    string location = args[0];
    string[] parts = SplitTop(location[(location.IndexOf('(') + 1)..location.LastIndexOf(')')]);
    string coordinate = parts.Length == 2 ? parts[0] : $"ivec2({parts[0]}, {parts[1]})";
    return $"texelFetch({texture}, {coordinate}, {parts[^1]})";
}

static string TextureSize(string texture, string[] args)
{
    IEnumerable<string> sizes = args.Zip("xyz", (arg, axis) => $"{arg} = uint({texture}_size.{axis})");
    return string.Join("; ", [$"ivec3 {texture}_size = textureSize({texture}, 0)", .. sizes]);
}

// select(condition, whenTrue, whenFalse).
static string Mix(string args)
{
    string[] parts = SplitTop(args);
    return $"mix({parts[2]}, {parts[1]}, {Comparison(parts[0])})";
}

// A vector comparison a < b as lessThan(a, b), and the like; anything else as it is.
static string Comparison(string expression)
{
    (string Operator, string Call)[] comparisons =
    [
        ("<=", "lessThanEqual"), (">=", "greaterThanEqual"), ("==", "equal"), ("!=", "notEqual"), ("<", "lessThan"),
        (">", "greaterThan"),
    ];
    int depth = 0;
    for (int i = 0; i < expression.Length; i++)
    {
        depth += Nesting(expression[i]);
        foreach ((string sign, string call) in comparisons)
        {
            if (depth == 0 && string.CompareOrdinal(expression, i, sign, 0, sign.Length) == 0)
            {
                return $"{call}({expression[..i].Trim()}, {expression[(i + sign.Length)..].Trim()})";
            }
        }
    }

    return expression;
}

// The text between the commas outside brackets.
static string[] SplitTop(string text)
{
    var parts = new List<string>();
    int depth = 0;
    int last = 0;
    for (int i = 0; i < text.Length; i++)
    {
        depth += Nesting(text[i]);
        if (text[i] == ',' && depth == 0)
        {
            parts.Add(text[last..i].Trim());
            last = i + 1;
        }
    }

    parts.Add(text[last..].Trim());
    return [.. parts];
}

// The index just past the bracket that closes the one at the start.
static int BracketEnd(string text, int start)
{
    int depth = 0;
    for (int i = start; i < text.Length; i++)
    {
        depth += Nesting(text[i]);
        if (depth == 0)
        {
            return i + 1;
        }
    }

    throw new InvalidDataException($"Nothing closes the bracket of {text[start..Math.Min(start + 40, text.Length)]}");
}

static int Nesting(char character) => character switch
{
    '(' or '[' => 1,
    ')' or ']' => -1,
    _ => 0,
};

static string Prelude(string source, string hlsl, bool isVertex)
{
    string digest = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(hlsl)));
    string position = isVertex
        ? """
            vec4 window_position(vec4 position) {
                return vec4(position.x, gles_window.x > 0.5 ? position.y : -position.y, position.zw);
            }
            """
        : """
            vec4 frag_position() {
                float y = gles_window.x > 0.5 ? gles_window.y - gl_FragCoord.y : gl_FragCoord.y;
                return vec4(gl_FragCoord.x, y, gl_FragCoord.zw);
            }
            """;
    return $$"""
        #version 300 es
        // Made by eng/gles-shaders.cs from {{source}}; run it again after a change there, rather than edit this.
        // sha256 {{digest}}
        precision highp float;
        precision highp int;
        precision highp sampler2D;
        precision highp sampler2DArray;

        // Into the window (x = 1) the y axis is GL's, up from the bottom; into a texture (x = 0) the rows are drawn top
        // down, so a texel's row is its y as D3D's and Vulkan's are. y is the target's height.
        uniform vec2 gles_window;

        ivec2 data_texel(uint index) {
            return ivec2(int(index % {{DataWidth}}u), int(index / {{DataWidth}}u));
        }

        float hlsl_fmod(float a, float b) {
            return a - b * trunc(a / b);
        }

        {{position}}

        """.ReplaceLineEndings("\n");
}

// A struct's field: Semantic is empty without one, Flat is "flat " for one that isn't interpolated.
internal sealed record Field(string Type, string Name, string Semantic, string Flat);
