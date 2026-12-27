using CushtyUI.Hosting;

namespace CushtyUI.Tests;

/// <summary>What became of a saved file, read from what <c>dotnet watch</c> says, as its SDKs word it.</summary>
public sealed class WatchLogTests
{
    private const string Updated = "dotnet watch ⌚ File updated: ./Pages/Team.cs";
    private const string Fails = "dotnet watch 🔥 Unable to apply changes due to compilation errors.";
    private const string Succeeds = "dotnet watch 🔥 [App (net10.0)] Hot reload succeeded.";

    [Test]
    [Arguments(Succeeds)]
    [Arguments("dotnet watch 🔥 C# and Razor changes applied in 573ms.")]
    [Arguments("dotnet watch ⌚ No C# changes to apply.")]
    [Arguments("dotnet watch ⌚ No managed code changes to apply.")]
    public async Task ASaveIsInOnceTheWatchTookIt(string taken)
    {
        await Assert.That(ResultOf(Updated)).IsEqualTo("Unknown");
        await Assert.That(ResultOf(Updated, taken)).IsEqualTo("In");
        await Assert.That(ResultOf(Updated, "dotnet watch ⌚ File updated: ./Other.cs", taken)).IsEqualTo("In");
    }

    [Test]
    public async Task AFileTheWatchDidNotSeeIsNotIn()
    {
        await Assert.That(ResultOf(Succeeds, Updated)).IsEqualTo("Unknown");
        await Assert.That(ResultOf(Updated.Replace("Pages", "Other"), Succeeds)).IsEqualTo("Unknown");
        await Assert.That(ResultOf("the app says: File updated: ./Pages/Team.cs", Succeeds)).IsEqualTo("Unknown");
    }

    // Some SDKs say they patched in an edit saved with a new file, and didn't.
    [Test]
    public async Task OneCompiledWithANewFileIsDoubtful()
    {
        const string Added = "dotnet watch ⌚ File added: ./New.cs";
        await Assert.That(ResultOf(Added, Updated, Succeeds)).IsEqualTo("Doubtful");
        await Assert.That(ResultOf(Updated, Added, Succeeds)).IsEqualTo("Doubtful");
        await Assert.That(ResultOf(Updated, Fails, Added, Succeeds)).IsEqualTo("Doubtful");
        await Assert.That(ResultOf(Added, Succeeds, Updated, Succeeds)).IsEqualTo("In");
    }

    [Test]
    public async Task FilesSavedTogetherAreToldInOneLine()
    {
        const string Both = "dotnet watch ⌚ Files updated: ./Other.cs, ./Pages/Team.cs";
        await Assert.That(ResultOf(Both, Succeeds)).IsEqualTo("In");
        await Assert.That(ResultOf(Both, Fails)).IsEqualTo("Failed");
        await Assert.That(ResultOf("dotnet watch ⌚ Files added: ./A.cs, ./B.cs", Updated, Succeeds))
            .IsEqualTo("Doubtful");
    }

    [Test]
    public async Task OneThatDoesNotCompileIsNotInUntilItsMended()
    {
        await Assert.That(ResultOf(Updated, Fails)).IsEqualTo("Failed");
        await Assert.That(ResultOf(Updated, Fails, "dotnet watch ⌚ File updated: ./Other.cs")).IsEqualTo("Failed");
        await Assert.That(ResultOf(Updated, Fails, Updated, Succeeds)).IsEqualTo("In");
        await Assert.That(ResultOf(Updated, Succeeds, Fails)).IsEqualTo("In"); // another file's, after it
    }

    [Test]
    public async Task WhatWasSaidBeforeTheSaveIsOfAnother()
    {
        string folder = Directory.CreateTempSubdirectory("cushtyui-watch").FullName;
        try
        {
            string path = Path.Combine(folder, "log.txt");
            var log = new WatchLog(path, folder);
            await Assert.That(log.Length).IsEqualTo(0);
            string file = Path.Combine(folder, "Pages", "Team.cs");
            await File.WriteAllTextAsync(path, $"{Updated}\n{Succeeds}\n");
            long saved = log.Length;
            await Assert.That(log.ResultOf(file, saved)).IsEqualTo(WatchResult.Unknown);
            await File.AppendAllTextAsync(path, $"{Updated}\n{Succeeds}");
            await Assert.That(log.ResultOf(file, saved)).IsEqualTo(WatchResult.Unknown); // half a line
            await File.AppendAllTextAsync(path, "\n");
            await Assert.That(log.ResultOf(file, saved)).IsEqualTo(WatchResult.In);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static string ResultOf(params string[] lines)
    {
        string folder = Directory.CreateTempSubdirectory("cushtyui-watch").FullName;
        try
        {
            string path = Path.Combine(folder, "log.txt");
            File.WriteAllLines(path, lines);
            return new WatchLog(path, folder).ResultOf(Path.Combine(folder, "Pages", "Team.cs"), 0).ToString();
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
