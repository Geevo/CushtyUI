using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace GpuCs.Platform.Sdl3;

/// <summary>
/// Native file dialogs through SDL3 (the XDG desktop portal on Linux, falling back to zenity; the system
/// dialogs on Windows and macOS). Shown from the main thread; SDL answers on whatever thread it likes.
/// </summary>
public sealed unsafe class SdlFileDialogs : IFileDialogHost
{
    private readonly Sdl3Window _window;

    public SdlFileDialogs(Sdl3Window window) => _window = window;

    private sealed class Request
    {
        public int Id;
        public required Action<FileDialogResult> Done;
        public SdlDialogFileFilter* Filters;
        public int FilterCount;
    }

    public void Show(FileDialog dialog, int id, Action<FileDialogResult> done)
    {
        var request = new Request { Id = id, Done = done };
        FileFilter[] filters = dialog.Kind == FileDialogKind.Folder ? [] : dialog.Filters;
        if (filters.Length > 0)
        {
            // SDL keeps using the filter array until it calls back.
            request.Filters = (SdlDialogFileFilter*)NativeMemory.AllocZeroed((nuint)(filters.Length * sizeof(SdlDialogFileFilter)));
            request.FilterCount = filters.Length;
            for (int i = 0; i < filters.Length; i++)
            {
                request.Filters[i].Name = (byte*)Marshal.StringToCoTaskMemUTF8(filters[i].Name);
                request.Filters[i].Pattern = (byte*)Marshal.StringToCoTaskMemUTF8(filters[i].Pattern);
            }
        }
        GCHandle handle = GCHandle.Alloc(request);
        uint props = Sdl.SDL_CreateProperties();
        fixed (byte* pFilters = "SDL.filedialog.filters"u8, pCount = "SDL.filedialog.nfilters"u8, pWindow = "SDL.filedialog.window"u8,
               pLocation = "SDL.filedialog.location"u8, pMany = "SDL.filedialog.many"u8, pTitle = "SDL.filedialog.title"u8)
        {
            if (request.FilterCount > 0)
            {
                Sdl.SDL_SetPointerProperty(props, pFilters, (nint)request.Filters);
                Sdl.SDL_SetNumberProperty(props, pCount, request.FilterCount);
            }
            Sdl.SDL_SetPointerProperty(props, pWindow, _window.Handle);
            Sdl.SDL_SetBooleanProperty(props, pMany, dialog.AllowMany && dialog.Kind != FileDialogKind.Save ? (byte)1 : (byte)0);
            SetString(props, pLocation, dialog.Location);
            SetString(props, pTitle, dialog.Title);
            int type = dialog.Kind switch { FileDialogKind.Save => 1, FileDialogKind.Folder => 2, _ => 0 };
            Sdl.SDL_ShowFileDialogWithProperties(type, &Answered, (void*)GCHandle.ToIntPtr(handle), props);
        }
        Sdl.SDL_DestroyProperties(props);
    }

    private static void SetString(uint props, byte* name, string? value)
    {
        if (value == null) return;
        nint utf8 = Marshal.StringToCoTaskMemUTF8(value);
        Sdl.SDL_SetStringProperty(props, name, (byte*)utf8); // copied
        Marshal.FreeCoTaskMem(utf8);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void Answered(void* userdata, byte** files, int filter)
    {
        GCHandle handle = GCHandle.FromIntPtr((nint)userdata);
        var request = (Request)handle.Target!;
        handle.Free();
        string[] paths = [];
        string? error = null;
        if (files == null) error = Marshal.PtrToStringUTF8((nint)Sdl.SDL_GetError()) is { Length: > 0 } e ? e : "the file dialog failed";
        else
        {
            int n = 0;
            while (files[n] != null) n++;
            paths = new string[n];
            for (int i = 0; i < n; i++) paths[i] = Marshal.PtrToStringUTF8((nint)files[i]) ?? "";
        }
        for (int i = 0; i < request.FilterCount; i++)
        {
            Marshal.FreeCoTaskMem((nint)request.Filters[i].Name);
            Marshal.FreeCoTaskMem((nint)request.Filters[i].Pattern);
        }
        if (request.Filters != null) NativeMemory.Free(request.Filters);
        try { request.Done(new FileDialogResult(request.Id, paths, filter, error)); }
        catch (Exception ex) { Console.Error.WriteLine("[gpu-cs] file dialog callback failed: " + ex); }
    }
}
