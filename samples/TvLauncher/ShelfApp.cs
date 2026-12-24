/// <summary>
/// An app on the shelf: what the TV opens it by, its name, what kind of app it is, its artwork once read, and the two
/// colours its tile and the room behind it take from that.
/// </summary>
public sealed class ShelfApp(string id, string name, string kind)
{
    public string Id { get; } = id;
    public string Name { get; } = name;
    public string Kind { get; } = kind;
    public Artwork Art { get; set; } = Artwork.None;

    /// <summary>The element its tile sits in; its tile among the recent apps, and what that sits in.</summary>
    public string Place { get; } = id + " place";
    public string Recent { get; } = id + " recent";
    public string RecentPlace { get; } = id + " recent place";

    /// <summary>Its tile among a search's results, and its row in Settings.</summary>
    public string Found { get; } = id + " found";
    public string Listed { get; } = id + " listed";

    /// <summary>The package it's part of: its id up to the slash, all of it while it's still being installed.</summary>
    public string Package { get; } = id.Split('/')[0];

    /// <summary>Not on the TV yet: its first install is under way.</summary>
    public bool IsComing { get; init; }

    /// <summary>How far its install or update is, 0 to 1; null with none under way.</summary>
    public float? Progress { get; set; }

    public ColorF Color => Art.Color;
    public ColorF Second => Art.Second;
}

/// <summary>An app's picture, a banner that fills its tile or a small icon, and the colours in it.</summary>
public sealed record Artwork(ImageSource? Picture, bool IsBanner, ColorF Color, ColorF Second)
{
    /// <summary>What an app has until its own is read.</summary>
    public static readonly Artwork None =
        new(null, false, ColorF.FromRgb(0x4B5B7C), ColorF.FromRgb(0x222B42));
}
