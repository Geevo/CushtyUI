using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace CushtyUI.Tests;

// Each Objective-C message in the Mac code that returns a struct, by architecture: on x86-64 one of more than 16
// bytes (NSRect) comes back through objc_msgSend_stret, on arm64 through objc_msgSend as any other. The sends are
// read from the source (a cast of a function pointer to the runtime's entry) and listed here, so a new one is seen
// and one too large for objc_msgSend fails on an Intel Mac's build before it runs there.
public partial class ObjcStructReturnTests
{
    private const int LargestInRegisters = 16; // x86-64 System V: two eightbytes; past it, a hidden pointer

    // What returns a struct, where, and the entry it's sent through: the list a new one has to join.
    private static readonly string[] Known =
    [
        "CocoaNative.cs NSPoint s_send",
        "CocoaNative.cs NSPoint s_send",
        "CocoaNative.cs NSPoint s_send",
        "CocoaNative.cs NSRect s_sendLarge",
        "CocoaNative.cs NSRect s_sendLarge",
        "CocoaNative.cs NSRect s_sendLarge",
        "CocoaNative.cs NSRect s_sendLarge",
        "CocoaNative.cs NSSize s_send",
    ];

    private static readonly HashSet<string> Scalars =
    [
        "void", "nint", "nuint", "byte", "sbyte", "short", "ushort", "int", "uint", "long", "ulong", "float",
        "double", "bool",
    ];

    [GeneratedRegex(@"\(delegate\* unmanaged<([^;]*?)>\)\s*(s_send\w*|Objc\.SendAddress|SendAddress)")]
    private static partial Regex SendCast();

    [Test]
    public async Task EachStructReturnedIsListedAndTheLargeOnesUseTheStretEntry()
    {
        string? root = Repository.Root;
        if (root == null)
        {
            Skip.Test("not run from the repository");
        }

        var found = new List<string>();
        var wrong = new List<string>();
        string[] folders = ["src/CushtyUI.Platform/Platform/Cocoa", "src/CushtyUI.Platform/Graphics/Metal"];
        foreach (string folder in folders)
        {
            foreach (string file in Directory.EnumerateFiles(Path.Combine(root, folder), "*.cs"))
            {
                string text = File.ReadAllText(file);
                foreach (Match send in SendCast().Matches(text))
                {
                    string returned = send.Groups[1].Value.Split(',')[^1].Trim();
                    if (Scalars.Contains(returned))
                    {
                        continue;
                    }

                    string entry = send.Groups[2].Value.Replace("Objc.", "", StringComparison.Ordinal);
                    entry = entry == "SendAddress" ? "s_send" : entry;
                    string name = Path.GetFileName(file);
                    found.Add($"{name} {returned} {entry}");
                    int size = SizeOf(returned);
                    bool large = size > LargestInRegisters;
                    if (large != (entry == "s_sendLarge"))
                    {
                        wrong.Add($"{name}: {returned} ({size} bytes) is sent through {entry}");
                    }
                }
            }
        }

        found.Sort(StringComparer.Ordinal);
        await Assert.That(wrong).IsEmpty().Because(string.Join('\n', wrong));
        await Assert.That(string.Join('\n', found)).IsEqualTo(string.Join('\n', Known))
            .Because("a struct returned by a message joins Known, checked for its size");
    }

    // The structs a message may return and their sizes as the native code lays them out; one not here fails as too
    // large until it joins.
    private static int SizeOf(string name) => name switch
    {
        "NSPoint" => Unsafe.SizeOf<CushtyUI.Platform.Cocoa.NSPoint>(),
        "NSSize" => Unsafe.SizeOf<CushtyUI.Platform.Cocoa.NSSize>(),
        "NSRect" => Unsafe.SizeOf<CushtyUI.Platform.Cocoa.NSRect>(),
        _ => int.MaxValue,
    };
}
