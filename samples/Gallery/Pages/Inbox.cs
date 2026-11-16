// Inbox: a mail inbox with 100,000 messages. Folders on the left, the messages in a virtual list in the middle,
// the one picked on the right. Search runs over every sender and subject as you type. Stars, unread and archive
// work from the list, the reader and the keyboard. Each message is made from its number when it scrolls into view.

using GpuCs;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.UI;

public sealed partial class GalleryApp
{
    private const int MailCount = 100_000, MailRowHeight = 68, MailRowKey = 1_000_000;
    private const byte MailUnread = 1, MailStarred = 2, MailArchived = 4;

    private static readonly string[] MailFirst = ["Ines", "Tomás", "Hana", "Oskar", "Amara", "Felix", "Noor", "Mateo", "Elin", "Kofi", "Yuki", "Ruth", "Dev", "Clara", "Sami", "Lena"];
    private static readonly string[] MailLast = ["Varga", "Okafor", "Lindqvist", "Moreau", "Sato", "Brennan", "Haddad", "Novak", "Castillo", "Weber", "Achebe", "Park"];
    private static readonly string[] MailTopics =
    [
        "Notes from Tuesday's review", "The launch checklist", "Invoice for October", "Your trip on the 28th", "Draft of the spring brochure",
        "Can we move Thursday?", "Feedback on the new board", "Photos from the offsite", "Budget for next quarter", "A question about the API",
        "Welcome to the team", "The printer on floor two", "Slides for the all-hands", "Quotes for the new chairs", "Release candidate 3",
        "Lunch on Friday?", "The contract, signed", "Interview loop for the role", "Weekly numbers", "Ideas for the newsletter",
    ];
    private static readonly string[] MailLines =
    [
        "I've put my notes in the shared folder, with the open questions at the top.",
        "Nothing urgent, but it would help to have an answer by the end of the week.",
        "The numbers look better than last month, mostly thanks to the new onboarding.",
        "I tried it on my laptop and on the old tablet, and both were fine.",
        "If the morning is easier for you, I can move my other call.",
        "There are two options and I lean towards the second, for the reasons below.",
        "Thanks again for the quick turnaround on this; it saved us a day.",
        "The attached version has the changes from yesterday, marked in blue.",
        "Let me know if anything here doesn't match what you remember.",
        "We can talk it through on Thursday if that's simpler than email.",
        "I've copied Lena, who owns the budget, so she can say if it fits.",
        "One small thing: the dates in the second table are a week out.",
    ];
    private static readonly string[] MailFirstLow = Lower(MailFirst), MailLastLow = Lower(MailLast);
    private static readonly string[] Weekdays = ["Sunday", "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday"];
    private static readonly string[] MonthNames = ["Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"];
    private static readonly string[] MailFolders = ["Inbox", "Starred", "Archive"];
    private static readonly DateTime MailNow = new(2026, 11, 16, 9, 41, 0);

    private readonly byte[] _mail = new byte[MailCount];
    private readonly int[] _mailRows = new int[MailCount];
    private int _mailShown, _mailFolder, _mailOpen = -1, _mailUnreadInbox, _mailStarredCount, _mailArchivedCount, _mailSearchVersion = -1;
    private bool _mailUnreadOnly, _mailStale = true, _mailReady;
    private readonly TextEditor _mailSearch = new(48);
    private readonly KeyState _mailKey = new();

    private static string[] Lower(string[] names)
    {
        var low = new string[names.Length];
        for (int i = 0; i < names.Length; i++) low[i] = names[i].ToLowerInvariant().Replace('á', 'a');
        return low;
    }

    private static uint MailHash(int i)
    {
        uint h = (uint)i * 2654435761u + 0x9E3779B9u;
        h ^= h >> 15; h *= 0x2C1B3C6Du; h ^= h >> 12;
        return h;
    }

    private static int MailFirstOf(int i) => (int)(MailHash(i) % (uint)MailFirst.Length);
    private static int MailLastOf(int i) => (int)(MailHash(i) / 16 % (uint)MailLast.Length);
    private static int MailTopicOf(int i) => (int)(MailHash(i + 7_919) % (uint)MailTopics.Length);
    private static int MailLineOf(int i, int n) => (int)((MailHash(i + 104_729 * (n + 1)) >> 4) % (uint)MailLines.Length);
    // Newest first: one every seven minutes or so, back from this morning.
    private static DateTime MailTime(int i) => MailNow.AddMinutes(-(i * 7 + (int)(MailHash(i) % 5)));

    private void InitInbox()
    {
        _mailReady = true;
        _mailUnreadInbox = _mailStarredCount = _mailArchivedCount = 0;
        for (int i = 0; i < MailCount; i++)
        {
            uint h = MailHash(i + 31);
            // The newest are mostly unread, the old ones rarely; one in forty is starred.
            byte f = 0;
            if (i < 12 ? h % 3 != 0 : i < 400 ? h % 5 == 0 : h % 40 == 0) f |= MailUnread;
            if (h % 41 == 3) f |= MailStarred;
            _mail[i] = f;
            if ((f & MailUnread) != 0) _mailUnreadInbox++;
            if ((f & MailStarred) != 0) _mailStarredCount++;
        }
        // It opens on the newest message, read.
        _mailOpen = 0;
        SetMail(0, MailUnread, false);
        _mailStale = true;
    }

    private bool MailIn(int i, ReadOnlySpan<char> query)
    {
        byte f = _mail[i];
        bool archived = (f & MailArchived) != 0;
        if (_mailFolder == 0 && archived || _mailFolder == 2 && !archived) return false;
        if (_mailFolder == 1 && (f & MailStarred) == 0) return false;
        if (_mailUnreadOnly && (f & MailUnread) == 0) return false;
        if (query.IsEmpty) return true;
        return MailFirst[MailFirstOf(i)].AsSpan().StartsWith(query, StringComparison.OrdinalIgnoreCase)
            || MailLast[MailLastOf(i)].AsSpan().StartsWith(query, StringComparison.OrdinalIgnoreCase)
            || MailTopics[MailTopicOf(i)].AsSpan().Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    // The messages the list shows, newest first. Made again when the folder, the filter or the search changes;
    // reading or starring a message leaves it where it is until then.
    private void MailFilter()
    {
        if (!_mailStale && _mailSearchVersion == _mailSearch.TextVersion) return;
        _mailStale = false;
        _mailSearchVersion = _mailSearch.TextVersion;
        ReadOnlySpan<char> q = _mailSearch.Text.Trim();
        _mailShown = 0;
        for (int i = 0; i < MailCount; i++)
            if (MailIn(i, q)) _mailRows[_mailShown++] = i;
    }

    private void InboxPage(Ui<Msg> ui)
    {
        if (!_mailReady) InitInbox();
        MailFilter();
        Theme t = ui.Theme;
        Header(ui, "SHOWCASE", "Inbox",
            "A mail inbox with 100,000 messages. Only the rows in view exist, so it scrolls at the screen's rate and search runs over every one as you type. Star, archive and mark messages from the list or the reader; in the list, the arrow keys move, S stars, E archives and U marks unread.");
        using (ui.Row().Key(2).FillWidth().Height(660).Radius(Look.CardRadius).Fill(t.Surface).Border(1, t.Border).Clip()
            .Shadow(0, 1, 2, new ColorF(0, 0, 0, t.IsDark ? 0.25f : 0.04f)).Begin())
        {
            MailSidebar(ui, t);
            ui.Box().Key(2).Width(1).FillHeight().Fill(t.Border).Role(Role.Decoration);
            MailList(ui, t);
            ui.Box().Key(4).Width(1).FillHeight().Fill(t.Border).Role(Role.Decoration);
            MailReader(ui, t);
        }
    }

    private void MailSidebar(Ui<Msg> ui, Theme t)
    {
        // Where the window is narrow, the folders are their icons, named in a tooltip, to leave the reader room.
        bool narrow = Narrow(ui);
        using (ui.Column().Key(1).Width(narrow ? 62 : 180).FillHeight().Padding(new Edges(12, 16, 12, 12)).Gap(2).Fill(StageFill(t)).Role(Role.Group).Label("Folders").Begin())
        {
            if (!narrow) ui.Text("Folders").Key(1).FontSize(Look.Caption).Bold().TextColor(t.MutedText).Padding(10, 6);
            for (int f = 0; f < MailFolders.Length; f++)
            {
                bool on = f == _mailFolder;
                using (ui.Row().Key(f + 2).FillWidth().Height(36).Padding(10, 0).Gap(10).AlignItems(Align.Center).Radius(Look.ControlRadius - 2)
                    .Fill(on ? t.Selection : ColorF.Transparent).HoverFill(on ? t.Selection : t.Hover).PressedFill(t.Pressed)
                    .OnClick(new Msg(Act.IbFolder, f)).Role(Role.Tab, on).Label(MailFolders[f]).Tooltip(narrow ? MailFolders[f] : null).Begin())
                {
                    ui.Icon(f == 0 ? Look.Inbox : f == 1 ? Look.Star : Look.Archive).Key(1).Size(17, 17).TextColor(on ? t.AccentText : t.MutedText).Role(Role.Decoration);
                    if (narrow) continue;
                    ui.Text(MailFolders[f]).Key(2).Grow().FontSize(Look.Small + 0.5f).Bold(on).Role(Role.Decoration);
                    int n = f == 0 ? _mailUnreadInbox : f == 1 ? _mailStarredCount : _mailArchivedCount;
                    if (n > 0)
                        ui.Text($"{n:N0}").Key(3).FontSize(Look.Caption).TextColor(t.Readable(f == 0 ? t.Accent : t.MutedText, on ? t.Selection : default, StageFill(t))).Bold(f == 0).Role(Role.Decoration);
                }
            }
        }
    }

    private void MailList(Ui<Msg> ui, Theme t)
    {
        using (ui.Column().Key(3).Width(Narrow(ui) ? 300 : 410).FillHeight().Begin())
        {
            using (ui.Row().Key(1).FillWidth().Padding(new Edges(14, 14, 14, 10)).Gap(10).AlignItems(Align.Center).Begin())
            {
                using (ui.Row().Key(1).Grow().Height(36).Gap(8).AlignItems(Align.Center).Padding(10, 0).Radius(Look.ControlRadius)
                    .Fill(t.Field).Border(1, t.FieldBorder).RingsFocus().Begin())
                {
                    ui.Icon(Look.Search).Key(1).Size(16, 16).TextColor(t.MutedText).Role(Role.Decoration);
                    ui.TextField(_mailSearch, "Search mail").Key("mail-search").Grow().Fill(ColorF.Transparent).Border(0, ColorF.Transparent)
                        .Padding(0, 6).Label("Search mail").OnChange(new Msg(Act.IbSearch));
                }
                using (ui.Segmented().Key(2).Label("Show").Begin())
                {
                    ui.Segment(!_mailUnreadOnly, new Msg(Act.IbUnreadOnly, 0), "All").Key(1);
                    ui.Segment(_mailUnreadOnly, new Msg(Act.IbUnreadOnly, 1), "Unread").Key(2);
                }
            }
            ui.Text($"{_mailShown:N0} shown").Key(2).FontSize(Look.Caption).TextColor(t.MutedText).Padding(18, 0);
            Element<Msg> list = ui.Column().Key("mail-list").FillWidth().Grow().Padding(new Edges(8, 6, 8, 8)).Gap(2)
                .Virtualize(_mailShown, MailRowHeight).Scrollbars().Role(Role.List).Label(MailFolders[_mailFolder]);
            using (ChildScope<Msg> rows = list.Begin())
                for (int r = rows.First; r < rows.End; r++)
                    MailRow(ui, r, t);
            if (_mailShown == 0)
                ui.Text(_mailSearch.Length > 0 ? "No message matches." : _mailFolder == 2 ? "Nothing archived yet." : "Nothing here.").Key(4)
                    .FontSize(Look.Small).TextColor(t.MutedText).Padding(18, 0);
        }
    }

    private void MailRow(Ui<Msg> ui, int r, Theme t)
    {
        int i = _mailRows[r];
        byte f = _mail[i];
        bool unread = (f & MailUnread) != 0, starred = (f & MailStarred) != 0, open = i == _mailOpen;
        int first = MailFirstOf(i), last = MailLastOf(i);
        ColorF tone = Look.Accents[(first + last) % Look.Accents.Length];
        using (ui.Row().Key(MailRowKey + r).FillWidth().Height(MailRowHeight - 2).Padding(new Edges(10, 0, 8, 0)).Gap(10).AlignItems(Align.Center)
            .Radius(Look.ControlRadius - 2).Fill(open ? t.Selection : ColorF.Transparent).HoverFill(open ? t.Selection : t.Hover)
            .OnClick(new Msg(Act.IbOpen, i)).OnKey(_mailKey, new Msg(Act.IbKey, r)).Focusable().Role(Role.Option, open)
            .Label(MailFirst[first]).Description(MailTopics[MailTopicOf(i)]).Begin())
        {
            ui.Box().Key(1).Size(7, 7).Radius(3.5f).Fill(unread ? t.Accent : ColorF.Transparent).Role(Role.Decoration);
            using (ui.Box().Key(2).Size(36, 36).Radius(18).Fill(tone.WithAlpha(t.IsDark ? 0.28f : 0.16f)).Center().Role(Role.Decoration).Begin())
            {
                Span<char> initials = [MailFirst[first][0], MailLast[last][0]];
                ui.Text(initials).Key(1).FontSize(Look.Caption).Bold().TextColor(t.Readable(tone, tone.WithAlpha(t.IsDark ? 0.28f : 0.16f), open ? t.Selection : default));
            }
            using (ui.Column().Key(3).Grow().Gap(3).Role(Role.Decoration).Begin())
            {
                using (ui.Row().Key(1).FillWidth().Gap(8).AlignItems(Align.Center).Begin())
                {
                    ui.Text($"{MailFirst[first]} {MailLast[last]}").Key(1).Grow().FontSize(Look.Small + 0.5f).Bold(unread).Ellipsis();
                    MailWhen(ui, i, 2).FontSize(Look.Caption).TextColor(t.Readable(unread ? t.Accent : t.MutedText, open ? t.Selection : default)).Bold(unread);
                }
                ui.Text(MailTopics[MailTopicOf(i)]).Key(2).FontSize(Look.Small).Bold(unread).Ellipsis();
                ui.Text(MailLines[MailLineOf(i, 0)]).Key(3).FontSize(Look.Small).TextColor(t.Readable(t.MutedText, open ? t.Selection : default)).Ellipsis();
            }
            using (ui.Box().Key(4).Size(30, 30).Radius(8).Center().HoverFill(t.Hover).PressedFill(t.Pressed)
                .OnClick(new Msg(Act.IbStar, i)).Role(Role.Checkbox, starred).Label("Star").Tooltip(starred ? "Unstar" : "Star").Begin())
                ui.Icon(starred ? Look.StarFill : Look.Star).Key(1).Size(16, 16).TextColor(starred ? t.Warning : t.MutedText).Role(Role.Decoration);
        }
    }

    // When a message came: the time today, Yesterday, the weekday this week, else the day and month, and the year
    // when it isn't this one. Each $"..." is its own ui.Text, so none makes a string.
    private static Element<Msg> MailWhen(Ui<Msg> ui, int i, int key)
    {
        DateTime at = MailTime(i);
        int days = (MailNow.Date - at.Date).Days;
        Element<Msg> e;
        if (days == 0) e = ui.Text($"{at.Hour:00}:{at.Minute:00}");
        else if (days == 1) e = ui.Text("Yesterday");
        else if (days < 7) e = ui.Text(Weekdays[(int)at.DayOfWeek]);
        else if (at.Year == MailNow.Year) e = ui.Text($"{at.Day} {MonthNames[at.Month - 1]}");
        else e = ui.Text($"{at.Day} {MonthNames[at.Month - 1]} {at.Year}");
        return e.Key(key);
    }

    private void MailReader(Ui<Msg> ui, Theme t)
    {
        using (ui.Column().Key(5).Grow().FillHeight().Begin())
        {
            if (_mailOpen < 0)
            {
                using (ui.Column().Key(1).Grow().FillWidth().Center().Gap(10).Begin())
                {
                    ui.Icon(Look.Mail).Key(1).Size(40, 40).TextColor(t.MutedText.WithAlpha(0.6f)).Role(Role.Decoration);
                    ui.Text("Pick a message to read it.").Key(2).FontSize(Look.Small).TextColor(t.MutedText);
                }
                return;
            }
            int i = _mailOpen;
            byte f = _mail[i];
            bool starred = (f & MailStarred) != 0, archived = (f & MailArchived) != 0;
            int first = MailFirstOf(i), last = MailLastOf(i);
            ColorF tone = Look.Accents[(first + last) % Look.Accents.Length];
            using (ui.Row().Key(2).FillWidth().Padding(new Edges(16, 12, 16, 12)).Gap(4).AlignItems(Align.Center).Role(Role.ToolBar).Label("Message").Begin())
            {
                IconButton(ui, 1, Look.Archive, archived ? "Move to the inbox" : "Archive", t.MutedText, new Msg(Act.IbArchive, i));
                IconButton(ui, 2, starred ? Look.StarFill : Look.Star, starred ? "Unstar" : "Star", starred ? t.Warning : t.MutedText, new Msg(Act.IbStar, i));
                IconButton(ui, 3, Look.Mail, "Mark as unread", t.MutedText, new Msg(Act.IbUnread, i));
                ui.Spacer().Key(4);
                ui.Text($"{i + 1:N0} of {MailCount:N0}").Key(5).FontSize(Look.Caption).TextColor(t.MutedText);
            }
            ui.Box().Key(3).FillWidth().Height(1).Fill(t.Border).Role(Role.Decoration);
            using (ui.Column().Key(4).FillWidth().Grow().Scroll().Scrollbars().Padding(new Edges(28, 22, 28, 28)).Gap(18).Begin())
            {
                ui.Text(MailTopics[MailTopicOf(i)]).Key(1).FontSize(Look.Heading + 2).Bold().Wrap().LineHeight(1.25f).Role(Role.Heading).Label(MailTopics[MailTopicOf(i)]);
                using (ui.Row().Key(2).FillWidth().Gap(12).AlignItems(Align.Center).Begin())
                {
                    using (ui.Box().Key(1).Size(40, 40).Radius(20).Fill(tone.WithAlpha(t.IsDark ? 0.28f : 0.16f)).Center().Role(Role.Decoration).Begin())
                    {
                        Span<char> initials = [MailFirst[first][0], MailLast[last][0]];
                        ui.Text(initials).Key(1).FontSize(Look.Small).Bold().TextColor(t.Readable(tone, tone.WithAlpha(t.IsDark ? 0.28f : 0.16f)));
                    }
                    using (ui.Column().Key(2).Width(1).Grow().Gap(2).Begin())
                    {
                        ui.Text($"{MailFirst[first]} {MailLast[last]}").Key(1).Bold().Ellipsis();
                        ui.Text($"{MailFirstLow[first]}@{MailLastLow[last]}.example, to me").Key(2).FontSize(Look.Small).TextColor(t.MutedText).Ellipsis();
                        MailFull(ui, i, 3).FontSize(Look.Small).TextColor(t.MutedText).Ellipsis();
                    }
                }
                using (ui.Column().Key(3).FillWidth().Gap(12).Begin())
                {
                    ui.Text("Hi,").Key(1).LineHeight(1.5f);
                    int lines = 2 + (int)(MailHash(i + 3) % 3);
                    for (int n = 0; n < lines; n++)
                        ui.Text(MailLines[MailLineOf(i, n)]).Key(n + 2).Wrap().LineHeight(1.5f);
                    ui.Text($"Thanks,\n{MailFirst[first]}").Key(9).Wrap().LineHeight(1.5f);
                }
            }
        }
    }

    // The date in full, for the reader.
    private static Element<Msg> MailFull(Ui<Msg> ui, int i, int key)
    {
        DateTime at = MailTime(i);
        return ui.Text($"{Weekdays[(int)at.DayOfWeek]} {at.Day} {MonthNames[at.Month - 1]} {at.Year}, {at.Hour:00}:{at.Minute:00}").Key(key);
    }

    private void SetMail(int i, byte flag, bool on)
    {
        byte was = _mail[i];
        byte now = on ? (byte)(was | flag) : (byte)(was & ~flag);
        if (now == was) return;
        _mail[i] = now;
        static bool inInbox(byte f) => (f & MailArchived) == 0 && (f & MailUnread) != 0;
        _mailUnreadInbox += (inInbox(now) ? 1 : 0) - (inInbox(was) ? 1 : 0);
        _mailStarredCount += ((now & MailStarred) != 0 ? 1 : 0) - ((was & MailStarred) != 0 ? 1 : 0);
        _mailArchivedCount += ((now & MailArchived) != 0 ? 1 : 0) - ((was & MailArchived) != 0 ? 1 : 0);
    }

    // Takes message i out of the list (archived out of the inbox, or back out of the archive), keeping the rest.
    private void DropMailRow(int i)
    {
        int at = Array.IndexOf(_mailRows, i, 0, _mailShown);
        if (at < 0) return;
        Array.Copy(_mailRows, at + 1, _mailRows, at, _mailShown - at - 1);
        _mailShown--;
        // The next message opens in its place, as mail apps do.
        _mailOpen = _mailShown == 0 ? -1 : _mailRows[Math.Min(at, _mailShown - 1)];
        if (_mailOpen >= 0) SetMail(_mailOpen, MailUnread, false);
    }

    private void OpenMailRow(int r)
    {
        if (_mailShown == 0) return;
        r = Math.Clamp(r, 0, _mailShown - 1);
        _mailOpen = _mailRows[r];
        SetMail(_mailOpen, MailUnread, false);
        ScrollToRow("mail-list", r);
        Focus(MailRowKey + r);
    }

    private void ArchiveMail(int i)
    {
        bool archived = (_mail[i] & MailArchived) != 0;
        SetMail(i, MailArchived, !archived);
        if (_mailFolder != 1) DropMailRow(i);
    }

    private void UpdateInbox(Msg msg)
    {
        switch (msg.Action)
        {
            case Act.IbFolder:
                _mailFolder = msg.Id;
                _mailOpen = -1;
                _mailStale = true;
                break;
            case Act.IbUnreadOnly:
                _mailUnreadOnly = msg.Id == 1;
                _mailStale = true;
                break;
            case Act.IbSearch: break; // the list filters as it renders
            case Act.IbOpen:
                _mailOpen = msg.Id;
                SetMail(msg.Id, MailUnread, false);
                break;
            case Act.IbStar:
                SetMail(msg.Id, MailStarred, (_mail[msg.Id] & MailStarred) == 0);
                break;
            case Act.IbUnread:
                SetMail(msg.Id, MailUnread, true);
                _mailOpen = -1;
                break;
            case Act.IbArchive:
                ArchiveMail(msg.Id);
                break;
            case Act.IbKey:
            {
                int r = msg.Id, i = r < _mailShown ? _mailRows[r] : -1;
                if (i < 0) { _mailKey.Handled = false; break; }
                if (_mailKey.Is(Keys.Down)) OpenMailRow(r + 1);
                else if (_mailKey.Is(Keys.Up)) OpenMailRow(r - 1);
                else if (_mailKey.Is(Keys.Home)) OpenMailRow(0);
                else if (_mailKey.Is(Keys.End)) OpenMailRow(_mailShown - 1);
                else if (_mailKey.Is(Keys.S)) SetMail(i, MailStarred, (_mail[i] & MailStarred) == 0);
                else if (_mailKey.Is(Keys.U)) { SetMail(i, MailUnread, true); if (_mailOpen == i) _mailOpen = -1; }
                else if (_mailKey.Is(Keys.E))
                {
                    ArchiveMail(i);
                    if (_mailShown > 0) Focus(MailRowKey + Math.Min(r, _mailShown - 1));
                }
                else _mailKey.Handled = false;
                break;
            }
        }
    }
}
