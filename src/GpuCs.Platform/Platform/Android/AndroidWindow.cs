namespace GpuCs.Platform.Android;

/// <summary>
/// The activity's window, the one an Android app has: the whole screen, drawn by Vulkan through its ANativeWindow, at
/// the display's density. There's no frame, nothing to move or resize, and no clipboard or text input yet: the
/// clipboard is the app's own, and the keys are the remote's (<see cref="AndroidKeys"/>).
/// </summary>
public sealed class AndroidWindow : IPlatformWindow
{
    /// <summary>The window's id in its events: there's only the one.</summary>
    public const uint WindowId = 1;

    private static readonly TimeSpan WindowWait = TimeSpan.FromSeconds(10);
    private string _clipboard = "";

    /// <summary>Takes the activity's window, waiting for the framework to make it.</summary>
    /// <exception cref="InvalidOperationException">The activity has had no window for 10 s.</exception>
    public AndroidWindow()
    {
        if (!AndroidActivity.WaitForWindow(WindowWait))
        {
            throw new InvalidOperationException("The activity has no window to draw in.");
        }
    }

    public uint Id => WindowId;

    public string VideoDriver => "android";

    public WindowFrame Frame => WindowFrame.System;

    public int Inset => 0;

    public float Scale => AndroidActivity.Scale;

    public (int Width, int Height) PixelSize => AndroidActivity.WindowSize;

    public (int X, int Y) Position => (0, 0);

    public uint DisplayId => 1;

    public string DisplayName => "Android";

    public float RefreshRate => 0;

    public nint NativeHandle => 0;

    public bool DrawsOnlyOnceShown => false;

    public bool IsShown { get; private set; }

    public IFileDialogHost FileDialogs => NoFileDialogs.Instance;

    public bool IsMaximized => true;

    public WindowCapabilities Capabilities => WindowCapabilities.None;

    public bool Remote => true;

    /// <summary>The system's light or dark mode.</summary>
    public static UI.SystemTheme SystemTheme => AndroidActivity.Theme;

    public static bool WaitAny(out PlatformEvent platformEvent, int timeoutMs) =>
        AndroidActivity.WaitAny(out platformEvent, timeoutMs);

    public static bool PollAny(out PlatformEvent platformEvent) => AndroidActivity.PollAny(out platformEvent);

    public void Show()
    {
        IsShown = true;
        AndroidActivity.Post(PlatformEventKind.Activated);
    }

    public void Raise()
    {
    }

    public void SetParent(IPlatformWindow? parent, bool modal)
    {
    }

    public void SetMinimumSize(int width, int height)
    {
    }

    public bool SetIcon(int width, int height, ReadOnlySpan<byte> rgba) => false;

    public NativeSurface GetNativeSurface() => new(NativeSurfaceKind.Android, 0, AndroidActivity.Window);

    public void Wake() => AndroidActivity.Post(PlatformEventKind.PresentationChanged);

    public void WakePlain() => AndroidActivity.Post(PlatformEventKind.Wake);

    public void BeforePresent(int pixelWidth, int pixelHeight)
    {
    }

    public void AfterPresent()
    {
    }

    public void Minimize()
    {
    }

    public void ToggleMaximize()
    {
    }

    public bool BeginMove() => false;

    public bool ShowWindowMenu(float x, float y) => false;

    public void StartTextInput()
    {
    }

    public void StopTextInput()
    {
    }

    public void SetTextInputArea(RectF area, float caretX)
    {
    }

    public void SetClipboardText(ReadOnlySpan<char> text) => _clipboard = text.ToString();

    public int GetClipboardText(ref char[] buffer)
    {
        if (buffer.Length < _clipboard.Length)
        {
            buffer = new char[_clipboard.Length];
        }

        _clipboard.CopyTo(buffer);
        return _clipboard.Length;
    }

    public void Dispose()
    {
    }
}
