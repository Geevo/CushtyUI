using System.Runtime.CompilerServices;

namespace CushtyUI;

/// <summary>How an <c>Avatar</c> takes its colour.</summary>
public enum AvatarLook
{
    /// <summary>White initials on the colour, darkened as far as it takes for them to read.</summary>
    Solid,

    /// <summary>The colour's own initials on a pale tint of it, for a list where many avatars sit together.</summary>
    Soft,
}

/// <summary>
/// The ready-made controls: buttons, fields, lists, menus and the rest. A page calls them bare, <c>Button("Save",
/// SaveCommand)</c>.
/// </summary>
public static partial class UiComponents
{
    /// <summary>
    /// A person's initials in a circle of <paramref name="color"/>, <paramref name="size"/> across: the first letters
    /// of the first and last words of <paramref name="name"/>, or a one-word name's first two. The circle is an
    /// image named <paramref name="name"/>; beside the name written out, make it <c>.Decorative()</c>. The initials
    /// read at 4.5:1 whatever the colour, the solid fill darkened under white and the soft tint opaque, so they read
    /// on a selected row too.
    /// </summary>
    private static Element<TMsg> AvatarCore<TMsg>(
        Ui<TMsg> ui,
        ReadOnlySpan<char> name,
        ColorF color,
        float size = 32,
        AvatarLook look = AvatarLook.Solid,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct
    {
        // How much of the colour a soft avatar's tint takes, more on a dark page, where a tint shows less.
        const float SoftLight = 0.16f;
        const float SoftDark = 0.28f;
        // The initials' height against the circle's.
        const float LetterScale = 0.36f;

        Theme theme = ui.Theme;
        color = color.WithAlpha(1);
        ColorF fill;
        ColorF ink;
        if (look == AvatarLook.Soft)
        {
            fill = ColorF.Over(theme.Surface, color.WithAlpha(theme.IsDark ? SoftDark : SoftLight));
            ink = color.ReadableOn(fill);
        }
        else
        {
            fill = color.ReadableOn(ColorF.White);
            ink = ColorF.White;
        }

        Element<TMsg> avatar = ui.Box(callerFile: callerFile, callerLine: callerLine, callerMember: callerMember)
            .Direction(Axis.Column)
            .Size(size).Center()
            .Fill(fill).Radius(size / 2)
            .Role(Role.Image).Label(name.Trim());
        using (ui.Open(avatar))
        {
            Span<char> letters = stackalloc char[2];
            ui.Text(Initials(name, letters), id: 1, role: Role.Decoration)
                .FontSize(size * LetterScale).Bold().TextColor(ink);
        }

        return avatar;
    }

    // The first letters of the first and last words, or of a one-word name its first two, in capitals.
    private static ReadOnlySpan<char> Initials(ReadOnlySpan<char> name, Span<char> letters)
    {
        name = name.Trim();
        if (name.IsEmpty)
        {
            return [];
        }

        letters[0] = char.ToUpperInvariant(name[0]);
        int space = name.LastIndexOf(' ');
        if (space >= 0)
        {
            letters[1] = char.ToUpperInvariant(name[space + 1]);
            return letters;
        }

        if (name.Length == 1)
        {
            return letters[..1];
        }

        letters[1] = char.ToUpperInvariant(name[1]);
        return letters;
    }
}
