/// <summary>What's behind the tiles, in the colours of the app shown.</summary>
public abstract class Scene : View
{
    protected const float ScreenWidth = 960;
    protected const float ScreenHeight = 540;

    protected static readonly SpringSpec Recolor = new(1.6, 0);

    public Artwork Shown { get; set; } = Artwork.None;

    /// <summary>Whether it moves; it stays as it is if not.</summary>
    public bool Moves { get; set; } = true;

    /// <summary>Whether it stops, as under glass, which then blurs it once.</summary>
    public bool Held { get; set; }

    /// <summary>Lets its pictures go. It isn't shown again.</summary>
    public virtual void Forget()
    {
    }
}
