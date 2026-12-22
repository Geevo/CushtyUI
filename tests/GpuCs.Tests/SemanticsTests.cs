using GpuCs.Hosting;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

public enum Act : byte { None, Wifi, Dark, Volume, OpenFont, CloseFont, PickFont, Save }

public readonly record struct SMsg(Act Act, int Arg = 0);

/// <summary>A small settings screen with every control, driven only by role and name in the tests.</summary>
internal sealed class SettingsApp : App<SMsg>
{
    public static readonly string[] Fonts = ["Inter", "Noto Sans", "Source Serif"];
    public bool Wifi = true, Dark;
    public int Font, Saves;
    public readonly SliderState Volume = new(0, 100, 35, step: 1);
    public readonly TextEditor Name = new();
    private bool _fontOpen;

    protected override void Render()
    {
        Root.Pad(16).Gap(8);
        Text("Settings").FontSize(18).Bold();
        Checkbox("Wi-Fi", Wifi, new SMsg(Act.Wifi)).Id(1);
        Switch("Dark mode", Dark, new SMsg(Act.Dark)).Id(2);
        Slider(Volume, new SMsg(Act.Volume)).Id(3).Width(200).Label("Volume");
        TextField(Name, "Your name").Id(4).Width(200);
        using (Row().Id(5).Width(200).PadX(10).PadY(6).Radius(6).Fill(Theme.Dark.Field).Label("Font")
            .OnClick(new SMsg(_fontOpen ? Act.CloseFont : Act.OpenFont)))
        {
            Text(Fonts[Font]).Grow();
            if (_fontOpen)
            {
                using (Popup().Id(1).OnDismiss(new SMsg(Act.CloseFont)))
                {
                    for (int i = 0; i < Fonts.Length; i++)
                    {
                        Text(Fonts[i]).Id(i).PadX(8).PadY(4).OnClick(new SMsg(Act.PickFont, i));
                    }
                }
            }
        }

        Text("Save").Id(6).PadX(14).PadY(7).Radius(6).Fill(Theme.Dark.Accent).OnClick(new SMsg(Act.Save));
        Text("Saved").Id(7).Opacity(0); // invisible: dumped as hidden
    }

    protected override void Update(UiContext ui, SMsg message)
    {
        switch (message.Act)
        {
            case Act.Wifi:
                Wifi = !Wifi;
                break;
            case Act.Dark:
                Dark = !Dark;
                break;
            case Act.OpenFont:
                _fontOpen = true;
                break;
            case Act.CloseFont:
                _fontOpen = false;
                break;
            case Act.PickFont:
                Font = message.Arg;
                _fontOpen = false;
                break;
            case Act.Save:
                Saves++;
                break;
        }
    }
}

public class SemanticsTests
{
    internal static HeadlessHost Host(SettingsApp app, FontLibrary fonts) =>
        new(app, new HeadlessOptions { Width = 320, Height = 400, Fonts = fonts, Render = false });

    [Test]
    public async Task TheDumpNamesEveryControlAndIsStable()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var first = Host(new SettingsApp(), fonts);
        using var second = Host(new SettingsApp(), fonts);
        first.Settle();
        second.Settle();
        string dump = first.Dump();
        await Assert.That(second.Dump()).IsEqualTo(dump);
        // Bounds come from the bundled fonts, so they don't move with system fonts.
        await Assert.That(dump).IsEqualTo("""
            window #1 [0,0 320x400]
              text "Settings" #2 [16,16 288x25]
              checkbox "Wi-Fi" checked focusable id=1 #3 [16,49 288x25]
              switch "Dark mode" off focusable id=2 #7 [16,82 288x26]
              slider "Volume" value=35 range=0..100 focusable id=3 #11 [16,116 200x20]
              textfield "Your name" value="" placeholder focusable id=4 #15 [16,144 200x31]
              button "Font" focusable id=5 #16 [16,183 200x31]
              button "Save" focusable id=6 #18 [16,222 288x33]
              text "Saved" hidden id=7 #19 [16,263 288x19]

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
        await Assert.That(app.Wifi).IsFalse();
        await Assert.That(host.Find("Wi-Fi").Is(SemanticState.Checked)).IsFalse();

        host.Click("Dark mode");
        host.Settle();
        await Assert.That(host.Find("Dark mode", Role.Switch).Is(SemanticState.Checked)).IsTrue();

        host.Focus("Volume", Role.Slider);
        for (int i = 0; i < 3; i++)
        {
            host.Key(Keys.Right);
        }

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
            ui.Root.Pad(8).Gap(8);
            ui.Text("Help").Id(1).Pad(6).Tooltip("Opens the manual");
            using (var listElement = ui.Column().Id(2).Height(100).Virtualize(1000, 20).Label("Messages"))
            {
                foreach (int row in listElement.RowsOnScreen)
                {
                    ui.Text($"Message {row}").Id(row).Height(20);
                }
            }
        });
        using var host = new HeadlessHost(app,
            new HeadlessOptions { Width = 300, Height = 200, Fonts = fonts, Render = false });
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

    // A viewer's text is a document to browse, not a group of controls, as the web's role="document".
    [Test]
    public async Task AViewerIsADocument()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(
            new DocumentApp(),
            new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts });
        host.Settle();
        SemanticNode document = host.Find("Text", Role.Document);
        await Assert.That(document).IsNotNull();
        await Assert.That(host.Dump()).Contains("document \"Text\"");
        await Assert.That(host.Semantics()[host.Find("First line").Parent]).IsEqualTo(document);
    }

    [Test]
    public async Task ASkeletonIsReadOnlyWhenItHasALabel()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SceneApp(ui =>
        {
            ui.Skeleton(label: "Loading people").Width(100);
            ui.Skeleton().Width(100);
        });
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 300, Height = 200, Fonts = fonts });
        host.Settle();
        await Assert.That(host.Find("Loading people", Role.Group).Bounds.Width).IsEqualTo(100f);
        await Assert.That(host.Semantics().Count(node => node.Role == Role.Group)).IsEqualTo(1);
    }
}

internal sealed class DocumentApp : App<int>
{
    protected override void Render()
    {
        using (Column().Id(1).Grow().Role(Role.Document).Label("Text"))
        {
            Text("First line").Id(1);
            Text("Second line").Id(2);
        }
    }

    protected override void Update(UiContext ctx, int msg)
    {
    }
}
