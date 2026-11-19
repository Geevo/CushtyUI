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
    private static readonly string[] SettingsSections = ["Profile", "Security", "Preferences", "Notifications"];
    private static readonly VectorPath[] SettingsIcons = [Look.Home, Look.Eye, Look.Sliders, Look.Bubble];
    private static readonly string[] SettingsDigest = ["Never", "Daily", "Weekly"];
    private static readonly string[] SettingsNotify =
        ["Mentions", "Direct messages", "Comments on your work", "Product news"];
    private static readonly string[] SettingsNotifyText =
    [
        "When someone writes your name.",
        "Every message sent to you alone.",
        "Replies on boards and files you made.",
        "Now and then, what's new in the studio's tools.",
    ];

    private int _settingsSection;
    private readonly TextEditor _settingsName = new("Robin Example");
    private readonly TextEditor _settingsEmail = new("robin@lanternfish.example");
    private readonly TextEditor _settingsRole = new("Motion designer");
    private readonly TextEditor _settingsPassword = new();
    private readonly TextEditor _settingsConfirm = new();
    private bool _settingsRevealed;
    private readonly NumberState _settingsPerPage = new(25, 10, 200, 5);
    private readonly NumberState _settingsTextSize = new(14, 10, 24, 0.5, decimals: 1);
    private readonly DateState _settingsHoliday = SettingsMakeDate();
    private readonly ColorState _settingsColour = new(ColorF.FromRgb(0x6366F1));
    private readonly bool[] _settingsNotify = [true, true, false, false];
    private int _settingsDigest = 2;

    // What was saved last: the bar shows while anything on screen differs from it.
    private string _settingsSavedName = "Robin Example";
    private string _settingsSavedEmail = "robin@lanternfish.example";
    private string _settingsSavedRole = "Motion designer";
    private double _settingsSavedPerPage = 25;
    private double _settingsSavedTextSize = 14;
    private DateOnly _settingsSavedHoliday;
    private ColorF _settingsSavedColour = ColorF.FromRgb(0x6366F1);
    private readonly bool[] _settingsSavedNotify = [true, true, false, false];
    private int _settingsSavedDigest = 2;

    private static DateState SettingsMakeDate()
    {
        DateOnly today = new(2026, 11, 14);
        // Globalization is invariant (no culture data ships): weeks there start on Sunday, so set Monday by hand.
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        culture.DateTimeFormat.FirstDayOfWeek = DayOfWeek.Monday;
        return new DateState(today.AddDays(24), today, today.AddYears(1), culture) { Today = today };
    }

    private bool SettingsPasswordsDiffer => !_settingsPassword.Text.SequenceEqual(_settingsConfirm.Text);

    private bool SettingsChanged()
    {
        if (_settingsSavedHoliday == default)
            _settingsSavedHoliday = _settingsHoliday.Value;
        bool profileChanged = !_settingsName.Text.SequenceEqual(_settingsSavedName)
            || !_settingsEmail.Text.SequenceEqual(_settingsSavedEmail)
            || !_settingsRole.Text.SequenceEqual(_settingsSavedRole);
        bool passwordTyped = _settingsPassword.Text.Length > 0 || _settingsConfirm.Text.Length > 0;
        if (profileChanged || passwordTyped)
            return true;
        bool preferencesChanged = _settingsPerPage.Value != _settingsSavedPerPage
            || _settingsTextSize.Value != _settingsSavedTextSize
            || _settingsHoliday.Value != _settingsSavedHoliday;
        if (preferencesChanged)
            return true;
        if (_settingsColour.Color != _settingsSavedColour || _settingsDigest != _settingsSavedDigest)
            return true;
        for (int i = 0; i < _settingsNotify.Length; i++)
        {
            if (_settingsNotify[i] != _settingsSavedNotify[i])
                return true;
        }
        return false;
    }

    private void SettingsPage(Ui<Msg> ui)
    {
        Theme theme = ui.Theme;
        Header(
            ui,
            "SHOWCASE",
            "Settings",
            "An account's settings. Change anything and a bar comes up to save or discard; change it back and the " +
            "bar goes. The passwords must match to save, and the colour recolours the avatar as you drag.");

        bool narrow = ui.Below(Wide);
        ColorF cardShadow = new(0, 0, 0, theme.IsDark ? 0.25f : 0.04f);
        using (ui.Row().Key(2)
            .FillWidth().Height(580)
            .Radius(Look.CardRadius).Fill(theme.Surface).Border(1, theme.Border).Clip().Shadow(0, 1, 2, cardShadow)
            .Begin())
        {
            // The sections.
            using (ui.Column().Key(1).Role(Role.TabList).Label("Sections")
                .Width(narrow ? 196 : 228).FillHeight().Padding(12).Gap(2)
                .Border(new Edges(0, 0, 1, 0), theme.Border)
                .Begin())
            {
                SettingsAvatar(ui, 100, 40);
                for (int i = 0; i < SettingsSections.Length; i++)
                {
                    bool on = i == _settingsSection;
                    float selectedAlpha = theme.IsDark ? 0.20f : 0.12f;
                    ColorF fill = on ? theme.Accent.WithAlpha(selectedAlpha) : ColorF.Transparent;
                    ColorF hoverFill = on ? fill : theme.Hover;
                    ColorF iconColor = on ? theme.AccentText : theme.MutedText;
                    using (ui.Row().Key(i + 1).Role(Role.Tab, on).Label(SettingsSections[i])
                        .Gap(10).Padding(10, 9).AlignItems(Align.Center)
                        .Radius(Look.ControlRadius).Fill(fill).HoverFill(hoverFill).PressedFill(theme.Pressed)
                        .OnClick(new Msg(Act.SettingsSection, i))
                        .Begin())
                    {
                        ui.Icon(SettingsIcons[i]).Key(1).Role(Role.Decoration).Size(16, 16).TextColor(iconColor);
                        ui.Text(SettingsSections[i]).Key(2).Role(Role.Decoration).FontSize(Look.Small + 0.5f).Bold(on);
                    }
                }
            }

            // The section, and the bar that saves it.
            using (ui.Column().Key(2).Grow().FillHeight().Begin())
            {
                string section = SettingsSections[_settingsSection];
                using (ui.Column().Key(_settingsSection + 10).Role(Role.TabPanel).Label(section)
                    .Grow().FillWidth().Scroll().Scrollbars().Padding(new Edges(32, 28, 32, 28)).Gap(22)
                    .Transition(Transition.Fade())
                    .Begin())
                {
                    switch (_settingsSection)
                    {
                        case 0:
                            SettingsProfile(ui);
                            break;
                        case 1:
                            SettingsSecurity(ui);
                            break;
                        case 2:
                            SettingsPreferences(ui);
                            break;
                        default:
                            SettingsNotifications(ui);
                            break;
                    }
                }

                if (SettingsChanged())
                {
                    bool differ = SettingsPasswordsDiffer;
                    using (ui.Row().Key(20).Role(Role.Group).Label("Unsaved changes")
                        .FillWidth().Gap(10).Padding(new Edges(24, 12, 16, 12)).AlignItems(Align.Center)
                        .Fill(theme.RaisedSurface).Border(new Edges(0, 1, 0, 0), theme.Border)
                        .Transition(Transition.Slide(TransitionEdge.Bottom))
                        .Begin())
                    {
                        string message = differ
                            ? "The passwords don't match yet."
                            : "You have changes that aren't saved.";
                        ColorF messageColor = differ ? theme.Readable(theme.Error) : theme.Text;
                        ui.Box().Key(1).Role(Role.Decoration).Size(8, 8).Radius(4)
                            .Fill(differ ? theme.Error : theme.Warning);
                        ui.Text(message).Key(2).Grow().Wrap().FontSize(Look.Small).TextColor(messageColor);
                        ui.Button(new Msg(Act.SettingsDiscard), "Discard").Key(3);
                        ui.Button(new Msg(Act.SettingsSave), "Save changes", ButtonKind.Primary).Key(4)
                            .Disabled(differ);
                    }
                }
            }
        }
    }

    private void SettingsAvatar(Ui<Msg> ui, int key, float size)
    {
        Theme theme = ui.Theme;
        ColorF fill = SettingsReadableFill(_settingsColour.Color.WithAlpha(1));
        using (ui.Row().Key(key).Gap(10).Padding(new Edges(8, 4, 8, 16)).AlignItems(Align.Center).Begin())
        {
            using (ui.Box().Key(1).Role(Role.Decoration).Size(size, size).Center().Radius(size / 2).Fill(fill).Begin())
                ui.Text(SettingsInitials()).Key(1).FontSize(size * 0.36f).Bold().TextColor(SettingsOn(fill));
            using (ui.Column().Key(2).Grow().Gap(1).Begin())
            {
                ReadOnlySpan<char> name = _settingsName.Text.Length > 0 ? _settingsName.Text : "No name";
                ui.Text(name).Key(1).FontSize(Look.Small).Bold().Ellipsis();
                ui.Text(_settingsRole.Text).Key(2).FontSize(Look.Caption).TextColor(theme.MutedText).Ellipsis();
            }
        }
    }

    private static readonly ColorF SettingsInk = new(0.07f, 0.07f, 0.09f, 1);

    // White or near-black, whichever reads on the colour.
    private static ColorF SettingsOn(ColorF fill) =>
        ColorF.White.Contrast(fill) >= SettingsInk.Contrast(fill) ? ColorF.White : SettingsInk;

    // A colour in the middle, as indigo is, takes neither to 4.5:1, so it darkens until white does.
    private static ColorF SettingsReadableFill(ColorF fill)
    {
        for (int i = 0; i < 12 && SettingsOn(fill).Contrast(fill) < 4.5f; i++)
            fill = fill.Mix(ColorF.Black, 0.06f);
        return fill;
    }

    private readonly char[] _settingsInitials = new char[2];

    private ReadOnlySpan<char> SettingsInitials()
    {
        ReadOnlySpan<char> name = _settingsName.Text.Trim();
        int count = 0;
        if (name.Length > 0)
            _settingsInitials[count++] = char.ToUpperInvariant(name[0]);
        int space = name.LastIndexOf(' ');
        if (space >= 0 && space + 1 < name.Length)
            _settingsInitials[count++] = char.ToUpperInvariant(name[space + 1]);
        return _settingsInitials.AsSpan(0, count);
    }

    private static ChildScope<Msg> SettingsGroup(Ui<Msg> ui, int key, string title, string text)
    {
        Theme theme = ui.Theme;
        ChildScope<Msg> group = ui.Column().Key(key).FillWidth().Gap(14).Begin();
        using (ui.Column().Key(100).Gap(3).Begin())
        {
            ui.Text(title).Key(1).FontSize(Look.Heading).Bold();
            ui.Text(text).Key(2).FontSize(Look.Small).TextColor(theme.MutedText).Wrap().LineHeight(1.4f);
        }
        return group;
    }

    // A label above its control and a hint under it.
    private static ChildScope<Msg> SettingsField(Ui<Msg> ui, int key, string label, string hint = "")
    {
        Theme theme = ui.Theme;
        ChildScope<Msg> field = ui.Column().Key(key).FillWidth().Gap(6).Begin();
        ui.Text(label).Key(100).FontSize(Look.Small).Bold().Role(Role.Decoration);
        if (hint.Length > 0)
            ui.Text(hint).Key(101).FontSize(Look.Caption).TextColor(theme.MutedText).Wrap();
        return field;
    }

    private void SettingsProfile(Ui<Msg> ui)
    {
        using (SettingsGroup(ui, 1, "Profile", "How the studio sees you, in chat, on boards and on files."))
        {
            using (SettingsField(ui, 1, "Name"))
                ui.TextField(_settingsName).Key(2).MaxWidth(420).FillWidth().Label("Name")
                    .OnChange(new Msg(Act.SettingsField));
            using (SettingsField(ui, 2, "Email", "Sign-in and the weekly digest go here."))
                ui.TextField(_settingsEmail).Key(2).MaxWidth(420).FillWidth().Label("Email")
                    .OnChange(new Msg(Act.SettingsField));
            using (SettingsField(ui, 3, "Role"))
                ui.TextField(_settingsRole).Key(2).MaxWidth(420).FillWidth().Label("Role")
                    .OnChange(new Msg(Act.SettingsField));
            using (SettingsField(ui, 4, "Colour", "Your avatar's, and your cursor's in shared files."))
                ui.ColorField(_settingsColour, new Msg(Act.SettingsField)).Key(2).Width(170).Label("Colour");
        }
    }

    private void SettingsSecurity(Ui<Msg> ui)
    {
        Theme theme = ui.Theme;
        using (SettingsGroup(ui, 1, "Password", "Leave both empty to keep the one you have."))
        {
            using (SettingsField(ui, 1, "New password"))
            {
                var reveal = new Msg(Act.SettingsReveal);
                ui.PasswordField(_settingsPassword, "At least 12 characters", _settingsRevealed, reveal).Key(2)
                    .Label("New password")
                    .MaxWidth(420).FillWidth()
                    .OnChange(new Msg(Act.SettingsField));
            }
            using (SettingsField(ui, 2, "Confirm"))
            {
                ui.PasswordField(_settingsConfirm, "Type it again").Key(2).Label("Confirm password")
                    .MaxWidth(420).FillWidth()
                    .OnChange(new Msg(Act.SettingsField));
            }
            bool differ = SettingsPasswordsDiffer;
            bool empty = _settingsPassword.Text.Length == 0 && _settingsConfirm.Text.Length == 0;
            ColorF dot;
            string status;
            if (differ)
            {
                dot = theme.Error;
                status = "The passwords don't match.";
            }
            else if (empty)
            {
                dot = theme.Track;
                status = "No new password.";
            }
            else
            {
                dot = theme.Success;
                status = "The passwords match.";
            }
            ColorF statusColor = differ ? theme.Readable(theme.Error) : theme.MutedText;
            using (ui.Row().Key(3).Gap(8).AlignItems(Align.Center).Begin())
            {
                ui.Box().Key(1).Role(Role.Decoration).Size(8, 8).Radius(4).Fill(dot);
                ui.Text(status).Key(2).FontSize(Look.Small).TextColor(statusColor);
            }
        }
    }

    private void SettingsPreferences(Ui<Msg> ui)
    {
        using (SettingsGroup(
            ui,
            1,
            "Preferences",
            "Type a number, use Up and Down, or hold a stepper; Enter or leaving the field reads it."))
        {
            using (ui.Row().Key(1).Gap(24).Wrap().Begin())
            {
                using (SettingsField(ui, 1, "Items per page"))
                    ui.NumberField(_settingsPerPage, new Msg(Act.SettingsField)).Key(2).Width(130)
                        .Label("Items per page");
                using (SettingsField(ui, 2, "Text size"))
                    ui.NumberField(_settingsTextSize, new Msg(Act.SettingsField)).Key(2).Width(130).Label("Text size");
            }
            const string HolidayHint = "Others see you're away from this day. Enter or Alt+Down opens the calendar.";
            using (SettingsField(ui, 2, "Holiday from", HolidayHint))
                ui.DateField(_settingsHoliday, new Msg(Act.SettingsField)).Key(2).Width(190).Label("Holiday from");
        }
    }

    private void SettingsNotifications(Ui<Msg> ui)
    {
        Theme theme = ui.Theme;
        using (SettingsGroup(ui, 1, "Notifications", "What reaches you while you're working."))
        {
            for (int i = 0; i < SettingsNotify.Length; i++)
            {
                using (ui.Row().Key(i + 1)
                    .FillWidth().Gap(16).AlignItems(Align.Center).Padding(new Edges(0, 4, 0, 12))
                    .Border(new Edges(0, 0, 0, 1), theme.Border)
                    .Begin())
                {
                    using (ui.Column().Key(1).Grow().Gap(2).Begin())
                    {
                        ui.Text(SettingsNotify[i]).Key(1).Role(Role.Decoration).FontSize(Look.Body);
                        ui.Text(SettingsNotifyText[i]).Key(2).Wrap().FontSize(Look.Caption).TextColor(theme.MutedText);
                    }
                    ui.Switch(_settingsNotify[i], new Msg(Act.SettingsNotify, i)).Key(2).Label(SettingsNotify[i]);
                }
            }
        }
        using (SettingsGroup(ui, 2, "Email digest", "A summary of what you missed."))
        using (ui.Segmented().Key(1).Label("Email digest").AlignSelf(Align.Start).Begin())
        {
            for (int i = 0; i < SettingsDigest.Length; i++)
                ui.Segment(_settingsDigest == i, new Msg(Act.SettingsDigest, i), SettingsDigest[i]).Key(i + 1);
        }
    }

    private void UpdateSettings(Msg msg)
    {
        switch (msg.Action)
        {
            case Act.SettingsSection:
                _settingsSection = msg.Id;
                break;
            case Act.SettingsReveal:
                _settingsRevealed = !_settingsRevealed;
                break;
            case Act.SettingsNotify:
                _settingsNotify[msg.Id] = !_settingsNotify[msg.Id];
                break;
            case Act.SettingsDigest:
                _settingsDigest = msg.Id;
                break;
            case Act.SettingsField:
                break; // the bar asks SettingsChanged as it renders
            case Act.SettingsDiscard:
                _settingsName.SetText(_settingsSavedName);
                _settingsEmail.SetText(_settingsSavedEmail);
                _settingsRole.SetText(_settingsSavedRole);
                _settingsPassword.SetText("");
                _settingsConfirm.SetText("");
                _settingsPerPage.Set(_settingsSavedPerPage);
                _settingsTextSize.Set(_settingsSavedTextSize);
                _settingsHoliday.Value = _settingsSavedHoliday;
                _settingsColour.Set(_settingsSavedColour);
                _settingsSavedNotify.CopyTo(_settingsNotify, 0);
                _settingsDigest = _settingsSavedDigest;
                break;
            case Act.SettingsSave:
                if (SettingsPasswordsDiffer)
                    break;
                bool password = _settingsPassword.Text.Length > 0;
                _settingsSavedName = _settingsName.Text.ToString();
                _settingsSavedEmail = _settingsEmail.Text.ToString();
                _settingsSavedRole = _settingsRole.Text.ToString();
                _settingsSavedPerPage = _settingsPerPage.Value;
                _settingsSavedTextSize = _settingsTextSize.Value;
                _settingsSavedHoliday = _settingsHoliday.Value;
                _settingsSavedColour = _settingsColour.Color;
                _settingsNotify.CopyTo(_settingsSavedNotify, 0);
                _settingsSavedDigest = _settingsDigest;
                _settingsPassword.SetText("");
                _settingsConfirm.SetText("");
                string saved = password ? "Settings saved, and your password changed." : "Settings saved.";
                _toasts.Show(saved, NoticeKind.Success, timeout: 3);
                break;
        }
    }
}
