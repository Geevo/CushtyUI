using System.Runtime.InteropServices;

namespace CushtyUI.Platform.Linux;

// Where a view keeps its data, and the app's own pages. Views with the same data folder share a session (cookies,
// storage, cache): a web context of their own in 4.1 and 4.0, a network session in 6.0. The app's pages are a
// scheme of the context, secure and open to CORS, each request answered by the app on its thread.
internal sealed unsafe partial class LinuxWebView
{
    private const string AppScheme = "cushtyui-app";

    // The toolkit's thread only.
    private static readonly Dictionary<string, nint> Sessions = [];
    private static readonly Dictionary<nint, LinuxWebView> Views = []; // the engine's view → this, for its requests
    private static readonly HashSet<nint> Served = []; // contexts the app's scheme is registered with

    // The engine's view, in the session of the settings' data folder.
    private nint NewView()
    {
        nint webkit = WebKitGtk.WebKit;
        string data = _settings.DataFolder ?? Path.Combine(LocalFolder("XDG_DATA_HOME", ".local/share"), AppName());
        string cache = _settings.DataFolder != null
            ? Path.Combine(data, "Cache")
            : Path.Combine(LocalFolder("XDG_CACHE_HOME", ".cache"), AppName());
        if (_settings.DataFolder == null)
        {
            data = Path.Combine(data, "WebKitGTK");
            cache = Path.Combine(cache, "WebKitGTK");
        }

        if (!Sessions.TryGetValue(data, out nint session))
        {
            session = MakeSession(data, cache);
            KeepFavicons(session, data);
            Sessions[data] = session;
        }

        nint view;
        nint context;
        if (WebKitGtk.GtkVersion == 4)
        {
            nint viewType = ((delegate* unmanaged<nint>)WebKitGtk.Export(webkit, "webkit_web_view_get_type"))();
            view = NewObject(viewType, "network-session", session);
            context = ((delegate* unmanaged<nint>)WebKitGtk.Export(webkit, "webkit_web_context_get_default"))();
        }
        else
        {
            view = ((delegate* unmanaged<nint, nint>)WebKitGtk.Export(webkit, "webkit_web_view_new_with_context"))(
                session);
            context = session;
        }

        if (_settings.AppPages != null && Served.Add(context))
        {
            ServeAppPages(context);
        }

        Views[view] = this;
        return view;
    }

    private void ForgetView()
    {
        Views.Remove(_view);
    }

    private static nint MakeSession(string data, string cache)
    {
        nint webkit = WebKitGtk.WebKit;
        fixed (byte* dataText = Utf8(data), cacheText = Utf8(cache))
        {
            if (WebKitGtk.GtkVersion == 4)
            {
                return ((delegate* unmanaged<byte*, byte*, nint>)WebKitGtk.Export(
                    webkit, "webkit_network_session_new"))(dataText, cacheText);
            }

            nint managerType = ((delegate* unmanaged<nint>)WebKitGtk.Export(
                webkit, "webkit_website_data_manager_get_type"))();
            nint manager = NewObject(managerType, "base-data-directory", dataText, "base-cache-directory", cacheText);
            nint context = ((delegate* unmanaged<nint, nint>)WebKitGtk.Export(
                webkit, "webkit_web_context_new_with_website_data_manager"))(manager);
            LetGo(manager); // the context holds it
            return context;
        }
    }

    // Under the user's folder for the app's data or cache (XDG's), or the one it has by default under home.
    private static string LocalFolder(string variable, string underHome)
    {
        string? named = Environment.GetEnvironmentVariable(variable);
        return string.IsNullOrEmpty(named) || !Path.IsPathRooted(named)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), underHome)
            : named;
    }

    private static string AppName() => Path.GetFileNameWithoutExtension(Environment.ProcessPath) ?? "CushtyUI";

    // ---- GObjects made with their properties ---------------------------------

    // A GValue: its type, and two words of value.
    [StructLayout(LayoutKind.Sequential)]
    private struct GValue
    {
        public nint Type;
        public long First, Second;
    }

    private static nint NewObject(nint type, string name, nint value)
    {
        nint gobject = WebKitGtk.GObject;
        var values = stackalloc GValue[1];
        nint valueType = *(nint*)*(nint*)value; // the instance's class, its type first
        ((delegate* unmanaged<GValue*, nint, GValue*>)WebKitGtk.Export(gobject, "g_value_init"))(values, valueType);
        ((delegate* unmanaged<GValue*, nint, void>)WebKitGtk.Export(gobject, "g_value_set_object"))(values, value);
        nint made;
        fixed (byte* nameText = Utf8(name))
        {
            byte** names = stackalloc byte*[] { nameText };
            made = NewWith(type, 1, names, values);
        }

        ((delegate* unmanaged<GValue*, void>)WebKitGtk.Export(gobject, "g_value_unset"))(values);
        return made;
    }

    private static nint NewObject(nint type, string firstName, byte* first, string secondName, byte* second)
    {
        const nint StringType = 16 << 2; // G_TYPE_STRING
        nint gobject = WebKitGtk.GObject;
        var init = (delegate* unmanaged<GValue*, nint, GValue*>)WebKitGtk.Export(gobject, "g_value_init");
        var set = (delegate* unmanaged<GValue*, byte*, void>)WebKitGtk.Export(gobject, "g_value_set_string");
        var unset = (delegate* unmanaged<GValue*, void>)WebKitGtk.Export(gobject, "g_value_unset");
        var values = stackalloc GValue[2];
        init(values, StringType);
        set(values, first);
        init(values + 1, StringType);
        set(values + 1, second);
        nint made;
        fixed (byte* firstText = Utf8(firstName), secondText = Utf8(secondName))
        {
            byte** names = stackalloc byte*[] { firstText, secondText };
            made = NewWith(type, 2, names, values);
        }

        unset(values);
        unset(values + 1);
        return made;
    }

    private static nint NewWith(nint type, uint count, byte** names, GValue* values) =>
        ((delegate* unmanaged<nint, uint, byte**, GValue*, nint>)WebKitGtk.Export(
            WebKitGtk.GObject, "g_object_new_with_properties"))(type, count, names, values);

    // ---- The app's own pages -------------------------------------------------

    private static void ServeAppPages(nint context)
    {
        nint webkit = WebKitGtk.WebKit;
        fixed (byte* scheme = Utf8(AppScheme))
        {
            ((delegate* unmanaged<nint, byte*, nint, nint, nint, void>)WebKitGtk.Export(
                webkit, "webkit_web_context_register_uri_scheme"))(
                context, scheme, (nint)(delegate* unmanaged<nint, nint, void>)&AppPageAsked, 0, 0);
            nint security = ((delegate* unmanaged<nint, nint>)WebKitGtk.Export(
                webkit, "webkit_web_context_get_security_manager"))(context);
            ((delegate* unmanaged<nint, byte*, void>)WebKitGtk.Export(
                webkit, "webkit_security_manager_register_uri_scheme_as_secure"))(security, scheme);
            ((delegate* unmanaged<nint, byte*, void>)WebKitGtk.Export(
                webkit, "webkit_security_manager_register_uri_scheme_as_cors_enabled"))(security, scheme);
        }
    }

    // A request under the app's origin: the app answers it on its thread, and the engine is answered on its own.
    [UnmanagedCallersOnly]
    private static void AppPageAsked(nint request, nint data)
    {
        nint webkit = WebKitGtk.WebKit;
        nint view = ((delegate* unmanaged<nint, nint>)WebKitGtk.Export(
            webkit, "webkit_uri_scheme_request_get_web_view"))(request);
        string address = Text(webkit, "webkit_uri_scheme_request_get_uri", request);
        if (!Views.TryGetValue(view, out LinuxWebView? page) || page._settings.AppPages is not { } pages
            || !address.StartsWith(WebViewSettings.AppOrigin, StringComparison.OrdinalIgnoreCase))
        {
            Respond(request, WebResource.NotFound());
            return;
        }

        string method = NativeLibrary.TryGetExport(webkit, "webkit_uri_scheme_request_get_http_method", out nint get)
            ? Marshal.PtrToStringUTF8(((delegate* unmanaged<nint, nint>)get)(request)) ?? "GET"
            : "GET";
        string path = address[WebViewSettings.AppOrigin.Length..];
        int end = path.AsSpan().IndexOfAny('?', '#');
        path = Uri.UnescapeDataString(end >= 0 ? path[..end] : path);
        Hold(request);
        page.OnApp(_ =>
        {
            WebResource resource = pages(new WebResourceRequest(address, path, method)) ?? WebResource.NotFound();
            WebKitGtk.Invoke(() =>
            {
                Respond(request, resource);
                LetGo(request);
            });
        });
    }

    // The resource's bytes, type and status, from a copy the stream frees.
    private static void Respond(nint request, WebResource resource)
    {
        nint webkit = WebKitGtk.WebKit, gobject = WebKitGtk.GObject;
        byte[] bytes = resource.ReadAll();
        nint copy = ((delegate* unmanaged<nuint, nint>)WebKitGtk.Export(gobject, "g_malloc"))((nuint)bytes.Length);
        Marshal.Copy(bytes, 0, copy, bytes.Length);
        nint free = WebKitGtk.Export(gobject, "g_free");
        nint stream = ((delegate* unmanaged<nint, nint, nint, nint>)WebKitGtk.Export(
            webkit, "g_memory_input_stream_new_from_data"))(copy, bytes.Length, free); // GIO's
        fixed (byte* type = Utf8(resource.ContentType))
        {
            if (NativeLibrary.TryGetExport(webkit, "webkit_uri_scheme_response_new", out nint newResponse))
            {
                nint response = ((delegate* unmanaged<nint, long, nint>)newResponse)(stream, bytes.Length);
                ((delegate* unmanaged<nint, uint, byte*, void>)WebKitGtk.Export(
                    webkit, "webkit_uri_scheme_response_set_status"))(response, (uint)resource.Status, null);
                ((delegate* unmanaged<nint, byte*, void>)WebKitGtk.Export(
                    webkit, "webkit_uri_scheme_response_set_content_type"))(response, type);
                ((delegate* unmanaged<nint, nint, void>)WebKitGtk.Export(
                    webkit, "webkit_uri_scheme_request_finish_with_response"))(request, response);
                LetGo(response);
            }
            else
            {
                ((delegate* unmanaged<nint, nint, long, byte*, void>)WebKitGtk.Export(
                    webkit, "webkit_uri_scheme_request_finish"))(request, stream, bytes.Length, type); // before 2.36
            }
        }

        LetGo(stream);
    }
}
