using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace CushtyUI.Hosting;

/// <summary>
/// The commands <c>--ask</c> adds to a session's file, a line at a time as they come. How far it has read is kept
/// beside the file, so the app started again for an edit reads on, and the end of each ask's commands is answered with
/// <see cref="Answered"/>, by which the one asking knows it has the whole answer.
/// </summary>
internal sealed class AskedLines(string file, TextWriter output, TimeSpan idle) : TextReader
{
    /// <summary>A line of the file with the folder the ask was made in, which its paths are relative to.</summary>
    public const string Folder = "#folder ";

    /// <summary>The line of the file after an ask's commands, with the ask's number.</summary>
    public const string End = "#end ";

    /// <summary>What the log says once an ask's commands have run, with its number.</summary>
    public const string Answered = "#answered ";

    /// <summary>What the log says when a command has the app start again.</summary>
    public const string Restarts = "#restarts";

    /// <summary>What the name of the file ends in that keeps how far this one was read.</summary>
    public const string ReadFile = ".read";

    private readonly string _readFile = file + ReadFile;

    /// <summary>The next command, or null when none came for as long as a session is kept.</summary>
    public override string? ReadLine()
    {
        long started = Stopwatch.GetTimestamp();
        while (Stopwatch.GetElapsedTime(started) < idle)
        {
            if (Next() is not { } line)
            {
                Thread.Sleep(10);
                continue;
            }

            if (line.StartsWith(Folder, StringComparison.Ordinal))
            {
                Environment.CurrentDirectory = line[Folder.Length..];
            }
            else if (line.StartsWith(End, StringComparison.Ordinal))
            {
                output.WriteLine(Answered + line[End.Length..]);
                output.Flush();
                started = Stopwatch.GetTimestamp();
            }
            else
            {
                return line;
            }
        }

        return null;
    }

    // The next whole line, or null when it isn't there yet.
    private string? Next()
    {
        using var commands = new FileStream(
            file, FileMode.OpenOrCreate, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        long at = File.Exists(_readFile)
            ? long.Parse(File.ReadAllText(_readFile), CultureInfo.InvariantCulture)
            : 0;
        commands.Position = at;
        byte[] rest = new byte[commands.Length - at];
        commands.ReadExactly(rest);
        int end = Array.IndexOf(rest, (byte)'\n');
        if (end < 0)
        {
            return null;
        }

        File.WriteAllText(_readFile, (at + end + 1).ToString(CultureInfo.InvariantCulture));
        return Encoding.UTF8.GetString(rest, 0, end).TrimEnd('\r');
    }
}
