namespace GpuCs.Platform;

/// <summary>
/// Web views on macOS: not shown yet, so each reports it and the app goes on.
/// <para>The design. WKWebView, from WebKit.framework the system has, gives no frames to draw, so it's composed in
/// Core Animation layers (<see cref="NativeViewPresentation.Layered"/>): the window's Metal layer under it, the
/// WKWebView's layer, and a second Metal layer over it that the renderer draws what comes after the element into,
/// as Windows does with DirectComposition. The page's layer is masked to the element's rounded clip, its opacity and
/// transform set from the scene each frame inside one CATransaction with the Metal layers' present.</para>
/// <para>WKWebView is an NSView, so AppKit gives it the mouse, keys, the input method, the cursor and drags itself
/// once it's in the window's view tree (under the over layer's view, which passes hits through where the app draws
/// nothing); its accessibility elements join the window's as the element's children. Calls run on the main thread,
/// where AppKit wants them; its delegates' callbacks come back queued to the app's thread.</para>
/// </summary>
public sealed class MacWebViews : IWebViewHost
{
    // How each call of the engine contract maps to WKWebView (macOS 12 the oldest), for when it's written. The
    // delegates' callbacks hold their completion handler (a block, copied) till the app answers, as WebView2's
    // deferrals are held; a request still waiting as the view goes is answered no.
    //
    // Navigate, ShowHtml, GoBack, GoForward, Reload, Stop: loadRequest:, loadHTMLString:baseURL:, goBack, goForward,
    //   reload, stopLoading. RunScript: evaluateJavaScript:completionHandler:. PostMessage: the bridge's
    //   WKScriptMessageHandler named gpucs one way, evaluateJavaScript: calling the page's listeners the other.
    // SetDark: the view's appearance (darkAqua, aqua, or none for the window's).
    // NavigationStarting: WKNavigationDelegate decidePolicyForNavigationAction:, its navigationType giving the kind
    //   (BackForward, Reload, the rest New) and LinkActivated or FormSubmitted standing for a person's doing.
    //   NewWindowRequested: WKUIDelegate createWebViewWithConfiguration:, always nil (the link goes to the system's
    //   browser through Links.CanOpen, or nowhere). Address, title, loading and back or forward: key-value observing
    //   of URL, title, isLoading, canGoBack and canGoForward; failures from didFailProvisionalNavigation: and
    //   didFailNavigation:.
    // Downloads: decidePolicyForNavigationResponse: answering download for what can't be shown (and
    //   navigationAction:didBecomeDownload: for a download link), then WKDownloadDelegate
    //   decideDestinationUsingResponse:suggestedFilename:completionHandler: held for SaveTo (nil cancels), the
    //   download's NSProgress observed for Received and Size, downloadDidFinish: and didFailWithError: for the end,
    //   cancel: for Cancel.
    // Permissions: WKUIDelegate requestMediaCapturePermissionForOrigin:initiatedByFrame:type:decisionHandler: for the
    //   camera and microphone (grant or deny). WKWebView asks nothing of the app for location, notifications or the
    //   clipboard: location and notifications are refused (they aren't offered), reading the clipboard is the
    //   engine's own paste prompt.
    // CertificateError and SignInRequested: WKNavigationDelegate didReceiveAuthenticationChallenge:, server trust
    //   failing SecTrustEvaluateWithError the one (useCredential with credentialForTrust: goes on, cancel refuses;
    //   subject and issuer from SecCertificateCopySubjectSummary over the chain), HTTP basic or digest the other
    //   (credentialWithUser:password:persistence: for the session only).
    // ContextMenuRequested: no delegate on macOS: the view's willOpenMenu:withEvent: hands over the engine's NSMenu,
    //   its items' identifiers (WKMenuItemIdentifierCopy, ...OpenLink, ...DownloadImage) as the commands' names; what
    //   is under the click comes from a contextmenu listener in the bridge script just before (link, image, media,
    //   selection, editable). The NSMenu is emptied so the app's shows; Run sends the item's action to its target.
    // AppPages: a WKURLSchemeHandler for gpucs-app set on the configuration; startURLSchemeTask: answers with
    //   didReceiveResponse:, didReceiveData: and didFinish (a custom scheme is a secure context there). StartScript:
    //   a WKUserScript at document start, forMainFrameOnly. UserAgent: customUserAgent.
    // Find: findString:withConfiguration:completionHandler: (caseSensitive, backwards, wraps). WKFindResult says only
    //   whether one was found, so FindChanged reports 1 or 0 matches and the active one isn't known.
    // Zoom: pageZoom, observed for ZoomChanged. Print: printOperationWithPrintInfo:, run modal for the window.
    //   SaveAsPdf: createPDFWithConfiguration:completionHandler:, its data written to the path.
    // Mute and whether the page plays sound: no public call, so Features leaves Mute out.
    // FullScreenChanged: elementFullscreenEnabled on the preferences, fullscreenState observed (macOS 13).
    // FaviconChanged: no call either: the bridge script reports the page's link rel=icon and the view fetches it
    //   through the page's data store.
    // Cookies: the data store's httpCookieStore, getAllCookies:, setCookie:, deleteCookie:. ClearData:
    //   WKWebsiteDataStore removeDataOfTypes:modifiedSince: with distantPast (cookies; disk, memory and offline
    //   caches; local and session storage, IndexedDB, service workers).
    // History: backForwardList (backList, currentItem, forwardList) is the engine's; the state follows the same
    //   events as on the other systems, and GoTo is goToBackForwardListItem:.
    // PageCrashed: webViewWebContentProcessDidTerminate:. There's no browser process to lose, so Failed isn't heard.

    /// <inheritdoc/>
    public IWebView? CreateWebView(IWebViewEvents events, WebViewSettings settings, out string? unavailable)
    {
        unavailable = "Web pages can't be shown on macOS yet.";
        return null;
    }
}
