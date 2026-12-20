// The sidebar's search: the pages whose names match, then what the pages hold that matches, by page, a few each.
// Every page is described off screen into an index on the first key of a search, so a page not yet opened is
// searched too; a match picked opens its page, scrolls to it and lights it.

using System.Diagnostics;
using GpuCs;
using GpuCs.UI;

public sealed partial class GalleryApp
{
    // What a page shows of its matches before "N more".
    private const int HitsShown = 3;

    private readonly SearchIndex _index = new();
    private readonly List<SearchHit> _hits = [];
    private bool _indexed;

    // The page whose matches are all shown, or -1.
    private int _allHitsOf = -1;

    /// <summary>How long the last index of every page took, in milliseconds (for the tests).</summary>
    internal double IndexMilliseconds { get; private set; }

    private void SearchBox()
    {
        using (Row()
            .Height(34).PadX(10).Gap(8).ItemsCenter()
            .Fill(Colors.Well).Radius(Look.ControlRadius).Border(1, Colors.Border).RingsFocus())
        {
            Icon(Look.Search).Decorative().Size(15).Muted();
            // Escape clears the search, and with nothing to clear leaves the field, as a field's Escape does.
            Command? clear = _search.Text.Length > 0 ? ClearSearchCommand : null;
            TextField(_search, "Search pages", id: "search", label: "Search pages")
                .Grow().PadX(0).PadY(6)
                .Fill(ColorF.Transparent).Border(0, ColorF.Transparent)
                .OnChange(SearchCommand)
                .OnKey(Keys.Enter, OpenFirstMatchCommand)
                .OnKey(Keys.Escape, clear)
                .OnKey(Keys.Down, FirstMatchCommand);
            if (_search.Text.Length == 0)
            {
                Text(SearchKeys).Decorative()
                    .PadX(6).PadY(1)
                    .Radius(6).Border(1, Colors.Border).FontSize(Look.Caption - 1).Muted();
            }
        }
    }

    // The pages, by group: a quiet heading over each group, the page shown tinted in the accent. With a search, the
    // pages whose names match, then what's in the pages that does.
    private void PageList()
    {
        using (Tabs(TabLook.Sidebar, label: "Pages").Grow().Gap(1).ScrollY())
        {
            ReadOnlySpan<char> query = _search.Text.Trim();
            string group = "";
            int shown = 0;
            for (int i = 0; i < Pages.Length; i++)
            {
                Entry entry = Pages[i];
                if (query.Length > 0 && !entry.Name.AsSpan().Contains(query, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (entry.Group != group)
                {
                    group = entry.Group;
                    Text(group, id: 500 + i).Decorative()
                        .PadX(10).PadTop(16).PadBottom(4)
                        .Caption().Muted();
                }

                Tab(entry.Name, entry.Page == _page, GoCommand(entry.Page), entry.Icon, id: entry.Key).PadY(7);
                shown++;
            }

            if (query.Length > 0)
            {
                shown += Hits();
            }

            if (shown == 0)
            {
                Text("Nothing matches.")
                    .PadX(10).PadY(8)
                    .Small().Muted();
            }
        }
    }

    // What the pages hold that matches, by page: a few of each, then a row that shows the rest.
    private int Hits()
    {
        int shown = 0;
        int hit = 0;
        while (hit < _hits.Count)
        {
            int page = _hits[hit].Group;
            int end = hit;
            while (end < _hits.Count && _hits[end].Group == page)
            {
                end++;
            }

            int count = end - hit;
            Text(NameOf((Screen)page), id: 700 + page).Decorative()
                .PadX(10).PadTop(16).PadBottom(4)
                .Caption().Muted();
            int limit = page == _allHitsOf ? count : Math.Min(count, HitsShown);
            for (int i = hit; i < hit + limit; i++)
            {
                HitTab(i);
            }

            if (count > limit)
            {
                // Shows the rest here rather than opening a page: a button among the tabs.
                Tab(Format($"{count - limit} more"), false, AllHitsCommand(page), Look.Chevron, id: 900 + page)
                    .PadY(5)
                    .Role(Role.Button);
            }

            shown += count;
            hit = end;
        }

        return shown;
    }

    // A match: what it says, from the word before the words found in a long text, or what it is when that matched.
    private void HitTab(int hit)
    {
        SearchHit found = _hits[hit];
        ReadOnlySpan<char> label = found.Text;
        if (found.At < 0)
        {
            label = Format($"{found.Text} · {SearchIndex.WordFor(found.Role)}");
        }
        else if (found.At > 12 && found.Text.Length > 28)
        {
            label = Format($"…{found.Text.AsSpan(WordBefore(found.Text, found.At))}");
        }

        Tab(label, false, OpenHitCommand(hit), IconOf(found), id: 1000 + hit).PadY(6);
    }

    // Where the word before the one at `at` starts.
    private static int WordBefore(string text, int at)
    {
        int word = text.LastIndexOf(' ', at - 1);
        if (word <= 0)
        {
            return 0;
        }

        int before = text.LastIndexOf(' ', word - 1);
        return before + 1;
    }

    private static GpuCs.Imaging.VectorPath IconOf(SearchHit hit) => hit.Rank switch
    {
        SearchRank.Title => Look.Hash,
        SearchRank.Name => Look.Toggle,
        _ => Look.TextIcon,
    };

    // Each key typed: every page described into the index on a search's first, then what matches found in it.
    [Command]
    private void Search()
    {
        _allHitsOf = -1;
        _hits.Clear();
        ReadOnlySpan<char> query = _search.Text.Trim();
        if (query.IsEmpty)
        {
            _indexed = false;
            return;
        }

        if (!_indexed)
        {
            IndexPages();
        }

        _index.Find(query, _hits);
        // What the shell says already: a page's own title, its group's name over it, and the code button on each card.
        _hits.RemoveAll(IsShellWords);
    }

    private static bool IsShellWords(SearchHit hit)
    {
        Entry entry = EntryOf((Screen)hit.Group);
        return hit.Text.Equals(entry.Name, StringComparison.OrdinalIgnoreCase)
            || hit.Text.Equals(entry.Group, StringComparison.OrdinalIgnoreCase)
            || hit.Text.StartsWith(CodeBehind.CodeLabel, StringComparison.Ordinal);
    }

    // Every page as it is now, the ones not opened yet made for it; each search starts from a fresh index, so what a
    // page shows now is what's found.
    private void IndexPages()
    {
        long started = Stopwatch.GetTimestamp();
        _index.Clear();
        foreach (Entry entry in Pages)
        {
            Index(ViewOf(entry.Page), _index, (int)entry.Page);
        }

        IndexMilliseconds = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        _indexed = true;
    }

    // Enter in the search opens the first page that matches, or the first thing in a page that does.
    [Command]
    private void OpenFirstMatch()
    {
        ReadOnlySpan<char> query = _search.Text.Trim();
        for (int i = 0; i < Pages.Length; i++)
        {
            if (Pages[i].Name.AsSpan().Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                Go(Pages[i].Page);
                ClearSearch();
                return;
            }
        }

        if (_hits.Count > 0)
        {
            OpenHit(0);
        }
    }

    // Down in the search goes to the first match, and the arrows on through them.
    [Command]
    private void FirstMatch()
    {
        ReadOnlySpan<char> query = _search.Text.Trim();
        foreach (Entry entry in Pages)
        {
            if (entry.Name.AsSpan().Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                Focus(entry.Key);
                return;
            }
        }

        if (_hits.Count > 0)
        {
            Focus(1000);
        }
    }

    // A match picked: its page opened, and it scrolled to and lit there. The search stays, to try the next.
    [Command]
    private void OpenHit(int hit)
    {
        SearchHit found = _hits[hit];
        Go((Screen)found.Group);
        Reveal(found.Element);
    }

    // The rest of a page's matches, with the focus on the first of them: the row that showed them goes, and the arrow
    // keys that came to it go on down from there.
    [Command]
    private void AllHits(int page)
    {
        _allHitsOf = page;
        for (int hit = 0; hit < _hits.Count; hit++)
        {
            if (_hits[hit].Group == page)
            {
                Focus(1000 + hit + HitsShown);
                return;
            }
        }
    }

    [Command]
    private void ClearSearch()
    {
        _search.SetText("");
        Search();
    }

    private static Entry EntryOf(Screen screen)
    {
        foreach (Entry entry in Pages)
        {
            if (entry.Page == screen)
            {
                return entry;
            }
        }

        return Pages[0];
    }
}
