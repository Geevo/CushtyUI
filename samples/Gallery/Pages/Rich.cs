// Rich editor: a document with marks, lists, quotes, code and links, a toolbar that follows the caret, the Markdown,
// HTML and plain text it holds, pasting from a web page, a word processor, webmail and a README, Markdown formatted as it
// is typed, and an empty editor's placeholder.

using GpuCs;
using GpuCs.Imaging;
using GpuCs.Text;
using GpuCs.UI;

public sealed partial class GalleryApp
{
    private const string RichSeed =
        "<h2>Release notes, version 2.4</h2>" +
        "<p>This is a rich editor. Select some text and make it <b>bold</b>, <i>italic</i>, <u>underlined</u>, " +
        "<s>struck out</s> or <code>code</code>, from the toolbar or the keys. Press Ctrl+K to " +
        "<a href=\"https://example.com/gpu-cs\">add a link</a>, and Ctrl+click one to follow it.</p>" +
        "<ul><li>Lists nest with Tab<ul><li>and come back out with Shift+Tab</li></ul></li>" +
        "<li>Enter on an empty item leaves the list</li></ul>" +
        "<ol><li>Numbers count for themselves</li><li>and count again when an item moves</li></ol>" +
        "<blockquote>A quote has a bar down its side.</blockquote>" +
        "<pre>var notes = RichTextState.FromHtml(html);\nui.RichTextEditor(notes, changed, link);</pre>";

    private readonly record struct Snippet(string Name, string Html, bool Markdown = false);

    // What the clipboard holds after copying from each: their markup as those apps write it, styles and all.
    private static readonly Snippet[] Snippets =
    [
        new("A web page",
            "<meta charset=\"utf-8\"><div class=\"post\" style=\"font-family: Georgia\"><h3 id=\"why\">Why springs?</h3>" +
            "<p>A spring has no <em>duration</em>: it moves until it rests, and a new target <strong>carries on</strong> " +
            "from where it is. See <a href=\"https://example.com/springs\" target=\"_blank\">the motion page</a>.</p>" +
            "<script>track()</script><!-- footer --></div>"),
        new("A word processor",
            "<html xmlns:o=\"urn:schemas-microsoft-com:office:office\"><head><style>p.MsoNormal{margin:0}</style></head><body>" +
            "<p class=\"MsoNormal\"><b><span style=\"font-size:14pt\">Agenda</span></b></p>" +
            "<p class=\"MsoListParagraph\" style=\"mso-list:l0 level1 lfo1\"><span style=\"mso-list:Ignore\">1.<span>&nbsp;&nbsp;</span></span>Last week&#8217;s numbers</p>" +
            "<p class=\"MsoListParagraph\" style=\"mso-list:l0 level1 lfo1\"><span style=\"mso-list:Ignore\">2.<span>&nbsp;&nbsp;</span></span>The gallery</p>" +
            "<p class=\"MsoListParagraph\" style=\"mso-list:l0 level2 lfo1\"><span style=\"mso-list:Ignore\">a.<span>&nbsp;&nbsp;</span></span><i>Rich editor</i> page</p>" +
            "</body></html>"),
        new("Webmail",
            "<div dir=\"ltr\">Sounds good, see you then.<br><br><div class=\"gmail_quote\"><div class=\"gmail_attr\">On Sat, Ada wrote:</div>" +
            "<blockquote class=\"gmail_quote\" style=\"margin:0 0 0 .8ex;border-left:1px #ccc solid\">Shall we look at the " +
            "<u>rich editor</u> on Monday?</blockquote></div></div>"),
        new("A README",
            "## Building\n\nYou need the **.NET 10 SDK**. Then, from the repo's root:\n\n```sh\ndotnet publish -c Release\n```\n\n" +
            "* Runs on _Linux_ and Windows\n* Draws with [SDL3](https://libsdl.org)\n  1. Vulkan\n  2. Direct3D 12\n\n" +
            "> Text placed as `RichTextState` holds it.", Markdown: true),
    ];

    private static readonly string[] RichViews = ["Edit", "Markdown", "HTML", "Plain text"];
    private static readonly string[] BlockNames = ["Paragraph", "Bulleted list", "Numbered list", "Quote", "Code block", "Heading 1", "Heading 2", "Heading 3"];

    // The document the toolbar and the link dialog work on: the Rich page's, or the Editor's open one.
    private RichTextState RichTarget => _page == Page.Editor ? EdState : _rich;

    private readonly RichTextState _rich = WithShortcuts(RichTextState.FromHtml(RichSeed));
    private readonly RichTextState _richEmpty = new() { MarkdownShortcuts = true };
    private readonly RichTextState _pasted = RichTextState.FromHtml(Snippets[0].Html);
    private int _snippet;
    private readonly TextEditor _richAddress = new();
    private int _richView;
    private string _richOut = "";
    private bool _richLinkOpen;

    private static RichTextState WithShortcuts(RichTextState s)
    {
        s.MarkdownShortcuts = true;
        return s;
    }

    private RichTextStyle RichStyle(Theme t) => new() { Code = GalleryFonts.Code, Size = Look.Body };

    private void RichPage(Ui<Msg> ui)
    {
        Theme t = ui.Theme;
        Header(ui, "COMPONENTS", "Rich editor",
            "Marks, lists, quotes, code and links, edited in place. It reads and writes HTML and Markdown, pastes from other apps, formats Markdown as you type it and undoes in steps that make sense.");

        using (Card(ui, 2, "The editor", "The toolbar follows the caret: a mark is lit when the selection has it all, and half lit when only part of it does."))
        {
            using (ui.Row().Key(1).Gap(12).MinHeight(34).AlignItems(Align.Center).Begin())
            {
                using (ui.Row().Key(1).Grow().Begin())
                    if (_richView == 0) RichToolbar(ui);
                using (ui.Segmented().Key(2).Label("Show").Begin())
                    for (int i = 0; i < RichViews.Length; i++)
                        ui.Segment(_richView == i, new Msg(Act.RichView, i), RichViews[i]).Key(i);
            }

            if (_richView == 0)
                ui.RichTextEditor(_rich, new Msg(Act.RichChanged), new Msg(Act.RichLinkKey), RichStyle(t), "Release notes")
                    .Key(2).FillWidth().Height(360).Label("Release notes");
            else
                using (ui.Column().Key(3).FillWidth().Height(360).Padding(16, 12).Radius(t.Radius).Fill(t.Field).Border(1, t.FieldBorder)
                    .Scroll().Scrollbars().Selectable().Begin())
                {
                    Element<Msg> text = ui.Text(_richOut).Key(1).Wrap().LineHeight(1.5f).FontSize(Look.Small);
                    if (GalleryFonts.Code is { } mono) text.Font(mono);
                }

            Span<char> buf = stackalloc char[96];
            RichBlock block = RichTarget.BlockAt(RichTarget.Caret);
            ReadOnlySpan<char> where = block.IsList
                ? Format(buf, $"{BlockNames[(int)block.Kind]}, level {block.Level + 1}")
                : BlockNames[(int)block.Kind];
            using (ui.Row().Key(4).Gap(16).AlignItems(Align.Center).Begin())
            {
                ui.Text(_richView switch
                    {
                        0 => where,
                        1 => "The Markdown it writes, which it reads back to the same document. Underline has no Markdown, so it is <u>.",
                        2 => "The HTML it writes, which it reads back to the same document.",
                        _ => "Plain text, for a mail's text part: bullets as “- ”, numbers as “1. ”, quotes as “> ”.",
                    })
                    .Key(1).Grow().FontSize(Look.Small).TextColor(t.MutedText).Ellipsis();
                ui.Button(new Msg(Act.RichReset), "Start again").Key(2);
            }
        }

        using (Card(ui, 3, "Paste from anywhere", "What a copy from each leaves on the clipboard, and what the editor makes of it. Styles, scripts and comments go; what the document can hold stays. A README is Markdown, which an app reads with PasteMarkdown. Ctrl+V in the editor above does the same with your own clipboard, and Ctrl+Shift+V pastes plain text."))
        {
            using (ui.Segmented().Key(1).Label("Copied from").Begin())
                for (int i = 0; i < Snippets.Length; i++)
                    ui.Segment(_snippet == i, new Msg(Act.RichPaste, i), Snippets[i].Name).Key(i);
            using (ui.Grid().Key(2).Columns(2).Gap(16).Begin())
            {
                using (ui.Column().Key(1).Gap(8).Begin())
                {
                    ui.Text("On the clipboard").Key(1).FontSize(Look.Caption).Bold().TextColor(t.MutedText);
                    using (ui.Column().Key(2).FillWidth().Height(200).Padding(12, 10).Radius(t.Radius).Fill(t.Hover).Scroll().Scrollbars().Selectable().Begin())
                    {
                        Element<Msg> raw = ui.Text(Snippets[_snippet].Html).Key(1).Wrap().FontSize(Look.Caption).LineHeight(1.5f).TextColor(t.MutedText);
                        if (GalleryFonts.Code is { } mono) raw.Font(mono);
                    }
                }
                using (ui.Column().Key(2).Gap(8).Begin())
                {
                    ui.Text("In the editor").Key(1).FontSize(Look.Caption).Bold().TextColor(t.MutedText);
                    ui.RichTextEditor(_pasted, new Msg(Act.RichNote), RichStyle(t)).Key(2).FillWidth().Height(200).Label("Pasted");
                }
            }
        }

        using (ui.Grid().Key(4).Columns(2).Gap(16).Begin())
        {
            using (Card(ui, 1, "Empty", "Its placeholder shows until the first letter. Four lines tall until it is given a height."))
                ui.RichTextEditor(_richEmpty, new Msg(Act.RichNote), RichStyle(t), "Write a note…").Key(1).FillWidth().Label("Note");

            using (Card(ui, 2, "Keys", "Built in, with nothing for the app to do."))
            using (ui.Grid().Key(1).Columns(2).Gap(8).Begin())
                for (int i = 0; i < RichKeys.Length; i++)
                    using (ui.Row().Key(i + 1).Gap(10).AlignItems(Align.Center).Begin())
                    {
                        ui.Text(RichKeys[i].Keys).Key(1).FontSize(Look.Caption).Bold().Padding(6, 2).Radius(6).Fill(t.Hover).Border(1, t.Border);
                        ui.Text(RichKeys[i].Does).Key(2).FontSize(Look.Small).TextColor(t.MutedText).Ellipsis();
                    }
        }

        if (_richLinkOpen) RichLinkDialog(ui);
    }

    private static readonly (string Keys, string Does)[] RichKeys =
    [
        ("Ctrl+B", "Bold"), ("Ctrl+I", "Italic"), ("Ctrl+U", "Underline"), ("Ctrl+K", "Link"),
        ("Tab", "Nest a list item"), ("Shift+Tab", "Bring it back"), ("Shift+Enter", "Line break"), ("Ctrl+Z", "Undo"),
        ("Ctrl+Y", "Redo"), ("Ctrl+Shift+V", "Paste as text"), ("# - 1. > ```", "Start a block"),
        ("**b** *i* `c`", "Mark as you type"),
    ];

    // Presses on the toolbar leave the focus in the editor, so its caret and selection stay where they are.
    private void RichToolbar(Ui<Msg> ui)
    {
        RichBlock block = RichTarget.BlockAt(RichTarget.Caret);
        using (ui.Row().Key(1).Gap(2).AlignItems(Align.Center).KeepsFocus().WrapItems().Begin())
        {
            RichMarkTool(ui, 1, RichMark.Bold, Look.Bold, "Bold");
            RichMarkTool(ui, 2, RichMark.Italic, Look.Italic, "Italic");
            RichMarkTool(ui, 3, RichMark.Underline, Look.Underline, "Underline");
            RichMarkTool(ui, 4, RichMark.Strikethrough, Look.Strike, "Strikethrough");
            RichMarkTool(ui, 5, RichMark.Code, Look.CodeMark, "Code");
            ToolGap(ui, 6);
            RichTool(ui, 7, Look.List, "Bulleted list", new Msg(Act.RichBlock, (int)RichBlockKind.Bullet), block.Kind == RichBlockKind.Bullet);
            RichTool(ui, 8, Look.Numbered, "Numbered list", new Msg(Act.RichBlock, (int)RichBlockKind.Numbered), block.Kind == RichBlockKind.Numbered);
            RichTool(ui, 9, Look.Quote, "Quote", new Msg(Act.RichBlock, (int)RichBlockKind.Quote), block.Kind == RichBlockKind.Quote);
            RichTool(ui, 10, Look.CodeBlock, "Code block", new Msg(Act.RichBlock, (int)RichBlockKind.Code), block.Kind == RichBlockKind.Code);
            RichTool(ui, 11, Look.Outdent, "Outdent", new Msg(Act.RichOutdent), false).Disabled(!block.IsList || block.Level == 0);
            RichTool(ui, 12, Look.Indent, "Indent", new Msg(Act.RichIndent), false).Disabled(!block.IsList || block.Level >= RichTextState.MaxLevel);
            ToolGap(ui, 13);
            RichTool(ui, 14, Look.Link, RichTarget.LinkAt(RichTarget.Caret) != null ? "Edit link" : "Link", new Msg(Act.RichLinkOpen), RichTarget.LinkAt(RichTarget.Caret) != null);
            RichTool(ui, 15, Look.Eraser, "Clear formatting", new Msg(Act.RichClear), false);
            ToolGap(ui, 16);
            RichTool(ui, 17, Look.Undo, "Undo", new Msg(Act.RichUndo), false).Disabled(!RichTarget.CanUndo);
            RichTool(ui, 18, Look.Redo, "Redo", new Msg(Act.RichRedo), false).Disabled(!RichTarget.CanRedo);
        }
    }

    private void RichMarkTool(Ui<Msg> ui, int key, RichMark mark, VectorPath icon, string name)
    {
        RichMarkState state = RichTarget.MarkState(mark);
        Element<Msg> tool = RichTool(ui, key, icon, name, new Msg(Act.RichMark, (int)mark), state == RichMarkState.On, state == RichMarkState.Mixed);
        if (state == RichMarkState.Mixed) tool.Checked(null);
    }

    // A toolbar button: lit in the accent when on, a faint wash when only part of the selection has it.
    private static Element<Msg> RichTool(Ui<Msg> ui, int key, VectorPath icon, string name, Msg click, bool on, bool mixed = false)
    {
        Theme t = ui.Theme;
        ColorF fill = on ? t.Accent.WithAlpha(t.IsDark ? 0.24f : 0.14f) : mixed ? t.Accent.WithAlpha(0.07f) : ColorF.Transparent;
        Element<Msg> b = ui.Box().Key(key).Size(34, 34).Radius(8).Center().Fill(fill).HoverFill(on ? fill : t.Hover).PressedFill(t.Pressed)
            .OnClick(click).Role(Role.Button).Label(name).Checked(on).Tooltip(name);
        using (b.Begin())
            ui.Icon(icon).Key(1).Size(18, 18).TextColor(on ? t.AccentText : mixed ? t.AccentText.WithAlpha(0.7f) : t.Text).Role(Role.Decoration);
        return b;
    }

    private static void ToolGap(Ui<Msg> ui, int key)
    {
        using (ui.Box().Key(key).Padding(6, 0).Role(Role.Decoration).Begin())
            ui.Box().Key(1).Width(1).Height(20).Fill(ui.Theme.Border);
    }

    private void RichLinkDialog(Ui<Msg> ui)
    {
        Theme t = ui.Theme;
        bool editing = RichTarget.LinkAt(RichTarget.Caret) != null || RichTarget.LinkAt(RichTarget.SelectionStart) != null;
        using (ui.Dialog().Key(901).OnDismiss(new Msg(Act.RichLinkCancel)).LabelledBy("gpu-cs.dialog.title").Begin())
        {
            ui.DialogTitle(editing ? "Edit the link" : "Add a link");
            ui.Text(editing ? "The whole link changes, wherever the caret is in it." : RichTarget.HasSelection ? "The selected text links to this address." : "The address goes in at the caret, as a link.")
                .Key(2).Wrap().TextColor(t.MutedText);
            ui.TextField(_richAddress, "https://").Key("address").FillWidth().Label("Address").OnChange(new Msg(Act.RichChanged));
            bool empty = _richAddress.Text.Trim().Length == 0;
            using (ui.Row().Key(5).Gap(8).Begin())
            {
                if (editing) ui.Button(new Msg(Act.RichLinkRemove), "Remove").Key(1).MinWidth(80);
                ui.Box().Key(2).Grow();
                ui.Button(new Msg(Act.RichLinkCancel), "Cancel").Key(3).MinWidth(80);
                ui.Button(new Msg(Act.RichLinkSave), editing ? "Save" : "Add", ButtonKind.Primary).Key(4).Default().MinWidth(80).Disabled(empty);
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
            case Act.RichChanged or Act.RichNote: break; // the toolbar reads the state as it renders
            case Act.RichMark: RichTarget.ToggleMark((RichMark)msg.Id); break;
            case Act.RichBlock: RichTarget.ToggleBlock((RichBlockKind)msg.Id); break;
            case Act.RichIndent: RichTarget.Indent(); break;
            case Act.RichOutdent: RichTarget.Outdent(); break;
            case Act.RichClear: RichTarget.ClearFormatting(); break;
            case Act.RichUndo: RichTarget.Undo(); break;
            case Act.RichRedo: RichTarget.Redo(); break;
            case Act.RichView: _richView = msg.Id; ShowRichOut(); break;
            case Act.RichPaste:
                _snippet = msg.Id;
                _pasted.SetText("");
                if (Snippets[msg.Id].Markdown) _pasted.PasteMarkdown(Snippets[msg.Id].Html);
                else _pasted.PasteHtml(Snippets[msg.Id].Html);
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
            case Act.RichLinkOpen: OpenRichLink(); break;
            case Act.RichLinkSave:
                RichTarget.SetLink(_richAddress.Text.Trim().ToString());
                _richLinkOpen = false;
                break;
            case Act.RichLinkRemove: RichTarget.SetLink(null); _richLinkOpen = false; break;
            case Act.RichLinkCancel: _richLinkOpen = false; break;
        }
    }

    private void OpenRichLink()
    {
        _richLinkOpen = true;
        _richAddress.SetText(RichTarget.LinkAt(RichTarget.Caret) ?? RichTarget.LinkAt(RichTarget.SelectionStart) ?? "https://");
        _richAddress.SelectAll();
    }
}

/// <summary>A monospace face for code, from the system's fonts (null when it has none: code is set in the UI font).</summary>
public static class GalleryFonts
{
    public static FontId? Code;

    private static readonly string[] Mono =
    [
        "/usr/share/fonts/google-noto/NotoSansMono-Regular.ttf", "/usr/share/fonts/truetype/noto/NotoSansMono-Regular.ttf",
        "/usr/share/fonts/liberation-mono-fonts/LiberationMono-Regular.ttf", "/usr/share/fonts/truetype/liberation/LiberationMono-Regular.ttf",
        "/usr/share/fonts/dejavu-sans-mono-fonts/DejaVuSansMono.ttf", "/usr/share/fonts/truetype/dejavu/DejaVuSansMono.ttf",
        "C:/Windows/Fonts/consola.ttf", "/System/Library/Fonts/Menlo.ttc",
    ];

    // A serif for Mail's font menu, where the system has one: regular, bold, italic and bold italic.
    public static FontId? Serif, SerifBold, SerifItalic, SerifBoldItalic;

    private static readonly string[] SerifFiles =
    [
        "/usr/share/fonts/google-noto/NotoSerif-{0}.ttf", "/usr/share/fonts/truetype/noto/NotoSerif-{0}.ttf",
        "/usr/share/fonts/liberation-serif-fonts/LiberationSerif-{0}.ttf", "/usr/share/fonts/truetype/liberation/LiberationSerif-{0}.ttf",
        "/usr/share/fonts/dejavu-serif-fonts/DejaVuSerif-{0}.ttf", "/usr/share/fonts/truetype/dejavu/DejaVuSerif-{0}.ttf",
    ];

    public static void Add(GpuCs.Text.FreeType.FontLibrary fonts)
    {
        foreach (string path in Mono)
            if (File.Exists(path)) { Code = fonts.Add(path); break; }
        foreach (string pattern in SerifFiles)
        {
            if (!File.Exists(string.Format(pattern, "Regular"))) continue;
            Serif = fonts.Add(string.Format(pattern, "Regular"));
            SerifBold = Face(fonts, pattern, "Bold") ?? Serif;
            SerifItalic = Face(fonts, pattern, "Italic") ?? Serif;
            SerifBoldItalic = Face(fonts, pattern, "BoldItalic") ?? SerifBold;
            break;
        }
    }

    private static FontId? Face(GpuCs.Text.FreeType.FontLibrary fonts, string pattern, string face) =>
        File.Exists(string.Format(pattern, face)) ? fonts.Add(string.Format(pattern, face)) : null;
}
