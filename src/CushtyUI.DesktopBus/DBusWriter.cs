using System.Buffers.Binary;
using System.Text;

namespace CushtyUI.DesktopBus;

/// <summary>
/// Appends arguments to a message in D-Bus's wire format, little-endian, each value on its type's boundary. The
/// message's signature is kept up as values go in. A writer is reused from message to message.
/// </summary>
public sealed class DBusWriter
{
    private const int MaxDepth = 32;

    // The longest array the protocol allows, in bytes.
    internal const int MaxArray = 1 << 26;

    private readonly int[] _kinds = new int[MaxDepth];
    private readonly int[] _lengthPositions = new int[MaxDepth];
    private readonly int[] _contentStarts = new int[MaxDepth];

    // Whether a value appended at this depth adds its type to the message's signature: not inside an array or a
    // variant, whose own signature already says what they hold.
    private readonly bool[] _recording = new bool[MaxDepth];
    private DBusMessage _message = null!;
    private int _depth;

    /// <summary>Starts appending to <paramref name="message"/>, after anything it already holds.</summary>
    public void Begin(DBusMessage message)
    {
        _message = message;
        _depth = 0;
        _recording[0] = true;
    }

    public void Byte(byte value)
    {
        Span<byte> bytes = Next(DBusType.Byte, 1);
        bytes[0] = value;
    }

    public void Bool(bool value)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(Next(DBusType.Boolean, 4), value ? 1u : 0u);
    }

    public void Int16(short value)
    {
        BinaryPrimitives.WriteInt16LittleEndian(Next(DBusType.Int16, 2), value);
    }

    public void UInt16(ushort value)
    {
        BinaryPrimitives.WriteUInt16LittleEndian(Next(DBusType.UInt16, 2), value);
    }

    public void Int32(int value)
    {
        BinaryPrimitives.WriteInt32LittleEndian(Next(DBusType.Int32, 4), value);
    }

    public void UInt32(uint value)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(Next(DBusType.UInt32, 4), value);
    }

    /// <summary>A file descriptor: its place among those the message is sent with
    /// (<see cref="DBusConnection.Call(DBusMessage, ReadOnlySpan{int}, int, out string?)"/>).</summary>
    public void UnixFd(uint index)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(Next(DBusType.UnixFd, 4), index);
    }

    public void Int64(long value)
    {
        BinaryPrimitives.WriteInt64LittleEndian(Next(DBusType.Int64, 8), value);
    }

    public void UInt64(ulong value)
    {
        BinaryPrimitives.WriteUInt64LittleEndian(Next(DBusType.UInt64, 8), value);
    }

    public void Double(double value)
    {
        BinaryPrimitives.WriteDoubleLittleEndian(Next(DBusType.Double, 8), value);
    }

    public void String(string text)
    {
        Text(DBusType.String, text);
    }

    public void ObjectPath(string path)
    {
        Text(DBusType.ObjectPath, path);
    }

    /// <summary>A signature as a value (type g), such as a variant carries.</summary>
    public void Signature(string signature)
    {
        Record(DBusType.Signature);
        WriteSignature(signature);
    }

    /// <summary>
    /// Opens an array (<see cref="DBusType.Array"/>, with its element's signature), a struct, a dictionary entry
    /// or a variant (<see cref="DBusType.Variant"/>, with what it holds's signature).
    /// </summary>
    public void Open(int type, string? signature = null)
    {
        if (_depth + 1 >= MaxDepth)
        {
            throw new InvalidOperationException("D-Bus message nested too deeply.");
        }

        bool recording = _recording[_depth];
        int lengthPosition = 0;
        switch (type)
        {
            case DBusType.Array:
                {
                    string element = signature ?? throw new ArgumentNullException(nameof(signature));
                    Record(DBusType.Array);
                    Record(element);
                    Align(4);
                    lengthPosition = _message.BodyLength;
                    Reserve(4).Clear();
                    _message.BodyLength += 4;
                    Align(DBusType.Alignment(element[0]));
                    recording = false;
                    break;
                }

            case DBusType.Struct:
                Record('(');
                Align(8);
                break;

            case DBusType.DictEntry:
                Record('{');
                Align(8);
                break;

            case DBusType.Variant:
                Record(DBusType.Variant);
                WriteSignature(signature ?? throw new ArgumentNullException(nameof(signature)));
                recording = false;
                break;

            default:
                throw new ArgumentException($"'{(char)type}' is not a D-Bus container.", nameof(type));
        }

        _depth++;
        _kinds[_depth] = type;
        _lengthPositions[_depth] = lengthPosition;
        _contentStarts[_depth] = _message.BodyLength;
        _recording[_depth] = recording;
    }

    public void Close()
    {
        int kind = _kinds[_depth];
        int lengthPosition = _lengthPositions[_depth];
        int length = _message.BodyLength - _contentStarts[_depth];
        _depth--;
        switch (kind)
        {
            case DBusType.Array:
                if (length > MaxArray)
                {
                    throw new InvalidOperationException("A D-Bus array holds at most 64 MiB.");
                }

                BinaryPrimitives.WriteUInt32LittleEndian(_message.Body.AsSpan(lengthPosition, 4), (uint)length);
                break;

            case DBusType.Struct:
                Record(')');
                break;

            case DBusType.DictEntry:
                Record('}');
                break;
        }
    }

    /// <summary>An object reference: (so) of bus name and path.</summary>
    public void Reference(string bus, string path)
    {
        Open(DBusType.Struct);
        String(bus);
        ObjectPath(path);
        Close();
    }

    public void VariantBool(bool value)
    {
        Open(DBusType.Variant, "b");
        Bool(value);
        Close();
    }

    public void VariantString(string text)
    {
        Open(DBusType.Variant, "s");
        String(text);
        Close();
    }

    public void VariantInt32(int value)
    {
        Open(DBusType.Variant, "i");
        Int32(value);
        Close();
    }

    public void VariantUInt32(uint value)
    {
        Open(DBusType.Variant, "u");
        UInt32(value);
        Close();
    }

    public void VariantDouble(double value)
    {
        Open(DBusType.Variant, "d");
        Double(value);
        Close();
    }

    public void VariantReference(string bus, string path)
    {
        Open(DBusType.Variant, "(so)");
        Reference(bus, path);
        Close();
    }

    /// <summary>An array with nothing in it, such as an empty a{sv} (the signature names the entry).</summary>
    public void EmptyArray(string elementSignature)
    {
        Open(DBusType.Array, elementSignature);
        Close();
    }

    /// <summary>Zero bytes up to the next multiple of <paramref name="boundary"/>.</summary>
    internal void Align(int boundary)
    {
        int padding = -_message.BodyLength & (boundary - 1);
        if (padding > 0)
        {
            Reserve(padding).Clear();
            _message.BodyLength += padding;
        }
    }

    // A value of a fixed size: its type recorded, its boundary padded to, its bytes handed back to fill.
    private Span<byte> Next(int type, int size)
    {
        Record(type);
        Align(size);
        Span<byte> bytes = Reserve(size);
        _message.BodyLength += size;
        return bytes;
    }

    private Span<byte> Reserve(int size)
    {
        _message.Reserve(size);
        return _message.Body.AsSpan(_message.BodyLength, size);
    }

    // A string or an object path: its length in bytes, its UTF-8, a zero. Text stops at a zero character, as it
    // did when libdbus was given it as a C string.
    private void Text(int type, string text)
    {
        Record(type);
        Align(4);
        ReadOnlySpan<char> characters = text;
        int zero = characters.IndexOf('\0');
        if (zero >= 0)
        {
            characters = characters[..zero];
        }

        int capacity = Encoding.UTF8.GetMaxByteCount(characters.Length);
        Span<byte> bytes = Reserve(4 + capacity + 1);
        int length = Encoding.UTF8.GetBytes(characters, bytes[4..]);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, (uint)length);
        bytes[4 + length] = 0;
        _message.BodyLength += 4 + length + 1;
    }

    // A signature on the wire: its length in one byte, its characters, a zero.
    private void WriteSignature(string signature)
    {
        if (signature.Length > DBusMessage.MaxSignature)
        {
            throw new ArgumentException("A D-Bus signature is at most 255 characters.", nameof(signature));
        }

        Span<byte> bytes = Reserve(signature.Length + 2);
        bytes[0] = (byte)signature.Length;
        for (int index = 0; index < signature.Length; index++)
        {
            bytes[1 + index] = (byte)signature[index];
        }

        bytes[1 + signature.Length] = 0;
        _message.BodyLength += signature.Length + 2;
    }

    private void Record(int code)
    {
        if (!_recording[_depth])
        {
            return;
        }

        if (_message.SignatureLength >= DBusMessage.MaxSignature)
        {
            throw new InvalidOperationException("A D-Bus message's signature is at most 255 characters.");
        }

        _message.SignatureBytes[_message.SignatureLength++] = (byte)code;
    }

    private void Record(string signature)
    {
        foreach (char code in signature)
        {
            Record(code);
        }
    }
}
