using System.Runtime.InteropServices;
using CushtyUI.Hosting;
using CushtyUI.Platform.Android;

/// <summary>
/// The Gallery as an Android app: NativeActivity loads the library and calls this, and the Gallery runs as on a
/// desktop, in the activity's window, in Android's own fonts. Built only for Android (an app's Android folder is).
/// </summary>
internal static class AndroidMain
{
    [UnmanagedCallersOnly(EntryPoint = "ANativeActivity_onCreate")]
    public static void OnCreate(nint activity, nint savedState, nuint savedStateSize) =>
        AndroidActivity.Start(activity, Run, "CushtyUI Gallery");

    private static int Run() => DesktopHost.Run(
        new GalleryApp(Screen.Home),
        new WindowOptions { Title = "CushtyUI · Gallery" },
        new DesktopOptions { AddFonts = GalleryFonts.Add });
}
