namespace CushtyUI.Platform.Android;

/// <summary>
/// The activity's window, the one an Android app has: the whole screen, drawn by Vulkan through its ANativeWindow, at
/// the display's density. There's no frame and nothing to move or resize; the clipboard is the system's, there's no
/// text input yet, and the keys are the remote's (<see cref="AndroidKeys"/>).
/// </summary>
internal sealed class AndroidWindow : IPlatformWindow
{
    /// <summary>The window's id in its events: there's only the one.</summary>
    public const uint WindowId = 1;

    private static readonly TimeSpan WindowWait = TimeSpan.FromSeconds(10);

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
    public static SystemTheme SystemTheme => AndroidActivity.Theme;

    public static bool WaitAny(out PlatformEvent platformEvent, int timeoutMs) =>
        AndroidActivity.WaitAny(out platformEvent, timeoutMs);

    public static bool PollAny(out PlatformEvent platformEvent) => AndroidActivity.PollAny(out platformEvent);

    /// <summary>Nothing: Android shows an app's one window, and takes it away itself.</summary>
    public void Hide()
    {
    }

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

    public NativeSurface GetNativeSurface() => AndroidActivity.Surface;

    /// <summary>
    /// Says what draws into <paramref name="surface"/>, which the activity loses while another app is in front:
    /// <paramref name="stop"/> is called before it goes, returning once nothing draws into it, and
    /// <paramref name="start"/> with the next one. Both on the activity's thread.
    /// </summary>
    public static void DrawnBy(NativeSurface surface, Func<TimeSpan, bool> stop, Action<NativeSurface> start) =>
        AndroidActivity.DrawnBy(surface, stop, start);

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

    public bool SetClipboardText(ReadOnlySpan<char> text) => AndroidSystem.SetClipboard(text, default);

    public bool SetClipboard(ReadOnlySpan<char> text, ReadOnlySpan<char> html) =>
        AndroidSystem.SetClipboard(text, html);

    public int GetClipboardText(ref char[] buffer) => AndroidSystem.GetClipboardText(ref buffer);

    public int GetClipboardHtml(ref char[] buffer) => AndroidSystem.GetClipboardHtml(ref buffer);

    /// <summary>Opens a web or mail link in the app the system has for it: false where there is none.</summary>
    public static bool OpenUrl(string url) => AndroidSystem.OpenUrl(url);

    public void Dispose()
    {
    }
}
