using System.Buffers.Binary;
using System.Text;

namespace GpuCs.Tests;

/// <summary>
/// The shared Dawn library the JIT loop loads exports the WebGPU API and nothing else. It carries its own static
/// libstdc++, and with those symbols global a process that also loads the system's libstdc++ crashed on Dawn's first
/// ostream use: every app started by .NET 11's apphost, which no longer loads libstdc++ itself.
/// </summary>
public class NativeExportsTests
{
    [Test]
    public async Task DawnExportsOnlyTheWebGpuApi()
    {
        if (!OperatingSystem.IsLinux())
            return;
        string library = Path.Combine(AppContext.BaseDirectory, "webgpu_dawn.so");
        if (!File.Exists(library))
            return; // a NativeAOT build links Dawn in
        List<string> exported = ExportedSymbols(File.ReadAllBytes(library));
        List<string> others = exported.FindAll(name => !name.StartsWith("wgpu", StringComparison.Ordinal));
        await Assert.That(exported.Count).IsGreaterThan(0);
        await Assert.That(others.Count).IsEqualTo(0)
            .Because($"{others.Count} other symbols exported, such as {string.Join(", ", others.Take(3))}");
    }

    // The defined global and weak symbols of an ELF64 little-endian library's .dynsym.
    private static List<string> ExportedSymbols(byte[] elf)
    {
        const uint DynamicSymbols = 11;
        const int SymbolSize = 24;
        ReadOnlySpan<byte> file = elf;
        long sections = BinaryPrimitives.ReadInt64LittleEndian(file[0x28..]);
        int sectionSize = BinaryPrimitives.ReadUInt16LittleEndian(file[0x3A..]);
        int sectionCount = BinaryPrimitives.ReadUInt16LittleEndian(file[0x3C..]);
        var names = new List<string>();
        for (int section = 0; section < sectionCount; section++)
        {
            ReadOnlySpan<byte> header = file.Slice((int)(sections + section * sectionSize), sectionSize);
            if (BinaryPrimitives.ReadUInt32LittleEndian(header[4..]) != DynamicSymbols)
                continue;
            long offset = BinaryPrimitives.ReadInt64LittleEndian(header[0x18..]);
            long size = BinaryPrimitives.ReadInt64LittleEndian(header[0x20..]);
            int stringSection = (int)BinaryPrimitives.ReadUInt32LittleEndian(header[0x28..]);
            ReadOnlySpan<byte> stringHeader = file.Slice((int)(sections + stringSection * sectionSize), sectionSize);
            long strings = BinaryPrimitives.ReadInt64LittleEndian(stringHeader[0x18..]);
            for (long at = offset + SymbolSize; at < offset + size; at += SymbolSize)
            {
                ReadOnlySpan<byte> symbol = file.Slice((int)at, SymbolSize);
                int binding = symbol[4] >> 4;
                ushort sectionIndex = BinaryPrimitives.ReadUInt16LittleEndian(symbol[6..]);
                bool visible = binding is 1 or 2; // global or weak
                if (!visible || sectionIndex == 0)
                    continue;
                int name = (int)BinaryPrimitives.ReadUInt32LittleEndian(symbol);
                ReadOnlySpan<byte> rest = file[(int)(strings + name)..];
                names.Add(Encoding.ASCII.GetString(rest[..rest.IndexOf((byte)0)]));
            }
        }
        return names;
    }
}
