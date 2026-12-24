/// <summary>
/// Settings: a panel over the right of the home screen, so what an option changes shows beside it. Up and down pick
/// one, left and right change it, OK takes the next value, Back leaves.
/// </summary>
public sealed partial class LauncherApp
{
    private const string SettingsButton = "settings";
    private const string SystemRow = "System settings";
    private const string HomeRow = "Home screen";
    private const string BackgroundRow = "Background";
    private const string HiddenRow = "Hidden apps";
    private const string DefaultRow = "Default launcher";
    private const string AllowHome = "Open the TV's settings";
    private const string ReturnHome = "Use the TV's own Home again";
    private const string LeaveHome = "Back";
    private const string ResetRow = "Reset launcher";
    private const string CancelReset = "Cancel";
    private const string ConfirmReset = "Reset";
    private const string RecentRow = "Recent apps";
    private const string SceneRow = "Scene";
    private static readonly SpringSpec Glide = new(0.5, 0);
    private const double GlideTime = 0.6;
    private const float PanelWidth = 400;
    private const float RowHeight = 42;

    private SettingsPage? _settings;
    private SettingsPage _inner = SettingsPage.Home; // the page beside the options, shown or last shown
    private bool _onInner;
    private double _turnsUntil; // one page of Settings giving way to another
    private bool _hasHomeButton;
    private string? _leaving; // the app hidden a moment ago, whose tile is fading
    private double _leavesAt = double.PositiveInfinity;

    private enum SettingsPage
    {
        Options,
        Default,
        Home,
        Background,
        Hidden,
        Reset,
        Notices,
    }

    private enum Setting
    {
        Recent,
        TileSize,
        Sort,
        Scene,
        Room,
        RoomMoves,
        Clock,
        Hours,
        Idle,
        Google,
        Clicks,
    }

    // The room's own light, where Settings picks one; null to take the app's.
    private Artwork? RoomLight() => _options.Room switch
    {
        RoomColor.Blue => Light(0x2A62F0, 0x1B2F9A),
        RoomColor.Purple => Light(0x8A3FF2, 0x4A1A8F),
        RoomColor.Teal => Light(0x12B5A6, 0x0E4F6E),
        RoomColor.Red => Light(0xD0203A, 0x7A0C3E),
        RoomColor.Amber => Light(0xE58A0D, 0x8A3B12),
        RoomColor.Grey => Light(0x6B7588, 0x2A3140),
        RoomColor.None when _options.Scene == RoomScene.None => Light(0x000000, 0x000000),
        RoomColor.None => Light(0x8C8C8C, 0x303030),
        _ => null,
    };

    private static Artwork Light(uint color, uint second) =>
        new(null, false, ColorF.FromRgb(color), ColorF.FromRgb(second));

    // Closed, it waits past the edge, empty once it's there.
    private void SettingsPanel()
    {
        bool open = _settings != null && _opened == null;
        using (Column(id: "settings panel", role: Role.Group, label: "Settings")
            .Absolute(ScreenWidth - PanelWidth, 0).Size(PanelWidth, ScreenHeight).Clip()
            .Glass(Theme.Glass.Frosted() with
            {
                Tint = Slate.WithAlpha(0.62f),
                Haze = 0,
                Grain = 0,
                Shadow = default, // it would move under the glass, which would then blur every frame
            })
            .BorderStart(1, White.WithAlpha(0.12f))
            .Translate(open ? 0 : PanelWidth + 2, 0).PaintSpring(Glide).Inert(!open)
            .OnKey(Keys.Escape, BackKeyCommand))
        {
            if (!open && Now >= _glidesUntil)
            {
                return;
            }

            bool turning = Now < _turnsUntil;
            if (turning)
            {
                RenderAt(_turnsUntil);
            }

            using (Pane("options page", shown: !_onInner, away: -PanelWidth, turning))
            {
                if (!_onInner || turning)
                {
                    OptionRows();
                }
            }

            using (Pane("inner page", shown: _onInner, away: PanelWidth, turning))
            {
                if (_onInner || turning)
                {
                    InnerPage();
                }
            }
        }
    }

    // The options and the page opened from them lie side by side, and slide across together.
    private Container Pane(string id, bool shown, float away, bool turning) =>
        Column(id: id).Absolute(0, 0).Size(PanelWidth, ScreenHeight).PadX(20).PadY(24).Gap(3)
            .Translate(shown ? 0 : away, 0).Animate(Glide).Snap(!turning).Inert(!shown);

    private void InnerPage()
    {
        switch (_inner)
        {
            case SettingsPage.Default:
                DefaultLauncher();
                break;
            case SettingsPage.Background:
                BackgroundRows();
                break;
            case SettingsPage.Hidden:
                HiddenApps();
                break;
            case SettingsPage.Reset:
                ResetQuestion();
                break;
            case SettingsPage.Notices:
                NoticesPage();
                break;
            default:
                HomeRows();
                break;
        }
    }

    // A page opened with the panel comes in with it; one opened from another slides across.
    private void ShowPage(SettingsPage page)
    {
        if (_settings != null && _settings != page)
        {
            _turnsUntil = Now + GlideTime;
        }

        _settings = page;
        _onInner = page != SettingsPage.Options;
        if (_onInner)
        {
            _inner = page;
        }
    }

    private void PanelTitle(string title)
    {
        using (Row().Height(48).PadX(14).ItemsCenter().KeepSize())
        {
            Text(title).Title().Bold().TextColor(White);
        }
    }

    private void OptionRows()
    {
        PanelTitle("Settings");
        PlainRow(Glyphs.Television, SystemRow, "", OpenSystemSettingsCommand);
        PlainRow(Glyphs.Bell, NoticesRow, _noticesText, OpenNoticesCommand);
        using (Row().Height(13).PadX(14).ItemsCenter().KeepSize())
        {
            Box().Decorative().Height(1).Grow().Fill(White.WithAlpha(0.14f));
        }

        PlainRow(Glyphs.House, DefaultRow, _hasHomeButton ? "On" : "Off", OpenDefaultCommand);
        PlainRow(Glyphs.Grid, HomeRow, "", OpenHomePageCommand);
        PlainRow(Glyphs.Drop, BackgroundRow, SceneText, OpenBackgroundCommand);
        ChoiceRow(Glyphs.Moon, "Idle screen", IdleText(_options.IdleMinutes), Setting.Idle);
        ChoiceRow(Glyphs.Speaker, "Click sound", ClickText(_options.Clicks), Setting.Clicks);
        PlainRow(Glyphs.EyeOff, HiddenRow, _options.HiddenText, OpenHiddenCommand);
        PlainRow(Glyphs.Reset, ResetRow, "", AskResetCommand);
    }

    private string SceneText => _options.Scene switch
    {
        RoomScene.Processor => "Processor",
        RoomScene.CircuitBoard => "Circuit board",
        RoomScene.Microchip => "Microchip",
        RoomScene.Schematic => "Schematic",
        RoomScene.Wafer => "Silicon wafer",
        RoomScene.None => "None",
        _ => "Lights",
    };

    private void HomeRows()
    {
        PanelTitle(HomeRow);
        ChoiceRow(Glyphs.Recent, RecentRow, _options.ShowsRecent ? "On" : "Off", Setting.Recent);
        PlainRow(Glyphs.Reset, "Clear recent apps", _options.Recent.Count == 0 ? "None" : "", ClearRecentCommand);
        ChoiceRow(Glyphs.Grid, "Tile size", _options.Tiles switch
        {
            TileScale.Small => "Small",
            TileScale.Large => "Large",
            _ => "Normal",
        }, Setting.TileSize);
        ChoiceRow(Glyphs.Sort, "Sort all apps", _options.RecentFirst ? "Recently opened" : "By name", Setting.Sort);
        ChoiceRow(Glyphs.Clock, "Clock", _options.ClockInCorner ? "In the corner" : "Large", Setting.Clock);
        ChoiceRow(Glyphs.Clock, "Clock format", _options.TwelveHours ? "12-hour" : "24-hour", Setting.Hours);
        ChoiceRow(null, "Google button", _options.ShowsGoogle ? "On" : "Off", Setting.Google);
    }

    private void BackgroundRows()
    {
        PanelTitle(BackgroundRow);
        ChoiceRow(Glyphs.Chip, SceneRow, SceneText, Setting.Scene);
        ChoiceRow(Glyphs.Drop, "Colour", _options.Room == RoomColor.Apps ? "App colours" : NameOf(_options.Room),
            Setting.Room);
        if (_options.Scene != RoomScene.None)
        {
            ChoiceRow(Glyphs.Wave, "Movement", _options.RoomMoves ? "On" : "Off", Setting.RoomMoves);
        }
    }

    private static string NameOf(RoomColor room) => room switch
    {
        RoomColor.Blue => "Blue",
        RoomColor.Purple => "Purple",
        RoomColor.Teal => "Teal",
        RoomColor.Red => "Red",
        RoomColor.Amber => "Amber",
        RoomColor.Grey => "Grey",
        _ => "None",
    };

    private static string IdleText(int minutes) => minutes switch
    {
        0 => "Off",
        1 => "After 1 minute",
        2 => "After 2 minutes",
        5 => "After 5 minutes",
        _ => "After 10 minutes",
    };

    private static string ClickText(ClickSound clicks) => clicks switch
    {
        ClickSound.Tv => "TV's own",
        ClickSound.Soft => "Soft",
        ClickSound.Crisp => "Crisp",
        _ => "Off",
    };

    private void ChoiceRow(VectorPath? icon, string name, string value, Setting setting)
    {
        bool focused = FocusIsIn(name);
        using (PanelRow(name, value, focused, ChangeCommand(setting, 1))
            .OnKey(Keys.Left, ChangeCommand(setting, -1)).OnKey(Keys.Right, ChangeCommand(setting, 1))
            .OnKey(Keys.Enter, ChangeCommand(setting, 1)))
        {
            if (icon == null)
            {
                GoogleIcon();
            }
            else
            {
                RowIcon(icon, focused);
            }

            RowText(name, focused);
            Text("‹").Lead().TextColor(Slate).Opacity(focused ? 1 : 0).Decorative().KeepSize();
            Text(value).Lead().TextColor(RowInk(focused).WithAlpha(0.8f)).KeepSize();
            Text("›").Lead().TextColor(Slate).Opacity(focused ? 1 : 0).Decorative().KeepSize();
        }
    }

    private void PlainRow(VectorPath? icon, string name, string value, Command chosen)
    {
        bool focused = FocusIsIn(name);
        using (PanelRow(name, value, focused, chosen))
        {
            if (icon != null)
            {
                RowIcon(icon, focused);
            }

            RowText(name, focused);
            if (value.Length > 0)
            {
                Text(value).Lead().TextColor(RowInk(focused).WithAlpha(0.8f)).PadEnd(13).KeepSize();
            }
        }
    }

    private Container PanelRow(string id, string value, bool focused, Command chosen, string? name = null) =>
        Row(id: id, role: Role.Button, label: $"{name ?? id}{(value.Length > 0 ? ", " : "")}{value}")
            .Height(RowHeight).PadX(14).Gap(12).ItemsCenter().KeepSize()
            .Fill(focused ? White : White.WithAlpha(0)).Radius(10)
            .FocusRing(false).OnClick(chosen).OnFocusChange(ChoiceFocusedCommand);

    private static ColorF RowInk(bool focused) => focused ? Slate : White;

    private void RowIcon(VectorPath icon, bool focused, float strength = 1) =>
        Icon(icon).Decorative().Size(20).TextColor(RowInk(focused).WithAlpha(strength)).KeepSize();

    private void RowText(string text, bool focused, float strength = 1) =>
        Text(text).Heading().TextColor(RowInk(focused).WithAlpha(strength)).Ellipsis().Grow();

    // Android lets nobody but the person turn it on, on a page of the TV's settings no app can open directly.
    private void DefaultLauncher()
    {
        PanelTitle(DefaultRow);
        if (_hasHomeButton)
        {
            Paragraph("what", "The Home button opens this launcher. Press it twice for the apps that are open.");
            PlainRow(Glyphs.Reset, ReturnHome, "", ReturnHomeButtonCommand);
        }
        else
        {
            Paragraph("what", "Make the Home button open this launcher. You turn it on once, in the TV's settings:");
            Paragraph("where", "Device Preferences or System  ›  Accessibility  ›  Launcher Home button");
            Paragraph(
                "warning",
                "Android warns that it can collect what you type. It uses the Home button and no other key.");
            PlainRow(Glyphs.Television, AllowHome, "", OpenSystemSettingsCommand);
        }

        PlainRow(Glyphs.MoveBack, LeaveHome, "", BackCommand);
    }

    private void Paragraph(string id, string text) =>
        Text(text, id: id).Lead().TextColor(White.WithAlpha(0.82f)).Wrap().PadX(14).PadBottom(12).KeepSize();

    private void HiddenApps()
    {
        PanelTitle(HiddenRow);
        Text("Press OK to hide an app or show it again.").Lead().TextColor(White.WithAlpha(0.7f)).PadX(14)
            .PadBottom(8).KeepSize();
        using (Column(id: "apps to hide", label: "Apps").Grow().ScrollY().Gap(3))
        {
            foreach (ShelfApp app in _installed)
            {
                bool focused = FocusIsIn(app.Listed);
                bool hidden = _options.IsHidden(app.Id);
                string state = hidden ? "Hidden" : "Shown";
                using (PanelRow(app.Listed, state, focused, ToggleHiddenCommand(app.Id), app.Name))
                {
                    RowText(app.Name, focused, hidden ? 0.55f : 1);
                    RowIcon(hidden ? Glyphs.EyeOff : Glyphs.Eye, focused, hidden ? 0.55f : 1);
                }
            }
        }
    }

    private void ResetQuestion()
    {
        PanelTitle("Reset launcher?");
        Text("Every option goes back to how it started. Hidden apps are shown again, and your favourites are replaced "
            + "with the first ones.")
            .Lead().TextColor(White.WithAlpha(0.82f)).Wrap().PadX(14).PadBottom(14).KeepSize();
        PlainRow(null, CancelReset, "", BackCommand);
        PlainRow(Glyphs.Reset, ConfirmReset, "", ResetCommand);
    }

    [Command]
    private void OpenSettings()
    {
        Touched();
        ShowPage(SettingsPage.Options);
        _glidesUntil = Now + GlideTime;
        Focus(SystemRow);
    }

    // One step back: from a page of Settings to its options, and from those to the home screen.
    [Command]
    private void Back()
    {
        SettingsPage? left = _settings;
        bool leaves = left == SettingsPage.Options || (left == SettingsPage.Notices && _fromBell);
        if (leaves)
        {
            _settings = null;
            _glidesUntil = Now + GlideTime;
            Focus(SettingsButton);
            return;
        }

        ShowPage(SettingsPage.Options);

        Focus(left switch
        {
            SettingsPage.Default => DefaultRow,
            SettingsPage.Home => HomeRow,
            SettingsPage.Background => BackgroundRow,
            SettingsPage.Hidden => HiddenRow,
            SettingsPage.Reset => ResetRow,
            SettingsPage.Notices => NoticesRow,
            _ => SystemRow,
        });
    }

    [Command]
    private void BackKey()
    {
        Click(ClickKind.Back);
        Back();
    }

    [Command]
    private async void OpenGoogle()
    {
        if (!await _source.OpenAssistant())
        {
            _toasts.Show("Google couldn't be opened.", NoticeKind.Error);
        }
    }

    [Command]
    private async void OpenSystemSettings()
    {
        if (!await _source.OpenSystemSettings())
        {
            _toasts.Show("The TV's settings couldn't be opened.", NoticeKind.Error);
        }
    }

    [Command]
    private void OpenDefault()
    {
        ShowPage(SettingsPage.Default);
        Focus(_hasHomeButton ? ReturnHome : AllowHome);
    }

    [Command]
    private async void ReturnHomeButton()
    {
        if (!await _source.ReturnHomeButton())
        {
            _toasts.Show("The Home button couldn't be given back.", NoticeKind.Error);
            return;
        }

        _hasHomeButton = false;
        Back();
        _toasts.Show("The Home button opens the TV's own Home again.", NoticeKind.Success);
    }

    // It may change while its page shows, whose choices change with it: the focus goes to the new one.
    private void TakeHomeButton(bool has)
    {
        bool changes = has != _hasHomeButton;
        _hasHomeButton = has;
        if (changes && _settings == SettingsPage.Default)
        {
            OpenDefault();
        }
    }

    [Command]
    private void OpenHomePage()
    {
        ShowPage(SettingsPage.Home);
        Focus(RecentRow);
    }

    [Command]
    private void OpenBackground()
    {
        ShowPage(SettingsPage.Background);
        Focus(SceneRow);
    }

    [Command]
    private void ClearRecent()
    {
        _options.ForgetRecent();
        Arrange();
    }

    [Command]
    private void OpenHidden()
    {
        if (_installed.Count > 0)
        {
            ShowPage(SettingsPage.Hidden);
            Focus(_installed[0].Listed);
        }
    }

    [Command]
    private void AskReset()
    {
        ShowPage(SettingsPage.Reset);
        Focus(CancelReset);
    }

    [Command]
    private void ToggleHidden(string id)
    {
        Left();
        _options.ToggleHidden(id);
        if (!_options.IsHidden(id))
        {
            Arrange();
            return;
        }

        // It fades where it is before it goes: one taken out while it shows is drawn over the panel as it fades.
        _leaving = id;
        _leavesAt = Now + 0.25;
    }

    // The tile just hidden has faded, or another is about to: its place closes.
    [Command]
    private void Left()
    {
        _leavesAt = double.PositiveInfinity;
        if (_leaving != null)
        {
            _leaving = null;
            Arrange();
        }
    }

    [Command]
    private void Change(Setting setting, int by)
    {
        switch (setting)
        {
            case Setting.Recent:
                _options.ShowsRecent = !_options.ShowsRecent;
                Arrange();
                break;
            case Setting.Scene:
                _options.StepScene(by);
                ChangeRoom();
                break;
            case Setting.TileSize:
                _options.StepTiles(by);
                Arrange();
                break;
            case Setting.Sort:
                _options.RecentFirst = !_options.RecentFirst;
                Arrange();
                break;
            case Setting.Room:
                _options.StepRoom(by);
                break;
            case Setting.RoomMoves:
                _options.RoomMoves = !_options.RoomMoves;
                break;
            case Setting.Clock:
                _options.ClockInCorner = !_options.ClockInCorner;
                break;
            case Setting.Hours:
                _options.TwelveHours = !_options.TwelveHours;
                break;
            case Setting.Google:
                _options.ShowsGoogle = !_options.ShowsGoogle;
                break;
            case Setting.Idle:
                _options.StepIdle(by);
                break;
            case Setting.Clicks:
                _options.StepClicks(by);
                break;
        }

        Click(ClickKind.Move); // in the sound just picked, if it's that one

        _options.Save();
        Touched();
    }

    [Command]
    private void Reset()
    {
        _options.Reset();
        ChangeRoom();
        _favourites.Reset();
        _favourites.PickFirst(_installed);
        Arrange();
        Touched();
        Back();
        _toasts.Show("The launcher is back to how it started.", NoticeKind.Success);
    }

    // From an app's own menu: the focus goes to the app after it, or the one before the last.
    [Command]
    private void Hide(string id)
    {
        _menuFor = null;
        (int place, int index) = PlaceOf(id);
        if (place < 0)
        {
            return;
        }

        List<ShelfApp> shelf = _shelves[place].Apps;
        ShelfApp app = shelf[index];
        string name = app.Name;
        int beside = index + 1 < shelf.Count ? index + 1 : index - 1;
        _focused = beside >= 0 ? TileId(shelf, shelf[beside]) : "";
        _options.ToggleHidden(app.Id);
        Arrange();
        KeepFocus();
        _toasts.Show($"{name} is hidden. Settings can show it again.");
    }
}
