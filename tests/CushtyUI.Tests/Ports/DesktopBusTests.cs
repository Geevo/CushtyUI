using CushtyUI.DesktopBus;

namespace CushtyUI.Tests.Ports;

/// <summary>
/// The C# D-Bus client (CushtyUI.DesktopBus) against libdbus, the library it takes the place of, and against the
/// session bus where there is one.
/// </summary>
public class DesktopBusTests
{
    // A type as a signature writes it: a basic type's code, 'a' with its element, 'r' or 'e' with their members,
    // or 'v', whose value says its own type.
    private sealed record TypeNode(int Code, TypeNode[] Members)
    {
        public string Signature => Code switch
        {
            DBusType.Array => "a" + Members[0].Signature,
            DBusType.Struct => "(" + string.Concat(Members.Select(member => member.Signature)) + ")",
            DBusType.DictEntry => "{" + string.Concat(Members.Select(member => member.Signature)) + "}",
            _ => ((char)Code).ToString(),
        };
    }

    // A variant's value: what it holds, with its type.
    private sealed record Held(TypeNode Type, object Value);

    private static readonly int[] BasicTypes =
    [
        DBusType.Byte, DBusType.Boolean, DBusType.Int16, DBusType.UInt16, DBusType.Int32, DBusType.UInt32,
        DBusType.Int64, DBusType.UInt64, DBusType.Double, DBusType.String, DBusType.ObjectPath,
    ];

    private static readonly string[] Texts =
        ["", "a", "focus", "héllo wörld", "שלום", "\U0001F44D\U0001F3FD", "seven77", "12345678"];

    private static readonly string[] Paths = ["/", "/org/a11y/atspi/accessible/root", "/a/b_c/d9"];
    private static readonly string[] Names = ["org.a11y.atspi.Accessible", "org.freedesktop.DBus.Properties", "a.b"];
    private static readonly string[] Members = ["GetChildren", "Get", "Focus", "x"];
    private const int DeepestValue = 4;

    private static TypeNode RandomType(Random random, int depth, bool basicOnly = false)
    {
        int choice = basicOnly || depth >= DeepestValue ? 0 : random.Next(10);
        switch (choice)
        {
            case 6:
                return new TypeNode(DBusType.Array, [RandomType(random, depth + 1)]);

            case 7:
                {
                    var members = new TypeNode[1 + random.Next(3)];
                    for (int index = 0; index < members.Length; index++)
                    {
                        members[index] = RandomType(random, depth + 1);
                    }

                    return new TypeNode(DBusType.Struct, members);
                }

            case 8:
                {
                    // A dictionary: an array of entries, each a basic key and any value.
                    TypeNode key = RandomType(random, depth + 2, basicOnly: true);
                    var entry = new TypeNode(DBusType.DictEntry, [key, RandomType(random, depth + 2)]);
                    return new TypeNode(DBusType.Array, [entry]);
                }

            case 9:
                return new TypeNode(DBusType.Variant, []);

            default:
                return new TypeNode(BasicTypes[random.Next(BasicTypes.Length)], []);
        }
    }

    private static object RandomValue(Random random, TypeNode type, int depth)
    {
        switch (type.Code)
        {
            case DBusType.Byte:
                return (byte)random.Next(256);
            case DBusType.Boolean:
                return random.Next(2) == 1;
            case DBusType.Int16:
                return (short)random.Next(short.MinValue, short.MaxValue + 1);
            case DBusType.UInt16:
                return (ushort)random.Next(ushort.MaxValue + 1);
            case DBusType.Int32:
                return random.Next(int.MinValue, int.MaxValue);
            case DBusType.UInt32:
                return (uint)random.NextInt64(uint.MaxValue + 1L);
            case DBusType.Int64:
                return random.NextInt64(long.MinValue, long.MaxValue);
            case DBusType.UInt64:
                return (ulong)random.NextInt64(long.MinValue, long.MaxValue);
            case DBusType.Double:
                return (random.NextDouble() - 0.5) * 1e9;
            case DBusType.String:
                return Texts[random.Next(Texts.Length)];
            case DBusType.ObjectPath:
                return Paths[random.Next(Paths.Length)];
            case DBusType.Array:
                {
                    var elements = new object[random.Next(4)];
                    for (int index = 0; index < elements.Length; index++)
                    {
                        elements[index] = RandomValue(random, type.Members[0], depth + 1);
                    }

                    return elements;
                }

            case DBusType.Struct:
            case DBusType.DictEntry:
                return type.Members.Select(member => RandomValue(random, member, depth + 1)).ToArray();

            default:
                {
                    TypeNode held = RandomType(random, depth + 1);
                    return new Held(held, RandomValue(random, held, depth + 1));
                }
        }
    }

    private static void Write(DBusWriter writer, TypeNode type, object value)
    {
        switch (type.Code)
        {
            case DBusType.Byte:
                writer.Byte((byte)value);
                break;
            case DBusType.Boolean:
                writer.Bool((bool)value);
                break;
            case DBusType.Int16:
                writer.Int16((short)value);
                break;
            case DBusType.UInt16:
                writer.UInt16((ushort)value);
                break;
            case DBusType.Int32:
                writer.Int32((int)value);
                break;
            case DBusType.UInt32:
                writer.UInt32((uint)value);
                break;
            case DBusType.Int64:
                writer.Int64((long)value);
                break;
            case DBusType.UInt64:
                writer.UInt64((ulong)value);
                break;
            case DBusType.Double:
                writer.Double((double)value);
                break;
            case DBusType.String:
                writer.String((string)value);
                break;
            case DBusType.ObjectPath:
                writer.ObjectPath((string)value);
                break;
            case DBusType.Array:
                writer.Open(DBusType.Array, type.Members[0].Signature);
                foreach (object element in (object[])value)
                {
                    Write(writer, type.Members[0], element);
                }

                writer.Close();
                break;

            case DBusType.Struct:
            case DBusType.DictEntry:
                {
                    writer.Open(type.Code);
                    var members = (object[])value;
                    for (int index = 0; index < members.Length; index++)
                    {
                        Write(writer, type.Members[index], members[index]);
                    }

                    writer.Close();
                    break;
                }

            default:
                {
                    var held = (Held)value;
                    writer.Open(DBusType.Variant, held.Type.Signature);
                    Write(writer, held.Type, held.Value);
                    writer.Close();
                    break;
                }
        }
    }

    private static void Write(LibDBus.Message message, TypeNode type, object value)
    {
        switch (type.Code)
        {
            case DBusType.Array:
                message.Open(DBusType.Array, type.Members[0].Signature);
                foreach (object element in (object[])value)
                {
                    Write(message, type.Members[0], element);
                }

                message.Close();
                break;

            case DBusType.Struct:
            case DBusType.DictEntry:
                {
                    message.Open(type.Code, null);
                    var members = (object[])value;
                    for (int index = 0; index < members.Length; index++)
                    {
                        Write(message, type.Members[index], members[index]);
                    }

                    message.Close();
                    break;
                }

            case DBusType.Variant:
                {
                    var held = (Held)value;
                    message.Open(DBusType.Variant, held.Type.Signature);
                    Write(message, held.Type, held.Value);
                    message.Close();
                    break;
                }

            default:
                message.Basic(type.Code, value);
                break;
        }
    }

    // Reads a value of a type and says where it isn't the one written; "" when it is.
    private static string Read(DBusReader reader, TypeNode type, object value)
    {
        if (reader.Type != type.Code)
        {
            return $"type '{(char)reader.Type}' where '{(char)type.Code}' was written";
        }

        switch (type.Code)
        {
            case DBusType.Byte:
                return Same(reader.Byte(), value);
            case DBusType.Boolean:
                return Same(reader.Bool(), value);
            case DBusType.Int16:
                return Same(reader.Int16(), value);
            case DBusType.UInt16:
                return Same(reader.UInt16(), value);
            case DBusType.Int32:
                return Same(reader.Int32(), value);
            case DBusType.UInt32:
                return Same(reader.UInt32(), value);
            case DBusType.Int64:
                return Same(reader.Int64(), value);
            case DBusType.UInt64:
                return Same(reader.UInt64(), value);
            case DBusType.Double:
                return Same(reader.Double(), value);
            case DBusType.String:
            case DBusType.ObjectPath:
                return Same(reader.String(), value);
            case DBusType.Array:
                {
                    reader.Enter();
                    foreach (object element in (object[])value)
                    {
                        string problem = Read(reader, type.Members[0], element);
                        if (problem.Length > 0)
                        {
                            return problem;
                        }
                    }

                    if (reader.Type != DBusType.Invalid)
                    {
                        return "an array longer than was written";
                    }

                    reader.Leave();
                    return "";
                }

            case DBusType.Struct:
            case DBusType.DictEntry:
                {
                    reader.Enter();
                    var members = (object[])value;
                    for (int index = 0; index < members.Length; index++)
                    {
                        string problem = Read(reader, type.Members[index], members[index]);
                        if (problem.Length > 0)
                        {
                            return problem;
                        }
                    }

                    reader.Leave();
                    return "";
                }

            default:
                {
                    var held = (Held)value;
                    reader.Enter();
                    string problem = Read(reader, held.Type, held.Value);
                    reader.Leave();
                    return problem;
                }
        }
    }

    private static string Same<T>(T read, object written)
    {
        return read!.Equals(written) ? "" : $"{read} where {written} was written";
    }

    private static string Pick(Random random, string[] from)
    {
        return from[random.Next(from.Length)];
    }

    // One random message, built the same way in both libraries. Returns ours with what its body holds.
    private static (DBusMessage Ours, LibDBus.Message Theirs, TypeNode[] Types, object[] Values) RandomMessage(
        Random random, DBusWriter writer)
    {
        DBusMessage ours;
        LibDBus.Message theirs;
        string path = Pick(random, Paths);
        string interfaceName = Pick(random, Names);
        string member = Pick(random, Members);
        const string Sender = ":1.42";
        uint callSerial = (uint)random.Next(1, int.MaxValue);
        DBusMessage call = DBusMessage.MethodCall(null, "/", null, "Call");
        call.Sender = Sender;
        call.Serial = callSerial;
        switch (random.Next(4))
        {
            case 0:
                {
                    string? destination = random.Next(3) == 0 ? null : Pick(random, Names);
                    string? onInterface = random.Next(4) == 0 ? null : interfaceName;
                    ours = DBusMessage.MethodCall(destination, path, onInterface, member);
                    theirs = LibDBus.Message.MethodCall(destination, path, onInterface, member);
                    if (random.Next(4) == 0)
                    {
                        ours.NoReplyExpected = true;
                        theirs.NoReply();
                    }

                    break;
                }

            case 1:
                ours = DBusMessage.Signal(path, interfaceName, member);
                theirs = LibDBus.Message.Signal(path, interfaceName, member);
                break;

            case 2:
                ours = DBusMessage.MethodReturn(call);
                theirs = LibDBus.Message.MethodReturn(Sender, callSerial);
                break;

            default:
                {
                    string text = Pick(random, Texts);
                    ours = DBusMessage.Error(call, "org.freedesktop.DBus.Error.Failed", text);
                    theirs = LibDBus.Message.Error(Sender, callSerial, "org.freedesktop.DBus.Error.Failed", text);
                    return (ours, theirs, [new TypeNode(DBusType.String, [])], [text]);
                }
        }

        var types = new TypeNode[random.Next(5)];
        var values = new object[types.Length];
        writer.Begin(ours);
        for (int index = 0; index < types.Length; index++)
        {
            types[index] = RandomType(random, 0);
            values[index] = RandomValue(random, types[index], 0);
            Write(writer, types[index], values[index]);
            Write(theirs, types[index], values[index]);
        }

        return (ours, theirs, types, values);
    }

    private const int RandomMessages = 20_000;

    /// <summary>
    /// Random messages of every kind, with bodies of random nested types, go out as the very bytes libdbus
    /// marshals for the same message, and come back in as what was written.
    /// </summary>
    [Test]
    public async Task MessagesAreLibdbusBytesAndReadBackAsWritten()
    {
        LibDBus.Require();
        var random = new Random(7);
        var writer = new DBusWriter();
        var reader = new DBusReader();
        DBusConnection connection = DBusConnection.Unconnected();
        var differences = new Differences("messages, the port against libdbus", shown: 5);
        for (int sample = 0; sample < RandomMessages; sample++)
        {
            (DBusMessage ours, LibDBus.Message theirs, TypeNode[] types, object[] values) =
                RandomMessage(random, writer);
            uint serial = (uint)random.Next(1, int.MaxValue);
            byte[] oracle = theirs.Marshal(serial);
            theirs.Dispose();
            byte[] port = connection.ToBytes(ours, serial);
            string described = $"message {sample} ({ours.Kind} {ours.Signature})";
            differences.Compare<string, byte>(described, port, oracle);

            connection.Feed(oracle);
            bool arrived = connection.TryTake(out DBusMessage received);
            string problem = arrived ? "" : "no message was read";
            if (arrived)
            {
                string header = $"{received.Kind} {received.Serial} {received.ReplySerial} {received.Path} "
                    + $"{received.Interface} {received.Member} {received.ErrorName} {received.Destination} "
                    + $"{received.NoReplyExpected} {received.Signature}";
                string written = $"{ours.Kind} {serial} {ours.ReplySerial} {ours.Path} {ours.Interface} "
                    + $"{ours.Member} {ours.ErrorName} {ours.Destination} {ours.NoReplyExpected} {ours.Signature}";
                problem = header == written ? "" : $"header {header} where {written} was written";
                reader.Begin(received);
                for (int index = 0; index < types.Length && problem.Length == 0; index++)
                {
                    problem = Read(reader, types[index], values[index]);
                }

                if (problem.Length == 0 && reader.Type != DBusType.Invalid)
                {
                    problem = "more arguments than were written";
                }
            }

            differences.Compare(described, problem, "");
        }

        differences.AssertNone();
        await Assert.That(differences.Compared).IsEqualTo(RandomMessages * 2);
    }

    [Test]
    public async Task MessagesArrivingInPiecesAreEachReadWhole()
    {
        var random = new Random(11);
        var writer = new DBusWriter();
        DBusConnection source = DBusConnection.Unconnected();
        var stream = new List<byte>();
        const int Sent = 200;
        for (int number = 1; number <= Sent; number++)
        {
            DBusMessage signal = DBusMessage.Signal("/a", "a.b", "Changed");
            writer.Begin(signal);
            writer.Int32(number);
            writer.String(new string('x', random.Next(300)));
            stream.AddRange(source.ToBytes(signal, (uint)number));
        }

        DBusConnection connection = DBusConnection.Unconnected();
        var reader = new DBusReader();
        byte[] bytes = [.. stream];
        int at = 0;
        int taken = 0;
        while (at < bytes.Length)
        {
            int piece = Math.Min(1 + random.Next(700), bytes.Length - at);
            connection.Feed(bytes.AsSpan(at, piece));
            at += piece;
            while (connection.TryTake(out DBusMessage message))
            {
                taken++;
                reader.Begin(message);
                await Assert.That(reader.Int32()).IsEqualTo(taken);
                await Assert.That(message.Serial).IsEqualTo((uint)taken);
            }
        }

        await Assert.That(taken).IsEqualTo(Sent);
    }

    [Test]
    public async Task ABigEndianMessageIsRead()
    {
        // A signal from /a, a.b.C, with one argument, the uint 0x01020304, every number most significant byte first:
        // 16 bytes of header, 55 of fields, one of padding, the body.
        byte[] bytes =
        [
            (byte)'B', 4, 1, 1, 0, 0, 0, 4, 0, 0, 0, 9, 0, 0, 0, 55,
            1, 1, (byte)'o', 0, 0, 0, 0, 2, (byte)'/', (byte)'a', 0, 0, 0, 0, 0, 0,
            2, 1, (byte)'s', 0, 0, 0, 0, 3, (byte)'a', (byte)'.', (byte)'b', 0, 0, 0, 0, 0,
            3, 1, (byte)'s', 0, 0, 0, 0, 1, (byte)'C', 0, 0, 0, 0, 0, 0, 0,
            8, 1, (byte)'g', 0, 1, (byte)'u', 0, 0,
            1, 2, 3, 4,
        ];
        DBusConnection connection = DBusConnection.Unconnected();
        connection.Feed(bytes);

        await Assert.That(connection.TryTake(out DBusMessage message)).IsTrue();
        await Assert.That(message.Kind).IsEqualTo(DBusMessageKind.Signal);
        await Assert.That(message.Serial).IsEqualTo(9u);
        await Assert.That(message.Path).IsEqualTo("/a");
        await Assert.That(message.Interface).IsEqualTo("a.b");
        await Assert.That(message.Member).IsEqualTo("C");
        await Assert.That(message.Signature).IsEqualTo("u");
        var reader = new DBusReader();
        reader.Begin(message);
        await Assert.That(reader.UInt32()).IsEqualTo(0x01020304u);
    }

    [Test]
    public async Task AValueOfAnotherTypeIsRefusedAndAContainerCanBeLeftUnread()
    {
        DBusMessage signal = DBusMessage.Signal("/a", "a.b", "C");
        var writer = new DBusWriter();
        writer.Begin(signal);
        writer.Open(DBusType.Struct);
        writer.Int32(1);
        writer.Open(DBusType.Array, "{sv}");
        writer.Open(DBusType.DictEntry);
        writer.String("key");
        writer.VariantReference(":1.1", "/x");
        writer.Close();
        writer.Close();
        writer.String("skipped");
        writer.Close();
        writer.String("after");
        await Assert.That(signal.Signature).IsEqualTo("(ia{sv}s)s");

        var reader = new DBusReader();
        reader.Begin(signal);
        await Assert.That(reader.Int32).Throws<ArgumentException>();
        reader.Enter();
        await Assert.That(reader.Int32()).IsEqualTo(1);
        reader.Leave(); // the dictionary and the string unread
        await Assert.That(reader.String()).IsEqualTo("after");
        await Assert.That(reader.Type).IsEqualTo(DBusType.Invalid);
    }

    // Every value of a message, whatever its types: what a careless caller's reads would come to.
    private static void ReadEverything(DBusReader reader, int depth)
    {
        const int DeepestWalk = 28;
        while (reader.Type != DBusType.Invalid)
        {
            switch (reader.Type)
            {
                case DBusType.Array:
                case DBusType.Struct:
                case DBusType.DictEntry:
                case DBusType.Variant:
                    reader.Enter();
                    if (depth < DeepestWalk)
                    {
                        ReadEverything(reader, depth + 1);
                    }

                    reader.Leave();
                    break;
                case DBusType.String:
                case DBusType.ObjectPath:
                case DBusType.Signature:
                    reader.String();
                    break;
                case DBusType.Byte:
                    reader.Byte();
                    break;
                case DBusType.Boolean:
                    reader.Bool();
                    break;
                case DBusType.Int16:
                    reader.Int16();
                    break;
                case DBusType.UInt16:
                    reader.UInt16();
                    break;
                case DBusType.Int32:
                    reader.Int32();
                    break;
                case DBusType.UInt32:
                    reader.UInt32();
                    break;
                case DBusType.Int64:
                    reader.Int64();
                    break;
                case DBusType.UInt64:
                    reader.UInt64();
                    break;
                default:
                    reader.Double();
                    break;
            }
        }
    }

    [Test]
    [NotInParallel] // the fuzzer limits what each input allocates, which a parallel test would skew
    public async Task BytesThatAreNotAMessageAreRefusedWithoutAnErrorOrALongWait()
    {
        var random = new Random(3);
        var writer = new DBusWriter();
        DBusConnection source = DBusConnection.Unconnected();
        var seeds = new List<byte[]>();
        while (seeds.Count < 40)
        {
            DBusMessage signal = DBusMessage.Signal("/a", "a.b", "C");
            writer.Begin(signal);
            for (int index = 0; index < 3; index++)
            {
                TypeNode type = RandomType(random, 0);
                Write(writer, type, RandomValue(random, type, 0));
            }

            seeds.Add(source.ToBytes(signal, (uint)seeds.Count + 1));
        }

        var reader = new DBusReader();
        var limits = new Fuzz.Limits(TimeSpan.FromSeconds(2), AllocatedBytes: 512L << 20);
        FuzzResult result = Fuzz.Run(
            "dbus",
            input =>
            {
                DBusConnection connection = DBusConnection.Unconnected();
                try
                {
                    connection.Feed(input);
                    while (connection.TryTake(out DBusMessage message))
                    {
                        reader.Begin(message);
                        ReadEverything(reader, 0);
                    }
                }
                catch (ArgumentException refused)
                {
                    throw new InvalidDataException(refused.Message);
                }
            },
            seeds,
            TimeSpan.FromSeconds(3),
            limits: limits);

        result.AssertPassed();
        await Assert.That(result.Inputs).IsGreaterThan(1_000);
    }

    [Test]
    public async Task TheSessionBusAnswersHelloACallAndAnError()
    {
        string? address = DBusConnection.SessionAddress;
        using DBusConnection? bus = address == null ? null : DBusConnection.Open(address, out _);
        if (bus == null)
        {
            Skip.Test("no session bus here");
            return;
        }

        await Assert.That(bus.UniqueName).StartsWith(":");

        DBusMessage getId = DBusMessage.MethodCall(
            "org.freedesktop.DBus", "/org/freedesktop/DBus", "org.freedesktop.DBus", "GetId");
        DBusMessage? reply = bus.Call(getId, 3000, out string? error);
        await Assert.That(error).IsNull();
        var reader = new DBusReader();
        reader.Begin(reply!);
        await Assert.That(reader.String().Length).IsEqualTo(32);

        // The bus's names, this connection's among them: an array read to its end.
        DBusMessage listNames = DBusMessage.MethodCall(
            "org.freedesktop.DBus", "/org/freedesktop/DBus", "org.freedesktop.DBus", "ListNames");
        reply = bus.Call(listNames, 3000, out error);
        await Assert.That(error).IsNull();
        reader.Begin(reply!);
        reader.Enter();
        bool listed = false;
        while (reader.Type == DBusType.String)
        {
            listed |= reader.String() == bus.UniqueName;
        }

        await Assert.That(listed).IsTrue();

        DBusMessage unknown = DBusMessage.MethodCall(
            "org.freedesktop.DBus", "/org/freedesktop/DBus", "org.freedesktop.DBus", "NoSuchMethod");
        reply = bus.Call(unknown, 3000, out error);
        await Assert.That(reply).IsNull();
        await Assert.That(error!).StartsWith("org.freedesktop.DBus.Error.UnknownMethod");
        await Assert.That(bus.AddMatch("type='signal',interface='a.b',member='C'")).IsTrue();
        await Assert.That(bus.IsConnected).IsTrue();
    }

    [Test]
    [Arguments("Ping")]
    [Arguments("GetMachineId")]
    public async Task AConnectionAnswersItsPeersOnAnyPath(string member)
    {
        string? address = DBusConnection.SessionAddress;
        using DBusConnection? app = address == null ? null : DBusConnection.Open(address, out _);
        using DBusConnection? asker = address == null ? null : DBusConnection.Open(address, out _);
        if (app == null || asker == null)
        {
            Skip.Test("no session bus here");
            return;
        }

        DBusMessage call = DBusMessage.MethodCall(app.UniqueName, "/", "org.freedesktop.DBus.Peer", member);
        uint serial = asker.Send(call);
        DBusMessage? reply = null;
        long deadline = Environment.TickCount64 + 5000;
        while (reply == null && Environment.TickCount64 < deadline)
        {
            app.Wait(20);
            app.ReadAvailable();
            asker.Wait(20);
            asker.ReadAvailable();
            while (asker.TryTake(out DBusMessage message))
            {
                reply = message.ReplySerial == serial ? message : reply;
            }
        }

        await Assert.That(reply?.Kind).IsEqualTo(DBusMessageKind.MethodReturn);
        await Assert.That(reply!.Signature).IsEqualTo(member == "Ping" ? "" : "s");
        while (app.TryTake(out DBusMessage left))
        {
            await Assert.That(left.Member).IsNotEqualTo(member);
        }
    }

    [Test]
    public async Task AnAddressThatLeadsNowhereGivesAProblemNotAnError()
    {
        if (!OperatingSystem.IsLinux())
        {
            Skip.Test("D-Bus is Linux only");
            return;
        }

        DBusConnection? none = DBusConnection.Open("tcp:host=localhost,port=1", out string? problem);
        await Assert.That(none).IsNull();
        await Assert.That(problem).Contains("Unix socket");

        none = DBusConnection.Open("unix:path=/nonexistent/cushtyui/bus", out problem);
        await Assert.That(none).IsNull();
        await Assert.That(problem).Contains("can't connect");
    }
}
