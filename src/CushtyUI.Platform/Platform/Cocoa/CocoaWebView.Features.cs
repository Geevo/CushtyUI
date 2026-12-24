using System.Runtime.InteropServices;
using System.Globalization;
using CushtyUI.Platform.Linux;

namespace CushtyUI.Platform.Cocoa;

// What the view does beyond showing pages: find, zoom, print and PDF, and the site data it keeps (cookies, caches,
// storage). WebKit answers each through a completion handler, a block made here.
internal sealed unsafe partial class CocoaWebView
{
    private string _found = "";
    private bool _foundMatchingCase;
    private int _matches, _active;

    // ---- Find ----------------------------------------------------------------------------------------------------

    // WebKit's find says only whether there's a match, so the page's text is counted by a script, and which match is
    // shown is counted here as the person steps through them.
    public void Find(string text, bool matchCase)
    {
        _found = text;
        _foundMatchingCase = matchCase;
        _matches = 0;
        _active = 0;
        if (_closed)
        {
            return;
        }

        if (text.Length == 0)
        {
            RunScript("getSelection().removeAllRanges()");
            _events.FindChanged(0, 0);
            Tell(NativeViewNews.Changed);
            return;
        }

        string needle = LinuxWebView.ScriptString(text);
        string lower = matchCase ? "" : ".toLowerCase()";
        string count = $"(() => {{ const t = (document.body ? document.body.innerText : ''){lower}, ";
        count += $"n = {needle}{lower}; let c = 0; ";
        count += "for (let i = t.indexOf(n); i >= 0; i = t.indexOf(n, i + n.length)) c++; return c; })()";
        nint pool = Objc.PoolPush();
        nint counted = CocoaBlocks.Make((delegate* unmanaged<nint, nint, nint, void>)&Counted, new Search(this, text));
        Objc.Call(_webView, Sel("evaluateJavaScript:completionHandler:"), Objc.String(count), counted);
        Objc.PoolPop(pool);
        Step(forward: true);
    }

    private sealed record Search(CocoaWebView Page, string Text);

    [UnmanagedCallersOnly]
    private static void Counted(nint block, nint result, nint error)
    {
        if (CocoaBlocks.Take<Search>(block) is not { Page: { _closed: false } page } search
            || search.Text != page._found)
        {
            return;
        }

        page._matches = result != 0 ? (int)Objc.SendDouble(result, Sel("doubleValue")) : 0;
        page._active = page._matches == 0 ? 0 : Math.Clamp(page._active, 1, page._matches);
        page._events.FindChanged(page._matches, page._active);
        page.Tell(NativeViewNews.Changed);
    }

    public void FindNext(bool forward)
    {
        if (_found.Length == 0 || _closed)
        {
            return;
        }

        if (_matches > 0)
        {
            _active = forward ? (_active % _matches) + 1 : ((_active + _matches - 2) % _matches) + 1;
            _events.FindChanged(_matches, _active);
            Tell(NativeViewNews.Changed);
        }

        Step(forward);
    }

    // The next match shown and selected, wrapping round the page.
    private void Step(bool forward)
    {
        nint pool = Objc.PoolPush();
        nint configuration = Objc.Send(Objc.Send(Objc.Class("WKFindConfiguration"), Sels.Alloc), Sels.Init);
        Objc.Call(configuration, Sel("setCaseSensitive:"), _foundMatchingCase ? 1 : 0);
        Objc.Call(configuration, Sel("setBackwards:"), forward ? 0 : 1);
        Objc.Call(configuration, Sel("setWraps:"), 1);
        nint done = CocoaBlocks.Make((delegate* unmanaged<nint, nint, void>)&Stepped, new Search(this, _found));
        Objc.Call(_webView, Sel("findString:withConfiguration:completionHandler:"), Objc.String(_found), configuration,
            done);
        Objc.Release(ref configuration);
        Objc.PoolPop(pool);
    }

    [UnmanagedCallersOnly]
    private static void Stepped(nint block, nint result)
    {
        if (CocoaBlocks.Take<Search>(block) is not { Page: { _closed: false } page } search
            || search.Text != page._found)
        {
            return;
        }

        bool found = result != 0 && Objc.SendBool(result, Sel("matchFound"));
        if (!found && page._matches != 0)
        {
            page._matches = 0;
            page._active = 0;
            page._events.FindChanged(0, 0);
            page.Tell(NativeViewNews.Changed);
        }
        else if (found && page._active == 0)
        {
            page._active = 1;
            page._events.FindChanged(Math.Max(page._matches, 1), 1);
            page.Tell(NativeViewNews.Changed);
        }
    }

    // ---- Zoom, print, PDF ----------------------------------------------------------------------------------------

    public void SetZoom(double zoom)
    {
        if (_closed)
        {
            return;
        }

        Objc.Call(_webView, Sel("setPageZoom:"), zoom);
        _events.ZoomChanged(Objc.SendDouble(_webView, Sel("pageZoom")));
        Tell(NativeViewNews.Changed);
    }

    // The system's print panel, as a sheet on the window.
    public void Print()
    {
        if (_closed)
        {
            return;
        }

        nint pool = Objc.PoolPush();
        nint info = Objc.Send(Objc.Class("NSPrintInfo"), Sel("sharedPrintInfo"));
        nint operation = Objc.Send(_webView, Sel("printOperationWithPrintInfo:"), info);
        nint printed = Objc.Send(operation, Sel("view"));
        if (printed != 0)
        {
            _ = Objc.Send(printed, Sel("setFrame:"), Objc.SendRect(_webView, Sels.Bounds)); // else its pages are blank
        }

        Objc.Call(operation, Sel("setShowsPrintPanel:"), 1);
        Objc.Call(operation, Sel("setShowsProgressPanel:"), 1);
        _ = Objc.Send(operation, Sel("runOperationModalForWindow:delegate:didRunSelector:contextInfo:"),
            Objc.Send(_window.View, Sels.Window), 0, 0, 0);
        Objc.PoolPop(pool);
    }

    public void SaveAsPdf(string path)
    {
        if (_closed)
        {
            return;
        }

        nint made = CocoaBlocks.Make((delegate* unmanaged<nint, nint, nint, void>)&PdfMade, new Pdf(this, path));
        Objc.Call(_webView, Sel("createPDFWithConfiguration:completionHandler:"), 0, made);
    }

    private sealed record Pdf(CocoaWebView Page, string Path);

    [UnmanagedCallersOnly]
    private static void PdfMade(nint block, nint data, nint error)
    {
        if (CocoaBlocks.Take<Pdf>(block) is not { Page: { _closed: false } page } pdf)
        {
            return;
        }

        nint pool = Objc.PoolPush();
        var write = (delegate* unmanaged<nint, nint, nint, nint, byte>)Objc.SendAddress;
        bool saved = data != 0 && write(data, Sel("writeToFile:atomically:"), Objc.String(pdf.Path), 1) != 0;
        Objc.PoolPop(pool);
        page._events.PdfSaved(pdf.Path, saved);
        page.Tell(NativeViewNews.Changed);
    }

    // No public call mutes a page on macOS: Features leaves Mute out.
    public void SetMuted(bool muted)
    {
    }

    // ---- Cookies and site data -----------------------------------------------------------------------------------

    private nint CookieStore() =>
        Objc.Send(DataStoreOfView(), Sel("httpCookieStore"));

    private nint DataStoreOfView() => Objc.Send(Objc.Send(_webView, Sel("configuration")), Sel("websiteDataStore"));

    private sealed record Cookies(CocoaWebView Page, string? Address, string? Name, bool Delete);

    public void ReadCookies(string? address) => AllCookies(new Cookies(this, address, null, false));

    public void DeleteCookies(string? name, string? address) => AllCookies(new Cookies(this, address, name, true));

    private void AllCookies(Cookies asked)
    {
        if (_closed)
        {
            return;
        }

        nint read = CocoaBlocks.Make((delegate* unmanaged<nint, nint, void>)&CookiesRead, asked);
        Objc.Call(CookieStore(), Sel("getAllCookies:"), read);
    }

    [UnmanagedCallersOnly]
    private static void CookiesRead(nint block, nint array)
    {
        if (CocoaBlocks.Take<Cookies>(block) is not { Page: { _closed: false } page } asked)
        {
            return;
        }

        string? host = asked.Address != null && Uri.TryCreate(asked.Address, UriKind.Absolute, out Uri? uri)
            ? uri.Host
            : null;
        var cookies = new List<WebCookie>();
        nint count = array != 0 ? Objc.Send(array, Sels.Count) : 0;
        nint store = page.CookieStore();
        for (nint index = 0; index < count; index++)
        {
            nint cookie = Objc.Send(array, Sels.ObjectAtIndex, index);
            string name = Objc.Text(Objc.Send(cookie, Sel("name")));
            string domain = Objc.Text(Objc.Send(cookie, Sel("domain")));
            if ((host != null && !InDomain(host, domain)) || (asked.Name != null && asked.Name != name))
            {
                continue;
            }

            if (asked.Delete)
            {
                Objc.Call(store, Sel("deleteCookie:completionHandler:"), cookie, 0);
                continue;
            }

            nint expires = Objc.Send(cookie, Sel("expiresDate"));
            cookies.Add(new WebCookie(name, Objc.Text(Objc.Send(cookie, Sel("value"))), domain,
                Objc.Text(Objc.Send(cookie, Sel("path"))))
            {
                Expires = expires == 0
                    ? null
                    : DateTimeOffset.FromUnixTimeMilliseconds(
                        (long)(Objc.SendDouble(expires, Sel("timeIntervalSince1970")) * 1000)),
                HttpOnly = Objc.SendBool(cookie, Sel("isHTTPOnly")),
                Secure = Objc.SendBool(cookie, Sel("isSecure")),
            });
        }

        if (!asked.Delete)
        {
            page._events.CookiesRead(cookies);
            page.Tell(NativeViewNews.Changed);
        }
    }

    // Whether a cookie's domain (".example.org" for its subdomains too) covers a host.
    private static bool InDomain(string host, string domain)
    {
        string bare = domain.TrimStart('.');
        return host.Equals(bare, StringComparison.OrdinalIgnoreCase)
            || host.EndsWith("." + bare, StringComparison.OrdinalIgnoreCase);
    }

    public void SetCookie(WebCookie cookie)
    {
        ArgumentNullException.ThrowIfNull(cookie);
        if (_closed)
        {
            return;
        }

        nint pool = Objc.PoolPush();
        var properties = new List<(string, string)>
        {
            ("Name", cookie.Name),
            ("Value", cookie.Value),
            ("Domain", cookie.Domain),
            ("Path", cookie.Path),
        };
        if (cookie.Expires is { } expires)
        {
            properties.Add(("Expires", expires.UtcDateTime.ToString("R", CultureInfo.InvariantCulture)));
        }

        if (cookie.Secure)
        {
            properties.Add(("Secure", "TRUE"));
        }

        if (cookie.HttpOnly)
        {
            properties.Add(("HttpOnly", "TRUE"));
        }

        nint made = Objc.Send(Objc.Class("NSHTTPCookie"), Sel("cookieWithProperties:"),
            Dictionary(CollectionsMarshal.AsSpan(properties)));
        if (made != 0)
        {
            Objc.Call(CookieStore(), Sel("setCookie:completionHandler:"), made, 0);
        }

        Objc.PoolPop(pool);
    }

    public void ClearData(WebData data)
    {
        if (_closed)
        {
            return;
        }

        var types = new List<string>();
        if ((data & WebData.Cookies) != 0)
        {
            types.Add("WKWebsiteDataTypeCookies");
        }

        if ((data & WebData.Cache) != 0)
        {
            types.AddRange(["WKWebsiteDataTypeDiskCache", "WKWebsiteDataTypeMemoryCache",
                "WKWebsiteDataTypeOfflineWebApplicationCache", "WKWebsiteDataTypeFetchCache"]);
        }

        if ((data & WebData.Storage) != 0)
        {
            types.AddRange(["WKWebsiteDataTypeLocalStorage", "WKWebsiteDataTypeSessionStorage",
                "WKWebsiteDataTypeIndexedDBDatabases", "WKWebsiteDataTypeWebSQLDatabases",
                "WKWebsiteDataTypeServiceWorkerRegistrations"]);
        }

        nint pool = Objc.PoolPush();
        nint* names = stackalloc nint[types.Count];
        int found = 0;
        foreach (string type in types)
        {
            nint name = Objc.Constant(CocoaWebViews.WebKit, type);
            if (name != 0)
            {
                names[found++] = name;
            }
        }

        nint set = Objc.Send(Objc.Class("NSSet"), Sel("setWithObjects:count:"), (nint)names, found);
        nint store = DataStoreOfView();
        nint since = Objc.Send(Objc.Class("NSDate"), Sel("distantPast"));
        nint done = CocoaBlocks.Make((delegate* unmanaged<nint, void>)&DataRemoved, this);
        Objc.Call(store, Sel("removeDataOfTypes:modifiedSince:completionHandler:"), set, since, done);
        Objc.PoolPop(pool);
    }

    [UnmanagedCallersOnly]
    private static void DataRemoved(nint block)
    {
        if (CocoaBlocks.Take<CocoaWebView>(block) is { _closed: false } page)
        {
            page._events.DataCleared();
            page.Tell(NativeViewNews.Changed);
        }
    }
}
