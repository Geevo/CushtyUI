// Rich editor: a document with marks, lists, quotes, code and links, a toolbar that follows the caret, the
// Markdown, HTML and plain text it holds, pasting from a web page, a word processor, webmail and a README,
// Markdown formatted as it is typed, and an empty editor's placeholder.

using GpuCs;
using GpuCs.Imaging;
using GpuCs.Text;
using GpuCs.UI;
using static Parts;

public sealed partial class GalleryApp
{
    private const string RichSeed =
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

    private static readonly string[] RichViews = ["Edit", "Markdown", "HTML", "Plain text"];
    private static readonly string[] BlockNames =
    [
        "Paragraph", "Bulleted list", "Numbered list", "Quote", "Code block", "Heading 1", "Heading 2", "Heading 3",
    ];

    // The document the toolbar and the link dialog work on: the Rich page's, or the Editor's open one.
    private RichTextState RichTarget => _page == Page.Editor ? EditorState : _rich;

    private readonly RichTextState _rich = WithShortcuts(RichTextState.FromHtml(RichSeed));
    private readonly RichTextState _richEmpty = new() { MarkdownShortcuts = true };
    private readonly RichTextState _pasted = RichTextState.FromHtml(Snippets[0].Html);
    private int _snippet;
    private readonly TextEditor _richAddress = new();
    private int _richView;
    private string _richOut = "";
    private bool _richLinkOpen;

    private static RichTextState WithShortcuts(RichTextState state)
    {
        state.MarkdownShortcuts = true;
        return state;
    }

    private RichTextStyle RichStyle(Theme theme) => new() { Code = GalleryFonts.Code, Size = Look.Body };

    private void ShowRich(Ui<Command> ui)
    {
        Header(ui, "COMPONENTS", "Rich editor",
            "Marks, lists, quotes, code and links, edited in place. It reads and writes HTML and Markdown, pastes "
            + "from other apps, formats Markdown as you type it and undoes in steps that make sense.");

        RichEditorCard(ui);
        RichPasteCard(ui);

        Theme theme = ui.Theme;
        using (ui.Grid(key: 4, gap: 16, columns: 2))
        {
            using (Card(ui, 1, "Empty",
                "Its placeholder shows until the first letter. Four lines tall until it is given a height."))
            {
                ui.RichTextEditor(
                    _richEmpty,
                    new Msg(Act.RichNote),
                    RichStyle(theme),
                    "Write a note…",
                    key: 1,
                    label: "Note",
                    fillWidth: true);
            }

            using (Card(ui, 2, "Keys", "Built in, with nothing for the app to do."))
            using (ui.Grid(key: 1, gap: 8, columns: 2))
            {
                for (int i = 0; i < RichKeys.Length; i++)
                {
                    using (ui.Row(key: i + 1, gap: 10, alignItems: Align.Center))
                    {
                        ui.Text(
                            RichKeys[i].Keys,
                            key: 1,
                            fontSize: Look.Caption,
                            bold: true,
                            padding: (6, 2),
                            radius: 6,
                            fill: theme.Hover,
                            border: (1, theme.Border));
                        ui.Text(
                            RichKeys[i].Does,
                            key: 2,
                            fontSize: Look.Small,
                            textColor: theme.MutedText,
                            ellipsis: true);
                    }
                }
            }
        }

        if (_richLinkOpen)
            RichLinkDialog(ui);
    }

    private void RichEditorCard(Ui<Command> ui)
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
                    if (_richView == 0)
                        RichToolbar(ui);
                }
                using (ui.Segmented(key: 2, label: "Show"))
                {
                    for (int i = 0; i < RichViews.Length; i++)
                        ui.Segment(_richView == i, new Msg(Act.RichView, i), RichViews[i], key: i);
                }
            }

            if (_richView == 0)
            {
                Msg changed = new(Act.RichChanged);
                Msg linkKey = new(Act.RichLinkKey);
                ui.RichTextEditor(
                    _rich,
                    changed,
                    linkKey,
                    RichStyle(theme),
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
                        _richOut,
                        key: 1,
                        wrap: true,
                        lineHeight: 1.5f,
                        fontSize: Look.Small);
                    if (GalleryFonts.Code is { } mono)
                        text.Font(mono);
                }
            }

            Span<char> buffer = stackalloc char[96];
            RichBlock block = RichTarget.BlockAt(RichTarget.Caret);
            ReadOnlySpan<char> where = block.IsList
                ? Format(buffer, $"{BlockNames[(int)block.Kind]}, level {block.Level + 1}")
                : BlockNames[(int)block.Kind];
            ReadOnlySpan<char> status = _richView switch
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
                ui.Button(new Msg(Act.RichReset), "Start again", key: 2);
            }
        }
    }

    private void RichPasteCard(Ui<Command> ui)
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
                    ui.Segment(_snippet == i, new Msg(Act.RichPaste, i), Snippets[i].Name, key: i);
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
                        new Msg(Act.RichNote),
                        RichStyle(theme),
                        key: 2,
                        label: "Pasted",
                        fillWidth: true,
                        height: 200);
                }
            }
        }
    }

    private static readonly (string Keys, string Does)[] RichKeys =
    [
        ("Ctrl+B", "Bold"), ("Ctrl+I", "Italic"), ("Ctrl+U", "Underline"), ("Ctrl+K", "Link"),
        ("Tab", "Nest a list item"), ("Shift+Tab", "Bring it back"), ("Shift+Enter", "Line break"), ("Ctrl+Z", "Undo"),
        ("Ctrl+Y", "Redo"), ("Ctrl+Shift+V", "Paste as text"), ("# - 1. > ```", "Start a block"),
        ("**b** *i* `c`", "Mark as you type"),
    ];

    // Presses on the toolbar leave the focus in the editor, so its caret and selection stay where they are.
    private void RichToolbar(Ui<Command> ui)
    {
        RichBlock block = RichTarget.BlockAt(RichTarget.Caret);
        bool inLink = RichTarget.LinkAt(RichTarget.Caret) != null;
        bool canOutdent = block.IsList && block.Level > 0;
        bool canIndent = block.IsList && block.Level < RichTextState.MaxLevel;
        using (ui.Row(key: 1, gap: 2, alignItems: Align.Center, wrapItems: true).KeepsFocus())
        {
            RichMarkTool(ui, 1, RichMark.Bold, Look.Bold, "Bold");
            RichMarkTool(ui, 2, RichMark.Italic, Look.Italic, "Italic");
            RichMarkTool(ui, 3, RichMark.Underline, Look.Underline, "Underline");
            RichMarkTool(ui, 4, RichMark.Strikethrough, Look.Strike, "Strikethrough");
            RichMarkTool(ui, 5, RichMark.Code, Look.CodeMark, "Code");
            ToolGap(ui, 6);
            RichBlockTool(ui, 7, Look.List, "Bulleted list", RichBlockKind.Bullet, block);
            RichBlockTool(ui, 8, Look.Numbered, "Numbered list", RichBlockKind.Numbered, block);
            RichBlockTool(ui, 9, Look.Quote, "Quote", RichBlockKind.Quote, block);
            RichBlockTool(ui, 10, Look.CodeBlock, "Code block", RichBlockKind.Code, block);
            RichTool(ui, 11, Look.Outdent, "Outdent", new Msg(Act.RichOutdent), false).Disabled(!canOutdent);
            RichTool(ui, 12, Look.Indent, "Indent", new Msg(Act.RichIndent), false).Disabled(!canIndent);
            ToolGap(ui, 13);
            RichTool(ui, 14, Look.Link, inLink ? "Edit link" : "Link", new Msg(Act.RichLinkOpen), inLink);
            RichTool(ui, 15, Look.Eraser, "Clear formatting", new Msg(Act.RichClear), false);
            ToolGap(ui, 16);
            RichTool(ui, 17, Look.Undo, "Undo", new Msg(Act.RichUndo), false).Disabled(!RichTarget.CanUndo);
            RichTool(ui, 18, Look.Redo, "Redo", new Msg(Act.RichRedo), false).Disabled(!RichTarget.CanRedo);
        }
    }

    private void RichMarkTool(Ui<Command> ui, int key, RichMark mark, VectorPath icon, string name)
    {
        RichMarkState state = RichTarget.MarkState(mark);
        bool on = state == RichMarkState.On;
        bool mixed = state == RichMarkState.Mixed;
        Element<Command> tool = RichTool(ui, key, icon, name, new Msg(Act.RichMark, (int)mark), on, mixed);
        if (mixed)
            tool.Checked(null);
    }

    // A block's button, lit when the caret's block is that kind.
    private static void RichBlockTool(
        Ui<Command> ui, int key, VectorPath icon, string name, RichBlockKind kind, RichBlock block) =>
        RichTool(ui, key, icon, name, new Msg(Act.RichBlock, (int)kind), block.Kind == kind);

    // A toolbar button: lit in the accent when on, a faint wash when only part of the selection has it.
    private static Element<Command> RichTool(
        Ui<Command> ui, int key, VectorPath icon, string name, Msg click, bool on, bool mixed = false)
    {
        Theme theme = ui.Theme;
        ColorF fill;
        ColorF iconColor;
        if (on)
        {
            fill = theme.Accent.WithAlpha(theme.IsDark ? 0.24f : 0.14f);
            iconColor = theme.AccentText;
        }
        else if (mixed)
        {
            fill = theme.Accent.WithAlpha(0.07f);
            iconColor = theme.AccentText.WithAlpha(0.7f);
        }
        else
        {
            fill = ColorF.Transparent;
            iconColor = theme.Text;
        }
        using (Element<Command> button = ui.Column(
            key: key,
            role: Role.Button,
            label: name,
            tooltip: name,
            size: 34,
            center: true,
            radius: 8,
            fill: fill,
            hoverFill: on ? fill : theme.Hover,
            pressedFill: theme.Pressed,
            onClick: click).Checked(on))
        {
            ui.Icon(icon, key: 1, role: Role.Decoration, size: 18, textColor: iconColor);
            return button;
        }
    }

    private static void ToolGap(Ui<Command> ui, int key)
    {
        using (ui.Column(key: key, role: Role.Decoration, padding: (6, 0)))
            ui.Box(key: 1, width: 1, height: 20, fill: ui.Theme.Border);
    }

    private void RichLinkDialog(Ui<Command> ui)
    {
        Theme theme = ui.Theme;
        bool editing = RichTarget.LinkAt(RichTarget.Caret) != null
            || RichTarget.LinkAt(RichTarget.SelectionStart) != null;
        string explanation;
        if (editing)
            explanation = "The whole link changes, wherever the caret is in it.";
        else if (RichTarget.HasSelection)
            explanation = "The selected text links to this address.";
        else
            explanation = "The address goes in at the caret, as a link.";
        using (ui.Dialog(key: 901, onDismiss: new Msg(Act.RichLinkCancel)).LabelledBy("gpu-cs.dialog.title"))
        {
            ui.DialogTitle(editing ? "Edit the link" : "Add a link");
            ui.Text(explanation, key: 2, wrap: true, textColor: theme.MutedText);
            ui.TextField(
                _richAddress,
                "https://",
                key: "address",
                label: "Address",
                fillWidth: true,
                onChange: new Msg(Act.RichChanged));
            bool empty = _richAddress.Text.Trim().Length == 0;
            using (ui.Row(key: 5, gap: 8))
            {
                if (editing)
                    ui.Button(new Msg(Act.RichLinkRemove), "Remove", key: 1, minWidth: 80);
                ui.Box(key: 2, grow: true);
                ui.Button(new Msg(Act.RichLinkCancel), "Cancel", key: 3, minWidth: 80);
                ui.Button(
                    new Msg(Act.RichLinkSave),
                    editing ? "Save" : "Add",
                    ButtonKind.Primary,
                    key: 4,
                    minWidth: 80,
                    disabled: empty).Default();
            }
        }
    }

    private void ShowRichOut()
    {
        _richOut = _richView switch
        {
            1 => _rich.ToMarkdown(),
            2 => _rich.ToHtml(),
            3 => _rich.ToPlainText(),
            _ => "",
        };
    }

    private void UpdateRich(Msg msg)
    {
        switch (msg.Action)
        {
            case Act.RichChanged or Act.RichNote:
                break; // the toolbar reads the state as it renders
            case Act.RichMark:
                RichTarget.ToggleMark((RichMark)msg.Id);
                break;
            case Act.RichBlock:
                RichTarget.ToggleBlock((RichBlockKind)msg.Id);
                break;
            case Act.RichIndent:
                RichTarget.Indent();
                break;
            case Act.RichOutdent:
                RichTarget.Outdent();
                break;
            case Act.RichClear:
                RichTarget.ClearFormatting();
                break;
            case Act.RichUndo:
                RichTarget.Undo();
                break;
            case Act.RichRedo:
                RichTarget.Redo();
                break;
            case Act.RichView:
                _richView = msg.Id;
                ShowRichOut();
                break;
            case Act.RichPaste:
                _snippet = msg.Id;
                _pasted.SetText("");
                if (Snippets[msg.Id].Markdown)
                    _pasted.PasteMarkdown(Snippets[msg.Id].Html);
                else
                    _pasted.PasteHtml(Snippets[msg.Id].Html);
                break;
            case Act.RichReset:
                _rich.SetHtml(RichSeed);
                ShowRichOut();
                break;
            case Act.RichLinkKey:
                // Ctrl+click on a link: a browser would open it. Ctrl+K: the link dialog.
                if (RichTarget.LinkAction == RichLinkAction.Open && RichTarget.LinkClicked is { } address)
                {
                    _toasts.Show($"Would open {address}", NoticeKind.Info);
                    break;
                }
                OpenRichLink();
                break;
            case Act.RichLinkOpen:
                OpenRichLink();
                break;
            case Act.RichLinkSave:
                RichTarget.SetLink(_richAddress.Text.Trim().ToString());
                _richLinkOpen = false;
                break;
            case Act.RichLinkRemove:
                RichTarget.SetLink(null);
                _richLinkOpen = false;
                break;
            case Act.RichLinkCancel:
                _richLinkOpen = false;
                break;
        }
    }

    private void OpenRichLink()
    {
        _richLinkOpen = true;
        string address = RichTarget.LinkAt(RichTarget.Caret)
            ?? RichTarget.LinkAt(RichTarget.SelectionStart)
            ?? "https://";
        _richAddress.SetText(address);
        _richAddress.SelectAll();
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
