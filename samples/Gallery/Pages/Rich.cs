// Rich editor: a document with marks, lists, quotes, code and links, a toolbar that follows the caret, the
// Markdown, HTML and plain text it holds, pasting from a web page, a word processor, webmail and a README,
// Markdown formatted as it is typed, and an empty editor's placeholder.

using GpuCs;
using GpuCs.Desktop;
using GpuCs.Imaging;
using GpuCs.Text;
using GpuCs.UI;

public sealed partial class RichPage : GalleryView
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

    protected override void Render()
    {
        Header("COMPONENTS", "Rich editor",
            "Marks, lists, quotes, code and links, edited in place. It reads and writes HTML and Markdown, pastes "
            + "from other apps, formats Markdown as you type it and undoes in steps that make sense.");

        EditorCard();
        PasteCard();

        using (Grid().Gap(16).Columns(2))
        {
            using (Card(1, "Empty",
                "Its placeholder shows until the first letter. Four lines tall until it is given a height."))
            {
                RichTextEditor(_empty, ChangedCommand, Style(), "Write a note…", label: "Note").FillWidth();
            }

            using (Card(2, "Keys", "Built in, with nothing for the app to do."))
            using (Grid().Gap(8).Columns(2))
            {
                for (int i = 0; i < Shortcuts.Length; i++)
                {
                    using (Row(id: i + 1).Gap(10).ItemsCenter())
                    {
                        Text(Shortcuts[i].Keys)
                            .Pad(6, 2)
                            .Fill(Colors.Hover).Radius(6).Border(1, Colors.Border).FontSize(Look.Caption).Bold();
                        Text(Shortcuts[i].Does).FontSize(Look.Small).TextColor(Colors.MutedText).Ellipsis();
                    }
                }
            }
        }

        if (_toolbar.LinkOpen)
        {
            _toolbar.LinkDialog(CurrentUi);
        }
    }

    private void EditorCard()
    {
        using (Card(2, "The editor",
            "The toolbar follows the caret: a mark is lit when the selection has it all, "
            + "and half lit when only part of it does."))
        {
            using (Row().MinHeight(34).Gap(12).ItemsCenter())
            {
                using (Row().Grow())
                {
                    if (_view == 0)
                    {
                        Show(_toolbar);
                    }
                }

                using (Segmented(label: "Show"))
                {
                    for (int i = 0; i < Views.Length; i++)
                    {
                        Segment(_view == i, ShowViewCommand(i), Views[i], id: i);
                    }
                }
            }

            if (_view == 0)
            {
                RichTextEditor(
                    _notes, ChangedCommand, _toolbar.LinkKeyCommand, Style(), "Release notes",
                    label: "Release notes")
                    .Height(360).FillWidth();
            }
            else
            {
                using (Column()
                    .Height(360).FillWidth().Pad(16, 12).ScrollY().Scrollbars()
                    .Fill(Colors.Field).Radius(Colors.Radius).Border(1, Colors.FieldBorder).Selectable())
                {
                    Element<Command> text = Text(_written).FontSize(Look.Small).Wrap().LineHeight(1.5f);
                    if (GalleryFonts.Code is { } mono)
                    {
                        text.Font(mono);
                    }
                }
            }

            RichBlock block = _notes.BlockAt(_notes.Caret);
            string kind = RichToolbar.BlockNames[(int)block.Kind];
            ReadOnlySpan<char> where = block.IsList ? Format($"{kind}, level {block.Level + 1}") : kind;
            ReadOnlySpan<char> status = _view switch
            {
                0 => where,
                1 => "The Markdown it writes, which it reads back to the same document. "
                    + "Underline has no Markdown, so it is <u>.",
                2 => "The HTML it writes, which it reads back to the same document.",
                _ => "Plain text, for a mail's text part: bullets as “- ”, numbers as “1. ”, quotes as “> ”.",
            };
            using (Row().Gap(16).ItemsCenter())
            {
                Text(status).Grow().FontSize(Look.Small).TextColor(Colors.MutedText).Ellipsis();
                Button(StartAgainCommand, "Start again");
            }
        }
    }

    private void PasteCard()
    {
        using (Card(3, "Paste from anywhere",
            "What a copy from each leaves on the clipboard, and what the editor makes of it. Styles, scripts and "
            + "comments go; what the document can hold stays. A README is Markdown, which an app reads with "
            + "PasteMarkdown. Ctrl+V in the editor above does the same with your own clipboard, and Ctrl+Shift+V "
            + "pastes plain text."))
        {
            using (Segmented(label: "Copied from"))
            {
                for (int i = 0; i < Snippets.Length; i++)
                {
                    Segment(_snippet == i, PasteFromCommand(i), Snippets[i].Name, id: i);
                }
            }

            using (Grid().Gap(16).Columns(2))
            {
                using (Column().Gap(8))
                {
                    Text("On the clipboard").FontSize(Look.Caption).Bold().TextColor(Colors.MutedText);
                    using (Column()
                        .Height(200).FillWidth().Pad(12, 10).ScrollY().Scrollbars()
                        .Fill(Colors.Hover).Radius(Colors.Radius).Selectable())
                    {
                        Element<Command> raw = Text(Snippets[_snippet].Html)
                            .FontSize(Look.Caption).TextColor(Colors.MutedText).Wrap().LineHeight(1.5f);
                        if (GalleryFonts.Code is { } mono)
                        {
                            raw.Font(mono);
                        }
                    }
                }

                using (Column().Gap(8))
                {
                    Text("In the editor").FontSize(Look.Caption).Bold().TextColor(Colors.MutedText);
                    RichTextEditor(_pasted, ChangedCommand, Style(), label: "Pasted")
                        .Height(200).FillWidth();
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
        {
            _pasted.PasteMarkdown(Snippets[snippet].Html);
        }
        else
        {
            _pasted.PasteHtml(Snippets[snippet].Html);
        }
    }

    [Command]
    private void StartAgain()
    {
        _notes.SetHtml(Seed);
        ShowWritten();
    }
}

/// <summary>
/// The faces past the UI's own: code is set in the system's monospace face, which the default fonts include (the UI
/// font where the system has none), and Mail's font menu offers a serif where there is one.
/// </summary>
public static class GalleryFonts
{
    public static FontId? Code = FontId.Monospace;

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
        foreach (string pattern in SerifFiles)
        {
            if (!File.Exists(string.Format(pattern, "Regular")))
            {
                continue;
            }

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
