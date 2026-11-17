// The Mail sample's app, apart from Program.cs so the tests can build it too.

using GpuCs;
using GpuCs.Desktop;
using GpuCs.Diagnostics;
using GpuCs.Imaging;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace Mail;

public enum Act : byte
{
    To, Cc, Bcc, ToggleCopies, Send, Discard, Toast,
    Body, Link, Menu, CloseMenu, Family, Size, Color, Mark, Block, Indent, Outdent, ClearFormat,
    LinkOk, LinkRemove, LinkCancel, Context, CloseContext, Cut, Copy, Paste, CloseSent,
    Suggestion, Learn, Ignore, SpellMenu, Spelling, Language,
}

public readonly record struct Msg(Act Action, int Arg = 0);

// The faces the font menu offers beyond the UI sans: a serif and a monospace, where the system has them.
public static class MailFonts
{
    public static RichTextStyle Sans = new(), Serif = new(), Mono = new();
    public static bool HasSerif, HasMono;

    private static readonly string[] s_serif =
    [
        "/usr/share/fonts/google-noto/NotoSerif-{0}.ttf", "/usr/share/fonts/truetype/noto/NotoSerif-{0}.ttf",
        "/usr/share/fonts/liberation-serif-fonts/LiberationSerif-{0}.ttf", "/usr/share/fonts/truetype/liberation/LiberationSerif-{0}.ttf",
        "/usr/share/fonts/dejavu-serif-fonts/DejaVuSerif-{0}.ttf", "/usr/share/fonts/truetype/dejavu/DejaVuSerif-{0}.ttf",
    ];
    private static readonly string[] s_mono =
    [
        "/usr/share/fonts/google-noto/NotoSansMono-{0}.ttf", "/usr/share/fonts/truetype/noto/NotoSansMono-{0}.ttf",
        "/usr/share/fonts/liberation-mono-fonts/LiberationMono-{0}.ttf", "/usr/share/fonts/truetype/liberation/LiberationMono-{0}.ttf",
        "/usr/share/fonts/dejavu-sans-mono-fonts/DejaVuSansMono-{0}.ttf", "/usr/share/fonts/truetype/dejavu/DejaVuSansMono-{0}.ttf",
        "C:/Windows/Fonts/consola.ttf",
    ];

    public static void Add(FontLibrary fonts)
    {
        if (Find(s_mono, "Regular") is { } mono)
        {
            FontId m = fonts.Add(mono), mb = Find(s_mono, "Bold") is { } b ? fonts.Add(b) : m;
            Mono = new RichTextStyle { Regular = m, Bold = mb, Italic = m, BoldItalic = mb, Code = m };
            Sans = new RichTextStyle { Code = m };
            HasMono = true;
        }
        if (Find(s_serif, "Regular") is { } serif)
        {
            FontId r = fonts.Add(serif);
            FontId b = Find(s_serif, "Bold") is { } bp ? fonts.Add(bp) : r;
            FontId i = Find(s_serif, "Italic") is { } ip ? fonts.Add(ip) : r;
            FontId bi = Find(s_serif, "BoldItalic") is { } bip ? fonts.Add(bip) : b;
            Serif = new RichTextStyle { Regular = r, Bold = b, Italic = i, BoldItalic = bi, Code = Sans.Code };
            HasSerif = true;
        }
    }

    private static string? Find(string[] patterns, string face)
    {
        foreach (string pattern in patterns)
        {
            string path = string.Format(pattern, face);
            if (File.Exists(path)) return path;
        }
        return null;
    }
}

public sealed class MailApp : UiApp<Msg>
{
    public const int Width = 760, Height = 620;
    public const string Domain = "example.org";

    private static readonly (string Name, string Address)[] s_contacts =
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

    private readonly ChipState _to = new(), _cc = new(), _bcc = new();
    private readonly List<string> _toSuggestions = [], _ccSuggestions = [], _bccSuggestions = [];
    private readonly TextEditor _subject = new();
    private readonly RichTextState _body = new();
    private readonly TextEditor _linkAddress = new();
    private readonly ToastState _toasts = new();
    private int _menu;         // the toolbar menu that is open: 0 none, 1 font, 2 size, 3 colour
    private int _family, _size = 1, _color;
    private bool _linkOpen, _contextOpen;
    private bool _contextSubject;       // the context menu is the subject's, not the body's
    private Misspelling? _misspelling;  // the misspelled word the context menu was opened on
    private bool _spellOn = true;
    private readonly SpellChecker? _checker;
    private string[] _languages = [];
    private string? _sentHtml, _sentPlain; // the Sent dialog, while it shows
    private char[] _clip = new char[256];

    private static readonly VectorPath s_chevron = VectorPath.Parse("M7 10l5 5 5-5").WithStroke(2, LineCap.Round, LineJoin.Round);
    private static readonly string[] s_families = ["Sans", "Serif", "Mono"];
    private static readonly string[] s_sizes = ["Small", "Normal", "Large", "Huge"];
    private static readonly float[] s_sizeDelta = [-2, 0, 3, 7];
    private static readonly string[] s_colors = ["Automatic", "Red", "Green", "Blue", "Purple"];
    private static readonly ColorF[] s_colorValues =
    [
        default, new(0.84f, 0.23f, 0.23f), new(0.18f, 0.6f, 0.32f), new(0.2f, 0.45f, 0.9f), new(0.58f, 0.36f, 0.86f),
    ];
    private bool _copiesOpen;
    private string _outside = "";
    private Draft? _sent;
    private int _sentToast;
    private string _status = "Not sent.";

    private sealed record Draft(string[] To, string[] Cc, string[] Bcc, string Subject, string Html);

    /// <summary>A composer; <paramref name="checker"/> checks the subject and body (null: no spellchecking).</summary>
    public MailApp(SpellChecker? checker = null)
    {
        _checker = checker;
        Spelling = checker;
        Filter(_to, _toSuggestions);
        Filter(_cc, _ccSuggestions);
        Filter(_bcc, _bccSuggestions);
    }

    public ChipState To => _to;
    public ChipState Cc => _cc;
    public TextEditor Subject => _subject;
    public RichTextState Body => _body;
    public bool LinkOpen => _linkOpen;
    public string? SentHtml => _sentHtml;
    public bool CopiesOpen { get => _copiesOpen; set => _copiesOpen = value; }
    public ToastState Toasts => _toasts;

    protected override void Render(Ui<Msg> ui)
    {
        Theme t = ui.Theme;
        ui.Root.Fill(t.Background).Padding(24);
        using (ui.Column().Key(1).Grow().FillWidth().Gap(12).Begin())
        {
            ui.Text("New message").Key(1).FontSize(t.FontSize + 8);
            if (_outside.Length > 0) ui.Banner(NoticeKind.Warning, _outside).Key(2);

            using (Field(ui, 3, "To"))
                ui.ChipField(_to, _toSuggestions, new Msg(Act.To), "Name or address").Key(2).Grow().Label("To");
            using (ui.Expander(_copiesOpen, new Msg(Act.ToggleCopies), "Cc and Bcc").Key(4).Begin())
            {
                using (Field(ui, 1, "Cc")) ui.ChipField(_cc, _ccSuggestions, new Msg(Act.Cc)).Key(2).Grow().Label("Cc");
                using (Field(ui, 2, "Bcc")) ui.ChipField(_bcc, _bccSuggestions, new Msg(Act.Bcc)).Key(2).Grow().Label("Bcc");
            }
            using (Field(ui, 5, "Subject"))
                ui.TextField(_subject).Key(2).Grow().Label("Subject").Spellcheck(_spellOn).OnContextMenu(new Msg(Act.Context, 1));
            using (ui.Column().Key(6).Grow().FillWidth().Gap(6).Begin())
            {
                Toolbar(ui);
                ui.RichTextEditor(_body, new Msg(Act.Body), new Msg(Act.Link), Style(t), "Message")
                    .Key(2).Grow().FillWidth().Label("Message").Spellcheck(_spellOn).OnContextMenu(new Msg(Act.Context));
            }

            using (ui.Row().Key(7).Gap(12).AlignItems(Align.Center).Begin())
            {
                ui.Text(_status).Key(1).Grow().FontSize(t.FontSize - 2).TextColor(t.MutedText);
                if (_checker != null) SpellingDrop(ui);
                ui.Button(new Msg(Act.Discard), "Discard").Key(2);
                ui.Button(new Msg(Act.Send), "Send", ButtonKind.Primary).Key(3).Disabled(_to.Chips.Count == 0);
            }
        }
        ui.Toasts(_toasts, new Msg(Act.Toast)).Key(9);
        if (_contextOpen) ContextMenu(ui); // at the root: a press in it isn't the editor's
        if (_linkOpen) LinkDialog(ui);
        if (_sentHtml != null) SentDialog(ui);
    }

    private RichTextStyle Style(Theme t)
    {
        RichTextStyle style = _family switch { 1 => MailFonts.Serif, 2 => MailFonts.Mono, _ => MailFonts.Sans };
        style.Size = t.FontSize + s_sizeDelta[_size];
        style.Color = _color == 0 ? default : s_colorValues[_color];
        return style;
    }

    // The formatting toolbar. Presses on it leave the focus in the body, so the caret and selection stay put.
    private void Toolbar(Ui<Msg> ui)
    {
        Theme t = ui.Theme;
        using (ui.Row().Key(1).Gap(2).AlignItems(Align.Center).KeepsFocus().WrapItems().Begin())
        {
            using (Drop(ui, 1, 1, s_families[_family], "Font").Begin())
                if (_menu == 1)
                    using (ui.Menu().OnDismiss(new Msg(Act.CloseMenu)).Begin())
                        for (int i = 0; i < s_families.Length; i++)
                            if (i == 0 || (i == 1 ? MailFonts.HasSerif : MailFonts.HasMono))
                                ui.MenuCheck(_family == i, new Msg(Act.Family, i), s_families[i]).Key(i);
            using (Drop(ui, 2, 2, s_sizes[_size], "Size").Begin())
                if (_menu == 2)
                    using (ui.Menu().OnDismiss(new Msg(Act.CloseMenu)).Begin())
                        for (int i = 0; i < s_sizes.Length; i++)
                            ui.MenuCheck(_size == i, new Msg(Act.Size, i), s_sizes[i]).Key(i);
            using (Drop(ui, 3, 3, null, "Colour").Begin())
                if (_menu == 3)
                    using (ui.Menu().OnDismiss(new Msg(Act.CloseMenu)).Begin())
                        for (int i = 0; i < s_colors.Length; i++)
                            ui.MenuCheck(_color == i, new Msg(Act.Color, i), s_colors[i]).Key(i);
            Gap(ui, 4);
            Mark(ui, 5, RichMark.Bold, "B", "Bold");
            Mark(ui, 6, RichMark.Italic, "I", "Italic");
            Mark(ui, 7, RichMark.Underline, "U", "Underline");
            Mark(ui, 8, RichMark.Strikethrough, "S", "Strikethrough");
            Mark(ui, 9, RichMark.Code, "<>", "Code");
            Gap(ui, 10);
            RichBlockKind kind = _body.BlockAt(_body.Caret).Kind;
            Tool(ui, 11, new Msg(Act.Block, (int)RichBlockKind.Bullet), "• List", "Bulleted list", kind == RichBlockKind.Bullet);
            Tool(ui, 12, new Msg(Act.Block, (int)RichBlockKind.Numbered), "1. List", "Numbered list", kind == RichBlockKind.Numbered);
            Tool(ui, 13, new Msg(Act.Block, (int)RichBlockKind.Quote), "Quote", "Quote", kind == RichBlockKind.Quote);
            Tool(ui, 14, new Msg(Act.Block, (int)RichBlockKind.Code), "{ }", "Code block", kind == RichBlockKind.Code);
            Gap(ui, 15);
            Tool(ui, 16, new Msg(Act.Link, 1), "Link", "Link", _body.LinkAt(_body.Caret) != null);
            Tool(ui, 17, new Msg(Act.ClearFormat), "Clear", "Clear formatting", false);
        }
    }

    // Beside Send: whether to check spelling, and in which languages.
    private void SpellingDrop(Ui<Msg> ui)
    {
        using (Drop(ui, 4, 4, "Spelling", "Spelling").Begin())
            if (_menu == 4)
                using (ui.Menu().OnDismiss(new Msg(Act.CloseMenu)).Begin())
                {
                    ui.MenuCheck(_spellOn, new Msg(Act.Spelling), "Check spelling").Key(1);
                    ui.MenuSeparator().Key(2);
                    if (_languages.Length == 0) _languages = SpellChecker.Available();
                    for (int i = 0; i < _languages.Length && i < 12; i++)
                        ui.MenuCheck(Array.IndexOf(_checker!.Languages, _languages[i]) >= 0, new Msg(Act.Language, i), _languages[i])
                            .Key(3 + i).Disabled(!_spellOn);
                }
    }

    private Element<Msg> Drop(Ui<Msg> ui, int key, int menu, string? value, string name)
    {
        Theme t = ui.Theme;
        bool open = _menu == menu;
        Element<Msg> drop = ui.Row().Key(key).Gap(6).Padding(8, 4).Radius(t.Radius).AlignItems(Align.Center)
            .OnClick(new Msg(open ? Act.CloseMenu : Act.Menu, menu))
            .Fill(open ? t.Pressed : ColorF.Transparent).HoverFill(open ? t.Pressed : t.Hover)
            .Role(Role.Button).Label(name).Expanded(open).Tooltip(name);
        using (drop.Begin())
        {
            if (value != null) ui.Text(value).Key(1).Role(Role.Decoration);
            else ui.Box().Key(1).Size(14, 14).Radius(7).Fill(_color == 0 ? t.Text : s_colorValues[_color]).Role(Role.Decoration); // the colour
            ui.Icon(s_chevron).Key(2).Size(14, 14).TextColor(t.MutedText).Role(Role.Decoration);
        }
        return drop;
    }

    private Element<Msg> Mark(Ui<Msg> ui, int key, RichMark mark, string glyph, string name)
    {
        RichMarkState state = _body.MarkState(mark);
        Element<Msg> tool = Tool(ui, key, new Msg(Act.Mark, (int)mark), glyph, name, state == RichMarkState.On, mark);
        if (state == RichMarkState.Mixed) tool.Checked(null);
        return tool;
    }

    // A toolbar button showing its mark in its own label: B in bold, I in italic, U underlined, S struck through.
    private static Element<Msg> Tool(Ui<Msg> ui, int key, Msg click, string glyph, string name, bool on, RichMark look = RichMark.None)
    {
        Theme t = ui.Theme;
        Element<Msg> tool = ui.Paragraph().Key(key).MinWidth(30).Padding(8, 4).Radius(t.Radius).TextAlign(TextAlign.Center)
            .OnClick(click).Fill(on ? t.Pressed : ColorF.Transparent).HoverFill(on ? t.Pressed : t.Hover)
            .Role(Role.Button).Label(name).Checked(on).Tooltip(name);
        using (tool.Begin())
        {
            Element<Msg> span = ui.Span(glyph);
            if (look == RichMark.Bold) span.Bold();
            else if (look == RichMark.Italic) span.Italic();
            else if (look == RichMark.Underline) span.Underline();
            else if (look == RichMark.Strikethrough) span.Strikethrough();
        }
        return tool;
    }

    private static void Gap(Ui<Msg> ui, int key)
    {
        using (ui.Box().Key(key).Padding(6, 0).Role(Role.Decoration).Begin())
            ui.Box().Key(1).Width(1).Height(20).Fill(ui.Theme.Border);
    }

    private void ContextMenu(Ui<Msg> ui)
    {
        using (ui.ContextMenu().Key("context").OnDismiss(new Msg(Act.CloseContext)).Begin())
        {
            if (_misspelling is { } m)
            {
                // The word's suggestions first, as desktops put them, then learning or ignoring it.
                for (int i = 0; i < m.Suggestions.Length; i++)
                    ui.MenuItem(new Msg(Act.Suggestion, i), m.Suggestions[i]).Key(20 + i).Bold();
                if (m.Suggestions.Length == 0) ui.MenuItem(new Msg(Act.CloseContext), "No suggestions").Key(19).Disabled();
                ui.MenuItem(new Msg(Act.Learn), ui.Format($"Add “{m.Word}” to dictionary")).Key(30);
                ui.MenuItem(new Msg(Act.Ignore), "Ignore").Key(31);
                ui.MenuSeparator().Key(32);
            }
            bool selected = _contextSubject ? _subject.HasSelection : _body.HasSelection;
            ui.MenuItem(new Msg(Act.Cut), "Cut", new KeyChord('x', KeyModifiers.Ctrl)).Key(1).Disabled(!selected);
            ui.MenuItem(new Msg(Act.Copy), "Copy", new KeyChord('c', KeyModifiers.Ctrl)).Key(2).Disabled(!selected);
            ui.MenuItem(new Msg(Act.Paste), "Paste", new KeyChord('v', KeyModifiers.Ctrl)).Key(3);
            if (_contextSubject) return;
            ui.MenuSeparator().Key(4);
            ui.MenuCheck(_body.MarkState(RichMark.Bold) == RichMarkState.On, new Msg(Act.Mark, (int)RichMark.Bold), "Bold", new KeyChord('b', KeyModifiers.Ctrl)).Key(5);
            ui.MenuCheck(_body.MarkState(RichMark.Italic) == RichMarkState.On, new Msg(Act.Mark, (int)RichMark.Italic), "Italic", new KeyChord('i', KeyModifiers.Ctrl)).Key(6);
            ui.MenuItem(new Msg(Act.Link, 1), _body.LinkAt(_body.Caret) != null ? "Edit link…" : "Link…", new KeyChord('k', KeyModifiers.Ctrl)).Key(7);
            ui.MenuItem(new Msg(Act.ClearFormat), "Clear formatting").Key(8);
        }
    }

    private void LinkDialog(Ui<Msg> ui)
    {
        bool editing = _body.LinkAt(_body.Caret) != null || _body.LinkAt(Math.Max(0, _body.SelectionStart)) != null;
        using (ui.Dialog().Key("link").OnDismiss(new Msg(Act.LinkCancel)).Label(editing ? "Edit link" : "Add a link").Begin())
        {
            ui.DialogTitle(editing ? "Edit link" : "Add a link");
            ui.Text(_body.HasSelection ? "The selected text links to this address." : "The address goes in at the caret, as a link.")
                .Key(2).Wrap().TextColor(ui.Theme.MutedText);
            ui.TextField(_linkAddress, "https://").Key(3).FillWidth().Label("Address");
            using (ui.Row().Key(4).Gap(8).Justify(Justify.End).Begin())
            {
                if (editing) ui.Button(new Msg(Act.LinkRemove), "Remove link", ButtonKind.Destructive).Key(1);
                ui.Button(new Msg(Act.LinkCancel), "Cancel").Key(2);
                ui.Button(new Msg(Act.LinkOk), "OK", ButtonKind.Primary).Key(3).Default().MinWidth(80);
            }
        }
    }

    private void SentDialog(Ui<Msg> ui)
    {
        Theme t = ui.Theme;
        using (ui.Dialog().Key("sent").OnDismiss(new Msg(Act.CloseSent)).Label("Message sent").MaxWidth(620).Begin())
        {
            ui.DialogTitle("Message sent");
            ui.Text("HTML").Key(2).Bold();
            ui.Text(_sentHtml!).Key(3).Wrap().Selectable().FontSize(t.FontSize - 2).Padding(8).Radius(4).Fill(t.Hover)
                .Font(MailFonts.Sans.Code ?? FontId.Regular);
            ui.Text("Plain text").Key(4).Bold();
            ui.Text(_sentPlain!).Key(5).Wrap().Selectable().FontSize(t.FontSize - 2).Padding(8).Radius(4).Fill(t.Hover);
            using (ui.Row().Key(6).Gap(8).Justify(Justify.End).Begin())
                ui.Button(new Msg(Act.CloseSent), "Close", ButtonKind.Primary).Key(1).Default().MinWidth(80);
        }
    }

    private static ChildScope<Msg> Field(Ui<Msg> ui, int key, string label)
    {
        ChildScope<Msg> row = ui.Row().Key(key).FillWidth().Gap(12).AlignItems(Align.Center).Begin();
        ui.Text(label).Key(1).Width(64).TextColor(ui.Theme.MutedText).Role(Role.Decoration);
        return row;
    }

    protected override void Update(UiContext ctx, Msg msg)
    {
        switch (msg.Action)
        {
            case Act.To: Filter(_to, _toSuggestions); break;
            case Act.Cc: Filter(_cc, _ccSuggestions); break;
            case Act.Bcc: Filter(_bcc, _bccSuggestions); break;
            case Act.ToggleCopies: _copiesOpen = !_copiesOpen; break;
            case Act.Send:
                if (_to.Chips.Count == 0) break;
                _sent = new Draft([.. _to.Chips], [.. _cc.Chips], [.. _bcc.Chips], _subject.Text.ToString(), _body.ToHtml());
                _sentHtml = _sent.Html;
                _sentPlain = _body.ToPlainText();
                int people = _to.Chips.Count + _cc.Chips.Count + _bcc.Chips.Count;
                _status = people == 1 ? "Sent to 1 person." : $"Sent to {people} people.";
                Clear();
                _sentToast = _toasts.Show("Message sent.", NoticeKind.Success, "Undo");
                break;
            case Act.Discard:
                Clear();
                _status = "Draft discarded.";
                break;
            case Act.Toast:
                if (_toasts.Event == ToastEvent.Action && _toasts.Target == _sentToast && _sent is { } d)
                {
                    _to.Chips.AddRange(d.To);
                    _cc.Chips.AddRange(d.Cc);
                    _bcc.Chips.AddRange(d.Bcc);
                    _subject.SetText(d.Subject);
                    _body.SetHtml(d.Html);
                    _copiesOpen |= d.Cc.Length + d.Bcc.Length > 0;
                    _status = "Not sent: back to the draft.";
                    _sent = null;
                }
                break;
            case Act.CloseSent: _sentHtml = _sentPlain = null; break;
            case Act.Body: break; // the toolbar reads the state as it renders
            case Act.Menu: _menu = msg.Arg; break;
            case Act.CloseMenu: _menu = 0; break;
            case Act.Family: _family = msg.Arg; _menu = 0; break;
            case Act.Size: _size = msg.Arg; _menu = 0; break;
            case Act.Color: _color = msg.Arg; _menu = 0; break;
            case Act.Mark: _body.ToggleMark((RichMark)msg.Arg); _contextOpen = false; break;
            case Act.Block: _body.ToggleBlock((RichBlockKind)msg.Arg); break;
            case Act.ClearFormat: _body.ClearFormatting(); _contextOpen = false; break;
            case Act.Link:
                // The toolbar, the context menu, Ctrl+K: edit the link here. Ctrl+click on a link: a real client opens it.
                if (msg.Arg == 0 && _body.LinkAction == RichLinkAction.Open && _body.LinkClicked is { } address)
                {
                    _toasts.Show($"Would open {address}", NoticeKind.Info);
                    break;
                }
                _contextOpen = false;
                _linkOpen = true;
                _linkAddress.SetText(_body.LinkAt(_body.Caret) ?? _body.LinkAt(_body.SelectionStart) ?? "https://");
                _linkAddress.SelectAll();
                break;
            case Act.LinkOk:
                _body.SetLink(_linkAddress.Text.Trim().ToString());
                _linkOpen = false;
                break;
            case Act.LinkRemove: _body.SetLink(null); _linkOpen = false; break;
            case Act.LinkCancel: _linkOpen = false; break;
            case Act.Context:
                _contextOpen = true;
                _contextSubject = msg.Arg == 1;
                _misspelling = _contextSubject ? _subject.SpellingAt(_subject.Caret) : _body.SpellingAt(_body.Caret);
                break;
            case Act.CloseContext: _contextOpen = false; break;
            case Act.Suggestion when _misspelling is { } m && msg.Arg < m.Suggestions.Length:
                if (_contextSubject) _subject.ReplaceSpelling(m, m.Suggestions[msg.Arg]);
                else _body.ReplaceSpelling(m, m.Suggestions[msg.Arg]);
                _contextOpen = false;
                break;
            case Act.Learn when _misspelling is { } m: _checker?.Learn(m.Word); _contextOpen = false; break;
            case Act.Ignore when _misspelling is { } m: _checker?.Ignore(m.Word); _contextOpen = false; break;
            case Act.Spelling: _spellOn = !_spellOn; _menu = 0; break;
            case Act.Language when _checker != null && msg.Arg < _languages.Length:
            {
                // Several languages may be on at once: a word is wrong only if every one says so.
                string lang = _languages[msg.Arg];
                var list = new List<string>(_checker.Languages);
                if (!list.Remove(lang)) list.Add(lang);
                if (list.Count == 0) break; // keep one
                _checker.Languages = [.. list];
                _menu = 0;
                break;
            }
            case Act.Cut or Act.Copy when _contextSubject:
                _contextOpen = false;
                if (!_subject.HasSelection) break;
                ctx.TextInput?.SetClipboardText(_subject.SelectedText);
                if (msg.Action == Act.Cut) _subject.DeleteBackward();
                break;
            case Act.Paste when _contextSubject:
                _contextOpen = false;
                if (ctx.TextInput is not { } plain) break;
                _subject.Insert(_clip.AsSpan(0, plain.GetClipboardText(ref _clip)));
                break;
            case Act.Cut or Act.Copy:
                _contextOpen = false;
                if (!_body.HasSelection) break;
                ctx.TextInput?.SetClipboard(_body.SelectedText(), _body.SelectedHtml());
                if (msg.Action == Act.Cut) _body.DeleteBackward();
                break;
            case Act.Paste:
                _contextOpen = false;
                if (ctx.TextInput is not { } input) break;
                int html = input.GetClipboardHtml(ref _clip);
                if (html > 0) _body.PasteHtml(new string(_clip, 0, html));
                else _body.Paste(_clip.AsSpan(0, input.GetClipboardText(ref _clip)));
                break;
        }
        Filter(_to, _toSuggestions);
        Filter(_cc, _ccSuggestions);
        Filter(_bcc, _bccSuggestions);
        _outside = Outside();
    }

    private void Clear()
    {
        _to.Chips.Clear();
        _cc.Chips.Clear();
        _bcc.Chips.Clear();
        _to.Editor.SetText("");
        _cc.Editor.SetText("");
        _bcc.Editor.SetText("");
        _subject.SetText("");
        _body.SetText("");
        _linkOpen = _contextOpen = false;
        _menu = 0;
    }

    // The contacts whose name or address holds the typed text, leaving out anyone already on the message.
    private void Filter(ChipState field, List<string> into)
    {
        into.Clear();
        ReadOnlySpan<char> typed = field.Editor.Text.Trim();
        foreach ((string name, string address) in s_contacts)
        {
            if (_to.Chips.Contains(name) || _cc.Chips.Contains(name) || _bcc.Chips.Contains(name)) continue;
            if (typed.IsEmpty || name.AsSpan().Contains(typed, StringComparison.OrdinalIgnoreCase)
                || address.AsSpan().Contains(typed, StringComparison.OrdinalIgnoreCase))
                into.Add(name);
        }
    }

    // The banner's text while someone outside the domain is on the message, else "".
    private string Outside()
    {
        string first = "";
        int count = 0;
        foreach (ChipState field in (ReadOnlySpan<ChipState>)[_to, _cc, _bcc])
            foreach (string chip in field.Chips)
                if (!AddressOf(chip).EndsWith("@" + Domain, StringComparison.OrdinalIgnoreCase))
                {
                    if (count++ == 0) first = chip;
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
        foreach ((string name, string address) in s_contacts)
            if (name == chip) return address;
        return chip; // typed: the chip is the address
    }
}

public static class MailShot
{
    public static int Run(string path, bool light, float scale, string mode)
    {
        using FontLibrary fonts = FontLibrary.CreateDefault() ?? throw new InvalidOperationException("No fonts.");
        MailFonts.Add(fonts);
        SpellChecker? checker = null;
        if (mode == "spelling")
        {
            // A fixed dictionary, loaded before the first frame, so the shot is the same on every machine that has it.
            checker = new SpellChecker("en_US");
            checker.Load();
        }
        var app = new MailApp(checker) { Theme = light ? Theme.Light : Theme.Dark };
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = MailApp.Width, Height = MailApp.Height, Scale = scale, Fonts = fonts });
        host.Settle();
        host.Focus("To", Role.TextField);
        string[] people = mode == "crowded" ? ["ann", "partner", "bea", "cal", "dee", "eve", "sam"] : ["ann", "partner"];
        foreach (string who in people)
        {
            host.Type(who);
            host.Settle();
            host.Key(Keys.Down);
            host.Key(Keys.Enter);
        }
        host.Settle(); // the banner slides the form down: click where the button has come to rest
        host.Click("Cc and Bcc", Role.Button);
        host.Settle();
        host.Focus("Cc", Role.TextField);
        host.Type("bob");
        host.Settle();
        host.Key(Keys.Down);
        host.Key(Keys.Enter);
        host.TypeInto("Subject", mode == "spelling" ? "Plans for the lauch" : "Plans for the launch");
        host.Focus("Message", Role.TextField);
        if (mode == "spelling") ComposeTypos(host);
        else Compose(host);
        if (mode == "link")
        {
            host.Key(Keys.Up);
            host.Key(Keys.Up);
            host.Key(Keys.End);
            for (int i = 0; i < 9; i++) host.Key(Keys.Left, KeyModifiers.Shift); // "the venue"
            host.Key('k', KeyModifiers.Ctrl);
            host.Type("https://example.org/venue");
        }
        else if (mode == "suggest")
        {
            host.Focus("To", Role.TextField);
            host.Type("b");
        }
        else if (mode == "sent") host.Click("Send", Role.Button);
        else if (mode == "spelling")
        {
            // The caret into "lauch", then the menu key: its suggestions, Add to dictionary and Ignore.
            host.Focus("Subject", Role.TextField);
            host.Key(Keys.End);
            host.Key(Keys.Left);
            host.Key(Keys.F10, KeyModifiers.Shift);
        }
        host.Settle(2);
        Png.Save(host.Capture(), path);
        Console.WriteLine($"wrote {path}");
        return 0;
    }

    // A body with typos in it, the last word still being typed (so not marked yet).
    public static void ComposeTypos(HeadlessHost host)
    {
        host.Type("Hi all,\nHere is wher the launch stands. Teh print run is booked and the ");
        host.Key('b', KeyModifiers.Ctrl);
        host.Type("venu");
        host.Key('b', KeyModifiers.Ctrl);
        host.Type(" is still to confirm.\nThanks,");
        host.Key(Keys.Enter, KeyModifiers.Shift);
        host.Type("Robin, from teh ofice");
    }

    // Writes the body as someone would: marks with the shortcuts, a list from the toolbar, Enter on an empty item to
    // leave it, Shift+Enter for the line break in the sign-off.
    public static void Compose(HeadlessHost host)
    {
        host.Type("Hi all,\nHere is where the launch stands. ");
        host.Key('b', KeyModifiers.Ctrl);
        host.Type("Pat");
        host.Key('b', KeyModifiers.Ctrl);
        host.Type(", could you check the ");
        host.Key('i', KeyModifiers.Ctrl);
        host.Type("dates");
        host.Key('i', KeyModifiers.Ctrl);
        host.Type(" with your team?\n");
        host.Click("Bulleted list", Role.Button);
        host.PointerMove(1, 1); // off the toolbar, so the shot doesn't show the button hovered
        host.Type("Print run booked\nSlides with ");
        host.Key('u', KeyModifiers.Ctrl);
        host.Type("Dee");
        host.Key('u', KeyModifiers.Ctrl);
        host.Type("\nStill to confirm the venue");
        host.Key(Keys.Enter);
        host.Key(Keys.Enter);
        host.Type("Thanks,");
        host.Key(Keys.Enter, KeyModifiers.Shift);
        host.Type("Robin");
    }
}
