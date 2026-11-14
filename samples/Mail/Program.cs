// Mail: a sample. A message being written: recipients as chips with suggestions from the contacts, Cc and
// Bcc in an expander, a warning banner while someone outside example.org is on it, and a toast with Undo after Send.
//
//   (no args)                                   interactive
//   --shot <file.png> [light] [2x] [suggest|sent|crowded]  a screenshot: suggestions open, after Send, or many recipients
//
// Recipients: type part of a name or an address; Down and Up move through the suggestions and Enter takes one. A comma
// or Enter makes a chip of what was typed. Backspace in an empty field selects the last chip and again removes it.
// F6 reaches the toast after Send.

using GpuCs;
using GpuCs.Desktop;
using GpuCs.Diagnostics;
using GpuCs.Imaging;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.Text.FreeType;
using GpuCs.UI;

if (args.Length > 1 && args[0] == "--shot")
{
    string mode = Array.IndexOf(args, "suggest") > 1 ? "suggest" : Array.IndexOf(args, "sent") > 1 ? "sent"
        : Array.IndexOf(args, "crowded") > 1 ? "crowded" : "";
    return MailShot.Run(args[1], Array.IndexOf(args, "light") > 1, Array.IndexOf(args, "2x") > 1 ? 2 : 1, mode);
}

return DesktopHost.Run(new MailApp(), new DesktopOptions { Title = "gpu-cs · Mail", Width = MailApp.Width, Height = MailApp.Height });

public enum Act : byte { To, Cc, Bcc, ToggleCopies, Send, Discard, Toast }

public readonly record struct Msg(Act Action);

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
    private readonly TextEditor _body = new() { Multiline = true };
    private readonly ToastState _toasts = new();
    private bool _copiesOpen;
    private string _outside = "";
    private Draft? _sent;
    private int _sentToast;
    private string _status = "Not sent.";

    private sealed record Draft(string[] To, string[] Cc, string[] Bcc, string Subject, string Body);

    public MailApp()
    {
        Filter(_to, _toSuggestions);
        Filter(_cc, _ccSuggestions);
        Filter(_bcc, _bccSuggestions);
    }

    public ChipState To => _to;
    public ChipState Cc => _cc;
    public TextEditor Subject => _subject;
    public TextEditor Body => _body;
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
            using (Field(ui, 5, "Subject")) ui.TextField(_subject).Key(2).Grow().Label("Subject");
            ui.TextField(_body).Key(6).Grow().FillWidth().FillHeight().Padding(12).Label("Message");

            using (ui.Row().Key(7).Gap(12).AlignItems(Align.Center).Begin())
            {
                ui.Text(_status).Key(1).Grow().FontSize(t.FontSize - 2).TextColor(t.MutedText);
                ui.Button(new Msg(Act.Discard), "Discard").Key(2);
                ui.Button(new Msg(Act.Send), "Send", ButtonKind.Primary).Key(3).Disabled(_to.Chips.Count == 0);
            }
        }
        ui.Toasts(_toasts, new Msg(Act.Toast)).Key(9);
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
                _sent = new Draft([.. _to.Chips], [.. _cc.Chips], [.. _bcc.Chips], _subject.Text.ToString(), _body.Text.ToString());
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
                    _body.SetText(d.Body);
                    _copiesOpen |= d.Cc.Length + d.Bcc.Length > 0;
                    _status = "Not sent: back to the draft.";
                    _sent = null;
                }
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
        var app = new MailApp { Theme = light ? Theme.Light : Theme.Dark };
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
        host.Click("Cc and Bcc", Role.Button);
        host.Settle();
        host.Focus("Cc", Role.TextField);
        host.Type("bob");
        host.Settle();
        host.Key(Keys.Down);
        host.Key(Keys.Enter);
        host.TypeInto("Subject", "Plans for the launch");
        host.Focus("Message", Role.TextField);
        host.Type("Hi all,\n\nHere is where the launch stands. Pat, could you check the dates with your team?\n\nThanks,\nRobin");
        if (mode == "suggest")
        {
            host.Focus("To", Role.TextField);
            host.Type("b");
        }
        else if (mode == "sent") host.Click("Send", Role.Button);
        host.Settle(2);
        Png.Save(host.Capture(), path);
        Console.WriteLine($"wrote {path}");
        return 0;
    }
}
