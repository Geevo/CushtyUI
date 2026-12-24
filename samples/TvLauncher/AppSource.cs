/// <summary>Where the apps come from: the TV, or a list of stand-ins on a PC.</summary>
public abstract class AppSource
{
    /// <summary>Where the favourites and options are kept, or null to keep them only while the launcher runs.</summary>
    public abstract string? Folder { get; }

    /// <summary>The apps that can be searched in for what isn't on the TV, by name.</summary>
    public abstract IReadOnlyList<string> SearchPlaces { get; }

    /// <summary>The apps there are, with no artwork yet.</summary>
    public abstract Task<List<ShelfApp>> List();

    /// <summary>An app's artwork, which takes longer to read than its name.</summary>
    public abstract Task<Artwork> ReadArtwork(string id);

    /// <summary>What has changed since the last look, what's being installed, and the network.</summary>
    public abstract Task<TvNews> Look();

    /// <summary>Opens an app in front of the launcher; false if it couldn't.</summary>
    public abstract Task<bool> Open(string id);

    /// <summary>Opens one of <see cref="SearchPlaces"/> on what it finds for a text; false if it couldn't.</summary>
    public abstract Task<bool> SearchIn(string place, string text);

    /// <summary>Opens the TV's assistant, which is Google's; false if it couldn't.</summary>
    public abstract Task<bool> OpenAssistant();

    /// <summary>Opens the TV's own settings; false if it couldn't.</summary>
    public abstract Task<bool> OpenSystemSettings();

    /// <summary>Gives the Home button back to the TV's own launcher; false if it couldn't.</summary>
    public abstract Task<bool> ReturnHomeButton();

    /// <summary>Opens what a notification is about; false if it couldn't.</summary>
    public abstract Task<bool> OpenNotice(string key);

    /// <summary>Takes notifications off the TV, which nothing waits for.</summary>
    public abstract void ClearNotices(IReadOnlyList<string> keys);

    /// <summary>Plays a click, which nothing waits for.</summary>
    public virtual void Play(ClickSound sound, ClickKind kind)
    {
    }

    /// <summary>Keeps the TV from starting its own screensaver, or lets it again.</summary>
    public virtual void KeepScreenOn(bool on)
    {
    }
}

/// <summary>
/// The packages added, updated or removed since the last look, the installs now, the network, whether the Home
/// button opens this launcher, and the notifications, null while it may not read them.
/// </summary>
public sealed record TvNews(
    IReadOnlyList<string> Changed, IReadOnlyList<AppInstall> Installs, NetworkStatus Network, bool HasHomeButton,
    IReadOnlyList<Notice>? Notices);

/// <summary>An app being installed or updated: its package, its name if known, and its progress, 0 to 1.</summary>
public sealed record AppInstall(string Package, string Name, float Progress);
