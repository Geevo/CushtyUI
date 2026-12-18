using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using GpuCs.Graphics.Gles;
using GpuCs.Scene;

namespace GpuCs.Tests;

// The OpenGL ES renderer's shaders are made from the HLSL the others compile (Gles/Shaders/translate.py), and the
// browser's WebGL 2 copy with them: each names the HLSL it was made from, so a change there fails here until the
// script is run again. What the shaders read from a buffer's texture is a struct's fields a texel each, so each
// struct has as many as the C# one has float4s.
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
}
