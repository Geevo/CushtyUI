using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using CushtyUI.Platform.Wayland;
using CushtyUI.Platform.X11;

namespace CushtyUI.Platform.Linux;

// What the view keeps and makes: a PDF of the page, its icon, the session's cookies and data, and its content
// process ending. The engine answers each later, on its thread, and the app hears it on its own.
internal sealed unsafe partial class LinuxWebView
{
    private void HearData()
    {
        Connect(_view, "notify::favicon", (nint)(delegate* unmanaged<nint, nint, nint, void>)&FaviconChanged);
        Connect(_view, "web-process-terminated", (nint)(delegate* unmanaged<nint, int, nint, void>)&ProcessEnded);
    }

    // The session's icons kept, so the view has its page's: under the data folder in 4.1 and 4.0.
    private static void KeepFavicons(nint session, string data)
    {
        nint webkit = WebKitGtk.WebKit;
        if (WebKitGtk.GtkVersion == 4)
        {
            ((delegate* unmanaged<nint, int, void>)WebKitGtk.Export(
                webkit, "webkit_website_data_manager_set_favicons_enabled"))(DataManager(session), 1);
            return;
        }

        fixed (byte* folder = Utf8(Path.Combine(data, "icondatabase")))
        {
            ((delegate* unmanaged<nint, byte*, void>)WebKitGtk.Export(
                webkit, "webkit_web_context_set_favicon_database_directory"))(session, folder);
        }
    }

    private static nint DataManager(nint session)
    {
        string function = WebKitGtk.GtkVersion == 4
            ? "webkit_network_session_get_website_data_manager"
            : "webkit_web_context_get_website_data_manager";
        return ((delegate* unmanaged<nint, nint>)WebKitGtk.Export(WebKitGtk.WebKit, function))(session);
    }

    // ---- Async calls ---------------------------------------------------------

    // A GIO call's callback: what to do with its result, on the toolkit's thread.
    private static nint Then(Action<nint, nint> done) => (nint)GCHandle.Alloc(done);

    private static nint ThenCallback => (nint)(delegate* unmanaged<nint, nint, nint, void>)&Done;

    [UnmanagedCallersOnly]
    private static void Done(nint source, nint result, nint data)
    {
        var held = GCHandle.FromIntPtr(data);
        var done = (Action<nint, nint>)held.Target!;
        held.Free();
        done(source, result);
    }

    // A GError's message, the error freed; null for none.
    private static string? TakeError(nint error)
    {
        if (error == 0)
        {
            return null;
        }

        string message = Marshal.PtrToStringUTF8(*(nint*)(error + 8)) ?? "";
        ((delegate* unmanaged<nint, void>)WebKitGtk.Export(WebKitGtk.GObject, "g_error_free"))(error);
        return message;
    }

    // ---- The page as a PDF, and printed ---------------------------------------

    private static int s_prints;

    public void SaveAsPdf(string path)
    {
        string full = Path.GetFullPath(path);
        ToPdf(full, saved => OnApp(app => app._events.PdfSaved(full, saved)));
    }

    // The page as a PDF handed to the desktop's print portal, whose dialog asks where and how. The dialog is asked
    // for at once and the PDF made while it's open, in the user's runtime folder, which only they can read; the file
    // goes once both are done.
    public void Print()
    {
        string parent = _window switch
        {
            WaylandWindow wayland => wayland.PortalParent(),
            X11Window x11 => x11.PortalParent(),
            _ => "",
        };
        string title = _title.Length > 0 ? _title : "Web page";
        string folder = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR") is { Length: > 0 } runtime
            ? runtime
            : Path.GetTempPath();
        int print = Interlocked.Increment(ref s_prints);
        string path = Path.Combine(folder, $"CushtyUI print {Environment.ProcessId}-{print}.pdf");
        var made = new PdfMade();
        ToPdf(path, made.Done);
        new Thread(() =>
        {
            PrintPortal.Outcome outcome = PrintPortal.Print(parent, title, () => made.Wait() ? path : null,
                out string? problem);
            if (outcome == PrintPortal.Outcome.Failed)
            {
                Console.Error.WriteLine($"CushtyUI print: {problem ?? "the print portal ended the request"}");
            }

            made.Wait(); // a dialog cancelled before the file was made: it goes once it is
            File.Delete(path);
        })
        { IsBackground = true, Name = "CushtyUI print" }.Start();
    }

    // Printed to a file by the toolkit's printer for files, as PDF, with its default page; done is told whether it
    // was, on the toolkit's thread.
    private void ToPdf(string full, Action<bool> done)
    {
        OnView(view =>
        {
            nint webkit = WebKitGtk.WebKit, gtk = WebKitGtk.Gtk;
            string? printer = FilePrinter();
            if (printer == null)
            {
                Console.Error.WriteLine("CushtyUI pdf: the toolkit has no printer that writes PDF files");
                done(false);
                return;
            }

            nint settings = ((delegate* unmanaged<nint>)WebKitGtk.Export(gtk, "gtk_print_settings_new"))();
            var set = (delegate* unmanaged<nint, byte*, byte*, void>)WebKitGtk.Export(gtk, "gtk_print_settings_set");
            fixed (byte* name = Utf8(printer), uriKey = "output-uri\0"u8, uri = Utf8(new Uri(full).AbsoluteUri))
            fixed (byte* formatKey = "output-file-format\0"u8, format = "pdf\0"u8)
            {
                ((delegate* unmanaged<nint, byte*, void>)WebKitGtk.Export(gtk, "gtk_print_settings_set_printer"))(
                    settings, name);
                set(settings, uriKey, uri);
                set(settings, formatKey, format);
            }

            nint operation = ((delegate* unmanaged<nint, nint>)WebKitGtk.Export(
                webkit, "webkit_print_operation_new"))(view);
            ((delegate* unmanaged<nint, nint, void>)WebKitGtk.Export(
                webkit, "webkit_print_operation_set_print_settings"))(operation, settings);
            LetGo(settings);
            var job = new PdfJob(full, done);
            nint handle = (nint)GCHandle.Alloc(job);
            var connect = (delegate* unmanaged<nint, byte*, nint, nint, nint, int, ulong>)
                WebKitGtk.Export(WebKitGtk.GObject, "g_signal_connect_data");
            fixed (byte* failed = "failed\0"u8, finished = "finished\0"u8)
            {
                connect(operation, failed, (nint)(delegate* unmanaged<nint, nint, nint, void>)&PdfFailed, handle, 0, 0);
                connect(operation, finished, (nint)(delegate* unmanaged<nint, nint, void>)&PdfFinished, handle, 0, 0);
            }

            ((delegate* unmanaged<nint, void>)WebKitGtk.Export(webkit, "webkit_print_operation_print"))(operation);
        });
    }

    // The PDF a print is waiting on: whether it was made, once it's done.
    private sealed class PdfMade
    {
        private readonly ManualResetEventSlim _done = new();
        private bool _saved;

        public void Done(bool saved)
        {
            _saved = saved;
            _done.Set();
        }

        public bool Wait()
        {
            _done.Wait();
            return _saved;
        }
    }

    private sealed class PdfJob(string path, Action<bool> done)
    {
        public string Path { get; } = path;

        public Action<bool> Done { get; } = done;

        public bool Failed { get; set; }
    }

    [UnmanagedCallersOnly]
    private static void PdfFailed(nint operation, nint error, nint handle)
    {
        ((PdfJob)GCHandle.FromIntPtr(handle).Target!).Failed = true;
        string why = error != 0 ? Marshal.PtrToStringUTF8(*(nint*)(error + 8)) ?? "" : "";
        Console.Error.WriteLine($"CushtyUI pdf: the engine couldn't print the page to a file: {why}");
    }

    [UnmanagedCallersOnly]
    private static void PdfFinished(nint operation, nint handle)
    {
        var held = GCHandle.FromIntPtr(handle);
        var job = (PdfJob)held.Target!;
        held.Free();
        var disconnect = (delegate* unmanaged<nint, int, uint, uint, nint, nint, nint, uint>)WebKitGtk.Export(
            WebKitGtk.GObject, "g_signal_handlers_disconnect_matched");
        const int ByData = 16; // G_SIGNAL_MATCH_DATA
        disconnect(operation, ByData, 0, 0, 0, 0, handle);
        LetGo(operation);
        bool saved = !job.Failed && File.Exists(job.Path);
        job.Done(saved);
    }

    // The toolkit's printer that writes files: a virtual one taking PDF, found by kind as its name is translated.
    private static string? FilePrinter()
    {
        var found = new StrongBox<string?>();
        var held = GCHandle.Alloc(found);
        ((delegate* unmanaged<nint, nint, nint, int, void>)WebKitGtk.Export(WebKitGtk.Gtk, "gtk_enumerate_printers"))(
            (nint)(delegate* unmanaged<nint, nint, int>)&PrinterFound, (nint)held, 0, 1); // waiting for them all
        held.Free();
        return found.Value;
    }

    [UnmanagedCallersOnly]
    private static int PrinterFound(nint printer, nint handle)
    {
        nint gtk = WebKitGtk.Gtk;
        bool virtualOne = ((delegate* unmanaged<nint, int>)WebKitGtk.Export(gtk, "gtk_printer_is_virtual"))(
            printer) != 0;
        bool pdf = ((delegate* unmanaged<nint, int>)WebKitGtk.Export(gtk, "gtk_printer_accepts_pdf"))(printer) != 0;
        if (!virtualOne || !pdf)
        {
            return 0; // on to the next
        }

        ((StrongBox<string?>)GCHandle.FromIntPtr(handle).Target!).Value = Marshal.PtrToStringUTF8(
            ((delegate* unmanaged<nint, nint>)WebKitGtk.Export(gtk, "gtk_printer_get_name"))(printer));
        return 1;
    }

    // ---- The page's icon -----------------------------------------------------

    [UnmanagedCallersOnly]
    private static void FaviconChanged(nint view, nint spec, nint self)
    {
        if (Of(self) is not { } page)
        {
            return;
        }

        nint icon = ((delegate* unmanaged<nint, nint>)WebKitGtk.Export(
            WebKitGtk.WebKit, "webkit_web_view_get_favicon"))(view);
        byte[]? png = icon == 0 ? null : Png(icon);
        string? address = icon == 0 ? null : page.FaviconAddress(view);
        page.OnApp(app => app._events.FaviconChanged(address, png));
    }

    // 6.0's icon is a GdkTexture, saved by GTK; 4.1's and 4.0's a cairo surface, written by cairo.
    private static byte[]? Png(nint icon)
    {
        if (WebKitGtk.GtkVersion == 4)
        {
            nint bytes = ((delegate* unmanaged<nint, nint>)WebKitGtk.Export(
                WebKitGtk.Gtk, "gdk_texture_save_to_png_bytes"))(icon);
            nuint size = 0;
            nint data = ((delegate* unmanaged<nint, nuint*, nint>)WebKitGtk.Export(
                WebKitGtk.GObject, "g_bytes_get_data"))(bytes, &size);
            byte[] png = new ReadOnlySpan<byte>((void*)data, (int)size).ToArray();
            ((delegate* unmanaged<nint, void>)WebKitGtk.Export(WebKitGtk.GObject, "g_bytes_unref"))(bytes);
            return png;
        }

        var written = new MemoryStream();
        nint handle = (nint)GCHandle.Alloc(written);
        int status = ((delegate* unmanaged<nint, nint, nint, int>)WebKitGtk.Export(
            WebKitGtk.WebKit, "cairo_surface_write_to_png_stream"))(
            icon, (nint)(delegate* unmanaged<nint, byte*, uint, int>)&WritePng, handle);
        GCHandle.FromIntPtr(handle).Free();
        return status == 0 ? written.ToArray() : null;
    }

    [UnmanagedCallersOnly]
    private static int WritePng(nint handle, byte* data, uint length)
    {
        ((MemoryStream)GCHandle.FromIntPtr(handle).Target!).Write(new ReadOnlySpan<byte>(data, (int)length));
        return 0; // CAIRO_STATUS_SUCCESS
    }

    private string? FaviconAddress(nint view)
    {
        nint webkit = WebKitGtk.WebKit;
        nint database = WebKitGtk.GtkVersion == 4
            ? ((delegate* unmanaged<nint, nint>)WebKitGtk.Export(
                webkit, "webkit_website_data_manager_get_favicon_database"))(DataManager(_session))
            : ((delegate* unmanaged<nint, nint>)WebKitGtk.Export(
                webkit, "webkit_web_context_get_favicon_database"))(_session);
        if (database == 0)
        {
            return null;
        }

        nint page = ((delegate* unmanaged<nint, nint>)WebKitGtk.Export(webkit, "webkit_web_view_get_uri"))(view);
        nint uri = ((delegate* unmanaged<nint, nint, nint>)WebKitGtk.Export(
            webkit, "webkit_favicon_database_get_favicon_uri"))(database, page);
        string? address = Marshal.PtrToStringUTF8(uri);
        ((delegate* unmanaged<nint, void>)WebKitGtk.Export(WebKitGtk.GObject, "g_free"))(uri);
        return address;
    }

    // ---- The content process -------------------------------------------------

    // Crashed or past its memory limit; one the app ended isn't told.
    [UnmanagedCallersOnly]
    private static void ProcessEnded(nint view, int reason, nint self)
    {
        const int EndedByTheApp = 2; // WEBKIT_WEB_PROCESS_TERMINATED_BY_API
        if (reason != EndedByTheApp && Of(self) is { } page)
        {
            page.OnApp(app => app._events.PageCrashed());
        }
    }

    // ---- Cookies -------------------------------------------------------------

    private nint CookieManager()
    {
        string function = WebKitGtk.GtkVersion == 4
            ? "webkit_network_session_get_cookie_manager"
            : "webkit_web_context_get_cookie_manager";
        return ((delegate* unmanaged<nint, nint>)WebKitGtk.Export(WebKitGtk.WebKit, function))(_session);
    }

    // libsoup 2 with WebKitGTK 4.0, 3 with 4.1 and 6.0: its cookie's expiry differs.
    private static bool Soup2 => WebKitGtk.Engine?.Contains("4.0", StringComparison.Ordinal) == true;

    public void ReadCookies(string? address) => WithCookies(address, cookies =>
    {
        var read = new List<WebCookie>(cookies.Count);
        foreach (nint cookie in cookies)
        {
            read.Add(CookieOf(cookie));
        }

        OnApp(app => app._events.CookiesRead(read));
    });

    // The session's cookies, or those sent to an address, each freed after.
    private void WithCookies(string? address, Action<List<nint>> use) => OnView(_ =>
    {
        nint webkit = WebKitGtk.WebKit;
        nint manager = CookieManager();
        nint callback = Then((source, result) =>
        {
            string finish = address == null
                ? "webkit_cookie_manager_get_all_cookies_finish"
                : "webkit_cookie_manager_get_cookies_finish";
            nint error = 0;
            nint list = ((delegate* unmanaged<nint, nint, nint*, nint>)WebKitGtk.Export(webkit, finish))(
                source, result, &error);
            TakeError(error);
            var cookies = new List<nint>();
            for (nint node = list; node != 0; node = *(nint*)(node + sizeof(nint)))
            {
                cookies.Add(*(nint*)node);
            }

            use(cookies);
            var free = (delegate* unmanaged<nint, void>)WebKitGtk.Export(webkit, "soup_cookie_free");
            foreach (nint cookie in cookies)
            {
                free(cookie);
            }

            ((delegate* unmanaged<nint, void>)WebKitGtk.Export(WebKitGtk.GObject, "g_list_free"))(list);
        });
        if (address == null)
        {
            if (!NativeLibrary.TryGetExport(webkit, "webkit_cookie_manager_get_all_cookies", out nint all))
            {
                use([]); // before 2.42: only an address's
                GCHandle.FromIntPtr(callback).Free();
                return;
            }

            ((delegate* unmanaged<nint, nint, nint, nint, void>)all)(manager, 0, ThenCallback, callback);
            return;
        }

        fixed (byte* uri = Utf8(address))
        {
            ((delegate* unmanaged<nint, byte*, nint, nint, nint, void>)WebKitGtk.Export(
                webkit, "webkit_cookie_manager_get_cookies"))(manager, uri, 0, ThenCallback, callback);
        }
    });

    private static WebCookie CookieOf(nint cookie)
    {
        nint webkit = WebKitGtk.WebKit;
        string Read(string what) => Marshal.PtrToStringUTF8(((delegate* unmanaged<nint, nint>)WebKitGtk.Export(
            webkit, "soup_cookie_get_" + what))(cookie)) ?? "";
        bool Is(string what) =>
            ((delegate* unmanaged<nint, int>)WebKitGtk.Export(webkit, "soup_cookie_get_" + what))(cookie) != 0;

        nint expires = ((delegate* unmanaged<nint, nint>)WebKitGtk.Export(webkit, "soup_cookie_get_expires"))(cookie);
        DateTimeOffset? ends = null;
        if (expires != 0)
        {
            long seconds = Soup2
                ? ((delegate* unmanaged<nint, long>)WebKitGtk.Export(webkit, "soup_date_to_time_t"))(expires)
                : ((delegate* unmanaged<nint, long>)WebKitGtk.Export(WebKitGtk.GObject, "g_date_time_to_unix"))(
                    expires);
            ends = DateTimeOffset.FromUnixTimeSeconds(seconds);
        }

        return new WebCookie(Read("name"), Read("value"), Read("domain"), Read("path"))
        {
            Expires = ends,
            HttpOnly = Is("http_only"),
            Secure = Is("secure"),
        };
    }

    public void SetCookie(WebCookie cookie) => OnView(_ =>
    {
        nint webkit = WebKitGtk.WebKit;
        const int ForTheSession = -1;
        nint made;
        fixed (byte* name = Utf8(cookie.Name), value = Utf8(cookie.Value))
        fixed (byte* domain = Utf8(cookie.Domain), path = Utf8(cookie.Path))
        {
            made = ((delegate* unmanaged<byte*, byte*, byte*, byte*, int, nint>)WebKitGtk.Export(
                webkit, "soup_cookie_new"))(name, value, domain, path, ForTheSession);
        }

        ((delegate* unmanaged<nint, int, void>)WebKitGtk.Export(webkit, "soup_cookie_set_http_only"))(
            made, cookie.HttpOnly ? 1 : 0);
        ((delegate* unmanaged<nint, int, void>)WebKitGtk.Export(webkit, "soup_cookie_set_secure"))(
            made, cookie.Secure ? 1 : 0);
        if (cookie.Expires is { } expires)
        {
            SetExpiry(made, expires.ToUnixTimeSeconds());
        }

        nint callback = Then((source, result) =>
        {
            nint error = 0;
            ((delegate* unmanaged<nint, nint, nint*, int>)WebKitGtk.Export(
                webkit, "webkit_cookie_manager_add_cookie_finish"))(source, result, &error);
            TakeError(error);
        });
        ((delegate* unmanaged<nint, nint, nint, nint, nint, void>)WebKitGtk.Export(
            webkit, "webkit_cookie_manager_add_cookie"))(CookieManager(), made, 0, ThenCallback, callback);
        ((delegate* unmanaged<nint, void>)WebKitGtk.Export(webkit, "soup_cookie_free"))(made); // added as a copy
    });

    private static void SetExpiry(nint cookie, long seconds)
    {
        nint webkit = WebKitGtk.WebKit, gobject = WebKitGtk.GObject;
        var set = (delegate* unmanaged<nint, nint, void>)WebKitGtk.Export(webkit, "soup_cookie_set_expires");
        if (Soup2)
        {
            nint date = ((delegate* unmanaged<long, nint>)WebKitGtk.Export(webkit, "soup_date_new_from_time_t"))(
                seconds);
            set(cookie, date);
            ((delegate* unmanaged<nint, void>)WebKitGtk.Export(webkit, "soup_date_free"))(date);
            return;
        }

        nint time = ((delegate* unmanaged<long, nint>)WebKitGtk.Export(gobject, "g_date_time_new_from_unix_utc"))(
            seconds);
        set(cookie, time);
        ((delegate* unmanaged<nint, void>)WebKitGtk.Export(gobject, "g_date_time_unref"))(time);
    }

    // Those named so, of an address or all; all of them with no name.
    public void DeleteCookies(string? name, string? address)
    {
        if (name == null)
        {
            ClearData(WebData.Cookies, tell: false);
            return;
        }

        WithCookies(address, cookies =>
        {
            nint webkit = WebKitGtk.WebKit;
            var delete = (delegate* unmanaged<nint, nint, nint, nint, nint, void>)WebKitGtk.Export(
                webkit, "webkit_cookie_manager_delete_cookie");
            var nameOf = (delegate* unmanaged<nint, nint>)WebKitGtk.Export(webkit, "soup_cookie_get_name");
            foreach (nint cookie in cookies)
            {
                if (Marshal.PtrToStringUTF8(nameOf(cookie)) != name)
                {
                    continue;
                }

                nint callback = Then((source, result) =>
                {
                    nint error = 0;
                    ((delegate* unmanaged<nint, nint, nint*, int>)WebKitGtk.Export(
                        webkit, "webkit_cookie_manager_delete_cookie_finish"))(source, result, &error);
                    TakeError(error);
                });
                delete(CookieManager(), cookie, 0, ThenCallback, callback); // the cookie is copied
            }
        });
    }

    // ---- What the session keeps ----------------------------------------------

    public void ClearData(WebData data) => ClearData(data, tell: true);

    private void ClearData(WebData data, bool tell) => OnView(_ =>
    {
        // WebKitWebsiteDataTypes: memory and disk caches, the offline application cache and the DOM cache; session
        // and local storage, IndexedDB and service workers; cookies. History and form entries it doesn't keep.
        const int Caches = 1 | 2 | 4 | 8192, Storage = 8 | 16 | 64 | 4096, Cookies = 256;
        int types = (data & WebData.Cache) != 0 ? Caches : 0;
        types |= (data & WebData.Storage) != 0 ? Storage : 0;
        types |= (data & WebData.Cookies) != 0 ? Cookies : 0;
        nint webkit = WebKitGtk.WebKit;
        nint callback = Then((source, result) =>
        {
            nint error = 0;
            ((delegate* unmanaged<nint, nint, nint*, int>)WebKitGtk.Export(
                webkit, "webkit_website_data_manager_clear_finish"))(source, result, &error);
            TakeError(error);
            if (tell)
            {
                OnApp(app => app._events.DataCleared());
            }
        });
        ((delegate* unmanaged<nint, int, long, nint, nint, nint, void>)WebKitGtk.Export(
            webkit, "webkit_website_data_manager_clear"))(DataManager(_session), types, 0, 0, ThenCallback, callback);
    });
}
