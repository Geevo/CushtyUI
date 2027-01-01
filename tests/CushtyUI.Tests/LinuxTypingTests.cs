using System.Runtime.CompilerServices;
using System.Text;
using CushtyUI.Platform;
using CushtyUI.Platform.Linux;
using CushtyUI.Platform.Wayland;
using CushtyUI.Platform.X11;

namespace CushtyUI.Tests;

// Dead keys and the Compose key in CushtyUI's own Linux windows. The keys come in as the compositor's and the X
// server's events do, to a window that is never shown, on a French keyboard with a Compose key whatever the
// desktop's is.
[NotInParallel] // the connection, its keymap and its events are the process's
public class LinuxTypingTests
{
    private const string French =
        """
        xkb_keymap {
            xkb_keycodes { include "evdev" };
            xkb_types { include "complete" };
            xkb_compat { include "complete" };
            xkb_symbols { include "pc+fr" key <MENU> { [ Multi_key ] }; };
        };
        """;

    private const uint DeadCircumflex = 26, LetterE = 18, Shift = 42, Control = 29;

    // A script's words: a key, a modifier held from there on ("free" lets go of them), or what happens between keys.
    public static IEnumerable<(string Script, string Typed)> Scripts() =>
    [
        ("^ e", "ê"), ("^ e e", "êe"), ("^ space", "^"), ("compose o c", "©"),
        ("^", ""), ("^ x", ""), ("^ x e", "e"), // not finished, and one that can't be
        ("^ shift e", "Ê"), ("^ ctrl free e", "ê"), ("^ ctrl shift free e", "ê"), // a modifier is no key of it
        ("^ ctrl c free e", "e"), ("^ click e", "e"), ("^ window e", "e"), ("^ field e", "e"), // left behind
        ("e hold", "ee"), ("^ hold e hold", "ê"),
    ];

    [Test]
    [MethodDataSource(nameof(Scripts))]
    public async Task OnWaylandASequenceOfKeysTypesItsResultOnce(string script, string typed)
    {
        await Assert.That(TypeOnWayland(script)).IsEqualTo(typed);
    }

    [Test]
    [MethodDataSource(nameof(Scripts))]
    public async Task OnX11ASequenceOfKeysTypesItsResultOnce(string script, string typed)
    {
        await Assert.That(TypeOnX11(script)).IsEqualTo(typed);
    }

    // An input method that took the sequence's later keys for itself: what the window had of it is not finished.
    [Test]
    public async Task WhatAnInputMethodWritesEndsTheSequence()
    {
        await Assert.That(TypeOnWayland("^ input-method e")).IsEqualTo("îe");
    }

    [Test]
    [Arguments("fr_FR.UTF-8", "de_DE.UTF-8", "en_GB.UTF-8", "fr_FR.UTF-8")]
    [Arguments("", "de_DE.UTF-8", "en_GB.UTF-8", "de_DE.UTF-8")]
    [Arguments(null, null, "en_GB.UTF-8", "en_GB.UTF-8")]
    [Arguments(null, "", null, "C")]
    public async Task TheUsersLanguagePicksTheTable(string? all, string? characters, string? language, string picked)
    {
        string locale = KeyText.LocaleOf(name => name switch
        {
            "LC_ALL" => all,
            "LC_CTYPE" => characters,
            _ => language,
        });
        await Assert.That(locale).IsEqualTo(picked);
    }

    [Test]
    public async Task ALanguageWithNoTableTypesEachKeysOwnText()
    {
        if (!OperatingSystem.IsLinux())
        {
            Skip.Test("libxkbcommon is Linux only");
        }

        await Assert.That(TypeIn("en_US.UTF-8", DeadCircumflex, LetterE)).IsEqualTo("ê");
        await Assert.That(TypeIn("no_SUCH.locale", DeadCircumflex, LetterE)).IsEqualTo("e");
    }

    [Test, NotInParallel] // allocation counters
    public async Task TypingAnAccentAllocatesNothing()
    {
        if (!OperatingSystem.IsLinux())
        {
            Skip.Test("libxkbcommon is Linux only");
        }

        await Assert.That(AllocatedByTyping()).IsEqualTo(0);
    }

    private static unsafe nint FrenchKeymap()
    {
        fixed (byte* text = Wl.Utf8(French))
        {
            const int TextV1 = 1;
            return Xkb.xkb_keymap_new_from_string(Xkb.xkb_context_new(0), text, TextV1, 0);
        }
    }

    private static string TypeIn(string locale, params uint[] keys)
    {
        nint state = Xkb.xkb_state_new(FrenchKeymap());
        var reader = new KeyText(locale);
        Span<char> text = stackalloc char[KeyText.MaxLength];
        var typed = new StringBuilder();
        foreach (uint evdev in keys)
        {
            int length = reader.Read(state, evdev + 8, shortcut: false, repeat: false, text);
            typed.Append(text[..length]);
        }

        return typed.ToString();
    }

    private static long AllocatedByTyping()
    {
        nint state = Xkb.xkb_state_new(FrenchKeymap());
        var reader = new KeyText("en_US.UTF-8");
        Span<char> text = stackalloc char[KeyText.MaxLength];
        long before = 0;
        for (int round = 0; round < 20; round++)
        {
            if (round == 10)
            {
                before = GC.GetAllocatedBytesForCurrentThread(); // the calls are bound by now
            }

            reader.Read(state, DeadCircumflex + 8, shortcut: false, repeat: false, text);
            reader.Read(state, LetterE + 8, shortcut: false, repeat: false, text);
        }

        return GC.GetAllocatedBytesForCurrentThread() - before;
    }

    private static string TypeOnWayland(string script)
    {
        if (!OperatingSystem.IsLinux() || !WaylandConnection.Connect())
        {
            Skip.Test("no Wayland compositor (WAYLAND_DISPLAY)");
        }

        using var keyboard = new WaylandKeyboard();
        return keyboard.Type(script);
    }

    private static string TypeOnX11(string script)
    {
        if (!OperatingSystem.IsLinux())
        {
            Skip.Test("X11 is Linux only");
        }

        using var keyboard = new X11Keyboard();
        return keyboard.Type(script);
    }

    private static unsafe byte[] TextOf(nint keymap)
    {
        const int TextV1 = 1;
        byte* text = Xkb.xkb_keymap_get_as_string(keymap, TextV1);
        byte[] copy = Wl.Utf8(Wl.Text(text)!);
        Libc.free(text);
        return copy;
    }

    private abstract class Keyboard : IDisposable
    {
        protected const uint ShiftBit = 1, ControlBit = 4;

        protected uint Held { get; private set; }

        public string Type(string script)
        {
            uint last = 0;
            foreach (string word in script.Split(' '))
            {
                switch (word)
                {
                    case "shift":
                        Press(Shift);
                        Hold(Held | ShiftBit);
                        break;
                    case "ctrl":
                        Press(Control);
                        Hold(Held | ControlBit);
                        break;
                    case "free":
                        Hold(0);
                        break;
                    case "hold":
                        Repeat(last);
                        break;
                    case "click":
                        Click();
                        break;
                    case "window":
                        LeaveAndReturn();
                        break;
                    case "field":
                        TakeText(true);
                        break;
                    case "input-method":
                        InputMethodWrites("î");
                        break;
                    default:
                        last = KeyOf(word);
                        Press(last);
                        break;
                }
            }

            Hold(0);
            return Typed();
        }

        private static uint KeyOf(string word) => word switch
        {
            "^" => DeadCircumflex,
            "e" => LetterE,
            "o" => 24,
            "x" => 45,
            "c" => 46,
            "space" => 57,
            "compose" => 127,
            _ => throw new ArgumentException(word),
        };

        private string Typed()
        {
            var typed = new StringBuilder();
            while (Pending.TryDequeue(out PlatformEvent input))
            {
                if (input.Kind == PlatformEventKind.TextInput)
                {
                    typed.Append(PlatformEvent.GetText(in input));
                }
            }

            return typed.ToString();
        }

        private void Hold(uint modifiers)
        {
            Held = modifiers;
            ModifiersChanged();
        }

        protected abstract Queue<PlatformEvent> Pending { get; }

        protected abstract void Press(uint evdev);

        protected abstract void Repeat(uint evdev);

        protected abstract void ModifiersChanged();

        protected abstract void Click();

        protected abstract void LeaveAndReturn();

        protected abstract void TakeText(bool wanted);

        protected virtual void InputMethodWrites(string text)
        {
        }

        public abstract void Dispose();
    }

    private sealed unsafe class WaylandKeyboard : Keyboard
    {
        private readonly WaylandWindow _window =
            new("typing test", new WindowBounds(null, null, 200, 100), true, WindowFrame.System, false);

        private readonly byte[]? _desktops = Xkb.Keymap == 0 ? null : TextOf(Xkb.Keymap);

        public WaylandKeyboard()
        {
            UseKeymap(Wl.Utf8(French));
            Enter();
            TakeText(true);
        }

        protected override Queue<PlatformEvent> Pending => WaylandConnection.Pending;

        private static void Send(uint opcode, params WlArgument[] args)
        {
            fixed (WlArgument* pointer = args)
            {
                WaylandConnection.OnKeyboard(opcode, pointer);
            }
        }

        private static void UseKeymap(byte[] text)
        {
            int fd = Libc.memfd_create("keymap", 0);
            fixed (byte* bytes = text)
            {
                Libc.write(fd, bytes, (nuint)text.Length);
            }

            const uint Keymap = 0, TextV1 = 1;
            Send(Keymap, WlArgument.Of(TextV1), WlArgument.Of(fd), WlArgument.Of((uint)text.Length));
        }

        private void Enter() => Send(1, default, WlArgument.Of(_window.NativeHandle), default);

        private void Leave() => Send(2, default, WlArgument.Of(_window.NativeHandle));

        protected override void Press(uint evdev)
        {
            const uint Key = 3, Released = 0, Pressed = 1;
            Send(Key, default, default, WlArgument.Of(evdev), WlArgument.Of(Pressed));
            Send(Key, default, default, WlArgument.Of(evdev), WlArgument.Of(Released));
        }

        protected override void Repeat(uint evdev) => WaylandConnection.OnKey(evdev, down: true, repeat: true);

        protected override void ModifiersChanged() => Send(4, default, WlArgument.Of(Held), default, default, default);

        protected override void Click()
        {
            const uint Enter = 0, Leave = 1, Button = 3, Left = 0x110;
            WlArgument* args = stackalloc WlArgument[4];
            (args[0], args[1], args[2], args[3]) = (default, WlArgument.Of(_window.NativeHandle), default, default);
            WaylandConnection.OnPointer(Enter, args);
            (args[1], args[2], args[3]) = (default, WlArgument.Of(Left), WlArgument.Of(1u));
            WaylandConnection.OnPointer(Button, args);
            args[3] = default;
            WaylandConnection.OnPointer(Button, args);
            WaylandConnection.OnPointer(Leave, args);
        }

        protected override void LeaveAndReturn()
        {
            Leave();
            Enter();
        }

        protected override void TakeText(bool wanted) => WaylandConnection.SetTextInput(wanted);

        protected override void InputMethodWrites(string text)
        {
            const uint CommitString = 3, Done = 5;
            fixed (byte* bytes = Wl.Utf8(text))
            {
                WlArgument argument = WlArgument.Of((nint)bytes);
                WaylandConnection.OnTextInput(CommitString, &argument);
                WaylandConnection.OnTextInput(Done, &argument);
            }
        }

        public override void Dispose()
        {
            TakeText(false);
            Leave();
            if (_desktops == null)
            {
                Xkb.Use(0);
            }
            else
            {
                UseKeymap(_desktops);
            }

            _window.Dispose();
        }
    }

    private sealed unsafe class X11Keyboard : Keyboard
    {
        // A window with no server behind it: reading a key needs only which window it is.
        private readonly X11Window _window =
            (X11Window)RuntimeHelpers.GetUninitializedObject(typeof(X11Window));

        private readonly nint _desktops = Xkb.Keymap;

        public X11Keyboard()
        {
            X11Connection.AddWindow(_window);
            nint keymap = FrenchKeymap();
            X11Connection.UseKeymap(keymap, Xkb.xkb_state_new(keymap));
            Focus(X11Connection.FocusIn);
            TakeText(true);
        }

        protected override Queue<PlatformEvent> Pending => X11Connection.Pending;

        // A key's or a button's event: what it is, the key or button, the window and the modifiers held.
        private void Send(int type, uint detail)
        {
            byte* xEvent = stackalloc byte[32];
            new Span<byte>(xEvent, 32).Clear();
            (xEvent[0], xEvent[1]) = ((byte)type, (byte)detail);
            *(uint*)(xEvent + 12) = _window.Handle;
            *(ushort*)(xEvent + 28) = (ushort)Held;
            X11Connection.Handle(xEvent);
        }

        private void Focus(int type)
        {
            const byte Nonlinear = 3;
            byte* xEvent = stackalloc byte[32];
            new Span<byte>(xEvent, 32).Clear();
            (xEvent[0], xEvent[1]) = ((byte)type, Nonlinear);
            *(uint*)(xEvent + 4) = _window.Handle;
            X11Connection.Handle(xEvent);
        }

        protected override void Press(uint evdev) => Send(X11Connection.KeyPress, evdev + 8);

        protected override void Repeat(uint evdev) =>
            X11Connection.Key(_window, evdev + 8, Held, down: true, repeat: true);

        protected override void ModifiersChanged()
        {
            // each event carries them
        }

        protected override void Click()
        {
            Send(X11Connection.ButtonPress, 1);
            Send(X11Connection.ButtonRelease, 1);
        }

        protected override void LeaveAndReturn()
        {
            Focus(X11Connection.FocusOut);
            Focus(X11Connection.FocusIn);
        }

        protected override void TakeText(bool wanted) => X11Connection.SetTextInput(wanted);

        public override void Dispose()
        {
            TakeText(false);
            X11Connection.RemoveWindow(_window);
            Xkb.Use(_desktops);
            X11Connection.ReadKeymap(); // the server's again, where there is one
        }
    }
}
