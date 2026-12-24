namespace CushtyUI.Platform;

/// <summary>What a file dialog is for: opening, saving or picking a folder.</summary>
public enum FileDialogKind : byte
{
    /// <summary>Pick one or more existing files.</summary>
    Open,
    /// <summary>Pick a file name to save to (it may not exist yet).</summary>
    Save,
    /// <summary>Pick a folder.</summary>
    Folder,
}

/// <summary>
/// A filter in an open or save dialog: a name and file extensions separated by ';' ("png;jpg"), or "*".
/// </summary>
public readonly record struct FileFilter(string Name, string Pattern);

/// <summary>What a native file dialog asks for.</summary>
public sealed record FileDialog
{
    /// <summary>Whether it opens files, saves one or picks a folder.</summary>
    public FileDialogKind Kind { get; init; }
    /// <summary>The dialog's title; null leaves the platform's.</summary>
    public string? Title { get; init; }
    /// <summary>The folder to start in; null leaves it to the platform.</summary>
    public string? Location { get; init; }
    /// <summary>For Save, the file name suggested, without its folder; null suggests none.</summary>
    public string? FileName { get; init; }
    /// <summary>Allow several files (Open) or folders (Folder).</summary>
    public bool AllowMany { get; init; }
    /// <summary>Filters for Open and Save; empty means every file.</summary>
    public FileFilter[] Filters { get; init; } = [];
}

/// <summary>What the user picked in a file dialog.</summary>
/// <param name="Id">The request it answers (returned when it was shown).</param>
/// <param name="Paths">The chosen files or folders; empty if the user cancelled or it failed.</param>
/// <param name="Filter">Index of the filter the user had selected, or -1 if unknown.</param>
/// <param name="Error">Why the dialog could not be shown, or null.</param>
public sealed record FileDialogResult(int Id, string[] Paths, int Filter, string? Error)
{
    /// <summary>
    /// The user closed the dialog without choosing. One that couldn't be shown isn't cancelled: it has an <see
    /// cref="Error"/>.
    /// </summary>
    public bool Cancelled => Paths.Length == 0 && Error == null;
    /// <summary>The first chosen path, or null.</summary>
    public string? Path => Paths.Length > 0 ? Paths[0] : null;
}

/// <summary>
/// Native file dialogs. <see cref="Show"/> is called on the app thread and returns at once; the result comes
/// back later through the host (on the app thread, as a call to the app that asked).
/// </summary>
internal interface IFileDialogHost
{
    /// <summary>Shows the dialog over the window; <paramref name="done"/> may be called on any thread.</summary>
    void Show(FileDialog dialog, int id, Action<FileDialogResult> done);
}
