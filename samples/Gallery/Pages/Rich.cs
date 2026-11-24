// Rich editor: a document with marks, lists, quotes, code and links, a toolbar that follows the caret, the
// Markdown, HTML and plain text it holds, pasting from a web page, a word processor, webmail and a README,
// Markdown formatted as it is typed, and an empty editor's placeholder.

using GpuCs;
using GpuCs.Imaging;
using GpuCs.Text;
using GpuCs.UI;
using static Parts;

public sealed partial class RichPage
{
    private const string Seed =
        "<h2>Release notes, version 2.4</h2>"
        + "<p>This is a rich editor. Select some text and make it <b>bold</b>, <i>italic</i>, <u>underlined</u>, "
        + "<s>struck out</s> or <code>code</code>, from the toolbar or the keys. Press Ctrl+K to "
        + "<a href=\"https://example.com/gpu-cs\">add a link</a>, and Ctrl+click one to follow it.</p>"
        + "<ul><li>Lists nest with Tab<ul><li>and come back out with Shift+Tab</li></ul></li>"
        + "<li>Enter on an empty item leaves the list</li></ul>"
        + "<ol><li>Numbers count for themselves</li><li>and count again when an item moves</li></ol>"
        + "<blockquote>A quote has a bar down its side.</blockquote>"
        + "<pre>var notes = RichTextState.FromHtml(html);\nui.RichTextEditor(notes, changed, link);</pre>";

    private readonly record struct Snippet(string Name, string Html, bool Markdown = false);

    // What the clipboard holds after copying from each: their markup as those apps write it, styles and all.
    private static readonly Snippet[] Snippets =
    [
        new("A web page",
            "<meta charset=\"utf-8\"><div class=\"post\" style=\"font-family: Georgia\">"
            + "<h3 id=\"why\">Why springs?</h3>"
            + "<p>A spring has no <em>duration</em>: it moves until it rests, and a new target "
            + "<strong>carries on</strong> from where it is. "
            + "See <a href=\"https://example.com/springs\" target=\"_blank\">the motion page</a>.</p>"
            + "<script>track()</script><!-- footer --></div>"),
        new("A word processor",
            "<html xmlns:o=\"urn:schemas-microsoft-com:office:office\">"
            + "<head><style>p.MsoNormal{margin:0}</style></head><body>"
            + "<p class=\"MsoNormal\"><b><span style=\"font-size:14pt\">Agenda</span></b></p>"
            + "<p class=\"MsoListParagraph\" style=\"mso-list:l0 level1 lfo1\">"
            + "<span style=\"mso-list:Ignore\">1.<span>&nbsp;&nbsp;</span></span>Last week&#8217;s numbers</p>"
            + "<p class=\"MsoListParagraph\" style=\"mso-list:l0 level1 lfo1\">"
            + "<span style=\"mso-list:Ignore\">2.<span>&nbsp;&nbsp;</span></span>The gallery</p>"
            + "<p class=\"MsoListParagraph\" style=\"mso-list:l0 level2 lfo1\">"
            + "<span style=\"mso-list:Ignore\">a.<span>&nbsp;&nbsp;</span></span><i>Rich editor</i> page</p>"
            + "</body></html>"),
        new("Webmail",
            "<div dir=\"ltr\">Sounds good, see you then.<br><br><div class=\"gmail_quote\">"
            + "<div class=\"gmail_attr\">On Sat, Ada wrote:</div>"
            + "<blockquote class=\"gmail_quote\" style=\"margin:0 0 0 .8ex;border-left:1px #ccc solid\">"
            + "Shall we look at the <u>rich editor</u> on Monday?</blockquote></div></div>"),
        new("A README",
            "## Building\n\nYou need the **.NET 10 SDK**. Then, from the repo's root:\n\n"
            + "```sh\ndotnet publish -c Release\n```\n\n"
            + "* Runs on _Linux_ and Windows\n* Draws with [SDL3](https://libsdl.org)\n"
            + "  1. Direct3D 11\n  2. Vulkan\n\n"
            + "> Text placed as `RichTextState` holds it.",
            Markdown: true),
    ];

    private static readonly string[] Views = ["Edit", "Markdown", "HTML", "Plain text"];

    private readonly RichTextState _notes = WithShortcuts(RichTextState.FromHtml(Seed));
    private readonly RichTextState _empty = new() { MarkdownShortcuts = true };
    private readonly RichTextState _pasted = RichTextState.FromHtml(Snippets[0].Html);
    private readonly RichToolbar _toolbar;
    private int _snippet;
    private int _view;
    private string _written = "";

    public RichPage(GalleryApp app)
    {
        _toolbar = new RichToolbar(app, () => _notes);
    }

    private static RichTextState WithShortcuts(RichTextState state)
    {
        state.MarkdownShortcuts = true;
        return state;
    }

    private static RichTextStyle Style() => new() { Code = GalleryFonts.Code, Size = Look.Body };

    public void Render(Ui<Command> ui)
    {
        Header(ui, "COMPONENTS", "Rich editor",
            "Marks, lists, quotes, code and links, edited in place. It reads and writes HTML and Markdown, pastes "
            + "from other apps, formats Markdown as you type it and undoes in steps that make sense.");

        EditorCard(ui);
        PasteCard(ui);

        Theme theme = ui.Theme;
        using (ui.Grid(key: 4, gap: 16, columns: 2))
        {
            using (Card(ui, 1, "Empty",
                "Its placeholder shows until the first letter. Four lines tall until it is given a height."))
            {
                ui.RichTextEditor(
                    _empty,
                    ChangedCommand,
                    Style(),
                    "Write a note…",
                    key: 1,
                    label: "Note",
                    fillWidth: true);
            }

            using (Card(ui, 2, "Keys", "Built in, with nothing for the app to do."))
            using (ui.Grid(key: 1, gap: 8, columns: 2))
            {
                for (int i = 0; i < Shortcuts.Length; i++)
                {
                    using (ui.Row(key: i + 1, gap: 10, alignItems: Align.Center))
                    {
                        ui.Text(
                            Shortcuts[i].Keys,
                            key: 1,
                            fontSize: Look.Caption,
                            bold: true,
                            padding: (6, 2),
                            radius: 6,
                            fill: theme.Hover,
                            border: (1, theme.Border));
                        ui.Text(
                            Shortcuts[i].Does,
                            key: 2,
                            fontSize: Look.Small,
                            textColor: theme.MutedText,
                            ellipsis: true);
                    }
                }
            }
        }

        if (_toolbar.LinkOpen)
            _toolbar.LinkDialog(ui);
    }

    private void EditorCard(Ui<Command> ui)
    {
        Theme theme = ui.Theme;
        using (Card(ui, 2, "The editor",
            "The toolbar follows the caret: a mark is lit when the selection has it all, "
            + "and half lit when only part of it does."))
        {
            using (ui.Row(key: 1, gap: 12, minHeight: 34, alignItems: Align.Center))
            {
                using (ui.Row(key: 1, grow: true))
                {
                    if (_view == 0)
                        _toolbar.Render(ui);
                }
                using (ui.Segmented(key: 2, label: "Show"))
                {
                    for (int i = 0; i < Views.Length; i++)
                        ui.Segment(_view == i, ShowViewCommand(i), Views[i], key: i);
                }
            }

            if (_view == 0)
            {
                ui.RichTextEditor(
                    _notes,
                    ChangedCommand,
                    _toolbar.LinkKeyCommand,
                    Style(),
                    "Release notes",
                    key: 2,
                    label: "Release notes",
                    fillWidth: true,
                    height: 360);
            }
            else
            {
                using (ui.Column(
                    key: 3,
                    fillWidth: true,
                    height: 360,
                    padding: (16, 12),
                    radius: theme.Radius,
                    fill: theme.Field,
                    border: (1, theme.FieldBorder),
                    scroll: ScrollMode.Vertical,
                    scrollbars: true).Selectable())
                {
                    Element<Command> text = ui.Text(
                        _written,
                        key: 1,
                        wrap: true,
                        lineHeight: 1.5f,
                        fontSize: Look.Small);
                    if (GalleryFonts.Code is { } mono)
                        text.Font(mono);
                }
            }

            Span<char> buffer = stackalloc char[96];
            RichBlock block = _notes.BlockAt(_notes.Caret);
            string kind = RichToolbar.BlockNames[(int)block.Kind];
            ReadOnlySpan<char> where = block.IsList ? Format(buffer, $"{kind}, level {block.Level + 1}") : kind;
            ReadOnlySpan<char> status = _view switch
            {
                0 => where,
                1 => "The Markdown it writes, which it reads back to the same document. "
                    + "Underline has no Markdown, so it is <u>.",
                2 => "The HTML it writes, which it reads back to the same document.",
                _ => "Plain text, for a mail's text part: bullets as “- ”, numbers as “1. ”, quotes as “> ”.",
            };
            using (ui.Row(key: 4, gap: 16, alignItems: Align.Center))
            {
                ui.Text(status, key: 1, grow: true, fontSize: Look.Small, textColor: theme.MutedText, ellipsis: true);
                ui.Button(StartAgainCommand, "Start again", key: 2);
            }
        }
    }

    private void PasteCard(Ui<Command> ui)
    {
        Theme theme = ui.Theme;
        using (Card(ui, 3, "Paste from anywhere",
            "What a copy from each leaves on the clipboard, and what the editor makes of it. Styles, scripts and "
            + "comments go; what the document can hold stays. A README is Markdown, which an app reads with "
            + "PasteMarkdown. Ctrl+V in the editor above does the same with your own clipboard, and Ctrl+Shift+V "
            + "pastes plain text."))
        {
            using (ui.Segmented(key: 1, label: "Copied from"))
            {
                for (int i = 0; i < Snippets.Length; i++)
                    ui.Segment(_snippet == i, PasteFromCommand(i), Snippets[i].Name, key: i);
            }
            using (ui.Grid(key: 2, gap: 16, columns: 2))
            {
                using (ui.Column(key: 1, gap: 8))
                {
                    ui.Text("On the clipboard", key: 1, fontSize: Look.Caption, bold: true, textColor: theme.MutedText);
                    using (ui.Column(
                        key: 2,
                        fillWidth: true,
                        height: 200,
                        padding: (12, 10),
                        radius: theme.Radius,
                        fill: theme.Hover,
                        scroll: ScrollMode.Vertical,
                        scrollbars: true).Selectable())
                    {
                        Element<Command> raw = ui.Text(
                            Snippets[_snippet].Html,
                            key: 1,
                            wrap: true,
                            fontSize: Look.Caption,
                            lineHeight: 1.5f,
                            textColor: theme.MutedText);
                        if (GalleryFonts.Code is { } mono)
                            raw.Font(mono);
                    }
                }
                using (ui.Column(key: 2, gap: 8))
                {
                    ui.Text("In the editor", key: 1, fontSize: Look.Caption, bold: true, textColor: theme.MutedText);
                    ui.RichTextEditor(
                        _pasted,
                        ChangedCommand,
                        Style(),
                        key: 2,
                        label: "Pasted",
                        fillWidth: true,
                        height: 200);
                }
            }
        }
    }

    private static readonly (string Keys, string Does)[] Shortcuts =
    [
        ("Ctrl+B", "Bold"), ("Ctrl+I", "Italic"), ("Ctrl+U", "Underline"), ("Ctrl+K", "Link"),
        ("Tab", "Nest a list item"), ("Shift+Tab", "Bring it back"), ("Shift+Enter", "Line break"), ("Ctrl+Z", "Undo"),
        ("Ctrl+Y", "Redo"), ("Ctrl+Shift+V", "Paste as text"), ("# - 1. > ```", "Start a block"),
        ("**b** *i* `c`", "Mark as you type"),
    ];

    private void ShowWritten()
    {
        _written = _view switch
        {
            1 => _notes.ToMarkdown(),
            2 => _notes.ToHtml(),
            3 => _notes.ToPlainText(),
            _ => "",
        };
    }

    // The editors change their own documents; the window renders again after.
    [Command]
    private void Changed()
    {
    }

    [Command]
    private void ShowView(int view)
    {
        _view = view;
        ShowWritten();
    }

    [Command]
    private void PasteFrom(int snippet)
    {
        _snippet = snippet;
        _pasted.SetText("");
        if (Snippets[snippet].Markdown)
            _pasted.PasteMarkdown(Snippets[snippet].Html);
        else
            _pasted.PasteHtml(Snippets[snippet].Html);
    }

    [Command]
    private void StartAgain()
    {
        _notes.SetHtml(Seed);
        ShowWritten();
    }
}

// Until every page is a class of its own, the shell reaches this one through these.
public sealed partial class GalleryApp
{
    private RichPage? _richPage;

    private RichPage RichPage => _richPage ??= new RichPage(this);

    private void ShowRich(Ui<Command> ui) => RichPage.Render(ui);

    private static void UpdateRich(Msg msg)
    {
    }
}

/// <summary>
/// A monospace face for code, from the system's fonts (null when it has none: code is set in the UI font).
/// </summary>
public static class GalleryFonts
{
    public static FontId? Code;

    private static readonly string[] Mono =
    [
        "/usr/share/fonts/google-noto/NotoSansMono-Regular.ttf",
        "/usr/share/fonts/truetype/noto/NotoSansMono-Regular.ttf",
        "/usr/share/fonts/liberation-mono-fonts/LiberationMono-Regular.ttf",
        "/usr/share/fonts/truetype/liberation/LiberationMono-Regular.ttf",
        "/usr/share/fonts/dejavu-sans-mono-fonts/DejaVuSansMono.ttf",
        "/usr/share/fonts/truetype/dejavu/DejaVuSansMono.ttf",
        "C:/Windows/Fonts/consola.ttf",
        "/System/Library/Fonts/Menlo.ttc",
    ];

    // A serif for Mail's font menu, where the system has one: regular, bold, italic and bold italic.
    public static FontId? Serif;
    public static FontId? SerifBold;
    public static FontId? SerifItalic;
    public static FontId? SerifBoldItalic;

    private static readonly string[] SerifFiles =
    [
        "/usr/share/fonts/google-noto/NotoSerif-{0}.ttf",
        "/usr/share/fonts/truetype/noto/NotoSerif-{0}.ttf",
        "/usr/share/fonts/liberation-serif-fonts/LiberationSerif-{0}.ttf",
        "/usr/share/fonts/truetype/liberation/LiberationSerif-{0}.ttf",
        "/usr/share/fonts/dejavu-serif-fonts/DejaVuSerif-{0}.ttf",
        "/usr/share/fonts/truetype/dejavu/DejaVuSerif-{0}.ttf",
    ];

    public static void Add(GpuCs.Text.FreeType.FontLibrary fonts)
    {
        foreach (string path in Mono)
        {
            if (File.Exists(path))
            {
                Code = fonts.Add(path);
                break;
            }
        }
        foreach (string pattern in SerifFiles)
        {
            if (!File.Exists(string.Format(pattern, "Regular")))
                continue;
            Serif = fonts.Add(string.Format(pattern, "Regular"));
            SerifBold = Face(fonts, pattern, "Bold") ?? Serif;
            SerifItalic = Face(fonts, pattern, "Italic") ?? Serif;
            SerifBoldItalic = Face(fonts, pattern, "BoldItalic") ?? SerifBold;
            break;
        }
    }

    private static FontId? Face(GpuCs.Text.FreeType.FontLibrary fonts, string pattern, string face)
    {
        string path = string.Format(pattern, face);
        return File.Exists(path) ? fonts.Add(path) : null;
    }
}
