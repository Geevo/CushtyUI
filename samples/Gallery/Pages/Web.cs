// Web view: a web page in the window, drawn by the browser engine the system has (WebView2 on Windows, WebKitGTK
// on Linux). An address bar with back, forward and reload over it; pages of the app's own, from strings and from its
// own address, one of which talks to the app in text both ways; a menu and a dialog over the page, drawn above it as
// anything of the app's is. What the page asks (a download, a permission, a right click) the app answers, and
// it finds in the page and zooms it.
// Headless it shows the address it would open.

using GpuCs;
using GpuCs.Text;
using GpuCs.UI;

public sealed partial class WebPage : GalleryView
{
    private const string TestSite = "https://the-internet.herokuapp.com/";

    private static readonly string[] PlaceNames = ["Talking to the app", "A form and a long page"];
    private static readonly string[] PlacePages = [OwnPages.Talk, OwnPages.Form];

    private readonly WebViewState _web = new(settings: new WebViewSettings
    {
        Asks = WebAsks.Downloads | WebAsks.Permissions | WebAsks.ContextMenu,
        Permissions = WebPermission.Location | WebPermission.Notifications | WebPermission.ClipboardRead,
        AppPages = OwnPages.Serve,
    });

    private readonly WebViewState _second = new();
    private readonly TextEditor _address = new(2048);
    private readonly TextEditor _find = new(200);
    private string? _heard; // what the page said last, the engine's own string
    private int _replies;
    private bool _placesOpen;
    private bool _addressShown;
    private bool _aboutOpen;
    private bool _nudged;
    private bool _secondShown;

    public WebPage()
    {
        _web.ShowHtml(OwnPages.Talk);
        _second.ShowHtml(OwnPages.Form);
    }

    protected override void Render()
    {
        if (!_addressShown)
        {
            _address.SetText(_web.Address);
            _addressShown = true;
        }

        Header(
            "SHOWCASE",
            "Web view",
            "A web page in the window, drawn by the browser engine the system has. Links that open a new window go "
            + "to your browser; a page of the app's own talks to it in text. Type an address to go to a site.");

        using (Card(1, "Browser", "Back, forward and reload, the address and title read back as the page changes.")
            .Clip())
        {
            AddressBar();
            if (_web.Error != null)
            {
                Banner(NoticeKind.Warning, _web.Error);
            }

            Asked();

            // Moved and faded on a spring, as any element is: the page follows frame by frame.
            float shift = _nudged ? 160 : 0;
            float opacity = _nudged ? 0.4f : 1;
            WebView(_web, ChangedCommand, id: "web")
                .FillWidth()
                .Height(420)
                .Radius(12)
                .Translate(shift, 0)
                .Opacity(opacity);
            using (Row().Gap(8).ItemsCenter().WrapItems())
            {
                Text(_web.Title.Length > 0 ? _web.Title : "No title").Small().Muted().Grow().Ellipsis();
                ReadOnlySpan<char> heard = _heard == null
                    ? "No message from the page yet."
                    : Format($"The page said: {_heard}");
                Text(heard).Small().Muted();
                Button("Move it on a spring", NudgeCommand);
                Button("About the page", OpenAboutCommand);
            }

            // A second page: what's drawn between the two is taken out of the layer over them where the second lies.
            Button(_secondShown ? "Hide the second page" : "A second page", ToggleSecondCommand).SelfStart();
            if (_secondShown)
            {
                WebView(_second, ChangedCommand, id: "second").FillWidth().Height(160).Radius(12);
            }

            FindAndZoom();
        }

        Text("The page is drawn in the window like any other element: it moves, fades and goes under menus.")
            .Small()
            .Muted()
            .Wrap();
        PageMenu();

        if (_aboutOpen)
        {
            MessageBox(
                "About the page",
                "The page is drawn by the browser engine; this dialog and its shade are the app's, drawn over it.",
                CloseAboutCommand);
        }
    }

    private void AddressBar()
    {
        using (Row().Gap(6).ItemsCenter())
        {
            Button(Icons.Back, BackCommand, label: "Back").Disabled(!_web.CanGoBack);
            Button(Icons.Forward, ForwardCommand, label: "Forward").Disabled(!_web.CanGoForward);
            Button(_web.IsLoading ? "Stop" : "Reload", _web.IsLoading ? StopCommand : ReloadCommand);
            TextField(_address, "Address", id: "address", label: "Address")
                .Grow()
                .OnKey(Keys.Enter, GoCommand);
            using (Within(Button("Places", TogglePlacesCommand, label: "Places")))
            {
                if (_placesOpen)
                {
                    using (Menu().OnDismiss(ClosePlacesCommand))
                    {
                        for (int place = 0; place < PlaceNames.Length; place++)
                        {
                            MenuItem(PlaceNames[place], OpenPlaceCommand(place), id: place);
                        }

                        MenuItem("A page from the app's own address", AppPageCommand);
                        MenuItem("An empty page", BlankCommand);
                        MenuItem("Test pages online", OnlineCommand);
                    }
                }
            }
        }
    }

    // What the page asks of the app, each answered here: a permission, then each download waiting for a place.
    private void Asked()
    {
        if (_web.PermissionRequests is [var request, ..])
        {
            using (Row().Gap(8).ItemsCenter())
            {
                Text(Format($"{request.Origin} asks to use: {request.Kind}")).Small().Grow().Ellipsis();
                Button("Allow", AllowCommand);
                Button("Refuse", RefuseCommand);
            }
        }

        for (int index = 0; index < _web.Downloads.Count; index++)
        {
            WebDownload download = _web.Downloads[index];
            using (Row(id: index).Gap(8).ItemsCenter())
            {
                Text(Format($"{download.Name}: {DownloadWords(download)}")).Small().Grow().Ellipsis();
                if (download.Status == WebDownloadStatus.Asking)
                {
                    Button("Save to Downloads", SaveDownloadCommand(index));
                }

                bool going = download.Status is WebDownloadStatus.Asking or WebDownloadStatus.Running;
                Button(going ? "Cancel" : "Clear", going ? CancelDownloadCommand(index) : ForgetDownloadCommand(index));
            }
        }
    }

    private static string DownloadWords(WebDownload download) => download.Status switch
    {
        WebDownloadStatus.Asking => "where should it go?",
        WebDownloadStatus.Running when download.Size is { } size and > 0 =>
            string.Create(null, $"{download.Received * 100 / size}% of {size / 1024} KB"),
        WebDownloadStatus.Running => string.Create(null, $"{download.Received / 1024} KB"),
        WebDownloadStatus.Done => "saved in " + Path.GetDirectoryName(download.Path),
        WebDownloadStatus.Failed => download.Error ?? "failed",
        _ => "cancelled",
    };

    // Find in the page, and its zoom.
    private void FindAndZoom()
    {
        using (Row().Gap(6).ItemsCenter())
        {
            TextField(_find, "Find in the page", id: "find", label: "Find in the page")
                .Width(220)
                .OnChange(FindCommand)
                .OnKey(Keys.Enter, FindNextCommand)
                .OnKey(Keys.Enter, KeyModifiers.Shift, FindPreviousCommand)
                .OnKey(Keys.Escape, StopFindingCommand);
            Text(Format($"{_web.FindActive} of {_web.FindMatches}")).Small().Muted();
            Button(Icons.Back, FindPreviousCommand, label: "Previous match");
            Button(Icons.Forward, FindNextCommand, label: "Next match");
            Box().Grow();
            Button("Zoom out", ZoomCommand(-1));
            Text(Format($"{_web.Zoom:P0}")).Small().Muted();
            Button("Zoom in", ZoomCommand(1));
            Button("Print", PrintCommand);
        }
    }

    // The page's right click: the app's own items, then the engine's commands for what was clicked.
    private void PageMenu()
    {
        if (_web.ContextMenu is not { } menu)
        {
            return;
        }

        using (ContextMenu(label: "Page").At(menu.X, menu.Y).OnDismiss(CloseMenuCommand))
        {
            if (menu.LinkAddress != null)
            {
                MenuItem("Open in your browser", OpenLinkCommand);
                MenuSeparator();
            }

            for (int index = 0; index < menu.Commands.Count; index++)
            {
                WebMenuCommand command = menu.Commands[index];
                if (command.IsSeparator)
                {
                    MenuSeparator(id: index);
                    continue;
                }

                MenuItem(command.Label, RunMenuCommand(index), id: index).Disabled(!command.IsEnabled);
            }
        }
    }

    [Command]
    private void Allow() => _web.PermissionRequests[0].Allow();

    [Command]
    private void Refuse() => _web.PermissionRequests[0].Refuse();

    [Command]
    private void SaveDownload(int index)
    {
        WebDownload download = _web.Downloads[index];
        string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        download.SaveTo(Path.Combine(folder, download.Name));
    }

    [Command]
    private void CancelDownload(int index) => _web.Downloads[index].Cancel();

    [Command]
    private void ForgetDownload(int index) => _web.ForgetDownload(_web.Downloads[index]);

    [Command]
    private void Find() => _web.Find(_find.Value);

    [Command]
    private void StopFinding()
    {
        _find.SetText("");
        _web.StopFinding();
    }

    [Command]
    private void FindNext() => _web.FindNext();

    [Command]
    private void FindPrevious() => _web.FindPrevious();

    [Command]
    private void Zoom(int step) => _web.SetZoom(Math.Round(_web.Zoom + (step * 0.25), 2));

    [Command]
    private void Print() => _web.Print();

    [Command]
    private void CloseMenu() => _web.ContextMenu?.Close();

    [Command]
    private void RunMenu(int index)
    {
        if (_web.ContextMenu is { } menu)
        {
            menu.Run(menu.Commands[index]);
        }
    }

    [Command]
    private void OpenLink()
    {
        if (_web.ContextMenu is { LinkAddress: { } link } menu)
        {
            menu.Close();
            _ = Context.OpenUrl(link);
        }
    }

    [Command]
    private void Changed()
    {
        while (_web.TryTakeMessage(out string text))
        {
            // What a page sends is untrusted: read as text, never run.
            _heard = text;
            _replies++;
            if (_replies == 1)
            {
                _web.PostMessage("The app heard you once.");
            }
            else
            {
                _web.PostMessage($"The app heard you {_replies} times.");
            }
        }

        if (!FocusIsIn("address"))
        {
            _address.SetText(_web.Address);
        }
    }

    [Command]
    private void Go()
    {
        string typed = _address.Value.Trim();
        bool hasScheme = typed.Contains("://", StringComparison.Ordinal)
            || typed.StartsWith("about:", StringComparison.Ordinal);
        _web.Navigate(hasScheme ? typed : "https://" + typed);
        Focus("web");
    }

    [Command]
    private void Back() => _web.GoBack();

    [Command]
    private void Forward() => _web.GoForward();

    [Command]
    private void Reload() => _web.Reload();

    [Command]
    private void Stop() => _web.Stop();

    [Command]
    private void Nudge() => _nudged = !_nudged;

    [Command]
    private void OpenAbout() => _aboutOpen = true;

    [Command]
    private void ToggleSecond() => _secondShown = !_secondShown;

    [Command]
    private void CloseAbout() => _aboutOpen = false;

    [Command]
    private void TogglePlaces() => _placesOpen = !_placesOpen;

    [Command]
    private void ClosePlaces() => _placesOpen = false;

    [Command]
    private void OpenPlace(int place)
    {
        _placesOpen = false;
        _web.ShowHtml(PlacePages[place]);
        _address.SetText(_web.Address);
    }

    // A site made to be tested against: links, new windows, alerts, frames, slow loads.
    [Command]
    private void Online()
    {
        _placesOpen = false;
        _web.Navigate(TestSite);
        _address.SetText(TestSite);
    }

    // Served from C# as the engine asks for it, under the app's own address.
    [Command]
    private void AppPage()
    {
        _placesOpen = false;
        _web.Navigate(WebViewSettings.AppAddress("about.html"));
        _address.SetText(_web.Address);
    }

    [Command]
    private void Blank()
    {
        _placesOpen = false;
        _web.Navigate("about:blank");
        _address.SetText(_web.Address);
    }
}

// The app's own pages, shown from strings: one talks to the app, one has fields to Tab through and a long text, one
// is served from the app's own address with its picture.
internal static class OwnPages
{
    public static WebResource? Serve(WebResourceRequest request) => request.Path switch
    {
        "about.html" => WebResource.FromText(About),
        "dot.svg" => WebResource.FromText(Dot, "image/svg+xml"),
        _ => null,
    };

    private const string Dot = """
        <svg xmlns="http://www.w3.org/2000/svg" width="64" height="64">
        <circle cx="32" cy="32" r="28" fill="#4a7"/></svg>
        """;

    private const string Style = """
        <meta name="color-scheme" content="light dark">
        <style>body { font: 15px system-ui; margin: 24px; line-height: 1.5; max-width: 60em; }
        button, input { font: inherit; padding: 6px 14px; }</style>
        """;

    public const string Talk = "<!doctype html><html><head>" + Style + """
        <title>Talking to the app</title></head><body>
        <h2>Talking to the app</h2>
        <p>The page says hello as it opens, and the button sends the app another message; the app's answer comes
        back below. Both are plain text, which each
        side reads as text and never runs.</p>
        <button id="send">Send to the app</button>
        <p id="answer">No answer yet.</p>
        <script>
          let count = 0;
          document.getElementById('send').onclick = () => gpucs.postMessage('click ' + (++count));
          gpucs.addEventListener('message', e => document.getElementById('answer').textContent = e.data);
          gpucs.postMessage('hello');
        </script>
        </body></html>
        """;

    private const string About = "<!doctype html><html><head>" + Style + """
        <title>From the app's own address</title></head><body>
        <h2>From the app's own address</h2>
        <p>This page and its picture come from the app's C#, answered as the engine asks for them: nothing is on disk
        or on the network. Right-click the page for the app's own menu.</p>
        <img src="dot.svg" alt="A green dot">
        <p><a href="https://the-internet.herokuapp.com/download">Pages with files to download</a></p>
        </body></html>
        """;

    public const string Form = "<!doctype html><html><head>" + Style + """
        <title>A form and a long page</title></head><body>
        <h2>A form and a long page</h2>
        <p>Tab moves through the fields and on out of the page to the window's next control; Shift+Tab goes back.</p>
        <p><label>Name <input id="name"></label></p>
        <p><label>Email <input id="email" type="email"></label></p>
        <p><button>Does nothing</button></p>
        <script>
          for (let i = 1; i <= 40; i++) {
            const p = document.createElement('p');
            p.textContent = 'Paragraph ' + i + ': the page scrolls inside the view, the window around it stays.';
            document.body.appendChild(p);
          }
        </script>
        </body></html>
        """;
}
