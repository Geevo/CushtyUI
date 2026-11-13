using System.Runtime.CompilerServices;

namespace GpuCs.Platform;

public enum PlatformEventKind : byte
{
    None,
    Quit,
    CloseRequested,
    /// <summary>Pixel size and/or DPI scale changed. <see cref="PlatformEvent.Width"/>/<see cref="PlatformEvent.Height"/> are physical pixels.</summary>
    Resized,
    PointerMove,
    PointerDown,
    PointerUp,
    PointerLeave,
    KeyDown,
    KeyUp,
    Hidden,
    Shown,
    /// <summary>Wheel or trackpad scroll at (X, Y); <see cref="PlatformEvent.DeltaX"/>/<see cref="PlatformEvent.DeltaY"/> are logical px (positive = content moves up/left).</summary>
    Wheel,
    /// <summary>
    /// Sent by the host when the render thread moved content on its own (scrolling), so what is under the
    /// pointer may have changed without the pointer moving.
    /// </summary>
    PresentationChanged,
    /// <summary>
    /// The platform needs a frame at the current size (<see cref="PlatformEvent.Width"/>/<see cref="PlatformEvent.Height"/>
    /// in physical pixels). Hosts present one even when nothing changed; interactive resizes stall without it.
    /// </summary>
    Exposed,
    /// <summary>Committed text (typing, an IME commit, a dead-key result): <see cref="PlatformEvent.GetText"/>. Only while text input is on.</summary>
    TextInput,
    /// <summary>
    /// IME composition in progress: <see cref="PlatformEvent.GetText"/> is the whole uncommitted string (empty = composition ended)
    /// and <see cref="PlatformEvent.EditCursor"/> the cursor inside it.
    /// </summary>
    TextEditing,
    /// <summary>The window got keyboard focus (it is the active window).</summary>
    Activated,
    /// <summary>The window lost keyboard focus.</summary>
    Deactivated,
    /// <summary>
    /// Nothing happened in the window: something outside the event queue (the accessibility bridge) asked the
    /// app thread to run. Hosts look at it after the batch.
    /// </summary>
    Wake,
}

[Flags]
public enum KeyModifiers : byte { None = 0, Shift = 1, Ctrl = 2, Alt = 4, Meta = 8 }

public enum PointerButton : byte { None = 0, Left = 1, Middle = 2, Right = 3 }

/// <summary>Platform-neutral input/window event. Pointer coordinates are logical pixels.</summary>
public struct PlatformEvent
{
    public PlatformEventKind Kind;
    public PointerButton Button;
    public bool Repeat;
    public float X;
    public float Y;
    public int Width;
    public int Height;
    public float Scale;
    /// <summary>Platform key code (SDL keycode for the SDL backend; letters are lower-case ASCII).</summary>
    public int Key;
    public KeyModifiers Modifiers;
    public float DeltaX;
    public float DeltaY;
    /// <summary>When the OS produced the event, as a <see cref="System.Diagnostics.Stopwatch"/> timestamp.</summary>
    public long Timestamp;
    /// <summary>Click count of a <see cref="PlatformEventKind.PointerDown"/> (2 = double click, 3 = triple).</summary>
    public byte Clicks;
    /// <summary>Cursor inside a <see cref="PlatformEventKind.TextEditing"/> composition (UTF-16 index; -1 = at its end).</summary>
    public int EditCursor;

    /// <summary>Characters carried inline, so text events allocate nothing. Longer commits arrive as several events.</summary>
    public const int MaxText = 64;
    public EventText Text;
    public int TextLength;

    [InlineArray(MaxText)]
    public struct EventText { private char _c; }

    /// <summary>The text of a <see cref="PlatformEventKind.TextInput"/>/<see cref="PlatformEventKind.TextEditing"/> event.</summary>
    public static ReadOnlySpan<char> GetText(in PlatformEvent ev) => ((ReadOnlySpan<char>)ev.Text)[..ev.TextLength];

    /// <summary>Copies up to <see cref="MaxText"/> characters in (not splitting a surrogate pair); returns how many were taken.</summary>
    public int SetText(ReadOnlySpan<char> text)
    {
        int n = Math.Min(text.Length, MaxText);
        if (n < text.Length && n > 0 && char.IsHighSurrogate(text[n - 1])) n--;
        text[..n].CopyTo(Text);
        TextLength = n;
        return n;
    }
}

/// <summary>
/// Text input services of the window (main thread): IME on/off, where the IME's candidate window goes,
/// and the clipboard.
/// </summary>
public interface ITextInputHost
{
    /// <summary>Starts delivering <see cref="PlatformEventKind.TextInput"/>/<see cref="PlatformEventKind.TextEditing"/> (and shows an on-screen keyboard where there is one).</summary>
    void StartTextInput();
    void StopTextInput();
    /// <summary>The focused field's area and the caret's x offset in it, in logical px: the IME puts its candidate window there.</summary>
    void SetTextInputArea(RectF area, float caretX);
    void SetClipboardText(ReadOnlySpan<char> text);
    /// <summary>Reads the clipboard into <paramref name="buffer"/> (grown if needed); returns the length, 0 if empty.</summary>
    int GetClipboardText(ref char[] buffer);
}

/// <summary>Well-known key codes (match ASCII / SDL keycodes for printable keys).</summary>
public static class Keys
{
    public const int Tab = 0x09;
    public const int Enter = 0x0D;
    public const int Escape = 0x1B;
    public const int Space = 0x20;
    public const int Backspace = 0x08;
    public const int Delete = 0x7F;
    public const int KeypadEnter = (1 << 30) | 88;

    // Non-printable keys: SDL scancode | 1 << 30.
    private const int Mask = 1 << 30;
    public const int Right = Mask | 79;
    public const int Left = Mask | 80;
    public const int Down = Mask | 81;
    public const int Up = Mask | 82;
    public const int Home = Mask | 74;
    public const int PageUp = Mask | 75;
    public const int End = Mask | 77;
    public const int PageDown = Mask | 78;
}
