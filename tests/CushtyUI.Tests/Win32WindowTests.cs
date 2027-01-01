using System.Runtime.InteropServices;
using CushtyUI.Platform;
using CushtyUI.Platform.Win32;

namespace CushtyUI.Tests;

// CushtyUI's own windows on user32 (CUSHTY_PLATFORM=win32): a real window, sent the messages Windows sends, and what
// the app is told of them read back from the queue.
[NotInParallel("windows")]
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public partial class Win32WindowTests
{
    private const uint KeyDownMessage = 0x0100, CharMessage = 0x0102, CloseMessage = 0x0010;
    private const uint LeftDownMessage = 0x0201, LeftUpMessage = 0x0202, WheelMessage = 0x020A;
    private const int VirtualKeyA = 0x41, VirtualKeyDown = 0x28;

    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct Point { public int X, Y; }

    [LibraryImport("user32.dll", EntryPoint = "SendMessageW")]
    private static partial nint SendMessage(nint window, uint message, nint wParam, nint lParam);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetClientRect(nint window, out Rect rect);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ClientToScreen(nint window, ref Point point);

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public uint Size;
        public Rect Monitor, Work;
        public uint Flags;
    }

    [LibraryImport("user32.dll")]
    private static partial nint MonitorFromPoint(Point point, uint flags);

    [LibraryImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetMonitorInfo(nint monitor, ref MonitorInfo info);

    private static Win32Window Open(WindowFrame frame = WindowFrame.Custom)
    {
        if (!OperatingSystem.IsWindows())
        {
            Skip.Test("Windows only");
        }

        var window = new Win32Window("win32 test", new WindowBounds(null, null, 640, 400), true, frame, false);
        Drain();
        return window;
    }

    private static List<PlatformEvent> Drain()
    {
        var events = new List<PlatformEvent>();
        while (Win32Window.PollAny(out PlatformEvent platformEvent))
        {
            events.Add(platformEvent);
        }

        return events;
    }

    private static nint At(int x, int y) => (y << 16) | (x & 0xFFFF);

    [Test]
    [Arguments(WindowFrame.Custom)]
    [Arguments(WindowFrame.System)]
    public async Task TheClientAreaIsTheSizeAskedFor(WindowFrame frame)
    {
        using Win32Window window = Open(frame);
        GetClientRect(window.NativeHandle, out Rect client);
        int width = (int)MathF.Round(640 * window.Scale), height = (int)MathF.Round(400 * window.Scale);

        await Assert.That((client.Right, client.Bottom)).IsEqualTo((width, height));
        await Assert.That(window.PixelSize).IsEqualTo((width, height));
    }

    [Test]
    [Arguments(WindowFrame.Custom)]
    [Arguments(WindowFrame.System)]
    public async Task AWindowWithNoPlaceIsCentredOnThePrimaryMonitor(WindowFrame frame)
    {
        using Win32Window window = Open(frame);
        var info = new MonitorInfo { Size = (uint)Marshal.SizeOf<MonitorInfo>() };
        GetMonitorInfo(MonitorFromPoint(default, 1), ref info);
        var corner = new Point();
        ClientToScreen(window.NativeHandle, ref corner);
        (int width, int height) = window.PixelSize;
        int left = info.Work.Left + ((info.Work.Right - info.Work.Left - width) / 2);
        int top = info.Work.Top + ((info.Work.Bottom - info.Work.Top - height) / 2);

        await Assert.That((corner.X, corner.Y)).IsEqualTo((left, top));
    }

    [Test]
    public async Task APlacementIsTheClientAreasCorner()
    {
        if (!OperatingSystem.IsWindows())
        {
            Skip.Test("Windows only");
        }

        var placement = new WindowBounds(200, 150, 500, 300);
        using var window = new Win32Window("win32 test", placement, true, WindowFrame.System, false);
        var corner = new Point();
        ClientToScreen(window.NativeHandle, ref corner);

        await Assert.That((corner.X, corner.Y)).IsEqualTo((200, 150));
    }

    [Test]
    public async Task ALockedScreenIsTold()
    {
        const uint SessionChangeMessage = 0x02B1;
        const nint Lock = 7;
        const nint Unlock = 8;
        using Win32Window window = Open();
        SendMessage(window.NativeHandle, SessionChangeMessage, Lock, 0);
        SendMessage(window.NativeHandle, SessionChangeMessage, Unlock, 0);

        List<PlatformEvent> told = Drain();
        string kinds = string.Join(" ", told.Select(raised => raised.Kind));
        await Assert.That(kinds).IsEqualTo("ScreenLocked ScreenUnlocked");
        await Assert.That(told.All(raised => raised.WindowId == window.Id)).IsTrue();
    }

    [Test]
    public async Task AKeyIsItsUnshiftedKeycodeAndTextComesOnlyWhileAFieldTakesIt()
    {
        using Win32Window window = Open();
        SendMessage(window.NativeHandle, KeyDownMessage, VirtualKeyA, 1);
        SendMessage(window.NativeHandle, KeyDownMessage, VirtualKeyDown, 1 | (1 << 24));
        SendMessage(window.NativeHandle, CharMessage, 'é', 1);
        List<PlatformEvent> withoutField = Drain();
        window.StartTextInput();
        SendMessage(window.NativeHandle, CharMessage, 'é', 1);
        List<PlatformEvent> withField = Drain();
        window.StopTextInput();

        string keys = string.Join(" ", withoutField.Select(raised => $"{raised.Kind}:{raised.Key}"));
        await Assert.That(keys).IsEqualTo($"KeyDown:{(int)'a'} KeyDown:{Keys.Down}");
        PlatformEvent text = withField.Single(raised => raised.Kind == PlatformEventKind.TextInput);
        await Assert.That(PlatformEvent.GetText(text).ToString()).IsEqualTo("é");
    }

    [Test]
    public async Task APressAndTheWheelComeInLogicalPixelsWhereThePointerIs()
    {
        using Win32Window window = Open();
        float scale = window.Scale;
        nint hwnd = window.NativeHandle;
        SendMessage(hwnd, LeftDownMessage, 1, At((int)(100 * scale), (int)(50 * scale)));
        SendMessage(hwnd, LeftUpMessage, 0, At((int)(100 * scale), (int)(50 * scale)));
        var screen = new Point { X = (int)(200 * scale), Y = (int)(120 * scale) };
        ClientToScreen(hwnd, ref screen);
        SendMessage(hwnd, WheelMessage, -120 << 16, At(screen.X, screen.Y));
        List<PlatformEvent> events = Drain();

        PlatformEvent down = events.Single(raised => raised.Kind == PlatformEventKind.PointerDown);
        PlatformEvent up = events.Single(raised => raised.Kind == PlatformEventKind.PointerUp);
        PlatformEvent wheel = events.Single(raised => raised.Kind == PlatformEventKind.Wheel);
        await Assert.That((down.X, down.Y, down.Button, down.Clicks))
            .IsEqualTo((100f, 50f, PointerButton.Left, (byte)1));
        await Assert.That((up.X, up.Y)).IsEqualTo((100f, 50f));
        await Assert.That((wheel.X, wheel.Y)).IsEqualTo((200f, 120f));
        await Assert.That(wheel.DeltaY).IsGreaterThan(0); // towards the user: the content moves up
    }

    [Test]
    public async Task CloseAsksTheAppAndLeavesTheWindowOpen()
    {
        using Win32Window window = Open();
        SendMessage(window.NativeHandle, CloseMessage, 0, 0);
        List<PlatformEvent> events = Drain();

        bool closeAsked = events.Any(raised => raised.Kind == PlatformEventKind.CloseRequested
            && raised.WindowId == window.Id);
        await Assert.That(closeAsked).IsTrue();
        await Assert.That(window.NativeHandle).IsNotEqualTo(0);
    }

    // The display slowing down or speeding up moves no window, and a frame is paced by the rate it has now.
    [Test]
    public async Task ADisplayGivenOtherSettingsIsHeardOf()
    {
        const uint DisplayChangeMessage = 0x007E;
        using Win32Window window = Open();
        SendMessage(window.NativeHandle, DisplayChangeMessage, 32, At(1920, 1080));

        bool heard = Drain().Any(raised => raised.Kind == PlatformEventKind.DisplayChanged
            && raised.WindowId == window.Id);
        await Assert.That(heard).IsTrue();
    }

    [Test]
    public async Task ASizeStillWaitingGivesWayToTheNext()
    {
        // Win32Window's statics ask kernel32 for the module, whatever is called on it.
        if (!OperatingSystem.IsWindows())
        {
            Skip.Test("Windows only");
        }

        static PlatformEvent Resized(uint window, int width) =>
            new() { Kind = PlatformEventKind.Resized, WindowId = window, Width = width, Height = 100, Scale = 1 };

        var pending = new Queue<PlatformEvent>();
        PlatformEvent other = Resized(2, 700), later = Resized(1, 302);
        pending.Enqueue(other);
        await Assert.That(Win32Window.ResizeWaiting(pending, in later)).IsFalse();
        pending.Enqueue(Resized(1, 301));
        pending.Enqueue(new PlatformEvent { Kind = PlatformEventKind.PointerUp, WindowId = 1, Width = 5 });
        await Assert.That(Win32Window.ResizeWaiting(pending, in later)).IsTrue();
        int[] widths = [.. pending.Select(waiting => waiting.Width)];
        await Assert.That(string.Join(" ", widths)).IsEqualTo("700 302 5");
    }
}
