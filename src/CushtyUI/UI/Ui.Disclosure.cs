namespace CushtyUI;

/// <summary>
/// What a banner or toast tells: its colour, its icon and how it is announced.
/// </summary>
public enum NoticeKind : byte
{
    /// <summary>Information, in the accent colour; read politely.</summary>
    Info,
    /// <summary>Something done; read politely.</summary>
    Success,
    /// <summary>Something that asks for care; read politely.</summary>
    Warning,
    /// <summary>Something that went wrong: read at once, as an alert. An error toast doesn't time out.</summary>
    Error,
    /// <summary>Neither good nor bad, in the muted text colour: a badge for Away, Draft or Archived.</summary>
    Neutral,
}

public sealed partial class Ui<TMsg>
{
    /// <summary>The colour of a notice of <paramref name="kind"/> in the current theme.</summary>
    public ColorF NoticeColor(NoticeKind kind) => kind switch
    {
        NoticeKind.Success => Theme.Success,
        NoticeKind.Warning => Theme.Warning,
        NoticeKind.Error => Theme.Error,
        NoticeKind.Neutral => Theme.MutedText,
        _ => Theme.Accent,
    };
}
