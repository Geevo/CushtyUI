using System.Buffers.Binary;
using System.Runtime.InteropServices;
using CushtyUI.Platform;
using CushtyUI.Platform.Linux;
using CushtyUI.Platform.Wayland;

namespace CushtyUI.Tests;

// The cursor on a compositor without wp_cursor_shape_manager_v1. None here lacks it, so the pointer is a second
// connection's, to a socket whose other end reads the requests as a compositor would; the cursor theme is the test's.
[NotInParallel] // the connection, its pointer and the environment are the process's
public class WaylandCursorThemeTests
{
    private const string Unreadable = "the compositor was sent something it can't read";

    // The theme has text (10 x 20 and twice that), hand2 (24 x 24, and 49 x 48, which scale 2 doesn't divide) and
    // left_ptr (24 x 24 only).
    [Test]
    [Arguments(PointerCursor.Text, 1f, "10x20 at scale 1, hotspot 5,10")]
    [Arguments(PointerCursor.Text, 2f, "20x40 at scale 2, hotspot 5,10")]
    [Arguments(PointerCursor.Text, 1.25f, "20x40 at scale 2, hotspot 5,10")]
    [Arguments(PointerCursor.Text, 3f, "20x40 at scale 2, hotspot 5,10")]
    [Arguments(PointerCursor.Pointer, 1f, "24x24 at scale 1, hotspot 8,2")]
    [Arguments(PointerCursor.Pointer, 2f, "24x24 at scale 1, hotspot 8,2")]
    [Arguments(PointerCursor.Wait, 1f, "24x24 at scale 1, hotspot 1,1")]
    [Arguments(PointerCursor.Default, 2f, "24x24 at scale 1, hotspot 1,1")]
    public async Task TheThemesCursorShowsAtItsOwnSize(PointerCursor cursor, float scale, string shown)
    {
        using Desktop desktop = Open();
        desktop.Scale(scale);
        desktop.Enter(serial: 7);
        WaylandConnection.SetCursor(cursor);
        await Assert.That(desktop.Shown()).IsEqualTo(shown + ", serial 7");
    }

    [Test]
    public async Task TheUsersCursorSizeIsKept()
    {
        using Desktop desktop = Open(size: "48");
        desktop.Scale(1);
        desktop.Enter(serial: 7);
        WaylandConnection.SetCursor(PointerCursor.Text);
        await Assert.That(desktop.Shown()).IsEqualTo("20x40 at scale 1, hotspot 10,20, serial 7");
    }

    [Test]
    public async Task AScreenWithAnotherScaleChangesTheCursorUnderTheStillPointer()
    {
        using Desktop desktop = Open();
        desktop.Scale(1);
        desktop.Enter(serial: 7);
        WaylandConnection.SetCursor(PointerCursor.Text);
        desktop.Scale(2);
        string larger = desktop.Shown();
        desktop.Scale(1);
        await Assert.That(larger).IsEqualTo("20x40 at scale 2, hotspot 5,10, serial 7");
        await Assert.That(desktop.Shown()).IsEqualTo("10x20 at scale 1, hotspot 5,10, serial 7");
    }

    [Test]
    public async Task AThemeThatIsNotThereStopsNothing()
    {
        using Desktop desktop = Open(theme: "no-such-theme");
        desktop.Enter(serial: 7);
        WaylandConnection.SetCursor(PointerCursor.Grab);
        await Assert.That(desktop.Shown()).IsNotEqualTo(Unreadable);
    }

    [Test]
    public async Task WithCursorShapesNoThemeIsLoaded()
    {
        using Desktop desktop = Open(shapes: true);
        desktop.Enter(serial: 7);
        WaylandConnection.SetCursor(PointerCursor.Text);
        desktop.Scale(2);
        await Assert.That(desktop.Shown()).IsEqualTo("shape 9, serial 7");
        await Assert.That(WaylandConnection.CursorTheme).IsNull();
    }

    private static Desktop Open(string theme = "test", string size = "24", bool shapes = false)
    {
        if (!OperatingSystem.IsLinux() || !WaylandConnection.Connect())
        {
            Skip.Test("no Wayland compositor (WAYLAND_DISPLAY)");
        }

        return new Desktop(theme, size, shapes);
    }

    private sealed unsafe class Desktop : IDisposable
    {
        private readonly WaylandWindow _window =
            new("cursor test", new WindowBounds(null, null, 200, 100), true, WindowFrame.System, false);

        private readonly (nint Compositor, nint Shm, nint Pointer, nint Shapes, nint Device) _real =
            (WaylandConnection.Compositor, WaylandConnection.Shm, WaylandConnection.Pointer,
                WaylandConnection.CursorShapeManager, WaylandConnection.CursorDevice);

        private readonly string? _theme = Environment.GetEnvironmentVariable("XCURSOR_THEME");
        private readonly string? _size = Environment.GetEnvironmentVariable("XCURSOR_SIZE");
        private readonly string? _path = Environment.GetEnvironmentVariable("XCURSOR_PATH");
        private readonly string _themes = Directory.CreateTempSubdirectory("cushtyui-cursors").FullName;
        private readonly nint _display, _registry;
        private readonly int _socket;

        // What the compositor knows: its objects, and the cursor as last committed.
        private readonly Dictionary<uint, string> _objects = [];
        private readonly Dictionary<uint, string> _buffers = [];
        private string _cursor = "no cursor set", _hotspot = "", _buffer = "";
        private uint _surface;
        private int _scale = 1;

        public Desktop(string theme, string size, bool shapes)
        {
            WriteTheme();
            Environment.SetEnvironmentVariable("XCURSOR_THEME", theme);
            Environment.SetEnvironmentVariable("XCURSOR_SIZE", size);
            SetPath(_themes);

            const int Unix = 1, Stream = 1;
            int* ends = stackalloc int[2];
            if (CursorNative.socketpair(Unix, Stream, 0, ends) != 0)
            {
                throw new InvalidOperationException("no socket pair");
            }

            _socket = ends[1];
            _display = CursorNative.wl_display_connect_to_fd(ends[0]);
            _registry = Wl.Create(_display, 1, WaylandProtocols.Registry, [default]);
            WaylandConnection.Compositor = Bind(WaylandProtocols.Compositor, 4, "compositor");
            WaylandConnection.Shm = Bind(WaylandProtocols.Shm, 1, "shm");
            nint seat = Bind(WaylandProtocols.Seat, 5, "seat");
            WaylandConnection.Pointer = Known(Wl.Create(seat, 0, WaylandProtocols.Pointer, [default]), "pointer");
            WaylandConnection.CursorShapeManager = WaylandConnection.CursorDevice = 0;
            if (shapes)
            {
                nint manager = Bind(WaylandProtocols.CursorShapeManager, 1, "shapes");
                WaylandConnection.CursorShapeManager = manager;
                WaylandConnection.CursorDevice = Known(
                    Wl.Create(
                        manager, 1, WaylandProtocols.CursorShapeDevice,
                        [default, WlArgument.Of(WaylandConnection.Pointer)]),
                    "device");
            }

            WaylandConnection.CursorTheme = null;
        }

        private nint Bind(WlInterface* made, uint version, string name)
        {
            WlArgument* args = stackalloc WlArgument[4];
            (args[0], args[1]) = (WlArgument.Of(1u), WlArgument.Of((nint)made->Name));
            (args[2], args[3]) = (WlArgument.Of(version), default);
            return Known(Wl.wl_proxy_marshal_array_flags(_registry, 0, made, version, 0, args), name);
        }

        private nint Known(nint proxy, string name)
        {
            _objects[CursorNative.wl_proxy_get_id(proxy)] = name;
            return proxy;
        }

        public void Scale(float scale)
        {
            WlArgument preferred = WlArgument.Of((uint)MathF.Round(scale * 120));
            _window.OnEvent(WaylandObject.FractionalScale, 0, &preferred);
        }

        public void Enter(uint serial)
        {
            const int Middle = 50 * 256;
            WlArgument* args = stackalloc WlArgument[4];
            (args[0], args[1]) = (WlArgument.Of(serial), WlArgument.Of(_window.NativeHandle));
            (args[2], args[3]) = (WlArgument.Of(Middle), WlArgument.Of(Middle));
            WaylandConnection.OnPointer(0, args);
        }

        /// <summary>The cursor the compositor shows, from every request sent so far.</summary>
        public string Shown()
        {
            const int DontWait = 0x40;
            Wl.wl_display_flush(_display);
            var sent = new List<byte>();
            byte[] part = new byte[4096];
            fixed (byte* bytes = part)
            {
                for (nint read; (read = CursorNative.recv(_socket, bytes, (nuint)part.Length, DontWait)) > 0;)
                {
                    sent.AddRange(part.AsSpan(0, (int)read));
                }
            }

            ReadOnlySpan<byte> left = CollectionsMarshal.AsSpan(sent);
            while (left.Length >= 8)
            {
                uint header = BinaryPrimitives.ReadUInt32LittleEndian(left[4..]);
                int length = (int)(header >> 16);
                if (length < 8 || length > left.Length)
                {
                    return Unreadable;
                }

                ReadOnlySpan<uint> args = MemoryMarshal.Cast<byte, uint>(left[8..length]);
                Take(BinaryPrimitives.ReadUInt32LittleEndian(left), header & 0xFFFF, args);
                left = left[length..];
            }

            return _cursor;
        }

        private void Take(uint id, uint opcode, ReadOnlySpan<uint> args)
        {
            switch (_objects.GetValueOrDefault(id), opcode)
            {
                case ("compositor", 0):
                    _objects[args[0]] = "surface";
                    break;
                case ("shm", 0):
                    _objects[args[0]] = "pool";
                    break;
                case ("pool", 0): // create_buffer(id, offset, width, height, stride, format)
                    _buffers[args[0]] = $"{args[2]}x{args[3]}";
                    break;
                case ("pointer", 0): // set_cursor(serial, surface, x, y)
                    _surface = args[1];
                    _hotspot = $"hotspot {args[2]},{args[3]}, serial {args[0]}";
                    break;
                case ("surface", 1) when id == _surface: // attach(buffer, x, y)
                    _buffer = _buffers[args[0]];
                    break;
                case ("surface", 8) when id == _surface: // set_buffer_scale(scale)
                    _scale = (int)args[0];
                    break;
                case ("surface", 6) when id == _surface: // commit
                    _cursor = $"{_buffer} at scale {_scale}, {_hotspot}";
                    break;
                case ("device", 1): // set_shape(serial, shape)
                    _cursor = $"shape {args[1]}, serial {args[0]}";
                    break;
                default:
                    break;
            }
        }

        private void WriteTheme()
        {
            string cursors = Directory.CreateDirectory(Path.Combine(_themes, "test", "cursors")).FullName;
            WriteCursor(Path.Combine(cursors, "text"), (24, 10, 20, 5, 10), (48, 20, 40, 10, 20));
            WriteCursor(Path.Combine(cursors, "hand2"), (24, 24, 24, 8, 2), (48, 49, 48, 16, 4));
            WriteCursor(Path.Combine(cursors, "left_ptr"), (24, 24, 24, 1, 1));
        }

        // An Xcursor file: a header, a table of its pictures, then each picture's own header and pixels.
        private static void WriteCursor(string path, params (int Size, int Width, int Height, int X, int Y)[] pictures)
        {
            const int Magic = 0x72756358, FileVersion = 0x10000, FileHeader = 16, Entry = 12;
            const int Picture = unchecked((int)0xFFFD0002), PictureHeader = 36;
            using var file = new BinaryWriter(File.Create(path));
            Write(file, Magic, FileHeader, FileVersion, pictures.Length);
            int position = FileHeader + (Entry * pictures.Length);
            foreach ((int size, int width, int height, _, _) in pictures)
            {
                Write(file, Picture, size, position);
                position += PictureHeader + (width * height * 4);
            }

            foreach ((int size, int width, int height, int x, int y) in pictures)
            {
                Write(file, PictureHeader, Picture, size, 1, width, height, x, y, 0);
                file.Write(new byte[width * height * 4]);
            }
        }

        private static void Write(BinaryWriter file, params int[] values)
        {
            foreach (int value in values)
            {
                file.Write(value);
            }
        }

        // libwayland-cursor reads the C library's environment, which .NET's own copy doesn't change.
        private static void SetPath(string? path)
        {
            if (path == null)
            {
                CursorNative.unsetenv("XCURSOR_PATH");
            }
            else
            {
                CursorNative.setenv("XCURSOR_PATH", path, 1);
            }
        }

        public void Dispose()
        {
            WaylandConnection.OnPointer(1, null); // leave
            WaylandConnection.SetCursor(PointerCursor.Default);
            WaylandConnection.CursorTheme = null;
            (WaylandConnection.Compositor, WaylandConnection.Shm, WaylandConnection.Pointer) =
                (_real.Compositor, _real.Shm, _real.Pointer);
            (WaylandConnection.CursorShapeManager, WaylandConnection.CursorDevice) = (_real.Shapes, _real.Device);
            _window.Dispose();
            Wl.wl_display_disconnect(_display);
            Libc.close(_socket);
            Environment.SetEnvironmentVariable("XCURSOR_THEME", _theme);
            Environment.SetEnvironmentVariable("XCURSOR_SIZE", _size);
            SetPath(_path);
            Directory.Delete(_themes, recursive: true);
        }
    }
}

internal static unsafe partial class CursorNative
{
    private const string LibC = "libc.so.6";

    [LibraryImport(LibC)]
    public static partial int socketpair(int domain, int type, int protocol, int* ends);

    [LibraryImport(LibC)]
    public static partial nint recv(int fd, byte* buffer, nuint length, int flags);

    [LibraryImport(LibC, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int setenv(string name, string value, int overwrite);

    [LibraryImport(LibC, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int unsetenv(string name);

    [LibraryImport(Wl.Client)]
    public static partial nint wl_display_connect_to_fd(int fd);

    [LibraryImport(Wl.Client)]
    public static partial uint wl_proxy_get_id(nint proxy);
}
