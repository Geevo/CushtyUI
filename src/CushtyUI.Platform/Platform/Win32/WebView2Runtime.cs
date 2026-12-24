using System.Runtime.InteropServices;

namespace CushtyUI.Platform.Win32;

/// <summary>
/// The WebView2 runtime the system has (the Edge one Windows 11 ships, kept current by Edge's updater), started
/// without its loader library: the loader only finds the runtime's EmbeddedBrowserWebView.dll from the registry and
/// calls the entry it exports, which is done here. One environment serves every web view of the process; the
/// first view asks for it, and those asked for meanwhile wait for it.
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
internal static unsafe partial class WebView2Runtime
{
    // The runtime's id in EdgeUpdate's clients, for its install location and version.
    private const string ClientKey = "SOFTWARE\\Microsoft\\EdgeUpdate\\Clients\\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}";
    private const string ClientKey32 =
        "SOFTWARE\\WOW6432Node\\Microsoft\\EdgeUpdate\\Clients\\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}";

    private static readonly Guid EnvironmentCompleted = new("4e8a3389-c9d8-4bd2-b6b5-124fee6cc14d");

    private static nint s_environment; // ICoreWebView2Environment, once made
    private static string? s_failed;   // why it couldn't be made
    private static bool s_starting;
    private static readonly List<Action<nint, string?>> Waiting = [];

    /// <summary>
    /// The runtime's EmbeddedBrowserWebView.dll, or null with why: a fixed version the app names in
    /// WEBVIEW2_BROWSER_EXECUTABLE_FOLDER, else the one installed for the machine or the user.
    /// </summary>
    public static string? Find(out string? missing)
    {
        string architecture = RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.Arm64 => "arm64",
            Architecture.X86 => "x86",
            _ => "x64",
        };
        string? folder = Environment.GetEnvironmentVariable("WEBVIEW2_BROWSER_EXECUTABLE_FOLDER");
        if (string.IsNullOrEmpty(folder))
        {
            const nint LocalMachine = unchecked((int)0x80000002);
            const nint CurrentUser = unchecked((int)0x80000001);
            folder = Installed(LocalMachine, ClientKey32) ?? Installed(LocalMachine, ClientKey)
                ?? Installed(CurrentUser, ClientKey);
        }

        string? library = folder == null ? null : Path.Combine(folder, "EBWebView", architecture,
            "EmbeddedBrowserWebView.dll");
        if (library == null || !File.Exists(library))
        {
            missing = "The WebView2 runtime isn't installed.";
            return null;
        }

        missing = null;
        return library;
    }

    // The folder of the runtime's version installed under this key: its location, then its version.
    private static string? Installed(nint root, string key)
    {
        string? location = ReadString(root, key, "location");
        string? version = ReadString(root, key, "pv");
        if (string.IsNullOrEmpty(location) || string.IsNullOrEmpty(version) || version == "0.0.0.0")
        {
            return null;
        }

        return Path.Combine(location, version);
    }

    private static string? ReadString(nint root, string key, string name)
    {
        const uint StringOnly = 0x2; // RRF_RT_REG_SZ
        const int Characters = 512;
        char* value = stackalloc char[Characters];
        uint size = Characters * sizeof(char);
        int status;
        fixed (char* keyText = key)
        fixed (char* nameText = name)
        {
            status = Win32.RegGetValueW(root, keyText, nameText, StringOnly, null, value, &size);
        }

        return status == 0 ? new string(value) : null;
    }

    /// <summary>
    /// Calls <paramref name="ready"/> with the process's environment once it's made (or at once if it is), or with 0
    /// and why it couldn't be. The first call starts it, keeping the app's data in <paramref name="dataFolder"/>.
    /// </summary>
    public static void WhenStarted(string library, string dataFolder, Action<nint, string?> ready)
    {
        if (s_environment != 0 || s_failed != null)
        {
            ready(s_environment, s_failed);
            return;
        }

        Waiting.Add(ready);
        if (s_starting)
        {
            return;
        }

        s_starting = true;
        string? failed = Start(library, dataFolder);
        if (failed != null)
        {
            Finish(0, failed);
        }
    }

    // CreateWebViewEnvironmentWithOptionsInternal(checkRunningInstance, runtime type, user data folder, options,
    // handler): what WebView2Loader's CreateCoreWebView2EnvironmentWithOptions calls once it found the runtime.
    private static string? Start(string library, string dataFolder)
    {
        if (!NativeLibrary.TryLoad(library, out nint module)
            || !NativeLibrary.TryGetExport(module, "CreateWebViewEnvironmentWithOptionsInternal", out nint create))
        {
            return "The WebView2 runtime couldn't be loaded.";
        }

        _ = CoInitializeEx(0, ApartmentThreaded); // the app's thread is one already; this is for one that isn't
        Directory.CreateDirectory(dataFolder);
        nint handler = WebView2Com.NewHandler(EnvironmentCompleted, Created);
        const int Installed = 1;
        int result;
        fixed (char* folder = dataFolder)
        {
            var start = (delegate* unmanaged[Stdcall]<int, int, char*, nint, nint, int>)create;
            result = start(1, Installed, folder, 0, handler);
        }

        WebView2Com.Release(handler);
        return result == WebView2Com.Ok ? null : $"The WebView2 runtime didn't start (0x{result:X8}).";
    }

    private static int Created(nint result, nint environment)
    {
        if ((int)result != WebView2Com.Ok || environment == 0)
        {
            Finish(0, $"The WebView2 runtime didn't start (0x{(int)result:X8}).");
            return WebView2Com.Ok;
        }

        WebView2Com.AddRef(environment);
        Finish(environment, null);
        return WebView2Com.Ok;
    }

    private static void Finish(nint environment, string? failed)
    {
        s_environment = environment;
        s_failed = failed;
        s_starting = false;
        Action<nint, string?>[] waiting = [.. Waiting];
        Waiting.Clear();
        foreach (Action<nint, string?> ready in waiting)
        {
            ready(environment, failed);
        }
    }

    /// <summary>
    /// Where the engine keeps an app's cookies and cache when it names none: the app's own folder under local app
    /// data, by its id or its executable's name.
    /// </summary>
    public static string DefaultDataFolder()
    {
        string name = Win32Window.AppId
            ?? Path.GetFileNameWithoutExtension(System.Environment.ProcessPath) ?? "CushtyUI";
        string local = System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(local, name, "WebView2");
    }

    private const int ApartmentThreaded = 2;

    [LibraryImport("ole32.dll")]
    private static partial int CoInitializeEx(nint reserved, int model);
}
