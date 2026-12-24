using System.Runtime.InteropServices;
using System.Globalization;
using CushtyUI.Platform.Linux;

namespace CushtyUI.Platform.Cocoa;

// What a page may do and what it says: each navigation and new window asked of the app as WebKit's delegates hear
// them, the address, title, loading and history it observes, messages both ways, and the app's own pages.
internal sealed unsafe partial class CocoaWebView
{
    // The view's own script, in a world of its own the page can't see: what's under a right click, and the page's
    // icon once it's loaded, both told to the view through its own handler.
    private const string ViewScript = """
        (() => {
          const host = window.webkit && window.webkit.messageHandlers && window.webkit.messageHandlers.cushtyuiView;
          if (!host) return;
          const selected = () => {
            const field = document.activeElement;
            if (field && typeof field.selectionStart === 'number' && field.selectionStart !== field.selectionEnd)
              return field.value.substring(field.selectionStart, field.selectionEnd);
            return String(getSelection());
          };
          addEventListener('contextmenu', e => {
            const at = e.target instanceof Element ? e.target : null;
            const link = at && at.closest('a[href]');
            const media = at && at.closest('img, video, audio');
            const editable = at && (at.isContentEditable || at.closest('input, textarea'));
            const text = selected();
            let target = 0;
            if (link) target |= 1;
            if (media) target |= media.tagName === 'IMG' ? 2 : 4;
            if (text) target |= 8;
            if (editable) target |= 16;
            const source = media ? (media.currentSrc || media.src || '') : '';
            host.postMessage(['menu', target, link ? link.href : '', source, text].join('\n'));
          }, true);
          let told = null;
          const icon = () => {
            const named = document.querySelector('link[rel~="icon" i]');
            const address = named ? named.href
              : (location.protocol.startsWith('http') ? location.origin + '/favicon.ico' : '');
            if (address === told) return;
            told = address;
            const none = () => host.postMessage('icon\n' + (named ? address : '') + '\n');
            if (!address) { none(); return; }
            const image = new Image();
            image.onerror = none;
            image.onload = () => {
              try {
                const canvas = document.createElement('canvas');
                canvas.width = Math.min(image.naturalWidth || 64, 256);
                canvas.height = Math.min(image.naturalHeight || 64, 256);
                canvas.getContext('2d').drawImage(image, 0, 0, canvas.width, canvas.height);
                host.postMessage('icon\n' + address + '\n' + canvas.toDataURL('image/png').split(',')[1]);
              } catch (e) { none(); }
            };
            image.src = address;
          };
          addEventListener('load', icon);
        })();
        """;

    private const string BridgeName = "cushtyui", ViewName = "cushtyuiView";
    private const nint ObserveNew = 1; // NSKeyValueObservingOptionNew

    private static readonly string[] Observed = ["URL", "title", "loading", "canGoBack", "canGoForward"];

    private bool _observesFullScreen;
    private string? _iconShown;

    // The scripts, the bridge's handlers and the app's own scheme, on the configuration the view is made with.
    private void SetUpPage(nint configuration)
    {
        nint content = Objc.Send(configuration, Sel("userContentController"));
        nint viewWorld = Objc.Send(Objc.Class("WKContentWorld"), Sel("defaultClientWorld"));
        Objc.Call(content, Sel("addScriptMessageHandler:name:"), _delegate, Objc.String(BridgeName));
        Objc.Call(
            content, Sel("addScriptMessageHandler:contentWorld:name:"), _delegate, viewWorld, Objc.String(ViewName));
        AddScript(content, LinuxWebView.Bridge, 0);
        AddScript(content, ViewScript, viewWorld);
        if (_settings.StartScript is { } start)
        {
            AddScript(content, start, 0);
        }

        if (_settings.AppPages != null)
        {
            Objc.Call(configuration, Sel("setURLSchemeHandler:forURLScheme:"), _delegate, Objc.String("cushtyui-app"));
        }

        nint webpage = Objc.Send(configuration, Sel("defaultWebpagePreferences"));
        Objc.Call(webpage, Sel("setAllowsContentJavaScript:"), _settings.Scripts ? 1 : 0);
    }

    // A script run in the top frame before the page's own, each page; in the page's world, or the one given.
    private static void AddScript(nint content, string source, nint world)
    {
        const nint AtDocumentStart = 0, MainFrameOnly = 1;
        nint script = Objc.Send(Objc.Class("WKUserScript"), Sels.Alloc);
        script = world == 0
            ? Objc.Send(
                script, Sel("initWithSource:injectionTime:forMainFrameOnly:"), Objc.String(source), AtDocumentStart,
                MainFrameOnly)
            : Objc.Send(
                script, Sel("initWithSource:injectionTime:forMainFrameOnly:inContentWorld:"), Objc.String(source),
                AtDocumentStart, MainFrameOnly, world);
        Objc.Call(content, Sel("addUserScript:"), script);
        Objc.Release(ref script);
    }

    // The view's address, title, loading and history, observed (key-value observing) as they change.
    private void Observe()
    {
        foreach (string key in Observed)
        {
            _ = Objc.Send(_webView, Sel("addObserver:forKeyPath:options:context:"), _delegate, Objc.String(key),
                ObserveNew, 0);
        }

        _observesFullScreen = Objc.SendBool(_webView, Sels.RespondsTo, Sel("fullscreenState"));
        if (_observesFullScreen)
        {
            _ = Objc.Send(_webView, Sel("addObserver:forKeyPath:options:context:"), _delegate,
                Objc.String("fullscreenState"), ObserveNew, 0);
        }
    }

    private void StopObserving()
    {
        foreach (string key in Observed)
        {
            Objc.Call(_webView, Sel("removeObserver:forKeyPath:"), _delegate, Objc.String(key));
        }

        if (_observesFullScreen)
        {
            Objc.Call(_webView, Sel("removeObserver:forKeyPath:"), _delegate, Objc.String("fullscreenState"));
        }

        StopObservingDownloads();
    }

    // ---- The delegate, one a page: navigation, the page's UI and its messages, downloads, the app's scheme ---------

    private static nint DelegateClass()
    {
        if (s_delegateClass != 0)
        {
            return s_delegateClass;
        }

        nint type = Objc.NewClass("NSObject", "CushtyWebDelegate");
        foreach (string protocol in (ReadOnlySpan<string>)["WKNavigationDelegate", "WKUIDelegate",
            "WKScriptMessageHandler", "WKURLSchemeHandler", "WKDownloadDelegate"])
        {
            Objc.AddProtocol(type, protocol);
        }

        Objc.AddMethod(type, "userContentController:didReceiveScriptMessage:",
            (delegate* unmanaged<nint, nint, nint, nint, void>)&MessageFromPage, "v@:@@");
        Objc.AddMethod(type, "webView:decidePolicyForNavigationAction:decisionHandler:",
            (delegate* unmanaged<nint, nint, nint, nint, nint, void>)&DecideAction, "v@:@@@?");
        Objc.AddMethod(type, "webView:decidePolicyForNavigationResponse:decisionHandler:",
            (delegate* unmanaged<nint, nint, nint, nint, nint, void>)&DecideResponse, "v@:@@@?");
        Objc.AddMethod(type, "webView:didStartProvisionalNavigation:",
            (delegate* unmanaged<nint, nint, nint, nint, void>)&NavigationStarted, "v@:@@");
        Objc.AddMethod(type, "webView:didFinishNavigation:",
            (delegate* unmanaged<nint, nint, nint, nint, void>)&NavigationFinished, "v@:@@");
        Objc.AddMethod(type, "webView:didFailProvisionalNavigation:withError:",
            (delegate* unmanaged<nint, nint, nint, nint, nint, void>)&NavigationFailed, "v@:@@@");
        Objc.AddMethod(type, "webView:didFailNavigation:withError:",
            (delegate* unmanaged<nint, nint, nint, nint, nint, void>)&NavigationFailed, "v@:@@@");
        Objc.AddMethod(type, "webViewWebContentProcessDidTerminate:",
            (delegate* unmanaged<nint, nint, nint, void>)&PageEnded, "v@:@");
        Objc.AddMethod(type, "webView:createWebViewWithConfiguration:forNavigationAction:windowFeatures:",
            (delegate* unmanaged<nint, nint, nint, nint, nint, nint, nint>)&NewWindowAsked, "@@:@@@@");
        Objc.AddMethod(type, "webView:startURLSchemeTask:",
            (delegate* unmanaged<nint, nint, nint, nint, void>)&AppPageAsked, "v@:@@");
        Objc.AddMethod(type, "webView:stopURLSchemeTask:",
            (delegate* unmanaged<nint, nint, nint, nint, void>)&AppPageStopped, "v@:@@");
        Objc.AddMethod(type, "observeValueForKeyPath:ofObject:change:context:",
            (delegate* unmanaged<nint, nint, nint, nint, nint, nint, void>)&ValueChanged, "v@:@@@^v");
        AddRequests(type);
        Objc.Register(type);
        return s_delegateClass = type;
    }

    [UnmanagedCallersOnly]
    private static void MessageFromPage(nint self, nint selector, nint content, nint message)
    {
        if (Of(self) is not { } page)
        {
            return;
        }

        string name = Objc.Text(Objc.Send(message, Sel("name")));
        nint body = Objc.Send(message, Sel("body"));
        string text = Objc.SendBool(body, Sel("isKindOfClass:"), Objc.Class("NSString"))
            ? Objc.Text(body)
            : Objc.Text(Objc.Send(body, Sel("description")));
        if (name == BridgeName)
        {
            page._events.MessageReceived(text);
            page.Tell(NativeViewNews.Changed);
        }
        else if (name == ViewName)
        {
            page.ViewSaid(text);
        }
    }

    // What the view's own script says: a right click about to open the engine's menu, or the page's icon.
    private void ViewSaid(string text)
    {
        string[] parts = text.Split('\n', 5);
        if (parts[0] == "menu" && parts.Length == 5)
        {
            _ = int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int target);
            _menuTarget = (WebMenuTarget)target;
            _menuLink = parts[2].Length > 0 ? parts[2] : null;
            _menuSource = parts[3].Length > 0 ? parts[3] : null;
            _menuSelection = parts[4].Length > 0 ? parts[4] : null;
            return;
        }

        if (parts[0] != "icon" || parts.Length < 3 || parts[1] == _iconShown)
        {
            return;
        }

        _iconShown = parts[1];
        byte[]? png = null;
        if (parts[2].Length > 0)
        {
            png = new byte[parts[2].Length * 3 / 4];
            png = Convert.TryFromBase64String(parts[2], png, out int written) ? png[..written] : null;
        }

        _events.FaviconChanged(parts[1].Length > 0 ? parts[1] : null, png);
        Tell(NativeViewNews.Changed);
    }

    // A navigation: one in a new window is never opened in the view, the main frame's asked of the app, a frame's
    // held to the settings; a download the page asks for (a link's download attribute) goes where the app says.
    [UnmanagedCallersOnly]
    private static void DecideAction(nint self, nint selector, nint webView, nint action, nint handler)
    {
        const nint Cancel = 0, Allow = 1, Download = 2; // WKNavigationActionPolicy
        if (Of(self) is not { } page)
        {
            CocoaBlocks.Answer(handler, Cancel);
            return;
        }

        string address = AddressOf(Objc.Send(action, Sel("request")));
        nint type = Objc.Send(action, Sel("navigationType"));
        bool byUser = type is 0 or 1; // a link the person activated, a form they submitted
        nint frame = Objc.Send(action, Sel("targetFrame"));
        if (frame == 0)
        {
            CocoaBlocks.Answer(handler, Cancel);
            page.NewWindow(address, byUser);
            return;
        }

        if (Objc.SendBool(action, Sels.RespondsTo, Sel("shouldPerformDownload"))
            && Objc.SendBool(action, Sel("shouldPerformDownload")))
        {
            CocoaBlocks.Answer(handler, page.TakesDownloads ? Download : Cancel);
            return;
        }

        if (!Objc.SendBool(frame, Sel("isMainFrame")))
        {
            CocoaBlocks.Answer(handler, page._settings.Allows(address) ? Allow : Cancel);
            return;
        }

        WebNavigationKind kind = type switch
        {
            2 => WebNavigationKind.BackOrForward,
            3 => WebNavigationKind.Reload,
            _ => WebNavigationKind.New,
        };
        bool use = page.MayOpen(address, byUser, kind);
        CocoaBlocks.Answer(handler, use ? Allow : Cancel);
        page.Tell(NativeViewNews.Changed);
    }

    // A response: what the engine can't show, or a page's attachment, is downloaded.
    [UnmanagedCallersOnly]
    private static void DecideResponse(nint self, nint selector, nint webView, nint navigation, nint handler)
    {
        const nint Cancel = 0, Allow = 1, Download = 2; // WKNavigationResponsePolicy
        if (Of(self) is not { } page)
        {
            CocoaBlocks.Answer(handler, Cancel);
            return;
        }

        bool shown = Objc.SendBool(navigation, Sel("canShowMIMEType"));
        nint response = Objc.Send(navigation, Sel("response"));
        bool attachment = false;
        if (Objc.SendBool(response, Sels.RespondsTo, Sel("valueForHTTPHeaderField:")))
        {
            string disposition = Objc.Text(
                Objc.Send(response, Sel("valueForHTTPHeaderField:"), Objc.String("Content-Disposition")));
            attachment = disposition.StartsWith("attachment", StringComparison.OrdinalIgnoreCase);
        }

        if (Objc.SendBool(navigation, Sel("isForMainFrame")) && (!shown || attachment))
        {
            CocoaBlocks.Answer(handler, page.TakesDownloads ? Download : Cancel);
            return;
        }

        CocoaBlocks.Answer(handler, Allow);
    }

    private bool TakesDownloads => _settings.Downloads || (_settings.Asks & WebAsks.Downloads) != 0;

    [UnmanagedCallersOnly]
    private static void NavigationStarted(nint self, nint selector, nint webView, nint navigation)
    {
        if (Of(self) is { } page)
        {
            page._failed = false;
        }
    }

    [UnmanagedCallersOnly]
    private static void NavigationFinished(nint self, nint selector, nint webView, nint navigation)
    {
        if (Of(self) is { } page)
        {
            page._events.LoadingChanged(false, null);
            page.Tell(NativeViewNews.Changed);
        }
    }

    // A load that failed: said in words, unless it was stopped, turned into a download or refused by the app.
    [UnmanagedCallersOnly]
    private static void NavigationFailed(nint self, nint selector, nint webView, nint navigation, nint error)
    {
        if (Of(self) is not { } page)
        {
            return;
        }

        const nint Cancelled = -999, InterruptedByPolicy = 102; // NSURLErrorCancelled, WebKitErrorFrameLoad...
        nint code = Objc.Send(error, Sel("code"));
        string? words = code is Cancelled or InterruptedByPolicy
            ? null
            : Objc.Text(Objc.Send(error, Sel("localizedDescription")));
        page._failed = words != null;
        page._events.LoadingChanged(false, words);
        page.Tell(NativeViewNews.Changed);
    }

    [UnmanagedCallersOnly]
    private static void PageEnded(nint self, nint selector, nint webView)
    {
        if (Of(self) is { } page)
        {
            page._events.PageCrashed();
            page.Tell(NativeViewNews.Changed);
        }
    }

    // A script's window.open: no view is made for it.
    [UnmanagedCallersOnly]
    private static nint NewWindowAsked(
        nint self, nint selector, nint webView, nint configuration, nint action, nint features)
    {
        if (Of(self) is { } page)
        {
            string address = AddressOf(Objc.Send(action, Sel("request")));
            page.NewWindow(address, Objc.Send(action, Sel("navigationType")) == 0);
        }

        return 0;
    }

    private bool _failed;

    // The view's address, title, loading, history and full screen, as they change.
    [UnmanagedCallersOnly]
    private static void ValueChanged(nint self, nint selector, nint keyPath, nint target, nint change, nint context)
    {
        if (Of(self) is not { } page)
        {
            return;
        }

        if (target != page._webView)
        {
            page.ProgressChanged(target);
            return;
        }

        string key = Objc.Text(keyPath);
        nint view = page._webView;
        switch (key)
        {
            case "URL":
                page._events.AddressChanged(Objc.Text(Objc.Send(Objc.Send(view, Sel("URL")), Sel("absoluteString"))));
                break;
            case "title":
                page._events.TitleChanged(Objc.Text(Objc.Send(view, Sel("title"))));
                break;
            case "loading":
                bool loading = Objc.SendBool(view, Sel("isLoading"));
                if (loading || !page._failed)
                {
                    page._events.LoadingChanged(loading, null);
                }

                break;
            case "canGoBack" or "canGoForward":
                page._events.HistoryChanged(
                    Objc.SendBool(view, Sel("canGoBack")), Objc.SendBool(view, Sel("canGoForward")));
                break;
            case "fullscreenState":
                nint state = Objc.Send(view, Sel("fullscreenState"));
                page._events.FullScreenChanged(state is 1 or 2); // entering or in
                break;
        }

        page.Tell(NativeViewNews.Changed);
    }

    private static string AddressOf(nint request) =>
        Objc.Text(Objc.Send(Objc.Send(request, Sel("URL")), Sel("absoluteString")));

    // ---- The app's own pages ---------------------------------------------------------------------------------------

    // A page of the app's own address, answered from its C# at once.
    [UnmanagedCallersOnly]
    private static void AppPageAsked(nint self, nint selector, nint webView, nint task)
    {
        nint request = Objc.Send(task, Sel("request"));
        nint url = Objc.Send(request, Sel("URL"));
        string address = Objc.Text(Objc.Send(url, Sel("absoluteString")));
        string method = Objc.Text(Objc.Send(request, Sel("HTTPMethod")));
        WebResource? resource = null;
        if (Of(self) is { _settings.AppPages: { } pages }
            && address.StartsWith(WebViewSettings.AppOrigin, StringComparison.OrdinalIgnoreCase))
        {
            string path = address[WebViewSettings.AppOrigin.Length..];
            int end = path.AsSpan().IndexOfAny('?', '#');
            path = Uri.UnescapeDataString(end >= 0 ? path[..end] : path);
            resource = pages(new WebResourceRequest(address, path, method.Length > 0 ? method : "GET"));
        }

        resource ??= WebResource.NotFound();
        byte[] bytes = resource.ReadAll();
        nint headers = Dictionary(
            ("Content-Type", resource.ContentType),
            ("Content-Length", bytes.Length.ToString(CultureInfo.InvariantCulture)));
        nint response = Objc.Send(Objc.Class("NSHTTPURLResponse"), Sels.Alloc);
        response = Objc.Send(response, Sel("initWithURL:statusCode:HTTPVersion:headerFields:"), url, resource.Status,
            Objc.String("HTTP/1.1"), headers);
        Objc.Call(task, Sel("didReceiveResponse:"), response);
        Objc.Release(ref response);
        fixed (byte* data = bytes)
        {
            nint body = Objc.Send(Objc.Class("NSData"), Sel("dataWithBytes:length:"), (nint)data, bytes.Length);
            Objc.Call(task, Sel("didReceiveData:"), body);
        }

        Objc.Call(task, Sel("didFinish"));
    }

    [UnmanagedCallersOnly]
    private static void AppPageStopped(nint self, nint selector, nint webView, nint task)
    {
        // Each is answered as it's asked: there's none still going to stop.
    }

    // An NSDictionary of strings, autoreleased.
    private static nint Dictionary(params ReadOnlySpan<(string Key, string Value)> pairs)
    {
        nint* keys = stackalloc nint[pairs.Length];
        nint* values = stackalloc nint[pairs.Length];
        for (int i = 0; i < pairs.Length; i++)
        {
            keys[i] = Objc.String(pairs[i].Key);
            values[i] = Objc.String(pairs[i].Value);
        }

        return Objc.Send(
            Objc.Class("NSDictionary"), Sel("dictionaryWithObjects:forKeys:count:"), (nint)values, (nint)keys,
            pairs.Length);
    }

    // ---- The app's answers ---------------------------------------------------------------------------------------

    // Whether a page may open in the view: one the settings allow and the app lets through. One of the app's own
    // schemes is told to the app and opened nowhere; a mail link the person clicked goes to the mail app.
    private bool MayOpen(string address, bool byUser, WebNavigationKind kind)
    {
        bool allowed = _settings.Allows(address);
        bool asked = allowed || _settings.IsOwnScheme(address);
        if (asked && _events.NavigationStarting(address, byUser, kind) && allowed)
        {
            return true;
        }

        if (!asked && byUser && address.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
        {
            _ = CocoaWindow.OpenUrl(address);
        }

        return false;
    }

    // A new window is never opened: the app takes it, or a web or mail address the person clicked goes to the
    // system's browser.
    private void NewWindow(string address, bool byUser)
    {
        if (!_events.NewWindowRequested(address) && byUser && Links.CanOpen(address))
        {
            _ = CocoaWindow.OpenUrl(address);
        }

        Tell(NativeViewNews.Changed);
    }

    // ---- What the app asks ---------------------------------------------------------------------------------------

    public void Navigate(string address)
    {
        if (_closed)
        {
            return;
        }

        nint pool = Objc.PoolPush();
        nint url = Objc.Send(Objc.Class("NSURL"), Sel("URLWithString:"), Objc.String(address));
        if (url == 0)
        {
            CocoaApp.RunSoon(() =>
            {
                _events.LoadingChanged(false, "That isn't an address a page can be opened at.");
                Tell(NativeViewNews.Changed);
            });
        }
        else if (_settings.Files && Objc.SendBool(url, Sel("isFileURL")))
        {
            nint folder = Objc.Send(url, Sel("URLByDeletingLastPathComponent"));
            _ = Objc.Send(_webView, Sel("loadFileURL:allowingReadAccessToURL:"), url, folder);
        }
        else
        {
            nint request = Objc.Send(Objc.Class("NSURLRequest"), Sel("requestWithURL:"), url);
            _ = Objc.Send(_webView, Sel("loadRequest:"), request);
        }

        Objc.PoolPop(pool);
    }

    public void ShowHtml(string html)
    {
        if (_closed)
        {
            return;
        }

        nint pool = Objc.PoolPush();
        _ = Objc.Send(_webView, Sel("loadHTMLString:baseURL:"), Objc.String(html), 0);
        Objc.PoolPop(pool);
    }

    public void GoBack() => CallView("goBack");

    public void GoForward() => CallView("goForward");

    public void Reload() => CallView("reload");

    public void Stop() => CallView("stopLoading");

    private void CallView(string selector)
    {
        if (!_closed)
        {
            _ = Objc.Send(_webView, Sel(selector));
        }
    }

    public void PostMessage(ReadOnlySpan<char> text) =>
        RunScript("window.__cushtyui && window.__cushtyui(" + LinuxWebView.ScriptString(text) + ");");

    public void RunScript(string script)
    {
        if (_closed)
        {
            return;
        }

        nint pool = Objc.PoolPush();
        Objc.Call(_webView, Sel("evaluateJavaScript:completionHandler:"), Objc.String(script), 0);
        Objc.PoolPop(pool);
    }

    // The page's light or dark (prefers-color-scheme) follows the view's appearance: dark, light, or the window's.
    public void SetDark(bool? dark)
    {
        if (_webView == 0)
        {
            return;
        }

        nint appearance = 0;
        if (dark is { } isDark)
        {
            nint name = Objc.Constant(Objc.AppKit, isDark ? "NSAppearanceNameDarkAqua" : "NSAppearanceNameAqua");
            appearance = Objc.Send(Objc.Class("NSAppearance"), Sel("appearanceNamed:"), name);
        }

        Objc.Call(_webView, Sel("setAppearance:"), appearance);
    }
}
