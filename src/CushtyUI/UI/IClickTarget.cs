namespace CushtyUI;

/// <summary>
/// Hears which of many elements was clicked before the message they share is sent: see
/// <see cref="Element{TMsg}.TellsClick"/>.
/// </summary>
public interface IClickTarget
{
    /// <summary>The element that tells it <paramref name="part"/> was clicked or pressed with a key.</summary>
    void Clicked(int part);
}
