using System.Runtime.InteropServices;
using GpuCs.Hosting;
using GpuCs.Platform.Android;

/// <summary>
/// The Gallery as an Android app: NativeActivity loads the library and calls this, and the Gallery runs as on a
/// desktop, in the activity's window, in Android's own fonts. Built only for Android (an app's Android folder is).
/// </summary>
internal static class AndroidMain
{
    [UnmanagedCallersOnly(EntryPoint = "ANativeActivity_onCreate")]
    public static void OnCreate(nint activity, nint savedState, nuint savedStateSize) =>
        AndroidActivity.Start(activity, Run, "gpu-cs Gallery");

    private static int Run() => DesktopHost.Run(
        new GalleryApp(Screen.Home),
        new WindowOptions { Title = "gpu-cs · Gallery" },
        new DesktopOptions { AddFonts = GalleryFonts.Add });
}
