/// <summary>
/// The TV's notifications: a bell beside the network icon while there are any the person hasn't seen, and a page of
/// Settings that lists them. They're read as they're shown; only when the last one seen came is kept.
/// </summary>
public sealed partial class LauncherApp
{
    private const string BellButton = "notifications";
    private const string NoticesRow = "Notifications";
    private const string ClearAll = "Clear all";
    private const float NoticeIconSize = 34;
    private const float ClearSize = 40;

    private List<Notice>? _notices; // the newest first; null while the launcher may not read them
    private int _unread;
    private string _unreadText = "", _noticesText = "Off"; // on the bell, and in Settings
    private bool _bellStays; // till the panel over it has gone, though all are read
    private string? _clearing;  // the one whose Clear button is out
    private bool _fromBell;  // Back leads home, not to Settings

    private bool ShowsBell => _unread > 0 || (_bellStays && (_settings != null || Now < _glidesUntil));

    private void NoticesPage()
    {
        PanelTitle(NoticesRow);
        if (_notices == null)
        {
            Paragraph("what", "Show the TV's notifications here. You turn it on once, in the TV's settings:");
            Paragraph("where", "Apps  ›  Special app access  ›  Notification access  ›  Launcher");
            Paragraph(
                "warning",
                "Android warns that the launcher can read every notification. It only shows them on this screen, and "
                + "never saves or sends them.");
            PlainRow(Glyphs.Television, AllowHome, "", OpenSystemSettingsCommand);
            PlainRow(Glyphs.MoveBack, LeaveHome, "", BackCommand);
            return;
        }

        if (_notices.Count == 0)
        {
            Paragraph("what", "No notifications.");
            PlainRow(Glyphs.MoveBack, LeaveHome, "", BackCommand);
            return;
        }

        Notice? chosen = FocusedNotice();
        bool onClear = chosen != null && chosen.Key == _clearing;
        string hint = chosen is { Opens: false } ? "Right to clear" : "OK opens it  ·  Right to clear";
        Text(onClear ? "OK clears it" : hint).Lead().TextColor(White.WithAlpha(0.7f)).PadX(14).PadBottom(8)
            .Opacity(chosen == null ? 0 : 1).KeepSize();
        using (Column(id: "notices", label: NoticesRow).Grow().ScrollY().Gap(3))
        {
            PlainRow(Glyphs.Check, ClearAll, "", ClearNoticesCommand);
            foreach (Notice notice in _notices)
            {
                using (Row(id: notice.LineKey).Gap(8).ItemsCenter().KeepSize())
                {
                    NoticeRow(notice, unfolded: notice == chosen, focused: notice == chosen && !onClear);
                    if (notice.Key == _clearing)
                    {
                        ClearButton(notice);
                    }
                }
            }
        }
    }

    // The whole text for the one the focus is on or beside, a line of it for the others.
    private void NoticeRow(Notice notice, bool unfolded, bool focused)
    {
        ColorF ink = RowInk(focused);
        float fill = unfolded ? 0.1f : 0;
        using (Row(id: notice.Key, role: Role.Button, label: notice.Spoken)
            .Grow().PadX(14).PadY(9).Gap(12).Fill(focused ? White : White.WithAlpha(fill)).Radius(10)
            .FocusRing(false).OnClick(OpenNoticeCommand(notice.Key))
            .OnKey(Keys.Right, ShowClearCommand(notice.Key)).OnFocusChange(ChoiceFocusedCommand))
        {
            if (notice.Icon is { } icon)
            {
                Image(icon).Decorative().Size(NoticeIconSize).Radius(7).KeepSize();
            }
            else
            {
                using (Row().Decorative().Size(NoticeIconSize).Center().Radius(7).Fill(ink.WithAlpha(0.14f)).KeepSize())
                {
                    Icon(Glyphs.Bell).Decorative().Size(20).TextColor(ink);
                }
            }

            using (Column().Grow().Gap(1))
            {
                using (Row().Gap(10))
                {
                    Text(notice.App).TextColor(ink.WithAlpha(0.72f)).Ellipsis().Grow();
                    Text(Ago(notice.Posted)).TextColor(ink.WithAlpha(0.72f)).KeepSize();
                }

                Text(notice.Title).Lead().Bold().TextColor(ink).Ellipsis();
                if (notice.Text.Length > 0)
                {
                    Text(notice.Text).TextColor(ink.WithAlpha(0.85f)).Wrap(unfolded).Ellipsis(!unfolded);
                }
            }
        }
    }

    // Out only while it has the focus: Right brings it, and any arrow that leaves it takes it away.
    private void ClearButton(Notice notice)
    {
        using (Row(id: notice.ClearKey, role: Role.Button, label: $"Clear {notice.Title}")
            .Size(ClearSize).Center().KeepSize().Fill(White).Radius(ClearSize / 2)
            .FocusRing(false).OnClick(ClearNoticeCommand(notice.Key))
            .OnKey(Keys.Left, LeaveClearCommand(0)).OnKey(Keys.Up, LeaveClearCommand(-1))
            .OnKey(Keys.Down, LeaveClearCommand(1)).OnFocusChange(ChoiceFocusedCommand))
        {
            Icon(Glyphs.Close).Decorative().Size(18).TextColor(Slate);
        }
    }

    private ReadOnlySpan<char> Ago(DateTimeOffset posted)
    {
        TimeSpan ago = DateTimeOffset.Now - posted;
        if (ago.TotalMinutes < 1)
        {
            return "Now";
        }

        if (ago.TotalHours < 1)
        {
            return Format($"{(int)ago.TotalMinutes} min ago");
        }

        return ago.TotalDays < 1 ? Format($"{(int)ago.TotalHours} h ago") : Format($"{posted.LocalDateTime:ddd d MMM}");
    }

    private Notice? FocusedNotice() =>
        _notices?.Find(notice => FocusIsIn(notice.Key) || FocusIsIn(notice.ClearKey));

    // What the TV has now. One that its app only changes keeps the time it first came.
    private void TakeNotices(IReadOnlyList<Notice>? read)
    {
        bool wasOff = _notices == null;
        int at = FocusedNotice() is { } focused ? _notices!.IndexOf(focused) : -1;
        string? key = at < 0 ? null : _notices![at].Key;
        List<Notice>? before = _notices;
        _notices = read == null ? null :
        [
            .. read.Select(notice => notice.Updates && before?.Find(old => old.Key == notice.Key) is { } known
                ? notice with { Posted = known.Posted }
                : notice).OrderByDescending(notice => notice.Posted),
        ];

        if (_settings == SettingsPage.Notices)
        {
            ReadNotices();
            bool isGone = key != null && !_notices!.Exists(notice => notice.Key == key);
            bool isFirst = before is { Count: 0 } && _notices is { Count: > 0 };
            if (wasOff != (_notices == null) || isGone || isFirst)
            {
                FocusNotice(Math.Max(0, at));
            }
        }

        CountNotices();
    }

    private void CountNotices()
    {
        bool onBell = FocusIsIn(BellButton);
        _unread = _notices?.Count(notice => notice.Posted > _options.NoticesSeen) ?? 0;
        _unreadText = $"{_unread} new";
        _noticesText = _notices switch
        {
            null => "Off",
            { Count: 0 } => "None",
            _ => _notices.Count.ToString(),
        };
        if (onBell && _settings == null && !ShowsBell)
        {
            Focus(SettingsButton);
        }
    }

    // All there are have been seen now.
    private void ReadNotices()
    {
        if (_notices is { Count: > 0 } && _notices[0].Posted > _options.NoticesSeen)
        {
            _options.NoticesSeen = _notices[0].Posted;
            _options.Save();
        }
    }

    // The one at a place in the list, or the last; with none, what the page has instead.
    private void FocusNotice(int at)
    {
        _clearing = null;
        if (_notices is { Count: > 0 })
        {
            Focus(_notices[Math.Min(at, _notices.Count - 1)].Key);
            return;
        }

        Focus(_notices == null ? AllowHome : LeaveHome);
    }

    private void ShowNotices(bool fromBell)
    {
        _bellStays = _unread > 0;
        _fromBell = fromBell;
        ShowPage(SettingsPage.Notices);
        ReadNotices();
        CountNotices();
        FocusNotice(0);
    }

    [Command]
    private void OpenNotices() => ShowNotices(fromBell: false);

    [Command]
    private void OpenBell()
    {
        Touched();
        _glidesUntil = Now + GlideTime;
        ShowNotices(fromBell: true);
    }

    [Command]
    private async void OpenNotice(string key)
    {
        if (_notices?.Find(notice => notice.Key == key) is { Opens: true } notice && !await _source.OpenNotice(key))
        {
            _toasts.Show($"{notice.App} couldn't be opened.", NoticeKind.Error);
        }
    }

    [Command]
    private void ShowClear(string key)
    {
        if (_notices?.Find(notice => notice.Key == key) is { } notice)
        {
            _clearing = key;
            Focus(notice.ClearKey);
        }
    }

    // To the notification it's for, or the one above or below.
    [Command]
    private void LeaveClear(int by)
    {
        int at = (_notices?.FindIndex(notice => notice.Key == _clearing) ?? 0) + by;
        FocusNotice(Math.Max(0, at));
        if (at < 0)
        {
            Focus(ClearAll);
        }
    }

    [Command]
    private void ClearNotice(string key)
    {
        int at = _notices?.FindIndex(notice => notice.Key == key) ?? -1;
        if (at >= 0)
        {
            _notices!.RemoveAt(at);
            CountNotices();
            FocusNotice(at);
            _source.ClearNotices([key]);
        }
    }

    [Command]
    private void ClearNotices()
    {
        if (_notices != null)
        {
            string[] keys = [.. _notices.Select(notice => notice.Key)];
            _notices.Clear();
            CountNotices();
            FocusNotice(0);
            _source.ClearNotices(keys);
        }
    }
}
