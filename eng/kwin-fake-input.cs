// Real pointer and keyboard input for a nested KWin, through org_kde_kwin_fake_input, which KWin offers to any client
// with no prompt. Speaks the Wayland wire protocol itself, so it needs nothing installed.
//
//   WAYLAND_DISPLAY=<nested socket> dotnet run eng/kwin-fake-input.cs "move 620 354" click "key 29 1" "sleep 0.2" ...
//
// move x y: absolute, in the compositor's logical pixels. click: the left button down and up; down and up, each alone;
// middle: the middle button down and up.
// drag x0 y0 x1 y1 steps ms: moves in that many steps, ms apart (with the button held, a drag). key code state: a
// Linux key code (29 left Ctrl, 42 left Shift) pressed (1) or released (0). Run the nested KWin with its own
// XDG_CONFIG_HOME and D-Bus session, or it writes into your real KWin config.
using System.Buffers.Binary;
using System.Globalization;
using System.Net.Sockets;
using System.Text;

const string FakeInput = "org_kde_kwin_fake_input";
// Its requests, by their number in the protocol.
const int Authenticate = 0;
const int Button = 2;
const int MoveAbsolute = 9;
const int KeyboardKey = 10;
// Linux's codes for the mouse's buttons.
const uint LeftButton = 0x110;
const uint MiddleButton = 0x112;

string runtime = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR") ?? "";
string display = Environment.GetEnvironmentVariable("WAYLAND_DISPLAY") ?? "wayland-0";
using var wayland = new WaylandConnection(Path.Combine(runtime, display));
uint input = wayland.Bind(FakeInput, version: 4);
wayland.Send(input, Authenticate, "CushtyUI", "test input");
foreach (string command in args)
{
    string[] words = command.Split(' ', StringSplitOptions.RemoveEmptyEntries);
    double[] numbers = [.. words.Skip(1).Select(word => double.Parse(word, CultureInfo.InvariantCulture))];
    Run(words[0], numbers);
    wayland.Roundtrip();
    Thread.Sleep(1);
}

void Run(string command, double[] numbers)
{
    switch (command)
    {
        case "move":
            Move(numbers[0], numbers[1]);
            break;
        case "click":
            Click(LeftButton);
            break;
        case "middle":
            Click(MiddleButton);
            break;
        case "down":
            wayland.Send(input, Button, LeftButton, 1u);
            break;
        case "up":
            wayland.Send(input, Button, LeftButton, 0u);
            break;
        case "drag":
            Drag((numbers[0], numbers[1]), (numbers[2], numbers[3]), steps: (int)numbers[4], numbers[5]);
            break;
        case "key":
            wayland.Send(input, KeyboardKey, (uint)numbers[0], (uint)numbers[1]);
            break;
        case "sleep":
            Thread.Sleep(TimeSpan.FromSeconds(numbers[0]));
            break;
        default:
            throw new ArgumentException($"There is no command {command}.");
    }
}

void Move(double x, double y) => wayland.Send(input, MoveAbsolute, Fixed(x), Fixed(y));

void Click(uint button)
{
    wayland.Send(input, Button, button, 1u);
    wayland.Roundtrip();
    Thread.Sleep(50);
    wayland.Send(input, Button, button, 0u);
}

void Drag((double X, double Y) from, (double X, double Y) to, int steps, double milliseconds)
{
    for (int step = 1; step <= steps; step++)
    {
        double done = (double)step / steps;
        Move(from.X + ((to.X - from.X) * done), from.Y + ((to.Y - from.Y) * done));
        Thread.Sleep(TimeSpan.FromMilliseconds(milliseconds));
    }
}

// Wayland's fixed point number, 8 bits of it the fraction.
static uint Fixed(double value) => unchecked((uint)(int)(value * 256));

// As much of a Wayland client as sending requests and waiting for the compositor takes.
internal sealed class WaylandConnection : IDisposable
{
    private const uint Display = 1;
    private const int DisplaySync = 0;
    private const int DisplayGetRegistry = 1;
    private const int DisplayError = 0;
    private const int RegistryBind = 0;
    private const int RegistryGlobal = 0;
    private const int HeaderSize = 8;

    private readonly Socket _socket = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
    private uint _lastId = Display;

    public WaylandConnection(string path) => _socket.Connect(new UnixDomainSocketEndPoint(path));

    public void Dispose() => _socket.Dispose();

    // The id of a new object of the interface, which the compositor must offer.
    public uint Bind(string name, uint version)
    {
        uint registry = ++_lastId;
        Send(Display, DisplayGetRegistry, registry);
        (uint Name, uint Version)? offered = null;
        Roundtrip((sender, message, body) =>
        {
            if (sender != registry || message != RegistryGlobal)
            {
                return;
            }

            // A global's number, its interface as a string (its length with the 0 that ends it, then the text padded to
            // 4) and its version.
            int length = (int)Read(body, 4);
            if (Encoding.UTF8.GetString(body, 8, length - 1) == name)
            {
                offered = (Read(body, 0), Read(body, 8 + Padded(length)));
            }
        });
        (uint global, uint offeredVersion) = offered
            ?? throw new NotSupportedException($"The compositor doesn't offer {name}.");
        uint id = ++_lastId;
        Send(registry, RegistryBind, global, name, Math.Min(offeredVersion, version), id);
        return id;
    }

    // Sends a request; each argument is a uint or a string.
    public void Send(uint receiver, int request, params ReadOnlySpan<object> arguments)
    {
        using var body = new MemoryStream();
        foreach (object argument in arguments)
        {
            if (argument is string text)
            {
                byte[] bytes = new byte[Padded(Encoding.UTF8.GetByteCount(text) + 1)];
                Encoding.UTF8.GetBytes(text, bytes);
                Write(body, (uint)Encoding.UTF8.GetByteCount(text) + 1);
                body.Write(bytes);
            }
            else
            {
                Write(body, (uint)argument);
            }
        }

        using var message = new MemoryStream();
        Write(message, receiver);
        Write(message, ((uint)(HeaderSize + body.Length) << 16) | (uint)request);
        body.WriteTo(message);
        _socket.Send(message.ToArray());
    }

    // Waits until the compositor has done what it was sent, giving each event it sends meanwhile to the handler.
    public void Roundtrip(Action<uint, int, byte[]>? handle = null)
    {
        uint callback = ++_lastId;
        Send(Display, DisplaySync, callback);
        while (true)
        {
            byte[] header = Receive(HeaderSize);
            uint sender = Read(header, 0);
            uint sizeAndMessage = Read(header, 4);
            byte[] body = Receive((int)(sizeAndMessage >> 16) - HeaderSize);
            int message = (int)(sizeAndMessage & 0xFFFF);
            if (sender == callback)
            {
                return;
            }

            if (sender == Display && message == DisplayError)
            {
                // The object, the error's code and the message, a string.
                string reason = Encoding.UTF8.GetString(body, 12, (int)Read(body, 8) - 1);
                throw new IOException($"The compositor ended the connection: {reason}");
            }

            handle?.Invoke(sender, message, body);
        }
    }

    private byte[] Receive(int count)
    {
        byte[] bytes = new byte[count];
        int received = 0;
        while (received < count)
        {
            int read = _socket.Receive(bytes, received, count - received, SocketFlags.None);
            received += read > 0 ? read : throw new IOException("The compositor closed the connection.");
        }

        return bytes;
    }

    private static void Write(MemoryStream stream, uint value)
    {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
        stream.Write(bytes);
    }

    private static uint Read(byte[] bytes, int start) => BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(start));

    private static int Padded(int length) => (length + 3) & ~3;
}
