/// <summary>
/// Search: letters to pick with the arrows (or a keyboard, where there is one), and the apps whose names have what's
/// typed. What isn't on the TV can be looked for in the Play Store or on YouTube.
/// </summary>
public sealed partial class LauncherApp
{
    private const int KeyColumns = 6;
    private const float KeySize = 42;
    private const float KeyGap = 6;
    private const float KeyboardWidth = (KeyColumns * KeySize) + ((KeyColumns - 1) * KeyGap);
    private const int FoundColumns = 3;
    private const int MostFound = FoundColumns * 2;
    private const int LongestSearch = 24;
    private const string FirstKey = "a";

    private static readonly string[] Letters =
        [.. "abcdefghijklmnopqrstuvwxyz1234567890".Select(letter => letter.ToString())];

    private readonly TextState _typing = new();
    private readonly List<ShelfApp> _found = [];
    private bool _searching;
    private string _search = "";
    private ShelfApp? _foundShown; // the result last focused, whose colours the room has

    private void SearchPage()
    {
        using (Row(id: "search page", role: Role.Group, label: "Search")
            .Absolute(0, 0).Size(ScreenWidth, ScreenHeight).PadX(SideMargin).PadY(40).Gap(44)
            .Transition(Transition.Slide(TransitionEdge.Bottom, 40))
            .OnKey(Keys.Escape, CloseSearchCommand).OnKey(Keys.Backspace, DeleteCommand)
            .OnText(_typing, TypedCommand))
        {
            Keyboard();
            using (Column().Grow().Gap(10))
            {
                using (Row().Height(64).ItemsCenter())
                {
                    Text(_search.Length > 0 ? _search : "Type to search").Title().Bold().Ellipsis()
                        .TextColor(White.WithAlpha(_search.Length > 0 ? 1 : 0.7f));
                }

                Results();
            }
        }
    }

    private void Keyboard()
    {
        using (Column(id: "keyboard").Width(KeyboardWidth).KeepSize().Gap(KeyGap))
        {
            for (int first = 0; first < Letters.Length; first += KeyColumns)
            {
                using (Row(id: first).Gap(KeyGap))
                {
                    for (int letter = first; letter < first + KeyColumns; letter++)
                    {
                        SearchKey(Letters[letter], Letters[letter], KeySize, TypeCommand(Letters[letter]));
                    }
                }
            }

            using (Row(id: "wide keys").Gap(KeyGap))
            {
                const float Wide = (KeyboardWidth - KeyGap) / 2;
                SearchKey("space", "Space", Wide, TypeCommand(" "));
                SearchKey("delete", "Delete", Wide, DeleteCommand);
            }
        }
    }

    private void SearchKey(string id, string name, float width, Command pressed)
    {
        bool focused = FocusIsIn(id);
        using (Row(id: id, role: Role.Button, label: name)
            .Size(width, KeySize).Center().Radius(10)
            .Scale(focused ? 1.14f : 1).Fill(focused ? White : White.WithAlpha(0.1f)).Animate(TileSpring)
            .FocusRing(false).OnClick(pressed).OnFocusChange(ChoiceFocusedCommand))
        {
            Text(name).Heading().TextColor(focused ? Slate : White);
        }
    }

    private void Results()
    {
        bool typed = _search.Trim().Length > 0;
        Text(ResultsTitle(typed)).Bold().TextColor(White.WithAlpha(0.9f));
        using (Column(id: "results").Height((2 * NormalTile.Height) + TileGap).Gap(TileGap).KeepSize())
        {
            for (int first = 0; first < _found.Count; first += FoundColumns)
            {
                using (Row(id: first).Gap(TileGap))
                {
                    for (int index = first; index < Math.Min(first + FoundColumns, _found.Count); index++)
                    {
                        ShelfApp app = _found[index];
                        TileFace(app, app.Found, NormalTile, FocusIsIn(app.Found), aside: 0, lean: 0);
                    }
                }
            }
        }

        if (!typed)
        {
            return;
        }

        using (Row(id: "elsewhere").Gap(12).PadTop(20))
        {
            foreach (string place in _source.SearchPlaces)
            {
                bool focused = FocusIsIn(place);
                using (Row(id: place, role: Role.Button, label: $"Search in {place}")
                    .PadX(18).Height(KeySize).ItemsCenter().Radius(KeySize / 2)
                    .Scale(focused ? 1.08f : 1).Fill(focused ? White : White.WithAlpha(0.12f)).Animate(TileSpring)
                    .FocusRing(false).OnClick(SearchInCommand(place)).OnFocusChange(ChoiceFocusedCommand))
                {
                    Text($"Search in {place}").Lead().TextColor(focused ? Slate : White);
                }
            }
        }
    }

    private string ResultsTitle(bool typed)
    {
        if (!typed)
        {
            return "Favourites";
        }

        return _found.Count > 0 ? "On this TV" : "No app on this TV has that name";
    }

    // Names that begin with it first, then those with a word that does, then those with it anywhere.
    private void Search()
    {
        string wanted = _search.Trim();
        _found.Clear();
        if (wanted.Length == 0)
        {
            _found.AddRange(_top.Take(MostFound));
            return;
        }

        _found.AddRange(_top.Concat(_rest)
            .Where(app => !app.IsComing)
            .Select(app => (App: app, Rank: RankOf(app.Name, wanted)))
            .Where(found => found.Rank >= 0)
            .OrderBy(found => found.Rank).ThenBy(found => found.App.Name, StringComparer.CurrentCultureIgnoreCase)
            .Take(MostFound).Select(found => found.App));
    }

    private static int RankOf(string name, string wanted)
    {
        if (name.StartsWith(wanted, StringComparison.CurrentCultureIgnoreCase))
        {
            return 0;
        }

        if (name.Contains(' ' + wanted, StringComparison.CurrentCultureIgnoreCase))
        {
            return 1;
        }

        return name.Contains(wanted, StringComparison.CurrentCultureIgnoreCase) ? 2 : -1;
    }

    [Command]
    private void OpenSearch()
    {
        Touched();
        _searching = true;
        _search = "";
        _foundShown = null;
        Search();
        Focus(FirstKey);
    }

    [Command]
    private void CloseSearch()
    {
        Click(ClickKind.Back);
        _searching = false;
        Focus(SearchButton);
    }

    [Command]
    private void Type(string letter)
    {
        Touched();
        if (_search.Length < LongestSearch && (letter != " " || _search.Length > 0))
        {
            _search += letter;
            Search();
        }
    }

    [Command]
    private void Typed() => Type(_typing.Text.ToString());

    [Command]
    private void Delete()
    {
        Touched();
        if (_search.Length > 0)
        {
            _search = _search[..^1];
            Search();
        }
    }

    [Command]
    private async void SearchIn(string place)
    {
        Touched();
        if (!await _source.SearchIn(place, _search.Trim()))
        {
            _toasts.Show($"{place} couldn't be opened.", NoticeKind.Error);
        }
    }
}
