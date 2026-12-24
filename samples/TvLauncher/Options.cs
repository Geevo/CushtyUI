/// <summary>What the room behind the tiles is lit in: each app's own colours, one that stays, or none.</summary>
public enum RoomColor
{
    Apps,
    Blue,
    Purple,
    Teal,
    Red,
    Amber,
    Grey,
    None,
}

/// <summary>How big the apps' tiles are: six across, five or four.</summary>
public enum TileScale
{
    Small,
    Normal,
    Large,
}

/// <summary>What's behind the tiles: soft wandering lights, a circuit at work, or nothing.</summary>
public enum RoomScene
{
    Lights,
    Processor,
    CircuitBoard,
    Microchip,
    Schematic,
    Wafer,
    None,
}

/// <summary>The choices made in Settings, one a line in a file as <c>name=value</c>.</summary>
public sealed class Options
{
    private const int MostRecent = 60;
    private const long LastTime = 253_402_300_800_000; // the year 10000, in milliseconds

    /// <summary>The waits the idle screen can have, in minutes; 0 is off.</summary>
    private static readonly int[] IdleChoices = [0, 1, 2, 5, 10];

    private readonly string? _path;
    private readonly List<string> _hidden = [], _recent = [];

    public Options(string? path)
    {
        _path = path;
        foreach (string line in SavedLines.Read(path) ?? [])
        {
            int equals = line.IndexOf('=');
            if (equals > 0)
            {
                Take(line[..equals], line[(equals + 1)..]);
            }
        }

        CountHidden();
    }

    public TileScale Tiles { get; private set; } = TileScale.Normal;

    /// <summary>Whether the last apps opened have a shelf of their own.</summary>
    public bool ShowsRecent { get; set; } = true;

    public bool RecentFirst { get; set; }
    public RoomScene Scene { get; private set; }
    public RoomColor Room { get; set; }
    public bool RoomMoves { get; set; } = true;
    public bool TwelveHours { get; set; }

    /// <summary>Whether the time is small beside the network icon, rather than large over the tiles.</summary>
    public bool ClockInCorner { get; set; }

    public bool ShowsGoogle { get; set; }
    public ClickSound Clicks { get; private set; }

    /// <summary>When the last notification the person has seen came. Reset leaves it: they're still seen.</summary>
    public DateTimeOffset NoticesSeen { get; set; }

    public int IdleMinutes { get; private set; } = 2;

    /// <summary>How many apps are hidden, in words for Settings.</summary>
    public string HiddenText { get; private set; } = "None";

    /// <summary>The apps opened from here, the last one first.</summary>
    public IReadOnlyList<string> Recent => _recent;

    public bool IsHidden(string id) => _hidden.Contains(id);

    /// <summary>How long ago an app was opened from here, as a place in line: 0 is the last one opened.</summary>
    public int RecentPlace(string id)
    {
        int place = _recent.IndexOf(id);
        return place < 0 ? int.MaxValue : place;
    }

    public void ToggleHidden(string id)
    {
        if (!_hidden.Remove(id))
        {
            _hidden.Add(id);
        }

        Save();
    }

    public void Opened(string id)
    {
        _recent.Remove(id);
        _recent.Insert(0, id);
        if (_recent.Count > MostRecent)
        {
            _recent.RemoveAt(MostRecent);
        }

        Save();
    }

    public void ForgetRecent()
    {
        _recent.Clear();
        Save();
    }

    public void StepTiles(int by)
    {
        int count = Enum.GetValues<TileScale>().Length;
        Tiles = (TileScale)(((int)Tiles + by + count) % count);
    }

    public void StepScene(int by)
    {
        int count = Enum.GetValues<RoomScene>().Length;
        Scene = (RoomScene)(((int)Scene + by + count) % count);
    }

    public void StepRoom(int by)
    {
        int count = Enum.GetValues<RoomColor>().Length;
        Room = (RoomColor)(((int)Room + by + count) % count);
    }

    public void StepIdle(int by)
    {
        int choice = Array.IndexOf(IdleChoices, IdleMinutes) + by + IdleChoices.Length;
        IdleMinutes = IdleChoices[choice % IdleChoices.Length];
    }

    public void StepClicks(int by)
    {
        int count = Enum.GetValues<ClickSound>().Length;
        Clicks = (ClickSound)(((int)Clicks + by + count) % count);
    }

    public void Reset()
    {
        _hidden.Clear();
        _recent.Clear();
        (RecentFirst, Room, RoomMoves) = (false, RoomColor.Apps, true);
        (TwelveHours, ClockInCorner) = (false, false);
        Tiles = TileScale.Normal;
        (ShowsGoogle, ShowsRecent) = (false, true);
        (Scene, Clicks) = (RoomScene.Lights, ClickSound.Tv);
        IdleMinutes = 2;
        Save();
    }

    public void Save()
    {
        CountHidden();
        SavedLines.Write(_path,
        [
            $"tiles={Tiles}",
            $"shows recent={ShowsRecent}",
            $"recent first={RecentFirst}",
            $"scene={Scene}",
            $"room={Room}",
            $"room moves={RoomMoves}",
            $"twelve hours={TwelveHours}",
            $"clock in corner={ClockInCorner}",
            $"google={ShowsGoogle}",
            $"clicks={Clicks}",
            $"idle minutes={IdleMinutes}",
            $"notices seen={NoticesSeen.ToUnixTimeMilliseconds()}",
            .. _hidden.Select(id => "hidden=" + id),
            .. _recent.Select(id => "recent=" + id),
        ]);
    }

    private void CountHidden() => HiddenText = _hidden.Count == 0 ? "None" : _hidden.Count.ToString();

    // A value that can't be read leaves the option as it starts.
    private void Take(string name, string value)
    {
        switch (name)
        {
            case "tiles":
                Tiles = Enum.TryParse(value, out TileScale tiles) && Enum.IsDefined(tiles) ? tiles : Tiles;
                break;
            case "shows recent":
                ShowsRecent = value != "False";
                break;
            case "recent first":
                RecentFirst = value == "True";
                break;
            case "scene":
                Scene = Enum.TryParse(value, out RoomScene scene) && Enum.IsDefined(scene) ? scene : Scene;
                break;
            case "room":
                Room = Enum.TryParse(value, out RoomColor room) && Enum.IsDefined(room) ? room : Room;
                break;
            case "room moves":
                RoomMoves = value != "False";
                break;
            case "twelve hours":
                TwelveHours = value == "True";
                break;
            case "clock in corner":
                ClockInCorner = value == "True";
                break;
            case "google":
                ShowsGoogle = value == "True";
                break;
            case "clicks":
                Clicks = Enum.TryParse(value, out ClickSound clicks) && Enum.IsDefined(clicks) ? clicks : Clicks;
                break;
            case "idle minutes":
                IdleMinutes = int.TryParse(value, out int minutes) && IdleChoices.Contains(minutes)
                    ? minutes
                    : IdleMinutes;
                break;
            case "notices seen":
                NoticesSeen = long.TryParse(value, out long seen) && seen is > 0 and < LastTime
                    ? DateTimeOffset.FromUnixTimeMilliseconds(seen)
                    : NoticesSeen;
                break;
            case "hidden":
                _hidden.Add(value);
                break;
            case "recent":
                _recent.Add(value);
                break;
        }
    }
}
