/// <summary>
/// The home screen: a clock, the focused app's name, and tiles over a room lit in that app's colours. Drawn for a TV
/// at 960 by 540, which a 1080p or 4K screen doubles or quadruples.
/// </summary>
public sealed partial class LauncherApp : App
{
    private const float ScreenWidth = 960;
    private const float ScreenHeight = 540;
    private const float SideMargin = 48;
    private const float TileGap = 16;
    private const float RingWidth = 2.5f; // round the selected tile, and the dark line inside it
    private const float LargeHeroHeight = 252, LowHeroHeight = 184; // low with the clock in the corner
    private const float ShelfTitle = 29;   // a shelf's name and the gap under it
    private const float ShelfGap = 22;
    private const float PageEnd = 28;      // under the last row
    private const float RowRest = 330;     // how far down the screen a focused row rests
    private const double HoldTime = 0.45;  // OK held this long asks for the app's menu
    private const string GoogleButton = "google";
    private const string SearchButton = "search";
    private const float ButtonSize = 42;
    private const float StatusSize = 30; // the network and VPN icons stand closer than the buttons
    private const double OpeningTime = 0.3; // the tile grows this long before the app is asked for

    // A TV banner's shape, 16 by 9: five fill a row, or four large ones.
    private static readonly TileSize SmallTile = new(130.5f, 73.5f);
    private static readonly TileSize NormalTile = new(160, 90), LargeTile = new(204, 115);

    // Slower than the tiles, and with no bounce: the page glides, and a held arrow key keeps it moving.
    private static readonly SpringSpec PageSpring = new(0.55, 0);

    private static readonly SpringSpec TileSpring = new(0.42, 0.28);

    private readonly AppSource _source;
    private readonly Favourites _favourites;
    private readonly Options _options;
    private readonly ToastState _toasts = new();
    private readonly List<ShelfApp> _installed = [];       // every app there is, by name
    private readonly List<ShelfApp> _top = [], _rest = []; // the favourites in their order, then the others not hidden
    private readonly List<ShelfApp> _recent = [];          // the last opened, which are on a shelf below as well
    private readonly List<(string Title, List<ShelfApp> Apps)> _shelves = []; // those shown, down the page
    private string? _steppedTo; // the tile Up or Down last went to
    private int _steppedIn; // and the column they keep to
    private readonly HashSet<string> _drawn = [];          // the apps whose artwork has been read
    private bool _reading;
    private string _focused = "";
    private string? _opened;
    private string _openedFrom = ""; // the tile it grew from
    private double _openedAt;
    private string? _menuFor;
    private string? _pressed;   // the app OK is held down on
    private double _heldAt;     // when that becomes a hold
    private int _lean;          // which way the focus came from, -1, 0 or 1: the tile leans, then rights itself
    private double _leanUntil;
    private double _glidesUntil; // the settings panel, on its way in or out
    private string? _moving;    // the favourite picked up, and the order there was before
    private readonly List<string> _before = [];

    public LauncherApp(AppSource source)
    {
        _source = source;
        _favourites = new Favourites(FileIn(source.Folder, "favourites.txt"));
        _options = new Options(FileIn(source.Folder, "options.txt"));
        _room = NewRoom(_options.Scene);
        Theme = Theme.Dark with { DisplaySize = 104, TitleSize = 34, FocusRing = White };
    }

    private static ColorF White => ColorF.FromRgb(0xFFFFFF);
    private static ColorF Black => ColorF.FromRgb(0x000000);

    private static ColorF Slate => ColorF.FromRgb(0x16181D);

    private readonly record struct TileSize(float Width, float Height);

    private float HeroHeight => _options.ClockInCorner ? LowHeroHeight : LargeHeroHeight;

    private TileSize Tiles => _options.Tiles switch
    {
        TileScale.Small => SmallTile,
        TileScale.Large => LargeTile,
        _ => NormalTile,
    };

    private const float FocusedScale = 1.13f, LiftedScale = 1.24f;
    private const float Raised = 3; // how far a tile rises with the focus
    private const float Aside = 7, AsideOfArrows = 22; // how far it pushes the ones beside it
    private const float ArrowSize = 26;

    private int Columns => _options.Tiles switch
    {
        TileScale.Small => 6,
        TileScale.Large => 4,
        _ => 5,
    };

    private int Rows(int apps) => (apps + Columns - 1) / Columns;

    private bool OnHome => _opened == null && _idleSince == null && !_searching && _settings == null;

    private bool OnButtons =>
        FocusIsIn(BellButton) || FocusIsIn(GoogleButton) || FocusIsIn(SearchButton) || FocusIsIn(SettingsButton);

    private static string? FileIn(string? folder, string name) => folder == null ? null : Path.Combine(folder, name);

    // Whose name and colours the screen has.
    private ShelfApp? Shown()
    {
        if (_idleSince != null)
        {
            return IdleApp();
        }

        ShelfApp? shown = Find(_opened ?? _focused);
        return _searching && _opened == null ? _foundShown ?? shown : shown;
    }

    // By the app's own id or its tile's.
    private ShelfApp? Find(string? id) =>
        _top.Find(app => app.Id == id) ?? _rest.Find(app => app.Id == id) ?? _recent.Find(app => app.Recent == id);

    protected override void Started(UiContext ui)
    {
        Touched();
        Read();
    }

    public override void OnWindowChanged(UiContext ui, WindowChanges changes)
    {
        if (changes.HasFlag(WindowChanges.Active) && Window.IsActive)
        {
            Wake();
            Returned();
        }
    }

    protected override void Render()
    {
        ShelfApp? shown = Shown();
        At(_lookAt, LookCommand);
        At(_leavesAt, LeftCommand);
        if (_opened == null && _idleSince == null)
        {
            At(_idleAt, IdleCommand);
        }

        using (Content("Launcher").Clip().OnKey(_anyKey, AnyKeyCommand)
            .OnKey(Keys.Escape, _hasHomeButton ? ToTopCommand : null))
        {
            Room(RoomLight() ?? shown?.Art ?? Artwork.None);
            Home(shown);
            if (_searching && _opened == null)
            {
                SearchPage();
            }

            SettingsPanel();

            if (_opened != null && shown != null)
            {
                OpenedApp(shown);
            }

            if (_idleSince is { } since)
            {
                IdleScreen(since);
            }

            // Beside the settings panel, not over its rows; and out of the arrows' way, with nothing to answer.
            Toasts(_toasts, ToastCommand).Translate(_settings == null ? 0 : -PanelWidth, 0).Inert(true);
        }
    }

    private void Home(ShelfApp? shown)
    {
        bool seen = OnHome || _settings != null || (_opened != null && !_searching); // the glass shows it
        using (Column(id: "home").Absolute(0, 0).Size(ScreenWidth, ScreenHeight).ScrollsItself()
            .Inert(!OnHome).Opacity(seen ? 1 : 0).Animate(_opened == null ? SpringSpec.Smooth : SpringSpec.Snappy))
        using (Column(id: "page").Absolute(0, 0).Width(ScreenWidth)
            .Translate(0, -ScrolledTo(_focused)).Animate(PageSpring))
        {
            Hero(shown);
            if (_top.Count + _rest.Count > 0)
            {
                foreach ((string title, List<ShelfApp> apps) in _shelves)
                {
                    Shelf(title, apps);
                }
            }
        }
    }

    private void Hero(ShelfApp? shown)
    {
        DateTime now = DateTime.Now;
        RenderAt(Now + 60 - now.Second);
        bool corner = _options.ClockInCorner;
        using (Row().Height(HeroHeight).PadX(SideMargin).PadBottom(26).ItemsEnd().KeepSize())
        {
            if (!corner)
            {
                using (Column().Grow())
                {
                    ClockTime(now, Theme.DisplaySize);
                    Text($"{Greeting(now.Hour)}  ·  {now:dddd d MMMM}").Lead().TextColor(White.WithAlpha(0.82f));
                }
            }

            if (shown != null)
            {
                using (Column(id: "shown").AlignItems(corner ? Align.Start : Align.End).Gap(2)
                    .Animate(SpringSpec.Smooth))
                {
                    Text(shown.Name).Title().Bold();
                    Text(_moving == null ? shown.Kind : "Arrows move it  ·  OK puts it down").Lead()
                        .TextColor(White.WithAlpha(0.82f));
                }
            }

            using (Row(id: "buttons").Absolute(0, 30).Width(ScreenWidth - (2 * SideMargin)).Gap(12).JustifyEnd())
            {
                if (corner)
                {
                    CornerClock(now);
                }

                Network();
                if (ShowsBell)
                {
                    HomeButton(BellButton, Glyphs.Bell, _unreadText, 98, OpenBellCommand);
                }

                if (_options.ShowsGoogle)
                {
                    HomeButton(GoogleButton, null, "Google", 110, OpenGoogleCommand);
                }

                HomeButton(SearchButton, Glyphs.Search, "Search", 108, OpenSearchCommand);
                HomeButton(SettingsButton, Glyphs.Gear, "Settings", 118, OpenSettingsCommand);
            }
        }
    }

    private void CornerClock(DateTime now)
    {
        using (Row(id: "corner clock").Height(ButtonSize).ItemsCenter().KeepSize().Animate(TileSpring))
        {
            Text(_options.TwelveHours ? Format($"{now:h:mm tt}") : Format($"{now:HH:mm}")).Heading().KeepSize();
        }
    }

    // Wi-Fi, LAN or neither, beside the buttons; amber when it doesn't reach the internet. A VPN has its own beside it.
    private void Network()
    {
        if (_network is not { } network)
        {
            return;
        }

        (VectorPath icon, string name) = network.Link switch
        {
            NetworkLink.Wifi => (Glyphs.Wifi, network.HasInternet ? "Wi-Fi" : "Wi-Fi, no internet"),
            NetworkLink.Lan => (Glyphs.Lan, network.HasInternet ? "LAN" : "LAN, no internet"),
            NetworkLink.Other => (Glyphs.Lan, network.HasInternet ? "Connected" : "No internet"),
            _ => (Glyphs.NoNetwork, "No network"),
        };
        if (network.HasVpn)
        {
            Status("vpn", Glyphs.Vpn, "VPN connected", White);
        }

        Status("network", icon, name, network.HasInternet ? White : Colors.Warning);
    }

    private void Status(string id, VectorPath icon, string name, ColorF color)
    {
        using (Row(id: id, role: Role.Image, label: name).Size(StatusSize, ButtonSize).Center().KeepSize()
            .Animate(TileSpring))
        {
            Icon(icon).Decorative().Size(22).TextColor(color);
        }
    }

    // The Assistant's dots, which keep their colours whatever they're on.
    private void GoogleIcon()
    {
        using (Row().Decorative().Size(20).KeepSize())
        {
            Icon(Glyphs.GoogleRed).Decorative().Absolute(0, 0).Size(20).TextColor(ColorF.FromRgb(0xEA4335));
            Icon(Glyphs.GoogleBlue).Decorative().Absolute(0, 0).Size(20).TextColor(ColorF.FromRgb(0x4285F4));
            Icon(Glyphs.GoogleYellow).Decorative().Absolute(0, 0).Size(20).TextColor(ColorF.FromRgb(0xFBBC05));
            Icon(Glyphs.GoogleGreen).Decorative().Absolute(0, 0).Size(20).TextColor(ColorF.FromRgb(0x34A853));
        }
    }

    private string FirstButton
    {
        get
        {
            if (ShowsBell)
            {
                return BellButton;
            }

            return _options.ShowsGoogle ? GoogleButton : SearchButton;
        }
    }

    // An icon in a circle, which opens out to its name as the focus comes; with none given, the Assistant's.
    private void HomeButton(string id, VectorPath? icon, string name, float openWidth, Command pressed)
    {
        // The settings glide in over their own button, which holds still: glass blurs once over what doesn't move.
        bool focused = FocusIsIn(id) || (_settings != null && id == SettingsButton);
        // Nothing is to the left of the first, and Left would otherwise go down to a tile.
        bool isFirst = id == FirstButton;
        using (Row(id: id, role: Role.Button, label: name)
            .Size(focused ? openWidth : ButtonSize, ButtonSize).PadStart(11).Gap(9).ItemsCenter().KeepSize()
            .Clip().ScrollsItself().Radius(ButtonSize / 2).Fill(focused ? White : White.WithAlpha(0.12f))
            .Animate(TileSpring)
            .FocusRing(false).OnClick(pressed).OnKey(Keys.Left, isFirst ? StayCommand : null)
            .OnKey(Keys.Down, StepCommand(id, 1))
            .OnFocusChange(ChoiceFocusedCommand))
        {
            ColorF ink = focused ? Slate : White;
            if (icon == null)
            {
                GoogleIcon();
            }
            else
            {
                Icon(icon).Decorative().Size(20).TextColor(ink).KeepSize();
            }

            Text(name).Lead().Bold().TextColor(ink).Opacity(focused ? 1 : 0).KeepSize();
        }
    }

    // 14:05, or 2:05 with a small PM beside it.
    private void ClockTime(DateTime now, float size)
    {
        using (Row().ItemsBaseline().Gap(10))
        {
            Text(_options.TwelveHours ? Format($"{now:h:mm}") : Format($"{now:HH:mm}"))
                .Display().FontSize(size).Font(LauncherFonts.Light).LetterSpacing(-size / 36).LineHeight(1)
                .TextColor(White.WithAlpha(0.95f)).KeepSize();
            if (_options.TwelveHours)
            {
                Text(now.Hour < 12 ? "AM" : "PM").Title().Font(LauncherFonts.Light)
                    .TextColor(White.WithAlpha(0.82f)).KeepSize();
            }
        }
    }

    private static string Greeting(int hour) => hour switch
    {
        < 5 => "Good night",
        < 12 => "Good morning",
        < 18 => "Good afternoon",
        _ => "Good evening",
    };

    private void Shelf(string title, List<ShelfApp> apps)
    {
        using (Column(id: title).PadX(SideMargin).PadBottom(ShelfGap).Gap(10).KeepSize())
        {
            Text(title).Bold().TextColor(White.WithAlpha(0.9f));
            if (apps.Count == 0)
            {
                using (Row().Height(Tiles.Height).ItemsCenter())
                {
                    Text("Hold OK on an app to keep it here.").Lead().TextColor(White.WithAlpha(0.7f));
                }

                return;
            }

            // One row that wraps, not a row for each line: a tile that changes lines stays itself, and glides there.
            using (Row(id: "tiles").Wrap().Gap(TileGap))
            {
                for (int index = 0; index < apps.Count; index++)
                {
                    Tile(apps, index);
                }
            }
        }
    }

    private void Tile(List<ShelfApp> shelf, int index)
    {
        ShelfApp app = shelf[index];
        string id = TileId(shelf, app);
        if (_opened == app.Id && _openedFrom == id)
        {
            Box(id: id).Size(Tiles.Width, Tiles.Height);
            return;
        }

        bool onTiles = OnHome && !OnButtons;
        bool focused = _focused == id && onTiles;
        int focusedIndex = shelf.FindIndex(other => TileId(shelf, other) == _focused);
        bool sameRow = focusedIndex >= 0 && focusedIndex / Columns == index / Columns;
        // Still parted under the glass of an app opening, which is blurred once.
        bool parts = onTiles || (_opened != null && _openedFrom == _focused);
        float apart = _moving == null ? Aside : AsideOfArrows;
        float aside = sameRow && parts ? Math.Sign(index - focusedIndex) * apart : 0;
        bool leaning = focused && Now < _leanUntil;
        if (leaning)
        {
            RenderAt(_leanUntil);
        }

        if (_pressed == id && !app.IsComing)
        {
            At(_heldAt, MenuCommand(id));
        }

        bool inMenu = _menuFor == id;
        bool onFirstRow = index < Columns && shelf == _shelves.Find(each => each.Apps.Count > 0).Apps;

        // The menu hangs from the tile's place, not from the tile: that grows, and what's in it with it.
        // Both are on one spring, so the name stays with its tile as Settings changes the size.
        using (Column(id: shelf == _recent ? app.RecentPlace : app.Place).Size(Tiles.Width, Tiles.Height)
            .Opacity(_leaving == app.Id ? 0 : 1).Animate(TileSpring)
            .OnKey(Keys.Up, inMenu || onFirstRow ? null : StepCommand(id, -1))
            .OnKey(Keys.Down, inMenu ? null : StepCommand(id, 1)))
        {
            TileFace(app, id, Tiles, focused, aside, leaning ? _lean * 3 : 0);
            if (_moving == id)
            {
                float outside = Tiles.Width * (LiftedScale - 1) / 2;
                MoveArrow(Glyphs.MoveBack, "move back", -outside, index > 0);
                MoveArrow(Glyphs.MoveOn, "move on", Tiles.Width + outside, index < shelf.Count - 1);
            }

            if (inMenu)
            {
                AppMenu(shelf, index);
            }
        }
    }

    // id: the tile's own, for an app on its shelf and among a search's results.
    private void TileFace(ShelfApp app, string id, TileSize size, bool focused, float aside, float lean)
    {
        // A banner covers its tile, and painting under it too costs a TV box's GPU its frame rate.
        bool covered = app.Art is { IsBanner: true };
        bool lifted = _moving == id;
        float grown = lifted ? LiftedScale : FocusedScale;
        ColorF color = covered ? default : app.Color.Mix(White, 0.1f);
        ColorF second = covered ? default : app.Second;
        using (Column(id: id, label: app.Name)
            .Size(size.Width, size.Height).Clip()
            .Translate(aside, focused ? -Raised : 0).Scale(focused ? grown : 1).Rotate(lean)
            .LinearGradient(color, second, 135).Radius(14)
            .Shadow(0, 16, 40, app.Color.WithAlpha(focused ? 0.65f : 0))
            .Animate(TileSpring).Morph(id)
            .FocusRing(false).Role(Role.Button)
            .OnClick(OpenCommand(id)).OnContextMenu(MenuCommand(id)).OnFocusChange(FocusedCommand(id))
            .OnKey(Keys.Enter, PressCommand(id)).OnKeyUp(Keys.Enter, LetGoCommand(id))
            .OnKey(Keys.Left, lifted ? CarryCommand(-1) : null).OnKey(Keys.Right, lifted ? CarryCommand(1) : null)
            .OnKey(Keys.Up, lifted ? CarryCommand(-Columns) : null)
            .OnKey(Keys.Down, lifted ? CarryCommand(Columns) : null)
            .OnKey(Keys.Escape, lifted ? PutBackCommand : null))
        {
            Picture(app, size);
            if (app.Progress is { } progress)
            {
                InstallBar(progress, size);
            }

            // The light crosses the tile as the focus comes. A tile at rest has no light, glow or edge: twenty of
            // each take a TV box's GPU past a frame's time.
            Box().Decorative().HitTest(false).Absolute(focused ? size.Width - 76 : -70, -70).Size(170, 170)
                .RadialGradient(White.WithAlpha(focused ? 0.42f : 0), White.WithAlpha(0), RadialExtent.Edges)
                .Animate(new SpringSpec(0.9, 0));

            // A dark line inside the white one, so it shows on a white tile too.
            Box().Decorative().HitTest(false).Absolute(RingWidth, RingWidth).Radius(14 - RingWidth)
                .Size(size.Width - (2 * RingWidth), size.Height - (2 * RingWidth))
                .Border(focused ? RingWidth : 0, Slate.WithAlpha(focused ? 1 : 0)).Animate(TileSpring);
            Box().Decorative().HitTest(false).Absolute(0, 0).Size(size.Width, size.Height).Radius(14)
                .Border(focused ? RingWidth : 0, White.WithAlpha(focused ? 1 : 0)).Animate(TileSpring);
        }
    }

    // On the edge of a tile being carried, half outside it; faint on a side with nowhere left to go.
    private void MoveArrow(VectorPath arrow, string id, float center, bool leads)
    {
        using (Row(id: id).Decorative().HitTest(false)
            .Absolute(center - (ArrowSize / 2), ((Tiles.Height - ArrowSize) / 2) - Raised)
            .Size(ArrowSize, ArrowSize).Center()
            .Fill(White).Radius(ArrowSize / 2).Opacity(leads ? 1 : 0.3f))
        {
            Icon(arrow).Decorative().Size(16).TextColor(Slate);
        }
    }

    // The app's banner over the whole tile; or its icon and name, or its name alone, on its colours.
    private void Picture(ShelfApp app, TileSize size)
    {
        if (app.Art is { IsBanner: true, Picture: { } banner })
        {
            Image(banner).Decorative().HitTest(false).Absolute(0, 0).Size(size.Width, size.Height)
                .Fit(ImageFit.Cover);
            return;
        }

        bool small = size.Width < NormalTile.Width;
        float iconSize = small ? 34 : 44;
        using (Row().FillHeight().Pad(small ? 10 : 14).Gap(small ? 8 : 10).ItemsCenter().HitTest(false))
        {
            if (app.Art.Picture is { } icon)
            {
                Image(icon).Decorative().Size(iconSize, iconSize).KeepSize();
            }

            Text(app.Name).Bold().TextColor(White).Wrap().Grow();
        }
    }

    private void AppMenu(List<ShelfApp> shelf, int index)
    {
        ShelfApp app = shelf[index];
        string id = TileId(shelf, app);
        bool favourite = _favourites.Has(app.Id);
        using (Menu(PopupPlacement.Below, label: app.Name).OnDismiss(CloseMenuCommand))
        {
            Choice(Glyphs.Open, "Open", OpenCommand(id));
            Choice(favourite ? Glyphs.StarFull : Glyphs.Star,
                favourite ? "Remove from favourites" : "Add to favourites", ToggleFavouriteCommand(app.Id));
            if (shelf == _top && shelf.Count > 1)
            {
                Choice(Glyphs.Move, "Move", PickUpCommand(id));
            }

            Choice(Glyphs.EyeOff, "Hide", HideCommand(id));
        }
    }

    // Read from a sofa: larger than a desktop's menu item, and white where the focus is.
    private void Choice(VectorPath icon, string text, Command chosen)
    {
        bool focused = FocusIsIn(text);
        using (Row(id: text, role: Role.MenuItem, label: text)
            .PadX(14).PadY(8).Gap(12).ItemsCenter().Fill(focused ? White : default).Radius(8)
            .FocusRing(false).OnClick(chosen).OnFocusChange(ChoiceFocusedCommand))
        {
            Icon(icon).Decorative().Size(20).TextColor(focused ? Slate : White).KeepSize();
            Text(text).Heading().TextColor(focused ? Slate : White);
        }
    }

    // The tile grown to a sheet of glass over the home screen, darkening to black as it fills it: most apps start on
    // black, so theirs carries on from it.
    private void OpenedApp(ShelfApp app)
    {
        // A TV box can't blur the whole screen in every frame. What's under the glass holds still, so it's blurred
        // once; a shadow of the glass's own would count as something moving under it. It ends past the screen's
        // edges, so its round corners show only while it grows.
        const float Past = 24;
        const double ClearsFor = 0.08; // the tile's own colour goes, then the glass darkens
        bool darkens = Now >= _openedAt + ClearsFor;
        if (!darkens)
        {
            RenderAt(_openedAt + ClearsFor);
        }

        Box(id: "opened", label: app.Name)
            .Absolute(-Past, -Past).Size(ScreenWidth + (2 * Past), ScreenHeight + (2 * Past)).Radius(24)
            .Glass(Theme.Glass.Frosted() with
            {
                Tint = Black.WithAlpha(darkens ? 1 : 0),
                Blur = 20,
                Haze = 0,
                Grain = 0,
                MinContrast = 0,
                Shadow = default,
            })
            .Animate(new SpringSpec(0.5, 0)).PaintSpring(new SpringSpec(darkens ? 0.5 : 0.06, 0)).Morph(_openedFrom)
            .Focusable().FocusRing(false).OnKey(Keys.Escape, CloseCommand);
    }

    [Command]
    private async void Read()
    {
        if (_reading)
        {
            _readAgain = true;
            return;
        }

        _reading = true;
        List<ShelfApp> found = await _source.List();
        Dictionary<string, ShelfApp> before = _installed.ToDictionary(app => app.Id);
        foreach (ShelfApp app in found)
        {
            ShelfApp? known = before.GetValueOrDefault(app.Id);
            app.Art = known?.Art ?? Artwork.None;
            app.Progress = known?.Progress;
        }

        _drawn.IntersectWith(found.Select(app => app.Id));
        _favourites.PickFirst(found);
        TakeArrived(found);
        _installed.Clear();
        _installed.AddRange(found.OrderBy(app => app.Name, StringComparer.CurrentCultureIgnoreCase));
        Arrange();
        KeepFocus();

        // Those on screen first; a hidden one's is ready for when it's shown.
        List<ShelfApp> shownFirst = [.. _top.Concat(_rest).Concat(_installed).Distinct()];
        foreach (ShelfApp app in shownFirst.Where(app => !app.IsComing && !_drawn.Contains(app.Id)))
        {
            app.Art = await _source.ReadArtwork(app.Id);
            _drawn.Add(app.Id);
        }

        _reading = false;
        if (_readAgain)
        {
            _readAgain = false;
            Read();
        }
    }

    // The shelves from the apps there are, and the focus on one of them.
    private void Arrange()
    {
        List<ShelfApp> seen = [.. _installed.Where(app => !_options.IsHidden(app.Id))];
        _top.Clear();
        _rest.Clear();
        _top.AddRange(_favourites.Ids.Select(id => seen.Find(app => app.Id == id)).OfType<ShelfApp>());
        _rest.AddRange(seen.Concat(_coming).Where(app => !_favourites.Has(app.Id))
            .OrderBy(app => _options.RecentFirst ? _options.RecentPlace(app.Id) : 0)
            .ThenBy(app => app.Name, StringComparer.CurrentCultureIgnoreCase));
        _recent.Clear();
        _recent.AddRange(_options.Recent.Select(id => seen.Find(app => app.Id == id)).OfType<ShelfApp>().Take(Columns));
        _shelves.Clear();
        if (_options.ShowsRecent && _recent.Count > 0)
        {
            _shelves.Add(("Recent", _recent));
        }

        _shelves.Add(("Favourites", _top));
        _shelves.Add(("All apps", _rest));
        if (PlaceOf(_focused).Shelf < 0)
        {
            _focused = FirstTile();
        }

        if (_searching)
        {
            Search();
        }
    }

    private string FirstTile()
    {
        foreach ((_, List<ShelfApp> apps) in _shelves)
        {
            if (apps.Count > 0)
            {
                return TileId(apps, apps[0]);
            }
        }

        return "";
    }

    // Another app was in front: the tile it grew from takes it back, and apps may have come or gone.
    [Command]
    private void Returned()
    {
        PutDown();
        Close();
        Read();
    }

    [Command]
    private void Focused(string id)
    {
        Touched();
        HearMove();
        if (_searching)
        {
            _foundShown = _found.Find(app => app.Found == id && FocusIsIn(id)) ?? _foundShown;
            return;
        }

        if (id == _focused || !FocusIsIn(id))
        {
            return;
        }

        (int shelf, int index) = PlaceOf(id);
        (int shelfBefore, int indexBefore) = PlaceOf(_focused);
        bool sameRow = shelf == shelfBefore && index / Columns == indexBefore / Columns;
        _lean = sameRow ? Math.Sign(index - indexBefore) : 0;
        _leanUntil = Now + 0.1;
        _focused = id;
    }

    // Which shelf a tile is on, by its id, and where on it; a shelf of -1 for one that isn't there.
    private (int Shelf, int Index) PlaceOf(string id)
    {
        for (int shelf = 0; shelf < _shelves.Count; shelf++)
        {
            List<ShelfApp> apps = _shelves[shelf].Apps;
            int index = apps.FindIndex(app => TileId(apps, app) == id);
            if (index >= 0)
            {
                return (shelf, index);
            }
        }

        return (-1, 0);
    }

    // Up and Down go to the next row there is, however short: left to look straight ahead, they'd pass over a shelf
    // with nothing under this tile. They keep to the column they set out from, past rows too short for it.
    [Command]
    private void Step(string id, int by)
    {
        (int shelf, int index) = PlaceOf(id);
        int column = shelf < 0 ? Columns - 1 : index % Columns; // the buttons are over the last one
        if (id == _steppedTo)
        {
            column = _steppedIn;
        }

        int row = (index / Columns) + by;
        while (shelf < 0 || row < 0 || row >= Rows(_shelves[shelf].Apps.Count))
        {
            shelf += by;
            if (shelf < 0 || shelf >= _shelves.Count)
            {
                return;
            }

            row = by > 0 ? 0 : Rows(_shelves[shelf].Apps.Count) - 1;
        }

        List<ShelfApp> apps = _shelves[shelf].Apps;
        ShelfApp next = apps[Math.Min((row * Columns) + column, apps.Count - 1)];
        (_steppedTo, _steppedIn) = (TileId(apps, next), column);
        _arrowAt = Now;
        Focus(_steppedTo);
    }

    // An app may be on two shelves, the recent apps' and its own, with a tile on each.
    private string TileId(List<ShelfApp> shelf, ShelfApp app) => shelf == _recent ? app.Recent : app.Id;

    private float HeightOf(List<ShelfApp> shelf) =>
        ShelfTitle + (Math.Max(1, Rows(shelf.Count)) * (Tiles.Height + TileGap)) - TileGap + ShelfGap;

    // How far down the page is for the tile with the focus. The buttons and the first row show the clock; the
    // others sit with room under them for the glow, and the page ends a little below its last row.
    private float ScrolledTo(string id)
    {
        (int shelf, int index) = PlaceOf(id);
        int row = index / Columns;
        if (OnButtons || shelf < 0 || (shelf == 0 && row == 0))
        {
            return 0;
        }

        float height = HeroHeight + PageEnd, top = 0;
        for (int each = 0; each < _shelves.Count; each++)
        {
            if (each == shelf)
            {
                top = height - PageEnd + ShelfTitle + (row * (Tiles.Height + TileGap));
            }

            height += HeightOf(_shelves[each].Apps);
        }

        return Math.Clamp(top - RowRest, 0, Math.Max(0, height - ScreenHeight));
    }

    [Command]
    private void Press(string id)
    {
        Touched();
        if (_moving != null)
        {
            Click(ClickKind.Press);
            PutDown();
        }
        else if (_pressed == null)
        {
            Click(ClickKind.Press);
            _pressed = id;
            _heldAt = Now + HoldTime;
        }
    }

    [Command]
    private void LetGo(string id)
    {
        bool isPress = _pressed == id;
        _pressed = null;
        if (isPress)
        {
            Open(id);
        }
    }

    [Command]
    private void Menu(string id)
    {
        _pressed = null;
        _menuFor = Find(id) is { IsComing: false } ? id : null;
        if (_menuFor != null)
        {
            Focus("Open");
        }
    }

    [Command]
    private void CloseMenu()
    {
        Click(ClickKind.Back);
        _menuFor = null;
    }

    [Command]
    private void ChoiceFocused() => HearMove(); // the menu or panel is drawn again with the focus where it went

    [Command]
    private void Toast() { } // the toasts only say something; there's nothing to answer

    [Command]
    private void ToggleFavourite(string id)
    {
        _menuFor = null;
        _favourites.Toggle(id);
        Arrange();
        Focus(_focused);
    }

    // A favourite lifted off its shelf: the arrows carry it, OK puts it down, Back puts it back where it was.
    [Command]
    private void PickUp(string id)
    {
        _menuFor = null;
        _moving = id;
        _before.Clear();
        _before.AddRange(_favourites.Ids);
        Focus(id);
    }

    [Command]
    private void Carry(int by)
    {
        Touched();
        int from = _top.FindIndex(app => app.Id == _moving);
        int to = from + by;
        if (from >= 0 && by == Columns && to >= _top.Count && Rows(_top.Count) > (from / Columns) + 1)
        {
            to = _top.Count - 1; // the row under it is short: to its end
        }

        if (from >= 0 && to >= 0 && to < _top.Count)
        {
            Click(ClickKind.Move);
            _favourites.Move(_moving!, _top[to].Id);
            Arrange();
        }
    }

    [Command]
    private void PutBack()
    {
        Click(ClickKind.Back);
        _favourites.Restore(_before);
        PutDown();
        Arrange();
    }

    private void PutDown()
    {
        if (_moving != null)
        {
            _moving = null;
            _favourites.Save();
        }
    }

    // place: the tile it's opened from, which is the app's id, or its id among a search's results.
    [Command]
    private async void Open(string place)
    {
        ShelfApp? app = _searching ? _found.Find(found => found.Found == place) : Find(place);
        if (_opened != null || app == null)
        {
            return;
        }

        _menuFor = null;
        if (app.IsComing)
        {
            _toasts.Show($"{app.Name} is still being installed.");
            return;
        }

        _opened = app.Id;
        _openedFrom = place;
        _openedAt = Now;
        Focus("opened");
        await Task.Delay(TimeSpan.FromSeconds(OpeningTime));
        if (_opened != app.Id)
        {
            return;
        }

        if (await _source.Open(app.Id))
        {
            _options.Opened(app.Id);
        }
        else
        {
            _toasts.Show($"{app.Name} couldn't be opened.", NoticeKind.Error);
            Close();
        }
    }

    [Command]
    private void Stay()
    {
    }

    // Back at the home screen, once the Home button is ours too: there's nothing behind it to go to.
    [Command]
    private void ToTop()
    {
        if (OnHome && FirstTile() is { Length: > 0 } first)
        {
            Focus(first);
        }
    }

    [Command]
    private void Close()
    {
        if (_opened != null)
        {
            _opened = null;
            Focus(_openedFrom);
        }
    }
}
