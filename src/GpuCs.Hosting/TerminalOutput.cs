using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace GpuCs.Hosting;

/// <summary>
/// The terminal a Windows app was started from. A window app (<c>WinExe</c>) opens without a console, half a second
/// sooner than one that waits for Windows to make it one, but isn't given the terminal it was started in either, so
/// what <c>--headless</c> and <c>--live</c> print there would go nowhere. A pipe or a file it is given, and keeps.
/// </summary>
internal static partial class TerminalOutput
{
    private const uint ParentProcess = unchecked((uint)-1);
    private const int StandardOutput = -11;
    private const int StandardError = -12;
    private const uint UnknownFile = 0;

    /// <summary>
    /// Prints in the terminal the app was started from, where it has nowhere else to print. Before the first use of
    /// <see cref="Console"/>, which keeps the output it finds then. Started from the desktop, there is no terminal,
    /// and this does nothing.
    /// </summary>
    [SupportedOSPlatform("windows")]
    public static void UseParentTerminal()
    {
        nint output = GetStdHandle(StandardOutput);
        nint error = GetStdHandle(StandardError);
        bool hasOutput = GetFileType(output) != UnknownFile;
        bool hasError = GetFileType(error) != UnknownFile;
        if ((hasOutput && hasError) || !AttachConsole(ParentProcess))
        {
            return;
        }

        // Attaching may point both at the terminal: one sent to a file or a pipe stays there.
        if (hasOutput)
        {
            SetStdHandle(StandardOutput, output);
        }

        if (hasError)
        {
            SetStdHandle(StandardError, error);
        }
    }

    [LibraryImport("kernel32.dll")]
    private static partial nint GetStdHandle(int which);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetStdHandle(int which, nint handle);

    [LibraryImport("kernel32.dll")]
    private static partial uint GetFileType(nint handle);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AttachConsole(uint process);
}
