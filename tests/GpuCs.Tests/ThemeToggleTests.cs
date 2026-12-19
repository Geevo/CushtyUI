using GpuCs.Hosting;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

// The quick start's theme toggle: the window follows the system until the switch is used, and the switch shows the
// theme in use by reading Colors.IsDark, the resolved theme, whether it was followed or picked.
public partial class ThemeToggleTests
{
    private sealed partial class ToggleApp : App
    {
        [Command]
        private void ToggleTheme() => Theme = Colors.IsDark ? Theme.Light : Theme.Dark;

        protected override void Render()
        {
            using (Content("Settings").Pad(16))
            {
                Switch("Dark", Colors.IsDark, ToggleThemeCommand);
            }
        }
    }

    [Test]
    public async Task TheSwitchFollowsTheSystemThenPicks()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ToggleApp();
        using var host = new HeadlessHost(app, new HeadlessOptions
        {
            Width = 300,
            Height = 200,
            Fonts = fonts,
            SystemTheme = SystemTheme.Dark,
        });
        host.Settle();
        await Assert.That(host.Find("Dark", Role.Switch).Is(SemanticState.Checked)).IsTrue();

        host.Click("Dark", Role.Switch);
        host.Settle();
        await Assert.That(app.Theme).IsSameReferenceAs(Theme.Light);
        await Assert.That(host.Find("Dark", Role.Switch).Is(SemanticState.Checked)).IsFalse();

        host.SetSystemTheme(SystemTheme.Dark);
        host.Settle();
        await Assert.That(host.Find("Dark", Role.Switch).Is(SemanticState.Checked)).IsFalse(); // picked, not followed

        host.Click("Dark", Role.Switch);
        host.Settle();
        await Assert.That(app.Theme).IsSameReferenceAs(Theme.Dark);
    }
}
