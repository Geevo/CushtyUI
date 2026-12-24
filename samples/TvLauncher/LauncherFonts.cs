/// <summary>The light face of the clock, from the system: the TV's Roboto, or Segoe UI on a PC.</summary>
public static class LauncherFonts
{
    private static readonly string[] LightFaces =
    [
        "/system/fonts/Roboto-Light.ttf",
        @"C:\Windows\Fonts\segoeuil.ttf",
    ];

    public static FontId? Light { get; private set; }

    public static void Add(FontLibrary fonts)
    {
        string? file = LightFaces.FirstOrDefault(File.Exists);
        Light = file == null ? null : fonts.Add(file);
    }
}
