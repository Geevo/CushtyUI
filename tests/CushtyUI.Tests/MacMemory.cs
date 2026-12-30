using System.Diagnostics;
using System.Globalization;
using System.Runtime.Versioning;

namespace CushtyUI.Tests;

/// <summary>What macOS says the process holds, where Metal doesn't say enough.</summary>
[SupportedOSPlatform("macos")]
internal static class MacMemory
{
    /// <summary>
    /// What the process's windows draw into, as macOS lists its memory, and the lines that say so: Metal's own count
    /// doesn't tell these from textures.
    /// </summary>
    public static async Task<(long Bytes, string Lines)> DrawableBytes()
    {
        var start = new ProcessStartInfo("/usr/bin/vmmap", ["-summary", $"{Environment.ProcessId}"])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using Process listing = Process.Start(start)!;
        Task<string> errors = listing.StandardError.ReadToEndAsync();
        string text = await listing.StandardOutput.ReadToEndAsync();
        string[] lines = [.. text.Split('\n').Where(line => line.StartsWith("IOSurface", StringComparison.Ordinal))];
        if (lines.Length == 0)
        {
            return (0, $"none listed in {text.Length} characters {await errors}");
        }

        return (lines.Sum(line => Size(line.Split(' ', StringSplitOptions.RemoveEmptyEntries)[1])), lines[0]);
    }

    // As vmmap writes it: 8448K, 12.4M.
    private static long Size(string text)
    {
        double unit = text[^1] switch { 'K' => 1 << 10, 'M' => 1 << 20, 'G' => 1 << 30, _ => 1 };
        return (long)(double.Parse(text.TrimEnd('K', 'M', 'G'), CultureInfo.InvariantCulture) * unit);
    }
}
