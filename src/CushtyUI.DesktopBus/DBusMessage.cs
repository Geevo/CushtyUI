using System.Text;

namespace CushtyUI.DesktopBus;

/// <summary>A D-Bus type's code in a signature, as the specification writes them.</summary>
public static class DBusType
{
    /// <summary>No more values: the end of a message or a container.</summary>
    public const int Invalid = 0;
    public const int Byte = 'y';
    public const int Boolean = 'b';
    public const int Int16 = 'n';
    public const int UInt16 = 'q';
    public const int Int32 = 'i';
    public const int UInt32 = 'u';
    public const int Int64 = 'x';
    public const int UInt64 = 't';
    public const int Double = 'd';
    public const int String = 's';
    public const int ObjectPath = 'o';
    public const int Signature = 'g';
    public const int Array = 'a';
    public const int Variant = 'v';

    /// <summary>
    /// A file descriptor passed with the message: in the body, its index among those the message came with.
    /// </summary>
    public const int UnixFd = 'h';

    /// <summary>A struct, which a signature writes as its members in brackets.</summary>
    public const int Struct = 'r';

    /// <summary>A dictionary's entry, which a signature writes as its key and value in braces.</summary>
    public const int DictEntry = 'e';

    /// <summary>The boundary a value of this type starts on, or 0 for a code that isn't a type's first.</summary>
    internal static int Alignment(int code)
    {
        return code switch
        {
            Byte or Signature or Variant => 1,
            Int16 or UInt16 => 2,
            Boolean or Int32 or UInt32 or String or ObjectPath or Array or UnixFd => 4,
            Int64 or UInt64 or Double or Struct or DictEntry or '(' or '{' => 8,
            _ => 0,
        };
    }
}

/// <summary>What a message is: a call, its answer, an error in its place, or a signal to whoever listens.</summary>
public enum DBusMessageKind : byte
{
    MethodCall = 1,
    MethodReturn = 2,
    Error = 3,
    Signal = 4,
}

/// <summary>
/// One D-Bus message: its header's fields and its arguments as marshalled bytes, written with a
/// <see cref="DBusWriter"/> and read with a <see cref="DBusReader"/>.
/// </summary>
public sealed class DBusMessage
{
    /// <summary>The longest signature the protocol allows.</summary>
    internal const int MaxSignature = 255;

    private byte[] _body = new byte[128];

    private DBusMessage(DBusMessageKind kind)
    {
        Kind = kind;
    }

    public DBusMessageKind Kind { get; }

    /// <summary>The object a call is for, or a signal is from.</summary>
    public string? Path { get; internal set; }

    public string? Interface { get; internal set; }

    /// <summary>The method's or the signal's name.</summary>
    public string? Member { get; internal set; }

    /// <summary>An error's name, such as <c>org.freedesktop.DBus.Error.UnknownMethod</c>.</summary>
    public string? ErrorName { get; internal set; }

    /// <summary>The connection the message is for; none for a signal to everyone.</summary>
    public string? Destination { get; internal set; }

    /// <summary>The connection it came from, which the bus fills in.</summary>
    public string? Sender { get; internal set; }

    /// <summary>This message's number on its connection, given when it is sent.</summary>
    public uint Serial { get; internal set; }

    /// <summary>For an answer, the <see cref="Serial"/> of the call it answers.</summary>
    public uint ReplySerial { get; internal set; }

    /// <summary>A call whose sender wants no answer.</summary>
    public bool NoReplyExpected { get; internal set; }

    /// <summary>The types of its arguments.</summary>
    public string Signature => Encoding.ASCII.GetString(SignatureBytes, 0, SignatureLength);

    internal byte[] SignatureBytes { get; } = new byte[MaxSignature];

    internal int SignatureLength { get; set; }

    internal byte[] Body => _body;

    internal int BodyLength { get; set; }

    /// <summary>Whether the bytes are big-endian, as a message from another machine's kind may be.</summary>
    internal bool BigEndian { get; set; }

    public static DBusMessage MethodCall(string? destination, string path, string? interfaceName, string member)
    {
        return new DBusMessage(DBusMessageKind.MethodCall)
        {
            Destination = destination,
            Path = path,
            Interface = interfaceName,
            Member = member,
        };
    }

    /// <summary>The answer to a call, for whoever sent it.</summary>
    public static DBusMessage MethodReturn(DBusMessage call)
    {
        return new DBusMessage(DBusMessageKind.MethodReturn)
        {
            Destination = call.Sender,
            ReplySerial = call.Serial,
            NoReplyExpected = true,
        };
    }

    /// <summary>An error in place of an answer, its one argument the text.</summary>
    public static DBusMessage Error(DBusMessage call, string name, string text)
    {
        var error = new DBusMessage(DBusMessageKind.Error)
        {
            Destination = call.Sender,
            ReplySerial = call.Serial,
            ErrorName = name,
            NoReplyExpected = true,
        };
        var writer = new DBusWriter();
        writer.Begin(error);
        writer.String(text);
        return error;
    }

    public static DBusMessage Signal(string path, string interfaceName, string member)
    {
        return new DBusMessage(DBusMessageKind.Signal)
        {
            Path = path,
            Interface = interfaceName,
            Member = member,
            NoReplyExpected = true,
        };
    }

    /// <summary>A message as it came off the wire, its fields still to fill in.</summary>
    internal static DBusMessage Received(DBusMessageKind kind, ReadOnlySpan<byte> body, bool bigEndian)
    {
        var message = new DBusMessage(kind) { BigEndian = bigEndian };
        message.Reserve(body.Length);
        body.CopyTo(message._body);
        message.BodyLength = body.Length;
        return message;
    }

    /// <summary>Room for <paramref name="more"/> bytes after the body so far.</summary>
    internal void Reserve(int more)
    {
        int needed = BodyLength + more;
        if (needed > _body.Length)
        {
            Array.Resize(ref _body, Math.Max(needed, _body.Length * 2));
        }
    }
}
