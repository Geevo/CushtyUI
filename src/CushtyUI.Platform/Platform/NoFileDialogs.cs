namespace CushtyUI.Platform;

/// <summary>A window without file dialogs: each says so, as an error.</summary>
internal sealed class NoFileDialogs : IFileDialogHost
{
    public static readonly NoFileDialogs Instance = new();

    public void Show(FileDialog dialog, int id, Action<FileDialogResult> done) =>
        done(new FileDialogResult(id, [], 0, "No file dialogs on this window system"));
}
