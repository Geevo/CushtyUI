using CushtyUI.Hosting;
using CushtyUI.Text.FreeType;

namespace CushtyUI.Tests;

// await Ask(...) in a command: the question shows over the page, which describes nothing for it, and the command
// carries on with the answer.
public partial class AskTests
{
    private sealed partial class ShoppingApp : App
    {
        public readonly List<string> Items = ["Milk", "Bread"];
        public readonly List<string> Answers = [];
        public readonly ListView Page = new();
        public int AnsweredOnThread;
        public bool Renaming;

        protected override void Render()
        {
            using (Content("Shopping").Pad(16).Gap(12))
            {
                Button("Remove milk", RemoveCommand, id: "remove");
                Button("Clear all", ClearCommand);
                Button("Ask twice", AskTwiceCommand);
                Button("Rename", RenameCommand);
                Place(Page);
            }

            if (Renaming)
            {
                using (Dialog().OnDismiss(RenameCommand))
                {
                    DialogTitle("Rename");
                    Button("Clear from here", ClearCommand);
                }
            }
        }

        [Command]
        private void Rename() => Renaming = !Renaming;

        [Command]
        private async void Remove()
        {
            if (await Ask("Remove Milk?", "It can't be undone.", "Remove"))
            {
                Items.Remove("Milk");
            }

            AnsweredOnThread = Environment.CurrentManagedThreadId;
            Answers.Add("answered");
        }

        [Command]
        private async void Clear() =>
            Answers.Add(await Ask("Clear the list?", "It can't be undone.", "Clear", ButtonKind.Destructive)
                ? "cleared" : "kept");

        [Command]
        private void AskTwice()
        {
            AskOne("First?");
            AskOne("Second?");
        }

        private async void AskOne(string title) =>
            Answers.Add($"{title} {await Ask(title, "One of two.", "Yes")}");
    }

    private sealed partial class ListView : View
    {
        public bool? Answer;

        protected override void Render() => Button("Ask from a view", QuestionCommand);

        [Command]
        private async void Question() => Answer = await Ask("From a view?", "It has no dialog of its own.", "Yes");
    }

    private static HeadlessHost Open(ShoppingApp app, FontLibrary fonts)
    {
        var host = new HeadlessHost(app, new HeadlessOptions { Width = 600, Height = 400, Fonts = fonts });
        host.Settle();
        return host;
    }

    [Test]
    public async Task AgreeingCarriesTheCommandOnOnTheAppsThread()
    {
        using var fonts = Headless.BundledFonts();
        var app = new ShoppingApp();
        using HeadlessHost host = Open(app, fonts);
        int thread = Environment.CurrentManagedThreadId;

        host.Click("Remove milk", Role.Button);
        host.Settle();
        int asked = host.FindAll("Remove Milk?").Count;
        int answeredEarly = app.Answers.Count;
        int problems = host.Check().Count;

        host.Click("Remove", Role.Button);
        host.Settle();

        await Assert.That(asked).IsGreaterThan(0);
        await Assert.That(answeredEarly).IsEqualTo(0);
        await Assert.That(problems).IsEqualTo(0);
        await Assert.That(app.Items.Contains("Milk")).IsFalse();
        await Assert.That(app.AnsweredOnThread).IsEqualTo(thread);
        await Assert.That(host.FindAll("Remove Milk?").Count).IsEqualTo(0);
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task CancelAndEscapeSayNoAndGiveTheFocusBack(bool escape)
    {
        using var fonts = Headless.BundledFonts();
        var app = new ShoppingApp();
        using HeadlessHost host = Open(app, fonts);
        host.Click("Remove milk", Role.Button);
        host.Settle();

        if (escape)
        {
            host.Key(Keys.Escape);
        }
        else
        {
            host.Click("Cancel", Role.Button);
        }

        host.Settle();

        await Assert.That(app.Answers.Count).IsEqualTo(1);
        await Assert.That(app.Items.Contains("Milk")).IsTrue();
        await Assert.That(host.Focused?.Name).IsEqualTo("Remove milk");
    }

    [Test]
    public async Task EnterAgreesUnlessItCannotBeUndone()
    {
        using var fonts = Headless.BundledFonts();
        var app = new ShoppingApp();
        using HeadlessHost host = Open(app, fonts);

        host.Click("Remove milk", Role.Button);
        host.Settle();
        host.Key(Keys.Enter);
        host.Settle();
        host.Click("Clear all", Role.Button);
        host.Settle();
        host.Key(Keys.Enter);
        host.Settle();

        await Assert.That(app.Items.Contains("Milk")).IsFalse();
        await Assert.That(app.Answers[1]).IsEqualTo("kept");
    }

    [Test]
    public async Task QuestionsAskedAtOnceShowOneAfterAnother()
    {
        using var fonts = Headless.BundledFonts();
        var app = new ShoppingApp();
        using HeadlessHost host = Open(app, fonts);
        host.Click("Ask twice", Role.Button);
        host.Settle();
        int secondShown = host.FindAll("Second?").Count;

        host.Key(Keys.Escape);
        host.Settle();
        host.Key(Keys.Enter);
        host.Settle();

        await Assert.That(secondShown).IsEqualTo(0);
        await Assert.That(string.Join(", ", app.Answers)).IsEqualTo("First? False, Second? True");
    }

    [Test]
    public async Task AQuestionAskedFromADialogIsOverItAndClosesAlone()
    {
        using var fonts = Headless.BundledFonts();
        var app = new ShoppingApp();
        using HeadlessHost host = Open(app, fonts);
        host.Click("Rename", Role.Button);
        host.Settle();
        host.Click("Clear from here", Role.Button);
        host.Settle();

        host.Key(Keys.Escape);
        host.Settle();

        await Assert.That(app.Answers[0]).IsEqualTo("kept");
        await Assert.That(app.Renaming).IsTrue();
        await Assert.That(host.Focused?.Name).IsEqualTo("Clear from here");
    }

    [Test]
    public async Task AViewAsksOverTheWholeWindow()
    {
        using var fonts = Headless.BundledFonts();
        var app = new ShoppingApp();
        using HeadlessHost host = Open(app, fonts);
        host.Click("Ask from a view", Role.Button);
        host.Settle();
        host.Click("Yes", Role.Button);
        host.Settle();

        await Assert.That(app.Page.Answer == true).IsTrue();
    }
}
