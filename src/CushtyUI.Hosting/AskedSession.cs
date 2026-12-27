using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;

namespace CushtyUI.Hosting;

/// <summary>
/// <c>--ask "commands"</c>: runs them in a headless session kept open under <c>dotnet watch</c>, starting it when
/// there is none, and prints their answer alone. The session is built in <c>obj/live</c>, apart from the app's own
/// build, which it never holds locked.
/// </summary>
internal sealed class AskedSession
{
    // How long a session is kept with nothing asked of it.
    private static readonly TimeSpan Idle = TimeSpan.FromMinutes(30);
    // A first build restores and compiles everything; a sweep of a large page takes half a minute.
    private static readonly TimeSpan Longest = TimeSpan.FromMinutes(5);

    private static readonly TimeSpan Closing = TimeSpan.FromSeconds(5);

    private readonly string _project;
    private readonly string _live;
    private readonly string _folder;
    private readonly string _commands;
    private readonly string _log;
    private readonly string _told;
    private readonly string _process;
    private readonly string _restart;

    private AskedSession(string project)
    {
        _project = project;
        _live = Path.Combine(Path.GetDirectoryName(project)!, "obj", "live");
        _folder = Path.Combine(_live, "session");
        _commands = Path.Combine(_folder, "commands.txt");
        _log = Path.Combine(_folder, "log.txt");
        _told = Path.Combine(_folder, "told.txt");
        _process = Path.Combine(_folder, "process.txt");
        _restart = Path.Combine(_folder, "restart.txt"); // watched: build/CushtyUI.App.targets
    }

    /// <summary>
    /// Whether the build has <c>--ask</c>: a published one doesn't, with no source beside it to run.
    /// </summary>
    [FeatureSwitchDefinition("CushtyUI.DevTools.Ask")]
    public static bool IsSupported => DevTools.IsEnabled
        && (!AppContext.TryGetSwitch("CushtyUI.DevTools.Ask", out bool on) || on);

    /// <summary>The app's exit code when it was started to ask (<c>--ask "check"</c>), null when it wasn't.</summary>
    public static int? Run(TextWriter output)
    {
        string[] args = Environment.GetCommandLineArgs();
        int ask = args.Length > 1 ? Array.IndexOf(args, "--ask", 1) : -1;
        if (ask < 0)
        {
            return null;
        }

        if (IsSupported && ProjectOf(args[0]) is { } project)
        {
            string commands = ask + 1 < args.Length ? args[ask + 1] : "help";
            return new AskedSession(project).Ask(commands, output);
        }

        output.WriteLine(
            "error: --ask runs the app from its source, which only a Debug build knows: dotnet run -- --ask ...");
        return 1;
    }

    /// <summary>The commands asked of this process, one that <c>--ask</c> started; null for any other.</summary>
    public static AskedLines? Commands()
    {
        string[] args = Environment.GetCommandLineArgs();
        int asked = args.Length > 1 ? Array.IndexOf(args, "--asked", 1) : -1;
        return asked > 0 && asked + 1 < args.Length ? new AskedLines(args[asked + 1], Console.Out, Idle) : null;
    }

    /// <summary>Ends the session this process is in, dotnet watch with it, once the process has ended.</summary>
    public static void EndThis()
    {
        if (Environment.ProcessPath is { } app)
        {
            Process.Start(new ProcessStartInfo(app, ["--ask", "quit"]))?.Dispose();
        }
    }

    // The project the app's own code was compiled from.
    private static string? ProjectOf(string assembly)
    {
        assembly = Path.ChangeExtension(assembly, ".dll");
        if (!File.Exists(assembly))
        {
            return null;
        }

        foreach (CompiledSource source in SourceEdits.CompiledInto(assembly))
        {
            string? folder = Path.GetDirectoryName(source.Path);
            while (folder != null && Directory.Exists(folder))
            {
                string[] projects = Directory.GetFiles(folder, "*.csproj");
                if (projects.Length > 0)
                {
                    string named = Path.Combine(folder, Path.GetFileNameWithoutExtension(assembly) + ".csproj");
                    return projects.Contains(named) ? named : projects[0];
                }

                folder = Path.GetDirectoryName(folder);
            }
        }

        return null;
    }

    private int Ask(string commands, TextWriter output)
    {
        Directory.CreateDirectory(_folder);
        using FileStream turn = TakeTurn();
        List<string> lines =
        [
            .. HeadlessScript.Lines(commands).Split('\n').Select(line => line.Trim()).Where(line => line.Length > 0),
        ];
        bool quit = lines.Count > 0 && lines[^1] is "quit" or "exit";
        if (quit)
        {
            lines.RemoveAt(lines.Count - 1);
        }

        int result = lines.Count > 0 ? Ask(lines, output) : 0;
        if (quit)
        {
            End();
            output.WriteLine("the session ended");
        }

        return result;
    }

    private int Ask(List<string> lines, TextWriter output)
    {
        var log = new SessionLog();
        long told = 0;
        if (SessionProcess() != null)
        {
            told = File.Exists(_told) ? long.Parse(File.ReadAllText(_told), CultureInfo.InvariantCulture) : 0;
            _ = Read(log, 0, null);
        }

        // One whose app closed, failed or didn't compile starts afresh, as the reason may be gone.
        if (SessionProcess() == null || log.Ended)
        {
            End();
            Start();
            log = new SessionLog();
            told = 0;
        }

        // From the last answer on, so an error dotnet watch found in between is told.
        log = new SessionLog();
        long at = Read(log, 0, null, told);
        log.Begin();
        string number = Stopwatch.GetTimestamp().ToString(CultureInfo.InvariantCulture);
        string folder = AskedLines.Folder + Environment.CurrentDirectory;
        File.AppendAllLines(_commands, [folder, .. lines, AskedLines.End + number]);
        long started = Stopwatch.GetTimestamp();
        while (true)
        {
            at = Read(log, at, output);
            if (log.Answered == number)
            {
                File.WriteAllText(_told, at.ToString(CultureInfo.InvariantCulture));
                return log.Failed ? 1 : 0;
            }

            string? why = null;
            if (log is { Ended: true, NeedsRestart: true })
            {
                File.WriteAllText(_restart, number);
                log.Restarted();
            }
            else if (log.Ended)
            {
                why = log.Failed ? "the app doesn't run" : "the app closed";
            }
            else if (SessionProcess() == null)
            {
                why = "dotnet watch ended";
            }
            else if (Stopwatch.GetElapsedTime(started) > Longest)
            {
                why = FormattableString.Invariant($"no answer in {Longest.TotalMinutes:0} minutes");
            }

            if (why != null)
            {
                output.WriteLine($"error: {why}, so the session ended; the next --ask starts one (its log: {_log})");
                End(keepLog: true);
                return 1;
            }

            Thread.Sleep(20);
        }
    }

    // Reads the log's whole lines from a place in it, writing those for the one asking, and returns where it got to.
    private long Read(SessionLog log, long at, TextWriter? output, long until = long.MaxValue)
    {
        if (!File.Exists(_log))
        {
            return at;
        }

        using var file = new FileStream(_log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        file.Position = at;
        byte[] rest = new byte[Math.Min(file.Length, until) - at];
        file.ReadExactly(rest);
        int start = 0;
        while (Array.IndexOf(rest, (byte)'\n', start) is var end and >= 0)
        {
            string line = Encoding.UTF8.GetString(rest, start, end - start).TrimEnd('\r');
            if (log.Tells(line))
            {
                output?.WriteLine(line);
            }

            start = end + 1;
        }

        return at + start;
    }

    private void Start()
    {
        string dotnet = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet";
        string watch = $"\"{dotnet}\" watch --project \"{_project}\" --non-interactive run "
            + $"\"--property:ArtifactsPath={_live}\" -- --headless --asked \"{_commands}\"";
        ProcessStartInfo start;
        if (OperatingSystem.IsWindows())
        {
            // By the shell, so that it holds none of this process's handles: whoever reads the answer from a pipe
            // would wait for the session to end. In UTF-8, which a console of its own isn't in.
            string line = $"chcp 65001>nul & set DOTNET_CLI_UI_LANGUAGE=en& {watch} > \"{_log}\" 2>&1 < nul";
            start = new ProcessStartInfo("cmd.exe", $"/d /s /c \"{line}\"")
            {
                UseShellExecute = true,
                WindowStyle = ProcessWindowStyle.Hidden,
            };
        }
        else
        {
            start = new ProcessStartInfo("/bin/sh", ["-c", ShellLine(watch, _log)]);
        }

        File.WriteAllText(_restart, "");
        using Process process = Process.Start(start)
            ?? throw new InvalidOperationException("dotnet watch didn't start");
        File.WriteAllText(_process, FormattableString.Invariant($"{process.Id} {process.StartTime.Ticks}"));
    }

    /// <summary>
    /// Runs a command apart from who asked, all it says going to the log: the shell's own output first, then the
    /// command in its place. A shell left waiting for it would keep the pipe the answer is read from, and the reader
    /// with it, until the session ends.
    /// </summary>
    internal static string ShellLine(string command, string log) =>
        $"exec > \"{log}\" 2>&1 < /dev/null; trap '' HUP; export DOTNET_CLI_UI_LANGUAGE=en; exec {command}";

    // The session's first process, or null when it has ended. Its start says it's not another by the same number.
    private Process? SessionProcess()
    {
        string[] kept = File.Exists(_process) ? File.ReadAllText(_process).Split(' ') : [];
        if (kept.Length != 2)
        {
            return null;
        }

        try
        {
            var process = Process.GetProcessById(int.Parse(kept[0], CultureInfo.InvariantCulture));
            long started = long.Parse(kept[1], CultureInfo.InvariantCulture);
            return Math.Abs(process.StartTime.Ticks - started) < TimeSpan.TicksPerSecond ? process : null;
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    // The log stays for the one who asked when it says why the session ended; the next session writes its own.
    private void End(bool keepLog = false)
    {
        // The app that ends its own session is a part of it until it has closed.
        for (int attempt = 0; attempt < 50 && SessionProcess() is { } process; attempt++)
        {
            try
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(Closing);
            }
            catch (InvalidOperationException)
            {
                Thread.Sleep(100);
            }
        }

        foreach (string file in (string[])[_process, _told, _commands, _commands + AskedLines.ReadFile, _restart])
        {
            Delete(file);
        }

        if (!keepLog)
        {
            Delete(_log);
        }
    }

    // A process that was killed holds its files a moment longer.
    private static void Delete(string file)
    {
        long started = Stopwatch.GetTimestamp();
        while (true)
        {
            try
            {
                File.Delete(file);
                return;
            }
            catch (Exception error) when (
                error is IOException or UnauthorizedAccessException && Stopwatch.GetElapsedTime(started) < Closing)
            {
                Thread.Sleep(20);
            }
        }
    }

    // One ask at a time: the others wait for theirs.
    private FileStream TakeTurn()
    {
        long started = Stopwatch.GetTimestamp();
        while (true)
        {
            try
            {
                return new FileStream(
                    Path.Combine(_folder, "turn"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
            }
            catch (IOException) when (Stopwatch.GetElapsedTime(started) < Longest)
            {
                Thread.Sleep(50);
            }
        }
    }
}
