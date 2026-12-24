// Packs an app's Android library (published with -r linux-bionic-arm64 -p:NativeLib=Shared) into an APK with the
// SDK's build-tools alone: aapt2 for the manifest, zipalign, and apksigner with a debug key made beside the APK on
// first use. No Gradle.
//   dotnet run eng/android/apk.cs -- <library.so> <package> <label> <out.apk> [manifest] [res] [java]
//
// An app that needs more than the AndroidManifest.xml beside this (a permission, other apps to see) passes its own,
// with the same @PACKAGE@, @LABEL@ and @LIB@ in it. One with resources of its own (an icon, an animation) passes
// their folder, and one with a Java class of its own (a service, which Android makes by name) the folder of its source.
// ANDROID_HOME names the SDK (its newest build-tools and platform are used); JAVA_HOME the JDK, else java on PATH.
using System.Diagnostics;
using System.IO.Compression;

const string Password = "android"; // a debug key's, as Android's own tools have it
const string OldestAndroid = "26";

if (args.Length < 4)
{
    return Fail("usage: apk.cs <library.so> <package> <label> <out.apk> [manifest] [res] [java]");
}

if (Environment.GetEnvironmentVariable("ANDROID_HOME") is not { Length: > 0 } sdk)
{
    return Fail("ANDROID_HOME names the Android SDK");
}

(string library, string package, string label, string apk) = (args[0], args[1], args[2], Path.GetFullPath(args[3]));
string manifest = args.ElementAtOrDefault(4) ?? "eng/android/AndroidManifest.xml";
string? resources = args.ElementAtOrDefault(5);
string? java = args.ElementAtOrDefault(6);
foreach (string file in new[] { library, manifest })
{
    if (!File.Exists(file))
    {
        return Fail($"no {file}");
    }
}

string tools = Newest(Path.Combine(sdk, "build-tools"), "*");
string android = Path.Combine(Newest(Path.Combine(sdk, "platforms"), "android-*"), "android.jar");
string folder = Path.GetDirectoryName(apk)!;
string work = Directory.CreateTempSubdirectory("cushtyui-apk-").FullName;
string name = Path.GetFileNameWithoutExtension(library).ToLowerInvariant();
try
{
    string filled = Path.Combine(work, "AndroidManifest.xml");
    File.WriteAllText(filled, File.ReadAllText(manifest)
        .Replace("@PACKAGE@", package).Replace("@LABEL@", label).Replace("@LIB@", name));

    string packed = Path.Combine(work, "unsigned.apk");
    List<string> link = ["link", "-o", packed, "-I", android, "--manifest", filled];
    if (resources != null)
    {
        string compiled = Path.Combine(work, "resources.zip");
        Run(Path.Combine(tools, "aapt2"), "compile", "--dir", resources, "-o", compiled);
        link.Add(compiled);
    }

    Run(Path.Combine(tools, "aapt2"), [.. link]);
    using (ZipArchive archive = ZipFile.Open(packed, ZipArchiveMode.Update))
    {
        archive.CreateEntryFromFile(library, $"lib/arm64-v8a/lib{name}.so");
        if (java != null)
        {
            archive.CreateEntryFromFile(CompileJava(java), "classes.dex");
        }
    }

    string aligned = Path.Combine(work, "aligned.apk");
    Run(Path.Combine(tools, "zipalign"), "-f", "-P", "16", "4", packed, aligned);

    Directory.CreateDirectory(folder);
    string key = Path.Combine(folder, "debug.keystore");
    if (!File.Exists(key))
    {
        Run(
            Jdk("keytool"), "-genkeypair", "-keystore", key, "-storepass", Password, "-keypass", Password,
            "-alias", "debug", "-keyalg", "RSA", "-keysize", "2048", "-validity", "10000",
            "-dname", "CN=CushtyUI debug", "-noprompt");
    }

    Run(
        Script("apksigner"), "sign", "--ks", key, "--ks-pass", $"pass:{Password}", "--key-pass", $"pass:{Password}",
        "--out", apk, aligned);
}
catch (InvalidOperationException failure)
{
    return Fail(failure.Message);
}
finally
{
    Directory.Delete(work, recursive: true);
}

Console.WriteLine($"{apk}: {new FileInfo(apk).Length} bytes");
return 0;

// The Java as Android's own bytecode; gives the file.
string CompileJava(string source)
{
    string classes = Path.Combine(work, "classes");
    Run(Jdk("javac"), [
        "--release", "11", "-nowarn", "-cp", android, "-d", classes,
        .. Directory.GetFiles(source, "*.java", SearchOption.AllDirectories)]);
    Run(Script("d8"), [
        "--lib", android, "--min-api", OldestAndroid, "--output", work,
        .. Directory.GetFiles(classes, "*.class", SearchOption.AllDirectories)]);
    return Path.Combine(work, "classes.dex");
}

static string Newest(string parent, string pattern) =>
    Directory.Exists(parent) && Directory.GetDirectories(parent, pattern) is { Length: > 0 } found
        ? found.MaxBy(VersionOf)!
        : throw new DirectoryNotFoundException($"the Android SDK has no {Path.GetFileName(parent)}: {parent}");

// "36.0.0" and "android-36" alike, "36.0.0-rc1" as its version.
static Version VersionOf(string path)
{
    string[] parts = Path.GetFileName(path).Replace("android-", "").Split('-');
    string number = parts[0].Contains('.') ? parts[0] : parts[0] + ".0";
    return Version.TryParse(number, out Version? version) ? version : new Version(0, 0);
}

// The SDK's tools written as scripts have a .bat on Windows.
string Script(string tool) => Path.Combine(tools, OperatingSystem.IsWindows() ? tool + ".bat" : tool);

static string Jdk(string tool) => Environment.GetEnvironmentVariable("JAVA_HOME") is { Length: > 0 } home
    ? Path.Combine(home, "bin", tool)
    : tool;

static void Run(string tool, params string[] arguments)
{
    using Process process = Process.Start(new ProcessStartInfo(tool, arguments) { UseShellExecute = false })!;
    process.WaitForExit();
    if (process.ExitCode != 0)
    {
        throw new InvalidOperationException($"{Path.GetFileName(tool)} failed: {process.ExitCode}");
    }
}

static int Fail(string message)
{
    Console.Error.WriteLine($"apk: {message}");
    return 1;
}
