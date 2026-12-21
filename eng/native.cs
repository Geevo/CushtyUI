// Downloads gpu-cs's native libraries, built, into native/out: SDL3, the fallback for windows and input, and the
// libraries the C# replaced, for the tests to compare it with. The scripts that build them, and the built ones, are in
// a repository of their own, gpu-cs-native: beside this one's origin, or where GPUCS_NATIVE_REPOSITORY says. It's
// private, the reference the C# is checked against for drift; building gpu-cs or an app needs none of it.
//   dotnet run eng/native.cs                   this machine's
//   dotnet run eng/native.cs -- win-x64        another's, or several
//   dotnet run eng/native.cs -- scripts        the scripts, in native: to change a library, or for the generators in
//                                              eng that read the sources native/fetch.sh gets
// --replace writes over libraries built here.
using System.Diagnostics;
using System.Formats.Tar;
using System.Runtime.InteropServices;

// The version, and the commit each system's libraries are: what comes is checked against it.
const string Version = "1";
var published = new Dictionary<string, string>
{
    ["win-x64"] = "5f655bf4a124c9407507114f0458f6a58b3d6653",
    ["linux-x64"] = "3c24d762973233925fd3b984762ec8717a3e35f8",
};

const string Out = "native/out";

if (!File.Exists("GpuCs.slnx"))
{
    return Fail("run it from the repository root");
}

string repository = Environment.GetEnvironmentVariable("GPUCS_NATIVE_REPOSITORY") is { Length: > 0 } named
    ? named
    : Beside(Git("remote", "get-url", "origin"));
bool replace = args.Contains("--replace");
string[] wanted = [.. args.Where(argument => argument != "--replace")];
if (wanted is ["scripts"])
{
    return GetScripts();
}

if (wanted is [])
{
    wanted = [ThisMachine()];
}

foreach (string rid in wanted)
{
    int result = GetLibraries(rid);
    if (result != 0)
    {
        return result;
    }
}

return 0;

int GetLibraries(string rid)
{
    if (!published.TryGetValue(rid, out string? commit))
    {
        return Fail($"none are published for {rid}, only {string.Join(", ", published.Keys)}");
    }

    if (new DirectoryInfo(Out).LinkTarget is { } target)
    {
        return Fail($"{Out} is a link to {target}: run it in that checkout, or remove the link");
    }

    // Which version is here, written once all of it is: libraries with none were built here.
    string mark = $"{Out}/{rid}.version";
    string[] folders = [rid, $"{rid}-static", $"{rid}-oracle"];
    if (File.Exists(mark) && File.ReadAllText(mark) == commit && !replace)
    {
        Console.WriteLine($"{rid}: version {Version} is here");
        return 0;
    }

    if (!File.Exists(mark) && !replace && folders.Any(folder => Directory.Exists($"{Out}/{folder}")))
    {
        return Fail($"{Out} has {rid} libraries built here: --replace writes over them");
    }

    Directory.CreateDirectory(Out);
    string temporary = Path.GetFullPath($"{Out}/{rid}.download");
    Delete(temporary);
    string bare = $"{temporary}/git";
    string files = $"{temporary}/files";
    Directory.CreateDirectory(files);
    try
    {
        Git("init", "-q", "--bare", bare);
        Git("-C", bare, "fetch", "-q", "--depth", "1", repository, $"refs/tags/libraries-{Version}-{rid}");
        string came = Git("-C", bare, "rev-parse", "FETCH_HEAD^{commit}");
        if (came != commit)
        {
            return Fail($"{repository} has {came} as version {Version} for {rid}, not {commit}");
        }

        Git("-C", bare, "archive", "--format=tar", "-o", $"{temporary}/files.tar", came);
        TarFile.ExtractToDirectory($"{temporary}/files.tar", files, overwriteFiles: false);

        // Unfinished until the commit is in it, so a copy cut short is done again.
        File.WriteAllText(mark, "");
        foreach (string folder in folders.Append($"licences/{rid}"))
        {
            Delete($"{Out}/{folder}");
            if (Directory.Exists($"{files}/{folder}"))
            {
                Copy($"{files}/{folder}", $"{Out}/{folder}");
            }
        }

        File.WriteAllText(mark, commit);
    }
    catch (InvalidOperationException)
    {
        return Fail($"couldn't download from {repository}: it can't be reached, or wants a sign-in git doesn't have");
    }
    finally
    {
        Delete(temporary);
    }

    Console.WriteLine($"{rid}: version {Version}, in {Out}");
    return 0;
}

int GetScripts()
{
    if (Directory.Exists("native/.git"))
    {
        return Fail("native has them: git -C native pull");
    }

    // Not a clone: native can have libraries and sources in it already, which that repository ignores.
    Git("init", "-q", "-b", "main", "native");
    Git("-C", "native", "remote", "add", "origin", repository);
    Git("-C", "native", "fetch", "-q", "--no-tags", "origin", "main");
    Git("-C", "native", "checkout", "-q", "main");
    Console.WriteLine("native has the scripts; native/fetch.sh gets the sources they build");
    return 0;
}

// gpu-cs-native's address, from this repository's: the same one with another name at its end.
static string Beside(string origin)
{
    string trimmed = origin.TrimEnd('/');
    return $"{trimmed[..(trimmed.LastIndexOf('/') + 1)]}gpu-cs-native.git";
}

static string ThisMachine()
{
    string system = "linux";
    if (OperatingSystem.IsWindows())
    {
        system = "win";
    }
    else if (OperatingSystem.IsMacOS())
    {
        system = "osx";
    }

    return $"{system}-{RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant()}";
}

static int Fail(string problem)
{
    Console.Error.WriteLine(problem);
    return 1;
}

// Copied, not moved: Windows refuses to move a folder while a virus scanner reads the files just written to it.
static void Copy(string from, string to)
{
    Directory.CreateDirectory(to);
    foreach (string file in Directory.EnumerateFiles(from))
    {
        File.Copy(file, Path.Combine(to, Path.GetFileName(file)));
    }
}

// git's own files are read only, which Windows won't delete.
static void Delete(string folder)
{
    if (!Directory.Exists(folder))
    {
        return;
    }

    foreach (string file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
    {
        File.SetAttributes(file, FileAttributes.Normal);
    }

    Directory.Delete(folder, recursive: true);
}

static string Git(params string[] arguments)
{
    var start = new ProcessStartInfo("git", arguments) { RedirectStandardOutput = true };
    using Process git = Process.Start(start)!;
    string output = git.StandardOutput.ReadToEnd().Trim();
    git.WaitForExit();
    return git.ExitCode == 0
        ? output
        : throw new InvalidOperationException($"git {string.Join(' ', arguments)} failed");
}
