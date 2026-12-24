using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace CushtyUI.Platform.Sdl3;

/// <summary>
/// Native file dialogs through SDL3 (the XDG desktop portal on Linux, falling back to zenity; the system
/// dialogs on Windows and macOS). Shown from the main thread; SDL answers on whatever thread it likes.
/// </summary>
internal sealed unsafe class SdlFileDialogs(Sdl3Window window) : IFileDialogHost
{
    private readonly Sdl3Window _window = window;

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
            nuint filterBytes = (nuint)(filters.Length * sizeof(SdlDialogFileFilter));
            request.Filters = (SdlDialogFileFilter*)NativeMemory.AllocZeroed(filterBytes);
            request.FilterCount = filters.Length;
            for (int i = 0; i < filters.Length; i++)
            {
                request.Filters[i].Name = (byte*)Marshal.StringToCoTaskMemUTF8(filters[i].Name);
                request.Filters[i].Pattern = (byte*)Marshal.StringToCoTaskMemUTF8(filters[i].Pattern);
            }
        }

        var handle = GCHandle.Alloc(request);
        uint properties = Sdl.SDL_CreateProperties();
        fixed (byte* filtersKey = "SDL.filedialog.filters"u8,
               countKey = "SDL.filedialog.nfilters"u8,
               windowKey = "SDL.filedialog.window"u8,
               locationKey = "SDL.filedialog.location"u8,
               manyKey = "SDL.filedialog.many"u8,
               titleKey = "SDL.filedialog.title"u8)
        {
            if (request.FilterCount > 0)
            {
                Sdl.SDL_SetPointerProperty(properties, filtersKey, (nint)request.Filters);
                Sdl.SDL_SetNumberProperty(properties, countKey, request.FilterCount);
            }

            Sdl.SDL_SetPointerProperty(properties, windowKey, _window.Handle);
            bool many = dialog.AllowMany && dialog.Kind != FileDialogKind.Save;
            Sdl.SDL_SetBooleanProperty(properties, manyKey, many ? (byte)1 : (byte)0);
            string? name = dialog.Kind == FileDialogKind.Save ? dialog.FileName : null;
            string? start = name == null ? dialog.Location : Path.Combine(dialog.Location ?? "", name);
            SetString(properties, locationKey, start);
            SetString(properties, titleKey, dialog.Title);
            int type = dialog.Kind switch
            {
                FileDialogKind.Save => 1,
                FileDialogKind.Folder => 2,
                _ => 0
            };
            Sdl.SDL_ShowFileDialogWithProperties(type, &Answered, (void*)GCHandle.ToIntPtr(handle), properties);
        }

        Sdl.SDL_DestroyProperties(properties);
    }

    private static void SetString(uint properties, byte* name, string? value)
    {
        if (value == null)
        {
            return;
        }

        nint utf8 = Marshal.StringToCoTaskMemUTF8(value);
        Sdl.SDL_SetStringProperty(properties, name, (byte*)utf8); // copied
        Marshal.FreeCoTaskMem(utf8);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void Answered(void* userdata, byte** files, int filter)
    {
        var handle = GCHandle.FromIntPtr((nint)userdata);
        var request = (Request)handle.Target!;
        handle.Free();
        string[] paths = [];
        string? error = null;
        if (files == null)
        {
            string? message = Marshal.PtrToStringUTF8((nint)Sdl.SDL_GetError());
            error = message is { Length: > 0 } ? message : "the file dialog failed";
        }
        else
        {
            int count = 0;
            while (files[count] != null)
            {
                count++;
            }

            paths = new string[count];
            for (int i = 0; i < count; i++)
            {
                paths[i] = Marshal.PtrToStringUTF8((nint)files[i]) ?? "";
            }
        }

        for (int i = 0; i < request.FilterCount; i++)
        {
            Marshal.FreeCoTaskMem((nint)request.Filters[i].Name);
            Marshal.FreeCoTaskMem((nint)request.Filters[i].Pattern);
        }

        if (request.Filters != null)
        {
            NativeMemory.Free(request.Filters);
        }

        try
        {
            request.Done(new FileDialogResult(request.Id, paths, filter, error));
        }
        catch (Exception failure)
        {
            Console.Error.WriteLine("[cushtyui] file dialog callback failed: " + failure);
        }
    }
}
