/// <summary>The apps a TV might have, to work on the launcher on a PC: tiles in colour, with no artwork.</summary>
public sealed class SampleApps : AppSource
{
    private static readonly (string Name, string Kind, ColorF Color, ColorF Second)[] Samples =
    [
        ("Reel", "Films and series", ColorF.FromRgb(0xCC0812), ColorF.FromRgb(0x7A0C3E)),
        ("Clipwave", "Videos", ColorF.FromRgb(0xBC2E29), ColorF.FromRgb(0x7A1712)),
        ("Matinee", "Films and series", ColorF.FromRgb(0x0D62AE), ColorF.FromRgb(0x0B3C8C)),
        ("Attic", "Your library", ColorF.FromRgb(0x8F5214), ColorF.FromRgb(0x8A3B12)),
        ("Channel Nine", "Television", ColorF.FromRgb(0xB92A6B), ColorF.FromRgb(0x5B1E8C)),
        ("Joypad", "Games", ColorF.FromRgb(0x476F00), ColorF.FromRgb(0x0E6B4F)),
        ("Teatime TV", "Television", ColorF.FromRgb(0x0B7067), ColorF.FromRgb(0x14506E)),
        ("Far & Wide", "Series", ColorF.FromRgb(0x275ADD), ColorF.FromRgb(0x7A3FF2)),
        ("Box Set", "Films and series", ColorF.FromRgb(0x763CE8), ColorF.FromRgb(0x2B1A8F)),
        ("Wireless", "Radio and podcasts", ColorF.FromRgb(0xB03E15), ColorF.FromRgb(0xA3154F)),
        ("Undertone", "Music", ColorF.FromRgb(0xC81434), ColorF.FromRgb(0x5A1030)),
        ("Vinyl", "Music", ColorF.FromRgb(0x136F78), ColorF.FromRgb(0x2747C9)),
        ("Any File", "Your files", ColorF.FromRgb(0x995200), ColorF.FromRgb(0xC43E00)),
        ("App Shop", "Apps", ColorF.FromRgb(0x157248), ColorF.FromRgb(0x1C6FD1)),
        ("Arcade", "Games", ColorF.FromRgb(0x21733A), ColorF.FromRgb(0x0F7C6B)),
        ("Live TV", "Television", ColorF.FromRgb(0x465EBE), ColorF.FromRgb(0x1F3A93)),
        ("Tunnel", "Network", ColorF.FromRgb(0x3363BA), ColorF.FromRgb(0x1B2F7A)),
        ("Photos", "Your pictures", ColorF.FromRgb(0x9443A6), ColorF.FromRgb(0x3F6BE8)),
        ("Settings", "This TV", ColorF.FromRgb(0x5B6578), ColorF.FromRgb(0x36415A)),
    ];

    private const string Updated = "Attic";
    private const string Coming = "Storybook";
    private const int InstallLooks = 14; // how many looks an install takes
    private const int ComingFrom = 4;

    private const int NetworkLooks = 10;
    private const int NewNoticeAt = 12; // looks after they're allowed

    private static readonly NetworkStatus[] Networks =
    [
        new(NetworkLink.Wifi, true),
        new(NetworkLink.Wifi, true, HasVpn: true),
        new(NetworkLink.Lan, true),
        new(NetworkLink.Wifi, false),
        new(NetworkLink.None, false),
    ];

    private int _looks;
    private bool _hasHomeButton;
    private int _noticeLooks;
    private List<Notice>? _notices; // null until they're allowed, as on a TV

    private static List<Notice> SampleNotices()
    {
        DateTimeOffset now = DateTimeOffset.Now;
        return
        [
            new("attic", "Attic", "New in your library", "Three episodes of Harbour Lights were added to TV Shows on "
                + "the server upstairs. Two more are being prepared, and will be ready to watch this evening.",
                now.AddMinutes(-4)) { Opens = true },
            new("shop", "App Shop", "12 apps updated", "Reel, Clipwave and 10 more", now.AddHours(-3))
                { Opens = true },
            new("storage", "System", "Storage is nearly full", "1.2 GB left", now.AddDays(-2)),
        ];
    }


    // Kept only where a folder is named, so a run starts as a new launcher does.
    public override string? Folder => Environment.GetEnvironmentVariable("LAUNCHER_FOLDER");

    // Said rather than heard, where a script asks to be told.
    public override void Play(ClickSound sound, ClickKind kind)
    {
        if (Environment.GetEnvironmentVariable("LAUNCHER_CLICKS") != null)
        {
            Console.WriteLine($"click: {sound} {kind}");
        }
    }

    public override IReadOnlyList<string> SearchPlaces { get; } = ["App Shop", "Clipwave"];

    private bool HasCome => _looks > ComingFrom + InstallLooks;

    public override Task<List<ShelfApp>> List()
    {
        List<ShelfApp> apps = [.. Samples.Select(app => new ShelfApp(app.Name, app.Name, app.Kind))];
        if (HasCome)
        {
            apps.Add(new ShelfApp(Coming, Coming, "Films and series"));
        }

        return Task.FromResult(apps);
    }

    // An update from the start, a new app a little after, and each kind of network in turn.
    public override Task<TvNews> Look()
    {
        _looks++;
        var installs = new List<AppInstall>();
        if (_looks <= InstallLooks)
        {
            installs.Add(new AppInstall(Updated, Updated, _looks / (float)InstallLooks));
        }

        if (_looks > ComingFrom && !HasCome)
        {
            installs.Add(new AppInstall(Coming, Coming, (_looks - ComingFrom) / (float)InstallLooks));
        }

        if (_notices != null && ++_noticeLooks == NewNoticeAt)
        {
            _notices.Add(new Notice(
                "podcast", "Wireless", "A new episode is out", "Forty minutes, on the history of the radio.",
                DateTimeOffset.Now)
            { Opens = true });
        }

        NetworkStatus network = Networks[_looks / NetworkLooks % Networks.Length];
        bool came = _looks == ComingFrom + InstallLooks + 1;
        return Task.FromResult(new TvNews(came ? [Coming] : [], installs, network, _hasHomeButton, _notices?.ToList()));
    }

    public override Task<bool> SearchIn(string place, string text) => Task.FromResult(true);

    public override Task<bool> OpenAssistant() => Task.FromResult(true);

    public override Task<bool> OpenNotice(string key) => Task.FromResult(key != "shop"); // one that fails, to see it

    public override void ClearNotices(IReadOnlyList<string> keys) =>
        _notices?.RemoveAll(notice => keys.Contains(notice.Key));

    // As if the Home button's switch and the notifications' had been turned on there.
    public override Task<bool> OpenSystemSettings()
    {
        _hasHomeButton = true;
        _notices ??= SampleNotices();
        return Task.FromResult(true);
    }

    public override Task<bool> ReturnHomeButton()
    {
        _hasHomeButton = false;
        return Task.FromResult(true);
    }

    public override Task<Artwork> ReadArtwork(string id)
    {
        int index = Array.FindIndex(Samples, app => app.Name == id);
        (ColorF color, ColorF second) = index >= 0
            ? (Samples[index].Color, Samples[index].Second)
            : (ColorF.FromRgb(0x1A4FC4), ColorF.FromRgb(0x0B1F5C));
        return Task.FromResult(new Artwork(null, false, color, second));
    }

    public override Task<bool> Open(string id) => Task.FromResult(id != "Settings"); // one that fails, to see it
}
