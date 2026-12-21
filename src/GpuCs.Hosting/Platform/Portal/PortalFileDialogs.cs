using System.Text;
using GpuCs.DesktopBus;

namespace GpuCs.Platform.Portal;

/// <summary>
/// File dialogs from the desktop's xdg-desktop-portal (<c>org.freedesktop.portal.FileChooser</c>), as a sandboxed app
/// gets them: the desktop's own dialog, over the window the parent handle names. The call and the wait for its answer
/// (the request's <c>Response</c> signal) are on a thread of their own, on a connection of their own.
/// </summary>
/// <param name="parentWindow">
/// The window as the portal names it ("wayland:" and an xdg-foreign handle, or "" for none), asked for on the app's
/// thread as each dialog is shown.
/// </param>
/// <param name="busAddress">The session bus's by default; a test gives a bus of its own.</param>
public sealed class PortalFileDialogs(Func<string> parentWindow, string? busAddress = null) : IFileDialogHost
{
    private const string PortalName = "org.freedesktop.portal.Desktop";
    private const string PortalPath = "/org/freedesktop/portal/desktop";
    private const string FileChooser = "org.freedesktop.portal.FileChooser";
    private const string RequestInterface = "org.freedesktop.portal.Request";
    private const int CallTimeoutMs = 5000;
    private const uint Picked = 0, Cancelled = 1;

    private static int s_requests;

    /// <inheritdoc/>
    public void Show(FileDialog dialog, int id, Action<FileDialogResult> done)
    {
        string parent = parentWindow();
        string token = $"gpucs{Environment.ProcessId}_{Interlocked.Increment(ref s_requests)}";
        new Thread(() => done(Ask(dialog, id, parent, token)))
        {
            IsBackground = true,
            Name = "gpu-cs file dialog",
        }.Start();
    }

    private FileDialogResult Ask(FileDialog dialog, int id, string parent, string token)
    {
        string? address = busAddress ?? DBusConnection.SessionAddress;
        if (address == null)
        {
            return Failed(id, "no session bus for the file dialog portal");
        }

        try
        {
            using DBusConnection? bus = DBusConnection.Open(address, out string? problem);
            if (bus == null)
            {
                return Failed(id, $"no session bus for the file dialog portal ({problem})");
            }

            // Listened for before the call, so an answer that comes at once isn't missed.
            if (!bus.AddMatch($"type='signal',interface='{RequestInterface}',member='Response'"))
            {
                return Failed(id, "the session bus refused to pass on the portal's answer");
            }

            string expected = RequestPath(bus.UniqueName, token);
            DBusMessage? reply = bus.Call(Call(dialog, parent, token), CallTimeoutMs, out string? error);
            if (reply == null)
            {
                return Failed(id, $"no file dialog portal (xdg-desktop-portal): {error}");
            }

            var reader = new DBusReader();
            reader.Begin(reply);
            string handle = reader.String(); // the request's path; an old portal's may not be the one expected

            // What came in with the reply is looked at before waiting: the answer may already be among it.
            while (bus.IsConnected)
            {
                while (bus.TryTake(out DBusMessage message))
                {
                    bool answer = message.Kind == DBusMessageKind.Signal && message.Interface == RequestInterface
                        && message.Member == "Response" && (message.Path == handle || message.Path == expected);
                    if (answer)
                    {
                        return Answer(message, id, dialog.Filters);
                    }
                }

                bus.Wait(-1);
                bus.ReadAvailable();
            }

            return Failed(id, "the session bus closed before the file dialog answered");
        }
        catch (Exception error) when (error is ArgumentException or InvalidDataException or IOException)
        {
            return Failed(id, "file dialog portal: " + error.Message);
        }
    }

    private static FileDialogResult Failed(int id, string error) => new(id, [], -1, error);

    /// <summary>
    /// The path the portal makes the request at: its own under /org/freedesktop/portal/desktop/request, by the
    /// caller's unique name (":1.42" as "1_42") and the token it gave.
    /// </summary>
    internal static string RequestPath(string uniqueName, string token) =>
        $"{PortalPath}/request/{uniqueName.TrimStart(':').Replace('.', '_')}/{token}";

    /// <summary>
    /// The FileChooser call for <paramref name="dialog"/>: OpenFile (files, or folders) or SaveFile, with the parent
    /// window, the title and the options a{sv}: the token, modal, multiple, directory, the filters as globs, and
    /// where it starts.
    /// </summary>
    internal static DBusMessage Call(FileDialog dialog, string parent, string token)
    {
        bool save = dialog.Kind == FileDialogKind.Save;
        DBusMessage call = DBusMessage.MethodCall(PortalName, PortalPath, FileChooser, save ? "SaveFile" : "OpenFile");
        var writer = new DBusWriter();
        writer.Begin(call);
        writer.String(parent);
        writer.String(dialog.Title ?? DefaultTitle(dialog.Kind));
        writer.Open(DBusType.Array, "{sv}");
        Option(writer, "handle_token");
        writer.VariantString(token);
        writer.Close();
        Option(writer, "modal");
        writer.VariantBool(true);
        writer.Close();
        if (!save)
        {
            Option(writer, "multiple");
            writer.VariantBool(dialog.AllowMany);
            writer.Close();
            Option(writer, "directory");
            writer.VariantBool(dialog.Kind == FileDialogKind.Folder);
            writer.Close();
        }

        if (dialog.Kind != FileDialogKind.Folder && dialog.Filters.Length > 0)
        {
            Option(writer, "filters");
            writer.Open(DBusType.Variant, "a(sa(us))");
            writer.Open(DBusType.Array, "(sa(us))");
            foreach (FileFilter filter in dialog.Filters)
            {
                Filter(writer, filter);
            }

            writer.Close();
            writer.Close();
            writer.Close();
        }

        StartIn(writer, dialog);
        writer.Close();
        return call;
    }

    private static string DefaultTitle(FileDialogKind kind) => kind switch
    {
        FileDialogKind.Save => "Save",
        FileDialogKind.Folder => "Choose a folder",
        _ => "Open",
    };

    // A dictionary entry opened with its key: the caller writes the variant and closes it.
    private static void Option(DBusWriter writer, string key)
    {
        writer.Open(DBusType.DictEntry);
        writer.String(key);
    }

    // (sa(us)): the filter's name and its patterns as globs (kind 0), "png;jpg" as *.png and *.jpg.
    private static void Filter(DBusWriter writer, FileFilter filter)
    {
        const uint Glob = 0;
        writer.Open(DBusType.Struct);
        writer.String(filter.Name);
        writer.Open(DBusType.Array, "(us)");
        foreach (string pattern in filter.Pattern.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            string extension = pattern.Trim().TrimStart('*', '.');
            writer.Open(DBusType.Struct);
            writer.UInt32(Glob);
            writer.String(extension.Length == 0 ? "*" : "*." + extension);
            writer.Close();
        }

        writer.Close();
        writer.Close();
    }

    // Where the dialog starts: current_folder (a folder, as bytes ending in 0), and for Save a file's name in it
    // (current_name) when the location names a file.
    private static void StartIn(DBusWriter writer, FileDialog dialog)
    {
        string? location = dialog.Location;
        if (string.IsNullOrEmpty(location))
        {
            return;
        }

        string folder = location;
        string? name = null;
        if (dialog.Kind == FileDialogKind.Save && !Directory.Exists(location))
        {
            folder = Path.GetDirectoryName(location) ?? "";
            name = Path.GetFileName(location);
        }

        if (folder.Length > 0)
        {
            Option(writer, "current_folder");
            writer.Open(DBusType.Variant, "ay");
            writer.Open(DBusType.Array, "y");
            foreach (byte part in Encoding.UTF8.GetBytes(folder))
            {
                writer.Byte(part);
            }

            writer.Byte(0);
            writer.Close();
            writer.Close();
            writer.Close();
        }

        if (!string.IsNullOrEmpty(name))
        {
            Option(writer, "current_name");
            writer.VariantString(name);
            writer.Close();
        }
    }

    /// <summary>
    /// What the request's Response (u response, a{sv} results) says: the files picked (results' uris, file: URIs as
    /// paths) and the filter that was chosen (current_filter, by its name), or that it was cancelled.
    /// </summary>
    internal static FileDialogResult Answer(DBusMessage response, int id, FileFilter[] filters)
    {
        var reader = new DBusReader();
        reader.Begin(response);
        uint code = reader.UInt32();
        if (code == Cancelled)
        {
            return new FileDialogResult(id, [], -1, null);
        }

        if (code != Picked)
        {
            return Failed(id, "the file dialog portal ended the request");
        }

        var paths = new List<string>();
        int filter = -1;
        reader.Enter(); // a{sv}
        while (reader.Type != DBusType.Invalid)
        {
            reader.Enter(); // {sv}
            string key = reader.String();
            reader.Enter(); // v
            if (key == "uris")
            {
                reader.Enter(); // as
                while (reader.Type != DBusType.Invalid)
                {
                    paths.Add(LocalPath(reader.String()));
                }

                reader.Leave();
            }
            else if (key == "current_filter")
            {
                reader.Enter(); // (sa(us))
                string name = reader.String();
                filter = Array.FindIndex(filters, candidate => candidate.Name == name);
                reader.Leave();
            }

            reader.Leave();
            reader.Leave();
        }

        reader.Leave();
        return new FileDialogResult(id, [.. paths], filter, null);
    }

    private static string LocalPath(string uri) =>
        Uri.TryCreate(uri, UriKind.Absolute, out Uri? parsed) && parsed.IsFile ? parsed.LocalPath : uri;
}
