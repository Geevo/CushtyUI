// Mail: a composer. People as chips with suggestions from the contacts, Cc and Bcc behind an expander, a warning
// while someone outside the company is on it, a rich body with a toolbar that keeps the caret where it was, font,
// size and colour menus, a link dialog, a context menu with the spellchecker's suggestions, and Send, which shows
// the HTML and plain text that went and offers to undo.

using GpuCs;
using GpuCs.Desktop;
using GpuCs.Imaging;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.UI;
using static Parts;

/// <summary>The composer, its spellchecker and toasts the shell's.</summary>
public sealed partial class MailPage(GalleryApp app)
{
    public const string Domain = "example.org";

    private static readonly (string Name, string Address)[] Contacts =
    [
        ("Ann Archer", "ann@example.org"),
        ("Bob Baker", "bob@example.org"),
        ("Bea Brooks", "bea@example.org"),
        ("Cal Cole", "cal@example.org"),
        ("Dee Drake", "dee@example.org"),
        ("Eve Ellis", "eve@example.org"),
        ("Pat Partner", "pat@partner.net"),
        ("Sam Supplier", "sam@supplies.com"),
    ];

    private static readonly VectorPath Chevron =
        VectorPath.Parse("M7 10l5 5 5-5").WithStroke(2, LineCap.Round, LineJoin.Round);
    private static readonly string[] Families = ["Sans", "Serif", "Mono"];
    private static readonly string[] Sizes = ["Small", "Normal", "Large", "Huge"];
    private static readonly float[] SizeSteps = [-2, 0, 3, 7];
    private static readonly string[] Colours = ["Automatic", "Red", "Green", "Blue", "Purple"];
    private static readonly ColorF[] ColourValues =
    [
        default, // automatic: the theme's text colour
        new(0.84f, 0.23f, 0.23f),
        new(0.18f, 0.6f, 0.32f),
        new(0.2f, 0.45f, 0.9f),
        new(0.58f, 0.36f, 0.86f),
    ];

    private readonly GalleryApp _app = app;
    private readonly ChipState _to = new();
    private readonly ChipState _copyTo = new();
    private readonly ChipState _blindCopyTo = new();
    private readonly List<string> _toMatches = [];
    private readonly List<string> _copyToMatches = [];
    private readonly List<string> _blindCopyToMatches = [];
    private readonly TextEditor _subject = new();
    private readonly RichTextState _body = new();
    private readonly TextEditor _address = new();
    private int _menu; // the toolbar menu that is open: 0 none, 1 font, 2 size, 3 colour, 4 spelling
    private int _family;
    private int _size = 1;
    private int _colour;
    private bool _linkOpen;
    private bool _context;
    private bool _contextOnSubject; // the context menu is the subject's, not the body's
    private bool _copies;
    private bool _ready;
    private bool _checkSpelling = true;
    private Misspelling? _misspelling;
    private string[] _languages = [];
    private string? _sentHtml;
    private string? _sentPlain;
    private char[] _clip = new char[256];
    private string _outside = "";
    private string _status = "Not sent.";
    private Draft? _sent;
    private int _sentToast;

    private sealed record Draft(string[] To, string[] Cc, string[] Bcc, string Subject, string Html);

    // What the tests drive.
    public ChipState To => _to;
    public ChipState Cc => _copyTo;
    public TextEditor Subject => _subject;
    public RichTextState Body => _body;
    public bool LinkOpen => _linkOpen;
    public string? SentHtml => _sentHtml;

    private void Init()
    {
        _ready = true;
        _app.GallerySpelling();
        FilterAll();
    }

    public void Render(Ui<Command> ui)
    {
        Theme theme = ui.Theme;
        if (!_ready)
        {
            Init();
        }

        Header(ui, "SHOWCASE", "Mail",
            "A composer. People go in as chips, with suggestions from the contacts; the toolbar formats the body " +
            "without taking the caret; right click a word for the spellchecker's suggestions. Send shows the HTML " +
            "and plain text that went, and Undo brings the draft back.");

        var shadow = new ColorF(0, 0, 0, theme.IsDark ? 0.25f : 0.04f);
        using (ui.Column(
            key: 2,
            fillWidth: true,
            height: 640,
            padding: 24,
            gap: 12,
            radius: Look.CardRadius,
            fill: theme.Surface,
            border: (1, theme.Border),
            clip: true,
            shadow: new BoxShadow(0, 1, 2, shadow)))
        {
            ui.Text("New message", key: 1, fontSize: Look.Heading, bold: true);
            if (_outside.Length > 0)
            {
                ui.Banner(NoticeKind.Warning, _outside, key: 2, transition: Transition.Fade());
            }

            using (Field(ui, 3, "To"))
            {
                ui.ChipField(
                    _to,
                    _toMatches,
                    ChangedCommand,
                    "Name or address",
                    key: 2,
                    share: true,
                    label: "To");
            }

            using (ui.Expander(_copies, ToggleCopiesCommand, "Cc and Bcc", key: 4))
            {
                using (Field(ui, 1, "Cc"))
                {
                    ui.ChipField(
                        _copyTo,
                        _copyToMatches,
                        ChangedCommand,
                        key: 2,
                        share: true,
                        label: "Cc");
                }

                using (Field(ui, 2, "Bcc"))
                {
                    ui.ChipField(
                        _blindCopyTo,
                        _blindCopyToMatches,
                        ChangedCommand,
                        key: 2,
                        share: true,
                        label: "Bcc");
                }
            }

            using (Field(ui, 5, "Subject"))
            {
                ui.TextField(
                    _subject,
                    key: 2,
                    label: "Subject",
                    share: true).Spellcheck(_checkSpelling).OnContextMenu(SubjectContextMenuCommand);
            }

            using (ui.Column(key: 6, grow: true, fillWidth: true, gap: 6))
            {
                Toolbar(ui);
                ui.RichTextEditor(
                    _body,
                    ChangedCommand,
                    LinkKeyCommand,
                    Style(theme),
                    "Message",
                    key: 2,
                    label: "Message",
                    grow: true,
                    fillWidth: true).Spellcheck(_checkSpelling).OnContextMenu(BodyContextMenuCommand);
            }

            using (ui.Row(key: 7, fillWidth: true, gap: 12, alignItems: Align.Center))
            {
                ui.Text(_status, key: 1, grow: true, fontSize: Look.Small, textColor: theme.MutedText);
                SpellingDrop(ui);
                ui.Button(DiscardCommand, "Discard", key: 2);
                ui.Button(
                    SendCommand,
                    "Send",
                    ButtonKind.Primary,
                    key: 3,
                    disabled: _to.Chips.Count == 0);
            }
        }

        if (_context)
        {
            ContextMenu(ui);
        }

        if (_linkOpen)
        {
            LinkDialog(ui);
        }

        if (_sentHtml != null)
        {
            SentDialog(ui);
        }
    }

    private RichTextStyle Style(Theme theme)
    {
        RichTextStyle style = new() { Code = GalleryFonts.Code };
        if (_family == 1 && GalleryFonts.Serif is { } serif)
        {
            style = style with
            {
                Regular = serif,
                Bold = GalleryFonts.SerifBold!.Value,
                Italic = GalleryFonts.SerifItalic!.Value,
                BoldItalic = GalleryFonts.SerifBoldItalic!.Value,
            };
        }
        else if (_family == 2 && GalleryFonts.Code is { } mono)
        {
            style = style with { Regular = mono, Bold = mono, Italic = mono, BoldItalic = mono };
        }

        style.Size = Look.Body + SizeSteps[_size];
        style.Color = _colour == 0 ? default : ColourValues[_colour];
        return style;
    }

    // The formatting toolbar. Presses on it leave the focus in the body, so the caret and selection stay put.
    private void Toolbar(Ui<Command> ui)
    {
        using (ui.Row(key: 1, gap: 2, alignItems: Align.Center, wrapItems: true).KeepsFocus())
        {
            FontDrop(ui);
            SizeDrop(ui);
            ColourDrop(ui);
            ToolGap(ui, 4);
            MarkTool(ui, 5, RichMark.Bold, "B", "Bold");
            MarkTool(ui, 6, RichMark.Italic, "I", "Italic");
            MarkTool(ui, 7, RichMark.Underline, "U", "Underline");
            MarkTool(ui, 8, RichMark.Strikethrough, "S", "Strikethrough");
            MarkTool(ui, 9, RichMark.Code, "<>", "Code");
            ToolGap(ui, 10);
            RichBlockKind kind = _body.BlockAt(_body.Caret).Kind;
            BlockTool(ui, 11, RichBlockKind.Bullet, kind, "• List", "Bulleted list");
            BlockTool(ui, 12, RichBlockKind.Numbered, kind, "1. List", "Numbered list");
            BlockTool(ui, 13, RichBlockKind.Quote, kind, "Quote", "Quote");
            BlockTool(ui, 14, RichBlockKind.Code, kind, "{ }", "Code block");
            ToolGap(ui, 15);
            bool onLink = _body.LinkAt(_body.Caret) != null;
            Tool(ui, 16, OpenLinkCommand, "Link", "Link", onLink);
            Tool(ui, 17, ClearFormattingCommand, "Clear", "Clear formatting", false);
        }
    }

    private void FontDrop(Ui<Command> ui)
    {
        using (MenuButton(ui, 1, 1, Families[_family], "Font"))
        {
            if (_menu != 1)
            {
                return;
            }

            using (ui.Menu(onDismiss: CloseMenuCommand))
            {
                for (int i = 0; i < Families.Length; i++)
                {
                    if (FamilyAvailable(i))
                    {
                        ui.MenuCheck(_family == i, SetFamilyCommand(i), Families[i], key: i);
                    }
                }
            }
        }
    }

    // Sans is always there; serif and mono only where the Gallery found the fonts.
    private static bool FamilyAvailable(int family)
    {
        return family switch
        {
            1 => GalleryFonts.Serif != null,
            2 => GalleryFonts.Code != null,
            _ => true,
        };
    }

    private void SizeDrop(Ui<Command> ui)
    {
        using (MenuButton(ui, 2, 2, Sizes[_size], "Size"))
        {
            if (_menu != 2)
            {
                return;
            }

            using (ui.Menu(onDismiss: CloseMenuCommand))
            {
                for (int i = 0; i < Sizes.Length; i++)
                {
                    ui.MenuCheck(_size == i, SetSizeCommand(i), Sizes[i], key: i);
                }
            }
        }
    }

    private void ColourDrop(Ui<Command> ui)
    {
        using (MenuButton(ui, 3, 3, null, "Colour"))
        {
            if (_menu != 3)
            {
                return;
            }

            using (ui.Menu(onDismiss: CloseMenuCommand))
            {
                for (int i = 0; i < Colours.Length; i++)
                {
                    ui.MenuCheck(_colour == i, SetColourCommand(i), Colours[i], key: i);
                }
            }
        }
    }

    // Beside Send: whether to check spelling, and in which languages.
    private void SpellingDrop(Ui<Command> ui)
    {
        using (MenuButton(ui, 4, 4, "Spelling", "Spelling"))
        {
            if (_menu != 4)
            {
                return;
            }

            using (ui.Menu(onDismiss: CloseMenuCommand))
            {
                ui.MenuCheck(_checkSpelling, ToggleSpellingCommand, "Check spelling", key: 1);
                ui.MenuSeparator(key: 2);
                if (_languages.Length == 0)
                {
                    _languages = SpellChecker.Available();
                }

                SpellChecker checker = _app.GallerySpelling();
                const int MaxLanguages = 12;
                for (int i = 0; i < _languages.Length && i < MaxLanguages; i++)
                {
                    string language = _languages[i];
                    bool on = Array.IndexOf(checker.Languages, language) >= 0;
                    ui.MenuCheck(on, ToggleLanguageCommand(i), language, key: 3 + i, disabled: !_checkSpelling);
                }
            }
        }
    }

    private Element<Command> MenuButton(Ui<Command> ui, int key, int menu, string? value, string name)
    {
        Theme theme = ui.Theme;
        bool open = _menu == menu;
        Command click = open ? CloseMenuCommand : OpenMenuCommand(menu);
        ColorF fill = open ? theme.Pressed : ColorF.Transparent;
        ColorF hoverFill = open ? theme.Pressed : theme.Hover;
        // Its button, left open for the caller's using to put its menu in.
        Element<Command> drop = ui.Row(
            key: key,
            role: Role.Button,
            label: name,
            tooltip: name,
            gap: 6,
            padding: (8, 4),
            minHeight: 32,
            alignItems: Align.Center,
            radius: Look.ControlRadius,
            fill: fill,
            hoverFill: hoverFill,
            onClick: click).Expanded(open);
        if (value != null)
        {
            ui.Text(value, key: 1, fontSize: Look.Small, role: Role.Decoration);
        }
        else
        {
            // The colour menu shows the colour itself: the text's colour while it's automatic.
            ColorF swatch = _colour == 0 ? theme.Text : ColourValues[_colour];
            ui.Box(key: 1, role: Role.Decoration, size: 14, radius: 7, fill: swatch);
        }

        ui.Icon(Chevron, key: 2, size: 14, textColor: theme.MutedText, role: Role.Decoration);
        return drop;
    }

    private void MarkTool(Ui<Command> ui, int key, RichMark mark, string glyph, string name)
    {
        RichMarkState state = _body.MarkState(mark);
        Element<Command> tool = Tool(ui, key, ToggleMarkCommand(mark), glyph, name, state == RichMarkState.On, mark);
        if (state == RichMarkState.Mixed)
        {
            tool.Checked(null);
        }
    }

    private void BlockTool(
        Ui<Command> ui, int key, RichBlockKind block, RichBlockKind current, string glyph, string name)
    {
        Tool(ui, key, ToggleBlockCommand(block), glyph, name, block == current);
    }

    // A toolbar button showing its mark in its own label: B in bold, I in italic, U underlined, S struck through.
    private static Element<Command> Tool(
        Ui<Command> ui, int key, Command click, string glyph, string name, bool on, RichMark look = RichMark.None)
    {
        Theme theme = ui.Theme;
        ColorF fill = on ? theme.Pressed : ColorF.Transparent;
        ColorF hoverFill = on ? theme.Pressed : theme.Hover;
        using (Element<Command> tool = ui.Paragraph(
            key: key,
            role: Role.Button,
            label: name,
            tooltip: name,
            minWidth: 32,
            minHeight: 32,
            padding: (8, 4),
            radius: Look.ControlRadius,
            textAlign: TextAlign.Center,
            fontSize: Look.Small,
            fill: fill,
            hoverFill: hoverFill,
            onClick: click).Checked(on))
        {
            Element<Command> span = ui.Span(glyph);
            if (look == RichMark.Bold)
            {
                span.Bold();
            }
            else if (look == RichMark.Italic)
            {
                span.Italic();
            }
            else if (look == RichMark.Underline)
            {
                span.Underline();
            }
            else if (look == RichMark.Strikethrough)
            {
                span.Strikethrough();
            }

            return tool;
        }
    }

    private static void ToolGap(Ui<Command> ui, int key)
    {
        using (ui.Column(key: key, padding: (6, 0), role: Role.Decoration))
        {
            ui.Box(key: 1, width: 1, height: 20, fill: ui.Theme.Border);
        }
    }

    private static Element<Command> Field(Ui<Command> ui, int key, string label)
    {
        Element<Command> row = ui.Row(key: key, fillWidth: true, gap: 12, alignItems: Align.Center);
        ui.Text(label, key: 1, width: 64, textColor: ui.Theme.MutedText, role: Role.Decoration);
        return row;
    }

    private void ContextMenu(Ui<Command> ui)
    {
        using (ui.ContextMenu(key: 950, label: "Edit", onDismiss: CloseContextMenuCommand))
        {
            if (_misspelling is { } misspelling)
            {
                // The word's suggestions first, as desktops put them, then learning or ignoring it.
                string[] suggestions = misspelling.Suggestions;
                for (int i = 0; i < suggestions.Length; i++)
                {
                    ui.MenuItem(SuggestCommand(i), suggestions[i], key: 20 + i, bold: true);
                }

                if (suggestions.Length == 0)
                {
                    ui.MenuItem(CloseContextMenuCommand, "No suggestions", key: 19, disabled: true);
                }

                ui.MenuItem(LearnCommand, ui.Format($"Add “{misspelling.Word}” to dictionary"), key: 30);
                ui.MenuItem(IgnoreCommand, "Ignore", key: 31);
                ui.MenuSeparator(key: 32);
            }

            bool selected = _contextOnSubject ? _subject.HasSelection : _body.HasSelection;
            ui.MenuItem(
                CutCommand,
                "Cut",
                new KeyChord('x', KeyModifiers.Ctrl),
                key: 1,
                disabled: !selected);
            ui.MenuItem(
                CopyCommand,
                "Copy",
                new KeyChord('c', KeyModifiers.Ctrl),
                key: 2,
                disabled: !selected);
            ui.MenuItem(PasteCommand, "Paste", new KeyChord('v', KeyModifiers.Ctrl), key: 3);
            if (_contextOnSubject)
            {
                return;
            }

            ui.MenuSeparator(key: 4);
            bool bold = _body.MarkState(RichMark.Bold) == RichMarkState.On;
            bool italic = _body.MarkState(RichMark.Italic) == RichMarkState.On;
            string link = _body.LinkAt(_body.Caret) != null ? "Edit link…" : "Link…";
            Command toggleBold = ToggleMarkCommand(RichMark.Bold);
            Command toggleItalic = ToggleMarkCommand(RichMark.Italic);
            ui.MenuCheck(bold, toggleBold, "Bold", new KeyChord('b', KeyModifiers.Ctrl), key: 5);
            ui.MenuCheck(italic, toggleItalic, "Italic", new KeyChord('i', KeyModifiers.Ctrl), key: 6);
            ui.MenuItem(OpenLinkCommand, link, new KeyChord('k', KeyModifiers.Ctrl), key: 7);
            ui.MenuItem(ClearFormattingCommand, "Clear formatting", key: 8);
        }
    }

    private void LinkDialog(Ui<Command> ui)
    {
        bool editing = _body.LinkAt(_body.Caret) != null
            || _body.LinkAt(Math.Max(0, _body.SelectionStart)) != null;
        string title = editing ? "Edit link" : "Add a link";
        string help = _body.HasSelection
            ? "The selected text links to this address."
            : "The address goes in at the caret, as a link.";
        using (ui.Dialog(key: 951, label: title, onDismiss: CancelLinkCommand))
        {
            ui.DialogTitle(title);
            ui.Text(help, key: 2, wrap: true, textColor: ui.Theme.MutedText);
            ui.TextField(_address, "https://", key: 3, fillWidth: true, label: "Address");
            using (ui.Row(key: 4, gap: 8, justify: Justify.End))
            {
                if (editing)
                {
                    ui.Button(RemoveLinkCommand, "Remove link", ButtonKind.Destructive, key: 1);
                }

                ui.Button(CancelLinkCommand, "Cancel", key: 2);
                ui.Button(SaveLinkCommand, "OK", ButtonKind.Primary, key: 3, minWidth: 80).Default();
            }
        }
    }

    private void SentDialog(Ui<Command> ui)
    {
        Theme theme = ui.Theme;
        using (ui.Dialog(key: 952, label: "Message sent", maxWidth: 620, onDismiss: CloseSentCommand))
        {
            ui.DialogTitle("Message sent");
            ui.Text("HTML", key: 2, bold: true);
            ui.Text(
                _sentHtml!,
                key: 3,
                padding: 8,
                radius: 4,
                fill: theme.Hover,
                fontSize: Look.Small).Font(GalleryFonts.Code ?? FontId.Regular).Wrap().Selectable();
            ui.Text("Plain text", key: 4, bold: true);
            ui.Text(
                _sentPlain!,
                key: 5,
                padding: 8,
                radius: 4,
                fill: theme.Hover,
                fontSize: Look.Small,
                wrap: true).Selectable();
            using (ui.Row(key: 6, gap: 8, justify: Justify.End))
            {
                ui.Button(CloseSentCommand, "Close", ButtonKind.Primary, key: 1, minWidth: 80).Default();
            }
        }
    }

    // ---- Commands: each leaves the suggestions and the outside warning filtered to what's on the message --------

    // A chip field or the body changed: the toolbar reads the body as it renders.
    [Command]
    private void Changed() => FilterAll();

    [Command]
    private void ToggleCopies()
    {
        _copies = !_copies;
        FilterAll();
    }

    [Command]
    private void Send()
    {
        if (_to.Chips.Count == 0)
        {
            FilterAll();
            return;
        }

        _sent = new Draft(
            [.. _to.Chips],
            [.. _copyTo.Chips],
            [.. _blindCopyTo.Chips],
            _subject.Text.ToString(),
            _body.ToHtml());
        _sentHtml = _sent.Html;
        _sentPlain = _body.ToPlainText();
        int people = _to.Chips.Count + _copyTo.Chips.Count + _blindCopyTo.Chips.Count;
        _status = people == 1 ? "Sent to 1 person." : $"Sent to {people} people.";
        ClearDraft();
        _sentToast = _app.Toasts.Show("Message sent.", NoticeKind.Success, "Undo");
        FilterAll();
    }

    [Command]
    private void Discard()
    {
        ClearDraft();
        _status = "Draft discarded.";
        FilterAll();
    }

    /// <summary>The shell's toasts changed: Undo on the sent message's toast brings the draft back.</summary>
    public void ToastChanged()
    {
        ToastState toasts = _app.Toasts;
        bool undoPressed = toasts.Event == ToastEvent.Action && toasts.Target == _sentToast;
        if (undoPressed && _sent is { } draft)
        {
            _to.Chips.AddRange(draft.To);
            _copyTo.Chips.AddRange(draft.Cc);
            _blindCopyTo.Chips.AddRange(draft.Bcc);
            _subject.SetText(draft.Subject);
            _body.SetHtml(draft.Html);
            _copies |= draft.Cc.Length + draft.Bcc.Length > 0;
            _status = "Not sent: back to the draft.";
            _sent = null;
        }

        FilterAll();
    }

    [Command]
    private void CloseSent()
    {
        _sentHtml = null;
        _sentPlain = null;
        FilterAll();
    }

    [Command]
    private void OpenMenu(int menu)
    {
        _menu = menu;
        FilterAll();
    }

    [Command]
    private void CloseMenu()
    {
        _menu = 0;
        FilterAll();
    }

    [Command]
    private void SetFamily(int family)
    {
        _family = family;
        _menu = 0;
        FilterAll();
    }

    [Command]
    private void SetSize(int size)
    {
        _size = size;
        _menu = 0;
        FilterAll();
    }

    [Command]
    private void SetColour(int colour)
    {
        _colour = colour;
        _menu = 0;
        FilterAll();
    }

    [Command]
    private void ToggleMark(RichMark mark)
    {
        _body.ToggleMark(mark);
        _context = false;
        FilterAll();
    }

    [Command]
    private void ToggleBlock(RichBlockKind kind)
    {
        _body.ToggleBlock(kind);
        FilterAll();
    }

    [Command]
    private void ClearFormatting()
    {
        _body.ClearFormatting();
        _context = false;
        FilterAll();
    }

    // The body's link key: Ctrl+click on a link, which a real client opens, or Ctrl+K, the link dialog.
    [Command]
    private void LinkKey()
    {
        if (_body.LinkAction == RichLinkAction.Open && _body.LinkClicked is { } address)
        {
            _app.Toasts.Show($"Would open {address}", NoticeKind.Info, timeout: 3);
            FilterAll();
            return;
        }

        OpenLink();
    }

    // The toolbar, the context menu, Ctrl+K: edit the link here.
    [Command]
    private void OpenLink()
    {
        _context = false;
        _linkOpen = true;
        string current = _body.LinkAt(_body.Caret)
            ?? _body.LinkAt(_body.SelectionStart)
            ?? "https://";
        _address.SetText(current);
        _address.SelectAll();
        FilterAll();
    }

    [Command]
    private void SaveLink()
    {
        _body.SetLink(_address.Text.Trim().ToString());
        _linkOpen = false;
        FilterAll();
    }

    [Command]
    private void RemoveLink()
    {
        _body.SetLink(null);
        _linkOpen = false;
        FilterAll();
    }

    [Command]
    private void CancelLink()
    {
        _linkOpen = false;
        FilterAll();
    }

    [Command]
    private void SubjectContextMenu() => OpenContextMenu(onSubject: true);

    [Command]
    private void BodyContextMenu() => OpenContextMenu(onSubject: false);

    private void OpenContextMenu(bool onSubject)
    {
        _context = true;
        _contextOnSubject = onSubject;
        if (onSubject)
        {
            _misspelling = _subject.SpellingAt(_subject.Caret);
        }
        else
        {
            _misspelling = _body.SpellingAt(_body.Caret);
        }

        FilterAll();
    }

    [Command]
    private void CloseContextMenu()
    {
        _context = false;
        FilterAll();
    }

    [Command]
    private void Suggest(int suggestion)
    {
        if (_misspelling is not { } misspelling || suggestion >= misspelling.Suggestions.Length)
        {
            return;
        }

        string replacement = misspelling.Suggestions[suggestion];
        if (_contextOnSubject)
        {
            _subject.ReplaceSpelling(misspelling, replacement);
        }
        else
        {
            _body.ReplaceSpelling(misspelling, replacement);
        }

        _context = false;
        FilterAll();
    }

    [Command]
    private void Learn()
    {
        if (_misspelling is not { } misspelling)
        {
            return;
        }

        _app.GallerySpelling().Learn(misspelling.Word);
        _context = false;
        FilterAll();
    }

    [Command]
    private void Ignore()
    {
        if (_misspelling is not { } misspelling)
        {
            return;
        }

        _app.GallerySpelling().Ignore(misspelling.Word);
        _context = false;
        FilterAll();
    }

    [Command]
    private void ToggleSpelling()
    {
        _checkSpelling = !_checkSpelling;
        _menu = 0;
        FilterAll();
    }

    // Several languages may be on at once: a word is wrong only if every one says so.
    [Command]
    private void ToggleLanguage(int language)
    {
        if (language >= _languages.Length)
        {
            return;
        }

        SpellChecker checker = _app.GallerySpelling();
        var list = new List<string>(checker.Languages);
        if (!list.Remove(_languages[language]))
        {
            list.Add(_languages[language]);
        }

        if (list.Count > 0) // keep one
        {
            checker.Languages = [.. list];
            _menu = 0;
        }

        FilterAll();
    }

    [Command]
    private void Cut(UiContext ui) => CopySelection(ui, cut: true);

    [Command]
    private void Copy(UiContext ui) => CopySelection(ui, cut: false);

    private void CopySelection(UiContext ui, bool cut)
    {
        _context = false;
        if (_contextOnSubject)
        {
            if (_subject.HasSelection)
            {
                ui.TextInput?.SetClipboardText(_subject.SelectedText);
                if (cut)
                {
                    _subject.DeleteBackward();
                }
            }
        }
        else if (_body.HasSelection)
        {
            ui.TextInput?.SetClipboard(_body.SelectedText(), _body.SelectedHtml());
            if (cut)
            {
                _body.DeleteBackward();
            }
        }

        FilterAll();
    }

    [Command]
    private void Paste(UiContext ui)
    {
        _context = false;
        if (ui.TextInput is { } input)
        {
            if (_contextOnSubject)
            {
                PasteIntoSubject(input);
            }
            else
            {
                PasteIntoBody(input);
            }
        }

        FilterAll();
    }

    private void PasteIntoSubject(ITextInputHost input)
    {
        int length = input.GetClipboardText(ref _clip);
        _subject.Insert(_clip.AsSpan(0, length));
    }

    // HTML when the clipboard has it, keeping the formatting; else plain text.
    private void PasteIntoBody(ITextInputHost input)
    {
        int htmlLength = input.GetClipboardHtml(ref _clip);
        if (htmlLength > 0)
        {
            _body.PasteHtml(new string(_clip, 0, htmlLength));
            return;
        }

        int textLength = input.GetClipboardText(ref _clip);
        _body.Paste(_clip.AsSpan(0, textLength));
    }

    private void ClearDraft()
    {
        _to.Chips.Clear();
        _copyTo.Chips.Clear();
        _blindCopyTo.Chips.Clear();
        _to.Editor.SetText("");
        _copyTo.Editor.SetText("");
        _blindCopyTo.Editor.SetText("");
        _subject.SetText("");
        _body.SetText("");
        _linkOpen = false;
        _context = false;
        _menu = 0;
    }

    private void FilterAll()
    {
        Filter(_to, _toMatches);
        Filter(_copyTo, _copyToMatches);
        Filter(_blindCopyTo, _blindCopyToMatches);
        _outside = OutsideWarning();
    }

    // The contacts whose name or address holds the typed text, leaving out anyone already on the message.
    private void Filter(ChipState field, List<string> into)
    {
        into.Clear();
        ReadOnlySpan<char> typed = field.Editor.Text.Trim();
        foreach ((string name, string address) in Contacts)
        {
            bool onMessage = _to.Chips.Contains(name)
                || _copyTo.Chips.Contains(name)
                || _blindCopyTo.Chips.Contains(name);
            if (onMessage)
            {
                continue;
            }

            bool matches = typed.IsEmpty
                || name.AsSpan().Contains(typed, StringComparison.OrdinalIgnoreCase)
                || address.AsSpan().Contains(typed, StringComparison.OrdinalIgnoreCase);
            if (matches)
            {
                into.Add(name);
            }
        }
    }

    // The banner's text while someone outside the domain is on the message, else "".
    private string OutsideWarning()
    {
        string first = "";
        int count = 0;
        foreach (ChipState field in (ReadOnlySpan<ChipState>)[_to, _copyTo, _blindCopyTo])
        {
            foreach (string chip in field.Chips)
            {
                if (AddressOf(chip).EndsWith("@" + Domain, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (count == 0)
                {
                    first = chip;
                }

                count++;
            }
        }

        return count switch
        {
            0 => "",
            1 => $"{first} is outside {Domain}. Check before sending.",
            _ => $"{first} and {count - 1} more are outside {Domain}. Check before sending.",
        };
    }

    private static string AddressOf(string chip)
    {
        foreach ((string name, string address) in Contacts)
        {
            if (name == chip)
            {
                return address;
            }
        }

        return chip; // typed: the chip is the address
    }
}
