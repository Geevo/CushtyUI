using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using CushtyUI.Platform.Win32;

namespace CushtyUI.Tests;

// Some of what draws an icon goes by its mask and not by its pixels' alpha: with an empty mask those showed a window's
// icon on a solid square.
[SupportedOSPlatform("windows")]
public sealed partial class Win32IconTests
{
    // The mask has a bit for each pixel, set where nothing shows.
    [Test]
    public async Task TheMaskLeavesOutWhatIsSeeThrough()
    {
        if (!OperatingSystem.IsWindows())
        {
            Skip.Test("Windows icons are made by Windows");
        }

        const int Size = 16;
        byte[] rgba = new byte[Size * Size * 4];
        Paint(rgba, Size, x: 0, y: 0, alpha: 255);
        Paint(rgba, Size, x: 9, y: 0, alpha: 1);
        Paint(rgba, Size, x: 15, y: 15, alpha: 128);

        byte[] mask = MaskOf(rgba, Size);

        // Two bytes a row, the top row first and the leftmost pixel in the highest bit.
        byte[] expected = new byte[Size * 2];
        Array.Fill(expected, (byte)0xFF);
        expected[0] = 0b0111_1111;
        expected[1] = 0b1011_1111;
        expected[^1] = 0b1111_1110;
        await Assert.That(Convert.ToHexString(mask)).IsEqualTo(Convert.ToHexString(expected));
    }

    private static void Paint(byte[] rgba, int width, int x, int y, byte alpha)
    {
        int at = ((y * width) + x) * 4;
        rgba[at] = 200;
        rgba[at + 3] = alpha;
    }

    private static unsafe byte[] MaskOf(byte[] rgba, int size)
    {
        nint icon = Win32Icon.Create(size, size, rgba);
        IconInfo info = default;
        if (icon == 0 || GetIconInfo(icon, &info) == 0)
        {
            throw new InvalidOperationException("Windows made no icon");
        }

        byte[] mask = new byte[size * 2];
        fixed (byte* bits = mask)
        {
            _ = GetBitmapBits(info.Mask, mask.Length, bits);
        }

        _ = DeleteObject(info.Mask);
        _ = DeleteObject(info.Color);
        _ = DestroyIcon(icon);
        return mask;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IconInfo
    {
        public int IsIcon;
        public uint HotspotX, HotspotY;
        public nint Mask, Color;
    }

    [LibraryImport("user32")]
    private static unsafe partial int GetIconInfo(nint icon, IconInfo* info);

    [LibraryImport("user32")]
    private static partial int DestroyIcon(nint icon);

    [LibraryImport("gdi32")]
    private static unsafe partial int GetBitmapBits(nint bitmap, int count, byte* bits);

    [LibraryImport("gdi32")]
    private static partial int DeleteObject(nint handle);
}
