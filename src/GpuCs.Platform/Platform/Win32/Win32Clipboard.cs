using System.Text;

namespace GpuCs.Platform.Win32;

/// <summary>
/// The clipboard: Unicode text, and HTML in Windows' own "HTML Format" (UTF-8 with a header of byte offsets), which
/// browsers and word processors read and write.
/// </summary>
internal static unsafe class Win32Clipboard
{
    private const uint UnicodeText = 13; // CF_UNICODETEXT
    private const uint Moveable = 0x0002; // GMEM_MOVEABLE
    private static uint s_htmlFormat;
    private static byte[] s_utf8 = new byte[256];

    private static uint HtmlFormat
    {
        get
        {
            if (s_htmlFormat == 0)
            {
                fixed (char* name = "HTML Format")
                {
                    s_htmlFormat = Win32.RegisterClipboardFormatW(name);
                }
            }

            return s_htmlFormat;
        }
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
    /// Puts <paramref name="text"/> on the clipboard, with <paramref name="html"/> beside it unless empty.
    /// </summary>
    public static void Set(nint owner, ReadOnlySpan<char> text, ReadOnlySpan<char> html)
    {
        if (!Open(owner))
        {
            return;
        }

        try
        {
            Win32.EmptyClipboard();
            nint memory = Copy(MemoryMarshalBytes(text), terminator: 2);
            if (memory != 0 && Win32.SetClipboardData(UnicodeText, memory) == 0)
            {
                Win32.GlobalFree(memory);
            }

            if (html.IsEmpty)
            {
                return;
            }

            int length = HtmlDocument(html);
            nint htmlMemory = Copy(s_utf8.AsSpan(0, length), terminator: 1);
            if (htmlMemory != 0 && Win32.SetClipboardData(HtmlFormat, htmlMemory) == 0)
            {
                Win32.GlobalFree(htmlMemory);
            }
        }
        finally
        {
            Win32.CloseClipboard();
        }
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
