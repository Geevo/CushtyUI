using System.Runtime.InteropServices;
using CushtyUI.Platform.Android;

/// <summary>The launcher on the TV: NativeActivity loads the library and calls this.</summary>
internal static unsafe class AndroidMain
{
    private static string s_filesFolder = "";
    private static nint s_activity;

    // The start of ANativeActivity, from the NDK's native_activity.h.
    [StructLayout(LayoutKind.Sequential)]
    private struct Activity
    {
        public nint Callbacks, Vm, Env, Clazz;
        public byte* InternalDataPath;
    }

    [UnmanagedCallersOnly(EntryPoint = "ANativeActivity_onCreate")]
    public static void OnCreate(nint activity, nint savedState, nuint savedStateSize)
    {
        var started = (Activity*)activity;
        Java.Start(started->Vm, started->Clazz);
        s_filesFolder = Marshal.PtrToStringUTF8((nint)started->InternalDataPath) ?? "";
        s_activity = activity;
        AndroidActivity.Start(activity, Run, "launcher");
    }

    private static int Run() => DesktopHost.Run(
        new LauncherApp(new TvApps(s_filesFolder, s_activity)),
        new WindowOptions { Title = "Launcher" },
        new DesktopOptions { AddFonts = LauncherFonts.Add });
}
