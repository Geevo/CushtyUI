using System.Runtime.InteropServices;

namespace CushtyUI.Platform;

/// <summary>
/// Windows' own reduced motion and text size: Settings, Accessibility, Visual effects, "Animation effects" and
/// "Text size". Read in microseconds, so read again as a window is activated rather than followed by a message hook.
/// </summary>
internal static unsafe partial class WindowsSettings
{
    private const uint GetClientAreaAnimation = 0x1042; // SPI_GETCLIENTAREAANIMATION
    private const uint GetWheelScrollLines = 0x0068; // SPI_GETWHEELSCROLLLINES
    private const uint GetWheelScrollChars = 0x006C; // SPI_GETWHEELSCROLLCHARS
    private const int CurrentUser = unchecked((int)0x80000001); // HKEY_CURRENT_USER, sign-extended as a handle
    private const uint DwordOnly = 0x10; // RRF_RT_REG_DWORD

    /// <summary>Whether animation effects are off; false off Windows or when it can't be read.</summary>
    public static bool ReducedMotion()
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        int animate = 1;
        return SystemParametersInfoW(GetClientAreaAnimation, 0, &animate, 0) != 0 && animate == 0;
    }

    /// <summary>The text size as a multiple of the default, 1 to 2.25; 1 off Windows or when it isn't set.</summary>
    public static float TextScale()
    {
        if (!OperatingSystem.IsWindows())
        {
            return 1;
        }

        uint percent = 0;
        uint size = sizeof(uint);
        int status = RegGetValueW(
            CurrentUser, "Software\\Microsoft\\Accessibility", "TextScaleFactor", DwordOnly, null, &percent, &size);
        return status == 0 && percent is >= 100 and <= 225 ? percent / 100f : 1;
    }

    /// <summary>
    /// Settings, Mouse, "Lines to scroll at a time": the lines a wheel notch scrolls, or
    /// <see cref="WheelStep.PageScroll"/> for "a screen at a time"; 3, Windows' default, off Windows or when it can't
    /// be read.
    /// </summary>
    public static uint WheelLines() => ReadWheel(GetWheelScrollLines);

    /// <summary>The characters a sideways tilt of the wheel scrolls; 3 off Windows or when it can't be read.</summary>
    public static uint WheelChars() => ReadWheel(GetWheelScrollChars);

    private static uint ReadWheel(uint action)
    {
        if (!OperatingSystem.IsWindows())
        {
            return WheelStep.DefaultLines;
        }

        uint lines = WheelStep.DefaultLines;
        return SystemParametersInfoW(action, 0, &lines, 0) != 0 ? lines : WheelStep.DefaultLines;
    }

    [LibraryImport("user32.dll")]
    private static partial int SystemParametersInfoW(uint action, uint param, void* value, uint winIni);

    [LibraryImport("advapi32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int RegGetValueW(
        nint key, string subKey, string valueName, uint flags, uint* type, void* data, uint* dataSize);
}
