using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace CushtyUI.Tests;

// Metal's shaders, which the Metal renderer and SDL_GPU on Metal compile, are the HLSL the others compile ported by
// hand: each names the HLSL it was ported from, so a change there fails here until it is ported too.
public partial class MslShaderTests
{
    [GeneratedRegex(@"// sha256 ([0-9a-f]{64})")]
    private static partial Regex Digest();

    [Test]
    public async Task EachShaderIsPortedFromTheHlslAsItIsNow()
    {
        string? root = Repository.Root;
        if (root == null)
        {
            Skip.Test("not run from the repository");
        }

        string shaders = Path.Combine(root, "src", "CushtyUI.Platform", "Graphics", "SdlGpu", "Shaders");
        var stale = new List<string>();
        foreach (string program in (string[])["quad", "blur", "clear"])
        {
            string hlsl = File.ReadAllText(Path.Combine(shaders, program + ".hlsl"))
                .Replace("\r\n", "\n", StringComparison.Ordinal);
            string digest = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(hlsl)));
            foreach (string stage in (string[])["vert", "frag"])
            {
                string msl = File.ReadAllText(Path.Combine(shaders, "Compiled", $"{program}.{stage}.msl"));
                Match named = Digest().Match(msl);
                if (!named.Success || named.Groups[1].Value != digest)
                {
                    stale.Add($"{program}.{stage}.msl");
                }
            }
        }

        await Assert.That(stale).IsEmpty().Because("port the HLSL's change to " + string.Join(", ", stale));
    }
}
