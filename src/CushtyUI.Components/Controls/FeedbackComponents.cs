using System.Runtime.CompilerServices;
using CushtyUI.Compositing;
using CushtyUI.Imaging;

namespace CushtyUI;

public static partial class UiComponents
{
    /// <summary>Default width and height of a <see cref="ProgressRing{TMsg}"/>, logical px.</summary>
    public const float ProgressRingSize = 96;

    /// <summary>How long a skeleton's light waits between crossings of the window, in seconds.</summary>
    public const float SkeletonRest = 0.5f;

    // How wide a skeleton's light is, in px.
    private const float SkeletonBand = 280;

    private static readonly VectorPath SpinnerArc =
        VectorPath.Parse("M12 3a9 9 0 1 1-9 9").WithStroke(2.5f, LineCap.Round, LineJoin.Round);

    /// <summary>
    /// A progress bar, filled to <paramref name="fraction"/> (0 to 1) in <paramref name="color"/>, the accent colour
    /// unless given: <c>color: Colors.Error</c> for a disk nearly full. Each new value springs in. It fills
    /// the width it is given; set one with <c>Width</c> in a row.
    /// </summary>
    private static Element<TMsg> ProgressCore<TMsg>(
        Ui<TMsg> ui,
        float fraction,
        ColorF? color = null,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct
    {
        float clamped = float.IsNaN(fraction) ? 0 : Math.Clamp(fraction, 0, 1);
        ColorF fill = color ?? ui.Theme.Accent;
        Element<TMsg> track = ProgressTrack(ui, clamped, callerFile, callerLine, callerMember);
        using (ui.Open(track))
        {
            ui.Box(id: 1).Grow(clamped).Radius(3).Fill(fill).Animate(ui.Theme.Spring).Role(Role.Decoration);
            ui.Box(id: 2).Grow(1 - clamped).Role(Role.Decoration);
        }

        return track;
    }

    /// <summary>
    /// A progress bar for work of unknown length: a segment sliding across the track in <paramref name="color"/>, the
    /// accent colour unless given, run by the compositor.
    /// </summary>
    private static Element<TMsg> ProgressCore<TMsg>(
        Ui<TMsg> ui,
        ColorF? color = null,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct
    {
        Element<TMsg> track = ProgressTrack(ui, -1, callerFile, callerLine, callerMember);
        using (ui.Open(track))
        {
            Element<TMsg> slider = ui.Box(id: 3)
                .Direction(Axis.Row)
                .Absolute(0, 0)
                .FillWidth()
                .FillHeight()
                .Role(Role.Decoration)
                .Loop(LoopKind.Slide, 1.6f, -0.4f, 1.4f);
            using (ui.Open(slider))
            {
                ui.Box().Grow(0.4f).Radius(3).Fill(color ?? ui.Theme.Accent);
                ui.Box().Grow(0.6f);
            }
        }

        return track;
    }

    private static Element<TMsg> ProgressTrack<TMsg>(
        Ui<TMsg> ui,
        float value,
        string callerFile,
        int callerLine,
        string callerMember) where TMsg : struct
    {
        return ui.Box(callerFile: callerFile, callerLine: callerLine, callerMember: callerMember)
            .Direction(Axis.Row)
            .Height(6)
            .MinWidth(40)
            .Radius(3)
            .Fill(ui.Theme.Track)
            .Clip()
            .ProgressValue(value);
    }

    /// <summary>
    /// A ring filled clockwise from 12 o'clock to <paramref name="fraction"/> (0 to 1), <paramref name="thickness"/>
    /// px wide, over a track in the theme's track colour.
    /// </summary>
    private static Element<TMsg> ProgressRingCore<TMsg>(
        Ui<TMsg> ui,
        float fraction,
        float thickness = 10,
        ColorF? from = null,
        ColorF? to = null,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct
    {
        float clamped = float.IsNaN(fraction) ? 0 : Math.Clamp(fraction, 0, 1);
        ColorF start = from ?? ui.Theme.Accent;
        return ui.Box(callerFile: callerFile, callerLine: callerLine, callerMember: callerMember)
            .Direction(Axis.Column)
            .Size(ProgressRingSize, ProgressRingSize)
            .Center()
            .RingArc(start, to ?? start, clamped * 360, thickness, ui.Theme.Track, ProgressRingSize * 100)
            .ProgressValue(clamped);
    }

    /// <summary>
    /// A turning arc in the accent colour (20 x 20; <c>Size</c> changes it), for waits of unknown length.
    /// </summary>
    private static Element<TMsg> SpinnerCore<TMsg>(
        Ui<TMsg> ui,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct
    {
        return ui.Icon(SpinnerArc, callerFile: callerFile, callerLine: callerLine, callerMember: callerMember)
            .Size(20, 20)
            .TextColor(ui.Theme.Accent)
            .Loop(LoopKind.Spin, 0.9f)
            .ProgressValue(-1);
    }

    /// <summary>
    /// A block standing in for content still loading: a line of text 14 px tall by default, with a compositor-driven
    /// sweep light. A screen reader passes it by unless it has a label: give one of a group a <c>label: "Loading"</c>.
    /// </summary>
    private static Element<TMsg> SkeletonCore<TMsg>(
        Ui<TMsg> ui,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct
    {
        Theme theme = ui.Theme;
        Element<TMsg> block = ui.Box(callerFile: callerFile, callerLine: callerLine, callerMember: callerMember)
            .Height(14)
            .Radius(6)
            .Fill(theme.Track)
            .Clip();
        ColorF light = theme.IsDark ? new ColorF(1, 1, 1, 0.08f) : new ColorF(1, 1, 1, 0.6f);
        ColorF none = light.WithAlpha(0);
        using (ui.Open(block))
        {
            Element<TMsg> band = ui.Box(id: 1)
                .Direction(Axis.Row)
                .Absolute(0, 0)
                .Width(SkeletonBand)
                .FillHeight()
                .Role(Role.Decoration)
                .Loop(LoopKind.Sweep, SkeletonRest);
            using (ui.Open(band))
            {
                ui.Box(id: 1).Grow().FillHeight().Gradient(GradientFill.Linear(none, light, 90));
                ui.Box(id: 2).Grow().FillHeight().Gradient(GradientFill.Linear(light, none, 90));
            }
        }

        return block;
    }
}
