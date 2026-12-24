using System.Runtime.InteropServices;

namespace CushtyUI.Platform.Android;

/// <summary>
/// The calls of the NDK's libandroid a NativeActivity needs: the activity, its window, its input queue and the looper
/// the app's thread waits on. Layouts are arm64's (and any 64-bit ABI's).
/// </summary>
internal static unsafe partial class AndroidNative
{
    private const string Lib = "libandroid.so";

    public const int LooperPrepareAllowNonCallbacks = 1;
    public const int LooperPollWake = -1;
    public const int LooperPollTimeout = -3;
    public const int InputEventKey = 1;
    public const int KeyActionDown = 0;
    public const int KeyActionUp = 1;
    public const int MetaShiftOn = 0x1;
    public const int MetaAltOn = 0x2;
    public const int MetaCtrlOn = 0x1000;
    public const int UiModeNightYes = 2;

    /// <summary>ANativeActivity: what the framework hands the library, and where its callbacks go.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct NativeActivity
    {
        public Callbacks* Callbacks;
        public nint Vm;
        public nint Env;
        public nint Clazz;
        public byte* InternalDataPath;
        public byte* ExternalDataPath;
        public int SdkVersion;
        public nint Instance;
        public nint AssetManager;
        public byte* ObbPath;
    }

    /// <summary>ANativeActivityCallbacks, in the framework's order; one left null isn't called.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct Callbacks
    {
        public delegate* unmanaged<NativeActivity*, void> OnStart;
        public delegate* unmanaged<NativeActivity*, void> OnResume;
        public delegate* unmanaged<NativeActivity*, nuint*, void*> OnSaveInstanceState;
        public delegate* unmanaged<NativeActivity*, void> OnPause;
        public delegate* unmanaged<NativeActivity*, void> OnStop;
        public delegate* unmanaged<NativeActivity*, void> OnDestroy;
        public delegate* unmanaged<NativeActivity*, int, void> OnWindowFocusChanged;
        public delegate* unmanaged<NativeActivity*, nint, void> OnNativeWindowCreated;
        public delegate* unmanaged<NativeActivity*, nint, void> OnNativeWindowResized;
        public delegate* unmanaged<NativeActivity*, nint, void> OnNativeWindowRedrawNeeded;
        public delegate* unmanaged<NativeActivity*, nint, void> OnNativeWindowDestroyed;
        public delegate* unmanaged<NativeActivity*, nint, void> OnInputQueueCreated;
        public delegate* unmanaged<NativeActivity*, nint, void> OnInputQueueDestroyed;
        public delegate* unmanaged<NativeActivity*, void*, void> OnContentRectChanged;
        public delegate* unmanaged<NativeActivity*, void> OnConfigurationChanged;
        public delegate* unmanaged<NativeActivity*, void> OnLowMemory;
    }

    [LibraryImport(Lib)]
    public static partial void ANativeActivity_finish(NativeActivity* activity);

    [LibraryImport(Lib)]
    public static partial void ANativeWindow_acquire(nint window);

    [LibraryImport(Lib)]
    public static partial void ANativeWindow_release(nint window);

    [LibraryImport(Lib)]
    public static partial int ANativeWindow_getWidth(nint window);

    [LibraryImport(Lib)]
    public static partial int ANativeWindow_getHeight(nint window);

    [LibraryImport(Lib)]
    public static partial nint ALooper_prepare(int options);

    [LibraryImport(Lib)]
    public static partial int ALooper_pollOnce(int timeoutMillis, int* fd, int* events, void** data);

    [LibraryImport(Lib)]
    public static partial void ALooper_wake(nint looper);

    [LibraryImport(Lib)]
    public static partial void AInputQueue_attachLooper(nint queue, nint looper, int ident, nint callback, nint data);

    [LibraryImport(Lib)]
    public static partial void AInputQueue_detachLooper(nint queue);

    [LibraryImport(Lib)]
    public static partial int AInputQueue_getEvent(nint queue, nint* outEvent);

    [LibraryImport(Lib)]
    public static partial int AInputQueue_preDispatchEvent(nint queue, nint inputEvent);

    [LibraryImport(Lib)]
    public static partial void AInputQueue_finishEvent(nint queue, nint inputEvent, int handled);

    [LibraryImport(Lib)]
    public static partial int AInputEvent_getType(nint inputEvent);

    [LibraryImport(Lib)]
    public static partial int AKeyEvent_getAction(nint keyEvent);

    [LibraryImport(Lib)]
    public static partial int AKeyEvent_getKeyCode(nint keyEvent);

    [LibraryImport(Lib)]
    public static partial int AKeyEvent_getRepeatCount(nint keyEvent);

    [LibraryImport(Lib)]
    public static partial int AKeyEvent_getMetaState(nint keyEvent);

    [LibraryImport(Lib)]
    public static partial nint AConfiguration_new();

    [LibraryImport(Lib)]
    public static partial void AConfiguration_fromAssetManager(nint configuration, nint assetManager);

    [LibraryImport(Lib)]
    public static partial int AConfiguration_getDensity(nint configuration);

    [LibraryImport(Lib)]
    public static partial int AConfiguration_getUiModeNight(nint configuration);

    [LibraryImport(Lib)]
    public static partial void AConfiguration_delete(nint configuration);

    // Ends the process at once: an activity's process is the app's, and nothing in it outlives the activity.
    [LibraryImport("libc", EntryPoint = "_exit")]
    public static partial void Exit(int status);
}
