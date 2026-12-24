// The size of each part of a NativeAOT executable, from the linker map -p:CushtyLinkMap=true writes to
// obj/.../native.map on Linux (a GNU ld map; the one Windows writes is of another form). Largest first:
//   dotnet run eng/link-map-sizes.cs <native.map>
using System.Globalization;
using System.Text.RegularExpressions;

const int Shown = 40;

// Sections with no bytes in the file, or that a published executable is stripped of.
string[] leftOut = [".debug", ".comment", ".note.GNU-stack", ".bss", ".tbss"];
var sizes = new Dictionary<string, long>();
// A long section name has a line of its own, its address, size and file on the next.
string? longName = null;
IEnumerable<string> map = File.ReadLines(args[0])
    .SkipWhile(line => !line.StartsWith("Linker script and memory map", StringComparison.Ordinal))
    .TakeWhile(line => !line.StartsWith("/DISCARD/", StringComparison.Ordinal));
foreach (string line in map)
{
    Match section = Regex.Match(line, @"^ (?<name>\S+)\s+0x[0-9a-f]+\s+0x(?<size>[0-9a-f]+)\s+(?<file>\S.*)$");
    string name = section.Groups["name"].Value;
    if (!section.Success && longName != null)
    {
        section = Regex.Match(line, @"^\s+0x[0-9a-f]+\s+0x(?<size>[0-9a-f]+)\s+(?<file>\S.*)$");
        name = longName;
        longName = null;
    }
    else if (!section.Success)
    {
        Match alone = Regex.Match(line, @"^ (\.\S+)$");
        longName = alone.Success ? alone.Groups[1].Value : null;
    }

    if (section.Success && name.StartsWith('.') && !leftOut.Any(prefix => name.StartsWith(prefix)))
    {
        // An archive's members count together: libc.a(malloc.o) is libc.a.
        string file = Regex.Replace(section.Groups["file"].Value.Trim(), @"\(.*\)$", "").Split('/')[^1];
        long size = long.Parse(section.Groups["size"].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        sizes[file] = sizes.GetValueOrDefault(file) + size;
    }
}

foreach ((string file, long size) in sizes.OrderByDescending(part => part.Value).Take(Shown))
{
    Print(size, file);
}

Print(sizes.Values.Sum(), "total");

static void Print(long bytes, string name) =>
    Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{bytes / 1e6,8:F3} MB  {name}"));
