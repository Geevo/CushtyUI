using System.Runtime.InteropServices;

namespace CushtyUI.Platform.Win32;

// Menus Windows draws for a window, its system menu (right click on the title, Alt+Space) among them, are light
// unless the app opts in to the dark theme through uxtheme's exports by ordinal, which have no names: from Windows 10
// 1809 (build 17763), with the app's mode set from 1903 (build 18362) and allowed per app before it.
internal static unsafe class Win32DarkMenus
{
    private const int FirstBuild = 17763, PreferredModeBuild = 18362;
    private const int RefreshPolicyOrdinal = 104, AllowForWindowOrdinal = 133, AppModeOrdinal = 135;
    private const int FlushMenuThemesOrdinal = 136;
    private const int AllowDark = 1; // PreferredAppMode.AllowDark: dark while the system is
    private const int DarkModeColours = 26; // WCA_USEDARKMODECOLORS

    private static readonly int Build = Environment.OSVersion.Version.Build;
    private static readonly nint Uxtheme = LoadUxtheme();
    private static bool s_appAllowed;

    private static nint LoadUxtheme()
    {
        if (Build < FirstBuild || !NativeLibrary.TryLoad("uxtheme.dll", out nint module))
        {
            return 0;
        }

        return module;
    }

    private static nint Export(int ordinal) => Uxtheme == 0 ? 0 : Win32.GetProcAddress(Uxtheme, ordinal);

    /// <summary>
    /// Lets <paramref name="window"/>'s menus follow the system's dark theme (with <see cref="UseColours"/>), and the
    /// app's the first time. Nothing before Windows 10 1809.
    /// </summary>
    public static void Allow(nint window)
    {
        if (Uxtheme == 0)
        {
            return;
        }

        if (!s_appAllowed)
        {
            s_appAllowed = true;
            // SetPreferredAppMode(AllowDark) from 1903, AllowDarkModeForApp(true) before it: the same ordinal.
            var setAppMode = (delegate* unmanaged<int, int>)Export(AppModeOrdinal);
            if (setAppMode != null)
            {
                _ = setAppMode(Build >= PreferredModeBuild ? AllowDark : 1);
            }

            Refresh();
        }

        var allowForWindow = (delegate* unmanaged<nint, byte, byte>)Export(AllowForWindowOrdinal);
        if (allowForWindow != null)
        {
            _ = allowForWindow(window, 1);
        }
    }

    /// <summary>The system's theme changed: menus already made are drawn again in the new one.</summary>
    public static void ThemeChanged()
    {
        if (Uxtheme == 0)
        {
            return;
        }

        Refresh();
        var flushMenuThemes = (delegate* unmanaged<void>)Export(FlushMenuThemesOrdinal);
        if (flushMenuThemes != null)
        {
            flushMenuThemes();
        }
    }

    private static void Refresh()
    {
        var refreshPolicy = (delegate* unmanaged<void>)Export(RefreshPolicyOrdinal);
        if (refreshPolicy != null)
        {
            refreshPolicy();
        }
    }

    /// <summary>The window's own dark colours, which its menus are drawn in (from Windows 10 1903).</summary>
    public static void UseColours(nint window, bool dark)
    {
        if (Build < PreferredModeBuild)
        {
            return;
        }

        int value = dark ? 1 : 0;
        var data = new CompositionAttribute { Attribute = DarkModeColours, Data = &value, Size = sizeof(int) };
        _ = Win32.SetWindowCompositionAttribute(window, &data);
    }
}
