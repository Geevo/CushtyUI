using System.Numerics;
using System.Runtime.InteropServices;
using static CushtyUI.Platform.Win32.WebView2Com;

namespace CushtyUI.Platform.Win32;

// What the page asks of the app, and what the app asks of the page, over WebView2's later interfaces, each asked for
// and left out where the runtime is older (Features says what's there). Every slot is the interface's own number in
// WebView2.idl: the interfaces of ICoreWebView2 each add to the one before, so the view's slots go on counting.
internal sealed unsafe partial class WebView2View
{
    private static readonly Guid WebView7 = new("79c24d83-09a3-45ae-9418-487f32a58740");
    private static readonly Guid WebView8 = new("E9632730-6E1E-43AB-B7B8-7B2C9E62E094");
    private static readonly Guid WebView10 = new("b1690564-6f5a-4983-8e48-31d1143fecdb");
    private static readonly Guid WebView11 = new("0be78e56-c193-4051-b943-23b460c08bdb");
    private static readonly Guid WebView14 = new("6daa4f10-4a90-4753-8898-77c5df534165");
    private static readonly Guid WebView15 = new("517B2D1D-7DAE-4A66-A4F4-10352FFB9518");
    private static readonly Guid WebView16 = new("0EB34DC9-9F91-41E1-8639-95CD5943906B");
    private static readonly Guid WebView28 = new("62e50381-5bf5-51a8-aae0-f20a3a9c8a90");
    private static readonly Guid WebView2 = new("9E8F0CF8-E670-4B5E-B2BC-73E061E3184C");
    private static readonly Guid Environment15 = new("2ac5ebfb-e654-5961-a667-7971885c7b27");
    private static readonly Guid Profile2 = new("fa740d4b-5eae-4344-a8ad-74be31925397");
    private static readonly Guid Settings2 = new("ee9a0f68-f46c-4e32-ac23-ef8cac224d2a");
    private static readonly Guid NavigationArgs3 = new("ddffe494-4942-4bd2-ab73-35b8ff40e19f");
    private static readonly Guid PermissionHandler = new("15e1c6a3-c72a-4df3-91d7-d097fbec6bfd");
    private static readonly Guid CertificateHandler = new("969b3a26-d85e-4795-8199-fef57344da22");
    private static readonly Guid SignInHandler = new("58b4d6c2-18d4-497e-b39b-9a96533fa278");
    private static readonly Guid ContextMenuHandler = new("04d3fe1d-ab87-42fb-a898-da241d35b63c");
    private static readonly Guid FullScreenHandler = new("e45d98b1-afef-45be-8baf-6c7728867f73");
    private static readonly Guid MutedHandler = new("57d90347-cd0e-4952-a4a2-7483a2756f08");
    private static readonly Guid PlayingHandler = new("5def109a-2f4b-49fa-b7f6-11c39e513328");
    private static readonly Guid FaviconHandler = new("2913da94-833d-4de0-8dca-900fc524a1a4");
    private static readonly Guid FaviconGotHandler = new("a2508329-7da8-49d7-8c05-fa125e4aee8d");
    private static readonly Guid ZoomHandler = new("b52d71d6-c4df-4543-a90c-64a3e60f38cb");
    private static readonly Guid ResourceHandler = new("ab00b74c-15f1-4646-80e8-e76341d25d71");
    private static readonly Guid BytesHandler = new("828e8ab6-d94c-4264-9cef-5217170d6251");
    private static readonly Guid DownloadStateHandler = new("81336594-7ede-4ba9-bf71-acf0a95b58dd");
    private static readonly Guid PdfHandler = new("ccf1ef04-fd8e-4d5f-b2de-0983e41b8c36");
    private static readonly Guid CookiesHandler = new("5a4f5069-5c15-47c3-8646-f4de1c116670");
    private static readonly Guid ClearedHandler = new("e9710a06-1d1d-49b2-8234-226f35846ae5");
    private static readonly Guid FindStartedHandler = new("6a90ecaf-44b0-5bd9-8f07-1967e17be9fb");
    private static readonly Guid FindCountHandler = new("da0d6827-4254-5b10-a6d9-412076afc9f3");
    private static readonly Guid FindActiveHandler = new("0054f514-9a8e-5876-aed5-30b37f8c86a5");

    // ICoreWebView2 and the interfaces after it.
    private const int AddPermissionSlot = 23, AddFullScreenSlot = 52, GetFullScreenSlot = 54;
    private const int AddResourceSlot = 55, AddResourceFilterSlot = 57, GetCookieManagerSlot = 66;
    private const int PrintToPdfSlot = 80, AddMutedSlot = 81, GetMutedSlot = 83, PutMutedSlot = 84;
    private const int AddPlayingSlot = 85, GetPlayingSlot = 87, AddSignInSlot = 97, AddContextMenuSlot = 100;
    private const int AddCertificateSlot = 106, AddFaviconSlot = 109, GetFaviconUriSlot = 111, GetFaviconSlot = 112;
    private const int ShowPrintSlot = 114, GetFindSlot = 135;
    private const int GetZoomSlot = 7, PutZoomSlot = 8, AddZoomSlot = 9; // Controller
    private const int CreateResponseSlot = 4, CreateFindOptionsSlot = 29; // Environment, Environment15
    private const int DeferralCompleteSlot = 3;

    private WebViewFeatures _features;
    private bool _downloaded; // the navigation under way became a download
    private Vector2 _placedAt; // the page's corner in the window, for where its context menu opens
    private nint _find; // ICoreWebView2Find, while the runtime has it
    private string _findText = "";

    public WebViewFeatures Features => _features;

    // The page's own requests heard, as the app's settings ask, once the view is made.
    private void ListenForRequests()
    {
        AddHandler(_webView, AddPermissionSlot, PermissionHandler, PermissionRequested);
        AddHandler(_webView, AddFullScreenSlot, FullScreenHandler, (_, _) => FullScreenChanged());
        AddHandler(_controller, AddZoomSlot, ZoomHandler, (_, _) => ZoomChanged());
        _features |= WebViewFeatures.Zoom | WebViewFeatures.Print;
        if (_settings.AppPages != null)
        {
            ServeAppPages();
        }

        nint webView2 = Query(_webView, WebView2);
        if (webView2 != 0)
        {
            _features |= WebViewFeatures.Cookies;
            Release(webView2);
        }

        nint webView7 = Query(_webView, WebView7);
        if (webView7 != 0)
        {
            _features |= WebViewFeatures.SaveAsPdf;
            Release(webView7);
        }

        nint webView8 = Query(_webView, WebView8);
        if (webView8 != 0)
        {
            _features |= WebViewFeatures.Mute;
            AddHandler(webView8, AddMutedSlot, MutedHandler, (_, _) => AudioChanged());
            AddHandler(webView8, AddPlayingSlot, PlayingHandler, (_, _) => AudioChanged());
            Release(webView8);
        }

        ListenNewer();
    }

    private void ListenNewer()
    {
        if ((_settings.Asks & WebAsks.SignIn) != 0 && Query(_webView, WebView10) is var webView10 and not 0)
        {
            AddHandler(webView10, AddSignInSlot, SignInHandler, SignInRequested);
            Release(webView10);
        }

        if ((_settings.Asks & WebAsks.ContextMenu) != 0 && Query(_webView, WebView11) is var webView11 and not 0)
        {
            _features |= WebViewFeatures.ContextMenu;
            AddHandler(webView11, AddContextMenuSlot, ContextMenuHandler, ContextMenuRequested);
            Release(webView11);
        }

        if (Query(_webView, WebView14) is var webView14 and not 0)
        {
            AddHandler(webView14, AddCertificateSlot, CertificateHandler, CertificateError);
            _features |= WebViewFeatures.ClearData;
            Release(webView14);
        }

        if (Query(_webView, WebView15) is var webView15 and not 0)
        {
            _features |= WebViewFeatures.Favicon;
            AddHandler(webView15, AddFaviconSlot, FaviconHandler, (_, _) => FaviconChanged());
            Release(webView15);
        }

        if (Query(_webView, WebView28) is var webView28 and not 0)
        {
            _find = GetPointer(webView28, GetFindSlot);
            Release(webView28);
            if (_find != 0)
            {
                const int AddCountSlot = 7, AddActiveSlot = 5;
                _features |= WebViewFeatures.Find;
                AddHandler(_find, AddCountSlot, FindCountHandler, (_, _) => FindChanged());
                AddHandler(_find, AddActiveSlot, FindActiveHandler, (_, _) => FindChanged());
            }
        }
    }

    // What sites see the view as, set before the first page.
    private void UseUserAgent(nint settings)
    {
        const int PutUserAgentSlot = 22;
        if (_settings.UserAgent is not { } agent || Query(settings, Settings2) is not (var settings2 and not 0))
        {
            return;
        }

        _ = CallText(settings2, PutUserAgentSlot, agent);
        Release(settings2);
    }

    // The app's start script runs in the top frame only: WebView2 runs a document's scripts in every frame.
    private void AddStartScript()
    {
        if (_settings.StartScript is not { } script)
        {
            return;
        }

        nint added = NewHandler(ScriptAddedHandler, static (_, _) => Ok);
        _ = CallTextHandler(_webView, AddScriptSlot, "if (window === window.top) {\n" + script + "\n}", added);
        Release(added);
    }

    // How the page now opening came to be: new, back or forward, or a reload.
    private static WebNavigationKind NavigationKindOf(nint args)
    {
        const int KindSlot = 12;
        const int Reload = 0, BackOrForward = 1;
        nint args3 = Query(args, NavigationArgs3);
        if (args3 == 0)
        {
            return WebNavigationKind.New;
        }

        int kind = GetInt(args3, KindSlot, -1);
        Release(args3);
        return kind switch
        {
            Reload => WebNavigationKind.Reload,
            BackOrForward => WebNavigationKind.BackOrForward,
            _ => WebNavigationKind.New,
        };
    }

    // Requests that wait for the app hold a deferral, completed when it answers.
    private static nint Defer(nint args, int slot)
    {
        AddRef(args);
        return GetPointer(args, slot);
    }

    private static void Complete(nint args, nint deferral)
    {
        if (deferral != 0)
        {
            _ = Call(deferral, DeferralCompleteSlot);
            Release(deferral);
        }

        Release(args);
    }

    // Downloads ----------------------------------------------------------------------------------------------------

    private int DownloadStarting(nint sender, nint args)
    {
        const int OperationSlot = 3, CancelSlot = 5, GetPathSlot = 6, HandledSlot = 9, DeferralSlot = 10;
        bool asks = (_settings.Asks & WebAsks.Downloads) != 0;
        if (!_settings.Downloads && !asks)
        {
            _ = CallInt(args, CancelSlot, 1);
            return Ok;
        }

        _downloaded = true;
        _events.LoadingChanged(false, null); // the navigation that became it is no failure
        _ = CallInt(args, HandledSlot, 1); // the app shows it, not the engine's own list
        nint operation = GetPointer(args, OperationSlot);
        if (operation == 0)
        {
            return Ok;
        }

        const int UriSlot = 9, MimeSlot = 11, TotalSlot = 12;
        string path = GetText(args, GetPathSlot) ?? "";
        long total = GetLong(operation, TotalSlot, -1);
        var download = new WebDownload(
            GetText(operation, UriSlot) ?? "", Path.GetFileName(path), GetText(operation, MimeSlot),
            total >= 0 ? total : null, path);
        const int AddBytesSlot = 3, AddStateSlot = 7;
        download.Cancelling = _ => CancelDownload(operation);
        AddHandler(operation, AddBytesSlot, BytesHandler, (_, _) => DownloadMoved(operation, download));
        AddHandler(operation, AddStateSlot, DownloadStateHandler, (_, _) => DownloadMoved(operation, download));
        if (asks)
        {
            download.Status = WebDownloadStatus.Asking;
            nint deferral = Defer(args, DeferralSlot);
            download.Answer = (_, chosen) => AnswerDownload(args, deferral, chosen);
        }
        else
        {
            download.Status = WebDownloadStatus.Running;
        }

        _events.DownloadStarted(download);
        Tell(NativeViewNews.Changed);
        return Ok;
    }

    private static void AnswerDownload(nint args, nint deferral, string? path)
    {
        const int CancelSlot = 5, PutPathSlot = 7;
        if (path == null)
        {
            _ = CallInt(args, CancelSlot, 1);
        }
        else
        {
            _ = CallText(args, PutPathSlot, path);
        }

        Complete(args, deferral);
    }

    private static void CancelDownload(nint operation)
    {
        const int CancelSlot = 18;
        _ = Call(operation, CancelSlot);
    }

    // The operation is held till the download ends, its handlers with it.
    private int DownloadMoved(nint operation, WebDownload download)
    {
        if (download.Cancelling == null)
        {
            return Ok;
        }

        const int TotalSlot = 12, ReceivedSlot = 13, PathSlot = 15, StateSlot = 16, ReasonSlot = 17;
        const int Interrupted = 1, Completed = 2;
        long total = GetLong(operation, TotalSlot, -1);
        download.Size = total >= 0 ? total : download.Size;
        download.Received = GetLong(operation, ReceivedSlot, download.Received);
        download.Path = GetText(operation, PathSlot) ?? download.Path;
        switch (GetInt(operation, StateSlot))
        {
            case Completed:
                download.Status = WebDownloadStatus.Done;
                break;
            case Interrupted:
                download.Error = DownloadErrorText(GetInt(operation, ReasonSlot));
                bool cancelled = download.Status == WebDownloadStatus.Cancelled || download.Error == null;
                download.Status = cancelled ? WebDownloadStatus.Cancelled : WebDownloadStatus.Failed;
                download.Error = cancelled ? null : download.Error;
                break;
        }

        if (download.Status is not (WebDownloadStatus.Asking or WebDownloadStatus.Running))
        {
            download.Cancelling = null;
            Release(operation);
        }

        _events.DownloadChanged(download);
        Tell(NativeViewNews.Changed);
        return Ok;
    }

    // COREWEBVIEW2_DOWNLOAD_INTERRUPT_REASON in words; null for one the person or the app chose.
    private static string? DownloadErrorText(int reason) => reason switch
    {
        >= 1 and <= 11 => "The file couldn't be saved.",
        >= 12 and <= 16 => "The connection was lost.",
        >= 17 and <= 25 => "The site didn't send the file.",
        26 or 27 or 28 => null, // cancelled, the app closing, paused
        _ => "The download stopped.",
    };

    // Permissions --------------------------------------------------------------------------------------------------

    private int PermissionRequested(nint sender, nint args)
    {
        const int UriSlot = 3, KindSlot = 4, ByUserSlot = 5, PutStateSlot = 7, DeferralSlot = 8;
        const int Allow = 1, Deny = 2;
        WebPermission kind = PermissionOf(GetInt(args, KindSlot));
        if ((_settings.Permissions & kind) == 0)
        {
            _ = CallInt(args, PutStateSlot, Deny);
            return Ok;
        }

        if ((_settings.Asks & WebAsks.Permissions) == 0)
        {
            _ = CallInt(args, PutStateSlot, Allow);
            return Ok;
        }

        nint deferral = Defer(args, DeferralSlot);
        var request = new WebPermissionRequest(
            GetText(args, UriSlot) ?? "", kind, GetInt(args, ByUserSlot) != 0, allow =>
            {
                _ = CallInt(args, PutStateSlot, allow ? Allow : Deny);
                Complete(args, deferral);
            });
        _events.PermissionRequested(request);
        Tell(NativeViewNews.Changed);
        return Ok;
    }

    // COREWEBVIEW2_PERMISSION_KIND as ours.
    private static WebPermission PermissionOf(int kind) => kind switch
    {
        1 => WebPermission.Microphone,
        2 => WebPermission.Camera,
        3 => WebPermission.Location,
        4 => WebPermission.Notifications,
        6 => WebPermission.ClipboardRead,
        _ => WebPermission.Other,
    };

    // Certificates and signing in ----------------------------------------------------------------------------------

    private int CertificateError(nint sender, nint args)
    {
        const int StatusSlot = 3, UriSlot = 4, CertificateSlot = 5, PutActionSlot = 7, DeferralSlot = 8;
        const int AlwaysAllow = 0, Cancel = 1;
        if ((_settings.Asks & WebAsks.CertificateErrors) == 0)
        {
            _ = CallInt(args, PutActionSlot, Cancel);
            return Ok;
        }

        string? subject = null, issuer = null;
        nint certificate = GetPointer(args, CertificateSlot);
        if (certificate != 0)
        {
            const int SubjectSlot = 3, IssuerSlot = 4;
            subject = GetText(certificate, SubjectSlot);
            issuer = GetText(certificate, IssuerSlot);
            Release(certificate);
        }

        string problem = ErrorText(GetInt(args, StatusSlot)) ?? "The site's certificate isn't valid.";
        nint deferral = Defer(args, DeferralSlot);
        var error = new WebCertificateError(
            GetText(args, UriSlot) ?? "", problem, subject, issuer, goOn =>
            {
                _ = CallInt(args, PutActionSlot, goOn ? AlwaysAllow : Cancel);
                Complete(args, deferral);
            });
        _events.CertificateError(error);
        Tell(NativeViewNews.Changed);
        return Ok;
    }

    private int SignInRequested(nint sender, nint args)
    {
        const int UriSlot = 3, ChallengeSlot = 4, ResponseSlot = 5, CancelSlot = 7, DeferralSlot = 8;
        nint deferral = Defer(args, DeferralSlot);
        string realm = WebSignInRequest.RealmOf(GetText(args, ChallengeSlot) ?? "");
        var request = new WebSignInRequest(
            GetText(args, UriSlot) ?? "", realm, (name, password) =>
            {
                nint response = name != null ? GetPointer(args, ResponseSlot) : 0;
                if (response != 0)
                {
                    const int PutNameSlot = 4, PutPasswordSlot = 6;
                    _ = CallText(response, PutNameSlot, name!);
                    _ = CallText(response, PutPasswordSlot, password!);
                    Release(response);
                }
                else
                {
                    _ = CallInt(args, CancelSlot, 1);
                }

                Complete(args, deferral);
            });
        _events.SignInRequested(request);
        Tell(NativeViewNews.Changed);
        return Ok;
    }

    // The context menu ---------------------------------------------------------------------------------------------

    // A right click: what's under it and the engine's commands for it go to the app's own menu, and the command it
    // picks, if one, runs.
    private int ContextMenuRequested(nint sender, nint args)
    {
        const int ItemsSlot = 3, TargetSlot = 4, LocationSlot = 5, PutCommandSlot = 6, HandledSlot = 8;
        const int DeferralSlot = 10;
        _ = CallInt(args, HandledSlot, 1);
        nint target = GetPointer(args, TargetSlot);
        if (target == 0)
        {
            return Ok;
        }

        (WebMenuTarget kind, string? link, string? source, string? selection) = TargetOf(target);
        Release(target);
        nint items = GetPointer(args, ItemsSlot);
        var commands = new List<WebMenuCommand>();
        if (items != 0)
        {
            AddCommands(items, commands);
            Release(items);
        }

        NativePoint at = default;
        _ = ((delegate* unmanaged[Stdcall]<nint, NativePoint*, int>)Slot(args, LocationSlot))(args, &at);
        float scale = _window.Scale;
        float x = _placedAt.X + (at.X / scale), y = _placedAt.Y + (at.Y / scale);
        nint deferral = Defer(args, DeferralSlot);
        var menu = new WebContextMenu(
            x, y, kind, link, source, selection, commands, command =>
            {
                if (command >= 0)
                {
                    _ = CallInt(args, PutCommandSlot, command);
                }

                Complete(args, deferral);
            });
        _events.ContextMenuRequested(menu);
        Tell(NativeViewNews.Changed);
        return Ok;
    }

    private static (WebMenuTarget Kind, string? Link, string? Source, string? Selection) TargetOf(nint target)
    {
        const int KindSlot = 3, EditableSlot = 4, HasLinkSlot = 8, LinkSlot = 9, HasSourceSlot = 12, SourceSlot = 13;
        const int HasSelectionSlot = 14, SelectionSlot = 15;
        const int Image = 1, SelectedText = 2, Audio = 3, Video = 4;
        WebMenuTarget kind = GetInt(target, KindSlot) switch
        {
            Image => WebMenuTarget.Image,
            SelectedText => WebMenuTarget.Selection,
            Audio or Video => WebMenuTarget.Media,
            _ => WebMenuTarget.Page,
        };
        if (GetInt(target, EditableSlot) != 0)
        {
            kind |= WebMenuTarget.Editable;
        }

        string? link = GetInt(target, HasLinkSlot) != 0 ? GetText(target, LinkSlot) : null;
        if (link != null)
        {
            kind |= WebMenuTarget.Link;
        }

        string? source = GetInt(target, HasSourceSlot) != 0 ? GetText(target, SourceSlot) : null;
        string? selection = GetInt(target, HasSelectionSlot) != 0 ? GetText(target, SelectionSlot) : null;
        if (selection != null)
        {
            kind |= WebMenuTarget.Selection;
        }

        return (kind, link, source, selection);
    }

    // The engine's items, a submenu's own put in place of it between separators.
    private static void AddCommands(nint items, List<WebMenuCommand> commands)
    {
        const int CountSlot = 3, ItemSlot = 4;
        const int NameSlot = 3, LabelSlot = 4, IdSlot = 5, KindSlot = 8, EnabledSlot = 10, CheckedSlot = 12;
        const int ChildrenSlot = 13;
        const int Separator = 3, Submenu = 4;
        int count = GetInt(items, CountSlot);
        for (int index = 0; index < count; index++)
        {
            nint item = 0;
            var itemAt = (delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)Slot(items, ItemSlot);
            _ = itemAt(items, (uint)index, &item);
            if (item == 0)
            {
                continue;
            }

            int kind = GetInt(item, KindSlot);
            if (kind == Submenu && GetPointer(item, ChildrenSlot) is var children and not 0)
            {
                AddCommands(children, commands);
                Release(children);
            }
            else
            {
                string label = (GetText(item, LabelSlot) ?? "").Replace("&", "", StringComparison.Ordinal);
                commands.Add(new WebMenuCommand(
                    GetInt(item, IdSlot), GetText(item, NameSlot) ?? "", label, GetInt(item, EnabledSlot) != 0,
                    GetInt(item, CheckedSlot) != 0, kind == Separator));
            }

            Release(item);
        }
    }

    // What the page shows ------------------------------------------------------------------------------------------

    private int FullScreenChanged()
    {
        _events.FullScreenChanged(GetInt(_webView, GetFullScreenSlot) != 0);
        Tell(NativeViewNews.Changed);
        return Ok;
    }

    private int ZoomChanged()
    {
        double zoom = 1;
        _ = ((delegate* unmanaged[Stdcall]<nint, double*, int>)Slot(_controller, GetZoomSlot))(_controller, &zoom);
        _events.ZoomChanged(zoom);
        Tell(NativeViewNews.Changed);
        return Ok;
    }

    private int AudioChanged()
    {
        _events.AudioChanged(GetInt(_webView, GetMutedSlot) != 0, GetInt(_webView, GetPlayingSlot) != 0);
        Tell(NativeViewNews.Changed);
        return Ok;
    }

    // The icon's address now, and its image after, as PNG.
    private int FaviconChanged()
    {
        string? address = GetText(_webView, GetFaviconUriSlot);
        if (string.IsNullOrEmpty(address))
        {
            _events.FaviconChanged(null, null);
            Tell(NativeViewNews.Changed);
            return Ok;
        }

        const int Png = 0;
        nint got = NewHandler(FaviconGotHandler, (result, stream) =>
        {
            byte[]? png = (int)result == Ok && stream != 0 ? ReadStream(stream) : null;
            if (!_closed)
            {
                _events.FaviconChanged(address, png);
                Tell(NativeViewNews.Changed);
            }

            return Ok;
        });
        _ = ((delegate* unmanaged[Stdcall]<nint, int, nint, int>)Slot(_webView, GetFaviconSlot))(_webView, Png, got);
        Release(got);
        return Ok;
    }

    private int FindChanged()
    {
        const int ActiveSlot = 3, CountSlot = 4;
        int matches = GetInt(_find, CountSlot);
        _events.FindChanged(matches, Math.Clamp(GetInt(_find, ActiveSlot, -1), 0, matches)); // from 1; -1 for none
        Tell(NativeViewNews.Changed);
        return Ok;
    }

    // The app's own pages ------------------------------------------------------------------------------------------

    private void ServeAppPages()
    {
        const int AllContexts = 0;
        string filter = WebViewSettings.AppOrigin + "*";
        fixed (char* chars = filter)
        {
            _ = ((delegate* unmanaged[Stdcall]<nint, char*, int, int>)Slot(_webView, AddResourceFilterSlot))(
                _webView, chars, AllContexts);
        }

        AddHandler(_webView, AddResourceSlot, ResourceHandler, ResourceRequested);
        _features |= WebViewFeatures.AppPages;
    }

    private int ResourceRequested(nint sender, nint args)
    {
        const int RequestSlot = 3, PutResponseSlot = 5;
        const int UriSlot = 3, MethodSlot = 5;
        nint request = GetPointer(args, RequestSlot);
        if (request == 0 || _environment == 0 || _settings.AppPages is not { } pages)
        {
            Release(request);
            return Ok;
        }

        string address = GetText(request, UriSlot) ?? "";
        string method = GetText(request, MethodSlot) ?? "GET";
        Release(request);
        if (!address.StartsWith(WebViewSettings.AppOrigin, StringComparison.OrdinalIgnoreCase))
        {
            return Ok;
        }

        string path = address[WebViewSettings.AppOrigin.Length..];
        int end = path.AsSpan().IndexOfAny('?', '#');
        path = Uri.UnescapeDataString(end >= 0 ? path[..end] : path);
        WebResource resource = pages(new WebResourceRequest(address, path, method)) ?? WebResource.NotFound();
        nint response = Respond(resource);
        if (response != 0)
        {
            _ = CallPointer(args, PutResponseSlot, response);
            Release(response);
        }

        return Ok;
    }

    // A response of the resource's bytes, its type and status, sent with no other headers.
    private nint Respond(WebResource resource)
    {
        byte[] bytes = resource.ReadAll();
        nint stream;
        fixed (byte* data = bytes)
        {
            stream = SHCreateMemStream(data, (uint)bytes.Length);
        }

        string reason = resource.Status == 200 ? "OK" : "Not Found";
        string headers = "Content-Type: " + resource.ContentType;
        nint response = 0;
        fixed (char* reasonText = reason)
        fixed (char* headerText = headers)
        {
            _ = ((delegate* unmanaged[Stdcall]<nint, nint, int, char*, char*, nint*, int>)Slot(
                _environment, CreateResponseSlot))(_environment, stream, resource.Status, reasonText, headerText,
                &response);
        }

        Release(stream);
        return response;
    }

    // What the app asks ----------------------------------------------------------------------------------------------

    public void Find(string text, bool matchCase)
    {
        const int StartSlot = 9, StopSlot = 12;
        if (_find == 0)
        {
            return;
        }

        if (text.Length == 0)
        {
            _findText = "";
            _ = Call(_find, StopSlot);
            return;
        }

        nint environment15 = _environment != 0 ? Query(_environment, Environment15) : 0;
        nint options = environment15 != 0 ? GetPointer(environment15, CreateFindOptionsSlot) : 0;
        Release(environment15);
        if (options == 0)
        {
            return;
        }

        const int PutTermSlot = 4, PutCaseSlot = 6, PutHighlightSlot = 8, PutNoDialogSlot = 12;
        _ = CallText(options, PutTermSlot, text);
        _ = CallInt(options, PutCaseSlot, matchCase ? 1 : 0);
        _ = CallInt(options, PutHighlightSlot, 1);
        _ = CallInt(options, PutNoDialogSlot, 1); // the app shows its own find bar
        _findText = text;
        nint started = NewHandler(FindStartedHandler, (_, _) => FindChanged());
        _ = CallPointers(_find, StartSlot, options, started);
        Release(started);
        Release(options);
    }

    public void FindNext(bool forward)
    {
        const int NextSlot = 10, PreviousSlot = 11;
        if (_find != 0 && _findText.Length > 0)
        {
            _ = Call(_find, forward ? NextSlot : PreviousSlot);
        }
    }

    public void SetZoom(double zoom)
    {
        if (_controller != 0)
        {
            _ = ((delegate* unmanaged[Stdcall]<nint, double, int>)Slot(_controller, PutZoomSlot))(_controller, zoom);
        }
    }

    public void Print()
    {
        const int SystemDialog = 1;
        nint webView16 = _webView != 0 ? Query(_webView, WebView16) : 0;
        if (webView16 != 0)
        {
            _ = CallInt(webView16, ShowPrintSlot, SystemDialog);
            Release(webView16);
            return;
        }

        RunScript("window.print()");
    }

    public void SaveAsPdf(string path)
    {
        nint webView7 = _webView != 0 ? Query(_webView, WebView7) : 0;
        if (webView7 == 0)
        {
            _events.PdfSaved(path, false);
            return;
        }

        nint saved = NewHandler(PdfHandler, (result, success) =>
        {
            if (!_closed)
            {
                _events.PdfSaved(path, (int)result == Ok && (int)success != 0);
                Tell(NativeViewNews.Changed);
            }

            return Ok;
        });
        fixed (char* chars = path)
        {
            _ = ((delegate* unmanaged[Stdcall]<nint, char*, nint, nint, int>)Slot(webView7, PrintToPdfSlot))(
                webView7, chars, 0, saved);
        }

        Release(saved);
        Release(webView7);
    }

    public void SetMuted(bool muted)
    {
        nint webView8 = _webView != 0 ? Query(_webView, WebView8) : 0;
        if (webView8 != 0)
        {
            _ = CallInt(webView8, PutMutedSlot, muted ? 1 : 0);
            Release(webView8);
        }
    }

    // Cookies and data -----------------------------------------------------------------------------------------------

    private nint CookieManager()
    {
        nint webView2 = _webView != 0 ? Query(_webView, WebView2) : 0;
        nint manager = webView2 != 0 ? GetPointer(webView2, GetCookieManagerSlot) : 0;
        Release(webView2);
        return manager;
    }

    public void ReadCookies(string? address)
    {
        const int GetCookiesSlot = 5;
        nint manager = CookieManager();
        if (manager == 0)
        {
            return;
        }

        nint read = NewHandler(CookiesHandler, (result, list) =>
        {
            List<WebCookie> cookies = (int)result == Ok && list != 0 ? CookiesOf(list) : [];
            if (!_closed)
            {
                _events.CookiesRead(cookies);
                Tell(NativeViewNews.Changed);
            }

            return Ok;
        });
        fixed (char* chars = address)
        {
            _ = CallPointers(manager, GetCookiesSlot, (nint)chars, read);
        }

        Release(read);
        Release(manager);
    }

    private static List<WebCookie> CookiesOf(nint list)
    {
        const int CountSlot = 3, ItemSlot = 4;
        const int NameSlot = 3, ValueSlot = 4, DomainSlot = 6, PathSlot = 7, ExpiresSlot = 8, HttpOnlySlot = 10;
        const int SecureSlot = 14, SessionSlot = 16;
        int count = GetInt(list, CountSlot);
        var cookies = new List<WebCookie>(count);
        for (int index = 0; index < count; index++)
        {
            nint cookie = 0;
            var cookieAt = (delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)Slot(list, ItemSlot);
            _ = cookieAt(list, (uint)index, &cookie);
            if (cookie == 0)
            {
                continue;
            }

            double expires = -1;
            _ = ((delegate* unmanaged[Stdcall]<nint, double*, int>)Slot(cookie, ExpiresSlot))(cookie, &expires);
            bool session = GetInt(cookie, SessionSlot) != 0;
            cookies.Add(new WebCookie(
                GetText(cookie, NameSlot) ?? "", GetText(cookie, ValueSlot) ?? "", GetText(cookie, DomainSlot) ?? "",
                GetText(cookie, PathSlot) ?? "/")
            {
                Expires = session ? null : DateTimeOffset.FromUnixTimeMilliseconds((long)(expires * 1000)),
                HttpOnly = GetInt(cookie, HttpOnlySlot) != 0,
                Secure = GetInt(cookie, SecureSlot) != 0,
            });
            Release(cookie);
        }

        return cookies;
    }

    public void SetCookie(WebCookie cookie)
    {
        const int CreateSlot = 3, AddSlot = 6;
        const int PutExpiresSlot = 9, PutHttpOnlySlot = 11, PutSecureSlot = 15;
        nint manager = CookieManager();
        if (manager == 0)
        {
            return;
        }

        nint made = 0;
        fixed (char* name = cookie.Name)
        fixed (char* value = cookie.Value)
        fixed (char* domain = cookie.Domain)
        fixed (char* path = cookie.Path)
        {
            _ = ((delegate* unmanaged[Stdcall]<nint, char*, char*, char*, char*, nint*, int>)Slot(manager, CreateSlot))(
                manager, name, value, domain, path, &made);
        }

        if (made != 0)
        {
            if (cookie.Expires is { } expires)
            {
                double seconds = expires.ToUnixTimeMilliseconds() / 1000.0;
                _ = ((delegate* unmanaged[Stdcall]<nint, double, int>)Slot(made, PutExpiresSlot))(made, seconds);
            }

            _ = CallInt(made, PutHttpOnlySlot, cookie.HttpOnly ? 1 : 0);
            _ = CallInt(made, PutSecureSlot, cookie.Secure ? 1 : 0);
            _ = CallPointer(manager, AddSlot, made);
            Release(made);
        }

        Release(manager);
    }

    public void DeleteCookies(string? name, string? address)
    {
        const int DeleteSlot = 8, DeleteAllSlot = 10;
        nint manager = CookieManager();
        if (manager == 0)
        {
            return;
        }

        if (name == null)
        {
            _ = Call(manager, DeleteAllSlot);
        }
        else
        {
            fixed (char* nameText = name)
            fixed (char* addressText = address)
            {
                _ = CallPointers(manager, DeleteSlot, (nint)nameText, (nint)addressText);
            }
        }

        Release(manager);
    }

    public void ClearData(WebData data)
    {
        const int ClearSlot = 10;
        nint webView13 = _webView != 0 ? Query(_webView, WebView13) : 0;
        nint profile = webView13 != 0 ? GetPointer(webView13, GetProfileSlot) : 0;
        nint profile2 = profile != 0 ? Query(profile, Profile2) : 0;
        Release(profile);
        Release(webView13);
        if (profile2 == 0)
        {
            _events.DataCleared();
            return;
        }

        nint cleared = NewHandler(ClearedHandler, (_, _) =>
        {
            if (!_closed)
            {
                _events.DataCleared();
                Tell(NativeViewNews.Changed);
            }

            return Ok;
        });
        _ = ((delegate* unmanaged[Stdcall]<nint, int, nint, int>)Slot(profile2, ClearSlot))(
            profile2, BrowsingDataOf(data), cleared);
        Release(cleared);
        Release(profile2);
    }

    // COREWEBVIEW2_BROWSING_DATA_KINDS for ours.
    private static int BrowsingDataOf(WebData data)
    {
        const int AllDomStorage = 0x20, Cookies = 0x40, DiskCache = 0x100, DownloadHistory = 0x200;
        const int Autofill = 0x400, Passwords = 0x800, BrowsingHistory = 0x1000, ServiceWorkers = 0x8000;
        const int CacheStorage = 0x10;
        int kinds = 0;
        kinds |= (data & WebData.Cookies) != 0 ? Cookies : 0;
        kinds |= (data & WebData.Cache) != 0 ? DiskCache | CacheStorage : 0;
        kinds |= (data & WebData.Storage) != 0 ? AllDomStorage | ServiceWorkers : 0;
        kinds |= (data & WebData.History) != 0 ? BrowsingHistory | DownloadHistory : 0;
        kinds |= (data & WebData.Autofill) != 0 ? Autofill | Passwords : 0;
        return kinds;
    }

    // Streams ---------------------------------------------------------------------------------------------------------

    private static long GetLong(nint instance, int slot, long fallback)
    {
        long value = fallback;
        var get = (delegate* unmanaged[Stdcall]<nint, long*, int>)Slot(instance, slot);
        return get(instance, &value) == Ok ? value : fallback;
    }

    // An IStream read to its end (ISequentialStream::Read is its fourth slot).
    private static byte[] ReadStream(nint stream)
    {
        const int ReadSlot = 3;
        using var bytes = new MemoryStream();
        byte* buffer = stackalloc byte[4096];
        while (true)
        {
            uint read = 0;
            int result = ((delegate* unmanaged[Stdcall]<nint, byte*, uint, uint*, int>)Slot(stream, ReadSlot))(
                stream, buffer, 4096, &read);
            if (read > 0)
            {
                bytes.Write(new ReadOnlySpan<byte>(buffer, (int)read));
            }

            if (result != Ok || read == 0)
            {
                break;
            }
        }

        return bytes.ToArray();
    }

    [LibraryImport("shlwapi.dll")]
    private static partial nint SHCreateMemStream(byte* data, uint size);

    private void ReleaseRequests()
    {
        Release(_find);
        _find = 0;
    }
}
