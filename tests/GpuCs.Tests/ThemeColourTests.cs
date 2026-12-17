using GpuCs.UI;

namespace GpuCs.Tests;

// Porting a chat app, its faint text, code accent and diff fills had no place in a Theme, so each was a helper picking
// a light or dark constant by IsDark, which Theme.Follow and a third theme couldn't carry; the Gallery picked its tints
// by hand the same way in 57 places. A theme carries an app's own colours, tints a colour by one rule and has a well.
public class ThemeColourTests
{
    private sealed record AppColours(ColorF Faint);

    private sealed record OtherColours(ColorF Line);

    private static readonly AppColours LightColours = new(ColorF.FromRgb(0x8A8A8A));
    private static readonly AppColours DarkColours = new(ColorF.FromRgb(0x5C5C5C));

    [Test]
    public async Task AThemeCarriesTheAppsColoursThroughFollowAndAccent()
    {
        Theme follow = Theme.Follow(
            Theme.Light with { AppColors = LightColours },
            Theme.Dark with { AppColors = DarkColours });
        await Assert.That(follow.Resolve(SystemTheme.Light).App<AppColours>()).IsSameReferenceAs(LightColours);
        await Assert.That(follow.Resolve(SystemTheme.Dark).App<AppColours>()).IsSameReferenceAs(DarkColours);

        Theme branded = follow.WithAccent(ColorF.FromRgb(0xB8266F));
        await Assert.That(branded.Resolve(SystemTheme.Light).App<AppColours>()).IsSameReferenceAs(LightColours);
        await Assert.That(branded.Resolve(SystemTheme.Dark).App<AppColours>()).IsSameReferenceAs(DarkColours);

        InvalidOperationException none = Assert.Throws<InvalidOperationException>(() => Theme.Light.App<AppColours>());
        await Assert.That(none.Message).Contains("AppColors");
        Theme other = Theme.Light with { AppColors = LightColours };
        InvalidOperationException wrong = Assert.Throws<InvalidOperationException>(() => other.App<OtherColours>());
        await Assert.That(wrong.Message).Contains("AppColours");
    }

    [Test]
    public async Task ATintShowsMoreOfItsColourOnDark()
    {
        ColorF light = Theme.Light.Tint(Theme.Light.Success);
        ColorF dark = Theme.Dark.Tint(Theme.Dark.Success, 0.16f);
        await Assert.That(light.A).IsEqualTo(0.10f).Within(0.0001f);
        await Assert.That(light with { A = 1 }).IsEqualTo(Theme.Light.Success with { A = 1 });
        await Assert.That(dark.A).IsEqualTo(0.28f).Within(0.0001f);
        await Assert.That(Theme.Dark.Tint(Theme.Dark.Accent, 0.8f).A).IsEqualTo(1f);
    }

    [Test]
    public async Task EachThemeHasAFaintWell()
    {
        await Assert.That(Theme.Light.Well).IsEqualTo(new ColorF(0, 0, 0, 0.04f));
        await Assert.That(Theme.Dark.Well).IsEqualTo(new ColorF(1, 1, 1, 0.05f));
    }
}
