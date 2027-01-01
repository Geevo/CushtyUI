using System.Diagnostics;
using CushtyUI.Hosting;
using CushtyUI.Platform;
using CushtyUI.Platform.Linux;
using CushtyUI.Text;
using CushtyUI.Text.FreeType;

namespace CushtyUI.Tests;

/// <summary>
/// A link's address comes from content, and the desktop opens what it is given with the program registered for it:
/// on Windows a share or a file runs the program it names and a custom scheme starts its handler. OpenUrl passed
/// every address but an empty one to SDL_OpenURL; only web pages and mail addresses are opened now.
/// </summary>
public class LinkOpeningTests
{
    private static readonly string[] Opened =
    [
        "https://cushtyui.test/a?b=c",
        "http://cushtyui.test",
        "HTTPS://CUSHTYUI.TEST/path",
        "mailto:someone@cushtyui.test",
    ];

    private static readonly string[] Refused =
    [
        "file:///C:/Users/someone/Downloads/setup.exe",
        "file:///home/someone/run.desktop",
        @"\\fileserver\share\setup.exe",
        @"C:\Windows\System32\calc.exe",
        "/usr/bin/xterm",
        "ms-msdt:/id PCWDiagnostic",
        "search-ms:query=setup&crumb=location:\\\\fileserver\\share",
        "javascript:alert(1)",
        "data:text/html,<script>alert(1)</script>",
        "steam://run/1",
        " file:///C:/setup.exe",
        "https://cushtyui.test\n",
        "https://",
        "cushtyui.test",
        "",
    ];

    // On Wayland the browser opened behind the app: it had no token from the click to come forward with.
    [Test]
    public async Task ALinkOnLinuxGivesTheBrowserTheTokenToComeForwardWith()
    {
        ProcessStartInfo start = LinuxUrls.StartOf("https://cushtyui.test", "token");
        await Assert.That(start.Environment["XDG_ACTIVATION_TOKEN"]).IsEqualTo("token");
        await Assert.That(start.ArgumentList.Single()).IsEqualTo("https://cushtyui.test");

        ProcessStartInfo without = LinuxUrls.StartOf("https://cushtyui.test", token: null);
        await Assert.That(without.Environment.ContainsKey("XDG_ACTIVATION_TOKEN")).IsFalse();
    }

    [Test]
    public async Task OnlyWebAndMailAddressesCanBeOpened()
    {
        foreach (string address in Opened)
        {
            await Assert.That(Links.CanOpen(address)).IsTrue().Because(address);
        }

        foreach (string address in Refused)
        {
            await Assert.That(Links.CanOpen(address)).IsFalse().Because(address);
        }
    }

    // Addresses Links reads by hand as Uri does: the scheme in any case, user info and a port, an IPv6 host, and hosts
    // and ports Uri refuses. Where they differ Links refuses (AWebAddressWithABackslashIsRefused).
    private static readonly string[] AsUriReadsThem =
    [
        "http://user:pass@cushtyui.test:8080/p?q#f",
        "https://[::1]:443/",
        "https://[fe80::1%25eth0]/",
        "http://127.0.0.1",
        "http:\\\\cushtyui.test\\path",
        "http://cushtyui.test\\path",
        "http://ex\\ample.com",
        "https://cushtyui.test:99999/",
        "https://cushtyui.test:/",
        "https://exa mple.com/",
        "https://cushtyui.test/a b",
        "https://bücher.example/",
        "https://@/",
        "https://user@/",
        "http:cushtyui.test",
        "http:/cushtyui.test",
        "http:///cushtyui.test",
        "https://cushtyui.test?x",
        "https://cushtyui.test#x",
        "https://a_b.cushtyui.test",
        "https://cushtyui.test:8a/",
        "https://exa<mple.com",
        "https://[::1",
        "mailto:",
        "MAILTO:x@y",
        "ftp://cushtyui.test",
    ];

    // Uri reads a slash and a backslash, either way round, after http: as the two slashes; Links refuses any web
    // address with a backslash in it, as a share's path has them.
    [Test]
    public async Task AWebAddressWithABackslashIsRefused()
    {
        await Assert.That(Links.CanOpen("http:/\\cushtyui.test")).IsFalse();
        await Assert.That(Links.CanOpen("http:\\/cushtyui.test")).IsFalse();
    }

    [Test]
    public async Task WebAddressesAreReadAsUriReadsThem()
    {
        var differ = new List<string>();
        foreach (string address in AsUriReadsThem.Concat(Opened).Concat(Refused))
        {
            if (Links.CanOpen(address) != ByUri(address))
            {
                differ.Add(address);
            }
        }

        await Assert.That(differ).IsEmpty();
    }

    // What CanOpen was, through Uri.
    private static bool ByUri(string address)
    {
        if (string.IsNullOrWhiteSpace(address) || char.IsWhiteSpace(address[0]) || char.IsWhiteSpace(address[^1])
            || address.Any(char.IsControl) || !Uri.TryCreate(address, UriKind.Absolute, out Uri? uri))
        {
            return false;
        }

        return uri.Scheme switch
        {
            "http" or "https" => uri.Host.Length > 0 && !uri.IsUnc,
            "mailto" => true,
            _ => false,
        };
    }

    private enum Msg { Open }

    private sealed class OpeningApp(IReadOnlyList<string> addresses) : App<Msg>
    {
        public int Opened;

        protected override void Render() => Button("Open", Msg.Open);

        protected override void Update(UiContext ui, Msg message)
        {
            foreach (string address in addresses)
            {
                if (ui.OpenUrl(address))
                {
                    Opened++;
                }
            }
        }
    }

    // The addresses as a pasted page's links bring them, opened as an app would on a click.
    [Test]
    public async Task APastedLinkToAShareOrAFileIsNotOpened()
    {
        var links = new List<string>();
        foreach (string address in Opened.Concat(Refused).Where(candidate => candidate.Trim().Length > 0))
        {
            string html = $"<a href=\"{System.Net.WebUtility.HtmlEncode(address)}\">link</a>";
            RichTextState pasted = RichTextState.FromHtml(html);
            links.Add(pasted.LinkAt(0) ?? address);
        }

        var app = new OpeningApp(links);
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 200, Height = 80, Fonts = fonts });
        host.Settle();
        host.Click("Open", Role.Button);
        host.Settle();
        // The HTML reader trims an href, so "https://cushtyui.test\n" comes out a web address, and is opened.
        await Assert.That(host.OpenedUrls.Count).IsEqualTo(Opened.Length + 1);
        await Assert.That(app.Opened).IsEqualTo(host.OpenedUrls.Count);
        foreach (string url in host.OpenedUrls)
        {
            bool web = url.StartsWith("http", StringComparison.OrdinalIgnoreCase) || url.StartsWith("mailto:");
            await Assert.That(web).IsTrue().Because(url);
        }
    }
}
