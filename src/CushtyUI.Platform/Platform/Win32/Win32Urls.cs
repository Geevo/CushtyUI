namespace CushtyUI.Platform.Win32;

/// <summary>
/// Opens web and mail links in the desktop's browser or mail app, through the shell. Anything else is refused
/// (<see cref="Links.CanOpen"/>): the shell would run the program a file or share names.
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
internal static unsafe class Win32Urls
{
    public static bool Open(string url)
    {
        const int ShowNormal = 1;
        if (!Links.CanOpen(url))
        {
            return false;
        }

        fixed (char* operation = "open")
        fixed (char* file = url)
        {
            // Above 32 is success; the values below are errors.
            return Win32.ShellExecuteW(0, operation, file, null, null, ShowNormal) > 32;
        }
    }
}
