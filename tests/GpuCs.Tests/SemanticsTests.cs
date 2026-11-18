using GpuCs.Desktop;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

public enum Act : byte { None, WiFi, Dark, Volume, OpenFont, CloseFont, PickFont, Save }

public readonly record struct SMsg(Act Act, int Arg = 0);

/// <summary>A small settings screen with every control, driven only by role and name in the tests.</summary>
internal sealed class SettingsApp : UiApp<SMsg>
{
    public static readonly string[] Fonts = ["Inter", "Noto Sans", "Source Serif"];
    public bool WiFi = true, Dark;
    public int Font, Saves;
    public readonly SliderState Volume = new(0, 100, 35, step: 1);
    public readonly TextEditor Name = new();
    private bool _fontOpen;

    protected override void Render(Ui<SMsg> ui)
    {
        ui.Root.Padding(16).Gap(8);
        ui.Text("Settings").FontSize(18).Bold();
        ui.Checkbox(WiFi, new SMsg(Act.WiFi), "Wi-Fi").Key(1);
        ui.Switch(Dark, new SMsg(Act.Dark), "Dark mode").Key(2);
        ui.Slider(Volume, new SMsg(Act.Volume)).Key(3).Width(200).Label("Volume");
        ui.TextField(Name, "Your name").Key(4).Width(200);
        using (ui.Row().Key(5).Width(200).Padding(10, 6).Radius(6).Fill(Theme.Dark.Field).Label("Font")
            .OnClick(new SMsg(_fontOpen ? Act.CloseFont : Act.OpenFont)).Begin())
        {
            ui.Text(Fonts[Font]).Grow();
            if (_fontOpen)
                using (ui.Popup().Key(1).OnDismiss(new SMsg(Act.CloseFont)).Begin())
                    for (int i = 0; i < Fonts.Length; i++)
                        ui.Text(Fonts[i]).Key(i).Padding(8, 4).OnClick(new SMsg(Act.PickFont, i));
        }
        ui.Text("Save").Key(6).Padding(14, 7).Radius(6).Fill(Theme.Dark.Accent).OnClick(new SMsg(Act.Save));
        ui.Text("Saved").Key(7).Opacity(0); // invisible: dumped as hidden
    }

    protected override void Update(UiContext ui, SMsg m)
    {
        switch (m.Act)
        {
            case Act.WiFi: WiFi = !WiFi; break;
            case Act.Dark: Dark = !Dark; break;
            case Act.OpenFont: _fontOpen = true; break;
            case Act.CloseFont: _fontOpen = false; break;
            case Act.PickFont: Font = m.Arg; _fontOpen = false; break;
            case Act.Save: Saves++; break;
        }
    }
}

public class SemanticsTests
{
    private static HeadlessHost Host(SettingsApp app, FontLibrary fonts) =>
        new(app, new HeadlessOptions { Width = 320, Height = 400, Fonts = fonts, Render = false });

    [Test]
    public async Task TheDumpNamesEveryControlAndIsStable()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var a = Host(new SettingsApp(), fonts);
        using var b = Host(new SettingsApp(), fonts);
        a.Settle();
        b.Settle();
        string dump = a.Dump();
        await Assert.That(b.Dump()).IsEqualTo(dump);
        // Bounds come from the bundled fonts, so they don't move with system fonts.
        await Assert.That(dump).IsEqualTo("""
            window #1 [0,0 320x400]
              text "Settings" #2 [16,16 288x25]
              checkbox "Wi-Fi" checked focusable key=1 #3 [16,49 288x25]
              switch "Dark mode" off focusable key=2 #7 [16,82 288x26]
              slider "Volume" value=35 range=0..100 focusable key=3 #11 [16,116 200x20]
              textfield "Your name" value="" placeholder focusable key=4 #15 [16,144 200x31]
              button "Font" focusable key=5 #16 [16,183 200x31]
              button "Save" focusable key=6 #18 [16,222 288x33]
              text "Saved" hidden key=7 #19 [16,263 288x19]

            """);
    }

    [Test]
    public async Task ScriptedClicksAndKeysDriveTheControlsByName()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SettingsApp();
        using var host = Host(app, fonts);
        host.Settle();

        host.Click("Wi-Fi", Role.Checkbox);
        host.Settle();
        await Assert.That(app.WiFi).IsFalse();
        await Assert.That(host.Find("Wi-Fi").Is(SemanticState.Checked)).IsFalse();

        host.Click("Dark mode");
        host.Settle();
        await Assert.That(host.Find("Dark mode", Role.Switch).Is(SemanticState.Checked)).IsTrue();

        host.Focus("Volume", Role.Slider);
        for (int i = 0; i < 3; i++) host.Key(Keys.Right);
        host.Settle();
        await Assert.That(host.Find("Volume").Value).IsEqualTo("38");
        host.Key(Keys.End);
        host.Settle();
        await Assert.That(app.Volume.Value).IsEqualTo(100f);

        host.TypeInto("Your name", "Ada Lovelace");
        host.Settle();
        await Assert.That(host.Find("Your name").Value).IsEqualTo("Ada Lovelace");
        host.Key(Keys.Backspace);
        host.Settle();
        await Assert.That(app.Name.Text.ToString()).IsEqualTo("Ada Lovelac");

        host.Click("Save", Role.Button);
        await Assert.That(app.Saves).IsEqualTo(1);
    }

    [Test]
    public async Task AMenuOpensAndPicksByKeyboard()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SettingsApp();
        using var host = Host(app, fonts);
        host.Settle();

        host.Focus("Font", Role.Button);
        host.Key(Keys.Enter);
        host.Settle();
        await Assert.That(Semantics.FindAll(host.Semantics(), null, Role.MenuItem).Count).IsEqualTo(3);
        await Assert.That(host.Find("Font", Role.Menu).Depth).IsEqualTo(2); // named by the button that opened it
        await Assert.That(host.Focused?.Name).IsEqualTo("Inter");
        host.Key(Keys.Down);
        host.Key(Keys.Down);
        await Assert.That(host.Focused?.Name).IsEqualTo("Source Serif");
        host.Key(Keys.Enter);
        host.Settle();
        await Assert.That(app.Font).IsEqualTo(2);
        await Assert.That(Semantics.FindAll(host.Semantics(), null, Role.MenuItem).Count).IsEqualTo(0);
        await Assert.That(host.Focused?.Name).IsEqualTo("Font");
    }

    [Test]
    public async Task ListsReportWhichRowsAreOnScreenAndTooltipsAppear()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SceneApp(ui =>
        {
            ui.Root.Padding(8).Gap(8);
            ui.Text("Help").Key(1).Padding(6).Tooltip("Opens the manual");
            using (var rows = ui.Column().Key(2).Height(100).Virtualize(1000, 20).Label("Messages").Begin())
                for (int i = rows.First; i < rows.End; i++)
                    ui.Text($"Message {i}").Key(i).Height(20);
        });
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 300, Height = 200, Fonts = fonts, Render = false });
        host.Settle();
        SemanticNode list = host.Find("Messages", Role.List);
        await Assert.That(host.Find("Message 0").Is(SemanticState.Visible)).IsTrue();
        await Assert.That(host.Find("Message 9").Is(SemanticState.Visible)).IsFalse(); // realised below the fold

        host.Wheel(list.Bounds.X + 10, list.Bounds.Y + 10, 0, 200); // scroll down 200 px
        host.Settle();
        await Assert.That(Semantics.FindAll(host.Semantics(), "Message 0").Count).IsEqualTo(0); // no longer realised
        await Assert.That(host.Find("Message 9").Is(SemanticState.Visible)).IsFalse();
        await Assert.That(host.Find("Message 9").Bounds.Y).IsEqualTo(27f); // scrolled above the list's top (47)
        await Assert.That(host.Find("Message 10").Is(SemanticState.Visible)).IsTrue();
        await Assert.That(host.Find("Message 10").Bounds.Y).IsEqualTo(47f);

        SemanticNode help = host.Find("Help");
        host.PointerMove(help.Bounds.X + 4, help.Bounds.Y + 4);
        host.Advance(0.8);
        host.Settle();
        SemanticNode tip = host.Find("Opens the manual", Role.Tooltip);
        await Assert.That(tip.Is(SemanticState.Visible)).IsTrue();
        await Assert.That(tip.Depth).IsEqualTo(1);
    }

    [Test]
    public async Task AScriptDrivesTheAppAndStopsAtTheFirstFailedExpectation()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SettingsApp();
        using var host = Host(app, fonts);
        var output = new StringWriter { NewLine = "\n" }; // the script's lines end the same on every OS
        int code = HeadlessScript.Execute(host, new StringReader("""
            # comments and blank lines are skipped

            click "Wi-Fi" checkbox
            expect "Wi-Fi" unchecked
            typeinto "Your name" "Grace \"Amazing\" Hopper"
            expect "Your name" value="Grace \"Amazing\" Hopper"
            focus "Volume" slider
            key end
            expect "Volume" value=100
            key shift+tab
            expect "Volume" slider unchecked
            expect "Dark mode" focused
            click "Save"
            expect "Dark mode" on
            find "never reached"
            """), output, interactive: false);
        string log = output.ToString();
        await Assert.That(code).IsEqualTo(1);
        await Assert.That(app.WiFi).IsFalse();
        await Assert.That(app.Name.Text.ToString()).IsEqualTo("Grace \"Amazing\" Hopper");
        await Assert.That(app.Volume.Value).IsEqualTo(100f);
        await Assert.That(app.Saves).IsEqualTo(1);
        await Assert.That(log).Contains("> expect \"Dark mode\" on\nerror: line 14: expected on, found: switch \"Dark mode\" off");
        await Assert.That(log).DoesNotContain("never reached\nok");
    }

    [Test]
    public async Task AScriptDragsBetweenPointsAndHoldsWhereItEnds()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SettingsApp();
        using var host = Host(app, fonts);
        RectF b = host.Find("Volume", Role.Slider).Bounds;
        float y = b.Y + b.Height / 2;
        var output = new StringWriter { NewLine = "\n" };
        int code = HeadlessScript.Execute(host, new StringReader(FormattableString.Invariant(
            $"drag {b.X + b.Width / 2} {y} {b.X} {y} hold\n")), output, interactive: false);
        await Assert.That(code).IsEqualTo(0);
        await Assert.That(app.Volume.Value).IsEqualTo(0f);
        await Assert.That(app.Volume.Held).IsTrue(); // still held: a knob can be looked at mid-drag
        code = HeadlessScript.Execute(host, new StringReader("release\n"), output, interactive: false);
        await Assert.That(code).IsEqualTo(0);
        await Assert.That(app.Volume.Held).IsFalse();
    }

    [Test]
    public async Task ScriptLinesSplitOnQuotesAndKeysParse()
    {
        await Assert.That(string.Join("|", HeadlessScript.Tokenize("""typeinto  "a \"b\" c" x\y value="1 2" "" """))).IsEqualTo("""typeinto|a "b" c|x\y|value=1 2|""");
        await Assert.That(HeadlessScript.ParseKey("ctrl+shift+Tab")).IsEqualTo((Keys.Tab, KeyModifiers.Ctrl | KeyModifiers.Shift));
        await Assert.That(HeadlessScript.ParseKey("a")).IsEqualTo(((int)'a', KeyModifiers.None));
        await Assert.That(() => HeadlessScript.Tokenize("click \"open")).Throws<FormatException>();
        await Assert.That(() => HeadlessScript.ParseKey("hyper+x")).Throws<ArgumentException>();
    }
}
