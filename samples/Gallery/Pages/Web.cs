// Web view: a web page in the window, drawn by the browser engine the system has (WebView2 on Windows, WebKitGTK
// on Linux). An address bar with back, forward and reload over it; pages of the app's own, from strings, one of which
// talks to the app in text both ways; and a menu and a dialog over the page, drawn above it as anything of the app's
// is.
// Headless it shows the address it would open.

using GpuCs;
using GpuCs.Text;
using GpuCs.UI;

public sealed partial class WebPage : GalleryView
{
    private const string TestSite = "https://the-internet.herokuapp.com/";

    private static readonly string[] PlaceNames = ["Talking to the app", "A form and a long page"];
    private static readonly string[] PlacePages = [OwnPages.Talk, OwnPages.Form];

    private readonly WebViewState _web = new();
    private readonly TextEditor _address = new(2048);
    private string _heard = "";
    private int _replies;
    private bool _placesOpen;
    private bool _addressShown;
    private bool _aboutOpen;
    private bool _nudged;

    public WebPage() => _web.ShowHtml(OwnPages.Talk);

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

        using (Card(1, "Browser", "Back, forward and reload, the address and title read back as the page changes."))
        {
            AddressBar();
            if (_web.Error != null)
            {
                Banner(NoticeKind.Warning, _web.Error);
            }

            // Moved and faded on a spring, as any element is: the page follows frame by frame.
            float shift = _nudged ? 160 : 0;
            float opacity = _nudged ? 0.4f : 1;
            WebView(_web, ChangedCommand, id: "web")
                .FillWidth()
                .Height(420)
                .Radius(12)
                .Translate(shift, 0)
                .Opacity(opacity);
            using (Row().Gap(8).ItemsCenter())
            {
                Text(_web.Title.Length > 0 ? _web.Title : "No title").Small().Muted().Grow().Ellipsis();
                Text(_heard.Length > 0 ? _heard : "No message from the page yet.").Small().Muted();
                Button("Nudge the page", NudgeCommand);
                Button("About the page", OpenAboutCommand);
            }
        }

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

                        MenuItem("An empty page", BlankCommand);
                        MenuItem("Test pages online", OnlineCommand);
                    }
                }
            }
        }
    }

    [Command]
    private void Changed()
    {
        while (_web.TryTakeMessage(out string text))
        {
            // What a page sends is untrusted: read as text, never run.
            _heard = "The page said: " + text;
            _replies++;
            string times = _replies == 1 ? "once" : $"{_replies} times";
            _web.PostMessage($"The app heard you {times}.");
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

    [Command]
    private void Blank()
    {
        _placesOpen = false;
        _web.Navigate("about:blank");
        _address.SetText(_web.Address);
    }
}

// The app's own pages, shown from strings: one talks to the app, one has fields to Tab through and a long text.
internal static class OwnPages
{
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
