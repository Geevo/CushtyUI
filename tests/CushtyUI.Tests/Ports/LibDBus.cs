using System.Runtime.InteropServices;

namespace CushtyUI.Tests.Ports;

/// <summary>
/// libdbus, the reference D-Bus library, as the tests bind it to compare CushtyUI.DesktopBus with: it builds a
/// message through its own iterators and gives the bytes it would send. It is the system's
/// (<c>libdbus-1.so.3</c>), not part of CushtyUI's native build, so a test is skipped where it isn't installed.
/// </summary>
internal static unsafe partial class LibDBus
{
    private const string Library = "libdbus-1.so.3";

    /// <summary>DBusMessageIter is 72 bytes on 64-bit; 128 leaves room. Must not move while in use.</summary>
    [StructLayout(LayoutKind.Sequential, Size = 128)]
    private readonly struct Iter
    {
        private readonly nint _first;
    }

    [LibraryImport(Library)]
    private static partial nint dbus_message_new_method_call(byte* destination, byte* path, byte* iface, byte* method);

    [LibraryImport(Library)]
    private static partial nint dbus_message_new_method_return(nint call);

    [LibraryImport(Library)]
    private static partial nint dbus_message_new_error(nint call, byte* name, byte* message);

    [LibraryImport(Library)]
    private static partial nint dbus_message_new_signal(byte* path, byte* iface, byte* name);

    [LibraryImport(Library)]
    private static partial void dbus_message_set_serial(nint message, uint serial);

    [LibraryImport(Library)]
    private static partial int dbus_message_set_sender(nint message, byte* sender);

    [LibraryImport(Library)]
    private static partial void dbus_message_set_no_reply(nint message, int noReply);

    [LibraryImport(Library)]
    private static partial int dbus_message_marshal(nint message, byte** bytes, int* length);

    [LibraryImport(Library)]
    private static partial void dbus_free(void* memory);

    [LibraryImport(Library)]
    private static partial void dbus_message_unref(nint message);

    [LibraryImport(Library)]
    private static partial void dbus_message_iter_init_append(nint message, Iter* iterator);

    [LibraryImport(Library)]
    private static partial int dbus_message_iter_append_basic(Iter* iterator, int type, void* value);

    [LibraryImport(Library)]
    private static partial int dbus_message_iter_open_container(Iter* iterator, int type, byte* signature, Iter* child);

    [LibraryImport(Library)]
    private static partial int dbus_message_iter_close_container(Iter* iterator, Iter* child);

    /// <summary>Whether libdbus can be loaded here.</summary>
    public static bool Available { get; } = NativeLibrary.TryLoad(Library, out _);

    /// <summary>Skips the running test where libdbus isn't installed.</summary>
    public static void Require()
    {
        if (!Available)
        {
            Skip.Test($"no {Library} to compare with");
        }
    }

    private static byte* Utf8(string? text)
    {
        return text == null ? null : (byte*)Marshal.StringToCoTaskMemUTF8(text);
    }

    private static void Free(byte* utf8)
    {
        Marshal.FreeCoTaskMem((nint)utf8);
    }

    /// <summary>One libdbus message, appended to as CushtyUI.DesktopBus's writer is.</summary>
    public sealed class Message : IDisposable
    {
        private const int MaxDepth = 32;
        private readonly Iter* _iterators = (Iter*)NativeMemory.AllocZeroed((nuint)(MaxDepth * sizeof(Iter)));
        private int _top;

        private Message(nint handle)
        {
            Handle = handle;
            dbus_message_iter_init_append(handle, _iterators);
        }

        private nint Handle { get; }

        public static Message MethodCall(string? destination, string path, string? interfaceName, string member)
        {
            byte* destinationText = Utf8(destination);
            byte* pathText = Utf8(path);
            byte* interfaceText = Utf8(interfaceName);
            byte* memberText = Utf8(member);
            nint handle = dbus_message_new_method_call(destinationText, pathText, interfaceText, memberText);
            Free(destinationText);
            Free(pathText);
            Free(interfaceText);
            Free(memberText);
            return new Message(handle);
        }

        public static Message Signal(string path, string interfaceName, string member)
        {
            byte* pathText = Utf8(path);
            byte* interfaceText = Utf8(interfaceName);
            byte* memberText = Utf8(member);
            nint handle = dbus_message_new_signal(pathText, interfaceText, memberText);
            Free(pathText);
            Free(interfaceText);
            Free(memberText);
            return new Message(handle);
        }

        /// <summary>The answer to a call that came from <paramref name="sender"/> with a serial.</summary>
        public static Message MethodReturn(string sender, uint callSerial)
        {
            using Message call = Call(sender, callSerial);
            return new Message(dbus_message_new_method_return(call.Handle));
        }

        public static Message Error(string sender, uint callSerial, string name, string text)
        {
            using Message call = Call(sender, callSerial);
            byte* nameText = Utf8(name);
            byte* messageText = Utf8(text);
            nint handle = dbus_message_new_error(call.Handle, nameText, messageText);
            Free(nameText);
            Free(messageText);
            return new Message(handle);
        }

        private static Message Call(string sender, uint serial)
        {
            Message call = MethodCall(null, "/", null, "Call");
            byte* senderText = Utf8(sender);
            dbus_message_set_sender(call.Handle, senderText);
            Free(senderText);
            dbus_message_set_serial(call.Handle, serial);
            return call;
        }

        public void NoReply()
        {
            dbus_message_set_no_reply(Handle, 1);
        }

        public void Basic(int type, object value)
        {
            Iter* top = _iterators + _top;
            switch (value)
            {
                case string text:
                    {
                        byte* utf8 = Utf8(text);
                        dbus_message_iter_append_basic(top, type, &utf8);
                        Free(utf8);
                        break;
                    }

                case bool flag:
                    {
                        uint dbusBool = flag ? 1u : 0u; // dbus_bool_t is 32 bits
                        dbus_message_iter_append_basic(top, type, &dbusBool);
                        break;
                    }

                case byte number:
                    dbus_message_iter_append_basic(top, type, &number);
                    break;
                case short number:
                    dbus_message_iter_append_basic(top, type, &number);
                    break;
                case ushort number:
                    dbus_message_iter_append_basic(top, type, &number);
                    break;
                case int number:
                    dbus_message_iter_append_basic(top, type, &number);
                    break;
                case uint number:
                    dbus_message_iter_append_basic(top, type, &number);
                    break;
                case long number:
                    dbus_message_iter_append_basic(top, type, &number);
                    break;
                case ulong number:
                    dbus_message_iter_append_basic(top, type, &number);
                    break;
                case double number:
                    dbus_message_iter_append_basic(top, type, &number);
                    break;
                default:
                    throw new ArgumentException($"{value.GetType()} is not a D-Bus basic value.");
            }
        }

        public void Open(int type, string? signature)
        {
            byte* utf8Signature = Utf8(signature);
            dbus_message_iter_open_container(_iterators + _top, type, utf8Signature, _iterators + _top + 1);
            Free(utf8Signature);
            _top++;
        }

        public void Close()
        {
            _top--;
            dbus_message_iter_close_container(_iterators + _top, _iterators + _top + 1);
        }

        /// <summary>The bytes libdbus would send for the message, given a serial.</summary>
        public byte[] Marshal(uint serial)
        {
            dbus_message_set_serial(Handle, serial);
            byte* bytes;
            int length;
            if (dbus_message_marshal(Handle, &bytes, &length) == 0)
            {
                throw new InvalidOperationException("libdbus could not marshal the message.");
            }

            byte[] copy = new ReadOnlySpan<byte>(bytes, length).ToArray();
            dbus_free(bytes);
            return copy;
        }

        public void Dispose()
        {
            dbus_message_unref(Handle);
            NativeMemory.Free(_iterators);
        }
    }
}
