using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;

namespace CushtyUI.Hosting;

/// <summary>A source file the running code was compiled from: where it is and what it hashed to then.</summary>
internal readonly record struct CompiledSource(string Path, byte[] Sha256);

/// <summary>
/// Which of the app's source files have been saved since the code that is running was compiled, so a script under
/// <c>dotnet watch</c> doesn't answer from the page as it was before an edit. The build's debug files say which files
/// the code came from and what each hashed to, so a file saved with the same text is no edit.
/// </summary>
internal sealed class SourceEdits
{
    // dotnet watch gathers saves for this long before it compiles, so a patch holds nothing saved less than that
    // before it.
    private static readonly TimeSpan Gathering = TimeSpan.FromMilliseconds(50);

    private readonly Dictionary<string, Source> _sources = [];
    private readonly Dictionary<string, DateTime> _folders = [];
    private readonly HashSet<string> _notCompiled = [];
    private DateTime _looked;

    /// <summary>
    /// Follows <paramref name="sources"/>, the code compiled from them at <paramref name="compiled"/>, and the C#
    /// files added beside them later.
    /// </summary>
    public SourceEdits(IEnumerable<CompiledSource> sources, DateTime compiled)
    {
        foreach (CompiledSource source in sources)
        {
            // Saved before the build, so as it was built: Look reads only those saved since.
            DateTime written = File.GetLastWriteTimeUtc(source.Path);
            DateTime seen = written <= compiled ? written : default;
            _sources[source.Path] = new Source { Running = source.Sha256, Seen = seen };
        }

        foreach (string folder in _sources.Keys.Select(Path.GetDirectoryName).OfType<string>().Distinct().ToList())
        {
            _folders[folder] = Directory.GetLastWriteTimeUtc(folder);
            foreach (string file in Directory.EnumerateFiles(folder, "*.cs"))
            {
                if (!_sources.ContainsKey(file))
                {
                    _notCompiled.Add(file);
                }
            }
        }

        _looked = compiled;
        Look();
    }

    /// <summary>The running app: each assembly beside it whose debug file names sources on this machine.</summary>
    public static SourceEdits OfThisApp()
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

        return new SourceEdits(sources, sources.Count > 0 ? compiled : DateTime.UtcNow);
    }

    /// <summary>The file saved last whose text isn't in the running code, or null when every edit is in.</summary>
    public string? Latest { get; private set; }

    /// <summary>When <see cref="Latest"/> was saved.</summary>
    public DateTime Saved { get; private set; }

    /// <summary>
    /// A patch came after <see cref="Latest"/> was saved, but may have been compiled before: another follows soon if
    /// it was.
    /// </summary>
    public bool LatestMayBeIn { get; private set; }

    /// <summary>A file made since isn't in the running code yet: its project is loaded again first.</summary>
    public bool HasNewFile { get; private set; }

    /// <summary>Reads what has been saved since it last looked.</summary>
    public void Look()
    {
        DateTime now = DateTime.UtcNow;
        AddNewFiles();
        Latest = null;
        HasNewFile = false;
        foreach ((string path, Source source) in _sources)
        {
            DateTime written = File.GetLastWriteTimeUtc(path);
            // One being written this moment can't be read: the next look reads it.
            if (written != source.Seen && Hash(path) is { } text)
            {
                source.Seen = written;
                source.Text = text;
                source.Edited = !text.AsSpan().SequenceEqual(source.Running);
                source.MayBeIn = false;
                // A file put back with an old date (a checkout) was saved between the two looks.
                source.Saved = written > _looked ? written : now;
            }

            HasNewFile |= source.Edited && source.Running.Length == 0;
            if (source.Edited && (Latest == null || source.Saved > Saved))
            {
                Latest = path;
                Saved = source.Saved;
                LatestMayBeIn = source.MayBeIn;
            }
        }

        _looked = now;
    }

    /// <summary>
    /// The code was patched at <paramref name="patched"/>: the edits saved before it was compiled are in it. How long
    /// before the patch that was isn't known, so one saved after another, or before the <paramref name="first"/>
    /// patch, which takes seconds, only may be.
    /// </summary>
    public void Patched(DateTime patched, bool first)
    {
        Look();
        List<Source> edited = [.. _sources.Values.Where(source => source.Edited && source.Saved < patched - Gathering)];
        if (edited.Count == 0)
        {
            return;
        }

        DateTime earliest = edited.Min(source => source.Saved);
        foreach (Source source in edited)
        {
            if (first || source.Saved > earliest + Gathering)
            {
                source.MayBeIn = true;
            }
            else
            {
                source.IsIn();
            }
        }

        Look();
    }

    /// <summary>No other patch followed: the edits that may have been in the last one were.</summary>
    public void NothingFollowed()
    {
        foreach (Source source in _sources.Values)
        {
            if (source.Edited && source.MayBeIn)
            {
                source.IsIn();
            }
        }

        Look();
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
                    _sources.TryAdd(file, new Source());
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

    // Null when it's gone, or another program is writing it.
    private static byte[]? Hash(string path)
    {
        try
        {
            return SHA256.HashData(File.ReadAllBytes(path));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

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
                if (!path.Contains(generated, StringComparison.Ordinal))
                {
                    sources.Add(new CompiledSource(path, reader.GetBlobBytes(document.Hash)));
                }
            }
        }

        return sources;
    }

    private static FileStream? OpenIfThere(string path) => File.Exists(path) ? File.OpenRead(path) : null;

    private sealed class Source
    {
        public byte[] Running = []; // what the running code was compiled from
        public byte[] Text = [];    // what the file holds, once it has been saved since
        public DateTime Seen;       // its date when last read
        public DateTime Saved;
        public bool Edited;
        public bool MayBeIn;        // edited, and patched since by what may have been compiled before it

        public void IsIn()
        {
            Running = Text;
            Edited = false;
            MayBeIn = false;
        }
    }
}
