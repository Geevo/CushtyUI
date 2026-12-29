using CushtyUI.Motion;
using CushtyUI.Text;

namespace CushtyUI;

/// <summary>
/// The colours, radius and motion the built-in controls draw with, and that apps read for their own elements
/// (<c>ui.Theme.Surface</c>, <c>ui.Theme.MutedText</c>, ...), so one switch restyles the whole window. Each window
/// has one (<c>UiApp.Theme</c>); <see cref="System"/> follows the OS's light or dark setting. Colours set on an
/// element (<c>Fill</c>, <c>TextColor</c>, ...) override it. Build one with an object initialiser, or start from
/// <see cref="Dark"/> or <see cref="Light"/> with <see cref="WithAccent"/>.
/// </summary>
public sealed record Theme
{
    /// <summary>Dark backgrounds, light text.</summary>
    public bool IsDark { get; init; }

    /// <summary>The window's background, behind everything.</summary>
    public ColorF Background { get; init; }
    /// <summary>Cards, panels and sidebars on the background.</summary>
    public ColorF Surface { get; init; }
    /// <summary>Popups, menus and select lists.</summary>
    public ColorF RaisedSurface { get; init; }
    /// <summary>Borders of popups and cards, and separators.</summary>
    public ColorF Border { get; init; }

    /// <summary>Text that doesn't set <c>TextColor</c>.</summary>
    public ColorF Text { get; init; }
    /// <summary>Secondary text: hints, captions, an option's second line.</summary>
    public ColorF MutedText { get; init; }

    /// <summary>
    /// Checked boxes, selected radios and tabs, switches that are on, slider and progress fills. To change it with
    /// the focus ring and the selection, which don't follow it alone, use <see cref="WithAccent"/>.
    /// </summary>
    public ColorF Accent { get; init; }
    /// <summary>Marks drawn on the accent: check marks and radio dots.</summary>
    public ColorF OnAccent { get; init; }

    /// <summary>
    /// The accent as text and icons on <see cref="Background"/>, <see cref="Surface"/> and <see cref="RaisedSurface"/>:
    /// <see cref="Accent"/> made just light or dark enough to read at 4.5:1 (<see cref="ColorF.ReadableOn"/>), the same
    /// colour where it already does. Follows the accent and surfaces as they change.
    /// </summary>
    public ColorF AccentText => Accent.ReadableOn(Background).ReadableOn(Surface).ReadableOn(RaisedSurface);

    /// <summary>
    /// <paramref name="text"/> made just light or dark enough to read at <paramref name="minContrast"/> on
    /// <paramref name="fill"/>, laid over <paramref name="under"/> (a card's or sidebar's own fill), laid over
    /// <see cref="Surface"/> and <see cref="Background"/>: a tag's colour on its own tint on a card (<c>t.Readable(tag,
    /// tag.WithAlpha(0.2f), t.RaisedSurface)</c>), or muted text on a selected row (<c>t.Readable(t.MutedText, selected
    /// ? t.Selection : default)</c>). Leave the fills out for text straight on the page.
    /// </summary>
    public ColorF Readable(ColorF text, ColorF fill = default, ColorF under = default, float minContrast = 4.5f) =>
        text.ReadableOn(ColorF.Over(ColorF.Over(Surface, under), fill), minContrast)
            .ReadableOn(ColorF.Over(ColorF.Over(Background, under), fill), minContrast);

    /// <summary>
    /// The fill of a destructive button, under <see cref="OnAccent"/> text: <see cref="Error"/> made dark or light
    /// enough for the text to read at 4.5:1. A bright error colour reads as text on a dark page, but not under white.
    /// </summary>
    public ColorF ErrorFill => Error.ReadableOn(OnAccent);

    /// <summary>
    /// The fill of a primary button, under <see cref="OnAccent"/> text: <see cref="Accent"/> made just dark or light
    /// enough for the text to read at 4.5:1, the same colour where it already does. Dark's bright blue is 2.9:1 under
    /// its near-white text, which <c>check</c> failed on every primary button of an app using the default theme.
    /// </summary>
    public ColorF AccentFill => Accent.ReadableOn(OnAccent);

    /// <summary>
    /// The fill of a success badge or button, under <see cref="OnAccent"/> text: <see cref="Success"/> made dark or
    /// light enough for the text and icon to read at 4.5:1.
    /// </summary>
    public ColorF SuccessFill => Success.ReadableOn(OnAccent);

    /// <summary>Background and border of text fields, unchecked boxes and select buttons.</summary>
    public ColorF Field { get; init; }

    /// <summary>The border round a field.</summary>
    public ColorF FieldBorder { get; init; }

    /// <summary>The unfilled part of sliders and progress bars, and switches that are off.</summary>
    public ColorF Track { get; init; }
    /// <summary>Slider and switch knobs, and the shadow under them (transparent: none).</summary>
    public ColorF Knob { get; init; }
    /// <summary>The shadow under a slider's or switch's knob; transparent for none.</summary>
    public ColorF KnobShadow { get; init; }

    /// <summary>Tints laid over a control's row while the pointer is on it, and while it is pressed.</summary>
    public ColorF Hover { get; init; }

    /// <summary>Over what's pressed.</summary>
    public ColorF Pressed { get; init; }

    /// <summary>Laid over every other row of a striped table.</summary>
    public ColorF Stripe { get; init; }

    /// <summary>
    /// The faint neutral fill of a well, laid over the surface it sits on: behind a count, a search box, a key or
    /// inline code. As strong as <see cref="Hover"/> by default, but a well, not the pointer being over something.
    /// </summary>
    public ColorF Well { get; init; }

    // How much stronger a tint is on a dark theme than a light one, where a colour over a dark surface shows less: the
    // pages that picked theirs by hand came to 1.6 to 1.9 times (0.10 and 0.18, 0.12 and 0.22, 0.16 and 0.28).
    private const float DarkTint = 1.75f;

    /// <summary>
    /// <paramref name="color"/> as a soft fill behind text: a selected row, a tag, a diff's added
    /// (<c>Tint(Success)</c>) or removed (<c>Tint(Error)</c>) line. <paramref name="alpha"/> is how much of the colour
    /// shows on a light theme; a dark one shows 1.75 times as much, as a colour shows less there.
    /// </summary>
    public ColorF Tint(ColorF color, float alpha = 0.10f) =>
        color.WithAlpha(MathF.Min(1, IsDark ? alpha * DarkTint : alpha));

    /// <summary>
    /// An app's own colours, which the theme carries to every page: a record of them, one for each theme,
    /// <c>Theme.Light with { AppColors = MyColors.Light }</c>, read back with <see cref="App{T}"/>.
    /// <see cref="Follow"/> and <see cref="WithAccent"/> keep each theme's.
    /// </summary>
    public object? AppColors { get; init; }

    /// <summary>
    /// The app's own colours this theme carries (<see cref="AppColors"/>): <c>Colors.App&lt;MyColors&gt;().Faint</c>.
    /// </summary>
    public T App<T>() where T : class =>
        AppColors as T ?? throw new InvalidOperationException(AppColors == null
            ? $"This theme carries no app colours: set AppColors = a {typeof(T).Name} on each theme the app uses."
            : $"This theme's app colours are a {AppColors.GetType().Name}, not a {typeof(T).Name}.");

    /// <summary>The keyboard focus ring.</summary>
    public ColorF FocusRing { get; init; }
    /// <summary>Selected text, behind the glyphs.</summary>
    public ColorF Selection { get; init; }
    /// <summary>Errors and destructive actions.</summary>
    public ColorF Error { get; init; }
    /// <summary>The wavy line under a misspelled word.</summary>
    public ColorF SpellError { get; init; }
    /// <summary>Find matches in a rich editor, behind the text; the current one is drawn twice over.</summary>
    public ColorF Match { get; init; }
    /// <summary>Success: a done banner or toast.</summary>
    public ColorF Success { get; init; }
    /// <summary>Warnings: a banner or toast that asks for care.</summary>
    public ColorF Warning { get; init; }

    /// <summary>Behind a tooltip.</summary>
    public ColorF Tooltip { get; init; }

    /// <summary>A tooltip's text.</summary>
    public ColorF TooltipText { get; init; }

    /// <summary>Overlay scrollbar thumbs, at rest and while dragged.</summary>
    public ColorF Scrollbar { get; init; }

    /// <summary>A scrollbar while it's dragged.</summary>
    public ColorF ScrollbarActive { get; init; }

    /// <summary>
    /// A thumb with the pointer over its bar; transparent (the default) keeps the colour it has at rest. The thumb
    /// springs to it, as it does to <see cref="ScrollbarHoverThickness"/>.
    /// </summary>
    public ColorF ScrollbarHover { get; init; }

    /// <summary>
    /// What a thumb widens to, towards the content, with the pointer over its bar (logical px), and how far from its
    /// edge the bar takes a press: a thin bar that's easy to grab. 0 (the default) keeps each bar as thick as
    /// <c>Scrollbars()</c> made it.
    /// </summary>
    public float ScrollbarHoverThickness { get; init; }

    /// <summary>
    /// A shortcut's keys drawn as a cap each (Ctrl, Shift, P) in menus, the command palette, tooltips and
    /// <c>ShortcutKeys(chord)</c>, rather than as one "Ctrl+Shift+P".
    /// </summary>
    public bool KeyCaps { get; init; }

    /// <summary>What a submenu's row ends with, a filled triangle say; null is a "›".</summary>
    public CushtyUI.Imaging.VectorPath? SubMenuMark { get; init; }
    /// <summary>Laid over the window behind a <c>Dialog</c>.</summary>
    public ColorF Scrim { get; init; }

    /// <summary>Corner radius of fields, buttons and control rows (logical px).</summary>
    public float Radius { get; init; } = 6;

    /// <summary>Corner radius of a <c>Card</c> (logical px).</summary>
    public float CardRadius { get; init; } = 12;

    /// <summary>The shadow under a <c>Card</c>: a faint one, as a card sits on the page rather than over it.</summary>
    public BoxShadow CardShadow { get; init; }

    /// <summary>The shadow under a menu, a context menu among them: deeper than a card's, over the page.</summary>
    public BoxShadow PopupShadow { get; init; }

    /// <summary>
    /// The fonts the window's text is set in, the app's own (<c>DesktopOptions.Fonts</c>, else the system's) where
    /// null. All of it changes with the theme: bold, italic and monospace text, fields and menus. A face left out, or
    /// whose file is missing or no font, stays the app's own. A page in a browser keeps the browser's fonts. A family
    /// installed on the system goes by its name, <c>Regular = "Georgia"</c>, which gives its bold and italics too.
    /// <code>
    /// Theme = Theme.Dark with
    /// {
    ///     Fonts = new UiFontFiles { Regular = "Fonts/Inter.ttf", Bold = "Fonts/Inter-Bold.ttf" },
    /// };
    /// </code>
    /// A theme that follows the system's light or dark takes them on both: <c>Theme.System with { Fonts = ... }</c>.
    /// </summary>
    public UiFontFiles? Fonts
    {
        get;
        init
        {
            field = value;
            // The window draws with one of the pair, never with this one, where it would do nothing.
            if (FollowsSystem)
            {
                _light = (_light ?? Light) with { Fonts = value };
                _dark = (_dark ?? Dark) with { Fonts = value };
            }
        }
    }

    /// <summary>
    /// Font size (logical px) of text that doesn't set <c>FontSize</c>, the body of the type scale that
    /// <c>.Caption()</c>, <c>.Small()</c>, <c>.Body()</c>, <c>.Lead()</c>, <c>.Heading()</c>, <c>.Title()</c> and
    /// <c>.Display()</c> set text to.
    /// </summary>
    public float FontSize { get; init; } = 14;

    /// <summary>The type scale's size for a caption, a timestamp or a hint (<c>.Caption()</c>).</summary>
    public float CaptionSize { get; init; } = 12;

    /// <summary>The type scale's size for secondary text, a little under the body (<c>.Small()</c>).</summary>
    public float SmallSize { get; init; } = 13;

    /// <summary>The type scale's size for a lead paragraph or a card's title (<c>.Lead()</c>).</summary>
    public float LeadSize { get; init; } = 16;

    /// <summary>The type scale's size for a section's heading (<c>.Heading()</c>).</summary>
    public float HeadingSize { get; init; } = 18;

    /// <summary>The type scale's size for a page's title (<c>.Title()</c>).</summary>
    public float TitleSize { get; init; } = 24;

    /// <summary>The type scale's largest size, for a hero's headline or a big number (<c>.Display()</c>).</summary>
    public float DisplaySize { get; init; } = 32;

    /// <summary>
    /// Which way text that doesn't set <c>TextDirection</c> runs: left to right unless set, as a browser's page is, so
    /// a Hebrew file name or an Arabic string in code reads in place. An app in a right-to-left language sets
    /// <see cref="CushtyUI.Text.TextDirection.RightToLeft"/> here, and text that may be in any language, a message's
    /// body or a list of scripts, sets <see cref="CushtyUI.Text.TextDirection.Auto"/> on itself to take its way from
    /// its first strong letter.
    /// </summary>
    public CushtyUI.Text.TextDirection TextDirection { get; init; } = CushtyUI.Text.TextDirection.LeftToRight;

    /// <summary>Opacity multiplier of <c>Disabled()</c> elements.</summary>
    public float DisabledOpacity { get; init; } = 0.45f;
    /// <summary>How controls move to a new state (a check appearing, a knob sliding, a tab underline moving).</summary>
    public SpringSpec Spring { get; init; } = new(0.18, 0);

    /// <summary>
    /// The look of <c>.Glass()</c> elements. With reduced transparency they draw <see cref="Surface"/> instead.
    /// </summary>
    public GlassStyle Glass { get; init; }

    /// <summary>
    /// How much of <see cref="Background"/> is left over the blurred desktop in a window with
    /// <see cref="WindowOptions.DesktopBlur"/>: 1 hides the desktop, 0 adds no tint. The default keeps body text
    /// readable over any desktop. Below about 0.65 it can be lost over a bright desktop, and muted text sooner, so
    /// put text on a fill there.
    /// </summary>
    public float DesktopTint
    {
        get;
        init
        {
            field = value;
            if (FollowsSystem)
            {
                _light = (_light ?? Light) with { DesktopTint = value };
                _dark = (_dark ?? Dark) with { DesktopTint = value };
            }
        }
    } = 0.85f;

    /// <summary>The dark theme: CushtyUI's look before themes existed.</summary>
    public static Theme Dark { get; } = new()
    {
        IsDark = true,
        Background = new(0.07f, 0.07f, 0.09f),
        Surface = new(0.11f, 0.114f, 0.14f),
        RaisedSurface = new(0.13f, 0.135f, 0.165f),
        Border = new(0.30f, 0.31f, 0.37f),
        Text = new(0.93f, 0.93f, 0.95f),
        MutedText = new(0.54f, 0.553f, 0.604f),
        Accent = new(0.30f, 0.55f, 1f),
        OnAccent = new(0.96f, 0.96f, 0.98f),
        Field = new(0.11f, 0.11f, 0.14f),
        FieldBorder = new(0.28f, 0.28f, 0.34f),
        Track = new(0.26f, 0.27f, 0.32f),
        Knob = new(0.96f, 0.96f, 0.98f),
        KnobShadow = ColorF.Transparent,
        CardShadow = new BoxShadow(0, 1, 2, new ColorF(0, 0, 0, 0.25f)),
        PopupShadow = new BoxShadow(0, 6, 18, new ColorF(0, 0, 0, 0.45f)),
        Hover = new(1, 1, 1, 0.05f),
        Well = new(1, 1, 1, 0.05f),
        Pressed = new(1, 1, 1, 0.10f),
        Stripe = new(1, 1, 1, 0.03f),
        FocusRing = new(0.38f, 0.62f, 1f),
        Selection = new(0.30f, 0.50f, 0.95f, 0.45f),
        Error = new(1f, 0.36f, 0.48f),
        SpellError = new(1f, 0.33f, 0.33f),
        Match = new(1f, 0.78f, 0.25f, 0.28f),
        Success = new(0.32f, 0.80f, 0.52f),
        Warning = new(0.98f, 0.72f, 0.26f),
        Tooltip = new(0.06f, 0.06f, 0.075f, 0.96f),
        TooltipText = new(0.90f, 0.90f, 0.93f),
        Scrollbar = new(1, 1, 1, 0.28f),
        ScrollbarActive = new(1, 1, 1, 0.55f),
        Scrim = new(0, 0, 0, 0.55f),
        Glass = new GlassStyle
        {
            Tint = new(0.10f, 0.11f, 0.14f, 0.08f),
            Blur = 5,
            Depth = 36,
            LensWidth = 28,
            Chroma = 0.35f,
            Magnify = 0.08f,
            Saturation = 1.4f,
            Rim = new(1, 1, 1, 0.5f),
            MinContrast = 4.5f,
            Shadow = new BoxShadow(0, 8, 24, new ColorF(0, 0, 0, 0.35f)),
        },
    };

    /// <summary>The light theme.</summary>
    public static Theme Light { get; } = new()
    {
        IsDark = false,
        Background = new(0.945f, 0.949f, 0.961f),
        Surface = new(1f, 1f, 1f),
        RaisedSurface = new(1f, 1f, 1f),
        Border = new(0.80f, 0.81f, 0.84f),
        Text = new(0.10f, 0.11f, 0.13f),
        MutedText = new(0.40f, 0.42f, 0.48f),
        Accent = new(0.15f, 0.42f, 0.92f),
        OnAccent = new(1f, 1f, 1f),
        Field = new(1f, 1f, 1f),
        FieldBorder = new(0.72f, 0.73f, 0.77f),
        Track = new(0.82f, 0.83f, 0.86f),
        Knob = new(1f, 1f, 1f),
        KnobShadow = new(0f, 0f, 0f, 0.30f),
        CardShadow = new BoxShadow(0, 1, 2, new ColorF(0, 0, 0, 0.04f)),
        PopupShadow = new BoxShadow(0, 6, 18, new ColorF(0, 0, 0, 0.18f)),
        Hover = new(0, 0, 0, 0.05f),
        Well = new(0, 0, 0, 0.04f),
        Pressed = new(0, 0, 0, 0.10f),
        Stripe = new(0, 0, 0, 0.03f),
        FocusRing = new(0.15f, 0.42f, 0.92f),
        Selection = new(0.20f, 0.45f, 0.95f, 0.28f),
        Error = new(0.82f, 0.13f, 0.25f),
        SpellError = new(0.86f, 0.10f, 0.10f),
        Match = new(1f, 0.74f, 0.05f, 0.32f),
        Success = new(0.09f, 0.55f, 0.30f),
        Warning = new(0.78f, 0.48f, 0.02f),
        Tooltip = new(0.14f, 0.15f, 0.17f, 0.96f),
        TooltipText = new(0.96f, 0.96f, 0.97f),
        Scrollbar = new(0, 0, 0, 0.30f),
        ScrollbarActive = new(0, 0, 0, 0.55f),
        Scrim = new(0, 0, 0, 0.32f),
        Glass = new GlassStyle
        {
            Tint = new(1f, 1f, 1f, 0.30f),
            Blur = 5,
            Depth = 36,
            LensWidth = 28,
            Chroma = 0.35f,
            Magnify = 0.08f,
            Saturation = 1.4f,
            Rim = new(1, 1, 1, 0.85f),
            MinContrast = 4.5f,
            Shadow = new BoxShadow(0, 6, 20, new ColorF(0, 0, 0, 0.16f)),
        },
    };

    /// <summary>
    /// Follows the OS: <see cref="Dark"/> while it prefers dark, <see cref="Light"/> otherwise, switching when the
    /// setting changes. A placeholder: windows resolve it with <see cref="Resolve"/>; never drawn with directly.
    /// </summary>
    public static Theme System { get; } = new() { IsDark = true, FollowsSystem = true };

    /// <summary>Follows the OS like <see cref="System"/>, between an app's own pair of themes.</summary>
    public static Theme Follow(Theme light, Theme dark)
    {
        ArgumentNullException.ThrowIfNull(light);
        ArgumentNullException.ThrowIfNull(dark);
        return dark.Resolve(SystemTheme.Dark) with
        {
            FollowsSystem = true,
            _light = light.Resolve(SystemTheme.Light),
            _dark = dark.Resolve(SystemTheme.Dark),
        };
    }

    private Theme? _light, _dark;

    /// <summary>True for <see cref="System"/> and themes made by <see cref="Follow"/>.</summary>
    public bool FollowsSystem { get; private set; }

    /// <summary>
    /// The theme to draw with: for a theme that follows the OS, its light or dark one; else this one.
    /// </summary>
    public Theme Resolve(SystemTheme system)
    {
        if (!FollowsSystem)
        {
            return this;
        }

        return system == SystemTheme.Light ? _light ?? Light : _dark ?? Dark;
    }

    /// <summary>
    /// A copy of this theme with a different accent (and focus ring and selection), for brand colours.
    /// </summary>
    public Theme WithAccent(ColorF accent)
    {
        if (FollowsSystem)
        {
            return Follow(Resolve(SystemTheme.Light).WithAccent(accent), Resolve(SystemTheme.Dark).WithAccent(accent));
        }

        return this with { Accent = accent, FocusRing = accent, Selection = accent with { A = Selection.A } };
    }
}
