using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace CushtyUI.DesktopBus;

/// <summary>
/// A connection to a D-Bus message bus over a Unix socket: the EXTERNAL handshake, Hello, then messages out and
/// in. It is for one thread at a time: whoever calls it reads and writes the socket there and then. Nothing is
/// read until it is asked for, so a caller that waits on <see cref="Handle"/> decides when.
/// </summary>
public sealed unsafe partial class DBusConnection : IDisposable
{
    private const string BusName = "org.freedesktop.DBus";
    private const string BusPath = "/org/freedesktop/DBus";
    private const string PeerInterface = "org.freedesktop.DBus.Peer";

    // The protocol's limits on a message: its header's fields, and all of it.
    private const int MaxHeaderFields = 1 << 26;
    private const int MaxMessage = 1 << 27;
    private const int FixedHeader = 16;
    private const byte LittleEndian = (byte)'l';
    private const byte BigEndian = (byte)'B';
    private const byte ProtocolVersion = 1;
    private const byte NoReplyExpectedFlag = 0x1;

    // The header's fields, by the codes the specification gives them.
    private const byte FieldPath = 1;
    private const byte FieldInterface = 2;
    private const byte FieldMember = 3;
    private const byte FieldErrorName = 4;
    private const byte FieldReplySerial = 5;
    private const byte FieldDestination = 6;
    private const byte FieldSender = 7;
    private const byte FieldSignature = 8;
    private const byte FieldUnixFds = 9;

    // yyyyuua(yv): the header, read with the same reader as a body.
    private static readonly byte[] HeaderSignature = "yyyyuua(yv)"u8.ToArray();

    private readonly Queue<DBusMessage> _received = new();
    private readonly DBusWriter _writer = new();
    private readonly DBusReader _reader = new();
    private readonly DBusMessage _header = DBusMessage.Signal("/", "header.scratch", "Header");
    private int _socket;
    private byte[] _incoming = new byte[4096];
    private int _incomingLength;
    private bool _unixFds; // the bus agreed to pass file descriptors with messages
    private readonly Queue<int> _receivedFds = new();
    private uint _lastSerial;

    private DBusConnection(int socket)
    {
        _socket = socket;
    }

    /// <summary>The name the bus gave this connection, such as <c>:1.42</c>.</summary>
    public string UniqueName { get; private set; } = "";

    /// <summary>False once the bus has closed the connection or it has failed.</summary>
    public bool IsConnected => _socket >= 0;

    /// <summary>
    /// The system bus's address: <c>DBUS_SYSTEM_BUS_ADDRESS</c>, or the socket every Linux system keeps at
    /// <c>/run/dbus/system_bus_socket</c>.
    /// </summary>
    public static string SystemAddress =>
        Environment.GetEnvironmentVariable("DBUS_SYSTEM_BUS_ADDRESS") is { Length: > 0 } address
            ? address
            : "unix:path=/run/dbus/system_bus_socket";

    /// <summary>
    /// The next file descriptor the bus passed with a message, in the order they came; the caller owns it and
    /// closes it. False when none is waiting (or the connection didn't ask for them).
    /// </summary>
    public bool TryTakeFd(out int fd) => _receivedFds.TryDequeue(out fd);

    /// <summary>Closes a file descriptor taken with <see cref="TryTakeFd"/>.</summary>
    public static void CloseFd(int fd) => Native.close(fd);

    /// <summary>The socket's file descriptor, to wait on for something to read; -1 once closed.</summary>
    public int Handle => _socket;

    /// <summary>
    /// The session bus's address: <c>DBUS_SESSION_BUS_ADDRESS</c>, or the socket systemd keeps at
    /// <c>$XDG_RUNTIME_DIR/bus</c>; null with neither.
    /// </summary>
    public static string? SessionAddress
    {
        get
        {
            string? address = Environment.GetEnvironmentVariable("DBUS_SESSION_BUS_ADDRESS");
            if (!string.IsNullOrEmpty(address))
            {
                return address;
            }

            string? runtime = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
            return string.IsNullOrEmpty(runtime) ? null : $"unix:path={runtime}/bus";
        }
    }

    /// <summary>
    /// Connects to the bus at a D-Bus address (<c>unix:path=/run/user/1000/bus</c>, or several separated by
    /// semicolons, tried in turn), authenticates and says Hello. Null, with <paramref name="problem"/>, when none
    /// of it answers within <paramref name="timeoutMs"/>.
    /// </summary>
    public static DBusConnection? Open(
        string address, out string? problem, int timeoutMs = 3000, bool unixFds = false)
    {
        problem = $"no D-Bus address in '{address}' is a Unix socket";
        foreach (string one in address.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!TryParseUnixAddress(one, out byte[] socketPath))
            {
                continue;
            }

            int socket = Connect(socketPath, out problem);
            if (socket < 0)
            {
                continue;
            }

            var connection = new DBusConnection(socket);
            if (connection.Authenticate(timeoutMs, unixFds, out problem) && connection.Hello(timeoutMs, out problem))
            {
                problem = null;
                return connection;
            }

            connection.Dispose();
        }

        return null;
    }

    /// <summary>Sends a message, giving it its serial, which is returned.</summary>
    public uint Send(DBusMessage message)
    {
        if (++_lastSerial == 0)
        {
            _lastSerial = 1; // zero is not a serial
        }

        message.Serial = _lastSerial;
        if (!IsConnected)
        {
            return message.Serial;
        }

        WriteHeader(message);
        bool sent = SendAll(_header.Body.AsSpan(0, _header.BodyLength))
            && SendAll(message.Body.AsSpan(0, message.BodyLength));
        if (!sent)
        {
            Close();
        }

        return message.Serial;
    }

    /// <summary>
    /// Sends a call and waits for its answer, which is returned; null, with <paramref name="error"/>, when the
    /// answer is an error or none comes within <paramref name="timeoutMs"/>. Other messages that arrive meanwhile
    /// are kept for <see cref="TryTake"/>.
    /// </summary>
    public DBusMessage? Call(DBusMessage call, int timeoutMs, out string? error) =>
        Answer(Send(call), timeoutMs, out error);

    /// <summary>
    /// <see cref="Call(DBusMessage, int, out string?)"/> with file descriptors passed along, which the call's
    /// arguments name by their place (<see cref="DBusWriter.UnixFd"/>). The connection must have been opened to pass
    /// them, and the bus have agreed (<see cref="PassesFds"/>); the descriptors stay open here.
    /// </summary>
    public DBusMessage? Call(DBusMessage call, ReadOnlySpan<int> fds, int timeoutMs, out string? error)
    {
        if (!_unixFds)
        {
            error = "org.freedesktop.DBus.Error.NotSupported: the bus doesn't pass file descriptors here";
            return null;
        }

        if (++_lastSerial == 0)
        {
            _lastSerial = 1;
        }

        call.Serial = _lastSerial;
        WriteHeader(call, (uint)fds.Length);
        bool sent = IsConnected && SendWithFds(_header.Body.AsSpan(0, _header.BodyLength), fds)
            && SendAll(call.Body.AsSpan(0, call.BodyLength));
        if (!sent)
        {
            Close();
        }

        return Answer(call.Serial, timeoutMs, out error);
    }

    /// <summary>Whether the bus agreed to pass file descriptors on this connection.</summary>
    public bool PassesFds => _unixFds;

    // Waits for the answer to the call sent as serial.
    private DBusMessage? Answer(uint serial, int timeoutMs, out string? error)
    {
        long deadline = Stopwatch.GetTimestamp() + (Stopwatch.Frequency * timeoutMs / 1000);
        int examined = _received.Count;
        while (IsConnected)
        {
            // Only what has arrived since the call can answer it; what was queued before stays in its order.
            int count = _received.Count;
            for (int index = 0; index < count; index++)
            {
                DBusMessage message = _received.Dequeue();
                bool answers = index >= examined && message.ReplySerial == serial
                    && message.Kind is DBusMessageKind.MethodReturn or DBusMessageKind.Error;
                if (!answers)
                {
                    _received.Enqueue(message);
                    continue;
                }

                // Put the rest back behind in their order before leaving.
                for (int rest = index + 1; rest < count; rest++)
                {
                    _received.Enqueue(_received.Dequeue());
                }

                if (message.Kind == DBusMessageKind.Error)
                {
                    error = $"{message.ErrorName}: {ErrorText(message)}";
                    return null;
                }

                error = null;
                return message;
            }

            examined = _received.Count;
            long remaining = (deadline - Stopwatch.GetTimestamp()) * 1000 / Stopwatch.Frequency;
            if (remaining <= 0)
            {
                error = "org.freedesktop.DBus.Error.NoReply: no answer in time";
                return null;
            }

            if (WaitReadable((int)remaining))
            {
                ReadAvailable();
            }
        }

        error = "org.freedesktop.DBus.Error.Disconnected: the bus closed the connection";
        return null;
    }

    /// <summary>Asks the bus to send messages matching a rule here: a signal by its interface and name, say.</summary>
    public bool AddMatch(string rule, int timeoutMs = 3000)
    {
        DBusMessage call = DBusMessage.MethodCall(BusName, BusPath, BusName, "AddMatch");
        _writer.Begin(call);
        _writer.String(rule);
        return Call(call, timeoutMs, out _) != null;
    }

    /// <summary>
    /// Reads what the socket holds without waiting, and queues each whole message for <see cref="TryTake"/>.
    /// False once the bus has closed the connection or sent what isn't a message.
    /// </summary>
    public bool ReadAvailable()
    {
        while (IsConnected && WaitReadable(0))
        {
            if (_incomingLength == _incoming.Length)
            {
                Array.Resize(ref _incoming, _incoming.Length * 2);
            }

            nint read;
            fixed (byte* buffer = _incoming)
            {
                read = _unixFds
                    ? ReceiveWithFds(buffer + _incomingLength, _incoming.Length - _incomingLength)
                    : Native.recv(_socket, buffer + _incomingLength, (nuint)(_incoming.Length - _incomingLength), 0);
            }

            if (read <= 0)
            {
                bool interrupted = read < 0 && Marshal.GetLastPInvokeError() == Native.Interrupted;
                if (interrupted)
                {
                    continue;
                }

                Close();
                break;
            }

            _incomingLength += (int)read;
            try
            {
                while (TakeMessage())
                {
                }
            }
            catch (Exception malformed) when (malformed is InvalidDataException or ArgumentException)
            {
                // The stream can't be followed past bytes that aren't a message.
                Close();
            }
        }

        return IsConnected;
    }

    /// <summary>
    /// Waits up to <paramref name="timeoutMs"/> for the bus to send something; true when there is something for
    /// <see cref="ReadAvailable"/>, which a closed connection also is.
    /// </summary>
    public bool Wait(int timeoutMs)
    {
        return WaitReadable(timeoutMs);
    }

    /// <summary>The next message that has arrived, in order.</summary>
    public bool TryTake(out DBusMessage message)
    {
        return _received.TryDequeue(out message!);
    }

    public void Dispose()
    {
        Close();
        while (_receivedFds.TryDequeue(out int fd))
        {
            Native.close(fd);
        }
    }

    private void Close()
    {
        if (_socket >= 0)
        {
            Native.close(_socket);
            _socket = -1;
        }
    }

    private static string ErrorText(DBusMessage error)
    {
        var reader = new DBusReader();
        reader.Begin(error);
        return reader.Type == DBusType.String ? reader.String() : "";
    }

    // unix:path=/run/user/1000/bus or unix:abstract=/tmp/dbus-x, each perhaps with ,guid=... after it. An abstract
    // socket's name starts with a zero byte.
    private static bool TryParseUnixAddress(string address, out byte[] socketPath)
    {
        socketPath = [];
        const string Transport = "unix:";
        if (!address.StartsWith(Transport, StringComparison.Ordinal))
        {
            return false;
        }

        foreach (string pair in address[Transport.Length..].Split(','))
        {
            int equals = pair.IndexOf('=');
            if (equals < 0)
            {
                continue;
            }

            string key = pair[..equals];
            byte[] value = Unescape(pair[(equals + 1)..]);
            if (key == "path")
            {
                socketPath = value;
                return true;
            }

            if (key == "abstract")
            {
                socketPath = [0, .. value];
                return true;
            }
        }

        return false;
    }

    // An address's values write bytes outside a safe set as %XX.
    private static byte[] Unescape(string value)
    {
        byte[] text = Encoding.UTF8.GetBytes(value);
        var bytes = new List<byte>(text.Length);
        for (int index = 0; index < text.Length; index++)
        {
            bool escaped = text[index] == '%' && index + 2 < text.Length
                && Uri.IsHexDigit((char)text[index + 1]) && Uri.IsHexDigit((char)text[index + 2]);
            if (escaped)
            {
                bytes.Add((byte)((Uri.FromHex((char)text[index + 1]) << 4) | Uri.FromHex((char)text[index + 2])));
                index += 2;
            }
            else
            {
                bytes.Add(text[index]);
            }
        }

        return [.. bytes];
    }

    private static int Connect(byte[] socketPath, out string? problem)
    {
        var address = default(Native.UnixAddress);
        if (socketPath.Length == 0 || socketPath.Length >= Native.UnixAddress.PathSize)
        {
            problem = "the D-Bus socket's path is empty or too long";
            return -1;
        }

        address.Family = Native.UnixFamily;
        socketPath.CopyTo(new Span<byte>(address.Path, Native.UnixAddress.PathSize));

        int socket = Native.socket(Native.UnixFamily, Native.Stream | Native.CloseOnExec, 0);
        if (socket < 0)
        {
            problem = $"can't make a socket (errno {Marshal.GetLastPInvokeError()})";
            return -1;
        }

        // An abstract name is as long as it is given; a path ends at its zero.
        int length = sizeof(ushort) + socketPath.Length + (socketPath[0] == 0 ? 0 : 1);
        if (Native.connect(socket, &address, (uint)length) != 0)
        {
            problem = $"can't connect to the D-Bus socket (errno {Marshal.GetLastPInvokeError()})";
            Native.close(socket);
            return -1;
        }

        problem = null;
        return socket;
    }

    // recvmsg: the bytes, and the file descriptors passed with them (SCM_RIGHTS), kept in order for TryTakeFd.
    private nint ReceiveWithFds(byte* buffer, int length)
    {
        const int MostFds = 16;
        const int ControlSize = 16 + (4 * MostFds); // cmsghdr (length, level, type) then the descriptors
        byte* control = stackalloc byte[ControlSize];
        var part = new Native.BufferPart { Base = buffer, Length = (nuint)length };
        var header = new Native.MessageHeader
        {
            Parts = &part,
            PartCount = 1,
            Control = control,
            ControlLength = ControlSize,
        };
        nint read = Native.recvmsg(_socket, &header, Native.CloseOnExecMessage);
        for (byte* at = control; read > 0 && at + 16 <= control + (int)header.ControlLength;)
        {
            nuint size = *(nuint*)at;
            int level = *(int*)(at + 8), type = *(int*)(at + 12);
            if (size < 16)
            {
                break;
            }

            if (level == Native.SocketLevel && type == Native.Rights)
            {
                for (byte* fd = at + 16; fd + 4 <= at + (int)size; fd += 4)
                {
                    _receivedFds.Enqueue(*(int*)fd);
                }
            }

            at += ((int)size + 7) & ~7;
        }

        return read;
    }

    // The EXTERNAL mechanism: the bus knows who is on a Unix socket, and is told the same user id to agree with.
    // Asked to, it then agrees to pass file descriptors with messages.
    private bool Authenticate(int timeoutMs, bool unixFds, out string? problem)
    {
        string user = Native.geteuid().ToString(System.Globalization.CultureInfo.InvariantCulture);
        string hex = Convert.ToHexString(Encoding.ASCII.GetBytes(user));
        byte[] opening = Encoding.ASCII.GetBytes($"\0AUTH EXTERNAL {hex}\r\n");
        if (!SendAll(opening))
        {
            problem = "the bus closed the connection during the handshake";
            return false;
        }

        string? answer = ReadLine(timeoutMs);
        if (answer == null || !answer.StartsWith("OK", StringComparison.Ordinal))
        {
            problem = $"the bus refused the handshake: {answer ?? "no answer"}";
            return false;
        }

        if (unixFds && SendAll("NEGOTIATE_UNIX_FD\r\n"u8))
        {
            string? agreed = ReadLine(timeoutMs);
            _unixFds = agreed is not null && agreed.StartsWith("AGREE_UNIX_FD", StringComparison.Ordinal);
        }

        problem = null;
        return SendAll("BEGIN\r\n"u8);
    }

    // The handshake's lines end in CR LF. The bus sends nothing after its OK until BEGIN, so nothing is read past it.
    private string? ReadLine(int timeoutMs)
    {
        var line = new StringBuilder();
        long deadline = Stopwatch.GetTimestamp() + (Stopwatch.Frequency * timeoutMs / 1000);
        const int LongestLine = 4096;
        while (line.Length < LongestLine)
        {
            long remaining = (deadline - Stopwatch.GetTimestamp()) * 1000 / Stopwatch.Frequency;
            if (remaining <= 0 || !WaitReadable((int)remaining))
            {
                return null;
            }

            byte one;
            if (Native.recv(_socket, &one, 1, 0) != 1)
            {
                return null;
            }

            if (one == '\n')
            {
                return line.ToString().TrimEnd('\r');
            }

            line.Append((char)one);
        }

        return null;
    }

    private bool Hello(int timeoutMs, out string? problem)
    {
        DBusMessage hello = DBusMessage.MethodCall(BusName, BusPath, BusName, "Hello");
        DBusMessage? answer = Call(hello, timeoutMs, out problem);
        if (answer == null)
        {
            return false;
        }

        _reader.Begin(answer);
        UniqueName = _reader.Type == DBusType.String ? _reader.String() : "";
        return true;
    }

    private bool WaitReadable(int timeoutMs)
    {
        while (IsConnected)
        {
            var poll = new Native.PollFd { Fd = _socket, Events = Native.PollIn };
            int ready = Native.poll(&poll, 1, timeoutMs);
            if (ready >= 0)
            {
                return ready > 0;
            }

            if (Marshal.GetLastPInvokeError() != Native.Interrupted)
            {
                return false;
            }
        }

        return false;
    }

    // sendmsg: the first bytes with the descriptors beside them (SCM_RIGHTS), then the rest as any other.
    private bool SendWithFds(ReadOnlySpan<byte> bytes, ReadOnlySpan<int> fds)
    {
        const int MostFds = 16;
        if (fds.Length > MostFds)
        {
            return false;
        }

        int controlSize = 16 + (((4 * fds.Length) + 7) & ~7);
        byte* control = stackalloc byte[16 + (4 * MostFds)];
        new Span<byte>(control, controlSize).Clear();
        *(nuint*)control = (nuint)(16 + (4 * fds.Length)); // cmsg_len: the header and the descriptors
        *(int*)(control + 8) = Native.SocketLevel;
        *(int*)(control + 12) = Native.Rights;
        fds.CopyTo(new Span<int>(control + 16, fds.Length));
        fixed (byte* start = bytes)
        {
            var part = new Native.BufferPart { Base = start, Length = (nuint)bytes.Length };
            var header = new Native.MessageHeader
            {
                Parts = &part,
                PartCount = 1,
                Control = control,
                ControlLength = (nuint)controlSize,
            };
            nint wrote;
            do
            {
                wrote = Native.sendmsg(_socket, &header, Native.NoSignal);
            }
            while (wrote < 0 && Marshal.GetLastPInvokeError() == Native.Interrupted);

            return wrote > 0 && SendAll(bytes[(int)wrote..]);
        }
    }

    private bool SendAll(ReadOnlySpan<byte> bytes)
    {
        fixed (byte* start = bytes)
        {
            int sent = 0;
            while (sent < bytes.Length)
            {
                nint wrote = Native.send(_socket, start + sent, (nuint)(bytes.Length - sent), Native.NoSignal);
                if (wrote < 0 && Marshal.GetLastPInvokeError() == Native.Interrupted)
                {
                    continue;
                }

                if (wrote <= 0)
                {
                    return false;
                }

                sent += (int)wrote;
            }
        }

        return true;
    }

    // The header, in the order libdbus writes its fields, padded to the boundary the body starts on.
    private void WriteHeader(DBusMessage message, uint fds = 0)
    {
        _header.BodyLength = 0;
        _header.SignatureLength = 0;
        _writer.Begin(_header);
        _writer.Byte(LittleEndian);
        _writer.Byte((byte)message.Kind);
        _writer.Byte(message.NoReplyExpected ? NoReplyExpectedFlag : (byte)0);
        _writer.Byte(ProtocolVersion);
        _writer.UInt32((uint)message.BodyLength);
        _writer.UInt32(message.Serial);
        _writer.Open(DBusType.Array, "(yv)");
        TextField(FieldPath, DBusType.ObjectPath, message.Path);
        TextField(FieldDestination, DBusType.String, message.Destination);
        TextField(FieldInterface, DBusType.String, message.Interface);
        TextField(FieldMember, DBusType.String, message.Member);
        TextField(FieldErrorName, DBusType.String, message.ErrorName);
        if (message.ReplySerial != 0)
        {
            _writer.Open(DBusType.Struct);
            _writer.Byte(FieldReplySerial);
            _writer.VariantUInt32(message.ReplySerial);
            _writer.Close();
        }

        if (message.SignatureLength > 0)
        {
            _writer.Open(DBusType.Struct);
            _writer.Byte(FieldSignature);
            _writer.Open(DBusType.Variant, "g");
            _writer.Signature(message.Signature);
            _writer.Close();
            _writer.Close();
        }

        if (fds > 0)
        {
            _writer.Open(DBusType.Struct);
            _writer.Byte(FieldUnixFds);
            _writer.VariantUInt32(fds);
            _writer.Close();
        }

        _writer.Close();
        _writer.Align(8);
    }

    private void TextField(byte field, int type, string? value)
    {
        if (value == null)
        {
            return;
        }

        _writer.Open(DBusType.Struct);
        _writer.Byte(field);
        if (type == DBusType.ObjectPath)
        {
            _writer.Open(DBusType.Variant, "o");
            _writer.ObjectPath(value);
        }
        else
        {
            _writer.Open(DBusType.Variant, "s");
            _writer.String(value);
        }

        _writer.Close();
        _writer.Close();
    }

    /// <summary>The bytes a message goes out as: its header and its body. For the tests.</summary>
    internal byte[] ToBytes(DBusMessage message, uint serial, uint fds = 0)
    {
        message.Serial = serial;
        WriteHeader(message, fds);
        return [.. _header.Body.AsSpan(0, _header.BodyLength), .. message.Body.AsSpan(0, message.BodyLength)];
    }

    /// <summary>A connection to nothing, to marshal and parse with. For the tests.</summary>
    internal static DBusConnection Unconnected()
    {
        return new DBusConnection(-1);
    }

    /// <summary>Takes bytes as if they had come off the socket. For the tests.</summary>
    internal void Feed(ReadOnlySpan<byte> bytes)
    {
        if (_incoming.Length < _incomingLength + bytes.Length)
        {
            Array.Resize(ref _incoming, Math.Max(_incomingLength + bytes.Length, _incoming.Length * 2));
        }

        bytes.CopyTo(_incoming.AsSpan(_incomingLength));
        _incomingLength += bytes.Length;
        while (TakeMessage())
        {
        }
    }

    // Takes one whole message off the front of what has been read, if all of it is there.
    private bool TakeMessage()
    {
        if (_incomingLength < FixedHeader)
        {
            return false;
        }

        ReadOnlySpan<byte> start = _incoming.AsSpan(0, FixedHeader);
        bool bigEndian = start[0] == BigEndian;
        if (start[0] != LittleEndian && !bigEndian)
        {
            throw new InvalidDataException("A D-Bus message starts with its byte order.");
        }

        uint bodyLength = bigEndian
            ? BinaryPrimitives.ReadUInt32BigEndian(start[4..])
            : BinaryPrimitives.ReadUInt32LittleEndian(start[4..]);
        uint fieldsLength = bigEndian
            ? BinaryPrimitives.ReadUInt32BigEndian(start[12..])
            : BinaryPrimitives.ReadUInt32LittleEndian(start[12..]);
        if (fieldsLength > MaxHeaderFields || bodyLength > MaxMessage)
        {
            throw new InvalidDataException("A D-Bus message is longer than the protocol allows.");
        }

        long headerLength = (FixedHeader + (long)fieldsLength + 7) & ~7L;
        long total = headerLength + bodyLength;
        if (total > MaxMessage)
        {
            throw new InvalidDataException("A D-Bus message is longer than the protocol allows.");
        }

        if (_incomingLength < total)
        {
            if (_incoming.Length < total)
            {
                Array.Resize(ref _incoming, (int)total);
            }

            return false;
        }

        DBusMessage message = Parse(_incoming.AsSpan(0, (int)total), (int)headerLength, bigEndian);
        _incoming.AsSpan((int)total, _incomingLength - (int)total).CopyTo(_incoming);
        _incomingLength -= (int)total;
        if (!AnswerPeer(message))
        {
            _received.Enqueue(message);
        }

        return true;
    }

    // The two calls the specification has every connection answer, whatever path they name. The accessibility
    // registry pings each app this way, and hides from screen readers one that answers with an error.
    private bool AnswerPeer(DBusMessage message)
    {
        bool answered = message.Kind == DBusMessageKind.MethodCall && message.Interface == PeerInterface
            && message.Member is ("Ping" or "GetMachineId");
        if (!answered)
        {
            return false;
        }

        if (message.NoReplyExpected)
        {
            return true;
        }

        DBusMessage reply = DBusMessage.MethodReturn(message);
        if (message.Member == "GetMachineId")
        {
            string? machine = MachineId();
            if (machine == null)
            {
                reply = DBusMessage.Error(message, "org.freedesktop.DBus.Error.Failed", "no machine id");
            }
            else
            {
                var writer = new DBusWriter();
                writer.Begin(reply);
                writer.String(machine);
            }
        }

        Send(reply);
        return true;
    }

    private static string? MachineId()
    {
        try
        {
            return File.ReadAllText("/etc/machine-id").Trim();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private DBusMessage Parse(ReadOnlySpan<byte> bytes, int headerLength, bool bigEndian)
    {
        byte kind = bytes[1];
        if (bytes[3] != ProtocolVersion)
        {
            throw new InvalidDataException($"D-Bus protocol version {bytes[3]} is not understood.");
        }

        // An unknown kind of message is to be ignored, so it is taken and later matches nothing.
        DBusMessage message = DBusMessage.Received((DBusMessageKind)kind, bytes[headerLength..], bigEndian);
        message.NoReplyExpected = (bytes[2] & NoReplyExpectedFlag) != 0;

        DBusMessage header = DBusMessage.Received(DBusMessageKind.Signal, bytes[..headerLength], bigEndian);
        _reader.Begin(header, HeaderSignature, HeaderSignature.Length);
        _reader.Byte();
        _reader.Byte();
        _reader.Byte();
        _reader.Byte();
        _reader.UInt32();
        message.Serial = _reader.UInt32();
        _reader.Enter();
        while (_reader.Type == DBusType.Struct)
        {
            _reader.Enter();
            byte field = _reader.Byte();
            _reader.Enter();
            int type = _reader.Type;
            bool text = type is DBusType.String or DBusType.ObjectPath;
            switch (field)
            {
                case FieldPath when text:
                    message.Path = _reader.String();
                    break;
                case FieldInterface when text:
                    message.Interface = _reader.String();
                    break;
                case FieldMember when text:
                    message.Member = _reader.String();
                    break;
                case FieldErrorName when text:
                    message.ErrorName = _reader.String();
                    break;
                case FieldDestination when text:
                    message.Destination = _reader.String();
                    break;
                case FieldSender when text:
                    message.Sender = _reader.String();
                    break;
                case FieldReplySerial when type == DBusType.UInt32:
                    message.ReplySerial = _reader.UInt32();
                    break;
                case FieldSignature when type == DBusType.Signature:
                    {
                        string signature = _reader.String();
                        if (signature.Length > DBusMessage.MaxSignature)
                        {
                            throw new InvalidDataException("A D-Bus signature is at most 255 characters.");
                        }

                        message.SignatureLength = Encoding.ASCII.GetBytes(signature, message.SignatureBytes);
                        break;
                    }
            }

            _reader.Leave();
            _reader.Leave();
        }

        return message;
    }

    private static partial class Native
    {
        public const ushort UnixFamily = 1;
        public const int Stream = 1;
        public const int CloseOnExec = 0x80000;
        public const int NoSignal = 0x4000;
        public const short PollIn = 1;
        public const int Interrupted = 4;

        [StructLayout(LayoutKind.Sequential)]
        public struct UnixAddress
        {
            public const int PathSize = 108;
            public ushort Family;
            public fixed byte Path[PathSize];
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct PollFd
        {
            public int Fd;
            public short Events;
            public short Revents;
        }

        [LibraryImport("libc", SetLastError = true)]
        public static partial int socket(int family, int type, int protocol);

        [LibraryImport("libc", SetLastError = true)]
        public static partial int connect(int socket, UnixAddress* address, uint length);

        [LibraryImport("libc", SetLastError = true)]
        public static partial nint send(int socket, byte* buffer, nuint length, int flags);

        [LibraryImport("libc", SetLastError = true)]
        public static partial nint recv(int socket, byte* buffer, nuint length, int flags);

        public const int SocketLevel = 1; // SOL_SOCKET
        public const int Rights = 1; // SCM_RIGHTS
        public const int CloseOnExecMessage = 0x40000000; // MSG_CMSG_CLOEXEC

        [StructLayout(LayoutKind.Sequential)]
        public struct BufferPart
        {
            public byte* Base;
            public nuint Length;
        }

        // struct msghdr on 64-bit Linux.
        [StructLayout(LayoutKind.Sequential)]
        public struct MessageHeader
        {
            public void* Name;
            public uint NameLength;
            public BufferPart* Parts;
            public nuint PartCount;
            public void* Control;
            public nuint ControlLength;
            public int Flags;
        }

        [LibraryImport("libc", SetLastError = true)]
        public static partial nint sendmsg(int socket, MessageHeader* message, int flags);

        [LibraryImport("libc", SetLastError = true)]
        public static partial nint recvmsg(int socket, MessageHeader* message, int flags);

        [LibraryImport("libc", SetLastError = true)]
        public static partial int poll(PollFd* descriptors, nuint count, int timeoutMs);

        [LibraryImport("libc")]
        public static partial int close(int descriptor);

        [LibraryImport("libc")]
        public static partial uint geteuid();
    }
}
