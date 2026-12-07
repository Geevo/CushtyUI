// Inbox: a mail inbox with 100,000 messages. Folders on the left, the messages in a virtual list in the middle,
// the one picked on the right. Search runs over every sender and subject as you type. Stars, unread and archive
// work from the list, the reader and the keyboard. Each message is made from its number when it scrolls into view.

using GpuCs;
using GpuCs.Desktop;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.UI;

public sealed partial class InboxPage(GalleryApp app) : GalleryView
{
    private const int MailCount = 100_000;
    private const int MailRowHeight = 68;
    private const int MailRowKey = 1_000_000;
    private const byte MailUnread = 1;
    private const byte MailStarred = 2;
    private const byte MailArchived = 4;

    private static readonly string[] MailFirst =
    [
        "Ines", "Tomás", "Hana", "Oskar", "Amara", "Felix", "Noor", "Mateo",
        "Elin", "Kofi", "Yuki", "Ruth", "Dev", "Clara", "Sami", "Lena",
    ];
    private static readonly string[] MailLast =
    [
        "Varga", "Okafor", "Lindqvist", "Moreau", "Sato", "Brennan",
        "Haddad", "Novak", "Castillo", "Weber", "Achebe", "Park",
    ];
    private static readonly string[] MailTopics =
    [
        "Notes from Tuesday's review", "The launch checklist", "Invoice for October", "Your trip on the 28th",
        "Draft of the spring brochure", "Can we move Thursday?", "Feedback on the new board",
        "Photos from the offsite", "Budget for next quarter", "A question about the API", "Welcome to the team",
        "The printer on floor two", "Slides for the all-hands", "Quotes for the new chairs", "Release candidate 3",
        "Lunch on Friday?", "The contract, signed", "Interview loop for the role", "Weekly numbers",
        "Ideas for the newsletter",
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
    private static readonly string[] MailFirstLow = Lower(MailFirst);
    private static readonly string[] MailLastLow = Lower(MailLast);
    private static readonly string[] Weekdays =
        ["Sunday", "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday"];
    private static readonly string[] MonthNames =
        ["Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"];
    private static readonly string[] MailFolders = ["Inbox", "Starred", "Archive"];
    private static readonly DateTime MailNow = new(2026, 11, 16, 9, 41, 0);

    private readonly byte[] _flags = new byte[MailCount];
    private readonly int[] _rows = new int[MailCount];
    private int _shown;
    private int _folder;
    private int _open = -1;
    private int _unreadInInbox;
    private int _starredCount;
    private int _archivedCount;
    private int _searchVersion = -1;
    private bool _unreadOnly;
    private bool _stale = true;
    private bool _ready;
    private readonly TextEditor _search = new(48);
    private readonly KeyState _rowKey = new();
    private readonly GalleryApp _app = app;

    // The names in lower case for the made-up addresses, the accent taken off.
    private static string[] Lower(string[] names)
    {
        var lower = new string[names.Length];
        for (int i = 0; i < names.Length; i++)
        {
            lower[i] = names[i].ToLowerInvariant().Replace('á', 'a');
        }

        return lower;
    }

    // Each part of a message picks from its list with the hash, the first and last names from different bits of
    // it, the topic and the lines from the hash of the index moved on by a prime, so they vary apart from the name.
    private static int MailFirstOf(int mail) => (int)(SampleData.Hash(mail) % (uint)MailFirst.Length);
    private static int MailLastOf(int mail) => (int)(SampleData.Hash(mail) / 16 % (uint)MailLast.Length);
    private static int MailTopicOf(int mail) => (int)(SampleData.Hash(mail + 7_919) % (uint)MailTopics.Length);

    private static int MailLineOf(int mail, int line) =>
        (int)((SampleData.Hash(mail + (104_729 * (line + 1))) >> 4) % (uint)MailLines.Length);

    // Newest first: one every seven minutes or so, back from this morning.
    private static DateTime MailTime(int mail) => MailNow.AddMinutes(-((mail * 7) + (int)(SampleData.Hash(mail) % 5)));

    private void Seed()
    {
        _ready = true;
        _unreadInInbox = 0;
        _starredCount = 0;
        _archivedCount = 0;
        for (int i = 0; i < MailCount; i++)
        {
            uint hash = SampleData.Hash(i + 31);
            // The newest are mostly unread, the old ones rarely; one in forty-one is starred.
            byte flags = 0;
            bool unread = i switch
            {
                < 12 => hash % 3 != 0,   // the newest: two in three unread
                < 400 => hash % 5 == 0,  // this week's: one in five
                _ => hash % 40 == 0,     // older: one in forty
            };
            if (unread)
            {
                flags |= MailUnread;
            }

            if (hash % 41 == 3)
            {
                flags |= MailStarred;
            }

            _flags[i] = flags;
            if ((flags & MailUnread) != 0)
            {
                _unreadInInbox++;
            }

            if ((flags & MailStarred) != 0)
            {
                _starredCount++;
            }
        }

        // It opens on the newest message, read.
        _open = 0;
        SetFlag(0, MailUnread, false);
        _stale = true;
    }

    private bool Shows(int mail, ReadOnlySpan<char> query)
    {
        byte flags = _flags[mail];
        bool archived = (flags & MailArchived) != 0;
        bool inFolder = _folder switch
        {
            0 => !archived,                      // Inbox
            1 => (flags & MailStarred) != 0,     // Starred, archived or not
            _ => archived,                       // Archive
        };
        if (!inFolder)
        {
            return false;
        }

        if (_unreadOnly && (flags & MailUnread) == 0)
        {
            return false;
        }

        if (query.IsEmpty)
        {
            return true;
        }

        return MailFirst[MailFirstOf(mail)].AsSpan().StartsWith(query, StringComparison.OrdinalIgnoreCase)
            || MailLast[MailLastOf(mail)].AsSpan().StartsWith(query, StringComparison.OrdinalIgnoreCase)
            || MailTopics[MailTopicOf(mail)].AsSpan().Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    // The messages the list shows, newest first. Made again when the folder, the filter or the search changes;
    // reading or starring a message leaves it where it is until then.
    private void Filter()
    {
        if (!_stale && _searchVersion == _search.TextVersion)
        {
            return;
        }

        _stale = false;
        _searchVersion = _search.TextVersion;
        ReadOnlySpan<char> query = _search.Text.Trim();
        _shown = 0;
        for (int i = 0; i < MailCount; i++)
        {
            if (Shows(i, query))
            {
                _rows[_shown++] = i;
            }
        }
    }

    protected override void Render()
    {
        if (!_ready)
        {
            Seed();
        }

        Filter();
        Header(
            "SHOWCASE",
            "Inbox",
            "A mail inbox with 100,000 messages. Only the rows in view exist, so it scrolls at the screen's rate and "
            + "search runs over every one as you type. Star, archive and mark messages from the list or the reader; "
            + "in the list, the arrow keys move, S stars, E archives and U marks unread.");
        var shadow = new ColorF(0, 0, 0, Colors.IsDark ? 0.25f : 0.04f);
        using (Row()
            .Height(660).FillWidth()
            .Fill(Colors.Surface).Radius(Look.CardRadius).Border(1, Colors.Border)
            .Shadow(new BoxShadow(0, 1, 2, shadow)).Clip())
        {
            Sidebar();
            Box(role: Role.Decoration).Width(1).FillHeight().Fill(Colors.Border);
            MessageList();
            Box(role: Role.Decoration).Width(1).FillHeight().Fill(Colors.Border);
            Reader();
        }
    }

    private void Sidebar()
    {
        // Where the window is narrow, the folders are their icons, named in a tooltip, to leave the reader room.
        bool narrow = Below(GalleryApp.Wide);
        using (Column(role: Role.Group, label: "Folders")
            .Width(narrow ? 62 : 180).FillHeight().Pad(12, 16, 12, 12).Gap(2)
            .Fill(StageFill()))
        {
            if (!narrow)
            {
                Text("Folders").Pad(10, 6).FontSize(Look.Caption).Bold().TextColor(Colors.MutedText);
            }

            for (int folder = 0; folder < MailFolders.Length; folder++)
            {
                bool on = folder == _folder;
                ColorF fill = on ? Colors.Selection : ColorF.Transparent;
                ColorF hoverFill = on ? Colors.Selection : Colors.Hover;
                using (Row(id: folder + 2, label: MailFolders[folder])
                    .Height(36).FillWidth().Pad(10, 0).Gap(10).ItemsCenter()
                    .Fill(fill).HoverFill(hoverFill).PressedFill(Colors.Pressed).Radius(Look.ControlRadius - 2)
                    .Tooltip(narrow ? MailFolders[folder] : null).OnClick(PickFolderCommand(folder)).Role(Role.Tab, on))
                {
                    VectorPath icon = folder switch
                    {
                        0 => Look.Inbox,
                        1 => Look.Star,
                        _ => Look.Archive,
                    };
                    Icon(icon, role: Role.Decoration)
                        .Size(17)
                        .TextColor(on ? Colors.AccentText : Colors.MutedText);
                    if (narrow)
                    {
                        continue;
                    }

                    Text(MailFolders[folder], role: Role.Decoration)
                        .Grow()
                        .FontSize(Look.Small + 0.5f).Bold(on);
                    int count = folder switch
                    {
                        0 => _unreadInInbox,
                        1 => _starredCount,
                        _ => _archivedCount,
                    };
                    if (count > 0)
                    {
                        // The inbox's count of unread is in the accent, the others muted.
                        ColorF countText = folder == 0 ? Colors.Accent : Colors.MutedText;
                        ColorF countFill = on ? Colors.Selection : default;
                        ColorF countColor = Colors.Readable(countText, countFill, StageFill());
                        Text($"{count:N0}", role: Role.Decoration)
                            .FontSize(Look.Caption).TextColor(countColor).Bold(folder == 0);
                    }
                }
            }
        }
    }

    private void MessageList()
    {
        using (Column().Width(ByWidth(GalleryApp.Wide, 300, 410)).FillHeight())
        {
            using (Row().FillWidth().Pad(14, 14, 14, 10).Gap(10).ItemsCenter())
            {
                using (Row()
                    .Height(36).Grow().Pad(10, 0).Gap(8).ItemsCenter()
                    .Fill(Colors.Field).Radius(Look.ControlRadius).Border(1, Colors.FieldBorder).RingsFocus())
                {
                    Icon(Look.Search, role: Role.Decoration).Size(16).TextColor(Colors.MutedText);
                    TextField(_search, "Search mail", id: "mail-search", label: "Search mail")
                        .Grow().Pad(0, 6)
                        .Fill(ColorF.Transparent).Border(0, ColorF.Transparent);
                }

                using (Segmented(label: "Show"))
                {
                    Segment(!_unreadOnly, ShowUnreadOnlyCommand(false), "All");
                    Segment(_unreadOnly, ShowUnreadOnlyCommand(true), "Unread");
                }
            }

            Text($"{_shown:N0} shown").Pad(18, 0).FontSize(Look.Caption).TextColor(Colors.MutedText);
            using (Element<Command> list = Column(id: "mail-list", role: Role.List, label: MailFolders[_folder])
                .FillWidth().Grow().Pad(8, 6, 8, 8).Gap(2).Scrollbars()
                .Virtualize(_shown, MailRowHeight))
            {
                VirtualWindow rows = list.RowsOnScreen;
                for (int row = rows.First; row < rows.End; row++)
                {
                    MessageRow(row);
                }
            }

            if (_shown == 0)
            {
                string empty;
                if (_search.Length > 0)
                {
                    empty = "No message matches.";
                }
                else if (_folder == 2)
                {
                    empty = "Nothing archived yet.";
                }
                else
                {
                    empty = "Nothing here.";
                }

                Text(empty).Pad(18, 0).FontSize(Look.Small).TextColor(Colors.MutedText);
            }
        }
    }

    private void MessageRow(int row)
    {
        int mail = _rows[row];
        byte flags = _flags[mail];
        bool unread = (flags & MailUnread) != 0;
        bool starred = (flags & MailStarred) != 0;
        bool open = mail == _open;
        int first = MailFirstOf(mail);
        int last = MailLastOf(mail);
        ColorF tone = Look.Accents[(first + last) % Look.Accents.Length];
        ColorF fill = open ? Colors.Selection : ColorF.Transparent;
        ColorF hoverFill = open ? Colors.Selection : Colors.Hover;
        ColorF under = open ? Colors.Selection : default;
        using (Row(id: MailRowKey + row, label: MailFirst[first])
            .Height(MailRowHeight - 2).FillWidth().Pad(10, 0, 8, 0).Gap(10).ItemsCenter()
            .Fill(fill).HoverFill(hoverFill).Radius(Look.ControlRadius - 2)
            .OnClick(OpenMessageCommand(mail))
            .Role(Role.Option, open)
            .Description(MailTopics[MailTopicOf(mail)])
            .OnKey(_rowKey, RowKeyCommand(row))
            .Focusable())
        {
            ColorF dot = unread ? Colors.Accent : ColorF.Transparent;
            Box(role: Role.Decoration).Size(7).Fill(dot).Radius(3.5f);
            ColorF avatar = tone.WithAlpha(Colors.IsDark ? 0.28f : 0.16f);
            using (Column(role: Role.Decoration).Size(36).Center().Fill(avatar).Radius(18))
            {
                Span<char> initials = [MailFirst[first][0], MailLast[last][0]];
                Text(initials).FontSize(Look.Caption).Bold().TextColor(Colors.Readable(tone, avatar, under));
            }

            using (Column(role: Role.Decoration).Grow().Gap(3))
            {
                using (Row().FillWidth().Gap(8).ItemsCenter())
                {
                    Text($"{MailFirst[first]} {MailLast[last]}")
                        .Grow()
                        .FontSize(Look.Small + 0.5f).Ellipsis().Bold(unread);
                    ColorF whenColor = Colors.Readable(unread ? Colors.Accent : Colors.MutedText, under);
                    When(mail, 2).FontSize(Look.Caption).TextColor(whenColor).Bold(unread);
                }

                Text(MailTopics[MailTopicOf(mail)]).FontSize(Look.Small).Ellipsis().Bold(unread);
                Text(MailLines[MailLineOf(mail, 0)])
                    .FontSize(Look.Small).TextColor(Colors.Readable(Colors.MutedText, under)).Ellipsis();
            }

            using (Column(label: "Star")
                .Size(30).Center()
                .HoverFill(Colors.Hover).PressedFill(Colors.Pressed).Radius(8)
                .Tooltip(starred ? "Unstar" : "Star").OnClick(ToggleStarCommand(mail)).Role(Role.Checkbox, starred))
            {
                Icon(starred ? Look.StarFill : Look.Star, role: Role.Decoration)
                    .Size(16)
                    .TextColor(starred ? Colors.Warning : Colors.MutedText);
            }
        }
    }

    // When a message came: the time today, Yesterday, the weekday this week, else the day and month, and the year
    // when it isn't this one. Each $"..." is its own Text, so none makes a string.
    private Element<Command> When(int mail, int key)
    {
        DateTime at = MailTime(mail);
        int days = (MailNow.Date - at.Date).Days;
        Element<Command> text;
        if (days == 0)
        {
            text = Text($"{at.Hour:00}:{at.Minute:00}");
        }
        else if (days == 1)
        {
            text = Text("Yesterday");
        }
        else if (days < 7)
        {
            text = Text(Weekdays[(int)at.DayOfWeek]);
        }
        else if (at.Year == MailNow.Year)
        {
            text = Text($"{at.Day} {MonthNames[at.Month - 1]}");
        }
        else
        {
            text = Text($"{at.Day} {MonthNames[at.Month - 1]} {at.Year}");
        }

        return text.Id(key);
    }

    private void Reader()
    {
        using (Column().FillHeight().Grow())
        {
            if (_open < 0)
            {
                using (Column().FillWidth().Grow().Gap(10).Center())
                {
                    Icon(Look.Mail, role: Role.Decoration)
                        .Size(40)
                        .TextColor(Colors.MutedText.WithAlpha(0.6f));
                    Text("Pick a message to read it.").FontSize(Look.Small).TextColor(Colors.MutedText);
                }

                return;
            }

            int mail = _open;
            byte flags = _flags[mail];
            bool starred = (flags & MailStarred) != 0;
            bool archived = (flags & MailArchived) != 0;
            int first = MailFirstOf(mail);
            int last = MailLastOf(mail);
            ColorF tone = Look.Accents[(first + last) % Look.Accents.Length];
            using (Row(role: Role.ToolBar, label: "Message")
                .FillWidth().Pad(16, 12).Gap(4).ItemsCenter())
            {
                string archiveName = archived ? "Move to the inbox" : "Archive";
                IconButton(1, Look.Archive, archiveName, Colors.MutedText, ArchiveCommand(mail));
                VectorPath star = starred ? Look.StarFill : Look.Star;
                ColorF starColor = starred ? Colors.Warning : Colors.MutedText;
                IconButton(2, star, starred ? "Unstar" : "Star", starColor, ToggleStarCommand(mail));
                IconButton(3, Look.Mail, "Mark as unread", Colors.MutedText, MarkUnreadCommand(mail));
                Spacer();
                Text($"{mail + 1:N0} of {MailCount:N0}").FontSize(Look.Caption).TextColor(Colors.MutedText);
            }

            Box(role: Role.Decoration).Height(1).FillWidth().Fill(Colors.Border);
            using (Column()
                .FillWidth().Grow().Pad(28, 22, 28, 28).Gap(18).ScrollY()
                .Scrollbars())
            {
                string topic = MailTopics[MailTopicOf(mail)];
                Text(topic, role: Role.Heading, label: topic)
                    .FontSize(Look.Heading + 2).Bold().Wrap().LineHeight(1.25f);
                using (Row().FillWidth().Gap(12).ItemsCenter())
                {
                    ColorF avatar = tone.WithAlpha(Colors.IsDark ? 0.28f : 0.16f);
                    using (Column(role: Role.Decoration).Size(40).Center().Fill(avatar).Radius(20))
                    {
                        Span<char> initials = [MailFirst[first][0], MailLast[last][0]];
                        Text(initials).FontSize(Look.Small).Bold().TextColor(Colors.Readable(tone, avatar));
                    }

                    using (Column().Share().Gap(2))
                    {
                        Text($"{MailFirst[first]} {MailLast[last]}").Bold().Ellipsis();
                        Text($"{MailFirstLow[first]}@{MailLastLow[last]}.example, to me")
                            .FontSize(Look.Small).TextColor(Colors.MutedText).Ellipsis();
                        FullDate(mail, 3).FontSize(Look.Small).TextColor(Colors.MutedText).Ellipsis();
                    }
                }

                using (Column().FillWidth().Gap(12))
                {
                    Text("Hi,").LineHeight(1.5f);
                    // Two to four lines, made from the message's number.
                    int lines = 2 + (int)(SampleData.Hash(mail + 3) % 3);
                    for (int line = 0; line < lines; line++)
                    {
                        Text(MailLines[MailLineOf(mail, line)], id: line + 2).Wrap().LineHeight(1.5f);
                    }

                    Text($"Thanks,\n{MailFirst[first]}").Wrap().LineHeight(1.5f);
                }
            }
        }
    }

    // The date in full, for the reader.
    private Element<Command> FullDate(int mail, int key)
    {
        DateTime at = MailTime(mail);
        return Text(
            $"{Weekdays[(int)at.DayOfWeek]} {at.Day} {MonthNames[at.Month - 1]} {at.Year}, {at.Hour:00}:{at.Minute:00}",
            id: key);
    }

    private void SetFlag(int mail, byte flag, bool on)
    {
        byte was = _flags[mail];
        byte now = on ? (byte)(was | flag) : (byte)(was & ~flag);
        if (now == was)
        {
            return;
        }

        _flags[mail] = now;
        static bool InInbox(byte flags) => (flags & MailArchived) == 0 && (flags & MailUnread) != 0;
        _unreadInInbox += (InInbox(now) ? 1 : 0) - (InInbox(was) ? 1 : 0);
        _starredCount += ((now & MailStarred) != 0 ? 1 : 0) - ((was & MailStarred) != 0 ? 1 : 0);
        _archivedCount += ((now & MailArchived) != 0 ? 1 : 0) - ((was & MailArchived) != 0 ? 1 : 0);
    }

    // Takes message i out of the list (archived out of the inbox, or back out of the archive), keeping the rest.
    private void DropRow(int mail)
    {
        int at = Array.IndexOf(_rows, mail, 0, _shown);
        if (at < 0)
        {
            return;
        }

        Array.Copy(_rows, at + 1, _rows, at, _shown - at - 1);
        _shown--;
        // The next message opens in its place, as mail apps do.
        _open = _shown == 0 ? -1 : _rows[Math.Min(at, _shown - 1)];
        if (_open >= 0)
        {
            SetFlag(_open, MailUnread, false);
        }
    }

    private void OpenRow(int row)
    {
        if (_shown == 0)
        {
            return;
        }

        row = Math.Clamp(row, 0, _shown - 1);
        _open = _rows[row];
        SetFlag(_open, MailUnread, false);
        _app.ScrollToRow("mail-list", row);
        _app.Focus(MailRowKey + row);
    }

    [Command]
    private void Archive(int mail)
    {
        bool archived = (_flags[mail] & MailArchived) != 0;
        SetFlag(mail, MailArchived, !archived);
        if (_folder != 1)
        {
            DropRow(mail);
        }
    }

    [Command]
    private void PickFolder(int folder)
    {
        _folder = folder;
        _open = -1;
        _stale = true;
    }

    [Command]
    private void ShowUnreadOnly(bool unreadOnly)
    {
        _unreadOnly = unreadOnly;
        _stale = true;
    }

    [Command]
    private void OpenMessage(int mail)
    {
        _open = mail;
        SetFlag(mail, MailUnread, false);
    }

    [Command]
    private void ToggleStar(int mail) => SetFlag(mail, MailStarred, (_flags[mail] & MailStarred) == 0);

    [Command]
    private void MarkUnread(int mail)
    {
        SetFlag(mail, MailUnread, true);
        _open = -1;
    }

    // A key pressed on the list's row: the arrows, Home and End move, S stars, U marks unread and E archives.
    [Command]
    private void RowKey(int row)
    {
        if (row >= _shown)
        {
            _rowKey.Handled = false;
            return;
        }

        int mail = _rows[row];
        if (_rowKey.Is(Keys.Down))
        {
            OpenRow(row + 1);
        }
        else if (_rowKey.Is(Keys.Up))
        {
            OpenRow(row - 1);
        }
        else if (_rowKey.Is(Keys.Home))
        {
            OpenRow(0);
        }
        else if (_rowKey.Is(Keys.End))
        {
            OpenRow(_shown - 1);
        }
        else if (_rowKey.Is(Keys.S))
        {
            SetFlag(mail, MailStarred, (_flags[mail] & MailStarred) == 0);
        }
        else if (_rowKey.Is(Keys.U))
        {
            SetFlag(mail, MailUnread, true);
            if (_open == mail)
            {
                _open = -1;
            }
        }
        else if (_rowKey.Is(Keys.E))
        {
            Archive(mail);
            if (_shown > 0)
            {
                _app.Focus(MailRowKey + Math.Min(row, _shown - 1));
            }
        }
        else
        {
            _rowKey.Handled = false;
        }
    }
}
