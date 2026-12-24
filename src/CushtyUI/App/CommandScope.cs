namespace CushtyUI;

// The app and window a command, an Update or a render is running for, on this thread: what a view's bare calls in a
// command (Now, Focus, SetClipboard, OpenWindow) reach, as its CurrentUi is what its calls in a render reach. Every
// window's callbacks run on the app's one thread, and each entry puts back what it found, so a window opened or
// rendered from inside another's command leaves the outer one current again when it returns. The app's
// synchronization context is current in each too: an await carries on on the app's thread, and what's made in a render
// that hears from another thread (a web view's engine) posts back to it.
internal static class CommandScope
{
    [ThreadStatic]
    private static UiContext? s_context;

    [ThreadStatic]
    private static object? s_app;

    [ThreadStatic]
    private static bool s_inCommand;

    /// <summary>The window's context, or null outside a command, an Update or a render.</summary>
    public static UiContext? Context => s_context;

    /// <summary>The app the command runs for, or null.</summary>
    public static object? App => s_app;

    /// <summary>Whether a command or an Update is running, rather than a render.</summary>
    public static bool InCommand => s_inCommand;

    public static Saved Enter(UiContext? context, object app, SynchronizationContext? sync, bool inCommand)
    {
        var saved = new Saved(s_context, s_app, SynchronizationContext.Current, s_inCommand);
        s_context = context;
        s_app = app;
        s_inCommand = inCommand;
        SynchronizationContext.SetSynchronizationContext(sync);
        return saved;
    }

    public static void Leave(in Saved saved)
    {
        s_context = saved.Context;
        s_app = saved.App;
        s_inCommand = saved.InCommand;
        SynchronizationContext.SetSynchronizationContext(saved.Sync);
    }

    internal readonly record struct Saved(
        UiContext? Context, object? App, SynchronizationContext? Sync, bool InCommand);
}
