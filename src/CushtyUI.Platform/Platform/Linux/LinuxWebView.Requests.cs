using System.Runtime.InteropServices;

namespace CushtyUI.Platform.Linux;

// What a page asks the app: a permission, going on past a certificate that isn't valid, signing in. Each request is
// held (g_object_ref) while the app answers on its thread, and answered and let go on the toolkit's.
internal sealed unsafe partial class LinuxWebView
{
    private void HearRequests()
    {
        Connect(_view, "permission-request", (nint)(delegate* unmanaged<nint, nint, nint, int>)&PermissionRequested);
        if ((_settings.Asks & WebAsks.CertificateErrors) != 0)
        {
            Connect(_view, "load-failed-with-tls-errors",
                (nint)(delegate* unmanaged<nint, nint, nint, uint, nint, int>)&CertificateError);
        }

        if ((_settings.Asks & WebAsks.SignIn) != 0)
        {
            Connect(_view, "authenticate", (nint)(delegate* unmanaged<nint, nint, nint, int>)&SignInRequested);
        }
    }

    private static nint Hold(nint instance) =>
        ((delegate* unmanaged<nint, nint>)WebKitGtk.Export(WebKitGtk.GObject, "g_object_ref"))(instance);

    private static void LetGo(nint instance) =>
        ((delegate* unmanaged<nint, void>)WebKitGtk.Export(WebKitGtk.GObject, "g_object_unref"))(instance);

    // ---- Permissions ---------------------------------------------------------

    // One the settings don't allow is refused, one they do allowed, or asked of the app with WebAsks.Permissions.
    [UnmanagedCallersOnly]
    private static int PermissionRequested(nint view, nint request, nint self)
    {
        if (Of(self) is not { } page)
        {
            return 0;
        }

        WebPermission kind = PermissionOf(request);
        if ((page._settings.Permissions & kind) != kind)
        {
            AnswerPermission(request, allow: false);
            return 1;
        }

        if ((page._settings.Asks & WebAsks.Permissions) == 0)
        {
            AnswerPermission(request, allow: true);
            return 1;
        }

        string origin = Text(WebKitGtk.WebKit, "webkit_web_view_get_uri", view);
        Hold(request);
        page.OnApp(app => app._events.PermissionRequested(new WebPermissionRequest(origin, kind, false, allow =>
            WebKitGtk.Invoke(() =>
            {
                AnswerPermission(request, allow);
                LetGo(request);
            }))));
        return 1;
    }

    private static void AnswerPermission(nint request, bool allow)
    {
        string function = allow ? "webkit_permission_request_allow" : "webkit_permission_request_deny";
        ((delegate* unmanaged<nint, void>)WebKitGtk.Export(WebKitGtk.WebKit, function))(request);
    }

    // What a request is, by its type: a camera or microphone (or both), where the device is, notifications, reading
    // the clipboard; the rest (pointer lock, media keys, devices' names, storage access) is Other.
    private static WebPermission PermissionOf(nint request)
    {
        nint webkit = WebKitGtk.WebKit;
        if (Is(request, "webkit_user_media_permission_request_get_type"))
        {
            bool microphone = ((delegate* unmanaged<nint, int>)WebKitGtk.Export(
                webkit, "webkit_user_media_permission_is_for_audio_device"))(request) != 0;
            bool camera = ((delegate* unmanaged<nint, int>)WebKitGtk.Export(
                webkit, "webkit_user_media_permission_is_for_video_device"))(request) != 0;
            WebPermission media = microphone ? WebPermission.Microphone : WebPermission.None;
            return camera ? media | WebPermission.Camera : media;
        }

        if (Is(request, "webkit_geolocation_permission_request_get_type"))
        {
            return WebPermission.Location;
        }

        if (Is(request, "webkit_notification_permission_request_get_type"))
        {
            return WebPermission.Notifications;
        }

        return Is(request, "webkit_clipboard_permission_request_get_type")
            ? WebPermission.ClipboardRead
            : WebPermission.Other;
    }

    // Whether an object is of a WebKit type, one this engine's version has.
    private static bool Is(nint instance, string getType)
    {
        if (!NativeLibrary.TryGetExport(WebKitGtk.WebKit, getType, out nint typeOf))
        {
            return false;
        }

        nint type = ((delegate* unmanaged<nint>)typeOf)();
        return ((delegate* unmanaged<nint, nint, int>)WebKitGtk.Export(
            WebKitGtk.GObject, "g_type_check_instance_is_a"))(instance, type) != 0;
    }

    // ---- Certificates --------------------------------------------------------

    // Asked of the app with WebAsks.CertificateErrors (heard only then; otherwise the engine's error page says why).
    // Going on trusts the certificate for its host, in this view's session, and opens the address again; refusing
    // leaves the load failed.
    [UnmanagedCallersOnly]
    private static int CertificateError(nint view, nint address, nint certificate, uint errors, nint self)
    {
        if (Of(self) is not { } page || certificate == 0)
        {
            return 0;
        }

        string failing = Marshal.PtrToStringUTF8(address) ?? "";
        string? subject = CertificateText(certificate, "g_tls_certificate_get_subject_name");
        string? issuer = CertificateText(certificate, "g_tls_certificate_get_issuer_name");
        string problem = CertificateProblem(errors);
        Hold(certificate);
        page.OnApp(app => app._events.CertificateError(new WebCertificateError(
            failing, problem, subject, issuer, goOn =>
            {
                if (!goOn)
                {
                    app._events.LoadingChanged(false, problem);
                }

                WebKitGtk.Invoke(() =>
                {
                    if (goOn && !app._disposed)
                    {
                        app.Trust(certificate, failing);
                    }

                    LetGo(certificate);
                });
            })));
        return 1; // the engine shows no page of its own for it
    }

    private void Trust(nint certificate, string address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out Uri? uri))
        {
            return;
        }

        string function = WebKitGtk.GtkVersion == 4
            ? "webkit_network_session_allow_tls_certificate_for_host"
            : "webkit_web_context_allow_tls_certificate_for_host";
        fixed (byte* host = Utf8(uri.IdnHost))
        {
            ((delegate* unmanaged<nint, nint, byte*, void>)WebKitGtk.Export(WebKitGtk.WebKit, function))(
                _session, certificate, host);
        }

        fixed (byte* text = Utf8(address))
        {
            ((delegate* unmanaged<nint, byte*, void>)WebKitGtk.Export(WebKitGtk.WebKit, "webkit_web_view_load_uri"))(
                _view, text);
        }
    }

    // A name the certificate gives, where GLib can read it (2.70 and later).
    private static string? CertificateText(nint certificate, string function)
    {
        if (!NativeLibrary.TryGetExport(WebKitGtk.WebKit, function, out nint read))
        {
            return null;
        }

        nint text = ((delegate* unmanaged<nint, nint>)read)(certificate);
        string? name = Marshal.PtrToStringUTF8(text);
        ((delegate* unmanaged<nint, void>)WebKitGtk.Export(WebKitGtk.GObject, "g_free"))(text);
        return name;
    }

    // GTlsCertificateFlags in words, the one that matters most to the person first.
    internal static string CertificateProblem(uint errors)
    {
        const uint UnknownAuthority = 1, OtherSite = 2, NotYet = 4, Expired = 8, Revoked = 16, Insecure = 32;
        if ((errors & Revoked) != 0)
        {
            return "The site's certificate was revoked.";
        }

        if ((errors & OtherSite) != 0)
        {
            return "The site's certificate is for another site.";
        }

        if ((errors & Expired) != 0)
        {
            return "The site's certificate has expired.";
        }

        if ((errors & NotYet) != 0)
        {
            return "The site's certificate isn't valid yet.";
        }

        if ((errors & UnknownAuthority) != 0)
        {
            return "The site's certificate isn't from an authority the system trusts.";
        }

        return (errors & Insecure) != 0
            ? "The site's certificate isn't secure enough."
            : "The site's certificate isn't valid.";
    }

    // ---- Signing in ----------------------------------------------------------

    // Asked of the app with WebAsks.SignIn (heard only then; otherwise the engine asks itself). The name and
    // password are used for this session and not kept.
    [UnmanagedCallersOnly]
    private static int SignInRequested(nint view, nint request, nint self)
    {
        if (Of(self) is not { } page)
        {
            return 0;
        }

        nint webkit = WebKitGtk.WebKit;
        string realm = Marshal.PtrToStringUTF8(((delegate* unmanaged<nint, nint>)WebKitGtk.Export(
            webkit, "webkit_authentication_request_get_realm"))(request)) ?? "";
        string address = SignInOrigin(request) ?? Text(webkit, "webkit_web_view_get_uri", view);
        Hold(request);
        page.OnApp(app => app._events.SignInRequested(new WebSignInRequest(address, realm, (name, password) =>
            WebKitGtk.Invoke(() =>
            {
                SignIn(request, name, password);
                LetGo(request);
            }))));
        return 1;
    }

    // The site asking (scheme, host and port): the view's address is still the page before it.
    private static string? SignInOrigin(nint request)
    {
        nint webkit = WebKitGtk.WebKit;
        if (!NativeLibrary.TryGetExport(webkit, "webkit_authentication_request_get_security_origin", out nint get))
        {
            return null; // before 2.30
        }

        nint origin = ((delegate* unmanaged<nint, nint>)get)(request);
        nint text = ((delegate* unmanaged<nint, nint>)WebKitGtk.Export(webkit, "webkit_security_origin_to_string"))(
            origin);
        string? address = Marshal.PtrToStringUTF8(text);
        ((delegate* unmanaged<nint, void>)WebKitGtk.Export(WebKitGtk.GObject, "g_free"))(text);
        ((delegate* unmanaged<nint, void>)WebKitGtk.Export(webkit, "webkit_security_origin_unref"))(origin);
        return address;
    }

    // Signed in with the name and password, or without: the site's own answer to that shows.
    private static void SignIn(nint request, string? name, string? password)
    {
        nint webkit = WebKitGtk.WebKit;
        var authenticate = (delegate* unmanaged<nint, nint, void>)WebKitGtk.Export(
            webkit, "webkit_authentication_request_authenticate");
        if (name == null || password == null)
        {
            authenticate(request, 0);
            return;
        }

        const int ForTheSession = 1; // WEBKIT_CREDENTIAL_PERSISTENCE_FOR_SESSION
        byte[] userBytes = Utf8(name), secretBytes = Utf8(password);
        fixed (byte* user = userBytes, secret = secretBytes)
        {
            nint credential = ((delegate* unmanaged<byte*, byte*, int, nint>)WebKitGtk.Export(
                webkit, "webkit_credential_new"))(user, secret, ForTheSession);
            authenticate(request, credential);
            ((delegate* unmanaged<nint, void>)WebKitGtk.Export(webkit, "webkit_credential_free"))(credential);
        }

        Array.Clear(secretBytes); // the password's copy not left in memory
    }
}
