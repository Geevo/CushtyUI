using System.Runtime.InteropServices;

namespace GpuCs.Platform.AtSpi;

// libdbus-1 (the reference D-Bus library, C). Only what the AT-SPI bridge needs. Strings are UTF-8;
// the generator emits no marshalling stubs for the pointer-only signatures, so this is NativeAOT-safe.
internal static unsafe partial class DBus
{
    private const string Lib = "libdbus-1.so.3";

    public const int BusSession = 0;
    public const int MessageMethodCall = 1, MessageMethodReturn = 2, MessageError = 3, MessageSignal = 4;
    public const int DispatchDataRemains = 0;
    public const int HandlerHandled = 0, HandlerNotYetHandled = 1;

    public const int TypeInvalid = 0, TypeByte = 'y', TypeBoolean = 'b', TypeInt16 = 'n', TypeUInt16 = 'q', TypeInt32 = 'i',
        TypeUInt32 = 'u', TypeInt64 = 'x', TypeUInt64 = 't', TypeDouble = 'd', TypeString = 's', TypeObjectPath = 'o',
        TypeSignature = 'g', TypeArray = 'a', TypeVariant = 'v', TypeStruct = 'r', TypeDictEntry = 'e';

    /// <summary>DBusError is four pointer-sized fields; 64 bytes leaves room.</summary>
    [StructLayout(LayoutKind.Sequential, Size = 64)]
    public struct Error
    {
        public byte* Name;
        public byte* Message;
    }

    /// <summary>DBusMessageIter is 72 bytes on 64-bit; 128 leaves room. Must not move while in use.</summary>
    [StructLayout(LayoutKind.Sequential, Size = 128)]
    public struct Iter { private nint _first; }

    [LibraryImport(Lib)] public static partial int dbus_threads_init_default();
    [LibraryImport(Lib)] public static partial void dbus_error_init(Error* error);
    [LibraryImport(Lib)] public static partial void dbus_error_free(Error* error);
    [LibraryImport(Lib)] public static partial int dbus_error_is_set(Error* error);

    [LibraryImport(Lib)] public static partial nint dbus_bus_get_private(int type, Error* error);
    [LibraryImport(Lib)] public static partial nint dbus_connection_open_private(byte* address, Error* error);
    [LibraryImport(Lib)] public static partial int dbus_bus_register(nint connection, Error* error);
    [LibraryImport(Lib)] public static partial byte* dbus_bus_get_unique_name(nint connection);
    [LibraryImport(Lib)] public static partial void dbus_bus_add_match(nint connection, byte* rule, Error* error);
    [LibraryImport(Lib)] public static partial void dbus_connection_set_exit_on_disconnect(nint connection, int exit);
    [LibraryImport(Lib)] public static partial void dbus_connection_close(nint connection);
    [LibraryImport(Lib)] public static partial void dbus_connection_unref(nint connection);
    [LibraryImport(Lib)] public static partial int dbus_connection_get_is_connected(nint connection);
    [LibraryImport(Lib)] public static partial int dbus_connection_get_unix_fd(nint connection, int* fd);
    [LibraryImport(Lib)] public static partial int dbus_connection_read_write(nint connection, int timeoutMs);
    [LibraryImport(Lib)] public static partial int dbus_connection_dispatch(nint connection);
    [LibraryImport(Lib)] public static partial int dbus_connection_get_dispatch_status(nint connection);
    [LibraryImport(Lib)] public static partial void dbus_connection_flush(nint connection);
    [LibraryImport(Lib)] public static partial int dbus_connection_send(nint connection, nint message, uint* serial);
    [LibraryImport(Lib)] public static partial nint dbus_connection_send_with_reply_and_block(nint connection, nint message, int timeoutMs, Error* error);
    [LibraryImport(Lib)] public static partial int dbus_connection_add_filter(nint connection, delegate* unmanaged<nint, nint, nint, int> filter, nint userData, nint freeUserData);

    [LibraryImport(Lib)] public static partial nint dbus_message_new_method_call(byte* destination, byte* path, byte* iface, byte* method);
    [LibraryImport(Lib)] public static partial nint dbus_message_new_method_return(nint call);
    [LibraryImport(Lib)] public static partial nint dbus_message_new_error(nint call, byte* name, byte* message);
    [LibraryImport(Lib)] public static partial nint dbus_message_new_signal(byte* path, byte* iface, byte* name);
    [LibraryImport(Lib)] public static partial void dbus_message_unref(nint message);
    [LibraryImport(Lib)] public static partial int dbus_message_get_type(nint message);
    [LibraryImport(Lib)] public static partial byte* dbus_message_get_path(nint message);
    [LibraryImport(Lib)] public static partial byte* dbus_message_get_interface(nint message);
    [LibraryImport(Lib)] public static partial byte* dbus_message_get_member(nint message);
    [LibraryImport(Lib)] public static partial byte* dbus_message_get_signature(nint message);
    [LibraryImport(Lib)] public static partial int dbus_message_get_no_reply(nint message);

    [LibraryImport(Lib)] public static partial int dbus_message_iter_init(nint message, Iter* iter);
    [LibraryImport(Lib)] public static partial int dbus_message_iter_get_arg_type(Iter* iter);
    [LibraryImport(Lib)] public static partial void dbus_message_iter_get_basic(Iter* iter, void* value);
    [LibraryImport(Lib)] public static partial int dbus_message_iter_next(Iter* iter);
    [LibraryImport(Lib)] public static partial void dbus_message_iter_recurse(Iter* iter, Iter* sub);
    [LibraryImport(Lib)] public static partial void dbus_message_iter_init_append(nint message, Iter* iter);
    [LibraryImport(Lib)] public static partial int dbus_message_iter_append_basic(Iter* iter, int type, void* value);
    [LibraryImport(Lib)] public static partial int dbus_message_iter_open_container(Iter* iter, int type, byte* signature, Iter* sub);
    [LibraryImport(Lib)] public static partial int dbus_message_iter_close_container(Iter* iter, Iter* sub);

    /// <summary>A null-terminated UTF-8 copy on the native heap; free with <see cref="Free"/>.</summary>
    public static byte* Utf8(string s) => (byte*)Marshal.StringToCoTaskMemUTF8(s);

    public static void Free(byte* p) => Marshal.FreeCoTaskMem((nint)p);

    public static string? Str(byte* p) => p == null ? null : Marshal.PtrToStringUTF8((nint)p);
}

internal static unsafe partial class Libc
{
    public const short PollIn = 1, PollErr = 8, PollHup = 16, PollNval = 32;

    [StructLayout(LayoutKind.Sequential)]
    public struct PollFd { public int Fd; public short Events; public short Revents; }

    [LibraryImport("libc", SetLastError = true)] public static partial int poll(PollFd* fds, nuint count, int timeoutMs);
    [LibraryImport("libc", SetLastError = true)] public static partial int eventfd(uint initial, int flags);
    [LibraryImport("libc", SetLastError = true)] public static partial nint write(int fd, void* buffer, nuint count);
    [LibraryImport("libc", SetLastError = true)] public static partial nint read(int fd, void* buffer, nuint count);
    [LibraryImport("libc")] public static partial int close(int fd);
}
