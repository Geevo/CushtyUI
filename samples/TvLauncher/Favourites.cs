/// <summary>The favourites in their order, by app id, one a line in a file.</summary>
public sealed class Favourites
{
    private const int FirstPick = 5;

    private readonly string? _path;
    private readonly List<string> _ids = [];
    private bool _chosen;

    public Favourites(string? path)
    {
        _path = path;
        if (SavedLines.Read(path) is { } saved)
        {
            _ids.AddRange(saved.Where(line => line.Length > 0));
            _chosen = true;
        }
    }

    /// <summary>Their ids, in order; one may be of an app since removed.</summary>
    public IReadOnlyList<string> Ids => _ids;

    public bool Has(string id) => _ids.Contains(id);

    /// <summary>Picks the first few, once, for someone who has never chosen any.</summary>
    public void PickFirst(IEnumerable<ShelfApp> apps)
    {
        if (_chosen)
        {
            return;
        }

        _chosen = true;
        _ids.AddRange(apps.Select(app => app.Id).Take(FirstPick));
    }

    /// <summary>Adds an app at the end, or takes it out.</summary>
    public void Toggle(string id)
    {
        if (!_ids.Remove(id))
        {
            _ids.Add(id);
        }

        Save();
    }

    /// <summary>Puts one where another is, those between moving up; not saved, as it may be put back.</summary>
    public void Move(string id, string other)
    {
        int from = _ids.IndexOf(id), to = _ids.IndexOf(other);
        if (from >= 0 && to >= 0)
        {
            _ids.RemoveAt(from);
            _ids.Insert(to, id);
        }
    }

    /// <summary>Puts them in an order they had before.</summary>
    public void Restore(IEnumerable<string> ids)
    {
        _ids.Clear();
        _ids.AddRange(ids);
    }

    /// <summary>Forgets them, for the first few to be picked again.</summary>
    public void Reset()
    {
        _ids.Clear();
        _chosen = false;
    }

    public void Save() => SavedLines.Write(_path, _ids);
}
