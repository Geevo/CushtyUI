// Settings: an account's settings, in sections down the left. Change anything and a bar comes up from the bottom to
// save or discard; it goes when what's on screen is what was saved, so changing a value back takes it away too. The
// passwords must match to save, and the profile colour recolours the avatar as you drag.

using System.Globalization;
using GpuCs;
using GpuCs.Desktop;
using GpuCs.Imaging;
using GpuCs.Text;
using GpuCs.UI;
using static Parts;

public sealed partial class SettingsPage
{
    private enum Section
    {
        Profile,
        Security,
        Preferences,
        Notifications,
    }

    private static readonly string[] SectionNames = ["Profile", "Security", "Preferences", "Notifications"];
    private static readonly VectorPath[] SectionIcons = [Look.Home, Look.Eye, Look.Sliders, Look.Bubble];
    private static readonly string[] DigestFrequencies = ["Never", "Daily", "Weekly"];
    private static readonly string[] NotificationNames =
        ["Mentions", "Direct messages", "Comments on your work", "Product news"];
    private static readonly string[] NotificationDescriptions =
    [
        "When someone writes your name.",
        "Every message sent to you alone.",
        "Replies on boards and files you made.",
        "Now and then, what's new in the studio's tools.",
    ];

    private readonly ToastState _toasts;
    private Section _section;
    private readonly TextEditor _fullName = new("Robin Example");
    private readonly TextEditor _email = new("robin@lanternfish.example");
    private readonly TextEditor _jobRole = new("Motion designer");
    private readonly TextEditor _newPassword = new();
    private readonly TextEditor _confirmPassword = new();
    private bool _passwordShown;
    private readonly NumberState _itemsPerPage = new(25, 10, 200, 5);
    private readonly NumberState _textSize = new(14, 10, 24, 0.5, decimals: 1);
    private readonly DateState _holidayFrom = MakeHolidayFrom();
    private readonly ColorState _avatarColour = new(ColorF.FromRgb(0x6366F1));
    private readonly bool[] _notificationsOn = [true, true, false, false];
    private int _digestFrequency = 2;
    private SavedSettings _savedSettings;

    public SettingsPage(ToastState toasts)
    {
        _toasts = toasts;
        _savedSettings = CurrentSettings();
    }

    // ---- What the page shows, top to bottom ----

    public void Render(Ui<Command> ui)
    {
        Header(
            ui,
            "SHOWCASE",
            "Settings",
            "An account's settings. Change anything and a bar comes up to save or discard; change it back and the " +
            "bar goes. The passwords must match to save, and the colour recolours the avatar as you drag.");

        using (ui.Card(Axis.Row, fillWidth: true, height: 580))
        {
            SectionTabs(ui);
            using (ui.Column(grow: true, fillHeight: true))
            {
                SelectedSection(ui);
                if (HasChanges)
                {
                    SaveBar(ui);
                }
            }
        }
    }

    // The sections down the left, under who you are.
    private void SectionTabs(Ui<Command> ui)
    {
        float width = ui.Below(GalleryApp.Wide) ? 196 : 228;
        Outline rightEdge = (new Edges(0, 0, 1, 0), ui.Theme.Border);
        using (ui.Tabs(
            TabLook.Sidebar,
            label: "Sections",
            width: width,
            fillHeight: true,
            padding: 12,
            border: rightEdge))
        {
            Avatar(ui);
            for (int i = 0; i < SectionNames.Length; i++)
            {
                var section = (Section)i;
                ui.Tab(_section == section, SelectSectionCommand(section), SectionNames[i], SectionIcons[i], key: i);
            }
        }
    }

    // The section picked; keyed by it, so one fades out as the next fades in.
    private void SelectedSection(Ui<Command> ui)
    {
        using (ui.TabPanel(
            key: (int)_section,
            label: SectionNames[(int)_section],
            grow: true,
            fillWidth: true,
            scroll: ScrollMode.Vertical,
            scrollbars: true,
            padding: (32, 28),
            gap: 22,
            transition: Transition.Fade()))
        {
            switch (_section)
            {
                case Section.Profile:
                    Profile(ui);
                    break;
                case Section.Security:
                    Security(ui);
                    break;
                case Section.Preferences:
                    Preferences(ui);
                    break;
                case Section.Notifications:
                    Notifications(ui);
                    break;
            }
        }
    }

    private void SaveBar(Ui<Command> ui)
    {
        Theme theme = ui.Theme;
        bool passwordsDiffer = PasswordsDiffer;
        string message = passwordsDiffer ? "The passwords don't match yet." : "You have changes that aren't saved.";
        ColorF dotColor = passwordsDiffer ? theme.Error : theme.Warning;
        ColorF messageColor = passwordsDiffer ? theme.Readable(theme.Error) : theme.Text;
        using (ui.ActionBar(label: "Unsaved changes"))
        {
            StatusDot(ui, dotColor);
            ui.Text(message, grow: true, wrap: true, fontSize: Look.Small, textColor: messageColor);
            ui.Button(DiscardCommand, "Discard");
            ui.Button(SaveCommand, "Save changes", ButtonKind.Primary, disabled: passwordsDiffer);
        }
    }

    // ---- The sections ----

    private void Profile(Ui<Command> ui)
    {
        using (SettingsGroup(ui, "Profile", "How the studio sees you, in chat, on boards and on files."))
        {
            using (LabelledField(ui, "Name"))
            {
                ui.TextField(_fullName, label: "Name", maxWidth: 420, fillWidth: true);
            }

            using (LabelledField(ui, "Email", "Sign-in and the weekly digest go here."))
            {
                ui.TextField(_email, label: "Email", maxWidth: 420, fillWidth: true);
            }

            using (LabelledField(ui, "Role"))
            {
                ui.TextField(_jobRole, label: "Role", maxWidth: 420, fillWidth: true);
            }

            using (LabelledField(ui, "Colour", "Your avatar's, and your cursor's in shared files."))
            {
                ui.ColorField(_avatarColour, label: "Colour", width: 170);
            }
        }
    }

    private void Security(Ui<Command> ui)
    {
        using (SettingsGroup(ui, "Password", "Leave both empty to keep the one you have."))
        {
            using (LabelledField(ui, "New password"))
            {
                ui.PasswordField(
                    _newPassword,
                    "At least 12 characters",
                    _passwordShown,
                    TogglePasswordShownCommand,
                    label: "New password",
                    maxWidth: 420,
                    fillWidth: true);
            }

            using (LabelledField(ui, "Confirm"))
            {
                ui.PasswordField(
                    _confirmPassword,
                    "Type it again",
                    label: "Confirm password",
                    maxWidth: 420,
                    fillWidth: true);
            }

            PasswordStatus(ui);
        }
    }

    private void PasswordStatus(Ui<Command> ui)
    {
        Theme theme = ui.Theme;
        bool empty = _newPassword.Text.Length == 0 && _confirmPassword.Text.Length == 0;
        (ColorF dotColor, string status) = (PasswordsDiffer, empty) switch
        {
            (true, _) => (theme.Error, "The passwords don't match."),
            (false, true) => (theme.Track, "No new password."),
            _ => (theme.Success, "The passwords match."),
        };
        ColorF statusColor = PasswordsDiffer ? theme.Readable(theme.Error) : theme.MutedText;
        using (ui.Row(gap: 8, alignItems: Align.Center))
        {
            StatusDot(ui, dotColor);
            ui.Text(status, fontSize: Look.Small, textColor: statusColor);
        }
    }

    private void Preferences(Ui<Command> ui)
    {
        const string PreferencesDescription =
            "Type a number, use Up and Down, or hold a stepper; Enter or leaving the field reads it.";
        const string HolidayHint = "Others see you're away from this day. Enter or Alt+Down opens the calendar.";
        using (SettingsGroup(ui, "Preferences", PreferencesDescription))
        {
            using (ui.Row(gap: 24, wrap: true))
            {
                using (LabelledField(ui, "Items per page"))
                {
                    ui.NumberField(_itemsPerPage, label: "Items per page", width: 130);
                }

                using (LabelledField(ui, "Text size"))
                {
                    ui.NumberField(_textSize, label: "Text size", width: 130);
                }
            }

            using (LabelledField(ui, "Holiday from", HolidayHint))
            {
                ui.DateField(_holidayFrom, label: "Holiday from", width: 190);
            }
        }
    }

    private void Notifications(Ui<Command> ui)
    {
        Theme theme = ui.Theme;
        Outline underline = (new Edges(0, 0, 0, 1), theme.Border);
        using (SettingsGroup(ui, "Notifications", "What reaches you while you're working."))
        {
            for (int i = 0; i < NotificationNames.Length; i++)
            {
                using (ui.Row(
                    key: i,
                    fillWidth: true,
                    gap: 16,
                    alignItems: Align.Center,
                    padding: new Edges(0, 4, 0, 12),
                    border: underline))
                {
                    using (ui.Column(grow: true, gap: 2))
                    {
                        ui.Text(NotificationNames[i], role: Role.Decoration, fontSize: Look.Body);
                        ui.Text(
                            NotificationDescriptions[i],
                            wrap: true,
                            fontSize: Look.Caption,
                            textColor: theme.MutedText);
                    }

                    ui.Switch(_notificationsOn[i], ToggleNotificationCommand(i), label: NotificationNames[i]);
                }
            }
        }

        using (SettingsGroup(ui, "Email digest", "A summary of what you missed."))
        {
            using (ui.Segmented(label: "Email digest", alignSelf: Align.Start))
            {
                for (int i = 0; i < DigestFrequencies.Length; i++)
                {
                    ui.Segment(_digestFrequency == i, SetDigestFrequencyCommand(i), DigestFrequencies[i], key: i);
                }
            }
        }
    }

    // ---- Pieces the sections share ----

    // A heading and a line under it, then what the group holds; known by its heading.
    private static Element<Command> SettingsGroup(Ui<Command> ui, string heading, string description)
    {
        Element<Command> group = ui.Column(key: heading, fillWidth: true, gap: 14);
        using (ui.Column(gap: 3))
        {
            ui.Text(heading, fontSize: Look.Heading, bold: true);
            ui.Text(description, fontSize: Look.Small, textColor: ui.Theme.MutedText, wrap: true, lineHeight: 1.4f);
        }

        return group;
    }

    // A label above its control, and a hint under the label; known by its label.
    private static Element<Command> LabelledField(Ui<Command> ui, string label, string hint = "")
    {
        Element<Command> field = ui.Column(key: label, fillWidth: true, gap: 6);
        ui.Text(label, fontSize: Look.Small, bold: true, role: Role.Decoration);
        if (hint.Length > 0)
        {
            ui.Text(hint, fontSize: Look.Caption, textColor: ui.Theme.MutedText, wrap: true);
        }

        return field;
    }

    // A small coloured dot before a line of status.
    private static void StatusDot(Ui<Command> ui, ColorF color) =>
        ui.Box(role: Role.Decoration, size: 8, radius: 4, fill: color);

    // Your initials on your colour, your name and role beside them.
    private void Avatar(Ui<Command> ui)
    {
        const float Size = 40;
        ColorF fill = Avatars.ReadableFill(_avatarColour.Color.WithAlpha(1));
        ReadOnlySpan<char> initials = Avatars.Initials(_fullName.Text, _initials);
        ReadOnlySpan<char> name = _fullName.Text.Length > 0 ? _fullName.Text : "No name";
        using (ui.Row(gap: 10, padding: new Edges(8, 4, 8, 16), alignItems: Align.Center))
        {
            using (ui.Column(role: Role.Decoration, size: Size, center: true, radius: Size / 2, fill: fill))
            {
                ui.Text(initials, fontSize: Size * 0.36f, bold: true, textColor: Avatars.TextColorOn(fill));
            }

            using (ui.Column(grow: true, gap: 1))
            {
                ui.Text(name, fontSize: Look.Small, bold: true, ellipsis: true);
                ui.Text(_jobRole.Text, fontSize: Look.Caption, textColor: ui.Theme.MutedText, ellipsis: true);
            }
        }
    }

    private readonly char[] _initials = new char[2];

    // ---- What clicks and edits do ----

    [Command]
    private void SelectSection(Section section) => _section = section;

    [Command]
    private void TogglePasswordShown() => _passwordShown = !_passwordShown;

    [Command]
    private void ToggleNotification(int notification) =>
        _notificationsOn[notification] = !_notificationsOn[notification];

    [Command]
    private void SetDigestFrequency(int frequency) => _digestFrequency = frequency;

    [Command]
    private void Discard()
    {
        _fullName.SetText(_savedSettings.FullName);
        _email.SetText(_savedSettings.Email);
        _jobRole.SetText(_savedSettings.JobRole);
        _newPassword.SetText("");
        _confirmPassword.SetText("");
        _itemsPerPage.Set(_savedSettings.ItemsPerPage);
        _textSize.Set(_savedSettings.TextSize);
        _holidayFrom.Value = _savedSettings.HolidayFrom;
        _avatarColour.Set(_savedSettings.AvatarColour);
        _savedSettings.NotificationsOn.CopyTo(_notificationsOn, 0);
        _digestFrequency = _savedSettings.DigestFrequency;
    }

    [Command]
    private void Save()
    {
        if (PasswordsDiffer)
        {
            return;
        }

        bool passwordChanged = _newPassword.Text.Length > 0;
        _savedSettings = CurrentSettings();
        _newPassword.SetText("");
        _confirmPassword.SetText("");
        string confirmation = passwordChanged ? "Settings saved, and your password changed." : "Settings saved.";
        _toasts.Show(confirmation, NoticeKind.Success, timeout: 3);
    }

    // ---- What was saved, and whether the screen differs from it ----

    private sealed record SavedSettings(
        string FullName,
        string Email,
        string JobRole,
        double ItemsPerPage,
        double TextSize,
        DateOnly HolidayFrom,
        ColorF AvatarColour,
        bool[] NotificationsOn,
        int DigestFrequency);

    private SavedSettings CurrentSettings() => new(
        _fullName.Text.ToString(),
        _email.Text.ToString(),
        _jobRole.Text.ToString(),
        _itemsPerPage.Value,
        _textSize.Value,
        _holidayFrom.Value,
        _avatarColour.Color,
        (bool[])_notificationsOn.Clone(),
        _digestFrequency);

    private bool PasswordsDiffer => !_newPassword.Text.SequenceEqual(_confirmPassword.Text);

    private bool HasChanges =>
        !_fullName.Text.SequenceEqual(_savedSettings.FullName)
        || !_email.Text.SequenceEqual(_savedSettings.Email)
        || !_jobRole.Text.SequenceEqual(_savedSettings.JobRole)
        || _newPassword.Text.Length > 0
        || _confirmPassword.Text.Length > 0
        || _itemsPerPage.Value != _savedSettings.ItemsPerPage
        || _textSize.Value != _savedSettings.TextSize
        || _holidayFrom.Value != _savedSettings.HolidayFrom
        || _avatarColour.Color != _savedSettings.AvatarColour
        || _digestFrequency != _savedSettings.DigestFrequency
        || !_notificationsOn.AsSpan().SequenceEqual(_savedSettings.NotificationsOn);

    private static DateState MakeHolidayFrom()
    {
        DateOnly today = new(2026, 11, 14);
        // Globalization is invariant (no culture data ships): weeks there start on Sunday, so set Monday by hand.
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        culture.DateTimeFormat.FirstDayOfWeek = DayOfWeek.Monday;
        return new DateState(today.AddDays(24), today, today.AddYears(1), culture) { Today = today };
    }
}

// An avatar's colours and letters: white or near-black text, whichever reads, on a fill darkened until one does.
internal static class Avatars
{
    private static readonly ColorF Ink = new(0.07f, 0.07f, 0.09f, 1);

    public static ColorF TextColorOn(ColorF fill) =>
        ColorF.White.Contrast(fill) >= Ink.Contrast(fill) ? ColorF.White : Ink;

    // A colour in the middle, as indigo is, takes neither to 4.5:1, so it darkens until white does.
    public static ColorF ReadableFill(ColorF fill)
    {
        const int MostSteps = 12;
        for (int i = 0; i < MostSteps && TextColorOn(fill).Contrast(fill) < 4.5f; i++)
        {
            fill = fill.Mix(ColorF.Black, 0.06f);
        }

        return fill;
    }

    // The first letters of the first and last words, written into letters.
    public static ReadOnlySpan<char> Initials(ReadOnlySpan<char> name, char[] letters)
    {
        name = name.Trim();
        int count = 0;
        if (name.Length > 0)
        {
            letters[count++] = char.ToUpperInvariant(name[0]);
        }

        int space = name.LastIndexOf(' ');
        if (space >= 0 && space + 1 < name.Length)
        {
            letters[count++] = char.ToUpperInvariant(name[space + 1]);
        }

        return letters.AsSpan(0, count);
    }
}
