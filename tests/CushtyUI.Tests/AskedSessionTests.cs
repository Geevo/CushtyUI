using System.Diagnostics;
using CushtyUI.Hosting;

namespace CushtyUI.Tests;

/// <summary>
/// <c>--ask</c>: the commands read from a session's file, by the app and by the one started again for an edit, and
/// what of the log is an answer.
/// </summary>
public class AskedSessionTests
{
    // It sets the current folder, which is the whole process's: a program another test starts would hold it open.
    [Test]
    [NotInParallel]
    public async Task AnAppStartedAgainReadsOnAndEachAskIsAnswered()
    {
        string folder = Directory.CreateTempSubdirectory("cushtyui-ask").FullName;
        string before = Environment.CurrentDirectory;
        try
        {
            string file = Path.Combine(folder, "commands.txt");
            File.WriteAllText(file, $"#folder {folder}\nfind \"é\"\ncheck\n#end 1\n");
            var output = new StringWriter();
            using (var first = new AskedLines(file, output, TimeSpan.FromSeconds(10)))
            {
                await Assert.That(first.ReadLine()).IsEqualTo("find \"é\"");
                await Assert.That(Path.GetFileName(Environment.CurrentDirectory)).IsEqualTo(Path.GetFileName(folder));
            }

            using var again = new AskedLines(file, output, TimeSpan.FromSeconds(10));
            await Assert.That(again.ReadLine()).IsEqualTo("check");
            await Assert.That(output.ToString()).IsEqualTo(""); // check hasn't run yet
            File.AppendAllText(file, "stats\n#end 2\nha");
            await Assert.That(again.ReadLine()).IsEqualTo("stats");
            await Assert.That(output.ToString().Trim()).IsEqualTo("#answered 1");
        }
        finally
        {
            Environment.CurrentDirectory = before;
            Directory.Delete(folder, recursive: true);
        }
    }

    [Test]
    public async Task ASessionNothingIsAskedOfEnds()
    {
        string file = Path.Combine(Path.GetTempPath(), $"cushtyui-ask-{Guid.NewGuid():N}.txt");
        using var lines = new AskedLines(file, TextWriter.Null, TimeSpan.FromMilliseconds(30));
        await Assert.That(lines.ReadLine()).IsNull();
        File.Delete(file);
    }

    [Test]
    public async Task AnAnswerReadFromAPipeEndsWhileTheSessionGoesOn()
    {
        if (OperatingSystem.IsWindows())
        {
            Skip.Test("the session starts by cmd.exe, holding no handle of the one who asked");
        }

        string log = Path.GetTempFileName();
        try
        {
            string line = AskedSession.ShellLine("sleep 5", log);
            var ask = new ProcessStartInfo("/bin/sh", ["-c", "/bin/sh -c \"$0\" & echo answered", line])
            {
                RedirectStandardOutput = true,
            };
            long start = Stopwatch.GetTimestamp();
            using Process asked = Process.Start(ask)!;
            string answer = await asked.StandardOutput.ReadToEndAsync();
            await Assert.That(answer).IsEqualTo("answered\n");
            await Assert.That(Stopwatch.GetElapsedTime(start)).IsLessThan(TimeSpan.FromSeconds(4));
        }
        finally
        {
            File.Delete(log);
        }
    }

    // Some .NET 10 SDKs find no edit when only the argument says where the session is built.
    [Test]
    public async Task DotnetWatchIsToldWhereTheSessionIsBuiltByTheEnvironmentToo()
    {
        string folder = Directory.CreateTempSubdirectory("cushtyui asked").FullName;
        try
        {
            bool windows = OperatingSystem.IsWindows();
            string dotnet = Path.Combine(folder, windows ? "dotnet.cmd" : "dotnet");
            string says = windows
                ? "@echo %ArtifactsPath%\r\n@echo %*\r\n"
                : "#!/bin/sh\necho $ArtifactsPath\necho $*\n";
            await File.WriteAllTextAsync(dotnet, says);
            if (!windows)
            {
                // Written by a process of its own: a program another test starts holds on for a moment to what this
                // one has open to write, and Linux doesn't run a file while anything does ("Text file busy").
                string written = dotnet + ".sh";
                File.Move(dotnet, written);
                string copies = "cp \"$0\" \"$1\" && chmod 500 \"$1\"";
                using Process copy = Process.Start("/bin/sh", ["-c", copies, written, dotnet]);
                await copy.WaitForExitAsync();
            }

            string live = Path.Combine(folder, "obj", "live");
            string log = Path.Combine(folder, "log.txt");
            using Process watch = Process.Start(
                AskedSession.Watching(dotnet, Path.Combine(folder, "Page.csproj"), live, "commands.txt", log))!;
            await watch.WaitForExitAsync();
            string[] lines = await File.ReadAllLinesAsync(log);
            await Assert.That(lines[0].Trim()).IsEqualTo(live);
            await Assert.That(lines[1]).Contains($"--property:ArtifactsPath={live}");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Test]
    public async Task TheAnswerLeavesOutWhatTheBuildSays()
    {
        var log = new SessionLog();
        string told = Tell(
            log,
            "dotnet watch 🔥 Hot reload enabled.",
            "  Page -> C:/page/Page.dll",
            "Build succeeded.",
            "[cushtyui] headless 900x700 at 1x",
            "> check",
            "no problems",
            "ok",
            "#answered 7");
        await Assert.That(told).IsEqualTo("> check|no problems|ok");
        await Assert.That(log.Answered).IsEqualTo("7");
        await Assert.That(log.Runs).IsTrue();
        await Assert.That(log.Failed).IsFalse();

        // An edit starts the app again: what the build says is left out until it runs.
        told = Tell(
            log,
            "dotnet watch ⌚ Restart is needed to apply the changes.",
            "  Determining projects to restore...",
            "[cushtyui] headless 900x700 at 1x",
            "error: No element \"Nope\"");
        await Assert.That(told).IsEqualTo("error: No element \"Nope\"");
        await Assert.That(log.Failed).IsTrue();
    }

    [Test]
    public async Task AnAppThatClosesToStartAgainHasNotFailed()
    {
        var log = new SessionLog();
        string told = Tell(
            log,
            "[cushtyui] headless 900x700 at 1x",
            HotReload.NeedsRestart + "Page._name, which has no value",
            "dotnet watch ⌚ [Page (net10.0)] Exited",
            "dotnet watch ⏳ Waiting for a file to change before restarting ...");
        await Assert.That(told).IsEqualTo("");
        await Assert.That(log is { Ended: true, NeedsRestart: true, Failed: false }).IsTrue();
        log.Restarted();
        await Assert.That(log is { Ended: false, NeedsRestart: false }).IsTrue();

        // dotnet watch says something once it heard: until then it's asked again.
        await Assert.That(log.IsSilent).IsTrue();
        Tell(log, "  Determining projects to restore...");
        await Assert.That(log.IsSilent).IsFalse();
    }

    [Test]
    public async Task AnAppThatDoesNotCompileOrFailsSaysWhyOnce()
    {
        var log = new SessionLog();
        string told = Tell(
            log,
            "Page.cs(3,4): error CS0103: no 'oops' [Page.csproj]",
            "Build FAILED.",
            "Page.cs(3,4): error CS0103: no 'oops' [Page.csproj]",
            "dotnet watch ⌚ Fix the error to continue or press Ctrl+C to exit.");
        await Assert.That(told).IsEqualTo("Page.cs(3,4): error CS0103: no 'oops' [Page.csproj]");
        await Assert.That(log.Ended).IsTrue();
        await Assert.That(log.Failed).IsTrue();

        log = new SessionLog();
        told = Tell(
            log,
            "Build succeeded.",
            "Unhandled exception. System.FormatException: not a number",
            "   at Page..ctor()",
            "dotnet watch ❌ [Page (net10.0)] Exited with error code -1",
            "dotnet watch ⏳ Waiting for a file to change before restarting ...");
        await Assert.That(told)
            .IsEqualTo("Unhandled exception. System.FormatException: not a number|   at Page..ctor()");
        await Assert.That(log.Ended).IsTrue();
    }

    [Test]
    public async Task WhatEndsDotnetWatchItselfIsTold()
    {
        var log = new SessionLog();
        string told = Tell(
            log,
            "dotnet watch ⌚ Loading projects ...",
            "dotnet watch ❌ An unexpected error occurred: The directory name 'C:/page' does not exist.",
            "   at System.IO.FileSystemWatcher..ctor(String path)");
        await Assert.That(told)
            .IsEqualTo("dotnet watch ❌ An unexpected error occurred: The directory name 'C:/page' does not exist.");
        await Assert.That(log.Failed).IsTrue();
    }

    private static string Tell(SessionLog log, params string[] lines) => string.Join('|', lines.Where(log.Tells));
}
