namespace CushtyUI;

/// <summary>
/// The questions an app's commands wait on (<c>await Ask(...)</c>), asked one at a time in the order they came.
/// </summary>
internal sealed class OpenQuestions
{
    private static readonly Action<OpenQuestions, int> AgreeAction =
        Command.Named<Action<OpenQuestions, int>>(static (asked, number) => asked.Answer(number, true), "Ask.Agree");

    private static readonly Action<OpenQuestions, int> CancelAction =
        Command.Named<Action<OpenQuestions, int>>(static (asked, number) => asked.Answer(number, false), "Ask.Cancel");

    private readonly Queue<Question> _waiting = new();
    private int _asked;

    private sealed record Question(int Number, string Title, string Text, string ConfirmLabel, ButtonKind Kind)
    {
        public TaskCompletionSource<bool> Answer { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    public Task<bool> Ask(string title, string text, string confirmLabel, ButtonKind kind)
    {
        ArgumentNullException.ThrowIfNull(title);
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(confirmLabel);
        var question = new Question(_asked++, title, text, confirmLabel, kind);
        _waiting.Enqueue(question);
        return question.Answer.Task;
    }

    public void Render(Ui<Command> ui)
    {
        if (!_waiting.TryPeek(out Question? question))
        {
            return;
        }

        // The number makes each question a dialog of its own, so the next one takes the focus and is read out.
        using (ui.Column(id: question.Number).Absolute(0, 0))
        {
            ui.Confirm(question.Title, question.Text, question.ConfirmLabel,
                Command.Of(this, AgreeAction, question.Number),
                Command.Of(this, CancelAction, question.Number),
                question.Kind);
        }
    }

    // A second press before the window renders again carries the number of the question it was on, not the next one's.
    private void Answer(int number, bool agreed)
    {
        if (_waiting.TryPeek(out Question? question) && question.Number == number)
        {
            _waiting.Dequeue();
            question.Answer.SetResult(agreed);
        }
    }
}
