using CushtyUI.Hosting;
using CushtyUI.Imaging;
using CushtyUI.Platform.Sdl3;

namespace CushtyUI.Tests;

// An app's windows took SDL's default icon and app id, so the desktop showed a generic icon in the task bar and
// couldn't match the windows to the app's .desktop file. DesktopOptions.Icon and AppId set them.
public class WindowIconTests
{
    // A disc in a 24-unit view box that states it's 24 px square.
    private static readonly byte[] Disc = System.Text.Encoding.UTF8.GetBytes(
        "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"24\" height=\"24\" viewBox=\"0 0 24 24\">"
        + "<circle cx=\"12\" cy=\"12\" r=\"10\" fill=\"#2060c0\"/></svg>");

    // An SVG icon is drawn at the size asked for rather than the one it states, the disc filling it.
    [Test]
    public async Task AnSvgIconIsDrawnAtTheSizeAskedFor()
    {
        IImageDecoder decoder = BuiltInDecoder.Instance;
        WindowIcon? icon = WindowIcon.Decode(Disc, 128, decoder, out string? error);
        await Assert.That(icon).IsNotNull().Because(error ?? "");
        await Assert.That((icon!.Width, icon.Height)).IsEqualTo((128, 128));
        await Assert.That(icon.Rgba.Length).IsEqualTo(128 * 128 * 4);
        int centre = ((64 * 128) + 64) * 4;
        await Assert.That(icon.Rgba[centre + 3]).IsEqualTo((byte)255);
        await Assert.That(icon.Rgba[centre + 2]).IsGreaterThan((byte)150); // blue
        await Assert.That(icon.Rgba[3]).IsEqualTo((byte)0); // the corner, outside the disc
    }

    // A bitmap comes at its own size, and bytes that are no image give no icon and say why.
    [Test]
    public async Task ABitmapIconKeepsItsSizeAndAnUnreadableOneIsNone()
    {
        IImageDecoder decoder = BuiltInDecoder.Instance;
        var drawn = new CushtyUI.Diagnostics.RgbaImage(48, 32);
        using var stream = new MemoryStream();
        CushtyUI.Diagnostics.Png.Write(drawn, stream);
        WindowIcon? icon = WindowIcon.Decode(stream.ToArray(), 128, decoder, out _);
        await Assert.That(icon).IsNotNull();
        await Assert.That((icon!.Width, icon.Height)).IsEqualTo((48, 32));

        WindowIcon? none = WindowIcon.Decode([1, 2, 3, 4], 128, decoder, out string? error);
        await Assert.That(none).IsNull();
        await Assert.That(error).IsNotNull();
    }

    // Giving an app an icon is what brings in the code that reads one, in either kind of options.
    [Test]
    public async Task OptionsWithAnIconCanReadIt()
    {
        byte[]? given = new DesktopOptions { Icon = Disc }.Icon;
        await Assert.That(given).IsSameReferenceAs(Disc);
        (WindowIcon? icon, string? error) = WindowIcon.Reader!(given!, 32);
        await Assert.That(icon).IsNotNull().Because(error ?? "");
        await Assert.That((icon!.Width, icon.Height)).IsEqualTo((32, 32));
        await Assert.That(new HeadlessOptions { Icon = Disc }.Icon).IsSameReferenceAs(Disc);
    }

    // The app id goes to SDL's app metadata, which its Wayland and X11 backends read as each window opens.
    [Test]
    [NotInParallel("SdlAppId")]
    public async Task TheAppIdGoesToSdl()
    {
        if (Environment.GetEnvironmentVariable("SDL_APP_ID") != null)
        {
            Skip.Test("SDL_APP_ID in the environment wins");
        }

        CushtyUI.Tests.Ports.Oracle.RequireSdl();
        Sdl3Window.AppId = "org.example.IconTest";
        string? set = Sdl3Window.AppId;
        Sdl3Window.AppId = null;
        await Assert.That(set).IsEqualTo("org.example.IconTest");
        await Assert.That(Sdl3Window.AppId).IsNull();
    }
}
