# TV launcher

A home screen for an Android TV or Google TV: the TV's apps with their own artwork, favourites, search, notifications,
painted backgrounds and an idle screen. It shows no ads and sends nothing anywhere.

## On a PC

```bash
dotnet run --project samples/TvLauncher
```

It opens in a window with made-up apps. The arrows move, Enter opens, holding Enter shows an app's menu, and Escape goes
back.

## On a TV

The TV needs 64-bit Android 8 or later (`arm64-v8a`) and Vulkan 1.1. Many low-cost sticks run 32-bit Android and can't
use it: `adb shell getprop ro.product.cpu.abilist` says which a TV has.

You need the Android SDK (its build-tools and a platform), the NDK and a JDK, with `ANDROID_HOME` naming the SDK and
the NDK's `toolchains/llvm/prebuilt/<system>/bin` on `PATH`. From the repository's root:

```bash
dotnet publish samples/TvLauncher -c Release -r linux-bionic-arm64 -p:NativeLib=Shared
dotnet run eng/android/apk.cs -- samples/TvLauncher/bin/Release/net10.0/linux-bionic-arm64/publish/TvLauncher.so \
  dev.cushtyui.launcher Launcher artifacts/tv/launcher.apk \
  samples/TvLauncher/Android/AndroidManifest.xml samples/TvLauncher/Android/res samples/TvLauncher/Android/java
adb install -r artifacts/tv/launcher.apk
```

It opens from the TV's apps like any other. Two things are off until you turn them on in the TV's settings, and the
launcher's own settings say where:

- **The Home button** opens the launcher through an accessibility service, as a TV's own home screen can't be replaced
  by another app. The service hears the Home key and the TV's home screen coming up, and can't read the screen.
- **Notifications** are shown on the launcher alone, and never saved or sent.

It has been run on one TV box, with Android 11. On Google TV, and on Android 13 and later, which asks more before it
lets an app from outside the store have either, it's untried.

## Where things are

| | |
|---|---|
| `LauncherApp*.cs` | the pages: apps, search, settings, notifications, the idle screen |
| `AppSource.cs` | what the launcher asks of the TV, answered by `Android/TvApps.cs` there and `SampleApps.cs` on a PC |
| `PaintedScene.cs` and the scenes | the backgrounds, painted once in C# and lit by the GPU |
| `Android/java` | what Android makes by name, so has to be Java: the Home button, notifications, the open apps |
