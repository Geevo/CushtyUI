using System.Runtime.InteropServices;

namespace GpuCs.Platform.Win32;

/// <summary>
/// Windows' own open, save and folder dialogs (IFileOpenDialog and IFileSaveDialog), each shown on a thread of its
/// own, a single-threaded apartment, so the app's thread goes on while it's up; the window is its owner, kept from
/// input meanwhile as with any dialog. The answer comes on that thread.
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
internal sealed unsafe partial class Win32FileDialogs(nint owner) : IFileDialogHost
{
    private const uint ApartmentThreaded = 2; // COINIT_APARTMENTTHREADED
    private const uint InProcess = 1; // CLSCTX_INPROC_SERVER
    private const uint FileSystemPath = 0x80058000; // SIGDN_FILESYSPATH
    private const uint OverwritePrompt = 0x2, PickFolders = 0x20, ForceFileSystem = 0x40, AllowMany = 0x200;
    private const int Cancelled = unchecked((int)0x800704C7); // HRESULT_FROM_WIN32(ERROR_CANCELLED)

    // IFileDialog's slots, after IUnknown's three and IModalWindow's Show.
    private const int ShowSlot = 3, SetFileTypesSlot = 4, GetFileTypeIndexSlot = 6, SetOptionsSlot = 9;
    private const int GetOptionsSlot = 10, SetFolderSlot = 12, SetFileNameSlot = 15, SetTitleSlot = 17;
    private const int GetResultSlot = 20, GetResultsSlot = 27;
    private const int GetDisplayNameSlot = 5; // IShellItem
    private const int GetCountSlot = 7, GetItemAtSlot = 8; // IShellItemArray

    private static readonly Guid OpenDialogClass = new("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7");
    private static readonly Guid SaveDialogClass = new("C0B4E2F3-BA21-4773-8DBA-335EC946EB8B");
    private static readonly Guid OpenDialogInterface = new("d57c7288-d4ad-4768-be02-9d969532d960");
    private static readonly Guid SaveDialogInterface = new("84bccd23-5fde-4cdb-aea4-af64b83d78ab");
    private static readonly Guid ShellItemInterface = new("43826d1e-e718-42ee-bc55-a1e261c37bfe");

    private readonly nint _owner = owner;

    [StructLayout(LayoutKind.Sequential)]
    private struct FilterSpec
    {
        public char* Name;
        public char* Pattern;
    }

    public void Show(FileDialog dialog, int id, Action<FileDialogResult> done)
    {
        var thread = new Thread(() => Run(dialog, id, done)) { IsBackground = true, Name = "file dialog" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    private void Run(FileDialog dialog, int id, Action<FileDialogResult> done)
    {
        FileDialogResult result;
        try
        {
            result = ShowModal(dialog, id);
        }
        catch (Exception error)
        {
            result = new FileDialogResult(id, [], -1, error.Message);
        }

        try
        {
            done(result);
        }
        catch (Exception failure)
        {
            Console.Error.WriteLine("[gpu-cs] file dialog callback failed: " + failure);
        }
    }

    private FileDialogResult ShowModal(FileDialog request, int id)
    {
        CoInitializeEx(0, ApartmentThreaded);
        bool save = request.Kind == FileDialogKind.Save;
        Guid classId = save ? SaveDialogClass : OpenDialogClass;
        Guid interfaceId = save ? SaveDialogInterface : OpenDialogInterface;
        nint dialog;
        int status = CoCreateInstance(&classId, 0, InProcess, &interfaceId, &dialog);
        if (status < 0)
        {
            return new FileDialogResult(id, [], -1, $"the file dialog can't be made (0x{status:X8})");
        }

        var strings = new List<GCHandle>();
        try
        {
            Configure(dialog, request, strings);
            status = Call(dialog, ShowSlot, _owner);
            if (status == Cancelled)
            {
                return new FileDialogResult(id, [], -1, null);
            }

            if (status < 0)
            {
                return new FileDialogResult(id, [], -1, $"the file dialog failed (0x{status:X8})");
            }

            uint typeIndex = 0;
            bool hasFilters = request.Kind != FileDialogKind.Folder && request.Filters.Length > 0;
            if (hasFilters)
            {
                var getTypeIndex = (delegate* unmanaged[Stdcall]<nint, uint*, int>)Slot(dialog, GetFileTypeIndexSlot);
                getTypeIndex(dialog, &typeIndex);
            }

            string[] paths = Results(dialog, many: !save && request.AllowMany);
            return new FileDialogResult(id, paths, hasFilters ? (int)typeIndex - 1 : -1, null);
        }
        finally
        {
            Release(dialog);
            foreach (GCHandle pinned in strings)
            {
                pinned.Free();
            }

            CoUninitialize();
        }
    }

    // The dialog's options, title, filters, and the folder or file it starts at.
    private static void Configure(nint dialog, FileDialog request, List<GCHandle> strings)
    {
        uint options = 0;
        ((delegate* unmanaged[Stdcall]<nint, uint*, int>)Slot(dialog, GetOptionsSlot))(dialog, &options);
        options |= ForceFileSystem;
        options |= request.Kind switch
        {
            FileDialogKind.Save => OverwritePrompt,
            FileDialogKind.Folder => PickFolders,
            _ => 0,
        };
        if (request.AllowMany && request.Kind != FileDialogKind.Save)
        {
            options |= AllowMany;
        }

        ((delegate* unmanaged[Stdcall]<nint, uint, int>)Slot(dialog, SetOptionsSlot))(dialog, options);
        if (request.Title != null)
        {
            Call(dialog, SetTitleSlot, Pin(request.Title, strings));
        }

        if (request.Kind != FileDialogKind.Folder && request.Filters.Length > 0)
        {
            FilterSpec[] specs = new FilterSpec[request.Filters.Length];
            for (int i = 0; i < specs.Length; i++)
            {
                FileFilter filter = request.Filters[i];
                specs[i].Name = (char*)Pin(filter.Name, strings);
                specs[i].Pattern = (char*)Pin(Patterns(filter.Pattern), strings);
            }

            fixed (FilterSpec* first = specs)
            {
                ((delegate* unmanaged[Stdcall]<nint, uint, FilterSpec*, int>)Slot(dialog, SetFileTypesSlot))(
                    dialog, (uint)specs.Length, first);
            }
        }

        if (request.Location is { Length: > 0 } location)
        {
            StartAt(dialog, location, request.Kind == FileDialogKind.Save, strings);
        }
    }

    // "png;jpg" as Windows writes it, "*.png;*.jpg"; "*" as every file.
    private static string Patterns(string pattern)
    {
        if (pattern is "*" or "")
        {
            return "*.*";
        }

        const StringSplitOptions Clean = StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries;
        string[] extensions = pattern.Split(';', Clean);
        return string.Join(';', extensions.Select(extension => "*." + extension.TrimStart('*', '.')));
    }

    // A folder to start in; for Save, a path whose folder is that and whose name is the one offered.
    private static void StartAt(nint dialog, string location, bool save, List<GCHandle> strings)
    {
        string folder = location;
        if (save && !Directory.Exists(location))
        {
            folder = Path.GetDirectoryName(location) ?? "";
            Call(dialog, SetFileNameSlot, Pin(Path.GetFileName(location), strings));
        }

        if (folder.Length == 0 || !Directory.Exists(folder))
        {
            return;
        }

        Guid shellItem = ShellItemInterface;
        nint item;
        fixed (char* path = folder)
        {
            if (SHCreateItemFromParsingName(path, 0, &shellItem, &item) < 0)
            {
                return;
            }
        }

        Call(dialog, SetFolderSlot, item);
        Release(item);
    }

    // The chosen paths: every item of the open dialog's results, or the one result.
    private static string[] Results(nint dialog, bool many)
    {
        nint item;
        if (!many)
        {
            if (((delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(dialog, GetResultSlot))(dialog, &item) < 0)
            {
                return [];
            }

            string? path = PathOf(item);
            Release(item);
            return path == null ? [] : [path];
        }

        nint items;
        if (((delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(dialog, GetResultsSlot))(dialog, &items) < 0)
        {
            return [];
        }

        uint count = 0;
        ((delegate* unmanaged[Stdcall]<nint, uint*, int>)Slot(items, GetCountSlot))(items, &count);
        var paths = new List<string>((int)count);
        for (uint i = 0; i < count; i++)
        {
            if (((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)Slot(items, GetItemAtSlot))(items, i, &item) < 0)
            {
                continue;
            }

            if (PathOf(item) is { } path)
            {
                paths.Add(path);
            }

            Release(item);
        }

        Release(items);
        return [.. paths];
    }

    private static string? PathOf(nint item)
    {
        char* name;
        var getName = (delegate* unmanaged[Stdcall]<nint, uint, char**, int>)Slot(item, GetDisplayNameSlot);
        if (getName(item, FileSystemPath, &name) < 0 || name == null)
        {
            return null;
        }

        string path = new(name);
        CoTaskMemFree(name);
        return path;
    }

    private static nint Pin(string text, List<GCHandle> strings)
    {
        GCHandle pinned = GCHandle.Alloc(text, GCHandleType.Pinned);
        strings.Add(pinned);
        return pinned.AddrOfPinnedObject();
    }

    private static nint Slot(nint instance, int slot) => (*(nint**)instance)[slot];

    private static int Call(nint instance, int slot, nint argument) =>
        ((delegate* unmanaged[Stdcall]<nint, nint, int>)Slot(instance, slot))(instance, argument);

    private static void Release(nint instance) =>
        ((delegate* unmanaged[Stdcall]<nint, uint>)Slot(instance, 2))(instance);

    [LibraryImport("ole32.dll")]
    private static partial int CoInitializeEx(nint reserved, uint flags);

    [LibraryImport("ole32.dll")]
    private static partial void CoUninitialize();

    [LibraryImport("ole32.dll")]
    private static partial int CoCreateInstance(Guid* classId, nint outer, uint context, Guid* interfaceId, nint* made);

    [LibraryImport("ole32.dll")]
    private static partial void CoTaskMemFree(void* memory);

    [LibraryImport("shell32.dll")]
    private static partial int SHCreateItemFromParsingName(char* path, nint context, Guid* interfaceId, nint* item);
}
