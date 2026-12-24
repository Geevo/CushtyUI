using System.Buffers.Binary;
using System.Text;

namespace CushtyUI.DesktopBus;

/// <summary>
/// Reads a message's arguments in order, by its signature. A value of another type than asked for throws
/// <see cref="ArgumentException"/>; bytes that don't hold what the signature says throw
/// <see cref="InvalidDataException"/>, as a message from another process may be anything. A reader is reused
/// from message to message.
/// </summary>
public sealed class DBusReader
{
    private const int MaxDepth = 32;

    // How deep a value may nest while it is passed over: the protocol's limit, arrays and structs together.
    private const int MaxNesting = 64;

    // Where the reader stands at each depth: in a signature (the message's, or a variant's own in the body), and
    // in the body up to an end (an array's, or the message's).
    private readonly byte[]?[] _signatures = new byte[]?[MaxDepth];
    private readonly int[] _signaturePositions = new int[MaxDepth];
    private readonly int[] _signatureEnds = new int[MaxDepth];
    private readonly int[] _positions = new int[MaxDepth];
    private readonly int[] _ends = new int[MaxDepth];
    private readonly bool[] _arrays = new bool[MaxDepth];
    private DBusMessage _message = null!;
    private int _depth;

    /// <summary>Starts at <paramref name="message"/>'s first argument.</summary>
    public void Begin(DBusMessage message)
    {
        Begin(message, message.SignatureBytes, message.SignatureLength);
    }

    /// <summary>Starts at the first byte of a message's body, read by a signature other than the message's.</summary>
    internal void Begin(DBusMessage message, byte[] signature, int signatureLength)
    {
        _message = message;
        _depth = 0;
        _signatures[0] = signature;
        _signaturePositions[0] = 0;
        _signatureEnds[0] = signatureLength;
        _positions[0] = 0;
        _ends[0] = message.BodyLength;
        _arrays[0] = false;
    }

    /// <summary>How far into the body the reader is.</summary>
    internal int Position => _positions[_depth];

    /// <summary>
    /// The type of the value the reader is at, a <see cref="DBusType"/>; <see cref="DBusType.Invalid"/> at the end
    /// of the message or of the container it is in.
    /// </summary>
    public int Type
    {
        get
        {
            bool ended = _arrays[_depth]
                ? _positions[_depth] >= _ends[_depth]
                : _signaturePositions[_depth] >= _signatureEnds[_depth];
            if (ended)
            {
                return DBusType.Invalid;
            }

            byte code = _signatures[_depth]![_signaturePositions[_depth]];
            return code switch
            {
                (byte)'(' => DBusType.Struct,
                (byte)'{' => DBusType.DictEntry,
                _ => code,
            };
        }
    }

    public byte Byte()
    {
        return Fixed(DBusType.Byte, 1)[0];
    }

    public bool Bool()
    {
        return ToUInt32(Fixed(DBusType.Boolean, 4)) != 0;
    }

    public short Int16()
    {
        return (short)ToUInt16(Fixed(DBusType.Int16, 2));
    }

    public ushort UInt16()
    {
        return ToUInt16(Fixed(DBusType.UInt16, 2));
    }

    public int Int32()
    {
        return (int)ToUInt32(Fixed(DBusType.Int32, 4));
    }

    public uint UInt32()
    {
        return ToUInt32(Fixed(DBusType.UInt32, 4));
    }

    /// <summary>A file descriptor's place among those the message came with (<see cref="DBusConnection.TryTakeFd"/>).
    /// </summary>
    public uint UnixFd()
    {
        return ToUInt32(Fixed(DBusType.UnixFd, 4));
    }

    public long Int64()
    {
        return (long)ToUInt64(Fixed(DBusType.Int64, 8));
    }

    public ulong UInt64()
    {
        return ToUInt64(Fixed(DBusType.UInt64, 8));
    }

    /// <summary>A double, or a 32-bit integer in its place: values arrive as whatever the sender chose.</summary>
    public double Double()
    {
        int type = Type;
        if (type == DBusType.Int32)
        {
            return Int32();
        }

        if (type == DBusType.UInt32)
        {
            return UInt32();
        }

        return BitConverter.UInt64BitsToDouble(ToUInt64(Fixed(DBusType.Double, 8)));
    }

    /// <summary>A string, an object path or a signature.</summary>
    public string String()
    {
        int type = Type;
        if (type is not DBusType.String and not DBusType.ObjectPath and not DBusType.Signature)
        {
            Expect(DBusType.String);
        }

        ref int position = ref _positions[_depth];
        int length = TextLength(type, ref position, _ends[_depth]);
        string text = Encoding.UTF8.GetString(_message.Body, position, length);
        position += length + 1;
        Advance();
        return text;
    }

    /// <summary>Steps into the container the reader is at: an array, struct, dictionary entry or variant.</summary>
    public void Enter()
    {
        if (_depth + 1 >= MaxDepth)
        {
            throw new ArgumentException("D-Bus message nested too deeply.");
        }

        int type = Type;
        byte[] signature = _signatures[_depth]!;
        int signaturePosition = _signaturePositions[_depth];
        int position = _positions[_depth];
        int end = _ends[_depth];
        int child = _depth + 1;
        switch (type)
        {
            case DBusType.Array:
                {
                    int elementEnd = TypeEnd(signature, signaturePosition + 1, _signatureEnds[_depth], 0);
                    int length = ArrayLength(ref position, end, signature[signaturePosition + 1]);
                    _signatures[child] = signature;
                    _signaturePositions[child] = signaturePosition + 1;
                    _signatureEnds[child] = elementEnd;
                    _ends[child] = position + length;
                    _arrays[child] = true;
                    break;
                }

            case DBusType.Struct:
            case DBusType.DictEntry:
                {
                    int closing = TypeEnd(signature, signaturePosition, _signatureEnds[_depth], 0) - 1;
                    position = Aligned(position, 8, end);
                    _signatures[child] = signature;
                    _signaturePositions[child] = signaturePosition + 1;
                    _signatureEnds[child] = closing;
                    _ends[child] = end;
                    _arrays[child] = false;
                    break;
                }

            case DBusType.Variant:
                {
                    int length = TextLength(DBusType.Signature, ref position, end);
                    int held = TypeEnd(_message.Body, position, position + length, 0);
                    if (held != position + length)
                    {
                        throw new InvalidDataException("A D-Bus variant holds one value.");
                    }

                    _signatures[child] = _message.Body;
                    _signaturePositions[child] = position;
                    _signatureEnds[child] = position + length;
                    position += length + 1;
                    _ends[child] = end;
                    _arrays[child] = false;
                    break;
                }

            default:
                throw new ArgumentException($"expected a D-Bus container, found '{TypeName(type)}'");
        }

        _positions[child] = position;
        _depth = child;
    }

    /// <summary>Leaves the container the reader is in, whatever of it is unread, and moves past it.</summary>
    public void Leave()
    {
        if (_depth == 0)
        {
            throw new InvalidOperationException("The D-Bus reader is in no container.");
        }

        int position;
        if (_arrays[_depth])
        {
            position = _ends[_depth];
        }
        else
        {
            position = _positions[_depth];
            int signaturePosition = _signaturePositions[_depth];
            while (signaturePosition < _signatureEnds[_depth])
            {
                byte[] signature = _signatures[_depth]!;
                Skip(signature, ref signaturePosition, _signatureEnds[_depth], ref position, _ends[_depth], 0);
            }
        }

        _depth--;
        _positions[_depth] = position;
        Advance();
    }

    // Past the value just read: on in the signature, but for an array, whose element's type stays where it is.
    private void Advance()
    {
        if (_arrays[_depth])
        {
            return;
        }

        _signaturePositions[_depth] = TypeEnd(
            _signatures[_depth]!, _signaturePositions[_depth], _signatureEnds[_depth], 0);
    }

    private void Expect(int type)
    {
        int actual = Type;
        if (actual != type)
        {
            throw new ArgumentException($"expected D-Bus type '{(char)type}', found '{TypeName(actual)}'");
        }
    }

    private static char TypeName(int type)
    {
        return type == DBusType.Invalid ? '-' : (char)type;
    }

    // A value of a fixed size, which is also the boundary it starts on.
    private ReadOnlySpan<byte> Fixed(int type, int size)
    {
        Expect(type);
        ref int position = ref _positions[_depth];
        position = Aligned(position, size, _ends[_depth]);
        if (size > _ends[_depth] - position)
        {
            throw new InvalidDataException("A D-Bus value runs past the end of its message.");
        }

        ReadOnlySpan<byte> bytes = _message.Body.AsSpan(position, size);
        position += size;
        Advance();
        return bytes;
    }

    private ushort ToUInt16(ReadOnlySpan<byte> bytes)
    {
        return _message.BigEndian
            ? BinaryPrimitives.ReadUInt16BigEndian(bytes)
            : BinaryPrimitives.ReadUInt16LittleEndian(bytes);
    }

    private uint ToUInt32(ReadOnlySpan<byte> bytes)
    {
        return _message.BigEndian
            ? BinaryPrimitives.ReadUInt32BigEndian(bytes)
            : BinaryPrimitives.ReadUInt32LittleEndian(bytes);
    }

    private ulong ToUInt64(ReadOnlySpan<byte> bytes)
    {
        return _message.BigEndian
            ? BinaryPrimitives.ReadUInt64BigEndian(bytes)
            : BinaryPrimitives.ReadUInt64LittleEndian(bytes);
    }

    private static int Aligned(int position, int boundary, int end)
    {
        int aligned = (position + boundary - 1) & -boundary;
        if (aligned > end)
        {
            throw new InvalidDataException("A D-Bus value runs past the end of its message.");
        }

        return aligned;
    }

    // The length of a string, object path or signature at a position, which is moved to its first byte. The
    // bytes and the zero after them are inside the end.
    private int TextLength(int type, ref int position, int end)
    {
        long length;
        if (type == DBusType.Signature)
        {
            if (position >= end)
            {
                throw new InvalidDataException("A D-Bus signature runs past the end of its message.");
            }

            length = _message.Body[position];
            position++;
        }
        else
        {
            position = Aligned(position, 4, end);
            if (4 > end - position)
            {
                throw new InvalidDataException("A D-Bus string runs past the end of its message.");
            }

            length = ToUInt32(_message.Body.AsSpan(position, 4));
            position += 4;
        }

        if (length + 1 > end - position || _message.Body[position + (int)length] != 0)
        {
            throw new InvalidDataException("A D-Bus string runs past the end of its message.");
        }

        return (int)length;
    }

    // An array's length in bytes, with the position moved to its first element.
    private int ArrayLength(ref int position, int end, byte elementCode)
    {
        position = Aligned(position, 4, end);
        if (4 > end - position)
        {
            throw new InvalidDataException("A D-Bus array runs past the end of its message.");
        }

        uint length = ToUInt32(_message.Body.AsSpan(position, 4));
        position += 4;
        position = Aligned(position, DBusType.Alignment(elementCode), end);
        if (length > DBusWriter.MaxArray || length > end - position)
        {
            throw new InvalidDataException("A D-Bus array runs past the end of its message.");
        }

        return (int)length;
    }

    /// <summary>Where the single complete type at a place in a signature ends.</summary>
    internal static int TypeEnd(byte[] signature, int position, int end, int nesting)
    {
        if (position >= end || nesting > MaxNesting)
        {
            throw new InvalidDataException("A D-Bus signature is cut short or nested too deeply.");
        }

        byte code = signature[position];
        switch (code)
        {
            case (byte)'a':
                return TypeEnd(signature, position + 1, end, nesting + 1);

            case (byte)'(':
            case (byte)'{':
                {
                    byte closing = code == '(' ? (byte)')' : (byte)'}';
                    int member = position + 1;
                    while (member < end && signature[member] != closing)
                    {
                        member = TypeEnd(signature, member, end, nesting + 1);
                    }

                    if (member >= end || member == position + 1)
                    {
                        throw new InvalidDataException("A D-Bus signature has a struct that is empty or not closed.");
                    }

                    return member + 1;
                }

            default:
                if (DBusType.Alignment(code) == 0 || code is (byte)'r' or (byte)'e')
                {
                    throw new InvalidDataException($"'{(char)code}' is not a D-Bus type.");
                }

                return position + 1;
        }
    }

    // Passes over one value: on in the signature and in the body.
    private void Skip(
        byte[] signature, ref int signaturePosition, int signatureEnd, ref int position, int end, int nesting)
    {
        if (signaturePosition >= signatureEnd || nesting > MaxNesting)
        {
            throw new InvalidDataException("A D-Bus value is cut short or nested too deeply.");
        }

        byte code = signature[signaturePosition];
        switch (code)
        {
            case (byte)'a':
                {
                    int elementEnd = TypeEnd(signature, signaturePosition + 1, signatureEnd, nesting);
                    int length = ArrayLength(ref position, end, signature[signaturePosition + 1]);
                    position += length;
                    signaturePosition = elementEnd;
                    break;
                }

            case (byte)'(':
            case (byte)'{':
                {
                    int closing = TypeEnd(signature, signaturePosition, signatureEnd, nesting) - 1;
                    position = Aligned(position, 8, end);
                    signaturePosition++;
                    while (signaturePosition < closing)
                    {
                        Skip(signature, ref signaturePosition, closing, ref position, end, nesting + 1);
                    }

                    signaturePosition = closing + 1;
                    break;
                }

            case (byte)'v':
                {
                    int length = TextLength(DBusType.Signature, ref position, end);
                    int held = position;
                    int heldEnd = position + length;
                    position += length + 1;
                    Skip(_message.Body, ref held, heldEnd, ref position, end, nesting + 1);
                    if (held != heldEnd)
                    {
                        throw new InvalidDataException("A D-Bus variant holds one value.");
                    }

                    signaturePosition++;
                    break;
                }

            case (byte)'s':
            case (byte)'o':
            case (byte)'g':
                {
                    int length = TextLength(code, ref position, end);
                    position += length + 1;
                    signaturePosition++;
                    break;
                }

            default:
                {
                    int size = DBusType.Alignment(code);
                    if (size == 0 || code is (byte)'r' or (byte)'e')
                    {
                        throw new InvalidDataException($"'{(char)code}' is not a D-Bus type.");
                    }

                    position = Aligned(position, size, end);
                    if (size > end - position)
                    {
                        throw new InvalidDataException("A D-Bus value runs past the end of its message.");
                    }

                    position += size;
                    signaturePosition++;
                    break;
                }
        }
    }
}
