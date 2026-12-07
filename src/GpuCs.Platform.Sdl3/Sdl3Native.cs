using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace GpuCs.Platform.Sdl3;

// Thin, hand-written bindings for exactly the SDL3 surface we use. Layouts verified against
// SDL 3.4.20 headers (SDL_events.h, SDL_video.h). All signatures are blittable, so the
// LibraryImport generator emits no marshalling stubs; this is NativeAOT-safe.
[StructLayout(LayoutKind.Explicit, Size = 128)]
internal struct SdlEvent
{
    [FieldOffset(0)] public uint Type;
    [FieldOffset(8)] public ulong Timestamp; // ns, SDL_GetTicksNS clock
    // Window, keyboard, text, mouse, drop and user events all keep their window id here (SDL_events.h);
    // read it only for those (see Sdl3Window.HasWindowId).
    [FieldOffset(16)] public uint WindowId;
    [FieldOffset(0)] public SdlWindowEvent Window;
    [FieldOffset(0)] public SdlKeyboardEvent Key;
    [FieldOffset(0)] public SdlMouseMotionEvent Motion;
    [FieldOffset(0)] public SdlMouseButtonEvent Button;
    [FieldOffset(0)] public SdlMouseWheelEvent Wheel;
    [FieldOffset(0)] public SdlTextEditingEvent Edit;
    [FieldOffset(0)] public SdlTextInputEvent TextInput;
    [FieldOffset(0)] public SdlDropEvent Drop;
    [FieldOffset(0)] public SdlTouchFingerEvent Finger;
}

/// <summary>SDL_TouchFingerEvent: down, up, motion, canceled. Its window id is at its end, not at 16.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct SdlTouchFingerEvent
{
    public uint Type, Reserved;
    public ulong Timestamp;
    public ulong TouchId;
    public ulong FingerId;
    public float X, Y;      // 0 to 1 across the window
    public float DeltaX, DeltaY;
    public float Pressure;
    public uint WindowId;   // the window under the finger, if any
}

/// <summary>SDL_DropEvent: begin, position, file, text, complete.</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct SdlDropEvent
{
    public uint Type, Reserved;
    public ulong Timestamp;
    public uint WindowId;
    public float X, Y;      // window coordinates
    public byte* Source;    // the source app, if known
    public byte* Data;      // a file path or text (UTF-8, owned by SDL); null for begin, position and complete
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct SdlTextEditingEvent
{
    public uint Type, Reserved;
    public ulong Timestamp;
    public uint WindowId;
    public byte* Text;      // UTF-8, owned by SDL
    public int Start;       // cursor in the composition, in characters (code points), -1 = unknown
    public int Length;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct SdlTextInputEvent
{
    public uint Type, Reserved;
    public ulong Timestamp;
    public uint WindowId;
    public byte* Text;
}

/// <summary>SDL_Surface (SDL 3.4): only the fields read here.</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct SdlSurface
{
    public uint Flags;
    public uint Format;
    public int Width, Height;
    public int Pitch;
    public byte* Pixels;
    public int RefCount;
    public void* Reserved;
}

[StructLayout(LayoutKind.Sequential)]
internal struct SdlPoint
{
    public int X, Y;
}

internal struct SdlRect
{
    public int X, Y, Width, Height;
}

[StructLayout(LayoutKind.Sequential)]
internal struct SdlMouseWheelEvent
{
    public uint Type, Reserved;
    public ulong Timestamp;
    public uint WindowId;
    public uint Which;
    public float X, Y;          // scrolled amount; positive Y = away from the user
    public uint Direction;      // 1 = flipped
    public float MouseX, MouseY;
}

[StructLayout(LayoutKind.Sequential)]
internal struct SdlWindowEvent
{
    public uint Type, Reserved;
    public ulong Timestamp;
    public uint WindowId;
    public int Data1, Data2;
}

[StructLayout(LayoutKind.Sequential)]
internal struct SdlKeyboardEvent
{
    public uint Type, Reserved;
    public ulong Timestamp;
    public uint WindowId;
    public uint Which;
    public int Scancode;
    public uint Key;
    public ushort Mod;
    public ushort Raw;
    public byte Down;
    public byte Repeat;
}

[StructLayout(LayoutKind.Sequential)]
internal struct SdlMouseMotionEvent
{
    public uint Type, Reserved;
    public ulong Timestamp;
    public uint WindowId;
    public uint Which;
    public uint State;
    public float X, Y, XRel, YRel;
}

[StructLayout(LayoutKind.Sequential)]
internal struct SdlMouseButtonEvent
{
    public uint Type, Reserved;
    public ulong Timestamp;
    public uint WindowId;
    public uint Which;
    public byte Button;
    public byte Down;
    public byte Clicks;
    public byte Padding;
    public float X, Y;
}

[StructLayout(LayoutKind.Sequential)]
internal struct SdlDisplayMode
{
    public uint DisplayId;
    public uint Format;
    public int Width, Height;
    public float PixelDensity;
    public float RefreshRate;
    public int RefreshNumerator, RefreshDenominator;
    public nint Internal;
}

/// <summary>SDL_DialogFileFilter: a display name and patterns such as "png;jpg" or "*".</summary>
internal unsafe struct SdlDialogFileFilter
{
    public byte* Name;
    public byte* Pattern;
}

internal static class SdlEventType
{
    public const uint Quit = 0x100;
    public const uint SystemThemeChanged = 0x108;
    public const uint WindowShown = 0x202;
    public const uint WindowHidden = 0x203;
    public const uint WindowExposed = 0x204;
    public const uint WindowMoved = 0x205;
    public const uint WindowResized = 0x206;
    public const uint WindowPixelSizeChanged = 0x207;
    public const uint WindowMetalViewResized = 0x208;
    public const uint WindowMinimized = 0x209;
    public const uint WindowMaximized = 0x20A;
    public const uint WindowRestored = 0x20B;
    public const uint WindowMouseEnter = 0x20C;
    public const uint WindowMouseLeave = 0x20D;
    public const uint WindowFocusGained = 0x20E;
    public const uint WindowFocusLost = 0x20F;
    public const uint WindowCloseRequested = 0x210;
    public const uint WindowHitTest = 0x211;
    public const uint WindowIccProfChanged = 0x212;
    public const uint WindowDisplayChanged = 0x213;
    public const uint WindowDisplayScaleChanged = 0x214;
    public const uint WindowEnterFullscreen = 0x217;
    public const uint KeyDown = 0x300;
    public const uint KeyUp = 0x301;
    public const uint TextEditing = 0x302;
    public const uint TextInput = 0x303;
    public const uint MouseMotion = 0x400;
    public const uint MouseButtonDown = 0x401;
    public const uint MouseWheel = 0x403;
    public const uint MouseButtonUp = 0x402;
    public const uint FingerDown = 0x700;
    public const uint FingerUp = 0x701;
    public const uint FingerMotion = 0x702;
    public const uint FingerCanceled = 0x703;

    /// <summary>The <c>Which</c> of a mouse event SDL made from a touch (SDL_TOUCH_MOUSEID).</summary>
    public const uint TouchMouse = 0xFFFFFFFF;
    public const uint DropFile = 0x1000;
    public const uint DropText = 0x1001;
    public const uint DropBegin = 0x1002;
    public const uint DropComplete = 0x1003;
    public const uint DropPosition = 0x1004;
}

internal static unsafe partial class Sdl
{
    private const string Lib = "SDL3";

    public const uint InitVideo = 0x20;
    public const ulong WindowHidden = 0x8;
    public const ulong WindowResizable = 0x20;
    public const ulong WindowBorderless = 0x10;
    public const ulong WindowTransparent = 0x40000000;
    public const ulong WindowMinimized = 0x40;
    public const ulong WindowMaximized = 0x80;
    public const ulong WindowFullscreen = 0x1;
    public const ulong WindowHighPixelDensity = 0x2000;

    static Sdl()
    {
        NativeLibrary.SetDllImportResolver(typeof(Sdl).Assembly, Resolve);
    }

    // Forces the static constructor (and thus the resolver) before the first P/Invoke.
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void EnsureResolver()
    {
    }

    private static nint Resolve(string name, Assembly assembly, DllImportSearchPath? path)
    {
        if ((name == Lib || name == SdlImage.Lib) && Interop.GpuCsNative.TryLoad(out nint bundled))
        {
            return bundled;
        }

        string[] candidates;
        if (name == Lib)
        {
            candidates =
                OperatingSystem.IsWindows() ? ["SDL3.dll"] :
                OperatingSystem.IsMacOS() ? ["libSDL3.dylib", "libSDL3.0.dylib"] :
                ["libSDL3.so.0", "libSDL3.so"];
        }
        else if (name == SdlImage.Lib)
        {
            candidates =
                OperatingSystem.IsWindows() ? ["SDL3_image.dll"] :
                OperatingSystem.IsMacOS() ? ["libSDL3_image.dylib", "libSDL3_image.0.dylib"] :
                ["libSDL3_image.so.0", "libSDL3_image.so"];
        }
        else
        {
            return 0;
        }

        foreach (string candidate in candidates)
        {
            // Prefer a copy shipped next to the executable, then the system loader path.
            string local = Path.Combine(AppContext.BaseDirectory, candidate);
            if (File.Exists(local) && NativeLibrary.TryLoad(local, out nint handle))
            {
                return handle;
            }

            if (NativeLibrary.TryLoad(candidate, out handle))
            {
                return handle;
            }
        }

        return 0;
    }

    [LibraryImport(Lib)]
    public static partial byte SDL_SetHint(byte* name, byte* value);

    [LibraryImport(Lib)]
    public static partial byte SDL_Init(uint flags);

    [LibraryImport(Lib)]
    public static partial byte SDL_InitSubSystem(uint flags);

    [LibraryImport(Lib)]
    public static partial void SDL_QuitSubSystem(uint flags);

    [LibraryImport(Lib)]
    public static partial void SDL_Quit();

    [LibraryImport(Lib)]
    public static partial byte* SDL_GetError();

    [LibraryImport(Lib)]
    public static partial int SDL_GetVersion();

    [LibraryImport(Lib)]
    public static partial byte* SDL_GetCurrentVideoDriver();

    [LibraryImport(Lib)]
    public static partial ulong SDL_GetTicksNS();

    [LibraryImport(Lib)]
    public static partial nint SDL_CreateWindow(byte* title, int width, int height, ulong flags);

    [LibraryImport(Lib)]
    public static partial void SDL_DestroyWindow(nint window);

    [LibraryImport(Lib)]
    public static partial byte SDL_ShowWindow(nint window);

    [LibraryImport(Lib)]
    public static partial byte SDL_SetWindowTitle(nint window, byte* title);

    [LibraryImport(Lib)]
    public static partial byte SDL_GetWindowSize(nint window, int* width, int* height);

    [LibraryImport(Lib)]
    public static partial byte SDL_GetWindowPosition(nint window, int* x, int* y);

    [LibraryImport(Lib)]
    public static partial byte SDL_SetWindowPosition(nint window, int x, int y);

    [LibraryImport(Lib)]
    public static partial byte SDL_GetWindowSizeInPixels(nint window, int* width, int* height);

    [LibraryImport(Lib)]
    public static partial float SDL_GetWindowDisplayScale(nint window);

    [LibraryImport(Lib)]
    public static partial int SDL_GetSystemTheme(); // 0 unknown, 1 light, 2 dark
    [LibraryImport(Lib)]
    public static partial float SDL_GetWindowPixelDensity(nint window);

    [LibraryImport(Lib)]
    public static partial byte SDL_SetWindowSize(nint window, int width, int height);

    [LibraryImport(Lib)]
    public static partial uint SDL_GetWindowID(nint window);

    [LibraryImport(Lib)]
    public static partial byte SDL_SetWindowParent(nint window, nint parent);

    [LibraryImport(Lib)]
    public static partial byte SDL_SetWindowModal(nint window, byte modal);

    [LibraryImport(Lib)]
    public static partial byte SDL_RaiseWindow(nint window);

    [LibraryImport(Lib)]
    public static partial byte SDL_SetWindowMinimumSize(nint window, int width, int height);

    [LibraryImport(Lib)]
    public static partial ulong SDL_GetWindowFlags(nint window);

    [LibraryImport(Lib)]
    public static partial byte SDL_MinimizeWindow(nint window);

    [LibraryImport(Lib)]
    public static partial byte SDL_MaximizeWindow(nint window);

    [LibraryImport(Lib)]
    public static partial byte SDL_RestoreWindow(nint window);

    [LibraryImport(Lib)]
    public static partial byte SDL_ShowWindowSystemMenu(nint window, int x, int y);

    [LibraryImport(Lib)]
    public static partial byte SDL_SetWindowHitTest(
        nint window, delegate* unmanaged[Cdecl]<nint, SdlPoint*, void*, int> callback, void* data);

    [LibraryImport(Lib)]
    public static partial uint SDL_GetGlobalMouseState(float* x, float* y);

    // SDL_dialog.h. The callback runs on whatever thread SDL finishes the dialog on.
    [LibraryImport(Lib)]
    public static partial void SDL_ShowFileDialogWithProperties(
        int type, delegate* unmanaged[Cdecl]<void*, byte**, int, void> callback, void* userdata, uint properties);

    [LibraryImport(Lib)]
    public static partial uint SDL_CreateProperties();

    [LibraryImport(Lib)]
    public static partial void SDL_DestroyProperties(uint properties);

    [LibraryImport(Lib)]
    public static partial byte SDL_SetStringProperty(uint properties, byte* name, byte* value);

    [LibraryImport(Lib)]
    public static partial byte SDL_SetPointerProperty(uint properties, byte* name, nint value);

    [LibraryImport(Lib)]
    public static partial byte SDL_SetNumberProperty(uint properties, byte* name, long value);

    [LibraryImport(Lib)]
    public static partial byte SDL_SetBooleanProperty(uint properties, byte* name, byte value);

    [LibraryImport(Lib)]
    public static partial uint SDL_GetDisplayForWindow(nint window);

    [LibraryImport(Lib)]
    public static partial SdlDisplayMode* SDL_GetCurrentDisplayMode(uint displayId);

    [LibraryImport(Lib)]
    public static partial byte* SDL_GetDisplayName(uint displayId);

    [LibraryImport(Lib)]
    public static partial ushort SDL_GetModState();

    [LibraryImport(Lib)]
    public static partial uint SDL_GetWindowProperties(nint window);

    [LibraryImport(Lib)]
    public static partial nint SDL_GetPointerProperty(uint properties, byte* name, nint defaultValue);

    [LibraryImport(Lib)]
    public static partial long SDL_GetNumberProperty(uint properties, byte* name, long defaultValue);

    [LibraryImport(Lib)]
    public static partial nint SDL_Metal_CreateView(nint window);

    [LibraryImport(Lib)]
    public static partial void SDL_Metal_DestroyView(nint view);

    [LibraryImport(Lib)]
    public static partial nint SDL_Metal_GetLayer(nint view);

    [LibraryImport(Lib)]
    public static partial byte SDL_PollEvent(SdlEvent* sdlEvent);

    [LibraryImport(Lib)]
    public static partial byte SDL_PushEvent(SdlEvent* sdlEvent);

    [LibraryImport(Lib)]
    public static partial uint SDL_RegisterEvents(int count);

    [LibraryImport(Lib)]
    public static partial byte SDL_WaitEventTimeout(SdlEvent* sdlEvent, int timeoutMs);

    [LibraryImport(Lib)]
    public static partial nint SDL_CreateSystemCursor(int id);

    [LibraryImport(Lib)]
    public static partial byte SDL_SetCursor(nint cursor);

    [LibraryImport(Lib)]
    public static partial void SDL_DestroyCursor(nint cursor);

    [LibraryImport(Lib)]
    public static partial byte SDL_StartTextInput(nint window);

    [LibraryImport(Lib)]
    public static partial byte SDL_StopTextInput(nint window);

    [LibraryImport(Lib)]
    public static partial byte SDL_SetTextInputArea(nint window, SdlRect* rect, int cursor);

    [LibraryImport(Lib)]
    public static partial byte SDL_SetClipboardText(byte* text);

    [LibraryImport(Lib)]
    public static partial byte* SDL_GetClipboardText();

    [LibraryImport(Lib)]
    public static partial byte SDL_SetPrimarySelectionText(byte* text);

    [LibraryImport(Lib)]
    public static partial byte* SDL_GetPrimarySelectionText();

    [LibraryImport(Lib)]
    public static partial byte SDL_OpenURL(byte* url);

    [LibraryImport(Lib)]
    public static partial byte SDL_SetClipboardData(delegate* unmanaged[Cdecl]<void*, byte*, nuint*, void*> callback,
        delegate* unmanaged[Cdecl]<void*, void> cleanup, void* userdata, byte** mimeTypes, nuint count);

    [LibraryImport(Lib)]
    public static partial void* SDL_GetClipboardData(byte* mimeType, nuint* size);

    [LibraryImport(Lib)]
    public static partial byte SDL_HasClipboardData(byte* mimeType);

    [LibraryImport(Lib)]
    public static partial void SDL_free(void* memory);

    [LibraryImport(Lib)]
    public static partial nint SDL_IOFromConstMem(void* mem, nuint size);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool SDL_CloseIO(nint context);

    [LibraryImport(Lib)]
    public static partial SdlSurface* SDL_ConvertSurface(SdlSurface* surface, uint format);

    [LibraryImport(Lib)]
    public static partial void SDL_DestroySurface(SdlSurface* surface);

    [LibraryImport(Lib)]
    public static partial SdlSurface* SDL_CreateSurfaceFrom(
        int width, int height, uint format, void* pixels, int pitch);

    [LibraryImport(Lib)]
    public static partial byte SDL_SetWindowIcon(nint window, SdlSurface* icon);

    [LibraryImport(Lib)]
    public static partial byte SDL_SetAppMetadataProperty(byte* name, byte* value);

    [LibraryImport(Lib)]
    public static partial byte* SDL_GetAppMetadataProperty(byte* name);

    public static string GetError() => Marshal.PtrToStringUTF8((nint)SDL_GetError()) ?? "unknown SDL error";
}
