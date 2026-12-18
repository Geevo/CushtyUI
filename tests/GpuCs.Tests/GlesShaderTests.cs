using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using GpuCs.Graphics.Gles;
using GpuCs.Scene;

namespace GpuCs.Tests;

// The OpenGL ES renderer's shaders are made from the HLSL the others compile (Gles/Shaders/translate.py), and the
// browser's WebGL 2 copy with them: each names the HLSL it was made from, so a change there fails here until the
// script is run again. What the shaders read from a buffer's texture is a struct's fields a texel each, so each
// struct has as many as the C# one has float4s; under OpenGL ES 3.1 they read storage buffers instead.
public partial class GlesShaderTests
{
    private static readonly string[] Programs = ["quad", "blur"];

    [GeneratedRegex(@"// sha256 ([0-9a-f]{64})")]
    private static partial Regex Digest();

    private static string Root()
    {
        string? root = AppContext.BaseDirectory;
        while (root != null && !File.Exists(Path.Combine(root, "GpuCs.slnx")))
        {
            root = Path.GetDirectoryName(root);
        }

        if (root == null)
        {
            Skip.Test("not run from the repository");
        }

        return root;
    }

    private static string HlslDigest(string root, string program)
    {
        string path = Path.Combine(root, "src", "GpuCs.Platform", "Graphics", "SdlGpu", "Shaders", program + ".hlsl");
        string text = File.ReadAllText(path).Replace("\r\n", "\n", StringComparison.Ordinal);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }

    private static string Glsl(string name)
    {
        byte[] source = GlesRenderer.ShaderSource(name);
        return Encoding.UTF8.GetString(source, 0, source.Length - 1);
    }

    [Test]
    public async Task EachShaderIsMadeFromTheHlslAsItIsNow()
    {
        string root = Root();
        var stale = new List<string>();
        foreach (string program in Programs)
        {
            string digest = HlslDigest(root, program);
            foreach (string stage in (string[])["vert", "frag"])
            {
                Match named = Digest().Match(Glsl($"{program}.{stage}"));
                if (!named.Success || named.Groups[1].Value != digest)
                {
                    stale.Add($"{program}.{stage}.glsl");
                }
            }
        }

        await Assert.That(stale).IsEmpty()
            .Because("run python src/GpuCs.Platform/Graphics/Gles/Shaders/translate.py: " + string.Join(", ", stale));
    }

    [Test]
    public async Task TheBrowsersCopyIsTheSame()
    {
        string root = Root();
        string web = File.ReadAllText(Path.Combine(root, "src", "GpuCs.Web", "wwwroot", "gpucs-gles-shaders.mjs"));
        foreach (string program in Programs)
        {
            foreach (string stage in (string[])["vert", "frag"])
            {
                await Assert.That(web).Contains(Glsl($"{program}.{stage}"));
            }
        }
    }

    [Test]
    [Arguments("quads", QuadPrimitive.SizeInBytes)]
    [Arguments("transforms", TransformPrimitive.SizeInBytes)]
    [Arguments("glasses", GlassPrimitive.SizeInBytes)]
    [Arguments("liquids", LiquidShape.SizeInBytes)]
    public async Task EachBufferIsReadAsManyTexelsAsItsStructHasFloat4s(string buffer, int bytes)
    {
        string fragment = Glsl("quad.frag");
        int reads = Regex.Count(fragment, $@"texelFetch\({buffer}, data_texel\(base \+ \d+u\)");
        await Assert.That(reads).IsEqualTo(bytes / 16);
        await Assert.That(fragment).Contains($"index % {GlesRenderer.DataWidth}u");
    }

    // Under OpenGL ES 3.1 the same buffers are storage buffers, bound where the renderer binds them.
    [Test]
    [Arguments("quads", 0)]
    [Arguments("transforms", 1)]
    [Arguments("glasses", 2)]
    [Arguments("liquids", 3)]
    public async Task EachBufferIsAStorageBufferAtItsBindingUnderOpenGlEs31(string buffer, int binding)
    {
        string fragment = Glsl("quad.frag");
        await Assert.That(fragment).Contains($"layout(std430, binding = {binding}) readonly buffer {buffer}_buffer");
    }

    [Test]
    public async Task TheSourceFor31DefinesItsBuffersAfterItsVersion()
    {
        byte[] source = GlesRenderer.ShaderSource("quad.vert");
        string made = Encoding.UTF8.GetString(GlesRenderer.WithDataBuffers(source));
        string was = Encoding.UTF8.GetString(source);
        const string Version31 = "#version 310 es\n#define GPUCS_DATA_BUFFERS 1\n";
        const string Version30 = "#version 300 es\n";
        await Assert.That(made).StartsWith(Version31);
        await Assert.That(made[Version31.Length..]).IsEqualTo(was[Version30.Length..]);
    }
}
