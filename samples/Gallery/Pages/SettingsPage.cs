// Settings: an account's settings, in sections down the left. Change anything and a bar comes up from the bottom to
// save or discard; it goes when what's on screen is what was saved, so changing a value back takes it away too. The
// passwords must match to save, and the profile colour recolours the avatar as you drag.

using System.Globalization;
using GpuCs;
using GpuCs.Desktop;
using GpuCs.Imaging;
using GpuCs.Text;
using GpuCs.UI;

public sealed partial class SettingsPage : GalleryView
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

    protected override void Render()
    {
        Header(
            "SHOWCASE",
            "Settings",
            "An account's settings. Change anything and a bar comes up to save or discard; change it back and the " +
            "bar goes. The passwords must match to save, and the colour recolours the avatar as you drag.");

        using (Card(Axis.Row).Height(580).FillWidth())
        {
            SectionTabs();
            using (Column().FillHeight().Grow())
            {
                SelectedSection();
                if (HasChanges)
                {
                    SaveBar();
                }
            }
        }
    }

    // The sections down the left, under who you are.
    private void SectionTabs()
    {
        float width = Below(GalleryApp.Wide) ? 196 : 228;
        Outline rightEdge = (new Edges(0, 0, 1, 0), Colors.Border);
        using (Tabs(TabLook.Sidebar, label: "Sections").Width(width).FillHeight().Pad(12).Border(rightEdge))
        {
            Avatar();
            for (int i = 0; i < SectionNames.Length; i++)
            {
                var section = (Section)i;
                Tab(_section == section, SelectSectionCommand(section), SectionNames[i], SectionIcons[i], id: i);
            }
        }
    }

    // The section picked; keyed by it, so one fades out as the next fades in.
    private void SelectedSection()
    {
        using (TabPanel(id: (int)_section, label: SectionNames[(int)_section])
            .FillWidth().Grow().Pad(32, 28).Gap(22).ScrollY().Scrollbars()
            .Transition(Transition.Fade()))
        {
            switch (_section)
            {
                case Section.Profile:
                    Profile();
                    break;
                case Section.Security:
                    Security();
                    break;
                case Section.Preferences:
                    Preferences();
                    break;
                case Section.Notifications:
                    Notifications();
                    break;
            }
        }
    }

    private void SaveBar()
    {
        bool passwordsDiffer = PasswordsDiffer;
        string message = passwordsDiffer ? "The passwords don't match yet." : "You have changes that aren't saved.";
        ColorF dotColor = passwordsDiffer ? Colors.Error : Colors.Warning;
        ColorF messageColor = passwordsDiffer ? Colors.Readable(Colors.Error) : Colors.Text;
        using (ActionBar(label: "Unsaved changes"))
        {
            StatusDot(dotColor);
            Text(message).Grow().FontSize(Look.Small).TextColor(messageColor).Wrap();
            Button(DiscardCommand, "Discard");
            Button(SaveCommand, "Save changes", ButtonKind.Primary).Disabled(passwordsDiffer);
        }
    }

    // ---- The sections ----

    private void Profile()
    {
        using (SettingsGroup("Profile", "How the studio sees you, in chat, on boards and on files."))
        {
            using (LabelledField("Name"))
            {
                TextField(_fullName, label: "Name").MaxWidth(420).FillWidth();
            }

            using (LabelledField("Email", "Sign-in and the weekly digest go here."))
            {
                TextField(_email, label: "Email").MaxWidth(420).FillWidth();
            }

            using (LabelledField("Role"))
            {
                TextField(_jobRole, label: "Role").MaxWidth(420).FillWidth();
            }

            using (LabelledField("Colour", "Your avatar's, and your cursor's in shared files."))
            {
                ColorField(_avatarColour, label: "Colour").Width(170);
            }
        }
    }

    private void Security()
    {
        using (SettingsGroup("Password", "Leave both empty to keep the one you have."))
        {
            using (LabelledField("New password"))
            {
                PasswordField(
                    _newPassword, "At least 12 characters", _passwordShown, TogglePasswordShownCommand,
                    label: "New password")
                    .MaxWidth(420).FillWidth();
            }

            using (LabelledField("Confirm"))
            {
                PasswordField(_confirmPassword, "Type it again", label: "Confirm password")
                    .MaxWidth(420).FillWidth();
            }

            PasswordStatus();
        }
    }

    private void PasswordStatus()
    {
        bool empty = _newPassword.Text.Length == 0 && _confirmPassword.Text.Length == 0;
        (ColorF dotColor, string status) = (PasswordsDiffer, empty) switch
        {
            (true, _) => (Colors.Error, "The passwords don't match."),
            (false, true) => (Colors.Track, "No new password."),
            _ => (Colors.Success, "The passwords match."),
        };
        ColorF statusColor = PasswordsDiffer ? Colors.Readable(Colors.Error) : Colors.MutedText;
        using (Row().Gap(8).ItemsCenter())
        {
            StatusDot(dotColor);
            Text(status).FontSize(Look.Small).TextColor(statusColor);
        }
    }

    private void Preferences()
    {
        const string PreferencesDescription =
            "Type a number, use Up and Down, or hold a stepper; Enter or leaving the field reads it.";
        const string HolidayHint = "Others see you're away from this day. Enter or Alt+Down opens the calendar.";
        using (SettingsGroup("Preferences", PreferencesDescription))
        {
            using (Row().Gap(24).Wrap())
            {
                using (LabelledField("Items per page"))
                {
                    NumberField(_itemsPerPage, label: "Items per page").Width(130);
                }

                using (LabelledField("Text size"))
                {
                    NumberField(_textSize, label: "Text size").Width(130);
                }
            }

            using (LabelledField("Holiday from", HolidayHint))
            {
                DateField(_holidayFrom, label: "Holiday from").Width(190);
            }
        }
    }

    private void Notifications()
    {
        Outline underline = (new Edges(0, 0, 0, 1), Colors.Border);
        using (SettingsGroup("Notifications", "What reaches you while you're working."))
        {
            for (int i = 0; i < NotificationNames.Length; i++)
            {
                using (Row(id: i)
                    .FillWidth().Pad(0, 4, 0, 12).Gap(16).ItemsCenter()
                    .Border(underline))
                {
                    using (Column().Grow().Gap(2))
                    {
                        Text(NotificationNames[i], role: Role.Decoration).FontSize(Look.Body);
                        Text(NotificationDescriptions[i]).FontSize(Look.Caption).TextColor(Colors.MutedText).Wrap();
                    }

                    Switch(_notificationsOn[i], ToggleNotificationCommand(i), label: NotificationNames[i]);
                }
            }
        }

        using (SettingsGroup("Email digest", "A summary of what you missed."))
        {
            using (Segmented(label: "Email digest").SelfStart())
            {
                for (int i = 0; i < DigestFrequencies.Length; i++)
                {
                    Segment(_digestFrequency == i, SetDigestFrequencyCommand(i), DigestFrequencies[i], id: i);
                }
            }
        }
    }

    // ---- Pieces the sections share ----

    // A heading and a line under it, then what the group holds; known by its heading.
    private Element<Command> SettingsGroup(string heading, string description)
    {
        Element<Command> group = Column(id: heading).FillWidth().Gap(14);
        using (Column().Gap(3))
        {
            Text(heading).FontSize(Look.Heading).Bold();
            Text(description).FontSize(Look.Small).TextColor(Colors.MutedText).Wrap().LineHeight(1.4f);
        }

        return group;
    }

    // A label above its control, and a hint under the label; known by its label.
    private Element<Command> LabelledField(string label, string hint = "")
    {
        Element<Command> field = Column(id: label).FillWidth().Gap(6);
        Text(label, role: Role.Decoration).FontSize(Look.Small).Bold();
        if (hint.Length > 0)
        {
            Text(hint).FontSize(Look.Caption).TextColor(Colors.MutedText).Wrap();
        }

        return field;
    }

    // A small coloured dot before a line of status.
    private void StatusDot(ColorF color) =>
        Box(role: Role.Decoration).Size(8).Fill(color).Radius(4);

    // Your initials on your colour, your name and role beside them.
    private void Avatar()
    {
        const float Size = 40;
        ColorF fill = Avatars.ReadableFill(_avatarColour.Color.WithAlpha(1));
        ReadOnlySpan<char> initials = Avatars.Initials(_fullName.Text, _initials);
        ReadOnlySpan<char> name = _fullName.Text.Length > 0 ? _fullName.Text : "No name";
        using (Row().Pad(8, 4, 8, 16).Gap(10).ItemsCenter())
        {
            using (Column(role: Role.Decoration).Size(Size).Center().Fill(fill).Radius(Size / 2))
            {
                Text(initials).FontSize(Size * 0.36f).Bold().TextColor(Avatars.TextColorOn(fill));
            }

            using (Column().Grow().Gap(1))
            {
                Text(name).FontSize(Look.Small).Bold().Ellipsis();
                Text(_jobRole.Text).FontSize(Look.Caption).TextColor(Colors.MutedText).Ellipsis();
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
