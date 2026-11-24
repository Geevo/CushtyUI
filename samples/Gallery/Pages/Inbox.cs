// Inbox: a mail inbox with 100,000 messages. Folders on the left, the messages in a virtual list in the middle,
// the one picked on the right. Search runs over every sender and subject as you type. Stars, unread and archive
// work from the list, the reader and the keyboard. Each message is made from its number when it scrolls into view.

using GpuCs;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.UI;
using static Parts;

public sealed partial class InboxPage(GalleryApp app)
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
            lower[i] = names[i].ToLowerInvariant().Replace('á', 'a');
        return lower;
    }

    // A well-mixed number from a message's index (a multiply and two xor-shifts), so the made-up mail looks
    // random but is the same on every run.
    internal static uint MailHash(int index)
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

    private void Seed()
    {
        _ready = true;
        _unreadInInbox = 0;
        _starredCount = 0;
        _archivedCount = 0;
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
            _flags[i] = flags;
            if ((flags & MailUnread) != 0)
                _unreadInInbox++;
            if ((flags & MailStarred) != 0)
                _starredCount++;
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
            return false;
        if (_unreadOnly && (flags & MailUnread) == 0)
            return false;
        if (query.IsEmpty)
            return true;
        return MailFirst[MailFirstOf(mail)].AsSpan().StartsWith(query, StringComparison.OrdinalIgnoreCase)
            || MailLast[MailLastOf(mail)].AsSpan().StartsWith(query, StringComparison.OrdinalIgnoreCase)
            || MailTopics[MailTopicOf(mail)].AsSpan().Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    // The messages the list shows, newest first. Made again when the folder, the filter or the search changes;
    // reading or starring a message leaves it where it is until then.
    private void Filter()
    {
        if (!_stale && _searchVersion == _search.TextVersion)
            return;
        _stale = false;
        _searchVersion = _search.TextVersion;
        ReadOnlySpan<char> query = _search.Text.Trim();
        _shown = 0;
        for (int i = 0; i < MailCount; i++)
        {
            if (Shows(i, query))
                _rows[_shown++] = i;
        }
    }

    public void Render(Ui<Command> ui)
    {
        if (!_ready)
            Seed();
        Filter();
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
            Sidebar(ui, theme);
            ui.Box(key: 2, role: Role.Decoration, width: 1, fillHeight: true, fill: theme.Border);
            MessageList(ui, theme);
            ui.Box(key: 4, role: Role.Decoration, width: 1, fillHeight: true, fill: theme.Border);
            Reader(ui, theme);
        }
    }

    private void Sidebar(Ui<Command> ui, Theme theme)
    {
        // Where the window is narrow, the folders are their icons, named in a tooltip, to leave the reader room.
        bool narrow = ui.Below(GalleryApp.Wide);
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
                bool on = folder == _folder;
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
                    onClick: PickFolderCommand(folder)).Role(Role.Tab, on))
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
                        0 => _unreadInInbox,
                        1 => _starredCount,
                        _ => _archivedCount,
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

    private void MessageList(Ui<Command> ui, Theme theme)
    {
        using (ui.Column(key: 3, width: ui.ByWidth(GalleryApp.Wide, 300, 410), fillHeight: true))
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
                        _search,
                        "Search mail",
                        key: "mail-search",
                        label: "Search mail",
                        grow: true,
                        padding: (0, 6),
                        fill: ColorF.Transparent,
                        border: (0, ColorF.Transparent));
                }
                using (ui.Segmented(key: 2, label: "Show"))
                {
                    ui.Segment(!_unreadOnly, ShowUnreadOnlyCommand(false), "All", key: 1);
                    ui.Segment(_unreadOnly, ShowUnreadOnlyCommand(true), "Unread", key: 2);
                }
            }
            ui.Text(
                $"{_shown:N0} shown",
                key: 2,
                padding: (18, 0),
                fontSize: Look.Caption,
                textColor: theme.MutedText);
            using (Element<Command> list = ui.Column(
                key: "mail-list",
                role: Role.List,
                label: MailFolders[_folder],
                fillWidth: true,
                grow: true,
                padding: new Edges(8, 6, 8, 8),
                gap: 2,
                scrollbars: true).Virtualize(_shown, MailRowHeight))
            {
                VirtualWindow rows = list.RowsOnScreen;
                for (int row = rows.First; row < rows.End; row++)
                    MessageRow(ui, row, theme);
            }
            if (_shown == 0)
            {
                string empty;
                if (_search.Length > 0)
                    empty = "No message matches.";
                else if (_folder == 2)
                    empty = "Nothing archived yet.";
                else
                    empty = "Nothing here.";
                ui.Text(empty, key: 4, padding: (18, 0), fontSize: Look.Small, textColor: theme.MutedText);
            }
        }
    }

    private void MessageRow(Ui<Command> ui, int row, Theme theme)
    {
        int mail = _rows[row];
        byte flags = _flags[mail];
        bool unread = (flags & MailUnread) != 0;
        bool starred = (flags & MailStarred) != 0;
        bool open = mail == _open;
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
            onClick: OpenMessageCommand(mail))
            .Role(Role.Option, open)
            .Description(MailTopics[MailTopicOf(mail)])
            .OnKey(_rowKey, RowKeyCommand(row))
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
                    When(ui, mail, 2).FontSize(Look.Caption).TextColor(whenColor).Bold(unread);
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
                onClick: ToggleStarCommand(mail)).Role(Role.Checkbox, starred))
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
    private static Element<Command> When(Ui<Command> ui, int mail, int key)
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

    private void Reader(Ui<Command> ui, Theme theme)
    {
        using (ui.Column(key: 5, grow: true, fillHeight: true))
        {
            if (_open < 0)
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
            int mail = _open;
            byte flags = _flags[mail];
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
                IconButton(ui, 1, Look.Archive, archiveName, theme.MutedText, ArchiveCommand(mail));
                VectorPath star = starred ? Look.StarFill : Look.Star;
                ColorF starColor = starred ? theme.Warning : theme.MutedText;
                IconButton(ui, 2, star, starred ? "Unstar" : "Star", starColor, ToggleStarCommand(mail));
                IconButton(ui, 3, Look.Mail, "Mark as unread", theme.MutedText, MarkUnreadCommand(mail));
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
                        FullDate(ui, mail, 3).FontSize(Look.Small).TextColor(theme.MutedText).Ellipsis();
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
    private static Element<Command> FullDate(Ui<Command> ui, int mail, int key)
    {
        DateTime at = MailTime(mail);
        return ui.Text(
            $"{Weekdays[(int)at.DayOfWeek]} {at.Day} {MonthNames[at.Month - 1]} {at.Year}, {at.Hour:00}:{at.Minute:00}",
            key: key);
    }

    private void SetFlag(int mail, byte flag, bool on)
    {
        byte was = _flags[mail];
        byte now = on ? (byte)(was | flag) : (byte)(was & ~flag);
        if (now == was)
            return;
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
            return;
        Array.Copy(_rows, at + 1, _rows, at, _shown - at - 1);
        _shown--;
        // The next message opens in its place, as mail apps do.
        _open = _shown == 0 ? -1 : _rows[Math.Min(at, _shown - 1)];
        if (_open >= 0)
            SetFlag(_open, MailUnread, false);
    }

    private void OpenRow(int row)
    {
        if (_shown == 0)
            return;
        row = Math.Clamp(row, 0, _shown - 1);
        _open = _rows[row];
        SetFlag(_open, MailUnread, false);
        _app.ScrollListToRow("mail-list", row);
        _app.FocusKey(MailRowKey + row);
    }

    [Command]
    private void Archive(int mail)
    {
        bool archived = (_flags[mail] & MailArchived) != 0;
        SetFlag(mail, MailArchived, !archived);
        if (_folder != 1)
            DropRow(mail);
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
                _open = -1;
        }
        else if (_rowKey.Is(Keys.E))
        {
            Archive(mail);
            if (_shown > 0)
                _app.FocusKey(MailRowKey + Math.Min(row, _shown - 1));
        }
        else
        {
            _rowKey.Handled = false;
        }
    }
}

// Until every page is a class of its own, the shell reaches this one through these.
public sealed partial class GalleryApp
{
    private InboxPage? _inboxPage;

    internal void ScrollListToRow(string list, int row) => ScrollToRow(list, row);

    // Files makes its folders' dates from the same hash.
    private static uint MailHash(int index) => InboxPage.MailHash(index);

    private void ShowInbox(Ui<Command> ui) => (_inboxPage ??= new InboxPage(this)).Render(ui);

    private static void UpdateInbox(Msg msg)
    {
    }
}
