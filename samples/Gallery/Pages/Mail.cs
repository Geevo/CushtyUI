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
    public const string MlDomain = "example.org";

    private static readonly (string Name, string Address)[] MlContacts =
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

    private static readonly VectorPath MlChevron =
        VectorPath.Parse("M7 10l5 5 5-5").WithStroke(2, LineCap.Round, LineJoin.Round);
    private static readonly string[] MlFamilies = ["Sans", "Serif", "Mono"];
    private static readonly string[] MlSizes = ["Small", "Normal", "Large", "Huge"];
    private static readonly float[] MlSizeDelta = [-2, 0, 3, 7];
    private static readonly string[] MlColours = ["Automatic", "Red", "Green", "Blue", "Purple"];
    private static readonly ColorF[] MlColourValues =
    [
        default, // automatic: the theme's text colour
        new(0.84f, 0.23f, 0.23f),
        new(0.18f, 0.6f, 0.32f),
        new(0.2f, 0.45f, 0.9f),
        new(0.58f, 0.36f, 0.86f),
    ];

    private readonly ChipState _mlTo = new();
    private readonly ChipState _mlCc = new();
    private readonly ChipState _mlBcc = new();
    private readonly List<string> _mlToMatches = [];
    private readonly List<string> _mlCcMatches = [];
    private readonly List<string> _mlBccMatches = [];
    private readonly TextEditor _mlSubject = new();
    private readonly RichTextState _mlBody = new();
    private readonly TextEditor _mlAddress = new();
    private int _mlMenu; // the toolbar menu that is open: 0 none, 1 font, 2 size, 3 colour, 4 spelling
    private int _mlFamily;
    private int _mlSize = 1;
    private int _mlColour;
    private bool _mlLinkOpen;
    private bool _mlContext;
    private bool _mlContextSubject; // the context menu is the subject's, not the body's
    private bool _mlCopies;
    private bool _mlReady;
    private bool _mlSpellOn = true;
    private Misspelling? _mlMisspelling;
    private string[] _mlLanguages = [];
    private string? _mlSentHtml;
    private string? _mlSentPlain;
    private char[] _mlClip = new char[256];
    private string _mlOutside = "";
    private string _mlStatus = "Not sent.";
    private MlDraft? _mlSent;
    private int _mlSentToast;

    private sealed record MlDraft(string[] To, string[] Cc, string[] Bcc, string Subject, string Html);

    // What the tests drive.
    public ChipState MailTo => _mlTo;
    public ChipState MailCc => _mlCc;
    public TextEditor MailSubject => _mlSubject;
    public RichTextState MailBody => _mlBody;
    public bool MailLinkOpen => _mlLinkOpen;
    public string? MailSentHtml => _mlSentHtml;

    private void InitMail()
    {
        _mlReady = true;
        GallerySpelling();
        MlFilterAll();
    }

    private void MailPage(Ui<Msg> ui)
    {
        Theme t = ui.Theme;
        if (!_mlReady)
            InitMail();
        Header(ui, "SHOWCASE", "Mail",
            "A composer. People go in as chips, with suggestions from the contacts; the toolbar formats the body " +
            "without taking the caret; right click a word for the spellchecker's suggestions. Send shows the HTML " +
            "and plain text that went, and Undo brings the draft back.");

        var shadow = new ColorF(0, 0, 0, t.IsDark ? 0.25f : 0.04f);
        using (ui.Column().Key(2)
            .FillWidth().Height(640).Padding(24).Gap(12)
            .Radius(Look.CardRadius).Fill(t.Surface).Border(1, t.Border).Clip().Shadow(0, 1, 2, shadow)
            .Begin())
        {
            ui.Text("New message").Key(1).FontSize(Look.Heading).Bold();
            if (_mlOutside.Length > 0)
                ui.Banner(NoticeKind.Warning, _mlOutside).Key(2).Transition(Transition.Fade());

            using (MlField(ui, 3, "To"))
                ui.ChipField(_mlTo, _mlToMatches, new Msg(Act.MlTo), "Name or address").Key(2).Share().Label("To");
            using (ui.Expander(_mlCopies, new Msg(Act.MlCopies), "Cc and Bcc").Key(4).Begin())
            {
                using (MlField(ui, 1, "Cc"))
                    ui.ChipField(_mlCc, _mlCcMatches, new Msg(Act.MlCc)).Key(2).Share().Label("Cc");
                using (MlField(ui, 2, "Bcc"))
                    ui.ChipField(_mlBcc, _mlBccMatches, new Msg(Act.MlBcc)).Key(2).Share().Label("Bcc");
            }
            using (MlField(ui, 5, "Subject"))
            {
                ui.TextField(_mlSubject).Key(2).Label("Subject")
                    .Share()
                    .Spellcheck(_mlSpellOn).OnContextMenu(new Msg(Act.MlContext, 1));
            }

            using (ui.Column().Key(6).Grow().FillWidth().Gap(6).Begin())
            {
                MlToolbar(ui);
                ui.RichTextEditor(_mlBody, new Msg(Act.MlBody), new Msg(Act.MlLink), MlStyle(t), "Message")
                    .Key(2).Label("Message")
                    .Grow().FillWidth()
                    .Spellcheck(_mlSpellOn).OnContextMenu(new Msg(Act.MlContext));
            }

            using (ui.Row().Key(7).FillWidth().Gap(12).AlignItems(Align.Center).Begin())
            {
                ui.Text(_mlStatus).Key(1).Grow().FontSize(Look.Small).TextColor(t.MutedText);
                MlSpellingDrop(ui);
                ui.Button(new Msg(Act.MlDiscard), "Discard").Key(2);
                ui.Button(new Msg(Act.MlSend), "Send", ButtonKind.Primary).Key(3).Disabled(_mlTo.Chips.Count == 0);
            }
        }
        if (_mlContext)
            MlContextMenu(ui);
        if (_mlLinkOpen)
            MlLinkDialog(ui);
        if (_mlSentHtml != null)
            MlSentDialog(ui);
    }

    private RichTextStyle MlStyle(Theme t)
    {
        RichTextStyle style = new() { Code = GalleryFonts.Code };
        if (_mlFamily == 1 && GalleryFonts.Serif is { } serif)
        {
            style = style with
            {
                Regular = serif,
                Bold = GalleryFonts.SerifBold!.Value,
                Italic = GalleryFonts.SerifItalic!.Value,
                BoldItalic = GalleryFonts.SerifBoldItalic!.Value,
            };
        }
        else if (_mlFamily == 2 && GalleryFonts.Code is { } mono)
        {
            style = style with { Regular = mono, Bold = mono, Italic = mono, BoldItalic = mono };
        }
        style.Size = Look.Body + MlSizeDelta[_mlSize];
        style.Color = _mlColour == 0 ? default : MlColourValues[_mlColour];
        return style;
    }

    // The formatting toolbar. Presses on it leave the focus in the body, so the caret and selection stay put.
    private void MlToolbar(Ui<Msg> ui)
    {
        using (ui.Row().Key(1).Gap(2).AlignItems(Align.Center).KeepsFocus().WrapItems().Begin())
        {
            MlFontDrop(ui);
            MlSizeDrop(ui);
            MlColourDrop(ui);
            MlGap(ui, 4);
            MlMark(ui, 5, RichMark.Bold, "B", "Bold");
            MlMark(ui, 6, RichMark.Italic, "I", "Italic");
            MlMark(ui, 7, RichMark.Underline, "U", "Underline");
            MlMark(ui, 8, RichMark.Strikethrough, "S", "Strikethrough");
            MlMark(ui, 9, RichMark.Code, "<>", "Code");
            MlGap(ui, 10);
            RichBlockKind kind = _mlBody.BlockAt(_mlBody.Caret).Kind;
            MlBlockTool(ui, 11, RichBlockKind.Bullet, kind, "• List", "Bulleted list");
            MlBlockTool(ui, 12, RichBlockKind.Numbered, kind, "1. List", "Numbered list");
            MlBlockTool(ui, 13, RichBlockKind.Quote, kind, "Quote", "Quote");
            MlBlockTool(ui, 14, RichBlockKind.Code, kind, "{ }", "Code block");
            MlGap(ui, 15);
            bool onLink = _mlBody.LinkAt(_mlBody.Caret) != null;
            MlTool(ui, 16, new Msg(Act.MlLink, 1), "Link", "Link", onLink);
            MlTool(ui, 17, new Msg(Act.MlClear), "Clear", "Clear formatting", false);
        }
    }

    private void MlFontDrop(Ui<Msg> ui)
    {
        using (MlDrop(ui, 1, 1, MlFamilies[_mlFamily], "Font").Begin())
        {
            if (_mlMenu != 1)
                return;
            using (ui.Menu().OnDismiss(new Msg(Act.MlMenuClose)).Begin())
            {
                for (int i = 0; i < MlFamilies.Length; i++)
                {
                    if (MlFamilyAvailable(i))
                        ui.MenuCheck(_mlFamily == i, new Msg(Act.MlFamily, i), MlFamilies[i]).Key(i);
                }
            }
        }
    }

    // Sans is always there; serif and mono only where the Gallery found the fonts.
    private static bool MlFamilyAvailable(int family)
    {
        return family switch
        {
            1 => GalleryFonts.Serif != null,
            2 => GalleryFonts.Code != null,
            _ => true,
        };
    }

    private void MlSizeDrop(Ui<Msg> ui)
    {
        using (MlDrop(ui, 2, 2, MlSizes[_mlSize], "Size").Begin())
        {
            if (_mlMenu != 2)
                return;
            using (ui.Menu().OnDismiss(new Msg(Act.MlMenuClose)).Begin())
            {
                for (int i = 0; i < MlSizes.Length; i++)
                    ui.MenuCheck(_mlSize == i, new Msg(Act.MlSize, i), MlSizes[i]).Key(i);
            }
        }
    }

    private void MlColourDrop(Ui<Msg> ui)
    {
        using (MlDrop(ui, 3, 3, null, "Colour").Begin())
        {
            if (_mlMenu != 3)
                return;
            using (ui.Menu().OnDismiss(new Msg(Act.MlMenuClose)).Begin())
            {
                for (int i = 0; i < MlColours.Length; i++)
                    ui.MenuCheck(_mlColour == i, new Msg(Act.MlColour, i), MlColours[i]).Key(i);
            }
        }
    }

    // Beside Send: whether to check spelling, and in which languages.
    private void MlSpellingDrop(Ui<Msg> ui)
    {
        using (MlDrop(ui, 4, 4, "Spelling", "Spelling").Begin())
        {
            if (_mlMenu != 4)
                return;
            using (ui.Menu().OnDismiss(new Msg(Act.MlMenuClose)).Begin())
            {
                ui.MenuCheck(_mlSpellOn, new Msg(Act.MlSpelling), "Check spelling").Key(1);
                ui.MenuSeparator().Key(2);
                if (_mlLanguages.Length == 0)
                    _mlLanguages = SpellChecker.Available();
                SpellChecker checker = GallerySpelling();
                const int MaxLanguages = 12;
                for (int i = 0; i < _mlLanguages.Length && i < MaxLanguages; i++)
                {
                    string language = _mlLanguages[i];
                    bool on = Array.IndexOf(checker.Languages, language) >= 0;
                    ui.MenuCheck(on, new Msg(Act.MlLanguage, i), language).Key(3 + i).Disabled(!_mlSpellOn);
                }
            }
        }
    }

    private Element<Msg> MlDrop(Ui<Msg> ui, int key, int menu, string? value, string name)
    {
        Theme t = ui.Theme;
        bool open = _mlMenu == menu;
        Act click = open ? Act.MlMenuClose : Act.MlMenu;
        ColorF fill = open ? t.Pressed : ColorF.Transparent;
        ColorF hoverFill = open ? t.Pressed : t.Hover;
        Element<Msg> drop = ui.Row().Key(key).Role(Role.Button).Label(name).Expanded(open).Tooltip(name)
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
                ColorF swatch = _mlColour == 0 ? t.Text : MlColourValues[_mlColour];
                ui.Box().Key(1).Role(Role.Decoration).Size(14, 14).Radius(7).Fill(swatch);
            }
            ui.Icon(MlChevron).Key(2).Size(14, 14).TextColor(t.MutedText).Role(Role.Decoration);
        }
        return drop;
    }

    private void MlMark(Ui<Msg> ui, int key, RichMark mark, string glyph, string name)
    {
        RichMarkState state = _mlBody.MarkState(mark);
        var click = new Msg(Act.MlMark, (int)mark);
        Element<Msg> tool = MlTool(ui, key, click, glyph, name, state == RichMarkState.On, mark);
        if (state == RichMarkState.Mixed)
            tool.Checked(null);
    }

    private static void MlBlockTool(
        Ui<Msg> ui, int key, RichBlockKind block, RichBlockKind current, string glyph, string name)
    {
        MlTool(ui, key, new Msg(Act.MlBlock, (int)block), glyph, name, block == current);
    }

    // A toolbar button showing its mark in its own label: B in bold, I in italic, U underlined, S struck through.
    private static Element<Msg> MlTool(
        Ui<Msg> ui, int key, Msg click, string glyph, string name, bool on, RichMark look = RichMark.None)
    {
        Theme t = ui.Theme;
        ColorF fill = on ? t.Pressed : ColorF.Transparent;
        ColorF hoverFill = on ? t.Pressed : t.Hover;
        Element<Msg> tool = ui.Paragraph().Key(key).Role(Role.Button).Label(name).Checked(on).Tooltip(name)
            .MinWidth(32).MinHeight(32).Padding(8, 4)
            .Radius(Look.ControlRadius).TextAlign(TextAlign.Center).FontSize(Look.Small).Fill(fill).HoverFill(hoverFill)
            .OnClick(click);
        using (tool.Begin())
        {
            Element<Msg> span = ui.Span(glyph);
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

    private static void MlGap(Ui<Msg> ui, int key)
    {
        using (ui.Box().Key(key).Padding(6, 0).Role(Role.Decoration).Begin())
            ui.Box().Key(1).Width(1).Height(20).Fill(ui.Theme.Border);
    }

    private static ChildScope<Msg> MlField(Ui<Msg> ui, int key, string label)
    {
        ChildScope<Msg> row = ui.Row().Key(key).FillWidth().Gap(12).AlignItems(Align.Center).Begin();
        ui.Text(label).Key(1).Width(64).TextColor(ui.Theme.MutedText).Role(Role.Decoration);
        return row;
    }

    private void MlContextMenu(Ui<Msg> ui)
    {
        using (ui.ContextMenu().Key(950).OnDismiss(new Msg(Act.MlContextClose)).Label("Edit").Begin())
        {
            if (_mlMisspelling is { } misspelling)
            {
                // The word's suggestions first, as desktops put them, then learning or ignoring it.
                string[] suggestions = misspelling.Suggestions;
                for (int i = 0; i < suggestions.Length; i++)
                    ui.MenuItem(new Msg(Act.MlSuggestion, i), suggestions[i]).Key(20 + i).Bold();
                if (suggestions.Length == 0)
                    ui.MenuItem(new Msg(Act.MlContextClose), "No suggestions").Key(19).Disabled();
                ui.MenuItem(new Msg(Act.MlLearn), ui.Format($"Add “{misspelling.Word}” to dictionary")).Key(30);
                ui.MenuItem(new Msg(Act.MlIgnore), "Ignore").Key(31);
                ui.MenuSeparator().Key(32);
            }
            bool selected = _mlContextSubject ? _mlSubject.HasSelection : _mlBody.HasSelection;
            ui.MenuItem(new Msg(Act.MlCut), "Cut", new KeyChord('x', KeyModifiers.Ctrl)).Key(1).Disabled(!selected);
            ui.MenuItem(new Msg(Act.MlCopy), "Copy", new KeyChord('c', KeyModifiers.Ctrl)).Key(2).Disabled(!selected);
            ui.MenuItem(new Msg(Act.MlPaste), "Paste", new KeyChord('v', KeyModifiers.Ctrl)).Key(3);
            if (_mlContextSubject)
                return;
            ui.MenuSeparator().Key(4);
            bool bold = _mlBody.MarkState(RichMark.Bold) == RichMarkState.On;
            bool italic = _mlBody.MarkState(RichMark.Italic) == RichMarkState.On;
            string link = _mlBody.LinkAt(_mlBody.Caret) != null ? "Edit link…" : "Link…";
            var toggleBold = new Msg(Act.MlMark, (int)RichMark.Bold);
            var toggleItalic = new Msg(Act.MlMark, (int)RichMark.Italic);
            ui.MenuCheck(bold, toggleBold, "Bold", new KeyChord('b', KeyModifiers.Ctrl)).Key(5);
            ui.MenuCheck(italic, toggleItalic, "Italic", new KeyChord('i', KeyModifiers.Ctrl)).Key(6);
            ui.MenuItem(new Msg(Act.MlLink, 1), link, new KeyChord('k', KeyModifiers.Ctrl)).Key(7);
            ui.MenuItem(new Msg(Act.MlClear), "Clear formatting").Key(8);
        }
    }

    private void MlLinkDialog(Ui<Msg> ui)
    {
        bool editing = _mlBody.LinkAt(_mlBody.Caret) != null
            || _mlBody.LinkAt(Math.Max(0, _mlBody.SelectionStart)) != null;
        string title = editing ? "Edit link" : "Add a link";
        string help = _mlBody.HasSelection
            ? "The selected text links to this address."
            : "The address goes in at the caret, as a link.";
        using (ui.Dialog().Key(951).OnDismiss(new Msg(Act.MlLinkCancel)).Label(title).Begin())
        {
            ui.DialogTitle(title);
            ui.Text(help).Key(2).Wrap().TextColor(ui.Theme.MutedText);
            ui.TextField(_mlAddress, "https://").Key(3).FillWidth().Label("Address");
            using (ui.Row().Key(4).Gap(8).Justify(Justify.End).Begin())
            {
                if (editing)
                    ui.Button(new Msg(Act.MlLinkRemove), "Remove link", ButtonKind.Destructive).Key(1);
                ui.Button(new Msg(Act.MlLinkCancel), "Cancel").Key(2);
                ui.Button(new Msg(Act.MlLinkOk), "OK", ButtonKind.Primary).Key(3).Default().MinWidth(80);
            }
        }
    }

    private void MlSentDialog(Ui<Msg> ui)
    {
        Theme t = ui.Theme;
        using (ui.Dialog().Key(952).OnDismiss(new Msg(Act.MlSentClose)).Label("Message sent").MaxWidth(620).Begin())
        {
            ui.DialogTitle("Message sent");
            ui.Text("HTML").Key(2).Bold();
            ui.Text(_mlSentHtml!).Key(3)
                .Padding(8)
                .Radius(4).Fill(t.Hover).FontSize(Look.Small).Font(GalleryFonts.Code ?? FontId.Regular)
                .Wrap().Selectable();
            ui.Text("Plain text").Key(4).Bold();
            ui.Text(_mlSentPlain!).Key(5)
                .Padding(8)
                .Radius(4).Fill(t.Hover).FontSize(Look.Small)
                .Wrap().Selectable();
            using (ui.Row().Key(6).Gap(8).Justify(Justify.End).Begin())
                ui.Button(new Msg(Act.MlSentClose), "Close", ButtonKind.Primary).Key(1).Default().MinWidth(80);
        }
    }

    private void UpdateMail(UiContext ctx, Msg msg)
    {
        switch (msg.Action)
        {
            case Act.MlTo or Act.MlCc or Act.MlBcc or Act.MlBody:
                break; // filtered below; the toolbar reads the body as it renders
            case Act.MlCopies:
                _mlCopies = !_mlCopies;
                break;
            case Act.MlSend:
                {
                    if (_mlTo.Chips.Count == 0)
                        break;
                    _mlSent = new MlDraft(
                        [.. _mlTo.Chips],
                        [.. _mlCc.Chips],
                        [.. _mlBcc.Chips],
                        _mlSubject.Text.ToString(),
                        _mlBody.ToHtml());
                    _mlSentHtml = _mlSent.Html;
                    _mlSentPlain = _mlBody.ToPlainText();
                    int people = _mlTo.Chips.Count + _mlCc.Chips.Count + _mlBcc.Chips.Count;
                    _mlStatus = people == 1 ? "Sent to 1 person." : $"Sent to {people} people.";
                    MlClear();
                    _mlSentToast = _toasts.Show("Message sent.", NoticeKind.Success, "Undo");
                    break;
                }
            case Act.MlDiscard:
                MlClear();
                _mlStatus = "Draft discarded.";
                break;
            case Act.ToastChanged:
                bool undoPressed = _toasts.Event == ToastEvent.Action && _toasts.Target == _mlSentToast;
                if (undoPressed && _mlSent is { } draft)
                {
                    _mlTo.Chips.AddRange(draft.To);
                    _mlCc.Chips.AddRange(draft.Cc);
                    _mlBcc.Chips.AddRange(draft.Bcc);
                    _mlSubject.SetText(draft.Subject);
                    _mlBody.SetHtml(draft.Html);
                    _mlCopies |= draft.Cc.Length + draft.Bcc.Length > 0;
                    _mlStatus = "Not sent: back to the draft.";
                    _mlSent = null;
                }
                break;
            case Act.MlSentClose:
                _mlSentHtml = null;
                _mlSentPlain = null;
                break;
            case Act.MlMenu:
                _mlMenu = msg.Id;
                break;
            case Act.MlMenuClose:
                _mlMenu = 0;
                break;
            case Act.MlFamily:
                _mlFamily = msg.Id;
                _mlMenu = 0;
                break;
            case Act.MlSize:
                _mlSize = msg.Id;
                _mlMenu = 0;
                break;
            case Act.MlColour:
                _mlColour = msg.Id;
                _mlMenu = 0;
                break;
            case Act.MlMark:
                _mlBody.ToggleMark((RichMark)msg.Id);
                _mlContext = false;
                break;
            case Act.MlBlock:
                _mlBody.ToggleBlock((RichBlockKind)msg.Id);
                break;
            case Act.MlClear:
                _mlBody.ClearFormatting();
                _mlContext = false;
                break;
            case Act.MlLink:
                // The toolbar, the context menu, Ctrl+K: edit the link here. Ctrl+click on a link: a real client
                // opens it.
                if (msg.Id == 0 && _mlBody.LinkAction == RichLinkAction.Open && _mlBody.LinkClicked is { } address)
                {
                    _toasts.Show($"Would open {address}", NoticeKind.Info, timeout: 3);
                    break;
                }
                _mlContext = false;
                _mlLinkOpen = true;
                string current = _mlBody.LinkAt(_mlBody.Caret) ?? _mlBody.LinkAt(_mlBody.SelectionStart) ?? "https://";
                _mlAddress.SetText(current);
                _mlAddress.SelectAll();
                break;
            case Act.MlLinkOk:
                _mlBody.SetLink(_mlAddress.Text.Trim().ToString());
                _mlLinkOpen = false;
                break;
            case Act.MlLinkRemove:
                _mlBody.SetLink(null);
                _mlLinkOpen = false;
                break;
            case Act.MlLinkCancel:
                _mlLinkOpen = false;
                break;
            case Act.MlContext:
                _mlContext = true;
                _mlContextSubject = msg.Id == 1;
                if (_mlContextSubject)
                    _mlMisspelling = _mlSubject.SpellingAt(_mlSubject.Caret);
                else
                    _mlMisspelling = _mlBody.SpellingAt(_mlBody.Caret);
                break;
            case Act.MlContextClose:
                _mlContext = false;
                break;
            case Act.MlSuggestion when _mlMisspelling is { } misspelling && msg.Id < misspelling.Suggestions.Length:
                string suggestion = misspelling.Suggestions[msg.Id];
                if (_mlContextSubject)
                    _mlSubject.ReplaceSpelling(misspelling, suggestion);
                else
                    _mlBody.ReplaceSpelling(misspelling, suggestion);
                _mlContext = false;
                break;
            case Act.MlLearn when _mlMisspelling is { } misspelling:
                GallerySpelling().Learn(misspelling.Word);
                _mlContext = false;
                break;
            case Act.MlIgnore when _mlMisspelling is { } misspelling:
                GallerySpelling().Ignore(misspelling.Word);
                _mlContext = false;
                break;
            case Act.MlSpelling:
                _mlSpellOn = !_mlSpellOn;
                _mlMenu = 0;
                break;
            case Act.MlLanguage when msg.Id < _mlLanguages.Length:
                {
                    // Several languages may be on at once: a word is wrong only if every one says so.
                    SpellChecker checker = GallerySpelling();
                    var list = new List<string>(checker.Languages);
                    if (!list.Remove(_mlLanguages[msg.Id]))
                        list.Add(_mlLanguages[msg.Id]);
                    if (list.Count == 0)
                        break; // keep one
                    checker.Languages = [.. list];
                    _mlMenu = 0;
                    break;
                }
            case Act.MlCut or Act.MlCopy when _mlContextSubject:
                _mlContext = false;
                if (!_mlSubject.HasSelection)
                    break;
                ctx.TextInput?.SetClipboardText(_mlSubject.SelectedText);
                if (msg.Action == Act.MlCut)
                    _mlSubject.DeleteBackward();
                break;
            case Act.MlPaste when _mlContextSubject:
                _mlContext = false;
                if (ctx.TextInput is not { } plain)
                    break;
                int length = plain.GetClipboardText(ref _mlClip);
                _mlSubject.Insert(_mlClip.AsSpan(0, length));
                break;
            case Act.MlCut or Act.MlCopy:
                _mlContext = false;
                if (!_mlBody.HasSelection)
                    break;
                ctx.TextInput?.SetClipboard(_mlBody.SelectedText(), _mlBody.SelectedHtml());
                if (msg.Action == Act.MlCut)
                    _mlBody.DeleteBackward();
                break;
            case Act.MlPaste:
                {
                    _mlContext = false;
                    if (ctx.TextInput is not { } input)
                        break;
                    // HTML when the clipboard has it, keeping the formatting; else plain text.
                    int htmlLength = input.GetClipboardHtml(ref _mlClip);
                    if (htmlLength > 0)
                    {
                        _mlBody.PasteHtml(new string(_mlClip, 0, htmlLength));
                    }
                    else
                    {
                        int textLength = input.GetClipboardText(ref _mlClip);
                        _mlBody.Paste(_mlClip.AsSpan(0, textLength));
                    }
                    break;
                }
            default:
                return;
        }
        MlFilterAll();
    }

    private void MlClear()
    {
        _mlTo.Chips.Clear();
        _mlCc.Chips.Clear();
        _mlBcc.Chips.Clear();
        _mlTo.Editor.SetText("");
        _mlCc.Editor.SetText("");
        _mlBcc.Editor.SetText("");
        _mlSubject.SetText("");
        _mlBody.SetText("");
        _mlLinkOpen = false;
        _mlContext = false;
        _mlMenu = 0;
    }

    private void MlFilterAll()
    {
        MlFilter(_mlTo, _mlToMatches);
        MlFilter(_mlCc, _mlCcMatches);
        MlFilter(_mlBcc, _mlBccMatches);
        _mlOutside = MlOutside();
    }

    // The contacts whose name or address holds the typed text, leaving out anyone already on the message.
    private void MlFilter(ChipState field, List<string> into)
    {
        into.Clear();
        ReadOnlySpan<char> typed = field.Editor.Text.Trim();
        foreach ((string name, string address) in MlContacts)
        {
            bool onMessage = _mlTo.Chips.Contains(name) || _mlCc.Chips.Contains(name) || _mlBcc.Chips.Contains(name);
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
    private string MlOutside()
    {
        string first = "";
        int count = 0;
        foreach (ChipState field in (ReadOnlySpan<ChipState>)[_mlTo, _mlCc, _mlBcc])
        {
            foreach (string chip in field.Chips)
            {
                if (MlAddressOf(chip).EndsWith("@" + MlDomain, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (count == 0)
                    first = chip;
                count++;
            }
        }
        return count switch
        {
            0 => "",
            1 => $"{first} is outside {MlDomain}. Check before sending.",
            _ => $"{first} and {count - 1} more are outside {MlDomain}. Check before sending.",
        };
    }

    private static string MlAddressOf(string chip)
    {
        foreach ((string name, string address) in MlContacts)
        {
            if (name == chip)
                return address;
        }
        return chip; // typed: the chip is the address
    }
}
