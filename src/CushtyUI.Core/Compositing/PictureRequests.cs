using System.Collections.Concurrent;
using CushtyUI.Diagnostics;

namespace CushtyUI.Compositing;

/// <summary>A picture of one visual as a frame showed it, and the scale it was drawn at.</summary>
internal readonly record struct ElementPicture(RgbaImage Pixels, float Scale);

/// <summary>
/// The pictures the app asked for and the frame hasn't answered yet, oldest first: one for each
/// <see cref="CommandKind.TakePicture"/> sent, asked for on the app's thread and answered on the one that draws.
/// </summary>
internal sealed class PictureRequests
{
    private readonly ConcurrentQueue<TaskCompletionSource<ElementPicture?>> _waiting = new();

    public void Add(TaskCompletionSource<ElementPicture?> answer) => _waiting.Enqueue(answer);

    /// <summary>The oldest was taken; null where the visual wasn't on screen.</summary>
    public void Answer(ElementPicture? picture)
    {
        if (_waiting.TryDequeue(out TaskCompletionSource<ElementPicture?>? answer))
        {
            answer.SetResult(picture);
        }
    }

    /// <summary>The oldest couldn't be taken.</summary>
    public void Fail(Exception error)
    {
        if (_waiting.TryDequeue(out TaskCompletionSource<ElementPicture?>? answer))
        {
            answer.SetException(error);
        }
    }
}
