// Inbox: a mail inbox with 100,000 messages. Folders on the left, the messages in a virtual list in the middle,
// the one picked on the right. Search runs over every sender and subject as you type. Stars, unread and archive
// work from the list, the reader and the keyboard. Each message is made from its number when it scrolls into view.

using GpuCs;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.UI;
using static Parts;

public sealed partial class GalleryApp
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

    private readonly byte[] _mail = new byte[MailCount];
    private readonly int[] _mailRows = new int[MailCount];
    private int _mailShown;
    private int _mailFolder;
    private int _mailOpen = -1;
    private int _mailUnreadInbox;
    private int _mailStarredCount;
    private int _mailArchivedCount;
    private int _mailSearchVersion = -1;
    private bool _mailUnreadOnly;
    private bool _mailStale = true;
    private bool _mailReady;
    private readonly TextEditor _mailSearch = new(48);
    private readonly KeyState _mailKey = new();

    // The names in lower case for the made-up addresses, the accent taken off.
    private static string[] Lower(string[] names)
    {
        var lower = new string[names.Length];
        for (int i = 0; i < names.Length; i++)
            lower[i] = names[i].ToLowerInvariant().Replace('á', 'a');
        return lower;
    }

    // A well-mixed number from a message's index (a multiply and two xor-shifts), so the made-up mail looks
    // random but is the same on every run.
    private static uint MailHash(int index)
    {
        uint hash = ((uint)index * 2654435761u) + 0x9E3779B9u;
        hash ^= hash >> 15;
        hash *= 0x2C1B3C6Du;
        hash ^= hash >> 12;
        return hash;
    }

    // Each part of a message picks from its list with the hash, the first and last names from different bits of
    // it, the topic and the lines from the hash of the index moved on by a prime, so they vary apart from the name.
    private static int MailFirstOf(int mail) => (int)(MailHash(mail) % (uint)MailFirst.Length);
    private static int MailLastOf(int mail) => (int)(MailHash(mail) / 16 % (uint)MailLast.Length);
    private static int MailTopicOf(int mail) => (int)(MailHash(mail + 7_919) % (uint)MailTopics.Length);

    private static int MailLineOf(int mail, int line) =>
        (int)((MailHash(mail + (104_729 * (line + 1))) >> 4) % (uint)MailLines.Length);

    // Newest first: one every seven minutes or so, back from this morning.
    private static DateTime MailTime(int mail) => MailNow.AddMinutes(-((mail * 7) + (int)(MailHash(mail) % 5)));

    private void InitInbox()
    {
        _mailReady = true;
        _mailUnreadInbox = 0;
        _mailStarredCount = 0;
        _mailArchivedCount = 0;
        for (int i = 0; i < MailCount; i++)
        {
            uint hash = MailHash(i + 31);
            // The newest are mostly unread, the old ones rarely; one in forty-one is starred.
            byte flags = 0;
            bool unread = i switch
            {
                < 12 => hash % 3 != 0,   // the newest: two in three unread
                < 400 => hash % 5 == 0,  // this week's: one in five
                _ => hash % 40 == 0,     // older: one in forty
            };
            if (unread)
                flags |= MailUnread;
            if (hash % 41 == 3)
                flags |= MailStarred;
            _mail[i] = flags;
            if ((flags & MailUnread) != 0)
                _mailUnreadInbox++;
            if ((flags & MailStarred) != 0)
                _mailStarredCount++;
        }
        // It opens on the newest message, read.
        _mailOpen = 0;
        SetMail(0, MailUnread, false);
        _mailStale = true;
    }

    private bool MailIn(int mail, ReadOnlySpan<char> query)
    {
        byte flags = _mail[mail];
        bool archived = (flags & MailArchived) != 0;
        bool inFolder = _mailFolder switch
        {
            0 => !archived,                      // Inbox
            1 => (flags & MailStarred) != 0,     // Starred, archived or not
            _ => archived,                       // Archive
        };
        if (!inFolder)
            return false;
        if (_mailUnreadOnly && (flags & MailUnread) == 0)
            return false;
        if (query.IsEmpty)
            return true;
        return MailFirst[MailFirstOf(mail)].AsSpan().StartsWith(query, StringComparison.OrdinalIgnoreCase)
            || MailLast[MailLastOf(mail)].AsSpan().StartsWith(query, StringComparison.OrdinalIgnoreCase)
            || MailTopics[MailTopicOf(mail)].AsSpan().Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    // The messages the list shows, newest first. Made again when the folder, the filter or the search changes;
    // reading or starring a message leaves it where it is until then.
    private void MailFilter()
    {
        if (!_mailStale && _mailSearchVersion == _mailSearch.TextVersion)
            return;
        _mailStale = false;
        _mailSearchVersion = _mailSearch.TextVersion;
        ReadOnlySpan<char> query = _mailSearch.Text.Trim();
        _mailShown = 0;
        for (int i = 0; i < MailCount; i++)
        {
            if (MailIn(i, query))
                _mailRows[_mailShown++] = i;
        }
    }

    private void ShowInbox(Ui<Command> ui)
    {
        if (!_mailReady)
            InitInbox();
        MailFilter();
        Theme theme = ui.Theme;
        Header(ui, "SHOWCASE", "Inbox",
            "A mail inbox with 100,000 messages. Only the rows in view exist, so it scrolls at the screen's rate and "
            + "search runs over every one as you type. Star, archive and mark messages from the list or the reader; "
            + "in the list, the arrow keys move, S stars, E archives and U marks unread.");
        var shadow = new ColorF(0, 0, 0, theme.IsDark ? 0.25f : 0.04f);
        using (ui.Row(
            key: 2,
            fillWidth: true,
            height: 660,
            radius: Look.CardRadius,
            fill: theme.Surface,
            border: (1, theme.Border),
            clip: true,
            shadow: new BoxShadow(0, 1, 2, shadow)))
        {
            MailSidebar(ui, theme);
            ui.Box(key: 2, role: Role.Decoration, width: 1, fillHeight: true, fill: theme.Border);
            MailList(ui, theme);
            ui.Box(key: 4, role: Role.Decoration, width: 1, fillHeight: true, fill: theme.Border);
            MailReader(ui, theme);
        }
    }

    private void MailSidebar(Ui<Command> ui, Theme theme)
    {
        // Where the window is narrow, the folders are their icons, named in a tooltip, to leave the reader room.
        bool narrow = ui.Below(Wide);
        using (ui.Column(
            key: 1,
            role: Role.Group,
            label: "Folders",
            width: narrow ? 62 : 180,
            fillHeight: true,
            padding: new Edges(12, 16, 12, 12),
            gap: 2,
            fill: StageFill(theme)))
        {
            if (!narrow)
                ui.Text(
                    "Folders",
                    key: 1,
                    padding: (10, 6),
                    fontSize: Look.Caption,
                    bold: true,
                    textColor: theme.MutedText);
            for (int folder = 0; folder < MailFolders.Length; folder++)
            {
                bool on = folder == _mailFolder;
                ColorF fill = on ? theme.Selection : ColorF.Transparent;
                ColorF hoverFill = on ? theme.Selection : theme.Hover;
                using (ui.Row(
                    key: folder + 2,
                    label: MailFolders[folder],
                    tooltip: narrow ? MailFolders[folder] : null,
                    fillWidth: true,
                    height: 36,
                    padding: (10, 0),
                    gap: 10,
                    alignItems: Align.Center,
                    radius: Look.ControlRadius - 2,
                    fill: fill,
                    hoverFill: hoverFill,
                    pressedFill: theme.Pressed,
                    onClick: new Msg(Act.InboxFolder, folder)).Role(Role.Tab, on))
                {
                    VectorPath icon = folder switch
                    {
                        0 => Look.Inbox,
                        1 => Look.Star,
                        _ => Look.Archive,
                    };
                    ui.Icon(
                        icon,
                        key: 1,
                        role: Role.Decoration,
                        size: 17,
                        textColor: on ? theme.AccentText : theme.MutedText);
                    if (narrow)
                        continue;
                    ui.Text(
                        MailFolders[folder],
                        key: 2,
                        role: Role.Decoration,
                        grow: true,
                        fontSize: Look.Small + 0.5f).Bold(on);
                    int count = folder switch
                    {
                        0 => _mailUnreadInbox,
                        1 => _mailStarredCount,
                        _ => _mailArchivedCount,
                    };
                    if (count > 0)
                    {
                        // The inbox's count of unread is in the accent, the others muted.
                        ColorF countText = folder == 0 ? theme.Accent : theme.MutedText;
                        ColorF countFill = on ? theme.Selection : default;
                        ColorF countColor = theme.Readable(countText, countFill, StageFill(theme));
                        ui.Text(
                            $"{count:N0}",
                            key: 3,
                            role: Role.Decoration,
                            fontSize: Look.Caption,
                            textColor: countColor).Bold(folder == 0);
                    }
                }
            }
        }
    }

    private void MailList(Ui<Command> ui, Theme theme)
    {
        using (ui.Column(key: 3, width: ui.ByWidth(Wide, 300, 410), fillHeight: true))
        {
            using (ui.Row(
                key: 1,
                fillWidth: true,
                padding: new Edges(14, 14, 14, 10),
                gap: 10,
                alignItems: Align.Center))
            {
                using (ui.Row(
                    key: 1,
                    grow: true,
                    height: 36,
                    gap: 8,
                    alignItems: Align.Center,
                    padding: (10, 0),
                    radius: Look.ControlRadius,
                    fill: theme.Field,
                    border: (1, theme.FieldBorder)).RingsFocus())
                {
                    ui.Icon(Look.Search, key: 1, role: Role.Decoration, size: 16, textColor: theme.MutedText);
                    ui.TextField(
                        _mailSearch,
                        "Search mail",
                        key: "mail-search",
                        label: "Search mail",
                        grow: true,
                        padding: (0, 6),
                        fill: ColorF.Transparent,
                        border: (0, ColorF.Transparent),
                        onChange: new Msg(Act.InboxSearch));
                }
                using (ui.Segmented(key: 2, label: "Show"))
                {
                    ui.Segment(!_mailUnreadOnly, new Msg(Act.InboxUnreadOnly, 0), "All", key: 1);
                    ui.Segment(_mailUnreadOnly, new Msg(Act.InboxUnreadOnly, 1), "Unread", key: 2);
                }
            }
            ui.Text(
                $"{_mailShown:N0} shown",
                key: 2,
                padding: (18, 0),
                fontSize: Look.Caption,
                textColor: theme.MutedText);
            using (Element<Command> list = ui.Column(
                key: "mail-list",
                role: Role.List,
                label: MailFolders[_mailFolder],
                fillWidth: true,
                grow: true,
                padding: new Edges(8, 6, 8, 8),
                gap: 2,
                scrollbars: true).Virtualize(_mailShown, MailRowHeight))
            {
                VirtualWindow rows = list.RowsOnScreen;
                for (int row = rows.First; row < rows.End; row++)
                    MailRow(ui, row, theme);
            }
            if (_mailShown == 0)
            {
                string empty;
                if (_mailSearch.Length > 0)
                    empty = "No message matches.";
                else if (_mailFolder == 2)
                    empty = "Nothing archived yet.";
                else
                    empty = "Nothing here.";
                ui.Text(empty, key: 4, padding: (18, 0), fontSize: Look.Small, textColor: theme.MutedText);
            }
        }
    }

    private void MailRow(Ui<Command> ui, int row, Theme theme)
    {
        int mail = _mailRows[row];
        byte flags = _mail[mail];
        bool unread = (flags & MailUnread) != 0;
        bool starred = (flags & MailStarred) != 0;
        bool open = mail == _mailOpen;
        int first = MailFirstOf(mail);
        int last = MailLastOf(mail);
        ColorF tone = Look.Accents[(first + last) % Look.Accents.Length];
        ColorF fill = open ? theme.Selection : ColorF.Transparent;
        ColorF hoverFill = open ? theme.Selection : theme.Hover;
        ColorF under = open ? theme.Selection : default;
        using (ui.Row(
            key: MailRowKey + row,
            label: MailFirst[first],
            fillWidth: true,
            height: MailRowHeight - 2,
            padding: new Edges(10, 0, 8, 0),
            gap: 10,
            alignItems: Align.Center,
            radius: Look.ControlRadius - 2,
            fill: fill,
            hoverFill: hoverFill,
            onClick: new Msg(Act.InboxOpen, mail))
            .Role(Role.Option, open)
            .Description(MailTopics[MailTopicOf(mail)])
            .OnKey(_mailKey, new Msg(Act.InboxKey, row))
            .Focusable())
        {
            ColorF dot = unread ? theme.Accent : ColorF.Transparent;
            ui.Box(key: 1, role: Role.Decoration, size: 7, radius: 3.5f, fill: dot);
            ColorF avatar = tone.WithAlpha(theme.IsDark ? 0.28f : 0.16f);
            using (ui.Column(key: 2, role: Role.Decoration, size: 36, center: true, radius: 18, fill: avatar))
            {
                Span<char> initials = [MailFirst[first][0], MailLast[last][0]];
                ui.Text(
                    initials,
                    key: 1,
                    fontSize: Look.Caption,
                    bold: true,
                    textColor: theme.Readable(tone, avatar, under));
            }
            using (ui.Column(key: 3, role: Role.Decoration, grow: true, gap: 3))
            {
                using (ui.Row(key: 1, fillWidth: true, gap: 8, alignItems: Align.Center))
                {
                    ui.Text(
                        $"{MailFirst[first]} {MailLast[last]}",
                        key: 1,
                        grow: true,
                        fontSize: Look.Small + 0.5f,
                        ellipsis: true).Bold(unread);
                    ColorF whenColor = theme.Readable(unread ? theme.Accent : theme.MutedText, under);
                    MailWhen(ui, mail, 2).FontSize(Look.Caption).TextColor(whenColor).Bold(unread);
                }
                ui.Text(MailTopics[MailTopicOf(mail)], key: 2, fontSize: Look.Small, ellipsis: true).Bold(unread);
                ui.Text(
                    MailLines[MailLineOf(mail, 0)],
                    key: 3,
                    fontSize: Look.Small,
                    textColor: theme.Readable(theme.MutedText, under),
                    ellipsis: true);
            }
            using (ui.Column(
                key: 4,
                label: "Star",
                tooltip: starred ? "Unstar" : "Star",
                size: 30,
                center: true,
                radius: 8,
                hoverFill: theme.Hover,
                pressedFill: theme.Pressed,
                onClick: new Msg(Act.InboxStar, mail)).Role(Role.Checkbox, starred))
            {
                ui.Icon(
                    starred ? Look.StarFill : Look.Star,
                    key: 1,
                    role: Role.Decoration,
                    size: 16,
                    textColor: starred ? theme.Warning : theme.MutedText);
            }
        }
    }

    // When a message came: the time today, Yesterday, the weekday this week, else the day and month, and the year
    // when it isn't this one. Each $"..." is its own ui.Text, so none makes a string.
    private static Element<Command> MailWhen(Ui<Command> ui, int mail, int key)
    {
        DateTime at = MailTime(mail);
        int days = (MailNow.Date - at.Date).Days;
        Element<Command> text;
        if (days == 0)
            text = ui.Text($"{at.Hour:00}:{at.Minute:00}");
        else if (days == 1)
            text = ui.Text("Yesterday");
        else if (days < 7)
            text = ui.Text(Weekdays[(int)at.DayOfWeek]);
        else if (at.Year == MailNow.Year)
            text = ui.Text($"{at.Day} {MonthNames[at.Month - 1]}");
        else
            text = ui.Text($"{at.Day} {MonthNames[at.Month - 1]} {at.Year}");
        return text.Key(key);
    }

    private void MailReader(Ui<Command> ui, Theme theme)
    {
        using (ui.Column(key: 5, grow: true, fillHeight: true))
        {
            if (_mailOpen < 0)
            {
                using (ui.Column(key: 1, grow: true, fillWidth: true, center: true, gap: 10))
                {
                    ui.Icon(
                        Look.Mail,
                        key: 1,
                        role: Role.Decoration,
                        size: 40,
                        textColor: theme.MutedText.WithAlpha(0.6f));
                    ui.Text("Pick a message to read it.", key: 2, fontSize: Look.Small, textColor: theme.MutedText);
                }
                return;
            }
            int mail = _mailOpen;
            byte flags = _mail[mail];
            bool starred = (flags & MailStarred) != 0;
            bool archived = (flags & MailArchived) != 0;
            int first = MailFirstOf(mail);
            int last = MailLastOf(mail);
            ColorF tone = Look.Accents[(first + last) % Look.Accents.Length];
            using (ui.Row(
                key: 2,
                role: Role.ToolBar,
                label: "Message",
                fillWidth: true,
                padding: new Edges(16, 12, 16, 12),
                gap: 4,
                alignItems: Align.Center))
            {
                string archiveName = archived ? "Move to the inbox" : "Archive";
                IconButton(ui, 1, Look.Archive, archiveName, theme.MutedText, new Msg(Act.InboxArchive, mail));
                VectorPath star = starred ? Look.StarFill : Look.Star;
                ColorF starColor = starred ? theme.Warning : theme.MutedText;
                IconButton(ui, 2, star, starred ? "Unstar" : "Star", starColor, new Msg(Act.InboxStar, mail));
                IconButton(ui, 3, Look.Mail, "Mark as unread", theme.MutedText, new Msg(Act.InboxUnread, mail));
                ui.Spacer(key: 4);
                ui.Text($"{mail + 1:N0} of {MailCount:N0}", key: 5, fontSize: Look.Caption, textColor: theme.MutedText);
            }
            ui.Box(key: 3, role: Role.Decoration, fillWidth: true, height: 1, fill: theme.Border);
            using (ui.Column(
                key: 4,
                fillWidth: true,
                grow: true,
                padding: new Edges(28, 22, 28, 28),
                gap: 18,
                scroll: ScrollMode.Vertical,
                scrollbars: true))
            {
                string topic = MailTopics[MailTopicOf(mail)];
                ui.Text(
                    topic,
                    key: 1,
                    role: Role.Heading,
                    label: topic,
                    fontSize: Look.Heading + 2,
                    bold: true,
                    wrap: true,
                    lineHeight: 1.25f);
                using (ui.Row(key: 2, fillWidth: true, gap: 12, alignItems: Align.Center))
                {
                    ColorF avatar = tone.WithAlpha(theme.IsDark ? 0.28f : 0.16f);
                    using (ui.Column(key: 1, role: Role.Decoration, size: 40, center: true, radius: 20, fill: avatar))
                    {
                        Span<char> initials = [MailFirst[first][0], MailLast[last][0]];
                        ui.Text(
                            initials,
                            key: 1,
                            fontSize: Look.Small,
                            bold: true,
                            textColor: theme.Readable(tone, avatar));
                    }
                    using (ui.Column(key: 2, share: true, gap: 2))
                    {
                        ui.Text($"{MailFirst[first]} {MailLast[last]}", key: 1, bold: true, ellipsis: true);
                        ui.Text(
                            $"{MailFirstLow[first]}@{MailLastLow[last]}.example, to me",
                            key: 2,
                            fontSize: Look.Small,
                            textColor: theme.MutedText,
                            ellipsis: true);
                        MailFull(ui, mail, 3).FontSize(Look.Small).TextColor(theme.MutedText).Ellipsis();
                    }
                }
                using (ui.Column(key: 3, fillWidth: true, gap: 12))
                {
                    ui.Text("Hi,", key: 1, lineHeight: 1.5f);
                    // Two to four lines, made from the message's number.
                    int lines = 2 + (int)(MailHash(mail + 3) % 3);
                    for (int line = 0; line < lines; line++)
                        ui.Text(MailLines[MailLineOf(mail, line)], key: line + 2, wrap: true, lineHeight: 1.5f);
                    ui.Text($"Thanks,\n{MailFirst[first]}", key: 9, wrap: true, lineHeight: 1.5f);
                }
            }
        }
    }

    // The date in full, for the reader.
    private static Element<Command> MailFull(Ui<Command> ui, int mail, int key)
    {
        DateTime at = MailTime(mail);
        return ui.Text(
            $"{Weekdays[(int)at.DayOfWeek]} {at.Day} {MonthNames[at.Month - 1]} {at.Year}, {at.Hour:00}:{at.Minute:00}",
            key: key);
    }

    private void SetMail(int mail, byte flag, bool on)
    {
        byte was = _mail[mail];
        byte now = on ? (byte)(was | flag) : (byte)(was & ~flag);
        if (now == was)
            return;
        _mail[mail] = now;
        static bool InInbox(byte flags) => (flags & MailArchived) == 0 && (flags & MailUnread) != 0;
        _mailUnreadInbox += (InInbox(now) ? 1 : 0) - (InInbox(was) ? 1 : 0);
        _mailStarredCount += ((now & MailStarred) != 0 ? 1 : 0) - ((was & MailStarred) != 0 ? 1 : 0);
        _mailArchivedCount += ((now & MailArchived) != 0 ? 1 : 0) - ((was & MailArchived) != 0 ? 1 : 0);
    }

    // Takes message i out of the list (archived out of the inbox, or back out of the archive), keeping the rest.
    private void DropMailRow(int mail)
    {
        int at = Array.IndexOf(_mailRows, mail, 0, _mailShown);
        if (at < 0)
            return;
        Array.Copy(_mailRows, at + 1, _mailRows, at, _mailShown - at - 1);
        _mailShown--;
        // The next message opens in its place, as mail apps do.
        _mailOpen = _mailShown == 0 ? -1 : _mailRows[Math.Min(at, _mailShown - 1)];
        if (_mailOpen >= 0)
            SetMail(_mailOpen, MailUnread, false);
    }

    private void OpenMailRow(int row)
    {
        if (_mailShown == 0)
            return;
        row = Math.Clamp(row, 0, _mailShown - 1);
        _mailOpen = _mailRows[row];
        SetMail(_mailOpen, MailUnread, false);
        ScrollToRow("mail-list", row);
        Focus(MailRowKey + row);
    }

    private void ArchiveMail(int mail)
    {
        bool archived = (_mail[mail] & MailArchived) != 0;
        SetMail(mail, MailArchived, !archived);
        if (_mailFolder != 1)
            DropMailRow(mail);
    }

    private void UpdateInbox(Msg msg)
    {
        switch (msg.Action)
        {
            case Act.InboxFolder:
                _mailFolder = msg.Id;
                _mailOpen = -1;
                _mailStale = true;
                break;
            case Act.InboxUnreadOnly:
                _mailUnreadOnly = msg.Id == 1;
                _mailStale = true;
                break;
            case Act.InboxSearch:
                break; // the list filters as it renders
            case Act.InboxOpen:
                _mailOpen = msg.Id;
                SetMail(msg.Id, MailUnread, false);
                break;
            case Act.InboxStar:
                SetMail(msg.Id, MailStarred, (_mail[msg.Id] & MailStarred) == 0);
                break;
            case Act.InboxUnread:
                SetMail(msg.Id, MailUnread, true);
                _mailOpen = -1;
                break;
            case Act.InboxArchive:
                ArchiveMail(msg.Id);
                break;
            case Act.InboxKey:
                MailKey(msg.Id);
                break;
        }
    }

    // A key pressed on the list's row: the arrows, Home and End move, S stars, U marks unread and E archives.
    private void MailKey(int row)
    {
        if (row >= _mailShown)
        {
            _mailKey.Handled = false;
            return;
        }
        int mail = _mailRows[row];
        if (_mailKey.Is(Keys.Down))
        {
            OpenMailRow(row + 1);
        }
        else if (_mailKey.Is(Keys.Up))
        {
            OpenMailRow(row - 1);
        }
        else if (_mailKey.Is(Keys.Home))
        {
            OpenMailRow(0);
        }
        else if (_mailKey.Is(Keys.End))
        {
            OpenMailRow(_mailShown - 1);
        }
        else if (_mailKey.Is(Keys.S))
        {
            SetMail(mail, MailStarred, (_mail[mail] & MailStarred) == 0);
        }
        else if (_mailKey.Is(Keys.U))
        {
            SetMail(mail, MailUnread, true);
            if (_mailOpen == mail)
                _mailOpen = -1;
        }
        else if (_mailKey.Is(Keys.E))
        {
            ArchiveMail(mail);
            if (_mailShown > 0)
                Focus(MailRowKey + Math.Min(row, _mailShown - 1));
        }
        else
        {
            _mailKey.Handled = false;
        }
    }
}
