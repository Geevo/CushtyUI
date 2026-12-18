using System.Runtime.InteropServices;
using System.Text;

namespace GpuCs.Platform.Wayland;

/// <summary>A protocol message as libwayland reads it: its name, signature and the interfaces of its objects.</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct WlMessage
{
    public byte* Name;
    public byte* Signature;
    public void** Types;
}

/// <summary>An interface as libwayland reads it (<c>struct wl_interface</c>).</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct WlInterface
{
    public byte* Name;
    public int Version;
    public int MethodCount;
    public WlMessage* Methods;
    public int EventCount;
    public WlMessage* Events;
}

/// <summary>One argument of a request or an event (<c>union wl_argument</c>).</summary>
[StructLayout(LayoutKind.Explicit, Size = 8)]
internal struct WlArgument
{
    [FieldOffset(0)] public int Int;
    [FieldOffset(0)] public uint Unsigned;
    [FieldOffset(0)] public nint Pointer;

    public static WlArgument Of(int value) => new() { Int = value };

    public static WlArgument Of(uint value) => new() { Unsigned = value };

    public static WlArgument Of(nint value) => new() { Pointer = value };

    /// <summary>A <c>wl_fixed_t</c> (24.8) as a float.</summary>
    public readonly float Fixed => Int / 256f;
}

/// <summary>A <c>wl_array</c>: a size and the data.</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct WlArray
{
    public nuint Size;
    public nuint Alloc;
    public void* Data;
}

[StructLayout(LayoutKind.Sequential)]
internal struct PollFd
{
    public int Fd;
    public short Events;
    public short Revents;
}

/// <summary>libwayland-client, libxkbcommon and the few calls of libc the Wayland backend needs.</summary>
internal static unsafe partial class Wl
{
    public const string Client = "libwayland-client.so.0";
    public const string Xkb = "libxkbcommon.so.0";
    private const string C = "libc";
    public const uint MarshalDestroy = 1; // WL_MARSHAL_FLAG_DESTROY
    public const short PollIn = 1;

    [LibraryImport(Client)]
    public static partial nint wl_display_connect(byte* name);

    [LibraryImport(Client)]
    public static partial void wl_display_disconnect(nint display);

    [LibraryImport(Client)]
    public static partial int wl_display_get_fd(nint display);

    [LibraryImport(Client)]
    public static partial int wl_display_dispatch_pending(nint display);

    [LibraryImport(Client)]
    public static partial int wl_display_prepare_read(nint display);

    [LibraryImport(Client)]
    public static partial int wl_display_read_events(nint display);

    [LibraryImport(Client)]
    public static partial void wl_display_cancel_read(nint display);

    [LibraryImport(Client)]
    public static partial int wl_display_flush(nint display);

    [LibraryImport(Client)]
    public static partial int wl_display_roundtrip(nint display);

    [LibraryImport(Client)]
    public static partial int wl_display_get_error(nint display);

    [LibraryImport(Client)]
    public static partial nint wl_proxy_marshal_array_flags(
        nint proxy, uint opcode, WlInterface* wlInterface, uint version, uint flags, WlArgument* args);

    [LibraryImport(Client)]
    public static partial int wl_proxy_add_dispatcher(
        nint proxy, delegate* unmanaged<nint, nint, uint, WlMessage*, WlArgument*, int> dispatcher, nint kind,
        nint data);

    [LibraryImport(Client)]
    public static partial nint wl_proxy_get_user_data(nint proxy);

    [LibraryImport(Client)]
    public static partial uint wl_proxy_get_version(nint proxy);

    [LibraryImport(Client)]
    public static partial void wl_proxy_destroy(nint proxy);

    [LibraryImport(Xkb)]
    public static partial nint xkb_context_new(int flags);

    [LibraryImport(Xkb)]
    public static partial nint xkb_keymap_new_from_string(nint context, byte* text, int format, int flags);

    [LibraryImport(Xkb)]
    public static partial void xkb_keymap_unref(nint keymap);

    [LibraryImport(Xkb)]
    public static partial int xkb_keymap_key_repeats(nint keymap, uint key);

    [LibraryImport(Xkb)]
    public static partial int xkb_keymap_key_get_syms_by_level(
        nint keymap, uint key, uint layout, uint level, uint** syms);

    [LibraryImport(Xkb)]
    public static partial nint xkb_state_new(nint keymap);

    [LibraryImport(Xkb)]
    public static partial void xkb_state_unref(nint state);

    [LibraryImport(Xkb)]
    public static partial int xkb_state_update_mask(
        nint state, uint depressed, uint latched, uint locked, uint depressedLayout, uint latchedLayout,
        uint lockedLayout);

    [LibraryImport(Xkb)]
    public static partial int xkb_state_key_get_utf8(nint state, uint key, byte* buffer, nuint size);

    [LibraryImport(Xkb)]
    public static partial uint xkb_state_key_get_layout(nint state, uint key);

    [LibraryImport(Xkb)]
    public static partial int xkb_state_mod_name_is_active(nint state, byte* name, int type);

    [LibraryImport(Xkb)]
    public static partial uint xkb_keysym_to_utf32(uint keysym);

    [LibraryImport(C, SetLastError = true)]
    public static partial int poll(PollFd* fds, nuint count, int timeout);

    [LibraryImport(C)]
    public static partial int eventfd(uint initial, int flags);

    [LibraryImport(C, SetLastError = true)]
    public static partial nint read(int fd, void* buffer, nuint count);

    [LibraryImport(C, SetLastError = true)]
    public static partial nint write(int fd, void* buffer, nuint count);

    [LibraryImport(C)]
    public static partial int close(int fd);

    [LibraryImport(C)]
    public static partial int pipe2(int* fds, int flags);

    [LibraryImport(C)]
    public static partial nint mmap(nint address, nuint length, int protection, int flags, int fd, nint offset);

    [LibraryImport(C)]
    public static partial int munmap(nint address, nuint length);

    [LibraryImport(C, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int memfd_create(string name, uint flags);

    [LibraryImport(C)]
    public static partial int ftruncate(int fd, long length);

    /// <summary>A message with no arguments, or with these.</summary>
    public static nint Request(nint proxy, uint opcode, ReadOnlySpan<WlArgument> args = default)
    {
        fixed (WlArgument* pointer = args)
        {
            return wl_proxy_marshal_array_flags(proxy, opcode, null, wl_proxy_get_version(proxy), 0, pointer);
        }
    }

    /// <summary>A message that makes an object of <paramref name="made"/> (its new_id one of the arguments).</summary>
    public static nint Create(nint proxy, uint opcode, WlInterface* made, ReadOnlySpan<WlArgument> args)
    {
        fixed (WlArgument* pointer = args)
        {
            return wl_proxy_marshal_array_flags(proxy, opcode, made, wl_proxy_get_version(proxy), 0, pointer);
        }
    }

    /// <summary>A destructor request: the proxy goes with it.</summary>
    public static void Destroy(nint proxy, uint opcode = 0)
    {
        if (proxy != 0)
        {
            wl_proxy_marshal_array_flags(proxy, opcode, null, wl_proxy_get_version(proxy), MarshalDestroy, null);
        }
    }

    /// <summary>A request with one string argument (UTF-8, null-terminated).</summary>
    public static void RequestText(nint proxy, uint opcode, string text)
    {
        byte[] bytes = Utf8(text);
        fixed (byte* pointer = bytes)
        {
            WlArgument argument = WlArgument.Of((nint)pointer);
            wl_proxy_marshal_array_flags(proxy, opcode, null, wl_proxy_get_version(proxy), 0, &argument);
        }
    }

    public static byte[] Utf8(string text)
    {
        byte[] bytes = new byte[Encoding.UTF8.GetByteCount(text) + 1];
        Encoding.UTF8.GetBytes(text, bytes);
        return bytes;
    }

    public static string? Text(byte* text) => text == null ? null : Marshal.PtrToStringUTF8((nint)text);

    /// <summary>Whether the C string <paramref name="name"/> is <paramref name="want"/>, read no further than its
    /// end.</summary>
    public static bool Is(byte* name, ReadOnlySpan<byte> want)
    {
        if (name == null)
        {
            return false;
        }

        for (int i = 0; i < want.Length; i++)
        {
            if (name[i] != want[i])
            {
                return false; // a shorter name stops here, at its terminator
            }
        }

        return name[want.Length] == 0;
    }

    /// <summary>
    /// An interface of a protocol libwayland doesn't carry, from "name:signature" for each request and event. Kept
    /// for the life of the process.
    /// </summary>
    public static WlInterface* Interface(string name, int version, string[] requests, string[] events)
    {
        var made = (WlInterface*)NativeMemory.AllocZeroed((nuint)sizeof(WlInterface));
        made->Name = Native(name);
        made->Version = version;
        made->MethodCount = requests.Length;
        made->Methods = Messages(requests);
        made->EventCount = events.Length;
        made->Events = Messages(events);
        return made;
    }

    /// <summary>
    /// Names the interface of the object event <paramref name="eventIndex"/> of <paramref name="of"/> makes with its
    /// one argument (a new_id), which libwayland needs to make the object's proxy.
    /// </summary>
    public static void EventMakes(WlInterface* of, int eventIndex, WlInterface* made)
    {
        var types = (void**)NativeMemory.AllocZeroed(1, (nuint)sizeof(void*));
        types[0] = made;
        of->Events[eventIndex].Types = types;
    }

    // Every argument's interface unknown: libwayland needs one only for an object an event makes.
    private static readonly void** NoTypes = (void**)NativeMemory.AllocZeroed(16, (nuint)sizeof(void*));

    private static WlMessage* Messages(string[] messages)
    {
        var made = (WlMessage*)NativeMemory.AllocZeroed((nuint)Math.Max(1, messages.Length), (nuint)sizeof(WlMessage));
        for (int i = 0; i < messages.Length; i++)
        {
            int colon = messages[i].IndexOf(':');
            made[i].Name = Native(messages[i][..colon]);
            made[i].Signature = Native(messages[i][(colon + 1)..]);
            made[i].Types = NoTypes;
        }

        return made;
    }

    private static byte* Native(string text)
    {
        byte[] bytes = Utf8(text);
        var made = (byte*)NativeMemory.Alloc((nuint)bytes.Length);
        bytes.CopyTo(new Span<byte>(made, bytes.Length));
        return made;
    }
}
