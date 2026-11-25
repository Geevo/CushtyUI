using GpuCs.Desktop;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>
/// What an agent new to gpu-cs tripped on building a Billing page from the docs alone,
/// each fixed in the framework.
/// </summary>
public class AgentTrialTests
{
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task TheDefaultThemesButtonsPassTheirOwnCheck(bool dark)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SceneApp(ui =>
        {
            using (ui.Row().Key(1).Padding(20).Gap(8).Begin())
            {
                ui.Button(Msg.None, "Change plan", ButtonKind.Primary).Key(1);
                ui.Button(Msg.None, "Cancel plan", ButtonKind.Destructive).Key(2);
                ui.Button(Msg.None, "Manage billing", ButtonKind.Link).Key(3).Padding(6, 4, 6, 4);
            }
        }) { Theme = dark ? Theme.Dark : Theme.Light };
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 100, Fonts = fonts });
        host.Settle();
        await Assert.That(string.Join("\n", host.Check())).IsEqualTo("");
        await Assert.That(host.Find("Manage billing", Role.Button).Bounds.Height).IsGreaterThanOrEqualTo(24);
    }

    // A problem found at every size and in both themes is one line, saying where, not one line a size, theme and row.
    [Test]
    public async Task SweepPrintsAProblemOnceWithWhereItWasFound()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SceneApp(ui =>
        {
            using (ui.Row().Key(1).Padding(20).Gap(8).Begin())
                for (int i = 0; i < 4; i++)
                    ui.Box().Key(i + 1).Size(32, 32).Fill(ui.Theme.Accent).OnClick(Msg.None); // no name
        }) { Theme = Theme.System };
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 200, Fonts = fonts, Render = false });
        host.Settle();
        var output = new StringWriter();
        int code = HeadlessScript.Execute(host, new StringReader("sweep 300x200 400x200\n"), output, interactive: false);
        string text = output.ToString();
        Console.WriteLine(text);
        await Assert.That(code).IsEqualTo(1);
        await Assert.That(text).Contains("line 1: 1 problem(s):\n[300x200 light+dark, 400x200 light+dark] tests/GpuCs.Tests/AgentTrialTests.cs:");
        await Assert.That(text).Contains("unnamed: Box ");
        await Assert.That(text).Contains("(4 alike)");
    }

    // The trial's invoice table: the header's Status column 64 px, the rows' 48, so Amount sat 16 px off its values.
    // check passed it; only a screenshot showed it.
    [Test]
    [Arguments(64f, 1)]
    [Arguments(48f, 0)]
    public async Task AHeaderWhoseColumnsMissTheRowsIsFound(float headerStatus, int expected)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SceneApp(ui =>
        {
            using (ui.Column().Key(1).Padding(20).Begin())
            {
                using (ui.Row().Key(1).Gap(16).Begin())
                {
                    ui.Text("Date").Key(1).Share();
                    ui.Text("Amount").Key(2).Share();
                    ui.Text("Status").Key(3).Width(headerStatus);
                }
                for (int i = 0; i < 4; i++)
                    using (ui.Row().Key(10 + i).Gap(16).Begin())
                    {
                        ui.Text("3 Nov").Key(1).Share();
                        ui.Text("$12.00").Key(2).Share();
                        ui.Text("Paid").Key(3).Width(48);
                    }
            }
        }) { Theme = Theme.Light };
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 600, Height = 300, Fonts = fonts, Render = false });
        host.Settle();
        List<string> problems = [.. host.Check().Where(p => p.Code == "columns").Select(p => p.ToString())];
        Console.WriteLine(string.Join("\n", problems));
        await Assert.That(problems.Count).IsEqualTo(expected);
        if (expected > 0) await Assert.That(problems[0]).Contains("Text \"Amount\"");
    }

    // The second trial: type with nothing focused said ok and sent the text nowhere, so the invite went out empty and
    // the next find said "No element" for the row it was meant to add, which read as the invite failing.
    [Test]
    public async Task TypeWithNothingFocusedFailsAndNamesTheFields()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var email = new TextEditor();
        var app = new SceneApp(ui =>
        {
            using (ui.Column().Key(1).Padding(20).Gap(8).Begin())
            {
                ui.TextField(email, "name@example.com").Key(1).Width(240).Label("Email address");
                ui.Button(Msg.None, "Send invite").Key(2);
            }
        }) { Theme = Theme.Light };
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 200, Fonts = fonts, Render = false });
        host.Settle();
        var output = new StringWriter();
        int code = HeadlessScript.Execute(host, new StringReader("type \"pat@example.com\"\n"), output, interactive: false);
        string text = output.ToString();
        Console.WriteLine(text);
        await Assert.That(code).IsEqualTo(1);
        await Assert.That(text).Contains("Nothing has focus");
        await Assert.That(text).Contains("textfield \"Email address\"");

        output = new StringWriter();
        code = HeadlessScript.Execute(host, new StringReader("click \"Email address\"\ntype \"pat@example.com\"\n"), output, interactive: false);
        await Assert.That(code).IsEqualTo(0);
        await Assert.That(email.Value).IsEqualTo("pat@example.com");
    }

    // Both agents of the second trial built their members table by hand: ui.Table's rows were 28 px, too short for a
    // name over an email, it filled its parent and so collapsed to one row in a card, and its rows selected on click
    // where each held its own buttons. A table on a page is as tall as its rows, of the height asked, its Name column
    // takes what the others leave, and with Selectable off a click on a row selects nothing.
    [Test]
    public async Task ATableInACardFitsItsTwoLineRows()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        string[] names = ["Maya Okafor", "Theo Brandt", "Priya Raman", "Sam Ito"];
        var table = new TableState(new TableColumn("Member", 160, Share: 1), new TableColumn("Role", 100), new TableColumn("Status", 90))
            { RowHeight = 48, FitRows = true, Selectable = false };
        var app = new SceneApp(ui =>
        {
            using (ui.Column().Key(1).Grow().Scroll().Begin())
            using (ui.Column().Key(1).Padding(16).Fill(ui.Theme.Surface).Radius(8).Label("Members").Begin())
            {
                using (var rows = ui.Table(table, names.Length, Msg.None).Begin())
                    for (int r = rows.First; r < rows.End; r++)
                        using (ui.TableRow(table, r).Begin())
                        {
                            using (ui.Column().Key(1).Begin())
                            {
                                ui.Text(names[r]).Key(1);
                                ui.Text($"{names[r].Split(' ')[0].ToLowerInvariant()}@harborlane.studio").Key(2).TextColor(ui.Theme.MutedText);
                            }
                            ui.Text("Editor").Key(2);
                            ui.Text("Active").Key(3);
                        }
                ui.Text("4 members").Key(2);
            }
        }) { Theme = Theme.Light };
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 640, Height = 600, Fonts = fonts, Render = false });
        host.Settle();
        Console.WriteLine(host.ElementDump());

        // Each cell reads as its name and email, two lines tall, clear of the row under it.
        string Cell(int r) => $"{names[r]} {names[r].Split(' ')[0].ToLowerInvariant()}@harborlane.studio";
        for (int r = 0; r < names.Length; r++)
        {
            SemanticNode cell = host.Find(Cell(r), Role.TableCell);
            await Assert.That(cell.Is(SemanticState.Visible)).IsTrue();
            await Assert.That(cell.Bounds.Height).IsGreaterThanOrEqualTo(36);
            if (r > 0) await Assert.That(cell.Bounds.Y).IsGreaterThanOrEqualTo(host.Find(Cell(r - 1), Role.TableCell).Bounds.Bottom);
        }
        RectF table0 = host.Find(Cell(0), Role.TableCell).Bounds, after = host.Find("4 members").Bounds;
        await Assert.That(after.Y).IsGreaterThan(host.Find(Cell(3), Role.TableCell).Bounds.Bottom); // the card holds all four rows
        await Assert.That(after.Y - table0.Y).IsLessThan(4 * 48 + 40);

        // The Member column takes the card's width; its title stays over its cells.
        SemanticNode header = host.Find("Member", Role.ColumnHeader);
        await Assert.That(header.Bounds.Width).IsGreaterThan(300);
        await Assert.That(MathF.Abs(header.Bounds.X - table0.X)).IsLessThan(1.5f);
        await Assert.That(MathF.Abs(header.Bounds.Width - table0.Width)).IsLessThan(1.5f);
        await Assert.That(string.Join("\n", host.Check())).IsEqualTo("");

        host.Click(Cell(1), Role.TableCell);
        await Assert.That(table.IsSelected(1)).IsFalse();
    }

    // A test app's invite form: a bad email's error came under the field below the window's edge, so pressing Enter seemed to
    // do nothing (check passed it), and it took ten lines and a ScrollIntoView found by grep to tie the message to the
    // field. ui.Field names the control by its label, marks it invalid with the message as its description, and
    // scrolls the message into view when it appears.
    [Test]
    public async Task AFieldsErrorNamesItAndScrollsIntoViewWhenItAppears()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var email = new TextEditor();
        string? error = null;
        var app = new SceneApp(ui =>
        {
            using (ui.Column().Key(1).Grow().Scroll().Padding(16).Gap(12).Begin())
            {
                ui.Button(Msg.Toggle, "Send invite", ButtonKind.Primary).Key(1);
                ui.Box().Key(2).Height(170);
                using (ui.Field("Email address", error, "They get a link to join.").Key("email").Width(260).Begin())
                    ui.TextField(email, "name@example.com").Key(1);
                ui.Box().Key(3).Height(8);
            }
        }, _ => error = "Enter an email address like name@example.com.") { Theme = Theme.Light };
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 360, Height = 300, Fonts = fonts, Render = false });
        host.Settle();

        SemanticNode field = host.Find("Email address"); // the field, not its label
        await Assert.That(field.Role).IsEqualTo(Role.TextField);
        await Assert.That(field.Description).IsEqualTo("They get a link to join.");
        await Assert.That(string.Join("\n", host.Check())).IsEqualTo("");

        host.Click("Send invite");
        host.Settle();
        field = host.Find("Email address", Role.TextField);
        await Assert.That(field.Is(SemanticState.Invalid)).IsTrue();
        await Assert.That(field.ToString()).Contains(" invalid");
        await Assert.That(field.Description).IsEqualTo("Enter an email address like name@example.com.");
        SemanticNode message = host.Find("Enter an email address like name@example.com.", Role.Text);
        await Assert.That(message.Is(SemanticState.Visible)).IsTrue();
        await Assert.That(message.Bounds.Bottom).IsLessThanOrEqualTo(300);
        await Assert.That(string.Join("\n", host.Check())).IsEqualTo("");
    }

    // Each member row's "Remove {name}" button: Label took only a string, so a name per row was a string per row per
    // render. Label(span) takes ui.Format's text and keeps the string it made while the name stays the same.
    [Test]
    public async Task ALabelFormattedPerRowKeepsItsStringAcrossRenders()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        string[] names = ["Maya", "Theo", "Priya"];
        int renders = 0;
        var app = new SceneApp(ui =>
        {
            using (ui.Column().Key(1).Padding(16).Gap(8).Begin())
            {
                ui.Button(Msg.Toggle, "Refresh").Key(1);
                ui.Text($"{renders++} renders").Key(2);
                for (int i = 0; i < names.Length; i++)
                    ui.Button(Msg.None, "Remove", ButtonKind.Link).Key(10 + i).Label(ui.Format($"Remove {names[i]}"));
            }
        }) { Theme = Theme.Light };
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 300, Height = 240, Fonts = fonts, Render = false });
        host.Settle();
        SemanticNode theo = host.Find("Remove Theo", Role.Button);
        await Assert.That(host.Elements.TryInspect(theo.VisualId - 1, out ElementInfo before)).IsTrue();

        host.Click("Refresh");
        host.Settle();
        await Assert.That(renders).IsGreaterThan(1);
        await Assert.That(host.Elements.TryInspect(host.Find("Remove Theo", Role.Button).VisualId - 1, out ElementInfo after)).IsTrue();
        await Assert.That(after.Label).IsEqualTo("Remove Theo");
        // The same string, not an equal one: what proves nothing was made, under the JIT too, where allocations
        // aren't counted.
        await Assert.That(ReferenceEquals(before.Label, after.Label)).IsTrue();
    }

    // Both agents drew a status pill by hand, a Row, a fill at some alpha and a colour picked until check passed. A
    // badge of each tone reads in both themes on the page and on a card, and keeps its width in a table cell.
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task ABadgeOfEachToneReadsAndKeepsItsWidth(bool dark)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        NoticeKind[] kinds = [NoticeKind.Info, NoticeKind.Success, NoticeKind.Warning, NoticeKind.Error, NoticeKind.Neutral];
        string[] says = ["Invited", "Active", "Pending", "Failed", "Away"];
        var table = new TableState(new TableColumn("Member", 160), new TableColumn("Status", 140)) { FitRows = true, Selectable = false };
        var app = new SceneApp(ui =>
        {
            using (ui.Column().Key(1).Grow().Fill(ui.Theme.Background).Padding(16).Gap(12).Begin())
            {
                using (ui.Row().Key(1).Gap(8).Begin())
                    for (int i = 0; i < kinds.Length; i++) ui.Badge(says[i], kinds[i]).Key(i);
                using (ui.Column().Key(2).Padding(12).Fill(ui.Theme.Surface).Radius(8).Begin())
                using (var rows = ui.Table(table, kinds.Length, Msg.None).Begin())
                    for (int r = rows.First; r < rows.End; r++)
                        using (ui.TableRow(table, r).Begin())
                        {
                            ui.Text("Maya Okafor").Key(1);
                            ui.Badge(says[r], kinds[r]).Key(2);
                        }
            }
        }) { Theme = dark ? Theme.Dark : Theme.Light };
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 520, Height = 360, Fonts = fonts, Render = false });
        host.Settle();
        await Assert.That(string.Join("\n", host.Check())).IsEqualTo("");
        // The pill round each "Pending": the Row its text is in, as wide on the page as in the 140 px cell.
        List<float> pills = [];
        for (int id = 0; host.Elements.TryInspect(id, out ElementInfo e) || id < 4096; id++)
            if (e.Text == "Pending" && host.Elements.TryInspect(e.Parent, out ElementInfo pill)) pills.Add(pill.Bounds.Width);
        await Assert.That(pills.Count).IsEqualTo(2);
        await Assert.That(MathF.Abs(pills[0] - pills[1])).IsLessThan(1);
        await Assert.That(pills[1]).IsLessThan(100);
    }

    // A loop's rows that fail alike but say different things, faint text "Row 0" to "Row 3", fold into one line: the
    // trial's sweep printed one line for each row's text.
    [Test]
    public async Task RowsFailingAlikeWithDifferentTextFoldIntoOneLine()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SceneApp(ui =>
        {
            using (ui.Column().Key(1).Grow().Fill(ui.Theme.Background).Padding(20).Gap(8).Begin())
                for (int i = 0; i < 4; i++)
                    ui.Text($"Row {i}").Key(i + 1).TextColor(ui.Theme.MutedText.WithAlpha(0.3f));
        }) { Theme = Theme.Dark };
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts, Render = false });
        host.Settle();
        var output = new StringWriter();
        HeadlessScript.Execute(host, new StringReader("check\n"), output, interactive: false);
        string text = output.ToString();
        Console.WriteLine(text);
        await Assert.That(text).Contains("1 problem(s)");
        await Assert.That(text).Contains("(4 alike)");
    }

    // Wrap() on a row did nothing: it set the row's text wrapping, and a row has no text. Chips in a narrow row now
    // wrap onto a second line, as WrapItems() does.
    [Test]
    public async Task WrapOnARowWrapsItsItems()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SceneApp(ui =>
        {
            using (ui.Row().Key(1).Width(200).Gap(8).Wrap().Begin())
                for (int i = 0; i < 4; i++) ui.Box().Key(i + 1).Size(80, 24);
        }) { Theme = Theme.Dark };
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts, Render = false });
        host.Settle();
        var tops = new HashSet<float>();
        for (int id = 0; id < 64; id++)
            if (host.Elements.TryInspect(id, out ElementInfo e) && e.Bounds.Width == 80) tops.Add(e.Bounds.Y);
        await Assert.That(tops.Count).IsEqualTo(2);
    }

    private static int LineHere([System.Runtime.CompilerServices.CallerLineNumber] int line = 0) => line;

    // Two cards, each made by the same line in a loop; the window's smallest is 300x200.
    private static HeadlessHost TwoCards(FontLibrary fonts, out int line)
    {
        int madeAt = 0;
        var app = new SceneApp(ui =>
        {
            using (ui.Column().Key(1).Padding(20).Gap(8).Begin())
            {
                for (int i = 0; i < 2; i++)
                {
                    madeAt = LineHere() + 1; // the line below
                    using (ui.Column().Key(i + 1).Padding(8).Begin())
                    {
                        ui.Text($"Card {i}").Key(1);
                    }
                }
            }
        }) { Theme = Theme.Dark };
        var options = new HeadlessOptions
        {
            Width = 400, Height = 300, MinWidth = 300, MinHeight = 200, Fonts = fonts, Render = false,
        };
        var host = new HeadlessHost(app, options);
        host.Settle();
        line = madeAt;
        return host;
    }

    private static string Run(HeadlessHost host, string script)
    {
        var output = new StringWriter();
        HeadlessScript.Execute(host, new StringReader(script), output, interactive: false);
        return output.ToString();
    }

    // A run says which theme it draws, which an agent otherwise guessed from a screenshot: an app's own, or, for one
    // following the system with the system's preference unknown as headless starts, dark.
    [Test]
    public async Task TheRunSaysWhichThemeItDraws()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using (HeadlessHost host = TwoCards(fonts, out _))
        {
            await Assert.That(host.ThemeDescription).IsEqualTo("dark (the app's own)");
        }

        bool drawnDark = false;
        var follows = new SceneApp(ui =>
        {
            drawnDark = ui.Theme.IsDark;
            ui.Text("Hi").Key(1);
        }) { Theme = Theme.System };
        var options = new HeadlessOptions { Width = 200, Height = 100, Fonts = fonts, Render = false };
        using var following = new HeadlessHost(follows, options);
        following.Settle();
        await Assert.That(following.ThemeDescription).IsEqualTo("dark (follows the system)");
        await Assert.That(drawnDark).IsTrue();
    }

    // The trials wanted the tree of an unnamed card they wrote: tree :line gives what that line made, each time the
    // line ran, and says so when the line made nothing.
    [Test]
    public async Task TreeOfALineGivesWhatItMade()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost host = TwoCards(fonts, out int line);
        string tree = Run(host, $"tree :{line}\n");
        await Assert.That(tree).Contains("-- 1 of 2");
        await Assert.That(tree).Contains("Card 1");
        await Assert.That(Run(host, $"tree AgentTrialTests.cs:{line}\n")).Contains("Card 0");
        await Assert.That(Run(host, "tree :1\n")).Contains("Nothing on the page was made at :1");
    }

    // A trial checked the Gallery at 800x600, under its 1000x640 smallest, and fixed what no one would see: size
    // refuses a size under the window's smallest. And shot refuses a path that isn't a PNG.
    [Test]
    public async Task SizeAndShotRefuseWhatTheWindowCantDo()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost host = TwoCards(fonts, out _);
        await Assert.That(Run(host, "size 200 200\n")).Contains("smaller than the window can be (300x200");
        await Assert.That(Run(host, "size 400 300\n")).DoesNotContain("smaller");
        await Assert.That(Run(host, "shot page\n")).Contains("give a path ending .png");
    }

    // alloc says to run a command once before measuring it, once a run, not each time.
    [Test]
    public async Task AllocGivesItsCaveatOnce()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SceneApp(ui =>
        {
            ui.Box().Key(1).Size(80, 32).OnClick(Msg.None).Role(Role.Button).Label("Again");
            ui.Text(DateTime.Now.Ticks.ToString()).Key(2); // a string made each render
        });
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 300, Height = 200, Fonts = fonts });
        host.Settle();
        string alloc = Run(host, "alloc click \"Again\"\nalloc click \"Again\"\n");
        await Assert.That(alloc).DoesNotContain("allocated 0 B");
        int said = alloc.Split("run it once before").Length - 1;
        await Assert.That(said).IsEqualTo(1);
    }

    // A fourth trial's shot "Ingredients" group found nothing: its cards were unnamed columns titled by bold text. A card
    // (a column with a fill or border) is named by bold one-line text first in it, and any container by a first child
    // with Role.Heading; a plain column with bold text first, or a title with nothing under it, names nothing.
    [Test]
    public async Task ACardIsNamedByItsTitle()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SceneApp(ui =>
        {
            Theme t = ui.Theme;
            using (ui.Column().Key(1).Padding(20).Gap(12).Begin())
            {
                using (ui.Column().Key(1).Padding(16).Gap(8).Fill(t.Surface).Border(1, t.Border).Begin())
                {
                    ui.Text("Ingredients").Key(1).Bold();
                    ui.Text("Flour, 200 g").Key(2);
                }
                using (ui.Column().Key(2).Gap(8).Begin())
                {
                    ui.Text("Method").Key(1).FontSize(18).Role(Role.Heading);
                    ui.Text("Mix and bake").Key(2);
                }
                using (ui.Column().Key(3).Gap(8).Begin())
                {
                    ui.Text("Notes").Key(1).Bold();
                    ui.Text("None yet").Key(2);
                }
                using (ui.Column().Key(4).Padding(16).Fill(t.Surface).Begin())
                    ui.Text("Alone").Key(1).Bold();
            }
        });
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 500, Fonts = fonts });
        host.Settle();
        SemanticNode card = host.Find("Ingredients", Role.Group);
        await Assert.That(card.Bounds.Height).IsGreaterThan(host.Find("Ingredients", Role.Text).Bounds.Height + 20);
        await Assert.That(host.Find("Method", Role.Group).Bounds.Height).IsGreaterThan(40);
        await Assert.That(host.Semantics().Count(s => s.Role == Role.Group && s.Name is "Notes" or "Alone")).IsEqualTo(0);

        var output = new StringWriter();
        string png = Path.Combine(Path.GetTempPath(), $"gpucs-card-{Environment.ProcessId}.png");
        int code = HeadlessScript.Execute(host, new StringReader($"shot {png} \"Ingredients\" group\n"), output, interactive: false);
        await Assert.That(code).IsEqualTo(0);
        File.Delete(png);
    }

    // A session kept open reads commands piped in: each is echoed as a script's is, so the log reads as one, and a
    // failed line doesn't end it, so the next command appended still runs.
    [Test]
    public async Task APipedSessionEchoesEachCommandAndGoesOnAfterAnError()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SceneApp(ui => ui.Button(Msg.None, "Save").Key(1));
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 300, Height = 100, Fonts = fonts, Render = false });
        var output = new StringWriter();
        HeadlessScript.Execute(host, new StringReader("click \"Sned\"\nclick \"Save\"\n"), output, interactive: true, echo: true);
        string log = output.ToString();
        await Assert.That(log).Contains("> click \"Sned\"\nerror: ");
        await Assert.That(log).EndsWith("> click \"Save\"\nok\n".ReplaceLineEndings());
    }
    // A code block's long line scrolls sideways: the line is laid out as wide as it is, not cut at the block's edge
    // (the Gallery's code dialog found it, check reporting text-fit on every card with a long line).
    [Test]
    public async Task ACodeBlocksLongLineScrollsRatherThanBeingCut()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        const string code = "int total = first + second + third + fourth + fifth + sixth + seventh + eighth;";
        var app = new SceneApp(ui =>
        {
            ui.Root.Padding(20);
            ui.CodeBlock(code, "cs", key: 1);
        });
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 300, Height = 120, Fonts = fonts });
        host.Settle();
        await Assert.That(string.Join("\n", host.Check())).IsEqualTo("");

        ElementInfo line = TheLine(host, code);
        await Assert.That(line.LayoutBounds.Width).IsGreaterThanOrEqualTo(line.TextWidth);
        // And it says so: the block has a scrollbar, which shows only when a line runs past it.
        await Assert.That(host.Elements.TryInspect(line.Parent, out ElementInfo block)).IsTrue();
        await Assert.That(block.Layout.Scrollbar).IsGreaterThan(0);
        host.Wheel(150, 50, dx: 200, dy: 0);
        host.Settle();
        await Assert.That(TheLine(host, code).Bounds.X).IsLessThan(line.Bounds.X - 100);
    }

    // A touchpad's scroll down over a code block in a column that scrolls down moves the column, not the block's
    // line: a box that scrolls only sideways takes the sideways part and leaves the rest to the box around it,
    // and turns a plain wheel sideways only when nothing around it scrolls down (a row of tabs on a fixed page).
    [Test]
    [Arguments(0f)]
    [Arguments(3f)]
    public async Task AScrollDownOverACodeBlockScrollsWhatHoldsIt(float sideways)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        const string code = "int total = first + second + third + fourth + fifth + sixth + seventh + eighth;";
        var app = new SceneApp(ui =>
        {
            using (ui.Column(key: 1, fillWidth: true, height: 200, scroll: ScrollMode.Vertical, gap: 10))
            {
                for (int i = 0; i < 8; i++)
                    ui.CodeBlock(code, "cs", key: i + 1);
            }
        });
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 300, Height = 200, Fonts = fonts });
        host.Settle();
        ElementInfo line = TheLine(host, code);
        host.Wheel(150, 30, dx: sideways, dy: 200);
        host.Settle();
        ElementInfo after = TheLine(host, code);
        await Assert.That(after.Bounds.Y).IsLessThan(line.Bounds.Y - 100);
        await Assert.That(after.Bounds.X).IsGreaterThanOrEqualTo(line.Bounds.X - sideways - 1);
    }

    private static ElementInfo TheLine(HeadlessHost host, string text)
    {
        for (int id = 0; id < 10_000; id++)
        {
            if (host.Elements.TryInspect(id, out ElementInfo info) && info.Text == text)
                return info;
        }
        throw new InvalidOperationException("No element holds " + text);
    }
}
