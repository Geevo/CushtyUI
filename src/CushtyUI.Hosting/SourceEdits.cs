using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace CushtyUI.Hosting;

/// <summary>A source file the running code was compiled from: where it is and what it hashed to then.</summary>
internal readonly record struct CompiledSource(string Path, byte[] Sha256);

/// <summary>
/// Which of the app's source files have been saved since the code that is running was compiled, so a script under
/// <c>dotnet watch</c> doesn't answer from the page as it was before an edit. The build's debug files say which files
/// the code came from and what each hashed to, so a file saved with the same text is no edit.
/// </summary>
/// <remarks>
/// <para>
/// A patch that comes after a save doesn't mean the save is in it. <c>dotnet watch</c> can lose an edit without a word,
/// and the script would then answer from the old page as if it were the new one:
/// </para>
/// <list type="bullet">
/// <item>A file saved as the app comes up is taken for what is already running, and is never patched in.</item>
/// <item>With some SDKs, so is a file saved together with a new one, though the log says it was patched in.</item>
/// <item>A file saved again while a patch is compiled may be in that patch, or only in the next.</item>
/// </list>
/// <para>
/// So a save counts as in only on proof: a patch changed a type the file declares, or the log says what became of the
/// file. The log counts only once a patch has shown that <c>dotnet watch</c> sees edits. A save with no proof is never
/// answered for: under <c>--ask</c> the app is built and started again, which has every edit in it.
/// </para>
/// </remarks>
internal sealed partial class SourceEdits : IDisposable
{
    // dotnet watch gathers saves for this long before it compiles, so a patch holds nothing saved less than that
    // before it, and all that was saved this close together.
    private static readonly TimeSpan Gathering = TimeSpan.FromMilliseconds(50);

    private readonly WatchLog? _log;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Source> _sources = [];
    private readonly Dictionary<string, DateTime> _folders = [];
    private readonly HashSet<string> _notCompiled = [];
    private readonly List<IDisposable> _watchers = [];
    private DateTime _looked;
    private long _logged; // how long the log was then
    private DateTime _patched;
    private DateTime? _watched; // the first save a patch came for: from then on dotnet watch sees every save

    /// <summary>
    /// Follows <paramref name="sources"/>, the code compiled from them at <paramref name="compiled"/>, and the C#
    /// files added beside them later. What was saved before <paramref name="building"/>, when the build is known to
    /// have started, is as it was built. <paramref name="log"/> is where <c>dotnet watch</c> says what it does.
    /// </summary>
    public SourceEdits(
        IEnumerable<CompiledSource> sources, DateTime compiled, DateTime building = default, WatchLog? log = null)
    {
        _log = log;
        foreach (CompiledSource source in sources)
        {
            DateTime written = File.GetLastWriteTimeUtc(source.Path);
            DateTime seen = written <= building ? written : default;
            _sources[source.Path] = new Source(source.Path)
            {
                Running = source.Sha256,
                Text = source.Sha256,
                Seen = seen,
                Settled = true,
            };
        }

        DateTime listed = building == default ? compiled : building;
        foreach (string folder in _sources.Keys.Select(Path.GetDirectoryName).OfType<string>().Distinct().ToList())
        {
            _folders[folder] = default; // not looked in yet
            foreach (string file in FilesIn(folder))
            {
                if (!_sources.ContainsKey(file) && File.GetLastWriteTimeUtc(file) <= listed)
                {
                    _notCompiled.Add(file);
                }
            }
        }

        _looked = listed;
        Look();
    }

    /// <summary>
    /// The running app: each assembly beside it whose debug file names sources on this machine, built after
    /// <paramref name="building"/> and patched as <paramref name="log"/> says.
    /// </summary>
    public static SourceEdits OfThisApp(DateTime building, WatchLog? log)
    {
        var sources = new List<CompiledSource>();
        DateTime compiled = DateTime.MaxValue;
        foreach (string debugFile in Directory.EnumerateFiles(AppContext.BaseDirectory, "*.pdb"))
        {
            string assembly = Path.ChangeExtension(debugFile, ".dll");
            if (!File.Exists(assembly))
            {
                continue;
            }

            int before = sources.Count;
            sources.AddRange(CompiledInto(assembly).Where(source => File.Exists(source.Path)));
            if (sources.Count > before && File.GetLastWriteTimeUtc(assembly) is var built && built < compiled)
            {
                compiled = built;
            }
        }

        var edits = new SourceEdits(sources, sources.Count > 0 ? compiled : DateTime.UtcNow, building, log);
        edits.Watch();
        return edits;
    }

    /// <summary>The file saved last whose text isn't in the running code, or null when every edit is in.</summary>
    public string? Latest { get; private set; }

    /// <summary>When <see cref="Latest"/> was saved.</summary>
    public DateTime Saved { get; private set; }

    /// <summary>When the first of the edits not in the running code was saved.</summary>
    public DateTime FirstSaved { get; private set; }

    /// <summary>Whether <c>dotnet watch</c> is known to see edits: it patched one in.</summary>
    public bool Watched => _watched != null;

    /// <summary>Whether <c>dotnet watch</c> said that the code with <see cref="Latest"/> doesn't compile.</summary>
    public bool Failed { get; private set; }

    /// <summary>Whether <see cref="Latest"/> was compiled with a new file, and no patch named a type of it.</summary>
    public bool Doubtful { get; private set; }

    /// <summary>Whether what's waited for may be in already: it was saved while the last patch was compiled.</summary>
    public bool MayBeIn { get; private set; }

    /// <summary>A file made since isn't in the running code yet: its project is loaded again first.</summary>
    public bool HasNewFile { get; private set; }

    /// <summary>
    /// Reads each save as it's made, rather than when asked: of two to one file, the first may be all a patch has.
    /// </summary>
    public void Watch()
    {
        foreach (string folder in _folders.Keys.Select(ProjectOf).Distinct())
        {
            var watcher = new FileSystemWatcher(folder, "*.cs") { IncludeSubdirectories = true };
            _watchers.Add(watcher);
            watcher.Changed += (_, _) => TryLook();
            watcher.Created += (_, _) => TryLook();
            watcher.Renamed += (_, _) => TryLook();
            try
            {
                watcher.EnableRaisingEvents = true;
            }
            catch (IOException) // the system has no more to give
            {
                _watchers.Add(new Timer(_ => TryLook(), null, Gathering, Gathering));
                return;
            }
        }
    }

    private void TryLook()
    {
        try
        {
            Look();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // A folder went as it was listed: the next look is without it.
        }
    }

    public void Dispose()
    {
        foreach (IDisposable watcher in _watchers)
        {
            watcher.Dispose();
        }
    }

    // One watcher a project: a system has few to give.
    private static string ProjectOf(string folder)
    {
        for (string? above = folder; above != null; above = Path.GetDirectoryName(above))
        {
            if (Directory.EnumerateFiles(above, "*.csproj").Any())
            {
                return above;
            }
        }

        return folder;
    }

    /// <summary>Reads what has been saved since it last looked.</summary>
    public void Look()
    {
        lock (_gate)
        {
            DateTime now = DateTime.UtcNow;
            long logged = _log?.Length ?? 0;
            AddNewFiles();
            foreach (Source source in _sources.Values)
            {
                DateTime written = File.GetLastWriteTimeUtc(source.Path);
                // One being written this moment can't be read, or is read half written: the next look reads it again.
                bool settled = now - written > Gathering;
                if ((written != source.Seen || !source.Settled) && Read(source.Path) is { } text)
                {
                    // A file put back with an old date (a checkout) was saved between the two looks.
                    DateTime saved = written > _looked || written == source.Seen ? written : now;
                    source.Seen = written;
                    source.Settled = settled;
                    source.Read(text, saved, _log?.Length ?? 0, _logged);
                }

                if (source.Saves.Count > 0 && source.First >= _watched)
                {
                    TakeUpAsLogged(source);
                }
            }

            _looked = now;
            _logged = logged;
            Tell();
        }
    }

    private void TakeUpAsLogged(Source source)
    {
        source.Doubtful |= source.Saves.Exists(save => ResultOf(source, save) == WatchResult.Doubtful);
        if (!source.Doubtful && ResultOf(source, source.Last) == WatchResult.In)
        {
            source.TakeUp(source.Last.Time);
        }
    }

    private WatchResult ResultOf(Source source, Save save) =>
        _log?.ResultOf(source.Path, save.Logged) ?? WatchResult.Unknown;

    // Those with a save that isn't in the running code.
    private IEnumerable<Source> Waiting => _sources.Values.Where(source => source.Saves.Count > 0);

    /// <summary>
    /// The code was patched at <paramref name="patched"/>, in the types <paramref name="names"/>. Returns how long
    /// after it was saved the oldest edit now in was, or null when it brought none that is waited for.
    /// </summary>
    public TimeSpan? Patched(DateTime patched, IEnumerable<string> names)
    {
        Look();
        lock (_gate)
        {
            _patched = patched;
            DateTime gathered = patched - Gathering;
            List<Source> edited = [.. Waiting.Where(source => source.First < gathered)];
            bool added = edited.Exists(source => source.IsNew);
            HashSet<Source> taken = [];
            HashSet<Source> seen = [];
            foreach (string name in names)
            {
                List<Source> parts = [.. edited.Where(source => source.Declares(name))];
                if (parts.Count == 1)
                {
                    // Of several saves, only the last is sure to have been seen: its text has the others in it.
                    List<Save> saves = parts[0].Saves.FindAll(save => save.Time < gathered);
                    _watched ??= saves[^1].Time;
                    // A doubtful file saved twice: the first save may have been taken for what is running. This patch
                    // then has only what changed after it, so the file isn't proven to be in.
                    if (!parts[0].Doubtful || saves.Count == 1)
                    {
                        taken.Add(parts[0]);
                        seen.Add(parts[0]);
                    }
                }
                else if (parts.Count > 1 && !added
                    && parts.Min(source => source.First) is var first && first > _watched)
                {
                    // The type is written in several files that were edited, and the patch doesn't say which of them
                    // it has. The one saved first is in it, and any saved together with that one.
                    taken.UnionWith(parts.Where(source => source.First <= first + Gathering));
                    seen.UnionWith(parts);
                }
            }

            if (added)
            {
                foreach (Source source in edited)
                {
                    source.Doubtful |= !taken.Contains(source);
                }
            }

            if (taken.Count == 0)
            {
                Tell();
                return null;
            }

            TimeSpan took = patched - taken.Min(source => source.First);
            DateTime compiled = taken.Max(source => source.First);
            foreach (Source source in edited)
            {
                // An edit that changes no type, such as a comment, is named by no patch. With no log to say what
                // became of it, it's in when it was saved before another file that is.
                if (_log == null && !added && source.First > _watched && source.First <= compiled)
                {
                    source.TakeUp(compiled);
                }
                else if (taken.Contains(source))
                {
                    source.TakeUp(source.First + Gathering);
                }

                // The file may have been saved again while this patch was compiled. That save is in this patch or
                // comes in the next, so it's waited for: see Settle.
                if (seen.Contains(source))
                {
                    source.MayBeInUntil = gathered;
                }
            }

            Tell();
            return took;
        }
    }

    /// <summary>
    /// Called when no patch came in the time one takes, to decide on the saves still waited for. Returns whether that
    /// changed anything: when it didn't, the running code doesn't have them.
    /// </summary>
    /// <remarks>
    /// Without a log, a save that may have been in the last patch was in it, as no other came, and one that put the
    /// running code's text back needs no patch. With a log, <c>dotnet watch</c> may have told of a save a moment before
    /// it was read here. That line could have been about an earlier save, but then another would have followed by now,
    /// so the log is read again from before it.
    /// </remarks>
    public bool Settle()
    {
        lock (_gate)
        {
            bool settled = false;
            foreach (Source source in Waiting)
            {
                if (_log != null)
                {
                    settled |= source.Last.Logged > source.Last.LoggedBefore;
                    source.Saves[^1] = source.Last with { Logged = source.Last.LoggedBefore };
                }
                else if (source.First <= source.MayBeInUntil)
                {
                    source.TakeUp(source.MayBeInUntil);
                    settled = true;
                }
                else if (source.First > _patched && source.Text.AsSpan().SequenceEqual(source.Running))
                {
                    source.Saves.Clear();
                    settled = true;
                }
            }

            Tell();
            return settled;
        }
    }

    private void Tell()
    {
        // Worked out first: the script's thread reads these while the watcher's is here.
        List<Source> waiting = [.. Waiting];
        Source? latest = waiting.MaxBy(source => source.Last.Time);
        Saved = latest?.Last.Time ?? default;
        FirstSaved = waiting.Count > 0 ? waiting.Min(source => source.First) : DateTime.MaxValue;
        HasNewFile = waiting.Exists(source => source.IsNew);
        MayBeIn = waiting.TrueForAll(source => source.Last.Time <= source.MayBeInUntil);
        Failed = latest != null && ResultOf(latest, latest.Last) == WatchResult.Failed;
        Doubtful = latest is { Doubtful: true };
        Latest = latest?.Path;
    }

    // Files made beside the app's own since, in its folders or new ones in them: not in the running code yet.
    private void AddNewFiles()
    {
        foreach (string folder in _folders.Keys.ToList())
        {
            DateTime changed = Directory.GetLastWriteTimeUtc(folder);
            if (changed == _folders[folder])
            {
                continue;
            }

            _folders[folder] = changed;
            foreach (string file in FilesIn(folder))
            {
                if (!_notCompiled.Contains(file))
                {
                    _sources.TryAdd(file, new Source(file));
                }
            }

            foreach (string inner in FoldersIn(folder))
            {
                // Its files are read by the next look: this one's folders were listed before it was there.
                if (!_folders.ContainsKey(inner) && Path.GetFileName(inner) is not ("bin" or "obj")
                    && Directory.GetCreationTimeUtc(inner) > _looked)
                {
                    _folders[inner] = default;
                }
            }
        }
    }

    private static string[] FilesIn(string folder) =>
        Directory.Exists(folder) ? Directory.GetFiles(folder, "*.cs") : [];

    private static string[] FoldersIn(string folder) =>
        Directory.Exists(folder) ? Directory.GetDirectories(folder) : [];

    // Null when it's gone, or another program is writing it. Its editor can save it while it's read.
    private static byte[]? Read(string path)
    {
        try
        {
            using var file = new FileStream(
                path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            byte[] text = new byte[file.Length];
            file.ReadExactly(text);
            return text;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>What a patch calls <paramref name="type"/> here: the outermost type it's written in.</summary>
    internal static string NameOf(Type type)
    {
        while (type.DeclaringType is { } outer)
        {
            type = outer;
        }

        string name = type.Name.Split('`')[0];
        // One declared with `file` has its file's name before its own: <Page>F0123__Row.
        return name.StartsWith('<') ? name[(name.LastIndexOf("__", StringComparison.Ordinal) + 2)..] : name;
    }

    private static HashSet<string> TypesIn(string path, byte[] text)
    {
        string code = Encoding.UTF8.GetString(text).TrimStart('\uFEFF');
        HashSet<string> types = [.. Declaration().Matches(code).Select(match => match.Groups["name"].Value)];
        if (types.Count == 0 || Path.GetFileName(path) == "Program.cs")
        {
            types.Add("Program"); // the type its statements are in
        }

        return types;
    }

    [GeneratedRegex(
        @"^[ \t]*(?:\[.*\][ \t]*)?(?:[a-z]+[ \t]+)*(?:class|struct|record|interface|enum)[ \t]+@?(?<name>\w+)",
        RegexOptions.Multiline | RegexOptions.ExplicitCapture)]
    private static partial Regex Declaration();

    /// <summary>
    /// The files <paramref name="assembly"/> was compiled from, by the debug file beside it, but for generated ones.
    /// </summary>
    internal static List<CompiledSource> CompiledInto(string assembly)
    {
        var sources = new List<CompiledSource>();
        using var file = new PEReader(File.OpenRead(assembly));
        if (!file.TryOpenAssociatedPortablePdb(assembly, OpenIfThere, out MetadataReaderProvider? provider, out _)
            || provider == null)
        {
            return sources;
        }

        using (provider)
        {
            MetadataReader reader = provider.GetMetadataReader();
            string generated = $"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}";
            foreach (DocumentHandle handle in reader.Documents)
            {
                Document document = reader.GetDocument(handle);
                string path = reader.GetString(document.Name);
                byte[] hash = reader.GetBlobBytes(document.Hash);
                if (!path.Contains(generated, StringComparison.Ordinal) && hash.Length == SHA256.HashSizeInBytes)
                {
                    sources.Add(new CompiledSource(path, hash));
                }
            }
        }

        return sources;
    }

    private static FileStream? OpenIfThere(string path) => File.Exists(path) ? File.OpenRead(path) : null;

    private sealed class Source(string path)
    {
        public string Path => path;

        public readonly List<Save> Saves = []; // those not in the running code, in order
        public byte[] Running = [];            // what the running code was compiled from
        public byte[] Text = [];               // what the file held when last read
        public DateTime Seen;                  // its date then
        public bool Settled;                   // whether that was some time after it was written
        public DateTime MayBeInUntil;          // the saves until then may be in the last patch
        public bool Doubtful;                  // a save was compiled with a new file, and no patch named it

        public bool IsNew => Running.Length == 0;

        public DateTime First => Saves[0].Time;

        public Save Last => Saves[^1];

        public bool Declares(string type) => Saves.Exists(save => save.Types.Contains(type));

        // It holds another text than when last read: a save.
        public void Read(byte[] text, DateTime saved, long logged, long loggedBefore)
        {
            byte[] hash = SHA256.HashData(text);
            if (hash.AsSpan().SequenceEqual(Text))
            {
                return;
            }

            Text = hash;
            var save = new Save(saved, hash, TypesIn(path, text), logged, loggedBefore);
            // Two so close together are one to dotnet watch, or the first is the file half written.
            if (Saves.Count > 0 && save.Time - Last.Time <= Gathering)
            {
                Saves[^1] = save with { Time = Last.Time };
            }
            else
            {
                Saves.Add(save);
            }
        }

        // The saves until then are in the running code.
        public void TakeUp(DateTime until)
        {
            Running = Saves.Last(save => save.Time <= until).Text;
            Saves.RemoveAll(save => save.Time <= until);
            Doubtful = false;
        }
    }

    // Logged is how long the log was when the save was read here: what is said past there is of this save, or a later
    // one. LoggedBefore is how long it was at the look before. dotnet watch can tell of a save between the two, when it
    // sees it first (see Settle).
    private sealed record Save(DateTime Time, byte[] Text, HashSet<string> Types, long Logged, long LoggedBefore);
}
