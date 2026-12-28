using CushtyUI.Platform;
using CushtyUI.Platform.AtSpi;

namespace CushtyUI.Hosting;

/// <summary>
/// The OS's reduced motion, text size and accent colour, read off the app's thread and followed as they change: on
/// Linux from the settings portal (<c>org.freedesktop.appearance</c>'s <c>reduced-motion</c> and <c>accent-color</c>,
/// GNOME's <c>enable-animations</c> and <c>text-scaling-factor</c>, which KDE's portal gives from its own settings
/// too), on Windows from its settings as a window is activated. The host applies them to every window's
/// <see cref="UiContext"/>. GNOME's window button layout (<c>org.gnome.desktop.wm.preferences button-layout</c>) is
/// read with them, so the first window doesn't wait on a portal call of its own for it.
/// </summary>
internal sealed class SystemPreferences : IDisposable
{
    private const string Appearance = "org.freedesktop.appearance";
    private const string GnomeInterface = "org.gnome.desktop.interface";
    private const string GnomeWindowManager = "org.gnome.desktop.wm.preferences";

    /// <summary>The text scales CushtyUI takes; GNOME's own setting goes from 0.5 to 3.</summary>
    private const float MinTextScale = 0.5f, MaxTextScale = 3f;

    /// <summary>
    /// How long the first window waits for the portal's first answer, so its first frame is drawn at the OS's text
    /// size; a portal answers in about a millisecond, and the fonts and the GPU load meanwhile.
    /// </summary>
    private const int FirstReadWaitMs = 100;

    private readonly PortalSettings.PortalWatch? _watch;
    private readonly Action? _wake;
    private readonly Lock _gate = new();
    private bool _portalReducedMotion, _animationsOff;
    private float _textScale = 1;
    private string? _buttonLayout;
    private ColorF? _portalAccent;
    private int _version;
    private int _applied;

    /// <summary>Tests give <paramref name="busAddress"/>, a bus of their own with a portal of their own.</summary>
    internal SystemPreferences(Action? wake, string? busAddress = null)
    {
        _wake = wake;
        if (OperatingSystem.IsLinux())
        {
            (string, string)[] keys =
            [
                (Appearance, "reduced-motion"),
                (Appearance, "accent-color"),
                (GnomeInterface, "enable-animations"),
                (GnomeInterface, "text-scaling-factor"),
                (GnomeWindowManager, "button-layout"),
            ];
            _watch = PortalSettings.Watch(keys, Changed, busAddress);
        }
        else if (OperatingSystem.IsWindows())
        {
            ReadWindows();
        }
        else if (OperatingSystem.IsMacOS())
        {
            ReadMac();
        }
    }

    /// <summary>Starts reading; <paramref name="wake"/> wakes the app's loop when a value changes.</summary>
    public static SystemPreferences Start(Action? wake) => new(wake);

    /// <summary>
    /// Waits briefly for the portal's first values, so the first frame has them; a window made after this is given
    /// them as it's made (<see cref="ApplyTo"/>), and a change after it reaches the open ones.
    /// </summary>
    public void WaitForFirstRead()
    {
        _watch?.WaitForFirstRead(FirstReadWaitMs);
        _applied = Volatile.Read(ref _version);
    }

    public bool ReducedMotion
    {
        get
        {
            lock (_gate)
            {
                return _portalReducedMotion || _animationsOff;
            }
        }
    }

    public float TextScale
    {
        get
        {
            lock (_gate)
            {
                return _textScale;
            }
        }
    }

    /// <summary>
    /// The accent colour the user picked for the whole system; null where there is none. On Linux it is the portal's,
    /// elsewhere the platform's own.
    /// </summary>
    public ColorF? Accent
    {
        get
        {
            if (!OperatingSystem.IsLinux())
            {
                return DesktopPlatform.SystemAccent;
            }

            lock (_gate)
            {
                return _portalAccent;
            }
        }
    }

    /// <summary>
    /// GNOME's window button layout in GTK's form (<c>appmenu:minimize,maximize,close</c>), as the portal gave it
    /// by the first read; null if it didn't.
    /// </summary>
    public string? ButtonLayout
    {
        get
        {
            lock (_gate)
            {
                return _buttonLayout;
            }
        }
    }

    /// <summary>On Windows: read again, as a window is activated, where no message says it changed.</summary>
    public void Refresh()
    {
        if (OperatingSystem.IsWindows())
        {
            ReadWindows();
        }
    }

    /// <summary>A Mac's Reduce motion, read as it starts and again as a window is activated.</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("macos")]
    public void ReadMac()
    {
        if (!DesktopPlatform.UsesCocoa)
        {
            return;
        }

        bool animationsOff = CushtyUI.Platform.Cocoa.CocoaWindow.ReducedMotion;
        lock (_gate)
        {
            if (animationsOff == _animationsOff)
            {
                return;
            }

            _animationsOff = animationsOff;
            _version++;
        }
    }

    private void ReadWindows()
    {
        bool animationsOff = WindowsSettings.ReducedMotion();
        float textScale = WindowsSettings.TextScale();
        lock (_gate)
        {
            if (animationsOff == _animationsOff && textScale == _textScale)
            {
                return;
            }

            _animationsOff = animationsOff;
            _textScale = textScale;
            _version++;
        }
    }

    // The watcher's thread: the first values, then each change.
    private void Changed(string settingsNamespace, string key, object? value)
    {
        lock (_gate)
        {
            switch (key)
            {
                case "reduced-motion" when settingsNamespace == Appearance:
                    _portalReducedMotion = value is uint reduce && reduce == 1; // 0 no preference, 1 reduce
                    break;
                case "accent-color" when settingsNamespace == Appearance:
                    _portalAccent = AccentFrom(value);
                    break;
                case "enable-animations":
                    _animationsOff = value is false;
                    break;
                case "text-scaling-factor":
                    _textScale = value is double factor && factor > 0
                        ? Math.Clamp((float)factor, MinTextScale, MaxTextScale)
                        : 1;
                    break;
                case "button-layout" when settingsNamespace == GnomeWindowManager:
                    _buttonLayout = value is string { Length: > 0 } layout ? layout : null;
                    return; // windows take it as they're made; a change doesn't move an open window's buttons
                default:
                    return;
            }

            _version++;
        }

        _wake?.Invoke();
    }

    /// <summary>
    /// The portal's red, green and blue from 0 to 1; anything outside that is how a desktop says it has no accent.
    /// </summary>
    private static ColorF? AccentFrom(object? value)
    {
        return value is (double red and >= 0 and <= 1, double green and >= 0 and <= 1, double blue and >= 0 and <= 1)
            ? new ColorF((float)red, (float)green, (float)blue)
            : null;
    }

    /// <summary>Gives a new window the values as they are.</summary>
    public void ApplyTo(UiContext ui)
    {
        ui.SystemAccent = Accent;
        lock (_gate)
        {
            ui.SystemReducedMotion = _portalReducedMotion || _animationsOff;
            ui.TextScale = _textScale;
        }
    }

    /// <summary>
    /// On the app's thread: true when the values changed since the last call, after giving them to every open
    /// window and telling each one's app (<see cref="PlatformEventKind.SystemPreferencesChanged"/>).
    /// </summary>
    public bool ApplyChanges(List<DesktopWindow> open, Action<DesktopWindow, PlatformEvent> handle)
    {
        int version = Volatile.Read(ref _version);
        if (version == _applied)
        {
            return false;
        }

        _applied = version;
        for (int i = 0; i < open.Count; i++)
        {
            ApplyTo(open[i].Ui);
            handle(open[i], new PlatformEvent { Kind = PlatformEventKind.SystemPreferencesChanged });
        }

        return true;
    }

    public void Dispose() => _watch?.Dispose();
}
