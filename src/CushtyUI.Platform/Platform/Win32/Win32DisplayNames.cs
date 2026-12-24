using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace CushtyUI.Platform.Win32;

/// <summary>
/// A monitor's own name, as its EDID gives it ("MAG 274QF X24"), from the display configuration: the name
/// <c>EnumDisplayDevicesW</c> gives is the driver's ("Generic PnP Monitor").
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
internal static unsafe partial class Win32DisplayNames
{
    private const uint OnlyActivePaths = 2; // QDC_ONLY_ACTIVE_PATHS
    private const int PathSize = 72, ModeSize = 64; // DISPLAYCONFIG_PATH_INFO, DISPLAYCONFIG_MODE_INFO
    private const int TargetOffset = 20; // of the target's adapter and id in a path
    private const uint SourceNameRequest = 1, TargetNameRequest = 2; // DISPLAYCONFIG_DEVICE_INFO_GET_*
    private const int SourceNameSize = 84, TargetNameSize = 420;
    private const int HeaderSize = 20; // type, size, adapter (8 bytes) and id
    private const int FriendlyNameOffset = 36, FriendlyNameChars = 64;

    /// <summary>The name of the monitor showing a GDI device ("\\.\DISPLAY1"), or null where there's none.</summary>
    public static string? Friendly(ReadOnlySpan<char> gdiDevice)
    {
        int end = gdiDevice.IndexOf('\0');
        ReadOnlySpan<char> device = end < 0 ? gdiDevice : gdiDevice[..end];
        uint pathCount, modeCount;
        if (GetDisplayConfigBufferSizes(OnlyActivePaths, &pathCount, &modeCount) != 0)
        {
            return null;
        }

        byte[] paths = new byte[pathCount * PathSize];
        byte[] modes = new byte[modeCount * ModeSize];
        fixed (byte* pathBytes = paths)
        fixed (byte* modeBytes = modes)
        {
            if (QueryDisplayConfig(OnlyActivePaths, &pathCount, pathBytes, &modeCount, modeBytes, 0) != 0)
            {
                return null;
            }
        }

        Span<byte> request = stackalloc byte[TargetNameSize];
        for (int path = 0; path < pathCount; path++)
        {
            ReadOnlySpan<byte> info = paths.AsSpan(path * PathSize, PathSize);
            // The source names the GDI device the path shows; its target is the monitor.
            Ask(request, SourceNameRequest, SourceNameSize, info[..12]);
            ReadOnlySpan<char> source = MemoryMarshal.Cast<byte, char>(request.Slice(HeaderSize, 64));
            int sourceEnd = source.IndexOf('\0');
            if (sourceEnd < 0 || !source[..sourceEnd].SequenceEqual(device))
            {
                continue;
            }

            Ask(request, TargetNameRequest, TargetNameSize, info.Slice(TargetOffset, 12));
            var name = MemoryMarshal.Cast<byte, char>(request.Slice(FriendlyNameOffset, FriendlyNameChars * 2));
            int nameEnd = name.IndexOf('\0');
            return nameEnd > 0 ? new string(name[..nameEnd]) : null;
        }

        return null;
    }

    // Fills a request's header (its kind, size, adapter and id) and asks for it; zeroes it where that fails.
    private static void Ask(Span<byte> request, uint kind, int size, ReadOnlySpan<byte> adapterAndId)
    {
        request.Clear();
        BinaryPrimitives.WriteUInt32LittleEndian(request, kind);
        BinaryPrimitives.WriteUInt32LittleEndian(request[4..], (uint)size);
        adapterAndId.CopyTo(request[8..]);
        fixed (byte* bytes = request)
        {
            if (DisplayConfigGetDeviceInfo(bytes) != 0)
            {
                request.Clear();
            }
        }
    }

    [LibraryImport("user32.dll")]
    private static partial int GetDisplayConfigBufferSizes(uint flags, uint* pathCount, uint* modeCount);

    [LibraryImport("user32.dll")]
    private static partial int QueryDisplayConfig(
        uint flags, uint* pathCount, byte* paths, uint* modeCount, byte* modes, nint topology);

    [LibraryImport("user32.dll")]
    private static partial int DisplayConfigGetDeviceInfo(byte* request);
}
