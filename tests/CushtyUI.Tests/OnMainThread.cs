using System.Diagnostics;

namespace CushtyUI.Tests;

/// <summary>
/// Runs an app in a real window on the main thread of a process of its own, where AppKit has to be: this program
/// started again with the case's name, which <see cref="MainThreadVideo"/> hands over before the test runner starts.
/// </summary>
internal static class OnMainThread
{
    private const string Variable = "CUSHTY_TEST_MAIN_THREAD";
    private const string Answer = "case answers: ";

    /// <summary>In the process started for a case: runs it and ends. Else nothing.</summary>
    public static void RunIfAsked()
    {
        if (!OperatingSystem.IsMacOS()
            || Environment.GetEnvironmentVariable(Variable) is not { Length: > 0 } name)
        {
            return;
        }

        string answer = MacCases.Run(name);
        Console.WriteLine(Answer + answer);
        Environment.Exit(0);
    }

    /// <summary>What the case answered, or all it printed if it never did.</summary>
    public static async Task<string> Run(string name)
    {
        var start = new ProcessStartInfo(Environment.ProcessPath!)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        if (Path.GetFileNameWithoutExtension(start.FileName) == "dotnet")
        {
            start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "CushtyUI.Tests.dll"));
        }

        start.Environment[Variable] = name;
        using Process process = Process.Start(start)!;
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        Task<string> output = process.StandardOutput.ReadToEndAsync();
        Task<string> errors = process.StandardError.ReadToEndAsync();
        try
        {
            await process.WaitForExitAsync(limit.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
        }

        string printed = await output;
        int at = printed.LastIndexOf(Answer, StringComparison.Ordinal);
        return at < 0 ? $"none: {printed}\n{await errors}" : printed[(at + Answer.Length)..].Trim();
    }
}
