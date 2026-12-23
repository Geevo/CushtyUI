using GpuCs.Hosting;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

// A menu whose items' commands leave closing it to the menu.
internal sealed partial class LeftOpenMenuApp : App
{
    public bool Open, Sub, Asking, Wraps;
    public int Copies, Toggles;

    protected override void Render()
    {
        using (Content("Page").Pad(16).ItemsStart())
        {
            using (Within(Button("Actions", ToggleCommand)))
            {
                if (Open)
                {
                    using (Menu().OnDismiss(ToggleCommand))
                    {
                        MenuItem("Copy", CopyCommand, new KeyChord(Keys.K, KeyModifiers.Ctrl))
                            .Shortcut(Keys.K, KeyModifiers.Ctrl);
                        MenuItem("Shut", ShutCommand);
                        MenuItem("Rename", AskCommand);
                        MenuCheck("Wrap", Wraps, WrapCommand);
                        using (SubMenu("More", Sub, ShowMoreCommand))
                        {
                            if (Sub)
                            {
                                MenuItem("Deep", CopyCommand);
                            }
                        }
                    }
                }
            }
        }

        if (Asking)
        {
            using (Dialog(label: "Rename").OnDismiss(AnsweredCommand))
            {
                Button("Done", AnsweredCommand);
            }
        }
    }

    [Command]
    private void Toggle()
    {
        Toggles++;
        Open = !Open;
        Sub = false;
    }

    [Command]
    private void Copy() => Copies++;

    [Command]
    private void Shut() => Open = false;

    [Command]
    private void Ask() => Asking = true;

    [Command]
    private void Answered() => Asking = false;

    [Command]
    private void Wrap() => Wraps = !Wraps;

    [Command]
    private void ShowMore() => Sub = !Sub;
}

// A page with keys of its own, beside a sidebar.
internal sealed partial class PageKeysApp : App
{
    public readonly TextEditor Name = new();
    public bool Asking;
    public int Copied, BoxKeys, DialogKeys;

    protected override void Render()
    {
        using (Row().FillWidth().FillHeight())
        {
            using (Column().Width(100).FillHeight())
            {
                Text("Sidebar");
            }

            using (Content("Page").Gap(8).Pad(8).ItemsStart().OnKey(Keys.C, KeyModifiers.Ctrl, CopyCommand))
            {
                Text("Heading");
                Box(id: "box", label: "Canvas").Role(Role.Group).Size(60, 40).Focusable()
                    .OnKey(Keys.B, TickCommand);
                TextField(Name, label: "Name");
            }
        }

        if (Asking)
        {
            using (Dialog(label: "Ask").OnDismiss(CloseCommand).OnKey(Keys.D, AskKeyCommand))
            {
                Text("Nothing to focus here");
            }
        }
    }

    public void Unfocus(double now) => Tree.Focus(-1, now);

    [Command]
    private void Copy() => Copied++;

    [Command]
    private void Tick() => BoxKeys++;

    [Command]
    private void AskKey() => DialogKeys++;

    [Command]
    private void Close() => Asking = false;
}

// A field whose suggestions are a popup of the app's own, its rows plain buttons.
internal sealed partial class OwnSuggestionsApp : App
{
    public readonly TextEditor Message = new();
    public string Picked = "";

    protected override void Render()
    {
        using (Content("Page").Pad(16).ItemsStart())
        {
            Message.Suggesting = Message.Text.StartsWith("/", StringComparison.Ordinal);
            using (Within(TextField(Message, id: "message", label: "Message").OnChange(TypedCommand)))
            {
                if (Message.Suggesting)
                {
                    using (Popup().OnDismiss(DropCommand))
                    {
                        Button("help", PickCommand("help"));
                        Button("clear", PickCommand("clear"));
                    }
                }
            }
        }
    }

    [Command]
    private void Typed()
    {
    }

    [Command]
    private void Drop() => Message.SetText("");

    [Command]
    private void Pick(string word)
    {
        Picked = word;
        Message.SetText(word);
    }
}

// Rows added and chosen in one command.
internal sealed partial class ChosenRowApp : App
{
    public readonly TreeState Files = new();
    public readonly TableState Names = new(new TableColumn("Name"));
    public int Rows = 2;

    protected override void Render()
    {
        using (Content("Page"))
        {
            Button("Add", AddCommand);
            var rows = new TreeRow[Rows];
            for (int row = 0; row < Rows; row++)
            {
                rows[row] = new TreeRow($"Row {row}", 0);
            }

            TreeView(Files, rows, Rows, NothingCommand, id: "tree", label: "Files");
            using (Container table = Table(Names, Rows, NothingCommand, id: "table", label: "Names"))
            {
                foreach (int row in table.RowsOnScreen)
                {
                    using (TableRow(Names, row))
                    {
                        Text($"Name {row}");
                    }
                }
            }
        }
    }

    [Command]
    private void Nothing()
    {
    }

    [Command]
    private void Add()
    {
        Rows++;
        Files.Choose(Rows - 1);
        Names.Choose(Rows - 1);
    }
}

// A dialog as wide as it's told.
internal sealed class SizedDialogApp(Action<Element<Command>>? size) : App
{
    protected override void Render()
    {
        using (Container card = Dialog(id: "card", label: "Card"))
        {
            size?.Invoke(card);
            Text("Short");
        }
    }
}

/// <summary>What an app could ask for and not get, with nothing said: each does what was meant.</summary>
public class QuietFailureTests
{
    private static HeadlessHost Open(AppBase app, FontLibrary fonts, int width = 1000)
    {
        var host = new HeadlessHost(app, new HeadlessOptions { Width = width, Height = 600, Fonts = fonts });
        host.Settle();
        return host;
    }

    private static void Choose(HeadlessHost host, string item, Role role = Role.MenuItem)
    {
        host.Click(item, role);
        host.Settle();
    }

    [Test]
    public async Task ChoosingAnItemClosesItsMenu()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new LeftOpenMenuApp();
        using HeadlessHost host = Open(app, fonts);
        host.Focus("Actions", Role.Button);
        host.Key(Keys.Enter);
        host.Settle();
        host.Key(Keys.Enter);
        host.Settle();
        await Assert.That((app.Copies, app.Open, app.Toggles)).IsEqualTo((1, false, 2));

        // By the pointer, and by the item's own shortcut.
        Choose(host, "Actions", Role.Button);
        Choose(host, "Copy");
        await Assert.That((app.Copies, app.Open)).IsEqualTo((2, false));
        Choose(host, "Actions", Role.Button);
        host.Key(Keys.K, KeyModifiers.Ctrl);
        host.Settle();
        await Assert.That((app.Copies, app.Open)).IsEqualTo((3, false));

        // One whose command closes it isn't toggled open again.
        Choose(host, "Actions", Role.Button);
        app.Toggles = 0;
        Choose(host, "Shut");
        await Assert.That((app.Open, app.Toggles)).IsEqualTo((false, 0));
    }

    [Test]
    public async Task AMenuStaysForChecksAndSubmenusAndClosesFromAnItemInOne()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new LeftOpenMenuApp();
        using HeadlessHost host = Open(app, fonts);
        Choose(host, "Actions", Role.Button);
        Choose(host, "Wrap", Role.CheckMenuItem);
        await Assert.That((app.Wraps, app.Open)).IsEqualTo((true, true));
        if (!app.Sub)
        {
            Choose(host, "More");
        }

        await Assert.That((app.Sub, app.Open)).IsEqualTo((true, true));
        Choose(host, "Deep");
        await Assert.That((app.Copies, app.Open)).IsEqualTo((1, false));
    }

    [Test]
    public async Task ADialogAnItemOpensKeepsTheFocusAsTheMenuCloses()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new LeftOpenMenuApp();
        using HeadlessHost host = Open(app, fonts);
        host.Focus("Actions", Role.Button);
        host.Key(Keys.Enter);
        host.Settle();
        host.Focus("Rename", Role.MenuItem);
        host.Key(Keys.Enter);
        host.Settle();
        await Assert.That((app.Asking, app.Open)).IsEqualTo((true, false));
        await Assert.That(host.Focused?.Name).IsEqualTo("Done");
        host.Key(Keys.Escape);
        host.Settle();
        await Assert.That(app.Asking).IsFalse();
        await Assert.That(host.Focused?.Name).IsEqualTo("Actions");
    }

    [Test]
    public async Task ADialogIsTheWidthItIsGiven()
    {
        await Assert.That(await WidthOf(null)).IsEqualTo(320f).Within(0.01f);
        await Assert.That(await WidthOf(card => card.Width(760))).IsEqualTo(760f).Within(0.01f);
        await Assert.That(await WidthOf(card => card.Width(240))).IsEqualTo(240f).Within(0.01f);

        // The app's own limits hold, one that is the usual limit too.
        await Assert.That(await WidthOf(card => card.Width(760).MaxWidth(480))).IsEqualTo(480f).Within(0.01f);
        await Assert.That(await WidthOf(card => card.Width(300).MinWidth(560))).IsEqualTo(560f).Within(0.01f);

        // One wider than the window is still all in it.
        await Assert.That(await WidthOf(card => card.Width(760), window: 500)).IsLessThanOrEqualTo(500f);
    }

    private static Task<float> WidthOf(Action<Element<Command>>? size, int window = 1000)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost host = Open(new SizedDialogApp(size), fonts, window);
        return Task.FromResult(host.Find("Card", Role.Dialog).Bounds.Width);
    }

    [Test]
    public async Task APagesKeysWorkWithNothingFocused()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new PageKeysApp();
        using HeadlessHost host = Open(app, fonts);
        host.Key(Keys.C, KeyModifiers.Ctrl);
        await Assert.That(app.Copied).IsEqualTo(1); // before anything is pressed

        host.Focus("Name", Role.TextField);
        host.Click(600, 500); // the page's empty space
        await Assert.That(host.Focused).IsNull();
        host.Key(Keys.C, KeyModifiers.Ctrl);
        await Assert.That(app.Copied).IsEqualTo(2);

        host.Click(50, 500); // the sidebar's
        host.Key(Keys.C, KeyModifiers.Ctrl);
        await Assert.That(app.Copied).IsEqualTo(3);
    }

    [Test]
    public async Task AControlThatIsNotFocusedTakesNoKeysAndNorDoesThePageUnderADialog()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new PageKeysApp();
        using HeadlessHost host = Open(app, fonts);
        RectF box = host.Find("Canvas").Bounds;
        host.Click(box.X + 10, box.Y + 10);
        host.Key(Keys.B);
        await Assert.That(app.BoxKeys).IsEqualTo(1);
        app.Unfocus(host.Now);
        host.Key(Keys.B);
        await Assert.That(app.BoxKeys).IsEqualTo(1);

        app.Asking = true;
        app.Invalidate();
        host.Settle();
        host.Key(Keys.C, KeyModifiers.Ctrl);
        host.Key(Keys.D);
        await Assert.That((app.Copied, app.DialogKeys)).IsEqualTo((0, 1));
    }

    [Test]
    public async Task AFieldWithNothingToUndoLeavesUndoToThePage()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new PaneApp();
        using HeadlessHost host = Open(app, fonts);
        host.Focus("Plain", Role.TextField);
        host.Key(Keys.Z, KeyModifiers.Ctrl);
        await Assert.That(app.Undone).IsEqualTo(1);

        // What was typed is the field's to take back, and a key held down for it stops there.
        host.Type("x");
        host.KeyDown(Keys.Z, KeyModifiers.Ctrl);
        await Assert.That((app.Plain.Text.ToString(), app.Undone)).IsEqualTo(("typed", 1));
        host.Post(new PlatformEvent
        {
            Kind = PlatformEventKind.KeyDown,
            Key = Keys.Z,
            Modifiers = KeyModifiers.Ctrl,
            Repeat = true,
        });
        host.Settle();
        await Assert.That(app.Undone).IsEqualTo(1);
        host.KeyUp(Keys.Z, KeyModifiers.Ctrl);
        host.Key(Keys.Z, KeyModifiers.Ctrl);
        await Assert.That(app.Undone).IsEqualTo(2);

        // Redo has its own say: there is something to do again.
        host.Key(Keys.Y, KeyModifiers.Ctrl);
        await Assert.That(app.Plain.Text.ToString()).IsEqualTo("x");
    }

    [Test]
    public async Task SuggestionsLeaveTheFocusInTheFieldTheyAreFor()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new OwnSuggestionsApp();
        using HeadlessHost host = Open(app, fonts);
        host.Focus("Message", Role.TextField);
        host.Type("/");
        host.Settle();
        await Assert.That(host.Focused?.Name).IsEqualTo("Message");
        host.Type("he");
        host.Settle();
        await Assert.That(app.Message.Text.ToString()).IsEqualTo("/he");

        host.Click("help", Role.Button);
        host.Settle();
        await Assert.That(app.Picked).IsEqualTo("help");
        await Assert.That(host.Focused?.Name).IsEqualTo("Message");

        // Escape closes them, and the typing goes on.
        app.Message.SetText("");
        host.Type("/");
        host.Settle();
        host.Key(Keys.Escape);
        host.Settle();
        await Assert.That(app.Message.Suggesting).IsFalse();
        await Assert.That(host.Focused?.Name).IsEqualTo("Message");
    }

    [Test]
    public async Task ARowAddedAndChosenInOneCommandIsSelected()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ChosenRowApp();
        using HeadlessHost host = Open(app, fonts);
        host.Click("Add", Role.Button);
        host.Settle();
        await Assert.That((app.Files.Selected, app.Names.IsSelected(2), app.Names.SelectedCount))
            .IsEqualTo((2, true, 1));

        // One that doesn't come is forgotten, and a row selected since is the one that holds.
        app.Files.Choose(9);
        app.Names.Choose(9);
        app.Invalidate();
        host.Settle();
        app.Rows = 12;
        app.Files.Choose(11);
        app.Files.Selected = 1;
        app.Invalidate();
        host.Settle();
        await Assert.That((app.Files.Selected, app.Names.IsSelected(9), app.Names.IsSelected(2)))
            .IsEqualTo((1, false, true));
    }
}
