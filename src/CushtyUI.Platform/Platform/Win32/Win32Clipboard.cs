using System.Buffers.Binary;
using System.Text;
using CushtyUI.Diagnostics;

namespace CushtyUI.Platform.Win32;

/// <summary>
/// The clipboard: Unicode text, and HTML in Windows' own "HTML Format" (UTF-8 with a header of byte offsets), which
/// browsers and word processors read and write.
/// </summary>
internal static unsafe class Win32Clipboard
{
    private const uint UnicodeText = 13; // CF_UNICODETEXT
    private const uint Moveable = 0x0002; // GMEM_MOVEABLE
    private const uint DeviceIndependentBitmap = 8; // CF_DIB, which Windows makes of any other bitmap format
    private static uint s_htmlFormat;
    private static uint s_pngFormat;
    private static byte[] s_utf8 = new byte[256];

    private static uint HtmlFormat => Named(ref s_htmlFormat, "HTML Format");

    private static uint PngFormat => Named(ref s_pngFormat, "PNG"); // browsers and screenshot tools offer it

    private static uint Named(ref uint format, string name)
    {
        if (format == 0)
        {
            fixed (char* text = name)
            {
                format = Win32.RegisterClipboardFormatW(text);
            }
        }

        return format;
    }

    // Another app may have it open a moment: a few tries, then nothing.
    private static bool Open(nint owner)
    {
        for (int attempt = 0; attempt < 10; attempt++)
        {
            if (Win32.OpenClipboard(owner) != 0)
            {
                return true;
            }

            Thread.Sleep(5);
        }

        return false;
    }

    /// <summary>
    /// Puts <paramref name="text"/> on the clipboard, with <paramref name="html"/> beside it unless empty. False, and
    /// the clipboard as it was, while another app holds it open; false too when Windows didn't take the text.
    /// </summary>
    public static bool Set(nint owner, ReadOnlySpan<char> text, ReadOnlySpan<char> html)
    {
        if (!Open(owner))
        {
            return false;
        }

        try
        {
            Win32.EmptyClipboard();
            bool taken = Give(UnicodeText, MemoryMarshalBytes(text), terminator: 2);
            if (!html.IsEmpty)
            {
                int length = HtmlDocument(html);
                Give(HtmlFormat, s_utf8.AsSpan(0, length), terminator: 1);
            }

            return taken;
        }
        finally
        {
            Win32.CloseClipboard();
        }
    }

    /// <summary>
    /// Puts a picture on the clipboard: as a PNG, which keeps what shows through it, and as a bitmap on white for the
    /// apps that read only those. Windows makes the other bitmap formats of that one. False when it took neither, as
    /// while another app holds the clipboard open.
    /// </summary>
    public static bool SetImage(nint owner, RgbaImage picture)
    {
        byte[] png = Png.Encode(picture), bitmap = Bitmap(picture);
        if (!Open(owner))
        {
            return false;
        }

        try
        {
            Win32.EmptyClipboard();
            bool pngTaken = Give(PngFormat, png, terminator: 0);
            bool bitmapTaken = Give(DeviceIndependentBitmap, bitmap, terminator: 0);
            return pngTaken || bitmapTaken;
        }
        finally
        {
            Win32.CloseClipboard();
        }
    }

    // Hands the clipboard a copy of the data in one format, whose memory is Windows' once it has taken it.
    private static bool Give(uint format, ReadOnlySpan<byte> data, int terminator)
    {
        nint memory = Copy(data, terminator);
        if (memory == 0)
        {
            return false;
        }

        if (Win32.SetClipboardData(format, memory) != 0)
        {
            return true;
        }

        Win32.GlobalFree(memory);
        return false;
    }

    // A device-independent bitmap, 24 bits a pixel: its header, then its rows from the bottom up, each a whole number
    // of four bytes.
    internal static byte[] Bitmap(RgbaImage picture)
    {
        const int InfoHeader = 40, BytesAPixel = 3;
        int stride = ((picture.Width * BytesAPixel) + 3) & ~3;
        byte[] bitmap = new byte[InfoHeader + (stride * picture.Height)];
        BinaryPrimitives.WriteInt32LittleEndian(bitmap, InfoHeader);
        BinaryPrimitives.WriteInt32LittleEndian(bitmap.AsSpan(4), picture.Width);
        BinaryPrimitives.WriteInt32LittleEndian(bitmap.AsSpan(8), picture.Height);
        BinaryPrimitives.WriteInt16LittleEndian(bitmap.AsSpan(12), 1); // planes
        BinaryPrimitives.WriteInt16LittleEndian(bitmap.AsSpan(14), BytesAPixel * 8);
        BinaryPrimitives.WriteInt32LittleEndian(bitmap.AsSpan(20), stride * picture.Height);
        for (int y = 0; y < picture.Height; y++)
        {
            ReadOnlySpan<byte> source = picture.Pixels.AsSpan(y * picture.Width * 4, picture.Width * 4);
            Span<byte> row = bitmap.AsSpan(InfoHeader + ((picture.Height - 1 - y) * stride), stride);
            for (int x = 0; x < picture.Width; x++)
            {
                ReadOnlySpan<byte> pixel = source.Slice(x * 4, 4);
                Span<byte> target = row.Slice(x * BytesAPixel, BytesAPixel);
                target[0] = OnWhite(pixel[2], pixel[3]);
                target[1] = OnWhite(pixel[1], pixel[3]);
                target[2] = OnWhite(pixel[0], pixel[3]);
            }
        }

        return bitmap;

        static byte OnWhite(int channel, int alpha) =>
            (byte)(((channel * alpha) + (255 * (255 - alpha)) + 127) / 255);
    }

    private static ReadOnlySpan<byte> MemoryMarshalBytes(ReadOnlySpan<char> text) =>
        System.Runtime.InteropServices.MemoryMarshal.AsBytes(text);

    // Movable global memory holding the bytes and a terminator, which the clipboard owns once given.
    private static nint Copy(ReadOnlySpan<byte> bytes, int terminator)
    {
        nint memory = Win32.GlobalAlloc(Moveable, (nuint)(bytes.Length + terminator));
        if (memory == 0)
        {
            return 0;
        }

        byte* target = (byte*)Win32.GlobalLock(memory);
        bytes.CopyTo(new Span<byte>(target, bytes.Length));
        new Span<byte>(target + bytes.Length, terminator).Clear();
        Win32.GlobalUnlock(memory);
        return memory;
    }

    // The HTML as CF_HTML into s_utf8: a header giving the byte offsets of the document and the fragment in it.
    private static int HtmlDocument(ReadOnlySpan<char> html)
    {
        const string Header = "Version:0.9\r\nStartHTML:0000000000\r\nEndHTML:0000000000\r\n"
            + "StartFragment:0000000000\r\nEndFragment:0000000000\r\n";
        const string Before = "<html><body>\r\n<!--StartFragment-->";
        const string After = "<!--EndFragment-->\r\n</body></html>";
        int needed = Header.Length + Before.Length + After.Length + Encoding.UTF8.GetMaxByteCount(html.Length);
        if (s_utf8.Length < needed)
        {
            s_utf8 = new byte[Math.Max(s_utf8.Length * 2, needed)];
        }

        int at = Encoding.UTF8.GetBytes(Header, s_utf8);
        int startHtml = at;
        at += Encoding.UTF8.GetBytes(Before, s_utf8.AsSpan(at));
        int startFragment = at;
        at += Encoding.UTF8.GetBytes(html, s_utf8.AsSpan(at));
        int endFragment = at;
        at += Encoding.UTF8.GetBytes(After, s_utf8.AsSpan(at));
        WriteOffset("StartHTML:", startHtml);
        WriteOffset("EndHTML:", at);
        WriteOffset("StartFragment:", startFragment);
        WriteOffset("EndFragment:", endFragment);
        return at;
    }

    // Writes a ten-digit offset after its name in the header.
    private static void WriteOffset(string name, int offset)
    {
        Span<byte> header = s_utf8.AsSpan(0, 160);
        int nameAt = header.IndexOf(Encoding.ASCII.GetBytes(name));
        Span<byte> digits = header.Slice(nameAt + name.Length, 10);
        for (int i = 9; i >= 0; i--)
        {
            digits[i] = (byte)('0' + (offset % 10));
            offset /= 10;
        }
    }

    /// <summary>The clipboard's text into <paramref name="buffer"/>; its length, 0 when it holds none.</summary>
    public static int GetText(nint owner, ref char[] buffer)
    {
        if (Win32.IsClipboardFormatAvailable(UnicodeText) == 0 || !Open(owner))
        {
            return 0;
        }

        try
        {
            nint memory = Win32.GetClipboardData(UnicodeText);
            char* text = memory == 0 ? null : (char*)Win32.GlobalLock(memory);
            if (text == null)
            {
                return 0;
            }

            int capacity = (int)(Win32.GlobalSize(memory) / 2);
            var chars = new ReadOnlySpan<char>(text, capacity);
            int end = chars.IndexOf('\0');
            chars = end < 0 ? chars : chars[..end];
            if (buffer.Length < chars.Length)
            {
                buffer = new char[Math.Max(buffer.Length * 2, chars.Length)];
            }

            chars.CopyTo(buffer);
            Win32.GlobalUnlock(memory);
            return chars.Length;
        }
        finally
        {
            Win32.CloseClipboard();
        }
    }

    /// <summary>
    /// The clipboard's HTML into <paramref name="buffer"/>: the fragment its header marks (StartFragment to
    /// EndFragment), or the document (StartHTML to EndHTML); 0 when it holds none.
    /// </summary>
    public static int GetHtml(nint owner, ref char[] buffer)
    {
        if (Win32.IsClipboardFormatAvailable(HtmlFormat) == 0 || !Open(owner))
        {
            return 0;
        }

        try
        {
            nint memory = Win32.GetClipboardData(HtmlFormat);
            byte* data = memory == 0 ? null : (byte*)Win32.GlobalLock(memory);
            if (data == null)
            {
                return 0;
            }

            var bytes = new ReadOnlySpan<byte>(data, (int)Win32.GlobalSize(memory));
            int end = bytes.IndexOf((byte)0);
            bytes = end < 0 ? bytes : bytes[..end];
            // The fragment copied, without the document the format wraps it in; the document where there's none.
            int start = ReadOffset(bytes, "StartFragment:"u8);
            int stop = ReadOffset(bytes, "EndFragment:"u8);
            if (start <= 0 || stop <= start || stop > bytes.Length)
            {
                start = ReadOffset(bytes, "StartHTML:"u8);
                stop = ReadOffset(bytes, "EndHTML:"u8);
            }

            if (start > 0 && stop > start && stop <= bytes.Length)
            {
                bytes = bytes[start..stop];
            }

            int needed = Encoding.UTF8.GetMaxCharCount(bytes.Length);
            if (buffer.Length < needed)
            {
                buffer = new char[Math.Max(buffer.Length * 2, needed)];
            }

            int length = Encoding.UTF8.GetChars(bytes, buffer);
            Win32.GlobalUnlock(memory);
            return length;
        }
        finally
        {
            Win32.CloseClipboard();
        }
    }

    /// <summary>The files copied in Explorer or another file manager; none otherwise.</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public static List<string> GetFiles(nint owner)
    {
        if (Win32.IsClipboardFormatAvailable(Win32Window.HDrop) == 0 || !Open(owner))
        {
            return [];
        }

        try
        {
            nint files = Win32.GetClipboardData(Win32Window.HDrop);
            return files == 0 ? [] : Win32Window.Paths(files);
        }
        finally
        {
            Win32.CloseClipboard();
        }
    }

    /// <summary>The picture on the clipboard: a PNG as it is, or a bitmap as a BMP file; null with neither.</summary>
    public static byte[]? GetImage(nint owner)
    {
        bool png = Win32.IsClipboardFormatAvailable(PngFormat) != 0;
        if ((!png && Win32.IsClipboardFormatAvailable(DeviceIndependentBitmap) == 0) || !Open(owner))
        {
            return null;
        }

        try
        {
            nint memory = Win32.GetClipboardData(png ? PngFormat : DeviceIndependentBitmap);
            byte* data = memory == 0 ? null : (byte*)Win32.GlobalLock(memory);
            if (data == null)
            {
                return null;
            }

            var bytes = new ReadOnlySpan<byte>(data, (int)Win32.GlobalSize(memory));
            byte[]? image = png ? bytes.ToArray() : BitmapFile(bytes);
            Win32.GlobalUnlock(memory);
            return image;
        }
        finally
        {
            Win32.CloseClipboard();
        }
    }

    // A BMP file is the clipboard's bitmap (its header, its masks or palette, its pixels) after a 14-byte header that
    // says where the pixels start.
    internal static byte[]? BitmapFile(ReadOnlySpan<byte> bitmap)
    {
        const int FileHeader = 14, InfoHeader = 40, BitFields = 3;
        if (bitmap.Length < InfoHeader)
        {
            return null;
        }

        int header = BinaryPrimitives.ReadInt32LittleEndian(bitmap);
        int bits = BinaryPrimitives.ReadUInt16LittleEndian(bitmap[14..]);
        int compression = BinaryPrimitives.ReadInt32LittleEndian(bitmap[16..]);
        int colours = BinaryPrimitives.ReadInt32LittleEndian(bitmap[32..]);
        if (colours == 0 && bits <= 8)
        {
            colours = 1 << bits;
        }

        int masks = header == InfoHeader && compression == BitFields ? 3 * sizeof(uint) : 0;
        long pixels = FileHeader + (long)header + masks + ((long)colours * sizeof(uint));
        if (header < InfoHeader || colours < 0 || pixels > FileHeader + bitmap.Length)
        {
            return null;
        }

        byte[] file = new byte[FileHeader + bitmap.Length];
        file[0] = (byte)'B';
        file[1] = (byte)'M';
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(2), file.Length);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(10), (int)pixels);
        bitmap.CopyTo(file.AsSpan(FileHeader));
        return file;
    }

    // A header's offset by name, or -1.
    private static int ReadOffset(ReadOnlySpan<byte> document, ReadOnlySpan<byte> name)
    {
        int at = document[..Math.Min(document.Length, 400)].IndexOf(name);
        if (at < 0)
        {
            return -1;
        }

        int value = 0;
        for (int i = at + name.Length; i < document.Length && document[i] is >= (byte)'0' and <= (byte)'9'; i++)
        {
            value = (value * 10) + (document[i] - '0');
        }

        return value;
    }
}
