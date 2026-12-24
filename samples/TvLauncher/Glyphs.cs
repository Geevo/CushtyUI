using CushtyUI.Imaging;

/// <summary>The launcher's icons: lines on a 24 px grid.</summary>
internal static class Glyphs
{
    public static readonly VectorPath Search = Line("M11 4a7 7 0 1 1 0 14 7 7 0 0 1 0-14zM20 20l-4-4");
    public static readonly VectorPath Gear = Line(
        "M10.4 5.3L10.6 2.9L13.4 2.9L13.6 5.3L15.6 6.1L17.5 4.6L19.4 6.5L17.9 8.4L18.7 10.4L21.1 " +
        "10.6L21.1 13.4L18.7 13.6L17.9 15.6L19.4 17.5L17.5 19.4L15.6 17.9L13.6 18.7L13.4 21.1L10." +
        "6 21.1L10.4 18.7L8.4 17.9L6.5 19.4L4.6 17.5L6.1 15.6L5.3 13.6L2.9 13.4L2.9 10.6L5.3 10.4" +
        "L6.1 8.4L4.6 6.5L6.5 4.6L8.4 6.1z" +
        "M12 9.2a2.8 2.8 0 1 1 0 5.6 2.8 2.8 0 0 1 0-5.6z");
    public static readonly VectorPath House = Line("M3.5 11.5L12 4l8.5 7.5M6 9.5V20h12V9.5M10 20v-6h4v6");
    public static readonly VectorPath Television = Line("M3 5h18v12H3zM8 21h8");
    public static readonly VectorPath Eye = Line(EyePath);
    public static readonly VectorPath EyeOff = Line(EyePath + "M4 20L20 4");
    public static readonly VectorPath Grid = Line(
        "M4 4h6.5v6.5H4zM13.5 4H20v6.5h-6.5zM4 13.5h6.5V20H4zM13.5 13.5H20V20h-6.5z");
    public static readonly VectorPath Sort = Line("M4 6h16M4 12h11M4 18h6");
    public static readonly VectorPath Drop = Line("M12 3s6.5 7 6.5 11.5a6.5 6.5 0 0 1-13 0C5.5 10 12 3 12 3z");
    public static readonly VectorPath Wave = Line("M2 9c3.3-4 6.7-4 10 0s6.7 4 10 0M2 16c3.3-4 6.7-4 10 0s6.7 4 10 0");
    public static readonly VectorPath Bell = Line(
        "M6 10a6 6 0 0 1 12 0c0 5 2 6.5 2 6.5H4S6 15 6 10zM10 20a2.2 2.2 0 0 0 4 0M12 2.5V4");
    public static readonly VectorPath Check = Line("M4.5 12.5l5 5L19.5 7");
    public static readonly VectorPath Close = Line("M6 6l12 12M18 6L6 18");
    public static readonly VectorPath Clock = Line("M12 3.5a8.5 8.5 0 1 1 0 17 8.5 8.5 0 0 1 0-17zM12 7.5V12l3 2");
    public static readonly VectorPath Moon = Line("M20 14.5A8.5 8.5 0 0 1 9.5 4a8.5 8.5 0 1 0 10.5 10.5z");
    public static readonly VectorPath Reset = Line("M3.5 12a8.5 8.5 0 1 0 2.8-6.3L3.5 8M3.5 3.5V8H8");
    public static readonly VectorPath Open = Line("M5 12h14M13 6l6 6-6 6").Directional();
    public static readonly VectorPath MoveBack = Line("M15 5l-7 7 7 7").Directional();
    public static readonly VectorPath MoveOn = Line("M9 5l7 7-7 7").Directional();
    public static readonly VectorPath Speaker = Line(
        "M11 5L6 9H3v6h3l5 4zM15.5 9a4.2 4.2 0 0 1 0 6M18.5 6a8.5 8.5 0 0 1 0 12");
    public static readonly VectorPath Move = Line(
        "M12 3v18M3 12h18M9 6l3-3 3 3M9 18l3 3 3-3M6 9l-3 3 3 3M18 9l3 3-3 3");
    public static readonly VectorPath Recent = Line("M3.5 12a8.5 8.5 0 1 0 2.8-6.3L3.5 8M3.5 3.5V8H8M12 7.5V12l3 2");
    public static readonly VectorPath Chip = Line(
        "M6 6h12v12H6zM10 10h4v4h-4zM9 2.5V6M15 2.5V6M9 18v3.5M15 18v3.5M2.5 9H6M2.5 15H6M18 9h3.5M18 15h3.5");
    public static readonly VectorPath Star = Line(StarPath);
    public static readonly VectorPath StarFull = VectorPath.Parse(StarPath);

    public static readonly VectorPath Wifi = Line(WifiPath);
    public static readonly VectorPath NoNetwork = Line(
        "M2.5 9.5a14 14 0 0 1 19 0M9.3 16.8a4.2 4.2 0 0 1 5.4 0M12 20.2h.01M4 21L20 4");
    public static readonly VectorPath Vpn = Line(
        "M12 3l7.5 2.8V11c0 4.8-3 8.2-7.5 10-4.5-1.8-7.5-5.2-7.5-10V5.8zM8.7 11.8l2.3 2.3 4.3-4.3");
    public static readonly VectorPath Lan = Line("M9 3h6v5H9zM3 16h6v5H3zM15 16h6v5h-6zM12 8v4M6 16v-4h12v4");

    // The Assistant's four dots, as the TV's own home screen has them: on the button that opens it.
    public static readonly VectorPath GoogleBlue = Dot(6.9f, 7.9f, 5.9f);
    public static readonly VectorPath GoogleRed = Dot(17.0f, 11.0f, 2.9f);
    public static readonly VectorPath GoogleYellow = Dot(17.1f, 18.6f, 3.4f);
    public static readonly VectorPath GoogleGreen = Dot(21.6f, 7.5f, 1.4f);

    private const string WifiPath =
        "M2.5 9.5a14 14 0 0 1 19 0M6 13.2a9 9 0 0 1 12 0M9.3 16.8a4.2 4.2 0 0 1 5.4 0M12 20.2h.01";

    private const string EyePath =
        "M2 12s3.5-7 10-7 10 7 10 7-3.5 7-10 7S2 12 2 12zM12 9a3 3 0 1 1 0 6 3 3 0 0 1 0-6z";

    private const string StarPath =
        "M12 3l2.8 5.7 6.2.9-4.5 4.4 1.1 6.2L12 17.3 6.4 20.2l1.1-6.2L3 9.6l6.2-.9z";

    private static VectorPath Dot(float x, float y, float radius)
    {
        string arc = FormattableString.Invariant($"a{radius} {radius} 0 1 1");
        return VectorPath.Parse(
            FormattableString.Invariant($"M{x - radius} {y}{arc} {2 * radius} 0{arc} {-2 * radius} 0z"));
    }

    private static VectorPath Line(string path) =>
        VectorPath.Parse(path).WithStroke(2, LineCap.Round, LineJoin.Round);
}
