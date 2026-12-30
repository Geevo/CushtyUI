using System.Diagnostics.CodeAnalysis;
using CushtyUI.Platform;
using CushtyUI.Platform.Android;
using CushtyUI.Platform.AtSpi;
using CushtyUI.Platform.Cocoa;
using CushtyUI.Platform.Portal;
using CushtyUI.Platform.Sdl3;
using CushtyUI.Platform.Wayland;
using CushtyUI.Platform.Win32;
using CushtyUI.Platform.X11;

namespace CushtyUI.Hosting;

/// <summary>
/// Which window system the desktop's windows are made with: SDL, or CushtyUI's own on user32
/// (<see cref="Win32Window"/>), Wayland (<see cref="WaylandWindow"/>), X11 (<see cref="X11Window"/>) or AppKit
/// (<see cref="CocoaWindow"/>). The windows are CushtyUI's own unless asked otherwise: on Windows user32's, on macOS
/// AppKit's, on Linux Wayland's in a Wayland session, else X11's, where <c>CUSHTY_PLATFORM=wayland</c> or <c>x11</c>
/// picks one at startup. SDL's are in CushtyUI's own tests alone, built with <c>-p:CushtyPlatform=any</c>, where
/// <c>CUSHTY_PLATFORM</c> picks any of them.
/// </summary>
internal static class DesktopPlatform
{
    private const string Switch = "CushtyUI.Platform.Win32";
    private const string WaylandSwitch = "CushtyUI.Platform.Wayland";
    private const string X11Switch = "CushtyUI.Platform.X11";
    private const string OwnOnlySwitch = "CushtyUI.Platform.OwnWindowsOnly";
    private const string CocoaSwitch = "CushtyUI.Platform.Cocoa";

    /// <summary>Whether the windows are CushtyUI's own on user32.</summary>
    [System.Runtime.Versioning.SupportedOSPlatformGuard("windows")]
    public static bool UsesWin32 => OperatingSystem.IsWindows() && Win32Chosen;

    [FeatureSwitchDefinition(Switch)]
    private static bool Win32Chosen => AppContext.TryGetSwitch(Switch, out bool on) ? on : Win32Asked;

    // Read once: the loop asks each time it waits.
    private static readonly string? Asked = Environment.GetEnvironmentVariable("CUSHTY_PLATFORM");
    private static readonly bool Win32Asked = Asked is null or "" or "win32" or "windows";

    private static readonly (bool Wayland, bool X11) LinuxAsked = OwnOnLinux(Asked, OwnOnly);

    /// <summary>
    /// Which of CushtyUI's own Linux windows CUSHTY_PLATFORM lets the app open: nothing asked for (or linux) is both,
    /// Wayland in a Wayland session and X11 elsewhere; sdl, or another system's, neither, but both where SDL isn't
    /// in the app (<paramref name="ownOnly"/>).
    /// </summary>
    internal static (bool Wayland, bool X11) OwnOnLinux(string? asked, bool ownOnly) => asked switch
    {
        null or "" or "linux" => (true, true),
        "wayland" => (true, false),
        "x11" => (false, true),
        _ => (ownOnly, ownOnly),
    };

    /// <summary>Whether the windows are CushtyUI's own on Wayland (asked for, and a compositor answered).</summary>
    [System.Runtime.Versioning.SupportedOSPlatformGuard("linux")]
    public static bool UsesWayland => OperatingSystem.IsLinux() && WaylandChosen && Linux == LinuxWindows.Wayland;

    /// <summary>Whether the windows are CushtyUI's own on X11 (asked for, and an X server answered).</summary>
    [System.Runtime.Versioning.SupportedOSPlatformGuard("linux")]
    public static bool UsesX11 => OperatingSystem.IsLinux() && X11Chosen && Linux == LinuxWindows.X11;

    /// <summary>Whether the windows are CushtyUI's own on AppKit.</summary>
    [System.Runtime.Versioning.SupportedOSPlatformGuard("macos")]
    public static bool UsesCocoa => OperatingSystem.IsMacOS() && CocoaChosen;

    [FeatureSwitchDefinition(CocoaSwitch)]
    private static bool CocoaChosen => AppContext.TryGetSwitch(CocoaSwitch, out bool on) ? on : CocoaAsked;

    // Read when asked, on a Mac alone: a field would be set up, and its names kept, in every app.
    private static bool CocoaAsked => Asked is null or "" or "cocoa" or "macos";

    /// <summary>
    /// A pool for what AppKit's calls leave behind, let go of as it's disposed; nothing on other systems. Round what
    /// the app does outside AppKit's own events.
    /// </summary>
    public static CocoaPool OpenPool() => UsesCocoa ? CocoaPool.Open() : default;

    /// <summary>
    /// Whether the app is an Android activity's (NativeAOT on Android runs as Linux), whose one window is the
    /// activity's.
    /// </summary>
    [System.Runtime.Versioning.SupportedOSPlatformGuard("linux")]
    public static bool UsesAndroid => OperatingSystem.IsLinux() && Linux == LinuxWindows.Android;

    /// <summary>SDL is in the app: it can open SDL's window (not when published with only CushtyUI's own).</summary>
    public static bool SdlLinked =>
        !OwnOnly && !(OperatingSystem.IsWindows() && Win32Chosen) && !(OperatingSystem.IsMacOS() && CocoaChosen);

    // Thrown before each call of SDL's where it isn't in the app, so that one published without it keeps none of its
    // code. Never reached: PickLinux gives such an app one of CushtyUI's own.
    internal static InvalidOperationException NoSdl() => new("the app has no window system");

    /// <summary>
    /// Every app, which has no SDL. Asked by itself before SDL's code: publishing leaves out what a switch rules out,
    /// and doesn't see through <see cref="SdlLinked"/> to it.
    /// </summary>
    [FeatureSwitchDefinition(OwnOnlySwitch)]
    internal static bool OwnOnly => AppContext.TryGetSwitch(OwnOnlySwitch, out bool on) && on;

    [FeatureSwitchDefinition(WaylandSwitch)]
    private static bool WaylandChosen =>
        AppContext.TryGetSwitch(WaylandSwitch, out bool on) ? on : LinuxAsked.Wayland;

    [FeatureSwitchDefinition(X11Switch)]
    private static bool X11Chosen =>
        AppContext.TryGetSwitch(X11Switch, out bool on) ? on : LinuxAsked.X11;

    internal enum LinuxWindows : byte { Sdl, Wayland, X11, Android }

    private static LinuxWindows? s_linux;

    private static LinuxWindows Linux => s_linux ??= AndroidActivity.Running ? LinuxWindows.Android : PickLinux(
        WaylandChosen, X11Chosen, OwnOnly, Environment.GetEnvironmentVariable("WAYLAND_DISPLAY") is { Length: > 0 },
        () => WaylandWindow.Available, () => X11Window.Available);

    /// <summary>
    /// Both asked for (linux, the default): Wayland in a Wayland session where it answers, else X11 where it answers.
    /// One alone: it, where its server answers or there's no SDL to fall back to. SDL otherwise.
    /// </summary>
    internal static LinuxWindows PickLinux(
        bool wayland, bool x11, bool ownOnly, bool waylandSession, Func<bool> waylandAnswers, Func<bool> x11Answers)
    {
        bool both = wayland && x11;
        if (wayland && (!both || waylandSession) && ((ownOnly && !both) || waylandAnswers()))
        {
            return LinuxWindows.Wayland;
        }

        if (x11 && (ownOnly || x11Answers()))
        {
            return LinuxWindows.X11;
        }

        return LinuxWindows.Sdl;
    }

    /// <summary>
    /// Opens a window, hidden (<see cref="IPlatformWindow.Show"/>): maximised as it's shown if asked, and where the
    /// system puts a new window rather than centred, with <paramref name="systemPlaces"/>, when no position is given.
    /// Made to be seen through where it has to be from the start, with <paramref name="desktopBlur"/> (Windows).
    /// Part of the desktop with <paramref name="layer"/>, where the system has layers (Wayland).
    /// </summary>
    /// <exception cref="DisplayUnavailableException">On Linux, no display server answers.</exception>
    public static IPlatformWindow Open(
        string title,
        WindowBounds placement,
        bool resizable,
        WindowFrame frame,
        bool maximized,
        bool systemPlaces,
        bool desktopBlur,
        LayerRequest? layer)
    {
        try
        {
            return OpenOn(title, placement, resizable, frame, maximized, systemPlaces, desktopBlur, layer);
        }
        catch (Exception error) when (OperatingSystem.IsLinux() && NoDisplay())
        {
            throw new DisplayUnavailableException(NoDisplayMessage, error);
        }
    }

    internal const string NoDisplayMessage = "CushtyUI found no display to open its window on: WAYLAND_DISPLAY and "
        + "DISPLAY are unset, or no server answers them. Run the app inside a desktop session, or with --headless "
        + "for a script.";

    // Neither server answers: ours are asked where they're in the app, the variables read where they aren't. Wayland
    // only where PickLinux tries it: with no WAYLAND_DISPLAY the default socket may still answer (an app started over
    // ssh, beside a desktop), and the app has turned it down.
    [System.Runtime.Versioning.SupportedOSPlatform("linux")]
    private static bool NoDisplay()
    {
        bool tried = IsSet("WAYLAND_DISPLAY") || (WaylandChosen && !X11Chosen);
        bool wayland = tried && (!WaylandChosen || WaylandWindow.Available);
        bool x11 = X11Chosen ? X11Window.Available : IsSet("DISPLAY");
        return !wayland && !x11;
    }

    private static bool IsSet(string variable) => Environment.GetEnvironmentVariable(variable) is { Length: > 0 };

    private static IPlatformWindow OpenOn(
        string title,
        WindowBounds placement,
        bool resizable,
        WindowFrame frame,
        bool maximized,
        bool systemPlaces,
        bool desktopBlur,
        LayerRequest? layer)
    {
        if (UsesWin32)
        {
            return new Win32Window(title, placement, resizable, frame, maximized, systemPlaces, desktopBlur);
        }

        if (UsesCocoa)
        {
            return new CocoaWindow(title, placement, resizable, frame, maximized, systemPlaces);
        }

        if (UsesAndroid)
        {
            return new AndroidWindow();
        }

        if (UsesWayland)
        {
            var wayland = new WaylandWindow(title, placement, resizable, frame, maximized, layer);
            // The desktop's file dialog, from its portal, over this window where the compositor lets it be named.
            wayland.FileDialogs = new PortalFileDialogs(wayland.PortalParent);
            return wayland;
        }

        if (UsesX11)
        {
            var x11 = new X11Window(title, placement, resizable, frame, maximized, systemPlaces);
            x11.FileDialogs = new PortalFileDialogs(x11.PortalParent);
            return x11;
        }

        if (!SdlLinked)
        {
            throw NoSdl();
        }

        return new Sdl3Window(title, placement, resizable, frame, maximized, systemPlaces);
    }

    /// <summary>
    /// Blocks until at least one event of any window arrives, or the timeout elapses (negative: no timeout).
    /// </summary>
    public static bool WaitAny(out PlatformEvent platformEvent, int timeoutMs)
    {
        if (UsesWin32)
        {
            return Win32Window.WaitAny(out platformEvent, timeoutMs);
        }

        if (UsesAndroid)
        {
            return AndroidWindow.WaitAny(out platformEvent, timeoutMs);
        }

        if (UsesX11)
        {
            return X11Window.WaitAny(out platformEvent, timeoutMs);
        }

        if (UsesCocoa)
        {
            return CocoaWindow.WaitAny(out platformEvent, timeoutMs);
        }

        if (UsesWayland)
        {
            return WaylandWindow.WaitAny(out platformEvent, timeoutMs);
        }

        if (!SdlLinked)
        {
            throw NoSdl();
        }

        return Sdl3Window.WaitAny(out platformEvent, timeoutMs);
    }

    /// <summary>The next pending event of any window, if there is one.</summary>
    public static bool PollAny(out PlatformEvent platformEvent)
    {
        if (UsesWin32)
        {
            return Win32Window.PollAny(out platformEvent);
        }

        if (UsesAndroid)
        {
            return AndroidWindow.PollAny(out platformEvent);
        }

        if (UsesX11)
        {
            return X11Window.PollAny(out platformEvent);
        }

        if (UsesCocoa)
        {
            return CocoaWindow.PollAny(out platformEvent);
        }

        if (UsesWayland)
        {
            return WaylandWindow.PollAny(out platformEvent);
        }

        if (!SdlLinked)
        {
            throw NoSdl();
        }

        return Sdl3Window.PollAny(out platformEvent);
    }

    /// <summary>
    /// Windows, from inside <see cref="WindowHooks.ModalSizing"/>: moves the window to the size it was called with now.
    /// </summary>
    public static void MoveToSizing(uint id)
    {
        if (UsesWin32)
        {
            Win32Window.MoveToSizing(id);
        }
        else if (SdlLinked && !UsesWayland && !UsesX11 && !UsesCocoa && !UsesAndroid)
        {
            Sdl3Window.MoveToSizing(id);
        }
    }

    /// <summary>
    /// Waits for the signal, or as long as given, running no window message meanwhile. A .NET wait on Windows' app
    /// thread can run some, which from inside its size loop would start a second step in the middle of the first.
    /// </summary>
    public static void WaitQuietly(AutoResetEvent signal, int milliseconds)
    {
        if (OperatingSystem.IsWindows())
        {
            _ = Win32.WaitForSingleObject(signal.SafeWaitHandle, (uint)milliseconds);
        }
        else
        {
            signal.WaitOne(milliseconds);
        }
    }

    /// <summary>
    /// The app's identifier for the desktop (Wayland's app_id, X11's WM_CLASS), set before the first window.
    /// </summary>
    public static void SetAppId(string appId)
    {
        if (UsesWin32)
        {
            Win32Window.AppId = appId;
        }
        else if (UsesWayland)
        {
            WaylandWindow.AppId = appId;
        }
        else if (UsesX11)
        {
            X11Window.AppId = appId;
        }
        else if (UsesCocoa)
        {
            CocoaWindow.AppId = appId;
        }
        else if (SdlLinked && !UsesAndroid)
        {
            Sdl3Window.AppId = appId;
        }
    }

    /// <summary>The OS's light or dark preference.</summary>
    public static SystemTheme SystemTheme
    {
        get
        {
            if (UsesWin32)
            {
                return Win32Window.SystemTheme;
            }

            if (UsesCocoa)
            {
                return CocoaWindow.SystemTheme;
            }

            if (UsesAndroid)
            {
                return AndroidWindow.SystemTheme;
            }

            return UsesWayland || UsesX11 || !SdlLinked ? PortalTheme() : Sdl3Window.SystemTheme;
        }
    }

    /// <summary>
    /// The accent colour the user picked for the whole system: Windows' and a Mac's; null elsewhere, where the
    /// settings portal gives it (<see cref="SystemPreferences.Accent"/>).
    /// </summary>
    public static ColorF? SystemAccent
    {
        get
        {
            if (UsesWin32)
            {
                return Win32Window.SystemAccent;
            }

            if (OperatingSystem.IsMacOS() && UsesCocoa)
            {
                return CocoaApp.AccentColor;
            }

            return null;
        }
    }

    // The portal's color-scheme: 1 prefers dark, 2 prefers light, 0 no preference.
    private static SystemTheme PortalTheme() =>
        PortalSettings.Read("org.freedesktop.appearance", "color-scheme") switch
        {
            1u => SystemTheme.Dark,
            2u => SystemTheme.Light,
            _ => SystemTheme.Unknown,
        };

    /// <summary>Opens a web or mail link with the desktop's app for it.</summary>
    public static Func<string, bool> UrlOpener
    {
        get
        {
            if (UsesWin32)
            {
                return Win32Urls.Open;
            }

            if (UsesCocoa)
            {
                return CocoaWindow.OpenUrl;
            }

            if (UsesAndroid)
            {
                return AndroidWindow.OpenUrl;
            }

            return UsesWayland || UsesX11 || !SdlLinked ? Platform.Linux.LinuxUrls.Open : SdlUrls.Open;
        }
    }

    /// <summary>What makes the windows, for the start line: "SDL 3.4.0 (windows, Win32)" or "Win32 (Win32)".</summary>
    public static string Describe(IPlatformWindow window, NativeSurfaceKind surface)
    {
        if (UsesWin32)
        {
            return $"CushtyUI Win32 ({surface})";
        }

        if (UsesWayland)
        {
            return $"CushtyUI Wayland ({surface})";
        }

        if (UsesX11)
        {
            return $"CushtyUI X11 ({surface})";
        }

        if (UsesCocoa)
        {
            return $"CushtyUI Cocoa ({surface})";
        }

        if (UsesAndroid)
        {
            return $"CushtyUI Android ({surface})";
        }

        if (!SdlLinked)
        {
            throw NoSdl();
        }

        // SDL packs its version as major * 1000000 + minor * 1000 + micro.
        int version = Sdl3Window.SdlVersion;
        return $"SDL {version / 1000000}.{version / 1000 % 1000}.{version % 1000} ({window.VideoDriver}, {surface})";
    }
}

/// <summary>
/// No display server answers, so the app has nowhere to open its window: the message says how to run it.
/// </summary>
public sealed class DisplayUnavailableException(string message, Exception inner)
    : InvalidOperationException(message, inner);
