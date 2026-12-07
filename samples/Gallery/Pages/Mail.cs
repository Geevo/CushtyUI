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

/// <summary>The composer, its spellchecker and toasts the shell's.</summary>
public sealed partial class MailPage(GalleryApp app) : GalleryView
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

    protected override void Render()
    {
        if (!_ready)
        {
            Init();
        }

        Header(
            "SHOWCASE",
            "Mail",
            "A composer. People go in as chips, with suggestions from the contacts; the toolbar formats the body " +
            "without taking the caret; right click a word for the spellchecker's suggestions. Send shows the HTML " +
            "and plain text that went, and Undo brings the draft back.");

        var shadow = new ColorF(0, 0, 0, Colors.IsDark ? 0.25f : 0.04f);
        using (Column()
            .Height(640).FillWidth().Pad(24).Gap(12)
            .Fill(Colors.Surface).Radius(Look.CardRadius).Border(1, Colors.Border)
            .Shadow(new BoxShadow(0, 1, 2, shadow)).Clip())
        {
            Text("New message").FontSize(Look.Heading).Bold();
            if (_outside.Length > 0)
            {
                Banner(NoticeKind.Warning, _outside).Transition(Transition.Fade());
            }

            using (Field(3, "To"))
            {
                ChipField(_to, _toMatches, ChangedCommand, "Name or address", label: "To").Share();
            }

            using (Expander(_copies, ToggleCopiesCommand, "Cc and Bcc"))
            {
                using (Field(1, "Cc"))
                {
                    ChipField(_copyTo, _copyToMatches, ChangedCommand, label: "Cc").Share();
                }

                using (Field(2, "Bcc"))
                {
                    ChipField(_blindCopyTo, _blindCopyToMatches, ChangedCommand, label: "Bcc").Share();
                }
            }

            using (Field(5, "Subject"))
            {
                TextField(_subject, label: "Subject")
                    .Share().Spellcheck(_checkSpelling).OnContextMenu(SubjectContextMenuCommand);
            }

            using (Column().FillWidth().Grow().Gap(6))
            {
                Toolbar();
                RichTextEditor(
                    _body, ChangedCommand, LinkKeyCommand, Style(), "Message", label: "Message")
                    .FillWidth().Grow().Spellcheck(_checkSpelling).OnContextMenu(BodyContextMenuCommand);
            }

            using (Row().FillWidth().Gap(12).ItemsCenter())
            {
                Text(_status).Grow().FontSize(Look.Small).TextColor(Colors.MutedText);
                SpellingDrop();
                Button(DiscardCommand, "Discard");
                Button(SendCommand, "Send", ButtonKind.Primary).Disabled(_to.Chips.Count == 0);
            }
        }

        if (_context)
        {
            EditContextMenu();
        }

        if (_linkOpen)
        {
            LinkDialog();
        }

        if (_sentHtml != null)
        {
            SentDialog();
        }
    }

    private RichTextStyle Style()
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
    private void Toolbar()
    {
        using (Row().Gap(2).ItemsCenter().WrapItems().KeepsFocus())
        {
            FontDrop();
            SizeDrop();
            ColourDrop();
            ToolGap(4);
            MarkTool(5, RichMark.Bold, "B", "Bold");
            MarkTool(6, RichMark.Italic, "I", "Italic");
            MarkTool(7, RichMark.Underline, "U", "Underline");
            MarkTool(8, RichMark.Strikethrough, "S", "Strikethrough");
            MarkTool(9, RichMark.Code, "<>", "Code");
            ToolGap(10);
            RichBlockKind kind = _body.BlockAt(_body.Caret).Kind;
            BlockTool(11, RichBlockKind.Bullet, kind, "• List", "Bulleted list");
            BlockTool(12, RichBlockKind.Numbered, kind, "1. List", "Numbered list");
            BlockTool(13, RichBlockKind.Quote, kind, "Quote", "Quote");
            BlockTool(14, RichBlockKind.Code, kind, "{ }", "Code block");
            ToolGap(15);
            bool onLink = _body.LinkAt(_body.Caret) != null;
            Tool(16, OpenLinkCommand, "Link", "Link", onLink);
            Tool(17, ClearFormattingCommand, "Clear", "Clear formatting", false);
        }
    }

    private void FontDrop()
    {
        using (MenuButton(1, 1, Families[_family], "Font"))
        {
            if (_menu != 1)
            {
                return;
            }

            using (Menu().OnDismiss(CloseMenuCommand))
            {
                for (int i = 0; i < Families.Length; i++)
                {
                    if (FamilyAvailable(i))
                    {
                        MenuCheck(_family == i, SetFamilyCommand(i), Families[i], id: i);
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

    private void SizeDrop()
    {
        using (MenuButton(2, 2, Sizes[_size], "Size"))
        {
            if (_menu != 2)
            {
                return;
            }

            using (Menu().OnDismiss(CloseMenuCommand))
            {
                for (int i = 0; i < Sizes.Length; i++)
                {
                    MenuCheck(_size == i, SetSizeCommand(i), Sizes[i], id: i);
                }
            }
        }
    }

    private void ColourDrop()
    {
        using (MenuButton(3, 3, null, "Colour"))
        {
            if (_menu != 3)
            {
                return;
            }

            using (Menu().OnDismiss(CloseMenuCommand))
            {
                for (int i = 0; i < Colours.Length; i++)
                {
                    MenuCheck(_colour == i, SetColourCommand(i), Colours[i], id: i);
                }
            }
        }
    }

    // Beside Send: whether to check spelling, and in which languages.
    private void SpellingDrop()
    {
        using (MenuButton(4, 4, "Spelling", "Spelling"))
        {
            if (_menu != 4)
            {
                return;
            }

            using (Menu().OnDismiss(CloseMenuCommand))
            {
                MenuCheck(_checkSpelling, ToggleSpellingCommand, "Check spelling");
                MenuSeparator();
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
                    MenuCheck(on, ToggleLanguageCommand(i), language, id: 3 + i).Disabled(!_checkSpelling);
                }
            }
        }
    }

    private Element<Command> MenuButton(int key, int menu, string? value, string name)
    {
        bool open = _menu == menu;
        Command click = open ? CloseMenuCommand : OpenMenuCommand(menu);
        ColorF fill = open ? Colors.Pressed : ColorF.Transparent;
        ColorF hoverFill = open ? Colors.Pressed : Colors.Hover;
        // Its button, left open for the caller's using to put its menu in.
        Element<Command> drop = Row(id: key, role: Role.Button, label: name)
            .MinHeight(32).Pad(8, 4).Gap(6).ItemsCenter()
            .Fill(fill).HoverFill(hoverFill).Radius(Look.ControlRadius)
            .Tooltip(name).OnClick(click).Expanded(open);
        if (value != null)
        {
            Text(value, role: Role.Decoration).FontSize(Look.Small);
        }
        else
        {
            // The colour menu shows the colour itself: the text's colour while it's automatic.
            ColorF swatch = _colour == 0 ? Colors.Text : ColourValues[_colour];
            Box(role: Role.Decoration).Size(14).Fill(swatch).Radius(7);
        }

        Icon(Chevron, role: Role.Decoration).Size(14).TextColor(Colors.MutedText);
        return drop;
    }

    private void MarkTool(int key, RichMark mark, string glyph, string name)
    {
        RichMarkState state = _body.MarkState(mark);
        Element<Command> tool = Tool(key, ToggleMarkCommand(mark), glyph, name, state == RichMarkState.On, mark);
        if (state == RichMarkState.Mixed)
        {
            tool.Checked(null);
        }
    }

    private void BlockTool(int key, RichBlockKind block, RichBlockKind current, string glyph, string name)
    {
        Tool(key, ToggleBlockCommand(block), glyph, name, block == current);
    }

    // A toolbar button showing its mark in its own label: B in bold, I in italic, U underlined, S struck through.
    private Element<Command> Tool(
        int key, Command click, string glyph, string name, bool on, RichMark look = RichMark.None)
    {
        ColorF fill = on ? Colors.Pressed : ColorF.Transparent;
        ColorF hoverFill = on ? Colors.Pressed : Colors.Hover;
        using (Element<Command> tool = Paragraph(id: key, role: Role.Button, label: name)
            .MinWidth(32).MinHeight(32).Pad(8, 4)
            .Fill(fill).HoverFill(hoverFill).Radius(Look.ControlRadius).FontSize(Look.Small)
            .TextAlign(TextAlign.Center)
            .Tooltip(name).OnClick(click).Checked(on))
        {
            Element<Command> span = Span(glyph);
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

    private void ToolGap(int key)
    {
        using (Column(id: key, role: Role.Decoration).Pad(6, 0))
        {
            Box().Width(1).Height(20).Fill(Colors.Border);
        }
    }

    private Element<Command> Field(int key, string label)
    {
        Element<Command> row = Row(id: key).FillWidth().Gap(12).ItemsCenter();
        Text(label, role: Role.Decoration).Width(64).TextColor(Colors.MutedText);
        return row;
    }

    private void EditContextMenu()
    {
        using (ContextMenu(label: "Edit").OnDismiss(CloseContextMenuCommand))
        {
            if (_misspelling is { } misspelling)
            {
                // The word's suggestions first, as desktops put them, then learning or ignoring it.
                string[] suggestions = misspelling.Suggestions;
                for (int i = 0; i < suggestions.Length; i++)
                {
                    MenuItem(SuggestCommand(i), suggestions[i], id: 20 + i).Bold();
                }

                if (suggestions.Length == 0)
                {
                    MenuItem(CloseContextMenuCommand, "No suggestions").Disabled();
                }

                MenuItem(LearnCommand, Format($"Add “{misspelling.Word}” to dictionary"));
                MenuItem(IgnoreCommand, "Ignore");
                MenuSeparator();
            }

            bool selected = _contextOnSubject ? _subject.HasSelection : _body.HasSelection;
            MenuItem(CutCommand, "Cut", new KeyChord('x', KeyModifiers.Ctrl)).Disabled(!selected);
            MenuItem(CopyCommand, "Copy", new KeyChord('c', KeyModifiers.Ctrl)).Disabled(!selected);
            MenuItem(PasteCommand, "Paste", new KeyChord('v', KeyModifiers.Ctrl));
            if (_contextOnSubject)
            {
                return;
            }

            MenuSeparator();
            bool bold = _body.MarkState(RichMark.Bold) == RichMarkState.On;
            bool italic = _body.MarkState(RichMark.Italic) == RichMarkState.On;
            string link = _body.LinkAt(_body.Caret) != null ? "Edit link…" : "Link…";
            Command toggleBold = ToggleMarkCommand(RichMark.Bold);
            Command toggleItalic = ToggleMarkCommand(RichMark.Italic);
            MenuCheck(bold, toggleBold, "Bold", new KeyChord('b', KeyModifiers.Ctrl));
            MenuCheck(italic, toggleItalic, "Italic", new KeyChord('i', KeyModifiers.Ctrl));
            MenuItem(OpenLinkCommand, link, new KeyChord('k', KeyModifiers.Ctrl));
            MenuItem(ClearFormattingCommand, "Clear formatting");
        }
    }

    private void LinkDialog()
    {
        bool editing = _body.LinkAt(_body.Caret) != null
            || _body.LinkAt(Math.Max(0, _body.SelectionStart)) != null;
        string title = editing ? "Edit link" : "Add a link";
        string help = _body.HasSelection
            ? "The selected text links to this address."
            : "The address goes in at the caret, as a link.";
        using (Dialog(label: title).OnDismiss(CancelLinkCommand))
        {
            DialogTitle(title);
            Text(help).TextColor(Colors.MutedText).Wrap();
            TextField(_address, "https://", label: "Address").FillWidth();
            using (Row().Gap(8).Justify(Justify.End))
            {
                if (editing)
                {
                    Button(RemoveLinkCommand, "Remove link", ButtonKind.Destructive);
                }

                Button(CancelLinkCommand, "Cancel");
                Button(SaveLinkCommand, "OK", ButtonKind.Primary).MinWidth(80).Default();
            }
        }
    }

    private void SentDialog()
    {
        using (Dialog(label: "Message sent").MaxWidth(620).OnDismiss(CloseSentCommand))
        {
            DialogTitle("Message sent");
            Text("HTML").Bold();
            Text(_sentHtml!)
                .Pad(8)
                .Fill(Colors.Hover).Radius(4).FontSize(Look.Small).Font(GalleryFonts.Code ?? FontId.Regular).Wrap()
                .Selectable();
            Text("Plain text").Bold();
            Text(_sentPlain!)
                .Pad(8)
                .Fill(Colors.Hover).Radius(4).FontSize(Look.Small).Wrap().Selectable();
            using (Row().Gap(8).Justify(Justify.End))
            {
                Button(CloseSentCommand, "Close", ButtonKind.Primary).MinWidth(80).Default();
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
