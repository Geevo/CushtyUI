// Settings: an account's settings, in sections down the left. Change anything and a bar comes up from the bottom to
// save or discard; it goes when what's on screen is what was saved, so changing a value back takes it away too. The
// passwords must match to save, and the profile colour recolours the avatar as you drag.

using System.Globalization;
using GpuCs;
using GpuCs.Imaging;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.UI;

public sealed partial class GalleryApp
{
    private static readonly string[] StSections = ["Profile", "Security", "Preferences", "Notifications"];
    private static readonly VectorPath[] StIcons = [Look.Home, Look.Eye, Look.Sliders, Look.Bubble];
    private static readonly string[] StDigest = ["Never", "Daily", "Weekly"];
    private static readonly string[] StNotify =
        ["Mentions", "Direct messages", "Comments on your work", "Product news"];
    private static readonly string[] StNotifyText =
    [
        "When someone writes your name.",
        "Every message sent to you alone.",
        "Replies on boards and files you made.",
        "Now and then, what's new in the studio's tools.",
    ];

    private int _stSection;
    private readonly TextEditor _stName = new("Robin Example");
    private readonly TextEditor _stEmail = new("robin@lanternfish.example");
    private readonly TextEditor _stRole = new("Motion designer");
    private readonly TextEditor _stPassword = new();
    private readonly TextEditor _stConfirm = new();
    private bool _stRevealed;
    private readonly NumberState _stPerPage = new(25, 10, 200, 5);
    private readonly NumberState _stTextSize = new(14, 10, 24, 0.5, decimals: 1);
    private readonly DateState _stHoliday = StMakeDate();
    private readonly ColorState _stColour = new(ColorF.FromRgb(0x6366F1));
    private readonly bool[] _stNotify = [true, true, false, false];
    private int _stDigest = 2;

    // What was saved last: the bar shows while anything on screen differs from it.
    private string _stSavedName = "Robin Example";
    private string _stSavedEmail = "robin@lanternfish.example";
    private string _stSavedRole = "Motion designer";
    private double _stSavedPerPage = 25;
    private double _stSavedTextSize = 14;
    private DateOnly _stSavedHoliday;
    private ColorF _stSavedColour = ColorF.FromRgb(0x6366F1);
    private readonly bool[] _stSavedNotify = [true, true, false, false];
    private int _stSavedDigest = 2;

    private static DateState StMakeDate()
    {
        DateOnly today = new(2026, 11, 14);
        // Globalization is invariant (no culture data ships): weeks there start on Sunday, so set Monday by hand.
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        culture.DateTimeFormat.FirstDayOfWeek = DayOfWeek.Monday;
        return new DateState(today.AddDays(24), today, today.AddYears(1), culture) { Today = today };
    }

    private bool StPasswordsDiffer => !_stPassword.Text.SequenceEqual(_stConfirm.Text);

    private bool StChanged()
    {
        if (_stSavedHoliday == default)
            _stSavedHoliday = _stHoliday.Value;
        bool profileChanged = !_stName.Text.SequenceEqual(_stSavedName)
            || !_stEmail.Text.SequenceEqual(_stSavedEmail)
            || !_stRole.Text.SequenceEqual(_stSavedRole);
        bool passwordTyped = _stPassword.Text.Length > 0 || _stConfirm.Text.Length > 0;
        if (profileChanged || passwordTyped)
            return true;
        bool preferencesChanged = _stPerPage.Value != _stSavedPerPage
            || _stTextSize.Value != _stSavedTextSize
            || _stHoliday.Value != _stSavedHoliday;
        if (preferencesChanged)
            return true;
        if (_stColour.Color != _stSavedColour || _stDigest != _stSavedDigest)
            return true;
        for (int i = 0; i < _stNotify.Length; i++)
        {
            if (_stNotify[i] != _stSavedNotify[i])
                return true;
        }
        return false;
    }

    private void SettingsPage(Ui<Msg> ui)
    {
        Theme t = ui.Theme;
        Header(
            ui,
            "SHOWCASE",
            "Settings",
            "An account's settings. Change anything and a bar comes up to save or discard; change it back and the " +
            "bar goes. The passwords must match to save, and the colour recolours the avatar as you drag.");

        bool narrow = ui.Below(Wide);
        ColorF cardShadow = new(0, 0, 0, t.IsDark ? 0.25f : 0.04f);
        using (ui.Row().Key(2)
            .FillWidth().Height(580)
            .Radius(Look.CardRadius).Fill(t.Surface).Border(1, t.Border).Clip().Shadow(0, 1, 2, cardShadow)
            .Begin())
        {
            // The sections.
            using (ui.Column().Key(1).Role(Role.TabList).Label("Sections")
                .Width(narrow ? 196 : 228).FillHeight().Padding(12).Gap(2)
                .Border(new Edges(0, 0, 1, 0), t.Border)
                .Begin())
            {
                StAvatar(ui, 100, 40);
                for (int i = 0; i < StSections.Length; i++)
                {
                    bool on = i == _stSection;
                    float selectedAlpha = t.IsDark ? 0.20f : 0.12f;
                    ColorF fill = on ? t.Accent.WithAlpha(selectedAlpha) : ColorF.Transparent;
                    ColorF hoverFill = on ? fill : t.Hover;
                    ColorF iconColor = on ? t.AccentText : t.MutedText;
                    using (ui.Row().Key(i + 1).Role(Role.Tab, on).Label(StSections[i])
                        .Gap(10).Padding(10, 9).AlignItems(Align.Center)
                        .Radius(Look.ControlRadius).Fill(fill).HoverFill(hoverFill).PressedFill(t.Pressed)
                        .OnClick(new Msg(Act.StSection, i))
                        .Begin())
                    {
                        ui.Icon(StIcons[i]).Key(1).Role(Role.Decoration).Size(16, 16).TextColor(iconColor);
                        ui.Text(StSections[i]).Key(2).Role(Role.Decoration).FontSize(Look.Small + 0.5f).Bold(on);
                    }
                }
            }

            // The section, and the bar that saves it.
            using (ui.Column().Key(2).Grow().FillHeight().Begin())
            {
                using (ui.Column().Key(_stSection + 10).Role(Role.TabPanel).Label(StSections[_stSection])
                    .Grow().FillWidth().Scroll().Scrollbars().Padding(new Edges(32, 28, 32, 28)).Gap(22)
                    .Transition(Transition.Fade())
                    .Begin())
                {
                    switch (_stSection)
                    {
                        case 0:
                            StProfile(ui);
                            break;
                        case 1:
                            StSecurity(ui);
                            break;
                        case 2:
                            StPreferences(ui);
                            break;
                        default:
                            StNotifications(ui);
                            break;
                    }
                }

                if (StChanged())
                {
                    bool differ = StPasswordsDiffer;
                    using (ui.Row().Key(20).Role(Role.Group).Label("Unsaved changes")
                        .FillWidth().Gap(10).Padding(new Edges(24, 12, 16, 12)).AlignItems(Align.Center)
                        .Fill(t.RaisedSurface).Border(new Edges(0, 1, 0, 0), t.Border)
                        .Transition(Transition.Slide(TransitionEdge.Bottom))
                        .Begin())
                    {
                        string message = differ
                            ? "The passwords don't match yet."
                            : "You have changes that aren't saved.";
                        ColorF messageColor = differ ? t.Readable(t.Error) : t.Text;
                        ui.Box().Key(1).Role(Role.Decoration).Size(8, 8).Radius(4).Fill(differ ? t.Error : t.Warning);
                        ui.Text(message).Key(2).Grow().Wrap().FontSize(Look.Small).TextColor(messageColor);
                        ui.Button(new Msg(Act.StDiscard), "Discard").Key(3);
                        ui.Button(new Msg(Act.StSave), "Save changes", ButtonKind.Primary).Key(4).Disabled(differ);
                    }
                }
            }
        }
    }

    private void StAvatar(Ui<Msg> ui, int key, float size)
    {
        Theme t = ui.Theme;
        ColorF fill = StReadableFill(_stColour.Color.WithAlpha(1));
        using (ui.Row().Key(key).Gap(10).Padding(new Edges(8, 4, 8, 16)).AlignItems(Align.Center).Begin())
        {
            using (ui.Box().Key(1).Role(Role.Decoration).Size(size, size).Center().Radius(size / 2).Fill(fill).Begin())
                ui.Text(StInitials()).Key(1).FontSize(size * 0.36f).Bold().TextColor(StOn(fill));
            using (ui.Column().Key(2).Grow().Gap(1).Begin())
            {
                ReadOnlySpan<char> name = _stName.Text.Length > 0 ? _stName.Text : "No name";
                ui.Text(name).Key(1).FontSize(Look.Small).Bold().Ellipsis();
                ui.Text(_stRole.Text).Key(2).FontSize(Look.Caption).TextColor(t.MutedText).Ellipsis();
            }
        }
    }

    private static readonly ColorF StInk = new(0.07f, 0.07f, 0.09f, 1);

    // White or near-black, whichever reads on the colour.
    private static ColorF StOn(ColorF fill) =>
        ColorF.White.Contrast(fill) >= StInk.Contrast(fill) ? ColorF.White : StInk;

    // A colour in the middle, as indigo is, takes neither to 4.5:1, so it darkens until white does.
    private static ColorF StReadableFill(ColorF fill)
    {
        for (int i = 0; i < 12 && StOn(fill).Contrast(fill) < 4.5f; i++)
            fill = fill.Mix(ColorF.Black, 0.06f);
        return fill;
    }

    private readonly char[] _stInitials = new char[2];

    private ReadOnlySpan<char> StInitials()
    {
        ReadOnlySpan<char> name = _stName.Text.Trim();
        int count = 0;
        if (name.Length > 0)
            _stInitials[count++] = char.ToUpperInvariant(name[0]);
        int space = name.LastIndexOf(' ');
        if (space >= 0 && space + 1 < name.Length)
            _stInitials[count++] = char.ToUpperInvariant(name[space + 1]);
        return _stInitials.AsSpan(0, count);
    }

    private static ChildScope<Msg> StGroup(Ui<Msg> ui, int key, string title, string text)
    {
        Theme t = ui.Theme;
        ChildScope<Msg> group = ui.Column().Key(key).FillWidth().Gap(14).Begin();
        using (ui.Column().Key(100).Gap(3).Begin())
        {
            ui.Text(title).Key(1).FontSize(Look.Heading).Bold();
            ui.Text(text).Key(2).FontSize(Look.Small).TextColor(t.MutedText).Wrap().LineHeight(1.4f);
        }
        return group;
    }

    // A label above its control and a hint under it.
    private static ChildScope<Msg> StField(Ui<Msg> ui, int key, string label, string hint = "")
    {
        Theme t = ui.Theme;
        ChildScope<Msg> field = ui.Column().Key(key).FillWidth().Gap(6).Begin();
        ui.Text(label).Key(100).FontSize(Look.Small).Bold().Role(Role.Decoration);
        if (hint.Length > 0)
            ui.Text(hint).Key(101).FontSize(Look.Caption).TextColor(t.MutedText).Wrap();
        return field;
    }

    private void StProfile(Ui<Msg> ui)
    {
        using (StGroup(ui, 1, "Profile", "How the studio sees you, in chat, on boards and on files."))
        {
            using (StField(ui, 1, "Name"))
                ui.TextField(_stName).Key(2).MaxWidth(420).FillWidth().Label("Name").OnChange(new Msg(Act.StField));
            using (StField(ui, 2, "Email", "Sign-in and the weekly digest go here."))
                ui.TextField(_stEmail).Key(2).MaxWidth(420).FillWidth().Label("Email").OnChange(new Msg(Act.StField));
            using (StField(ui, 3, "Role"))
                ui.TextField(_stRole).Key(2).MaxWidth(420).FillWidth().Label("Role").OnChange(new Msg(Act.StField));
            using (StField(ui, 4, "Colour", "Your avatar's, and your cursor's in shared files."))
                ui.ColorField(_stColour, new Msg(Act.StField)).Key(2).Width(170).Label("Colour");
        }
    }

    private void StSecurity(Ui<Msg> ui)
    {
        Theme t = ui.Theme;
        using (StGroup(ui, 1, "Password", "Leave both empty to keep the one you have."))
        {
            using (StField(ui, 1, "New password"))
            {
                ui.PasswordField(_stPassword, "At least 12 characters", _stRevealed, new Msg(Act.StReveal)).Key(2)
                    .Label("New password")
                    .MaxWidth(420).FillWidth()
                    .OnChange(new Msg(Act.StField));
            }
            using (StField(ui, 2, "Confirm"))
            {
                ui.PasswordField(_stConfirm, "Type it again").Key(2).Label("Confirm password")
                    .MaxWidth(420).FillWidth()
                    .OnChange(new Msg(Act.StField));
            }
            bool differ = StPasswordsDiffer;
            bool empty = _stPassword.Text.Length == 0 && _stConfirm.Text.Length == 0;
            ColorF dot;
            string status;
            if (differ)
            {
                dot = t.Error;
                status = "The passwords don't match.";
            }
            else if (empty)
            {
                dot = t.Track;
                status = "No new password.";
            }
            else
            {
                dot = t.Success;
                status = "The passwords match.";
            }
            ColorF statusColor = differ ? t.Readable(t.Error) : t.MutedText;
            using (ui.Row().Key(3).Gap(8).AlignItems(Align.Center).Begin())
            {
                ui.Box().Key(1).Role(Role.Decoration).Size(8, 8).Radius(4).Fill(dot);
                ui.Text(status).Key(2).FontSize(Look.Small).TextColor(statusColor);
            }
        }
    }

    private void StPreferences(Ui<Msg> ui)
    {
        using (StGroup(
            ui,
            1,
            "Preferences",
            "Type a number, use Up and Down, or hold a stepper; Enter or leaving the field reads it."))
        {
            using (ui.Row().Key(1).Gap(24).Wrap().Begin())
            {
                using (StField(ui, 1, "Items per page"))
                    ui.NumberField(_stPerPage, new Msg(Act.StField)).Key(2).Width(130).Label("Items per page");
                using (StField(ui, 2, "Text size"))
                    ui.NumberField(_stTextSize, new Msg(Act.StField)).Key(2).Width(130).Label("Text size");
            }
            const string HolidayHint = "Others see you're away from this day. Enter or Alt+Down opens the calendar.";
            using (StField(ui, 2, "Holiday from", HolidayHint))
                ui.DateField(_stHoliday, new Msg(Act.StField)).Key(2).Width(190).Label("Holiday from");
        }
    }

    private void StNotifications(Ui<Msg> ui)
    {
        Theme t = ui.Theme;
        using (StGroup(ui, 1, "Notifications", "What reaches you while you're working."))
        {
            for (int i = 0; i < StNotify.Length; i++)
            {
                using (ui.Row().Key(i + 1)
                    .FillWidth().Gap(16).AlignItems(Align.Center).Padding(new Edges(0, 4, 0, 12))
                    .Border(new Edges(0, 0, 0, 1), t.Border)
                    .Begin())
                {
                    using (ui.Column().Key(1).Grow().Gap(2).Begin())
                    {
                        ui.Text(StNotify[i]).Key(1).Role(Role.Decoration).FontSize(Look.Body);
                        ui.Text(StNotifyText[i]).Key(2).Wrap().FontSize(Look.Caption).TextColor(t.MutedText);
                    }
                    ui.Switch(_stNotify[i], new Msg(Act.StNotify, i)).Key(2).Label(StNotify[i]);
                }
            }
        }
        using (StGroup(ui, 2, "Email digest", "A summary of what you missed."))
        using (ui.Segmented().Key(1).Label("Email digest").AlignSelf(Align.Start).Begin())
        {
            for (int i = 0; i < StDigest.Length; i++)
                ui.Segment(_stDigest == i, new Msg(Act.StDigest, i), StDigest[i]).Key(i + 1);
        }
    }

    private void UpdateSettings(Msg msg)
    {
        switch (msg.Action)
        {
            case Act.StSection:
                _stSection = msg.Id;
                break;
            case Act.StReveal:
                _stRevealed = !_stRevealed;
                break;
            case Act.StNotify:
                _stNotify[msg.Id] = !_stNotify[msg.Id];
                break;
            case Act.StDigest:
                _stDigest = msg.Id;
                break;
            case Act.StField:
                break; // the bar asks StChanged as it renders
            case Act.StDiscard:
                _stName.SetText(_stSavedName);
                _stEmail.SetText(_stSavedEmail);
                _stRole.SetText(_stSavedRole);
                _stPassword.SetText("");
                _stConfirm.SetText("");
                _stPerPage.Set(_stSavedPerPage);
                _stTextSize.Set(_stSavedTextSize);
                _stHoliday.Value = _stSavedHoliday;
                _stColour.Set(_stSavedColour);
                _stSavedNotify.CopyTo(_stNotify, 0);
                _stDigest = _stSavedDigest;
                break;
            case Act.StSave:
                if (StPasswordsDiffer)
                    break;
                bool password = _stPassword.Text.Length > 0;
                _stSavedName = _stName.Text.ToString();
                _stSavedEmail = _stEmail.Text.ToString();
                _stSavedRole = _stRole.Text.ToString();
                _stSavedPerPage = _stPerPage.Value;
                _stSavedTextSize = _stTextSize.Value;
                _stSavedHoliday = _stHoliday.Value;
                _stSavedColour = _stColour.Color;
                _stNotify.CopyTo(_stSavedNotify, 0);
                _stSavedDigest = _stDigest;
                _stPassword.SetText("");
                _stConfirm.SetText("");
                string saved = password ? "Settings saved, and your password changed." : "Settings saved.";
                _toasts.Show(saved, NoticeKind.Success, timeout: 3);
                break;
        }
    }
}
