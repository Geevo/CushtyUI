using System.Reflection.Metadata;

[assembly: MetadataUpdateHandler(typeof(CushtyUI.HotReload))]

namespace CushtyUI;

/// <summary>
/// .NET hot reload for every window: when <c>dotnet watch</c>, or an IDE's hot reload, patches the app's code, each
/// open window renders again with the new code, so an edit to a page's <c>Render</c> shows without a restart and the
/// page keeps its state. The runtime finds this class by the assembly's <see cref="MetadataUpdateHandlerAttribute"/>
/// and calls <see cref="UpdateApplication"/> on its own thread after a patch. It works under JIT only: a NativeAOT or
/// published build is never patched.
/// </summary>
internal static class HotReload
{
    private static readonly Lock Gate = new();
    private static readonly List<WeakReference<IReloadable>> Apps = [];

    /// <summary>
    /// A test's patch reaches only its own app, not the apps of the tests running beside it. Never set in an app.
    /// </summary>
    internal static readonly AsyncLocal<IReloadable?> OnlyFor = new();

    /// <summary>
    /// Whether patches can arrive: only when the runtime applies them, under <c>dotnet watch</c> or an IDE's hot
    /// reload. Otherwise no app registers, so a published build, or a plain <c>dotnet run</c>, spends nothing on it.
    /// </summary>
    public static bool On => MetadataUpdater.IsSupported;

    /// <summary>How the line starts that says an edit needs the app started again.</summary>
    internal const string NeedsRestart = "[cushtyui] the edit added ";

    /// <summary>
    /// A field an edit added ("MainApp._name") whose value the objects already made don't have, so that the app has
    /// to start again; null when there is none.
    /// </summary>
    public static string? AddedField { get; private set; }

    /// <summary>An app started: it renders again after each patch until it is collected.</summary>
    public static void Add(IReloadable app)
    {
        lock (Gate)
        {
            Apps.RemoveAll(static weak => !weak.TryGetTarget(out _));
            Apps.Add(new WeakReference<IReloadable>(app));
        }
    }

    /// <summary>
    /// Called by the runtime before <see cref="UpdateApplication"/>; nothing here caches code's results.
    /// </summary>
    public static void ClearCache(Type[]? updatedTypes)
    {
    }

    /// <summary>Called by the runtime after a patch, on its own thread: every live window renders again.</summary>
    public static void UpdateApplication(Type[]? updatedTypes)
    {
        if (AddedField == null && updatedTypes != null && AddedFields.In(updatedTypes) is { } added)
        {
            AddedField = added;
            Console.WriteLine(
                $"{NeedsRestart}{added}, which has no value on a page already open (hot reload runs no constructor): "
                    + "the app has to start again");
        }

        IReloadable? only = OnlyFor.Value;
        lock (Gate)
        {
            foreach (WeakReference<IReloadable> weak in Apps)
            {
                if (weak.TryGetTarget(out IReloadable? app) && (only == null || ReferenceEquals(app, only)))
                {
                    app.Reload(updatedTypes ?? []);
                }
            }
        }
    }
}

/// <summary>An app <see cref="HotReload"/> renders again after a patch.</summary>
internal interface IReloadable
{
    /// <summary>
    /// Renders the window again on its own thread after a patch to <paramref name="types"/>, called from any thread.
    /// </summary>
    void Reload(Type[] types);

    /// <summary>
    /// How many patches have reached it: a headless script, waiting on its next line rather than on window events,
    /// settles before that line when this has changed, so what it finds is the patched page's.
    /// </summary>
    int Patches { get; }

    /// <summary>The patches that have reached it, from the one at <paramref name="start"/> on.</summary>
    IReadOnlyList<CodePatch> PatchesFrom(int start);
}

/// <summary>A patch hot reload made to the running code: when it was in, and the types it changed.</summary>
/// <remarks>Not a record: its generated text would bring .NET's date formatting into every published app.</remarks>
internal sealed class CodePatch(DateTime time, Type[] types)
{
    public DateTime Time => time;

    public Type[] Types => types;
}
