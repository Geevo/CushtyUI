using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace CushtyUI.Hosting;

/// <summary>
/// The terminal a Windows app was started from. A window app (<c>WinExe</c>) opens without a console, half a second
/// sooner than one that waits for Windows to make it one, but isn't given the terminal it was started in either, so
/// what <c>--headless</c> and <c>--live</c> print there would go nowhere. A pipe or a file it is given, and keeps.
/// </summary>
internal static partial class TerminalOutput
{
    private const uint ParentProcess = unchecked((uint)-1);
    private const int StandardInput = -10;
    private const int StandardOutput = -11;
    private const int StandardError = -12;
    private const uint UnknownFile = 0;

    /// <summary>
    /// Prints in the terminal the app was started from, where it has nowhere else to print. Before the first use of
    /// <see cref="Console"/>, which keeps the output it finds then. Started from the desktop, there is no terminal,
    /// and this does nothing.
    /// <para>Under <c>dotnet watch</c> it belongs to the terminal wherever it prints: a Ctrl+C there is how the app is
    /// asked to close before it's started again, and one it can't reach is waited for, 5 seconds, then killed.</para>
    /// </summary>
    [SupportedOSPlatform("windows")]
    public static void UseParentTerminal()
    {
        nint input = GetStdHandle(StandardInput);
        nint output = GetStdHandle(StandardOutput);
        nint error = GetStdHandle(StandardError);
        bool hasOutput = GetFileType(output) != UnknownFile;
        bool hasError = GetFileType(error) != UnknownFile;
        bool watched = Environment.GetEnvironmentVariable("DOTNET_WATCH") == "1";
        if ((hasOutput && hasError && !watched) || !AttachConsole(ParentProcess))
        {
            return;
        }

        // Attaching may point them at the terminal: one sent to a file or a pipe stays there.
        if (GetFileType(input) != UnknownFile)
        {
            SetStdHandle(StandardInput, input);
        }

        if (hasOutput)
        {
            SetStdHandle(StandardOutput, output);
        }

        if (hasError)
        {
            SetStdHandle(StandardError, error);
        }
    }

    /// <summary>
    /// Reads and writes UTF-8 in a pipe or a file, as elsewhere: Windows' code page there has no letter for much of
    /// what a page shows, and what reads it expects UTF-8. A terminal keeps its own.
    /// </summary>
    public static void UseUtf8InPipes()
    {
        var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        if (Console.IsOutputRedirected)
        {
            Console.SetOut(new StreamWriter(Console.OpenStandardOutput(), utf8) { AutoFlush = true });
        }

        if (Console.IsErrorRedirected)
        {
            Console.SetError(new StreamWriter(Console.OpenStandardError(), utf8) { AutoFlush = true });
        }

        if (Console.IsInputRedirected)
        {
            Console.SetIn(new StreamReader(Console.OpenStandardInput(), utf8));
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
