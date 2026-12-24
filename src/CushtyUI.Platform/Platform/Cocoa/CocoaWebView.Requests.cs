using System.Runtime.InteropServices;
using CushtyUI.Platform.Linux;

namespace CushtyUI.Platform.Cocoa;

// What a page asks of the app: a certificate that fails, a site's sign-in, the camera or microphone, a download and
// where it goes, and the app's own menu for a right click. Each handler WebKit gives is held (copied) till the app
// answers; one still waiting as the view goes is answered no.
internal sealed unsafe partial class CocoaWebView
{
    private readonly Dictionary<nint, Action<nint>> _waiting = [];
    private readonly Dictionary<nint, Download> _downloads = []; // by the WKDownload, and by its NSProgress
    private WebMenuTarget _menuTarget;
    private string? _menuLink, _menuSource, _menuSelection;
    private static Dictionary<string, string>? s_menuNames;

    private static void AddRequests(nint type)
    {
        Objc.AddMethod(type, "webView:didReceiveAuthenticationChallenge:completionHandler:",
            (delegate* unmanaged<nint, nint, nint, nint, nint, void>)&Challenged, "v@:@@@?");
        Objc.AddMethod(type, "webView:requestMediaCapturePermissionForOrigin:initiatedByFrame:type:decisionHandler:",
            (delegate* unmanaged<nint, nint, nint, nint, nint, nint, nint, void>)&MediaAsked, "v@:@@@q@?");
        Objc.AddMethod(type, "webView:navigationAction:didBecomeDownload:",
            (delegate* unmanaged<nint, nint, nint, nint, nint, void>)&BecameDownload, "v@:@@@");
        Objc.AddMethod(type, "webView:navigationResponse:didBecomeDownload:",
            (delegate* unmanaged<nint, nint, nint, nint, nint, void>)&BecameDownload, "v@:@@@");
        Objc.AddMethod(type, "download:decideDestinationUsingResponse:suggestedFilename:completionHandler:",
            (delegate* unmanaged<nint, nint, nint, nint, nint, nint, void>)&DownloadPlaced, "v@:@@@@?");
        Objc.AddMethod(type, "downloadDidFinish:",
            (delegate* unmanaged<nint, nint, nint, void>)&DownloadFinished, "v@:@");
        Objc.AddMethod(type, "download:didFailWithError:resumeData:",
            (delegate* unmanaged<nint, nint, nint, nint, nint, void>)&DownloadFailed, "v@:@@@");
    }

    // A handler kept for the app's answer, refused with refuse if the view goes first.
    private nint Wait(nint handler, Action<nint> refuse)
    {
        nint held = CocoaBlocks.Hold(handler);
        _waiting[held] = refuse;
        return held;
    }

    // Whether the handler still waits, let go of now: the answer goes to it once.
    private bool Answered(nint held) => _waiting.Remove(held);

    private static void LetGo(nint held) => Objc.Release(ref held);

    private void RefuseWaiting()
    {
        foreach ((nint held, Action<nint> refuse) in _waiting)
        {
            refuse(held);
            LetGo(held);
        }

        _waiting.Clear();
    }

    // ---- Certificates and sign-in --------------------------------------------------------------------------------

    [UnmanagedCallersOnly]
    private static void Challenged(nint self, nint selector, nint webView, nint challenge, nint handler)
    {
        const nint UseCredential = 0, Default = 1, Cancel = 2; // NSURLSessionAuthChallengeDisposition
        nint space = Objc.Send(challenge, Sel("protectionSpace"));
        string method = Objc.Text(Objc.Send(space, Sel("authenticationMethod")));
        string address = Objc.Text(Objc.Send(space, Sel("protocol"))) + "://"
            + Objc.Text(Objc.Send(space, Sel("host")));
        if (Of(self) is not { } page)
        {
            CocoaBlocks.Answer(handler, Cancel, 0);
            return;
        }

        if (method == "NSURLAuthenticationMethodServerTrust")
        {
            nint trust = Objc.Send(space, Sel("serverTrust"));
            if (Security.Trusted(trust, out string problem))
            {
                CocoaBlocks.Answer(handler, Default, 0);
                return;
            }

            if ((page._settings.Asks & WebAsks.CertificateErrors) == 0)
            {
                CocoaBlocks.Answer(handler, Cancel, 0);
                return;
            }

            nint held = page.Wait(handler, waiting => CocoaBlocks.Answer(waiting, Cancel, 0));
            nint kept = Objc.Retain(trust);
            (string? subject, string? issuer) = Security.Names(trust);
            page._events.CertificateError(new WebCertificateError(address, problem, subject, issuer, goOn =>
            {
                if (page.Answered(held))
                {
                    nint credential = goOn
                        ? Objc.Send(Objc.Class("NSURLCredential"), Sel("credentialForTrust:"), kept)
                        : 0;
                    CocoaBlocks.Answer(held, goOn ? UseCredential : Cancel, credential);
                    LetGo(held);
                }

                LetGo(kept);
            }));
            page.Tell(NativeViewNews.Changed);
            return;
        }

        bool signIn = method is "NSURLAuthenticationMethodHTTPBasic" or "NSURLAuthenticationMethodHTTPDigest"
            or "NSURLAuthenticationMethodDefault";
        if (!signIn || (page._settings.Asks & WebAsks.SignIn) == 0)
        {
            CocoaBlocks.Answer(handler, Default, 0);
            return;
        }

        string realm = Objc.Text(Objc.Send(space, Sel("realm")));
        nint asked = page.Wait(handler, waiting => CocoaBlocks.Answer(waiting, Default, 0));
        page._events.SignInRequested(new WebSignInRequest(address, realm, (name, password) =>
        {
            if (!page.Answered(asked))
            {
                return;
            }

            nint pool = Objc.PoolPush();
            if (name == null)
            {
                CocoaBlocks.Answer(asked, Default, 0); // the site's own page for it
            }
            else
            {
                const nint ForSession = 1; // NSURLCredentialPersistenceForSession
                nint credential = Objc.Send(
                    Objc.Class("NSURLCredential"), Sel("credentialWithUser:password:persistence:"), Objc.String(name),
                    Objc.String(password ?? ""), ForSession);
                CocoaBlocks.Answer(asked, UseCredential, credential);
            }

            LetGo(asked);
            Objc.PoolPop(pool);
        }));
        page.Tell(NativeViewNews.Changed);
    }

    // ---- The camera and the microphone ---------------------------------------------------------------------------

    [UnmanagedCallersOnly]
    private static void MediaAsked(
        nint self, nint selector, nint webView, nint origin, nint frame, nint type, nint handler)
    {
        const nint Grant = 1, Deny = 2; // WKPermissionDecision
        if (Of(self) is not { } page)
        {
            CocoaBlocks.Answer(handler, Deny);
            return;
        }

        WebPermission kind = type switch
        {
            0 => WebPermission.Camera,
            1 => WebPermission.Microphone,
            _ => WebPermission.Camera | WebPermission.Microphone,
        };
        if ((page._settings.Permissions & kind) != kind)
        {
            CocoaBlocks.Answer(handler, Deny);
            return;
        }

        if ((page._settings.Asks & WebAsks.Permissions) == 0)
        {
            CocoaBlocks.Answer(handler, Grant);
            return;
        }

        string from = Objc.Text(Objc.Send(origin, Sel("protocol"))) + "://" + Objc.Text(Objc.Send(origin, Sel("host")));
        nint port = Objc.Send(origin, Sel("port"));
        if (port != 0)
        {
            from += ":" + port.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        nint held = page.Wait(handler, waiting => CocoaBlocks.Answer(waiting, Deny));
        page._events.PermissionRequested(new WebPermissionRequest(from, kind, false, allow =>
        {
            if (page.Answered(held))
            {
                CocoaBlocks.Answer(held, allow ? Grant : Deny);
                LetGo(held);
            }
        }));
        page.Tell(NativeViewNews.Changed);
    }

    // ---- Downloads -----------------------------------------------------------------------------------------------

    // A download, from its start till it ends: the app's view of it, and the engine's.
    private sealed class Download(nint download, nint progress)
    {
        public nint Engine = download, Progress = progress;
        public WebDownload? Shown;
        public bool Cancelled;
    }

    [UnmanagedCallersOnly]
    private static void BecameDownload(nint self, nint selector, nint webView, nint navigation, nint download)
    {
        if (Of(self) is { } page)
        {
            page.Follow(download);
        }
    }

    private void Follow(nint download)
    {
        Objc.Call(download, Sel("setDelegate:"), _delegate);
        nint progress = Objc.Retain(Objc.Send(download, Sel("progress")));
        var held = new Download(Objc.Retain(download), progress);
        _downloads[download] = held;
        _downloads[progress] = held;
        _ = Objc.Send(progress, Sel("addObserver:forKeyPath:options:context:"), _delegate,
            Objc.String("completedUnitCount"), ObserveNew, 0);
    }

    // Where it goes: the app's to say (WebAsks.Downloads), the downloads folder otherwise.
    [UnmanagedCallersOnly]
    private static void DownloadPlaced(
        nint self, nint selector, nint download, nint response, nint suggested, nint handler)
    {
        if (Of(self) is not { } page || page._downloads.GetValueOrDefault(download) is not { } held)
        {
            CocoaBlocks.Answer(handler, 0);
            return;
        }

        string address = AddressOf(Objc.Send(download, Sel("originalRequest")));
        string? mime = Objc.Send(response, Sel("MIMEType")) is var type and not 0 ? Objc.Text(type) : null;
        long expected = Objc.Send(response, Sel("expectedContentLength"));
        string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        string path = LinuxWebView.FreePath(folder, Objc.Text(suggested));
        bool asks = (page._settings.Asks & WebAsks.Downloads) != 0;
        var shown = new WebDownload(address, Path.GetFileName(path), mime, expected >= 0 ? expected : null, path)
        {
            Status = asks ? WebDownloadStatus.Asking : WebDownloadStatus.Running,
            Cancelling = _ => page.Cancel(held),
        };
        held.Shown = shown;
        if (asks)
        {
            nint waiting = page.Wait(handler, refused => CocoaBlocks.Answer(refused, 0));
            shown.Answer = (_, chosen) =>
            {
                if (!page.Answered(waiting))
                {
                    return;
                }

                held.Cancelled = chosen == null;
                CocoaBlocks.Answer(waiting, chosen == null ? 0 : FileUrl(chosen));
                LetGo(waiting);
            };
        }
        else
        {
            CocoaBlocks.Answer(handler, FileUrl(path));
        }

        page._events.DownloadStarted(shown);
        page.Tell(NativeViewNews.Changed);
    }

    // A file's URL for WebKit, which won't write over one there: what's there the app chose to replace.
    private static nint FileUrl(string path)
    {
        if (File.Exists(path))
        {
            File.Delete(path);
        }

        return Objc.Send(Objc.Class("NSURL"), Sel("fileURLWithPath:"), Objc.String(path));
    }

    private void Cancel(Download held)
    {
        held.Cancelled = true;
        if (held.Engine != 0)
        {
            Objc.Call(held.Engine, Sel("cancel:"), 0);
        }
    }

    private void ProgressChanged(nint progress)
    {
        if (_downloads.GetValueOrDefault(progress) is not { Shown: { } shown } held || held.Progress != progress)
        {
            return;
        }

        shown.Received = Objc.Send(progress, Sel("completedUnitCount"));
        long total = Objc.Send(progress, Sel("totalUnitCount"));
        shown.Size = total > 0 ? total : shown.Size;
        _events.DownloadChanged(shown);
        Tell(NativeViewNews.Changed);
    }

    [UnmanagedCallersOnly]
    private static void DownloadFinished(nint self, nint selector, nint download)
    {
        if (Of(self) is { } page)
        {
            page.Ended(download, null);
        }
    }

    [UnmanagedCallersOnly]
    private static void DownloadFailed(nint self, nint selector, nint download, nint error, nint resumeData)
    {
        if (Of(self) is { } page)
        {
            page.Ended(download, Objc.Text(Objc.Send(error, Sel("localizedDescription"))));
        }
    }

    private void Ended(nint download, string? error)
    {
        if (_downloads.GetValueOrDefault(download) is not { } held)
        {
            return;
        }

        if (held.Shown is { } shown)
        {
            shown.Status = (error, held.Cancelled) switch
            {
                (_, true) => WebDownloadStatus.Cancelled,
                (null, _) => WebDownloadStatus.Done,
                _ => WebDownloadStatus.Failed,
            };
            shown.Error = shown.Status == WebDownloadStatus.Failed ? error : null;
            if (shown.Status == WebDownloadStatus.Done)
            {
                shown.Received = shown.Size ?? shown.Received;
            }

            shown.Cancelling = null;
            shown.Answer = null;
            _events.DownloadChanged(shown);
            Tell(NativeViewNews.Changed);
        }

        Forget(held);
    }

    private void Forget(Download held)
    {
        _downloads.Remove(held.Engine);
        _downloads.Remove(held.Progress);
        Objc.Call(held.Progress, Sel("removeObserver:forKeyPath:"), _delegate, Objc.String("completedUnitCount"));
        Objc.Release(ref held.Progress);
        Objc.Release(ref held.Engine);
    }

    private void StopObservingDownloads()
    {
        foreach (Download held in _downloads.Values.Distinct().ToArray())
        {
            Cancel(held);
            Forget(held);
        }
    }

    // ---- The context menu ----------------------------------------------------------------------------------------

    // The engine's menu, about to open: emptied, so none shows, and its commands the app's own menu's
    // (WebAsks.ContextMenu); emptied too where the page has none (ContextMenu off), and left as it is otherwise.
    [UnmanagedCallersOnly]
    private static void WillOpenMenu(nint self, nint selector, nint menu, nint cocoaEvent)
    {
        Objc.CallSuper(self, Objc.Class("WKWebView"), selector, menu, cocoaEvent);
        if (Of(self) is not { } page)
        {
            return;
        }

        bool asks = (page._settings.Asks & WebAsks.ContextMenu) != 0;
        if (!asks && page._settings.ContextMenu)
        {
            return;
        }

        List<WebMenuCommand> commands = asks ? page.CommandsOf(menu) : [];
        Objc.Call(menu, Sel("removeAllItems"));
        Hide(menu);
        if (!asks)
        {
            return;
        }

        NSPoint inWindow = Objc.SendPoint(cocoaEvent, Sels.LocationInWindow);
        NSPoint at = Objc.SendPoint(page._window.View, Sels.ConvertPointFromView, inWindow, 0);
        page._events.ContextMenuRequested(new WebContextMenu(
            (float)at.X, (float)at.Y, page._menuTarget, page._menuLink, page._menuSource, page._menuSelection, commands,
            command =>
            {
                if (command >= 0 && command < commands.Count && commands[command].IsEnabled && !page._closed)
                {
                    page.Run(commands[command].Name);
                }
            }));
        page.Tell(NativeViewNews.Changed);
    }

    // AppKit adds items of its own after this (AutoFill, Services), so the emptied menu would still open: it's
    // closed as its tracking starts, before it's drawn.
    private static void Hide(nint menu)
    {
        nint modes = Objc.Send(
            Objc.Class("NSArray"), Sels.ArrayWithObject, Objc.Constant(Objc.AppKit, "NSEventTrackingRunLoopMode"));
        var later = (delegate* unmanaged<nint, nint, nint, nint, double, nint, void>)Objc.SendAddress;
        later(menu, Sel("performSelector:withObject:afterDelay:inModes:"), Sel("cancelTrackingWithoutAnimation"), 0,
            0, modes);
    }

    // The engine's items the view can run itself once its menu is gone, by their identifiers; separators kept
    // between them.
    private List<WebMenuCommand> CommandsOf(nint menu)
    {
        s_menuNames ??= MenuNames();
        var commands = new List<WebMenuCommand>();
        nint count = Objc.Send(menu, Sel("numberOfItems"));
        for (nint index = 0; index < count; index++)
        {
            nint item = Objc.Send(menu, Sel("itemAtIndex:"), index);
            if (Objc.SendBool(item, Sel("isSeparatorItem")))
            {
                if (commands.Count > 0 && !commands[^1].IsSeparator)
                {
                    commands.Add(new WebMenuCommand(commands.Count, "separator", "", true, false, true));
                }

                continue;
            }

            string identifier = Objc.Text(Objc.Send(item, Sel("identifier")));
            if (!s_menuNames.TryGetValue(identifier, out string? name))
            {
                continue;
            }

            commands.Add(new WebMenuCommand(
                commands.Count, name, Objc.Text(Objc.Send(item, Sel("title"))), Objc.SendBool(item, Sel("isEnabled")),
                Objc.Send(item, Sel("state")) == 1, false));
        }

        if (commands.Count > 0 && commands[^1].IsSeparator)
        {
            commands.RemoveAt(commands.Count - 1);
        }

        return commands;
    }

    // WebKit's identifiers for the items the view runs, as the system names them, to the commands' names.
    private static Dictionary<string, string> MenuNames()
    {
        string[] names =
        [
            "OpenLink", "OpenLinkInNewWindow", "DownloadLinkedFile", "CopyLink", "OpenImageInNewWindow",
            "DownloadImage", "CopyImage", "Copy", "Paste", "Cut", "Reload", "GoBack", "GoForward",
        ];
        var found = new Dictionary<string, string>();
        foreach (string name in names)
        {
            nint identifier = Objc.Constant(CocoaWebViews.WebKit, "WKMenuItemIdentifier" + name);
            found[identifier != 0 ? Objc.Text(identifier) : "WKMenuItemIdentifier" + name] = name;
        }

        return found;
    }

    // A command of the engine's menu, run by the view: a link opened, saved or copied, an editing command.
    private void Run(string name)
    {
        nint pool = Objc.PoolPush();
        switch (name)
        {
            case "OpenLink" when _menuLink != null:
                Navigate(_menuLink);
                break;
            case "OpenLinkInNewWindow" when _menuLink != null:
                NewWindow(_menuLink, byUser: true);
                break;
            case "OpenImageInNewWindow" when _menuSource != null:
                NewWindow(_menuSource, byUser: true);
                break;
            case "DownloadLinkedFile" when _menuLink != null:
                StartDownload(_menuLink);
                break;
            case "DownloadImage" when _menuSource != null:
                StartDownload(_menuSource);
                break;
            case "CopyLink" when _menuLink != null:
                CopyText(_menuLink);
                break;
            case "CopyImage" when _menuSource != null:
                CopyText(_menuSource);
                break;
            case "Copy" or "Paste" or "Cut":
                Objc.Call(_webView, Sel(name.ToLowerInvariant() + ":"), 0);
                break;
            case "Reload":
                Reload();
                break;
            case "GoBack":
                GoBack();
                break;
            case "GoForward":
                GoForward();
                break;
        }

        Objc.PoolPop(pool);
    }

    private void StartDownload(string address)
    {
        nint url = Objc.Send(Objc.Class("NSURL"), Sel("URLWithString:"), Objc.String(address));
        if (url == 0 || !TakesDownloads)
        {
            return;
        }

        nint request = Objc.Send(Objc.Class("NSURLRequest"), Sel("requestWithURL:"), url);
        nint started = CocoaBlocks.Make((delegate* unmanaged<nint, nint, void>)&DownloadMade, this);
        Objc.Call(_webView, Sel("startDownloadUsingRequest:completionHandler:"), request, started);
    }

    [UnmanagedCallersOnly]
    private static void DownloadMade(nint block, nint download)
    {
        if (CocoaBlocks.Take<CocoaWebView>(block) is { _closed: false } page && download != 0)
        {
            page.Follow(download);
        }
    }

    private static void CopyText(string text)
    {
        nint board = Objc.Send(Objc.Class("NSPasteboard"), Sel("generalPasteboard"));
        _ = Objc.Send(board, Sel("clearContents"));
        nint type = Objc.Constant(Objc.AppKit, "NSPasteboardTypeString");
        _ = Objc.Send(board, Sel("setString:forType:"), Objc.String(text), type);
    }

    // The Security framework's trust: whether a server's chain is trusted, and its names for the app.
    private static class Security
    {
        private static readonly nint Library =
            NativeLibrary.Load("/System/Library/Frameworks/Security.framework/Security");

        public static bool Trusted(nint trust, out string problem)
        {
            problem = "";
            if (trust == 0)
            {
                return false;
            }

            nint error = 0;
            var evaluate = (delegate* unmanaged<nint, nint*, byte>)NativeLibrary.GetExport(
                Library, "SecTrustEvaluateWithError");
            if (evaluate(trust, &error) != 0)
            {
                return true;
            }

            problem = error != 0 ? Objc.Text(Objc.Send(error, Sel("localizedDescription"))) : "untrusted";
            Objc.Release(ref error);
            return false;
        }

        // The certificate's subject and its issuer's (the next in the chain), as the system sums them up.
        public static (string? Subject, string? Issuer) Names(nint trust)
        {
            var chainOf = (delegate* unmanaged<nint, nint>)NativeLibrary.GetExport(
                Library, "SecTrustCopyCertificateChain");
            var summary = (delegate* unmanaged<nint, nint>)NativeLibrary.GetExport(
                Library, "SecCertificateCopySubjectSummary");
            nint chain = chainOf(trust);
            if (chain == 0)
            {
                return (null, null);
            }

            string? Name(nint index)
            {
                if (index >= Objc.Send(chain, Sels.Count))
                {
                    return null;
                }

                nint text = summary(Objc.Send(chain, Sels.ObjectAtIndex, index));
                string name = Objc.Text(text);
                Objc.Release(ref text);
                return name;
            }

            (string? Subject, string? Issuer) names = (Name(0), Name(1));
            Objc.Release(ref chain);
            return names;
        }
    }
}
