using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace CushtyUI.Platform.Sdl3;

// Rich copy: plain text and HTML offered together through SDL's MIME clipboard. The UTF-8 of both lives in native
// buffers owned here (the clipboard is one per process); SDL asks for a type through Provide when another app
// pastes, and its answer must stay valid until the next copy, so the buffers are only rewritten then.
internal static unsafe class SdlClipboard
{
    private static byte* s_text, s_html;
    private static nuint s_textLength, s_htmlLength, s_textCapacity, s_htmlCapacity;
    private static byte** s_types;
    private const int TypeCount = 6;
    private static byte* s_htmlType;

    private static void EnsureTypes()
    {
        if (s_types != null)
        {
            return;
        }

        // HTML first: apps take the first type they understand. The rest are what SDL_SetClipboardText offers.
        string[] names = ["text/html", "text/plain;charset=utf-8", "text/plain", "UTF8_STRING", "TEXT", "STRING"];
        s_types = (byte**)NativeMemory.Alloc((nuint)(TypeCount * sizeof(byte*)));
        for (int i = 0; i < TypeCount; i++)
        {
            s_types[i] = (byte*)Marshal.StringToCoTaskMemUTF8(names[i]);
        }

        s_htmlType = s_types[0];
    }

    private static void Store(ReadOnlySpan<char> chars, ref byte* buffer, ref nuint length, ref nuint capacity)
    {
        nuint needed = (nuint)Encoding.UTF8.GetMaxByteCount(chars.Length) + 1;
        if (capacity < needed)
        {
            NativeMemory.Free(buffer);
            capacity = Math.Max(capacity * 2, Math.Max(needed, 256));
            buffer = (byte*)NativeMemory.Alloc(capacity);
        }

        int written = Encoding.UTF8.GetBytes(chars, new Span<byte>(buffer, (int)capacity));
        buffer[written] = 0;
        length = (nuint)written;
    }

    /// <summary>Puts <paramref name="text"/> and <paramref name="html"/> on the clipboard together.</summary>
    public static bool Set(ReadOnlySpan<char> text, ReadOnlySpan<char> html)
    {
        EnsureTypes();
        Store(text, ref s_text, ref s_textLength, ref s_textCapacity);
        Store(html, ref s_html, ref s_htmlLength, ref s_htmlCapacity);
        return Sdl.SDL_SetClipboardData(&Provide, null, null, s_types, TypeCount) != 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void* Provide(void* userdata, byte* mimeType, nuint* size)
    {
        if (mimeType == null)
        {
            *size = 0;
            return null;
        } // SDL announcing a clear

        bool html = MemoryMarshal.CreateReadOnlySpanFromNullTerminated(mimeType).SequenceEqual("text/html"u8);
        *size = html ? s_htmlLength : s_textLength;
        return html ? s_html : s_text;
    }

    /// <summary>The clipboard's HTML as UTF-16 in <paramref name="buffer"/>; 0 when it holds none.</summary>
    public static int GetHtml(ref char[] buffer)
    {
        EnsureTypes();
        if (Sdl.SDL_HasClipboardData(s_htmlType) == 0)
        {
            return 0;
        }

        nuint size;
        byte* data = (byte*)Sdl.SDL_GetClipboardData(s_htmlType, &size);
        if (data == null)
        {
            return 0;
        }

        try
        {
            var bytes = new ReadOnlySpan<byte>(data, (int)size);
            // Some browsers put UTF-16 with a byte-order mark here.
            if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            {
                ReadOnlySpan<char> chars = MemoryMarshal.Cast<byte, char>(bytes[2..]);
                if (buffer.Length < chars.Length)
                {
                    buffer = new char[chars.Length];
                }

                chars.CopyTo(buffer);
                int end = chars.IndexOf('\0');
                return end < 0 ? chars.Length : end;
            }

            if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            {
                bytes = bytes[3..];
            }

            int terminator = bytes.IndexOf((byte)0);
            if (terminator >= 0)
            {
                bytes = bytes[..terminator];
            }

            int needed = Encoding.UTF8.GetMaxCharCount(bytes.Length);
            if (buffer.Length < needed)
            {
                buffer = new char[Math.Max(buffer.Length * 2, needed)];
            }

            return Encoding.UTF8.GetChars(bytes, buffer);
        }
        finally
        {
            Sdl.SDL_free(data);
        }
    }
}
