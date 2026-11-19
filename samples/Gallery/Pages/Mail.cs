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

public sealed partial class GalleryApp
{
    public const string ComposeDomain = "example.org";

    private static readonly (string Name, string Address)[] ComposeContacts =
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

    private static readonly VectorPath ComposeChevron =
        VectorPath.Parse("M7 10l5 5 5-5").WithStroke(2, LineCap.Round, LineJoin.Round);
    private static readonly string[] ComposeFamilies = ["Sans", "Serif", "Mono"];
    private static readonly string[] ComposeSizes = ["Small", "Normal", "Large", "Huge"];
    private static readonly float[] ComposeSizeDelta = [-2, 0, 3, 7];
    private static readonly string[] ComposeColours = ["Automatic", "Red", "Green", "Blue", "Purple"];
    private static readonly ColorF[] ComposeColourValues =
    [
        default, // automatic: the theme's text colour
        new(0.84f, 0.23f, 0.23f),
        new(0.18f, 0.6f, 0.32f),
        new(0.2f, 0.45f, 0.9f),
        new(0.58f, 0.36f, 0.86f),
    ];

    private readonly ChipState _composeTo = new();
    private readonly ChipState _composeCc = new();
    private readonly ChipState _composeBcc = new();
    private readonly List<string> _composeToMatches = [];
    private readonly List<string> _composeCcMatches = [];
    private readonly List<string> _composeBccMatches = [];
    private readonly TextEditor _composeSubject = new();
    private readonly RichTextState _composeBody = new();
    private readonly TextEditor _composeAddress = new();
    private int _composeMenu; // the toolbar menu that is open: 0 none, 1 font, 2 size, 3 colour, 4 spelling
    private int _composeFamily;
    private int _composeSize = 1;
    private int _composeColour;
    private bool _composeLinkOpen;
    private bool _composeContext;
    private bool _composeContextSubject; // the context menu is the subject's, not the body's
    private bool _composeCopies;
    private bool _composeReady;
    private bool _composeSpellOn = true;
    private Misspelling? _composeMisspelling;
    private string[] _composeLanguages = [];
    private string? _composeSentHtml;
    private string? _composeSentPlain;
    private char[] _composeClip = new char[256];
    private string _composeOutside = "";
    private string _composeStatus = "Not sent.";
    private ComposeDraft? _composeSent;
    private int _composeSentToast;

    private sealed record ComposeDraft(string[] To, string[] Cc, string[] Bcc, string Subject, string Html);

    // What the tests drive.
    public ChipState MailTo => _composeTo;
    public ChipState MailCc => _composeCc;
    public TextEditor MailSubject => _composeSubject;
    public RichTextState MailBody => _composeBody;
    public bool MailLinkOpen => _composeLinkOpen;
    public string? MailSentHtml => _composeSentHtml;

    private void InitMail()
    {
        _composeReady = true;
        GallerySpelling();
        ComposeFilterAll();
    }

    private void MailPage(Ui<Command> ui)
    {
        Theme theme = ui.Theme;
        if (!_composeReady)
            InitMail();
        Header(ui, "SHOWCASE", "Mail",
            "A composer. People go in as chips, with suggestions from the contacts; the toolbar formats the body " +
            "without taking the caret; right click a word for the spellchecker's suggestions. Send shows the HTML " +
            "and plain text that went, and Undo brings the draft back.");

        var shadow = new ColorF(0, 0, 0, theme.IsDark ? 0.25f : 0.04f);
        using (ui.Column().Key(2)
            .FillWidth().Height(640).Padding(24).Gap(12)
            .Radius(Look.CardRadius).Fill(theme.Surface).Border(1, theme.Border).Clip().Shadow(0, 1, 2, shadow)
            .Begin())
        {
            ui.Text("New message").Key(1).FontSize(Look.Heading).Bold();
            if (_composeOutside.Length > 0)
                ui.Banner(NoticeKind.Warning, _composeOutside).Key(2).Transition(Transition.Fade());

            using (ComposeField(ui, 3, "To"))
                ui.ChipField(_composeTo, _composeToMatches, new Msg(Act.ComposeTo), "Name or address").Key(2).Share()
                    .Label("To");
            using (ui.Expander(_composeCopies, new Msg(Act.ComposeCopies), "Cc and Bcc").Key(4).Begin())
            {
                using (ComposeField(ui, 1, "Cc"))
                    ui.ChipField(_composeCc, _composeCcMatches, new Msg(Act.ComposeCc)).Key(2).Share().Label("Cc");
                using (ComposeField(ui, 2, "Bcc"))
                    ui.ChipField(_composeBcc, _composeBccMatches, new Msg(Act.ComposeBcc)).Key(2).Share().Label("Bcc");
            }
            using (ComposeField(ui, 5, "Subject"))
            {
                ui.TextField(_composeSubject).Key(2).Label("Subject")
                    .Share()
                    .Spellcheck(_composeSpellOn).OnContextMenu(new Msg(Act.ComposeContext, 1));
            }

            using (ui.Column().Key(6).Grow().FillWidth().Gap(6).Begin())
            {
                ComposeToolbar(ui);
                var changed = new Msg(Act.ComposeBody);
                var link = new Msg(Act.ComposeLink);
                ui.RichTextEditor(_composeBody, changed, link, ComposeStyle(theme), "Message")
                    .Key(2).Label("Message")
                    .Grow().FillWidth()
                    .Spellcheck(_composeSpellOn).OnContextMenu(new Msg(Act.ComposeContext));
            }

            using (ui.Row().Key(7).FillWidth().Gap(12).AlignItems(Align.Center).Begin())
            {
                ui.Text(_composeStatus).Key(1).Grow().FontSize(Look.Small).TextColor(theme.MutedText);
                ComposeSpellingDrop(ui);
                ui.Button(new Msg(Act.ComposeDiscard), "Discard").Key(2);
                ui.Button(new Msg(Act.ComposeSend), "Send", ButtonKind.Primary).Key(3)
                    .Disabled(_composeTo.Chips.Count == 0);
            }
        }
        if (_composeContext)
            ComposeContextMenu(ui);
        if (_composeLinkOpen)
            ComposeLinkDialog(ui);
        if (_composeSentHtml != null)
            ComposeSentDialog(ui);
    }

    private RichTextStyle ComposeStyle(Theme theme)
    {
        RichTextStyle style = new() { Code = GalleryFonts.Code };
        if (_composeFamily == 1 && GalleryFonts.Serif is { } serif)
        {
            style = style with
            {
                Regular = serif,
                Bold = GalleryFonts.SerifBold!.Value,
                Italic = GalleryFonts.SerifItalic!.Value,
                BoldItalic = GalleryFonts.SerifBoldItalic!.Value,
            };
        }
        else if (_composeFamily == 2 && GalleryFonts.Code is { } mono)
        {
            style = style with { Regular = mono, Bold = mono, Italic = mono, BoldItalic = mono };
        }
        style.Size = Look.Body + ComposeSizeDelta[_composeSize];
        style.Color = _composeColour == 0 ? default : ComposeColourValues[_composeColour];
        return style;
    }

    // The formatting toolbar. Presses on it leave the focus in the body, so the caret and selection stay put.
    private void ComposeToolbar(Ui<Command> ui)
    {
        using (ui.Row().Key(1).Gap(2).AlignItems(Align.Center).KeepsFocus().WrapItems().Begin())
        {
            ComposeFontDrop(ui);
            ComposeSizeDrop(ui);
            ComposeColourDrop(ui);
            ComposeGap(ui, 4);
            ComposeMark(ui, 5, RichMark.Bold, "B", "Bold");
            ComposeMark(ui, 6, RichMark.Italic, "I", "Italic");
            ComposeMark(ui, 7, RichMark.Underline, "U", "Underline");
            ComposeMark(ui, 8, RichMark.Strikethrough, "S", "Strikethrough");
            ComposeMark(ui, 9, RichMark.Code, "<>", "Code");
            ComposeGap(ui, 10);
            RichBlockKind kind = _composeBody.BlockAt(_composeBody.Caret).Kind;
            ComposeBlockTool(ui, 11, RichBlockKind.Bullet, kind, "• List", "Bulleted list");
            ComposeBlockTool(ui, 12, RichBlockKind.Numbered, kind, "1. List", "Numbered list");
            ComposeBlockTool(ui, 13, RichBlockKind.Quote, kind, "Quote", "Quote");
            ComposeBlockTool(ui, 14, RichBlockKind.Code, kind, "{ }", "Code block");
            ComposeGap(ui, 15);
            bool onLink = _composeBody.LinkAt(_composeBody.Caret) != null;
            ComposeTool(ui, 16, new Msg(Act.ComposeLink, 1), "Link", "Link", onLink);
            ComposeTool(ui, 17, new Msg(Act.ComposeClear), "Clear", "Clear formatting", false);
        }
    }

    private void ComposeFontDrop(Ui<Command> ui)
    {
        using (ComposeDrop(ui, 1, 1, ComposeFamilies[_composeFamily], "Font").Begin())
        {
            if (_composeMenu != 1)
                return;
            using (ui.Menu().OnDismiss(new Msg(Act.ComposeMenuClose)).Begin())
            {
                for (int i = 0; i < ComposeFamilies.Length; i++)
                {
                    if (ComposeFamilyAvailable(i))
                        ui.MenuCheck(_composeFamily == i, new Msg(Act.ComposeFamily, i), ComposeFamilies[i]).Key(i);
                }
            }
        }
    }

    // Sans is always there; serif and mono only where the Gallery found the fonts.
    private static bool ComposeFamilyAvailable(int family)
    {
        return family switch
        {
            1 => GalleryFonts.Serif != null,
            2 => GalleryFonts.Code != null,
            _ => true,
        };
    }

    private void ComposeSizeDrop(Ui<Command> ui)
    {
        using (ComposeDrop(ui, 2, 2, ComposeSizes[_composeSize], "Size").Begin())
        {
            if (_composeMenu != 2)
                return;
            using (ui.Menu().OnDismiss(new Msg(Act.ComposeMenuClose)).Begin())
            {
                for (int i = 0; i < ComposeSizes.Length; i++)
                    ui.MenuCheck(_composeSize == i, new Msg(Act.ComposeSize, i), ComposeSizes[i]).Key(i);
            }
        }
    }

    private void ComposeColourDrop(Ui<Command> ui)
    {
        using (ComposeDrop(ui, 3, 3, null, "Colour").Begin())
        {
            if (_composeMenu != 3)
                return;
            using (ui.Menu().OnDismiss(new Msg(Act.ComposeMenuClose)).Begin())
            {
                for (int i = 0; i < ComposeColours.Length; i++)
                    ui.MenuCheck(_composeColour == i, new Msg(Act.ComposeColour, i), ComposeColours[i]).Key(i);
            }
        }
    }

    // Beside Send: whether to check spelling, and in which languages.
    private void ComposeSpellingDrop(Ui<Command> ui)
    {
        using (ComposeDrop(ui, 4, 4, "Spelling", "Spelling").Begin())
        {
            if (_composeMenu != 4)
                return;
            using (ui.Menu().OnDismiss(new Msg(Act.ComposeMenuClose)).Begin())
            {
                ui.MenuCheck(_composeSpellOn, new Msg(Act.ComposeSpelling), "Check spelling").Key(1);
                ui.MenuSeparator().Key(2);
                if (_composeLanguages.Length == 0)
                    _composeLanguages = SpellChecker.Available();
                SpellChecker checker = GallerySpelling();
                const int MaxLanguages = 12;
                for (int i = 0; i < _composeLanguages.Length && i < MaxLanguages; i++)
                {
                    string language = _composeLanguages[i];
                    bool on = Array.IndexOf(checker.Languages, language) >= 0;
                    ui.MenuCheck(on, new Msg(Act.ComposeLanguage, i), language).Key(3 + i).Disabled(!_composeSpellOn);
                }
            }
        }
    }

    private Element<Command> ComposeDrop(Ui<Command> ui, int key, int menu, string? value, string name)
    {
        Theme theme = ui.Theme;
        bool open = _composeMenu == menu;
        Act click = open ? Act.ComposeMenuClose : Act.ComposeMenu;
        ColorF fill = open ? theme.Pressed : ColorF.Transparent;
        ColorF hoverFill = open ? theme.Pressed : theme.Hover;
        Element<Command> drop = ui.Row().Key(key).Role(Role.Button).Label(name).Expanded(open).Tooltip(name)
            .Gap(6).Padding(8, 4).MinHeight(32).AlignItems(Align.Center)
            .Radius(Look.ControlRadius).Fill(fill).HoverFill(hoverFill)
            .OnClick(new Msg(click, menu));
        using (drop.Begin())
        {
            if (value != null)
            {
                ui.Text(value).Key(1).FontSize(Look.Small).Role(Role.Decoration);
            }
            else
            {
                // The colour menu shows the colour itself: the text's colour while it's automatic.
                ColorF swatch = _composeColour == 0 ? theme.Text : ComposeColourValues[_composeColour];
                ui.Box().Key(1).Role(Role.Decoration).Size(14, 14).Radius(7).Fill(swatch);
            }
            ui.Icon(ComposeChevron).Key(2).Size(14, 14).TextColor(theme.MutedText).Role(Role.Decoration);
        }
        return drop;
    }

    private void ComposeMark(Ui<Command> ui, int key, RichMark mark, string glyph, string name)
    {
        RichMarkState state = _composeBody.MarkState(mark);
        var click = new Msg(Act.ComposeMark, (int)mark);
        Element<Command> tool = ComposeTool(ui, key, click, glyph, name, state == RichMarkState.On, mark);
        if (state == RichMarkState.Mixed)
            tool.Checked(null);
    }

    private static void ComposeBlockTool(
        Ui<Command> ui, int key, RichBlockKind block, RichBlockKind current, string glyph, string name)
    {
        ComposeTool(ui, key, new Msg(Act.ComposeBlock, (int)block), glyph, name, block == current);
    }

    // A toolbar button showing its mark in its own label: B in bold, I in italic, U underlined, S struck through.
    private static Element<Command> ComposeTool(
        Ui<Command> ui, int key, Msg click, string glyph, string name, bool on, RichMark look = RichMark.None)
    {
        Theme theme = ui.Theme;
        ColorF fill = on ? theme.Pressed : ColorF.Transparent;
        ColorF hoverFill = on ? theme.Pressed : theme.Hover;
        Element<Command> tool = ui.Paragraph().Key(key).Role(Role.Button).Label(name).Checked(on).Tooltip(name)
            .MinWidth(32).MinHeight(32).Padding(8, 4)
            .Radius(Look.ControlRadius).TextAlign(TextAlign.Center).FontSize(Look.Small).Fill(fill).HoverFill(hoverFill)
            .OnClick(click);
        using (tool.Begin())
        {
            Element<Command> span = ui.Span(glyph);
            if (look == RichMark.Bold)
                span.Bold();
            else if (look == RichMark.Italic)
                span.Italic();
            else if (look == RichMark.Underline)
                span.Underline();
            else if (look == RichMark.Strikethrough)
                span.Strikethrough();
        }
        return tool;
    }

    private static void ComposeGap(Ui<Command> ui, int key)
    {
        using (ui.Box().Key(key).Padding(6, 0).Role(Role.Decoration).Begin())
            ui.Box().Key(1).Width(1).Height(20).Fill(ui.Theme.Border);
    }

    private static ChildScope<Command> ComposeField(Ui<Command> ui, int key, string label)
    {
        ChildScope<Command> row = ui.Row().Key(key).FillWidth().Gap(12).AlignItems(Align.Center).Begin();
        ui.Text(label).Key(1).Width(64).TextColor(ui.Theme.MutedText).Role(Role.Decoration);
        return row;
    }

    private void ComposeContextMenu(Ui<Command> ui)
    {
        using (ui.ContextMenu().Key(950).OnDismiss(new Msg(Act.ComposeContextClose)).Label("Edit").Begin())
        {
            if (_composeMisspelling is { } misspelling)
            {
                // The word's suggestions first, as desktops put them, then learning or ignoring it.
                string[] suggestions = misspelling.Suggestions;
                for (int i = 0; i < suggestions.Length; i++)
                    ui.MenuItem(new Msg(Act.ComposeSuggestion, i), suggestions[i]).Key(20 + i).Bold();
                if (suggestions.Length == 0)
                    ui.MenuItem(new Msg(Act.ComposeContextClose), "No suggestions").Key(19).Disabled();
                ui.MenuItem(new Msg(Act.ComposeLearn), ui.Format($"Add “{misspelling.Word}” to dictionary")).Key(30);
                ui.MenuItem(new Msg(Act.ComposeIgnore), "Ignore").Key(31);
                ui.MenuSeparator().Key(32);
            }
            bool selected = _composeContextSubject ? _composeSubject.HasSelection : _composeBody.HasSelection;
            ui.MenuItem(new Msg(Act.ComposeCut), "Cut", new KeyChord('x', KeyModifiers.Ctrl)).Key(1)
                .Disabled(!selected);
            ui.MenuItem(new Msg(Act.ComposeCopy), "Copy", new KeyChord('c', KeyModifiers.Ctrl)).Key(2)
                .Disabled(!selected);
            ui.MenuItem(new Msg(Act.ComposePaste), "Paste", new KeyChord('v', KeyModifiers.Ctrl)).Key(3);
            if (_composeContextSubject)
                return;
            ui.MenuSeparator().Key(4);
            bool bold = _composeBody.MarkState(RichMark.Bold) == RichMarkState.On;
            bool italic = _composeBody.MarkState(RichMark.Italic) == RichMarkState.On;
            string link = _composeBody.LinkAt(_composeBody.Caret) != null ? "Edit link…" : "Link…";
            var toggleBold = new Msg(Act.ComposeMark, (int)RichMark.Bold);
            var toggleItalic = new Msg(Act.ComposeMark, (int)RichMark.Italic);
            ui.MenuCheck(bold, toggleBold, "Bold", new KeyChord('b', KeyModifiers.Ctrl)).Key(5);
            ui.MenuCheck(italic, toggleItalic, "Italic", new KeyChord('i', KeyModifiers.Ctrl)).Key(6);
            ui.MenuItem(new Msg(Act.ComposeLink, 1), link, new KeyChord('k', KeyModifiers.Ctrl)).Key(7);
            ui.MenuItem(new Msg(Act.ComposeClear), "Clear formatting").Key(8);
        }
    }

    private void ComposeLinkDialog(Ui<Command> ui)
    {
        bool editing = _composeBody.LinkAt(_composeBody.Caret) != null
            || _composeBody.LinkAt(Math.Max(0, _composeBody.SelectionStart)) != null;
        string title = editing ? "Edit link" : "Add a link";
        string help = _composeBody.HasSelection
            ? "The selected text links to this address."
            : "The address goes in at the caret, as a link.";
        using (ui.Dialog().Key(951).OnDismiss(new Msg(Act.ComposeLinkCancel)).Label(title).Begin())
        {
            ui.DialogTitle(title);
            ui.Text(help).Key(2).Wrap().TextColor(ui.Theme.MutedText);
            ui.TextField(_composeAddress, "https://").Key(3).FillWidth().Label("Address");
            using (ui.Row().Key(4).Gap(8).Justify(Justify.End).Begin())
            {
                if (editing)
                    ui.Button(new Msg(Act.ComposeLinkRemove), "Remove link", ButtonKind.Destructive).Key(1);
                ui.Button(new Msg(Act.ComposeLinkCancel), "Cancel").Key(2);
                ui.Button(new Msg(Act.ComposeLinkOk), "OK", ButtonKind.Primary).Key(3).Default().MinWidth(80);
            }
        }
    }

    private void ComposeSentDialog(Ui<Command> ui)
    {
        Theme theme = ui.Theme;
        using (ui.Dialog().Key(952).OnDismiss(new Msg(Act.ComposeSentClose)).Label("Message sent")
            .MaxWidth(620)
            .Begin())
        {
            ui.DialogTitle("Message sent");
            ui.Text("HTML").Key(2).Bold();
            ui.Text(_composeSentHtml!).Key(3)
                .Padding(8)
                .Radius(4).Fill(theme.Hover).FontSize(Look.Small).Font(GalleryFonts.Code ?? FontId.Regular)
                .Wrap().Selectable();
            ui.Text("Plain text").Key(4).Bold();
            ui.Text(_composeSentPlain!).Key(5)
                .Padding(8)
                .Radius(4).Fill(theme.Hover).FontSize(Look.Small)
                .Wrap().Selectable();
            using (ui.Row().Key(6).Gap(8).Justify(Justify.End).Begin())
                ui.Button(new Msg(Act.ComposeSentClose), "Close", ButtonKind.Primary).Key(1).Default().MinWidth(80);
        }
    }

    private void UpdateMail(UiContext ctx, Msg msg)
    {
        switch (msg.Action)
        {
            case Act.ComposeTo or Act.ComposeCc or Act.ComposeBcc or Act.ComposeBody:
                break; // filtered below; the toolbar reads the body as it renders
            case Act.ComposeCopies:
                _composeCopies = !_composeCopies;
                break;
            case Act.ComposeSend:
                {
                    if (_composeTo.Chips.Count == 0)
                        break;
                    _composeSent = new ComposeDraft(
                        [.. _composeTo.Chips],
                        [.. _composeCc.Chips],
                        [.. _composeBcc.Chips],
                        _composeSubject.Text.ToString(),
                        _composeBody.ToHtml());
                    _composeSentHtml = _composeSent.Html;
                    _composeSentPlain = _composeBody.ToPlainText();
                    int people = _composeTo.Chips.Count + _composeCc.Chips.Count + _composeBcc.Chips.Count;
                    _composeStatus = people == 1 ? "Sent to 1 person." : $"Sent to {people} people.";
                    ComposeClear();
                    _composeSentToast = _toasts.Show("Message sent.", NoticeKind.Success, "Undo");
                    break;
                }
            case Act.ComposeDiscard:
                ComposeClear();
                _composeStatus = "Draft discarded.";
                break;
            case Act.ToastChanged:
                bool undoPressed = _toasts.Event == ToastEvent.Action && _toasts.Target == _composeSentToast;
                if (undoPressed && _composeSent is { } draft)
                {
                    _composeTo.Chips.AddRange(draft.To);
                    _composeCc.Chips.AddRange(draft.Cc);
                    _composeBcc.Chips.AddRange(draft.Bcc);
                    _composeSubject.SetText(draft.Subject);
                    _composeBody.SetHtml(draft.Html);
                    _composeCopies |= draft.Cc.Length + draft.Bcc.Length > 0;
                    _composeStatus = "Not sent: back to the draft.";
                    _composeSent = null;
                }
                break;
            case Act.ComposeSentClose:
                _composeSentHtml = null;
                _composeSentPlain = null;
                break;
            case Act.ComposeMenu:
                _composeMenu = msg.Id;
                break;
            case Act.ComposeMenuClose:
                _composeMenu = 0;
                break;
            case Act.ComposeFamily:
                _composeFamily = msg.Id;
                _composeMenu = 0;
                break;
            case Act.ComposeSize:
                _composeSize = msg.Id;
                _composeMenu = 0;
                break;
            case Act.ComposeColour:
                _composeColour = msg.Id;
                _composeMenu = 0;
                break;
            case Act.ComposeMark:
                _composeBody.ToggleMark((RichMark)msg.Id);
                _composeContext = false;
                break;
            case Act.ComposeBlock:
                _composeBody.ToggleBlock((RichBlockKind)msg.Id);
                break;
            case Act.ComposeClear:
                _composeBody.ClearFormatting();
                _composeContext = false;
                break;
            case Act.ComposeLink:
                // The toolbar, the context menu, Ctrl+K: edit the link here. Ctrl+click on a link: a real client
                // opens it.
                bool opened = msg.Id == 0 && _composeBody.LinkAction == RichLinkAction.Open;
                if (opened && _composeBody.LinkClicked is { } address)
                {
                    _toasts.Show($"Would open {address}", NoticeKind.Info, timeout: 3);
                    break;
                }
                _composeContext = false;
                _composeLinkOpen = true;
                string current = _composeBody.LinkAt(_composeBody.Caret)
                    ?? _composeBody.LinkAt(_composeBody.SelectionStart)
                    ?? "https://";
                _composeAddress.SetText(current);
                _composeAddress.SelectAll();
                break;
            case Act.ComposeLinkOk:
                _composeBody.SetLink(_composeAddress.Text.Trim().ToString());
                _composeLinkOpen = false;
                break;
            case Act.ComposeLinkRemove:
                _composeBody.SetLink(null);
                _composeLinkOpen = false;
                break;
            case Act.ComposeLinkCancel:
                _composeLinkOpen = false;
                break;
            case Act.ComposeContext:
                _composeContext = true;
                _composeContextSubject = msg.Id == 1;
                if (_composeContextSubject)
                    _composeMisspelling = _composeSubject.SpellingAt(_composeSubject.Caret);
                else
                    _composeMisspelling = _composeBody.SpellingAt(_composeBody.Caret);
                break;
            case Act.ComposeContextClose:
                _composeContext = false;
                break;
            case Act.ComposeSuggestion
                when _composeMisspelling is { } misspelling && msg.Id < misspelling.Suggestions.Length:
                string suggestion = misspelling.Suggestions[msg.Id];
                if (_composeContextSubject)
                    _composeSubject.ReplaceSpelling(misspelling, suggestion);
                else
                    _composeBody.ReplaceSpelling(misspelling, suggestion);
                _composeContext = false;
                break;
            case Act.ComposeLearn when _composeMisspelling is { } misspelling:
                GallerySpelling().Learn(misspelling.Word);
                _composeContext = false;
                break;
            case Act.ComposeIgnore when _composeMisspelling is { } misspelling:
                GallerySpelling().Ignore(misspelling.Word);
                _composeContext = false;
                break;
            case Act.ComposeSpelling:
                _composeSpellOn = !_composeSpellOn;
                _composeMenu = 0;
                break;
            case Act.ComposeLanguage when msg.Id < _composeLanguages.Length:
                {
                    // Several languages may be on at once: a word is wrong only if every one says so.
                    SpellChecker checker = GallerySpelling();
                    var list = new List<string>(checker.Languages);
                    if (!list.Remove(_composeLanguages[msg.Id]))
                        list.Add(_composeLanguages[msg.Id]);
                    if (list.Count == 0)
                        break; // keep one
                    checker.Languages = [.. list];
                    _composeMenu = 0;
                    break;
                }
            case Act.ComposeCut or Act.ComposeCopy when _composeContextSubject:
                _composeContext = false;
                if (!_composeSubject.HasSelection)
                    break;
                ctx.TextInput?.SetClipboardText(_composeSubject.SelectedText);
                if (msg.Action == Act.ComposeCut)
                    _composeSubject.DeleteBackward();
                break;
            case Act.ComposePaste when _composeContextSubject:
                _composeContext = false;
                if (ctx.TextInput is not { } plain)
                    break;
                int length = plain.GetClipboardText(ref _composeClip);
                _composeSubject.Insert(_composeClip.AsSpan(0, length));
                break;
            case Act.ComposeCut or Act.ComposeCopy:
                _composeContext = false;
                if (!_composeBody.HasSelection)
                    break;
                ctx.TextInput?.SetClipboard(_composeBody.SelectedText(), _composeBody.SelectedHtml());
                if (msg.Action == Act.ComposeCut)
                    _composeBody.DeleteBackward();
                break;
            case Act.ComposePaste:
                {
                    _composeContext = false;
                    if (ctx.TextInput is not { } input)
                        break;
                    // HTML when the clipboard has it, keeping the formatting; else plain text.
                    int htmlLength = input.GetClipboardHtml(ref _composeClip);
                    if (htmlLength > 0)
                    {
                        _composeBody.PasteHtml(new string(_composeClip, 0, htmlLength));
                    }
                    else
                    {
                        int textLength = input.GetClipboardText(ref _composeClip);
                        _composeBody.Paste(_composeClip.AsSpan(0, textLength));
                    }
                    break;
                }
            default:
                return;
        }
        ComposeFilterAll();
    }

    private void ComposeClear()
    {
        _composeTo.Chips.Clear();
        _composeCc.Chips.Clear();
        _composeBcc.Chips.Clear();
        _composeTo.Editor.SetText("");
        _composeCc.Editor.SetText("");
        _composeBcc.Editor.SetText("");
        _composeSubject.SetText("");
        _composeBody.SetText("");
        _composeLinkOpen = false;
        _composeContext = false;
        _composeMenu = 0;
    }

    private void ComposeFilterAll()
    {
        ComposeFilter(_composeTo, _composeToMatches);
        ComposeFilter(_composeCc, _composeCcMatches);
        ComposeFilter(_composeBcc, _composeBccMatches);
        _composeOutside = ComposeOutside();
    }

    // The contacts whose name or address holds the typed text, leaving out anyone already on the message.
    private void ComposeFilter(ChipState field, List<string> into)
    {
        into.Clear();
        ReadOnlySpan<char> typed = field.Editor.Text.Trim();
        foreach ((string name, string address) in ComposeContacts)
        {
            bool onMessage = _composeTo.Chips.Contains(name)
                || _composeCc.Chips.Contains(name)
                || _composeBcc.Chips.Contains(name);
            if (onMessage)
                continue;
            bool matches = typed.IsEmpty
                || name.AsSpan().Contains(typed, StringComparison.OrdinalIgnoreCase)
                || address.AsSpan().Contains(typed, StringComparison.OrdinalIgnoreCase);
            if (matches)
                into.Add(name);
        }
    }

    // The banner's text while someone outside the domain is on the message, else "".
    private string ComposeOutside()
    {
        string first = "";
        int count = 0;
        foreach (ChipState field in (ReadOnlySpan<ChipState>)[_composeTo, _composeCc, _composeBcc])
        {
            foreach (string chip in field.Chips)
            {
                if (ComposeAddressOf(chip).EndsWith("@" + ComposeDomain, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (count == 0)
                    first = chip;
                count++;
            }
        }
        return count switch
        {
            0 => "",
            1 => $"{first} is outside {ComposeDomain}. Check before sending.",
            _ => $"{first} and {count - 1} more are outside {ComposeDomain}. Check before sending.",
        };
    }

    private static string ComposeAddressOf(string chip)
    {
        foreach ((string name, string address) in ComposeContacts)
        {
            if (name == chip)
                return address;
        }
        return chip; // typed: the chip is the address
    }
}
