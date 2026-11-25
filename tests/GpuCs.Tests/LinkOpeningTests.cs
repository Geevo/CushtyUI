using GpuCs.Desktop;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>
/// A link's address comes from content, and the desktop opens what it is given with the program registered for it:
/// on Windows a share or a file runs the program it names and a custom scheme starts its handler. OpenUrl passed
/// every address but an empty one to SDL_OpenURL; only web pages and mail addresses are opened now.
/// </summary>
public class LinkOpeningTests
{
    private static readonly string[] Opened =
    [
        "https://example.com/a?b=c",
        "http://example.com",
        "HTTPS://EXAMPLE.COM/path",
        "mailto:someone@example.com",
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
        "https://example.com\n",
        "https://",
        "example.com",
        "",
    ];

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

    private enum Msg { Open }

    private sealed class OpeningApp(IReadOnlyList<string> addresses) : UiApp<Msg>
    {
        public int Opened;

        protected override void Render(Ui<Msg> ui) => ui.Button(Msg.Open, "Open");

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
        // The HTML reader trims an href, so "https://example.com\n" comes out a web address, and is opened.
        await Assert.That(host.OpenedUrls.Count).IsEqualTo(Opened.Length + 1);
        await Assert.That(app.Opened).IsEqualTo(host.OpenedUrls.Count);
        foreach (string url in host.OpenedUrls)
        {
            bool web = url.StartsWith("http", StringComparison.OrdinalIgnoreCase) || url.StartsWith("mailto:");
            await Assert.That(web).IsTrue().Because(url);
        }
    }
}
