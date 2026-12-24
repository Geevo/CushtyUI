using System.Runtime.InteropServices;

namespace CushtyUI.Platform.Linux;

// Downloads: each the page begins is the app's to place (WebAsks.Downloads), goes to the downloads folder
// (Settings.Downloads) or is cancelled, its progress told to the app as it comes.
internal sealed unsafe partial class LinuxWebView
{
    // The toolkit's thread only: the view's web context, or its network session in 6.0, where downloads are heard
    // and certificates trusted; the handler to stop hearing them when the view goes.
    private nint _session;
    private ulong _downloadHandler;

    private void HearDownloads()
    {
        string function = WebKitGtk.GtkVersion == 4
            ? "webkit_web_view_get_network_session"
            : "webkit_web_view_get_context";
        _session = ((delegate* unmanaged<nint, nint>)WebKitGtk.Export(WebKitGtk.WebKit, function))(_view);
        _downloadHandler = Connect(_session, "download-started",
            (nint)(delegate* unmanaged<nint, nint, nint, void>)&DownloadStarted);
    }

    private void StopHearingDownloads()
    {
        if (_downloadHandler != 0)
        {
            var disconnect = (delegate* unmanaged<nint, ulong, void>)WebKitGtk.Export(
                WebKitGtk.GObject, "g_signal_handler_disconnect");
            disconnect(_session, _downloadHandler);
            _downloadHandler = 0;
        }
    }

    // A page's response the engine can't show (a zip, a program) is downloaded, as an attachment is.
    private static int DownloadUnshown(nint decision)
    {
        nint webkit = WebKitGtk.WebKit;
        if (((delegate* unmanaged<nint, int>)WebKitGtk.Export(
            webkit, "webkit_response_policy_decision_is_mime_type_supported"))(decision) != 0)
        {
            return 0; // the engine's own say
        }

        ((delegate* unmanaged<nint, void>)WebKitGtk.Export(webkit, "webkit_policy_decision_download"))(decision);
        return 1;
    }

    // Heard for every view of the context: this view's downloads are taken, those of others left to them.
    [UnmanagedCallersOnly]
    private static void DownloadStarted(nint source, nint download, nint self)
    {
        nint webkit = WebKitGtk.WebKit;
        nint view = ((delegate* unmanaged<nint, nint>)WebKitGtk.Export(webkit, "webkit_download_get_web_view"))(
            download);
        if (Of(self) is not { } page || view != page._view || view == 0)
        {
            return;
        }

        bool asks = (page._settings.Asks & WebAsks.Downloads) != 0;
        if (!page._settings.Downloads && !asks)
        {
            ((delegate* unmanaged<nint, void>)WebKitGtk.Export(webkit, "webkit_download_cancel"))(download);
            return;
        }

        _ = new LinuxDownload(page, download, asks);
    }

    // The folder downloads go to: the person's downloads folder, as the desktop names it.
    private static string DownloadsFolder()
    {
        const int DownloadsDirectory = 2; // G_USER_DIRECTORY_DOWNLOAD
        nint folder = ((delegate* unmanaged<int, nint>)WebKitGtk.Export(WebKitGtk.GObject, "g_get_user_special_dir"))(
            DownloadsDirectory);
        string? named = Marshal.PtrToStringUTF8(folder);
        return string.IsNullOrEmpty(named)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads")
            : named;
    }

    // Where a file named as the site suggests goes in a folder: its name, or "name (2).ext" past one there.
    internal static string FreePath(string folder, string suggested)
    {
        string name = Path.GetFileName(suggested.Replace('\\', '/'));
        if (name.Length == 0 || name is "." or "..")
        {
            name = "download";
        }

        string path = Path.Combine(folder, name);
        string stem = Path.GetFileNameWithoutExtension(name), extension = Path.GetExtension(name);
        for (int copy = 2; File.Exists(path) || Directory.Exists(path); copy++)
        {
            path = Path.Combine(folder, $"{stem} ({copy}){extension}");
        }

        return path;
    }

    // One download, held from its start till it ends, its signals' data a handle to this.
    private sealed class LinuxDownload
    {
        private readonly LinuxWebView _page;
        private readonly nint _download, _handle;
        private readonly bool _asks;
        private WebDownload? _shown; // the app's, on its thread
        private long _received, _size = -1;
        private string? _error;
        private bool _failed, _cancelled, _done;
        private bool _told; // the app's thread: the end told
        private int _telling;

        public LinuxDownload(LinuxWebView page, nint download, bool asks)
        {
            _page = page;
            _download = download;
            _asks = asks;
            _handle = (nint)GCHandle.Alloc(this);
            ((delegate* unmanaged<nint, nint>)WebKitGtk.Export(WebKitGtk.GObject, "g_object_ref"))(download);
            Hear("decide-destination", (nint)(delegate* unmanaged<nint, nint, nint, int>)&DecideDestination);
            Hear("received-data", (nint)(delegate* unmanaged<nint, ulong, nint, void>)&Received);
            Hear("failed", (nint)(delegate* unmanaged<nint, nint, nint, void>)&Failed);
            Hear("finished", (nint)(delegate* unmanaged<nint, nint, void>)&Finished);
        }

        private void Hear(string signal, nint handler)
        {
            var connect = (delegate* unmanaged<nint, byte*, nint, nint, nint, int, ulong>)
                WebKitGtk.Export(WebKitGtk.GObject, "g_signal_connect_data");
            fixed (byte* name = Utf8(signal))
            {
                connect(_download, name, handler, _handle, 0, 0);
            }
        }

        private static LinuxDownload? Of(nint handle) => GCHandle.FromIntPtr(handle).Target as LinuxDownload;

        [UnmanagedCallersOnly]
        private static int DecideDestination(nint download, nint suggested, nint handle)
        {
            if (Of(handle) is not { } held)
            {
                return 0;
            }

            nint webkit = WebKitGtk.WebKit;
            string name = Marshal.PtrToStringUTF8(suggested) ?? "";
            nint request = ((delegate* unmanaged<nint, nint>)WebKitGtk.Export(webkit, "webkit_download_get_request"))(
                download);
            string address = Text(webkit, "webkit_uri_request_get_uri", request);
            nint response = ((delegate* unmanaged<nint, nint>)WebKitGtk.Export(
                webkit, "webkit_download_get_response"))(download);
            string? mime = null;
            if (response != 0)
            {
                mime = Marshal.PtrToStringUTF8(((delegate* unmanaged<nint, nint>)WebKitGtk.Export(
                    webkit, "webkit_uri_response_get_mime_type"))(response));
                ulong length = ((delegate* unmanaged<nint, ulong>)WebKitGtk.Export(
                    webkit, "webkit_uri_response_get_content_length"))(response);
                held._size = length > 0 ? (long)length : -1;
            }

            string path = FreePath(DownloadsFolder(), name);
            if (!held._asks)
            {
                held.SaveTo(path);
            }

            long? size = held._size >= 0 ? held._size : null;
            held._page.OnApp(_ => held.Show(address, Path.GetFileName(path), mime, size, path));
            return 1; // placed, or to be once the app says where
        }

        // The app's view of it, made on its thread.
        private void Show(string address, string name, string? mime, long? size, string path)
        {
            var shown = new WebDownload(address, name, mime, size, path)
            {
                Status = _asks ? WebDownloadStatus.Asking : WebDownloadStatus.Running,
                Cancelling = _ => WebKitGtk.Invoke(Cancel),
            };
            if (_asks)
            {
                shown.Answer = (_, chosen) => WebKitGtk.Invoke(() =>
                {
                    if (chosen == null)
                    {
                        Cancel();
                    }
                    else
                    {
                        SaveTo(chosen);
                    }
                });
            }

            _shown = shown;
            _page._events.DownloadStarted(shown);
        }

        private void SaveTo(string path)
        {
            // 6.0 takes the path; 4.1 and 4.0 a file: URI.
            string destination = WebKitGtk.GtkVersion == 4 ? path : new Uri(path).AbsoluteUri;
            fixed (byte* text = Utf8(destination))
            {
                ((delegate* unmanaged<nint, byte*, void>)WebKitGtk.Export(
                    WebKitGtk.WebKit, "webkit_download_set_destination"))(_download, text);
            }
        }

        private void Cancel()
        {
            if (!_done && !_cancelled)
            {
                _cancelled = true;
                ((delegate* unmanaged<nint, void>)WebKitGtk.Export(WebKitGtk.WebKit, "webkit_download_cancel"))(
                    _download);
            }
        }

        [UnmanagedCallersOnly]
        private static void Received(nint download, ulong length, nint handle)
        {
            if (Of(handle) is not { } held)
            {
                return;
            }

            held._received = (long)((delegate* unmanaged<nint, ulong>)WebKitGtk.Export(
                WebKitGtk.WebKit, "webkit_download_get_received_data_length"))(download);
            if (Interlocked.Exchange(ref held._telling, 1) == 0)
            {
                held._page.OnApp(_ => held.Tell(WebDownloadStatus.Running)); // one on its way at a time
            }
        }

        [UnmanagedCallersOnly]
        private static void Failed(nint download, nint error, nint handle)
        {
            const int CancelledByUser = 401, Destination = 402;
            if (Of(handle) is not { } held)
            {
                return;
            }

            int code = error != 0 ? *(int*)(error + 4) : 0; // a GError: its domain, code and message
            held._failed = true;
            held._error = code switch
            {
                CancelledByUser => null,
                Destination => "The file couldn't be saved.",
                _ => "The connection was lost.",
            };
            held._cancelled |= code == CancelledByUser;
        }

        // The end, after failed if it failed: told, and the download let go.
        [UnmanagedCallersOnly]
        private static void Finished(nint download, nint handle)
        {
            if (Of(handle) is not { } held)
            {
                return;
            }

            WebDownloadStatus status = (held._failed, held._cancelled) switch
            {
                (_, true) => WebDownloadStatus.Cancelled,
                (true, false) => WebDownloadStatus.Failed,
                _ => WebDownloadStatus.Done,
            };
            held._done = true;
            held._page.OnApp(_ => held.Tell(status));
            var disconnect = (delegate* unmanaged<nint, int, uint, uint, nint, nint, nint, uint>)WebKitGtk.Export(
                WebKitGtk.GObject, "g_signal_handlers_disconnect_matched");
            const int ByData = 16; // G_SIGNAL_MATCH_DATA
            disconnect(download, ByData, 0, 0, 0, 0, handle);
            ((delegate* unmanaged<nint, void>)WebKitGtk.Export(WebKitGtk.GObject, "g_object_unref"))(download);
            GCHandle.FromIntPtr(handle).Free();
        }

        // On the app's thread: how far it got, or how it ended.
        private void Tell(WebDownloadStatus status)
        {
            Volatile.Write(ref _telling, 0);
            if (_shown is not { } shown || _told || (status == WebDownloadStatus.Running && shown.Status != status))
            {
                return; // told its end already, or cancelled by the app and its end to come
            }

            shown.Received = Volatile.Read(ref _received);
            shown.Size = _size >= 0 ? _size : shown.Size;
            if (status != WebDownloadStatus.Running)
            {
                _told = true;
                shown.Status = shown.Status == WebDownloadStatus.Cancelled ? shown.Status : status;
                shown.Error = shown.Status == WebDownloadStatus.Failed ? _error : null;
                shown.Cancelling = null;
                shown.Answer = null;
            }

            _page._events.DownloadChanged(shown);
        }
    }
}
