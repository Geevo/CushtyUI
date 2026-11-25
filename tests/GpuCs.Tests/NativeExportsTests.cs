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
        {
            Skip.Test("the shared Dawn library checked is Linux's");
        }

        string library = Path.Combine(AppContext.BaseDirectory, "webgpu_dawn.so");
        if (!File.Exists(library))
        {
            Skip.Test("no shared Dawn library: a NativeAOT build links Dawn in");
        }

        List<string> exported = ExportedSymbols(File.ReadAllBytes(library));
        List<string> others = exported.FindAll(name => !name.StartsWith("wgpu", StringComparison.Ordinal));
        await Assert.That(exported.Count).IsGreaterThan(0);
        await Assert.That(others.Count).IsEqualTo(0)
            .Because($"{others.Count} other symbols exported, such as {string.Join(", ", others.Take(3))}");
    }

    /// <summary>
    /// Dawn is built for size: Tint at -Os, Dawn at -O2, neither with unwind tables, as neither throws. The old
    /// build's library was 5,891,392 bytes with 542 KB of unwind tables; the trimmed one is 4,441,312 with 67 KB,
    /// what's left being libstdc++'s.
    /// </summary>
    [Test]
    public async Task DawnIsBuiltForSize()
    {
        if (!OperatingSystem.IsLinux())
        {
            Skip.Test("the shared Dawn library checked is Linux's");
        }

        string library = Path.Combine(AppContext.BaseDirectory, "webgpu_dawn.so");
        if (!File.Exists(library))
        {
            Skip.Test("no shared Dawn library: a NativeAOT build links Dawn in");
        }

        byte[] elf = File.ReadAllBytes(library);
        long unwindTables = SectionSize(elf, ".eh_frame") + SectionSize(elf, ".eh_frame_hdr");
        const long MostUnwindTables = 128 * 1024;
        const long MostBytes = 4_800_000;
        await Assert.That(unwindTables).IsLessThan(MostUnwindTables);
        await Assert.That((long)elf.Length).IsLessThan(MostBytes);
    }

    // The size of an ELF64 little-endian file's section of that name, 0 where it has none.
    private static long SectionSize(byte[] elf, string wanted)
    {
        ReadOnlySpan<byte> file = elf;
        long sections = BinaryPrimitives.ReadInt64LittleEndian(file[0x28..]);
        int sectionSize = BinaryPrimitives.ReadUInt16LittleEndian(file[0x3A..]);
        int sectionCount = BinaryPrimitives.ReadUInt16LittleEndian(file[0x3C..]);
        int namesSection = BinaryPrimitives.ReadUInt16LittleEndian(file[0x3E..]);
        ReadOnlySpan<byte> namesHeader = file.Slice((int)(sections + namesSection * sectionSize), sectionSize);
        long names = BinaryPrimitives.ReadInt64LittleEndian(namesHeader[0x18..]);
        for (int section = 0; section < sectionCount; section++)
        {
            ReadOnlySpan<byte> header = file.Slice((int)(sections + section * sectionSize), sectionSize);
            int name = (int)BinaryPrimitives.ReadUInt32LittleEndian(header);
            ReadOnlySpan<byte> rest = file[(int)(names + name)..];
            if (Encoding.ASCII.GetString(rest[..rest.IndexOf((byte)0)]) == wanted)
            {
                return BinaryPrimitives.ReadInt64LittleEndian(header[0x20..]);
            }
        }

        return 0;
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
            {
                continue;
            }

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
                {
                    continue;
                }

                int name = (int)BinaryPrimitives.ReadUInt32LittleEndian(symbol);
                ReadOnlySpan<byte> rest = file[(int)(strings + name)..];
                names.Add(Encoding.ASCII.GetString(rest[..rest.IndexOf((byte)0)]));
            }
        }

        return names;
    }
}
