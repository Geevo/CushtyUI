namespace GpuCs.Platform.Cocoa;

/// <summary>
/// The Mac's open, save and folder panels (NSOpenPanel and NSSavePanel), run on the main thread as AppKit asks, from
/// its next wait rather than inside the call that asked, so the app's call returns at once; the window's events wait
/// while it is up, and the answer comes back on the main thread.
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("macos")]
internal sealed class CocoaFileDialogs(nint owner) : IFileDialogHost
{
    private readonly nint _owner = owner;

    public void Show(FileDialog dialog, int id, Action<FileDialogResult> done) =>
        CocoaApp.RunSoon(() => Run(dialog, id, done));

    private void Run(FileDialog dialog, int id, Action<FileDialogResult> done)
    {
        FileDialogResult result;
        try
        {
            result = RunModal(dialog, id);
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

    private FileDialogResult RunModal(FileDialog request, int id)
    {
        nint pool = Objc.PoolPush();
        try
        {
            bool save = request.Kind == FileDialogKind.Save;
            nint panel = save
                ? Objc.Send(Objc.Class("NSSavePanel"), Objc.Sel("savePanel"))
                : Objc.Send(Objc.Class("NSOpenPanel"), Objc.Sel("openPanel"));
            if (!save)
            {
                bool folders = request.Kind == FileDialogKind.Folder;
                Objc.Call(panel, Objc.Sel("setCanChooseFiles:"), folders ? 0 : 1);
                Objc.Call(panel, Objc.Sel("setCanChooseDirectories:"), folders ? 1 : 0);
                Objc.Call(panel, Objc.Sel("setAllowsMultipleSelection:"), request.AllowMany ? 1 : 0);
            }

            if (request.Title is { Length: > 0 } title)
            {
                Objc.Call(panel, Objc.Sel("setMessage:"), Objc.String(title));
            }

            SetLocation(panel, request.Location, save);
            SetFilters(panel, request.Filters);
            Objc.Call(_owner, Objc.Sel("makeKeyAndOrderFront:"), 0);
            const nint Ok = 1; // NSModalResponseOK
            if (Objc.Send(panel, Objc.Sel("runModal")) != Ok)
            {
                return new FileDialogResult(id, [], -1, null);
            }

            nint path = Objc.Sel("path");
            if (save)
            {
                nint url = Objc.Send(panel, Objc.Sel("URL"));
                return new FileDialogResult(id, url == 0 ? [] : [Objc.Text(Objc.Send(url, path))], -1, null);
            }

            nint urls = Objc.Send(panel, Objc.Sel("URLs"));
            nint count = Objc.Send(urls, Sels.Count);
            string[] paths = new string[count];
            for (nint i = 0; i < count; i++)
            {
                paths[i] = Objc.Text(Objc.Send(Objc.Send(urls, Sels.ObjectAtIndex, i), path));
            }

            return new FileDialogResult(id, paths, -1, null);
        }
        finally
        {
            Objc.PoolPop(pool);
        }
    }

    // A folder to start in; for Save, a path's file name is the name offered.
    private static void SetLocation(nint panel, string? location, bool save)
    {
        if (location is not { Length: > 0 })
        {
            return;
        }

        string folder = location;
        if (save && !Directory.Exists(location))
        {
            folder = Path.GetDirectoryName(location) ?? "";
            Objc.Call(panel, Objc.Sel("setNameFieldStringValue:"), Objc.String(Path.GetFileName(location)));
        }

        if (folder.Length > 0)
        {
            nint url = Objc.Send(Objc.Class("NSURL"), Objc.Sel("fileURLWithPath:"), Objc.String(folder));
            Objc.Call(panel, Objc.Sel("setDirectoryURL:"), url);
        }
    }

    // Every filter's extensions together: the panel offers the files any of them takes.
    private static unsafe void SetFilters(nint panel, FileFilter[] filters)
    {
        var extensions = new List<string>();
        foreach (FileFilter filter in filters)
        {
            foreach (string pattern in filter.Pattern.Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                if (pattern == "*")
                {
                    return; // every file
                }

                extensions.Add(pattern.TrimStart('*', '.'));
            }
        }

        if (extensions.Count == 0)
        {
            return;
        }

        nint[] strings = new nint[extensions.Count];
        for (int i = 0; i < strings.Length; i++)
        {
            strings[i] = Objc.String(extensions[i]);
        }

        fixed (nint* first = strings)
        {
            nint list = Objc.Send(Objc.Class("NSArray"), Sels.ArrayWithObjects, (nint)first, strings.Length);
            Objc.Call(panel, Objc.Sel("setAllowedFileTypes:"), list);
        }
    }
}
