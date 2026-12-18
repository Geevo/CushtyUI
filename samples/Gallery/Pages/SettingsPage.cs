// Settings: an account's settings, in sections down the left. Change anything and a bar comes up from the bottom to
// save or discard; it goes when what's on screen is what was saved, so changing a value back takes it away too. The
// passwords must match to save, and the profile colour recolours the avatar as you drag. Its words are keys of
// Strings/en.txt, in French too (fr.txt): Preferences picks the language.

using System.Globalization;
using GpuCs;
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

    private const int SectionCount = 4;
    private const int NotificationCount = 4;
    private const int DigestFrequencyCount = 3;
    private static readonly VectorPath[] SectionIcons = [Look.Home, Look.Eye, Look.Sliders, Look.Bubble];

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
        Header(Strings.Showcase, Strings.SettingsTitle, Strings.SettingsIntro);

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
        using (Tabs(TabLook.Sidebar, label: Strings.Sections)
            .Width(width).FillHeight().Pad(12).BorderRight(1, Colors.Border))
        {
            Avatar();
            for (int i = 0; i < SectionCount; i++)
            {
                var section = (Section)i;
                Tab(SectionName(section), _section == section, SelectSectionCommand(section), SectionIcons[i], id: i);
            }
        }
    }

    // The section picked; keyed by it, so one fades out as the next fades in.
    private void SelectedSection()
    {
        using (TabPanel(id: (int)_section, label: SectionName(_section))
            .FillWidth().Grow().PadX(32).PadY(28).Gap(22).ScrollY().Scrollbars()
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
        string message = passwordsDiffer ? Strings.PasswordsDontMatchYet : Strings.ChangesNotSaved;
        ColorF dotColor = passwordsDiffer ? Colors.Error : Colors.Warning;
        ColorF messageColor = passwordsDiffer ? Colors.Readable(Colors.Error) : Colors.Text;
        using (ActionBar(label: Strings.UnsavedChanges))
        {
            StatusDot(dotColor);
            Text(message).Grow().Small().TextColor(messageColor).Wrap();
            Button(Strings.Discard, DiscardCommand);
            Button(Strings.SaveChanges, SaveCommand, ButtonKind.Primary).Disabled(passwordsDiffer);
        }
    }

    // ---- The sections ----

    private void Profile()
    {
        using (SettingsGroup(Strings.Profile, Strings.ProfileHint))
        {
            using (LabelledField(Strings.Name))
            {
                TextField(_fullName, label: Strings.Name).MaxWidth(420).FillWidth();
            }

            using (LabelledField(Strings.Email, Strings.EmailHint))
            {
                TextField(_email, label: Strings.Email).MaxWidth(420).FillWidth();
            }

            using (LabelledField(Strings.Role))
            {
                TextField(_jobRole, label: Strings.Role).MaxWidth(420).FillWidth();
            }

            using (LabelledField(Strings.Colour, Strings.ColourHint))
            {
                ColorField(_avatarColour, label: Strings.Colour).Width(170);
            }
        }
    }

    private void Security()
    {
        using (SettingsGroup(Strings.Password, Strings.PasswordHint))
        {
            using (LabelledField(Strings.NewPassword))
            {
                PasswordField(
                    _newPassword, Strings.PasswordPlaceholder, _passwordShown, TogglePasswordShownCommand,
                    label: Strings.NewPassword)
                    .MaxWidth(420).FillWidth();
            }

            using (LabelledField(Strings.Confirm))
            {
                PasswordField(_confirmPassword, Strings.ConfirmPlaceholder, label: Strings.ConfirmPassword)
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
            (true, _) => (Colors.Error, Strings.PasswordsDontMatch),
            (false, true) => (Colors.Track, Strings.NoNewPassword),
            _ => (Colors.Success, Strings.PasswordsMatch),
        };
        ColorF statusColor = PasswordsDiffer ? Colors.Readable(Colors.Error) : Colors.MutedText;
        using (Row().Gap(8).ItemsCenter())
        {
            StatusDot(dotColor);
            Text(status).Small().TextColor(statusColor);
        }
    }

    private void Preferences()
    {
        using (SettingsGroup(Strings.Preferences, Strings.PreferencesHint))
        {
            using (Row().Gap(24).Wrap())
            {
                using (LabelledField(Strings.ItemsPerPage))
                {
                    NumberField(_itemsPerPage, label: Strings.ItemsPerPage).Width(130);
                }

                using (LabelledField(Strings.TextSize))
                {
                    NumberField(_textSize, label: Strings.TextSize).Width(130);
                }
            }

            using (LabelledField(Strings.HolidayFrom, Strings.HolidayHint))
            {
                DateField(_holidayFrom, label: Strings.HolidayFrom).Width(190);
            }

            // Each language named in itself; the app's words follow the one picked, in every window.
            using (LabelledField(Strings.Language, Strings.LanguageHint))
            {
                ReadOnlySpan<LanguageInfo> languages = Strings.Languages;
                int shown = AppLanguage.Match(Language, languages);
                using (Segmented(label: Strings.Language).SelfStart())
                {
                    for (int i = 0; i < languages.Length; i++)
                    {
                        Segment(languages[i].Name, shown == i, PickLanguageCommand(i), id: i);
                    }
                }
            }
        }
    }

    private void Notifications()
    {
        using (SettingsGroup(Strings.Notifications, Strings.NotificationsHint))
        {
            for (int i = 0; i < NotificationCount; i++)
            {
                using (Row(id: i)
                    .FillWidth().PadTop(4).PadBottom(12).Gap(16).ItemsCenter()
                    .BorderBottom(1, Colors.Border))
                {
                    using (Column().Grow().Gap(2))
                    {
                        Text(NotificationName(i)).Decorative().Body();
                        Text(NotificationDescription(i)).Caption().Muted().Wrap();
                    }

                    Switch(_notificationsOn[i], ToggleNotificationCommand(i), label: NotificationName(i));
                }
            }
        }

        using (SettingsGroup(Strings.EmailDigest, Strings.EmailDigestHint))
        {
            using (Segmented(label: Strings.EmailDigest).SelfStart())
            {
                for (int i = 0; i < DigestFrequencyCount; i++)
                {
                    Segment(DigestFrequency(i), _digestFrequency == i, SetDigestFrequencyCommand(i), id: i);
                }
            }
        }
    }

    // ---- Words that depend on a value, in the language shown ----

    private static string SectionName(Section section) => section switch
    {
        Section.Profile => Strings.Profile,
        Section.Security => Strings.Security,
        Section.Preferences => Strings.Preferences,
        _ => Strings.Notifications,
    };

    private static string NotificationName(int notification) => notification switch
    {
        0 => Strings.Mentions,
        1 => Strings.DirectMessages,
        2 => Strings.Comments,
        _ => Strings.ProductNews,
    };

    private static string NotificationDescription(int notification) => notification switch
    {
        0 => Strings.MentionsHint,
        1 => Strings.DirectMessagesHint,
        2 => Strings.CommentsHint,
        _ => Strings.ProductNewsHint,
    };

    private static string DigestFrequency(int frequency) => frequency switch
    {
        0 => Strings.Never,
        1 => Strings.Daily,
        _ => Strings.Weekly,
    };

    // ---- Pieces the sections share ----

    // A heading and a line under it, then what the group holds; known by its heading.
    private Container SettingsGroup(string heading, string description)
    {
        Container group = Column(id: heading).FillWidth().Gap(14);
        using (Column().Gap(3))
        {
            Text(heading).Heading().Bold();
            Text(description).Small().Muted().Wrap().LineHeight(1.4f);
        }

        return group;
    }

    // A label above its control, and a hint under the label; known by its label.
    private Container LabelledField(string label, string hint = "")
    {
        Container field = Column(id: label).FillWidth().Gap(6);
        Text(label).Decorative().Small().Bold();
        if (hint.Length > 0)
        {
            Text(hint).Caption().Muted().Wrap();
        }

        return field;
    }

    // A small coloured dot before a line of status.
    private void StatusDot(ColorF color) =>
        Box().Decorative().Size(8).Fill(color).Radius(4);

    // Your initials on your colour, your name and role beside them.
    private void Avatar()
    {
        const float Size = 40;
        ReadOnlySpan<char> name = _fullName.Text.Length > 0 ? _fullName.Text : Strings.NoName;
        using (Row().PadX(8).PadTop(4).PadBottom(16).Gap(10).ItemsCenter())
        {
            Avatar(_fullName.Text, _avatarColour.Color, Size).Decorative();

            using (Column().Grow().Gap(1))
            {
                Text(name).Small().Bold().Ellipsis();
                Text(_jobRole.Text).Caption().Muted().Ellipsis();
            }
        }
    }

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
    private void PickLanguage(int language) => Language = Strings.Languages[language].Tag;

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
        string confirmation = passwordChanged ? Strings.SettingsSavedAndPassword : Strings.SettingsSaved;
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
