// Board: a project board. Cards drag between four columns and within one, and the cards below part on springs
// to open a gap where the card will land. Doing takes three at most and refuses a fourth. A search and the tags
// filter the cards; a card opens into a dialog with its checklist; the keyboard moves the focused card.

using GpuCs;
using GpuCs.Imaging;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.UI;

public sealed partial class GalleryApp
{
    // A card is 400 + its id as a drag payload.
    private const int BoardPayload = 400, MaxCards = 24, DoingLimit = 3, DoingColumn = 2, DoneColumn = 3;
    private const float BoardCardHeight = 104, BoardCardGap = 8, BoardPad = 8;

    private static readonly string[] ColumnNames = ["Ideas", "To do", "Doing", "Done"];
    private static readonly string[] TagNames = ["Design", "Build", "Write", "Research"];
    private static readonly ColorF[] TagColors = [ColorF.FromRgb(0x8B5CF6), ColorF.FromRgb(0x3B82F6), ColorF.FromRgb(0xE09A10), ColorF.FromRgb(0x14A894)];
    private static readonly string[] People = ["Maya", "Jonah", "Priya", "Leo"];
    private static readonly string[] Initials = ["MA", "JO", "PR", "LE"];
    private static readonly ColorF[] PeopleColors = [ColorF.FromRgb(0xF2506A), ColorF.FromRgb(0x2BB894), ColorF.FromRgb(0x4F8CFF), ColorF.FromRgb(0xF29A16)];

    // The cards it starts with: title, tag, person, due day (from 1 November), column, and a line on what it is.
    private static readonly (string Title, int Tag, int Who, int Due, int Column, string About)[] SeedCards =
    [
        ("Sketch the launch page", 0, 0, 18, 1, "Three layouts for the hero, one with the video."),
        ("Pick a typeface for print", 0, 2, 24, 0, "Something that reads at 8 pt on the flyer."),
        ("Write the release notes", 2, 1, 20, 1, "What changed, in the order people will care."),
        ("Interview five customers", 3, 3, 14, 2, "Half an hour each, about how they share boards."),
        ("Cache the board on disk", 1, 1, 22, 2, "So it opens offline and in under 100 ms."),
        ("Draw the empty states", 0, 0, 19, 1, "No cards, no columns, no results for a search."),
        ("Survey the pricing page", 3, 2, 27, 0, "What do the other boards charge a team of ten?"),
        ("Fix the drag on tablets", 1, 3, 15, 2, "A long press should pick the card up, not scroll."),
        ("Record the demo video", 2, 0, 26, 0, "Two minutes, no music, captions on."),
        ("Ship the export to CSV", 1, 1, 12, 3, "Every column, with the checklist as a count."),
        ("Name the new plan", 2, 2, 11, 3, "Short, and not a word that means cheap."),
        ("Test with a screen reader", 3, 3, 13, 3, "Each card reads its column, its tag and its due day."),
        ("Plan the launch email", 2, 2, 23, 1, "One email, one link, sent on the Tuesday."),
        ("Make the icons for tags", 0, 0, 10, 3, "Four, and they must work at 12 px."),
    ];
    private static readonly string[][] SeedSteps =
    [
        ["Wide layout", "Narrow layout", "With the video"],
        ["Shortlist three", "Print a test sheet"],
        ["List the changes", "Write the draft", "Have Leo read it", "Publish"],
        ["Book the calls", "Hold them", "Write up what we heard"],
        ["Save on change", "Load on start", "Measure it"],
        ["No cards", "No columns", "No results"],
        ["Find five boards", "Make the table"],
        ["Reproduce it", "Fix the press", "Try it on two tablets"],
        ["Write the script", "Record", "Edit", "Caption"],
        ["Write the rows", "Quote the commas"],
        ["Ask the team", "Check the names are free"],
        ["Orca on Linux", "Narrator on Windows"],
        ["Write it", "Pick the day"],
        ["Draw them", "Check at 12 px", "Export"],
    ];
    private const int Today = 16;

    private readonly string[] _cardTitle = new string[MaxCards], _cardAbout = new string[MaxCards];
    private readonly string[][] _cardSteps = new string[MaxCards][];
    private readonly int[] _cardTag = new int[MaxCards], _cardWho = new int[MaxCards], _cardDue = new int[MaxCards], _cardDone = new int[MaxCards];
    private readonly int[][] _column = [new int[MaxCards], new int[MaxCards], new int[MaxCards], new int[MaxCards]];
    private readonly int[] _columnCount = new int[4];
    private readonly int[] _shown = new int[MaxCards]; // scratch: the cards a column shows
    private int _cards, _added;
    private int _tagFilter = -1, _openCard = -1, _movedCard = -1;
    private readonly string?[] _cardDesc = new string?[MaxCards];
    private readonly int[] _descColumn = new int[MaxCards], _descDone = new int[MaxCards];
    private static readonly string[] AddLabels = ["Add a card to Ideas", "Add a card to To do", "Add a card to Doing", "Add a card to Done"];
    private readonly TextEditor _boardSearch = new();
    private readonly KeyState _cardKey = new();

    private void InitBoard()
    {
        _cards = 0;
        _added = 0;
        Array.Clear(_columnCount);
        for (int i = 0; i < SeedCards.Length; i++)
        {
            var s = SeedCards[i];
            _cardTitle[i] = s.Title;
            _cardAbout[i] = s.About;
            _cardSteps[i] = SeedSteps[i];
            _cardTag[i] = s.Tag;
            _cardWho[i] = s.Who;
            _cardDue[i] = s.Due;
            // Done cards have every step done; the others some, by how far along their column is.
            int n = SeedSteps[i].Length;
            int done = s.Column == DoneColumn ? n : s.Column == DoingColumn ? (n + 1) / 2 : s.Column == 1 && i % 2 == 0 ? 1 : 0;
            _cardDone[i] = (1 << done) - 1;
            _column[s.Column][_columnCount[s.Column]++] = i;
            _cards++;
        }
        _openCard = _movedCard = -1;
    }

    private void BoardPage(Ui<Msg> ui)
    {
        if (_cards == 0) InitBoard();
        Theme t = ui.Theme;
        Header(ui, "SHOWCASE", "Board",
            "A project board on gpu-cs. Drag a card to another column or another place in its own, and the cards part to make room. Doing takes three at a time. Search, filter by tag, open a card for its checklist, or move the focused card with Alt and the arrows.");
        BoardToolbar(ui, 2, t);
        int dragged = Drag.Active && !Drag.External && Drag.Payload >= BoardPayload && Drag.Payload < BoardPayload + MaxCards ? (int)(Drag.Payload - BoardPayload) : -1;
        using (ui.Row().Key(3).FillWidth().Gap(12).AlignItems(Align.Stretch).Begin())
            for (int c = 0; c < 4; c++)
                BoardColumn(ui, c, dragged, t);
        BoardPreview(ui, t);
        if (_openCard >= 0) CardDialog(ui, t);
    }

    // The search, the tags, and how far along the board is.
    private void BoardToolbar(Ui<Msg> ui, int key, Theme t)
    {
        using (ui.Row().Key(key).FillWidth().Gap(14).AlignItems(Align.Center).WrapItems().Begin())
        {
            using (ui.Row().Key(1).Width(250).Height(36).Gap(8).AlignItems(Align.Center).Padding(10, 0).Radius(Look.ControlRadius)
                .Fill(t.Field).Border(1, t.FieldBorder).RingsFocus().Begin())
            {
                ui.Icon(Look.Search).Key(1).Size(16, 16).TextColor(t.MutedText).Role(Role.Decoration);
                ui.TextField(_boardSearch, "Search cards").Key("board-search").Grow().Fill(ColorF.Transparent).Border(0, ColorF.Transparent)
                    .Padding(0, 6).Label("Search cards").OnChange(new Msg(Act.BdSearch));
            }
            using (ui.Segmented().Key(2).Label("Tag").Begin())
            {
                ui.Segment(_tagFilter < 0, new Msg(Act.BdTag, -1), "All").Key(1);
                for (int g = 0; g < TagNames.Length; g++)
                    ui.Segment(_tagFilter == g, new Msg(Act.BdTag, g), TagNames[g]).Key(g + 2);
            }
            ui.Spacer().Key(3);
            int done = _columnCount[DoneColumn];
            using (ui.Column().Key(4).Width(180).Gap(6).Begin())
            {
                ui.Text($"{done} of {_cards} done").Key(1).FontSize(Look.Small).TextColor(t.MutedText);
                ui.Progress(_cards == 0 ? 0 : (float)done / _cards).Key(2).FillWidth().Label("Cards done");
            }
            // Who is on the board: overlapping faces.
            using (ui.Box().Key(5).Size(30 + 24 * (People.Length - 1), 30).Role(Role.Decoration).Begin())
                for (int p = 0; p < People.Length; p++)
                    Face(ui, p + 1, p, 30, t).Absolute(24 * p, 0).Border(2, t.Surface);
        }
    }

    private static Element<Msg> Face(Ui<Msg> ui, int key, int who, float size, Theme t)
    {
        Element<Msg> face = ui.Box().Key(key).Size(size, size).Radius(size / 2).Fill(PeopleColors[who]).Center().Tooltip(People[who]);
        using (face.Begin())
            ui.Text(Initials[who]).Key(1).FontSize(size * 0.34f).Bold().TextColor(ColorF.White).Role(Role.Decoration);
        return face;
    }

    private bool Passes(int card)
    {
        if (_tagFilter >= 0 && _cardTag[card] != _tagFilter) return false;
        ReadOnlySpan<char> q = _boardSearch.Text.Trim();
        return q.Length == 0 || _cardTitle[card].AsSpan().Contains(q, StringComparison.OrdinalIgnoreCase);
    }

    // The cards column c shows, in order, leaving out the one being dragged; into _shown.
    private int ShownIn(int c, int dragged)
    {
        int n = 0;
        for (int i = 0; i < _columnCount[c]; i++)
        {
            int card = _column[c][i];
            if (card != dragged && Passes(card)) _shown[n++] = card;
        }
        return n;
    }

    private static bool Refuses(int c, int dragged, int[] count, int[][] column) =>
        c == DoingColumn && count[c] >= DoingLimit && Array.IndexOf(column[c], dragged, 0, count[c]) < 0;

    private int ColumnOf(int card)
    {
        for (int c = 0; c < 4; c++)
            if (Array.IndexOf(_column[c], card, 0, _columnCount[c]) >= 0) return c;
        return -1;
    }

    // Where in column c the dragged card would land, among the n cards it shows.
    private static int Slot(DragState drag, int n)
    {
        float middle = drag.TargetPoint.Y - drag.Grab.Y + BoardCardHeight / 2 - BoardPad;
        return Math.Clamp((int)MathF.Floor(middle / (BoardCardHeight + BoardCardGap)), 0, n);
    }

    private void BoardColumn(Ui<Msg> ui, int c, int dragged, Theme t)
    {
        bool refuses = dragged >= 0 && Refuses(c, dragged, _columnCount, _column);
        var drop = new Msg(Act.BdDrop, c);
        bool over = dragged >= 0 && !refuses && ui.IsDragOver(drop);
        int n = ShownIn(c, dragged);
        // The gap: where the card would land while it's over this column, or where it came from while it's over none.
        int gap = -1;
        if (over) gap = Slot(Drag, n);
        else if (dragged >= 0 && ColumnOf(dragged) == c && !AnyColumnOver(ui, dragged))
        {
            gap = 0;
            for (int i = 0; i < _columnCount[c] && _column[c][i] != dragged; i++)
                if (Passes(_column[c][i])) gap++;
        }

        ColorF dot = c switch { 0 => t.MutedText, 1 => t.Accent, 2 => t.Warning, _ => t.Success };
        using (ui.Column().Key(c + 1).Width(1).Grow().Gap(10).Padding(new Edges(8, 12, 8, 8)).Radius(Look.CardRadius)
            .Fill(over ? t.Accent.WithAlpha(t.IsDark ? 0.10f : 0.06f) : StageFill(t))
            .Border(1, refuses ? t.Error.WithAlpha(0.6f) : over ? t.Accent.WithAlpha(0.5f) : t.Border)
            .Role(Role.Group).Label(ColumnNames[c]).Begin())
        {
            using (ui.Row().Key(1).Gap(8).AlignItems(Align.Center).Padding(6, 0).Height(30).Begin())
            {
                ui.Box().Key(1).Size(8, 8).Radius(4).Fill(dot).Role(Role.Decoration);
                ui.Text(ColumnNames[c]).Key(2).FontSize(Look.Small + 1).Bold();
                var count = c == DoingColumn ? ui.Text($"{_columnCount[c]}/{DoingLimit}") : ui.Text($"{_columnCount[c]}");
                count.Key(3).FontSize(Look.Caption)
                    .TextColor(refuses ? t.Error : t.MutedText).Padding(7, 1).Radius(9).Fill(t.IsDark ? new ColorF(1, 1, 1, 0.06f) : new ColorF(0, 0, 0, 0.05f));
                ui.Spacer().Key(4);
                using (ui.Box().Key(5).Size(28, 28).Radius(8).Center().HoverFill(t.Hover).PressedFill(t.Pressed)
                    .OnClick(new Msg(Act.BdAdd, c)).Role(Role.Button).Label(AddLabels[c]).Tooltip("Add a card")
                    .Disabled(c == DoingColumn && _columnCount[c] >= DoingLimit || _cards >= MaxCards).Begin())
                    ui.Icon(Look.Plus).Key(1).Size(16, 16).TextColor(t.MutedText).Role(Role.Decoration);
            }
            if (refuses)
                ui.Text("Doing is full. Finish something first.").Key(2).FontSize(Look.Caption).TextColor(t.Error).Padding(6, 0);
            // The list is the drop target; Animate so the cards slide apart while the pointer drags.
            using (ui.Column().Key(3).FillWidth().Grow().MinHeight(BoardCardHeight * 2).Padding(BoardPad).Gap(BoardCardGap)
                .OnDrop(drop).Animate(t.Spring).Begin())
            {
                for (int v = 0, i = 0; v <= n; v++)
                {
                    if (v == gap)
                        ui.Box().Key(99).FillWidth().Height(BoardCardHeight).Radius(12).Fill(t.Accent.WithAlpha(0.07f))
                            .Border(1.5f, t.Accent.WithAlpha(0.35f)).Role(Role.Decoration);
                    if (i < n) BoardCard(ui, _shown[i++], c, t);
                }
                if (n == 0 && gap < 0)
                    ui.Text(_columnCount[c] == 0 ? "Nothing here yet." : "No card matches.").Key(98).FontSize(Look.Small)
                        .TextColor(t.MutedText).Padding(8, 10);
            }
        }
    }

    private bool AnyColumnOver(Ui<Msg> ui, int dragged)
    {
        for (int c = 0; c < 4; c++)
            if (!Refuses(c, dragged, _columnCount, _column) && ui.IsDragOver(new Msg(Act.BdDrop, c))) return true;
        return false;
    }

    private void BoardCard(Ui<Msg> ui, int card, int c, Theme t)
    {
        int steps = _cardSteps[card].Length, done = System.Numerics.BitOperations.PopCount((uint)_cardDone[card]);
        using (ui.Column().Key(100 + card).FillWidth().Height(BoardCardHeight).Padding(12).Gap(8).Radius(12)
            .Fill(t.RaisedSurface).Border(1, _movedCard == card ? t.Accent.WithAlpha(0.6f) : t.Border)
            .Shadow(0, 1, 3, new ColorF(0, 0, 0, t.IsDark ? 0.3f : 0.06f)).Morph(9500 + card)
            .Draggable(BoardPayload + card).OnClick(new Msg(Act.BdOpen, card)).OnKey(_cardKey, new Msg(Act.BdKey, card)).Focusable()
            .Cursor(PointerCursor.Grab).Role(Role.Button).Label(_cardTitle[card])
            .Description(CardDescription(card, c, done, steps)).Begin())
            CardFace(ui, card, t, steps, done);
    }

    // What a screen reader hears after the title, made again only when the column or the checklist changes.
    private string CardDescription(int card, int c, int done, int steps)
    {
        if (_cardDesc[card] is null || _descColumn[card] != c || _descDone[card] != done)
        {
            _cardDesc[card] = $"{ColumnNames[c]}, {TagNames[_cardTag[card]]}, {People[_cardWho[card]]}, due {DueText(_cardDue[card])}, {done} of {steps} steps done";
            _descColumn[card] = c;
            _descDone[card] = done;
        }
        return _cardDesc[card]!;
    }

    private static string DueText(int day) => day > 30 ? $"Dec {day - 30}" : $"Nov {day}";

    // What a card shows: its tag, its title, who has it, when it is due and its checklist.
    private void CardFace(Ui<Msg> ui, int card, Theme t, int steps, int done)
    {
        ColorF tag = TagColors[_cardTag[card]];
        ui.Text(TagNames[_cardTag[card]]).Key(1).FontSize(Look.Caption - 0.5f).Bold().TextColor(tag).Padding(7, 2).Radius(6)
            .Fill(tag.WithAlpha(t.IsDark ? 0.22f : 0.12f)).AlignSelf(Align.Start).Role(Role.Decoration);
        ui.Text(_cardTitle[card]).Key(2).FontSize(Look.Body).Bold().Ellipsis().Role(Role.Decoration);
        using (ui.Row().Key(3).Gap(10).AlignItems(Align.Center).Role(Role.Decoration).Begin())
        {
            Face(ui, 1, _cardWho[card], 22, t);
            ui.Spacer().Key(2);
            int due = _cardDue[card];
            bool late = due < Today && done < steps;
            ColorF dueColour = late ? t.Error : t.MutedText;
            ui.Icon(Look.Clock).Key(3).Size(14, 14).TextColor(dueColour);
            // Each $"..." on its own: under a ?: it would be a string made every frame.
            var dueText = due > 30 ? ui.Text($"Dec {due - 30}") : ui.Text($"Nov {due}");
            dueText.Key(4).FontSize(Look.Caption).TextColor(dueColour);
            ColorF stepColour = steps > 0 && done == steps ? t.Success : t.MutedText;
            ui.Icon(Look.Steps).Key(5).Size(14, 14).TextColor(stepColour);
            ui.Text($"{done}/{steps}").Key(6).FontSize(Look.Caption).TextColor(stepColour);
        }
    }

    // The card under the pointer: lifted, a little larger, on a soft shadow. No tilt: it makes the edges and text jagged.
    private void BoardPreview(Ui<Msg> ui, Theme t)
    {
        DragState drag = Drag;
        if (!drag.Active || drag.External || drag.Payload < BoardPayload || drag.Payload >= BoardPayload + MaxCards) return;
        int card = (int)(drag.Payload - BoardPayload);
        int steps = _cardSteps[card].Length, done = System.Numerics.BitOperations.PopCount((uint)_cardDone[card]);
        using (ui.DragPreview().Key(903).Begin())
        using (ui.Column().Key(1).Size(drag.SourceSize.X, drag.SourceSize.Y).Padding(12).Gap(8).Radius(12)
            .Fill(t.RaisedSurface).Border(1, t.Accent.WithAlpha(0.45f)).Scale(1.03f).Morph(9500 + card)
            .Shadow(0, 14, 30, new ColorF(0, 0, 0, t.IsDark ? 0.5f : 0.16f)).Begin())
            CardFace(ui, card, t, steps, done);
    }

    // A card opened: what it is, who has it, its checklist, and where it is.
    private void CardDialog(Ui<Msg> ui, Theme t)
    {
        int card = _openCard, c = ColumnOf(card);
        using (ui.Dialog().Key(904).OnDismiss(new Msg(Act.BdClose)).LabelledBy("gpu-cs.dialog.title").Width(460).Begin())
        {
            ColorF tag = TagColors[_cardTag[card]];
            using (ui.Row().Key(1).Gap(8).AlignItems(Align.Center).Begin())
            {
                ui.Text(TagNames[_cardTag[card]]).Key(1).FontSize(Look.Caption).Bold().TextColor(tag).Padding(7, 2).Radius(6)
                    .Fill(tag.WithAlpha(t.IsDark ? 0.22f : 0.12f));
                ui.Text($"in {ColumnNames[c]}").Key(2).FontSize(Look.Small).TextColor(t.MutedText);
            }
            ui.DialogTitle(_cardTitle[card]);
            ui.Text(_cardAbout[card]).Key(3).Wrap().TextColor(t.MutedText).LineHeight(1.4f);
            using (ui.Row().Key(4).Gap(10).AlignItems(Align.Center).Begin())
            {
                Face(ui, 1, _cardWho[card], 26, t);
                ui.Text(People[_cardWho[card]]).Key(2).FontSize(Look.Small);
                ui.Spacer().Key(3);
                ui.Icon(Look.Clock).Key(4).Size(15, 15).TextColor(t.MutedText).Role(Role.Decoration);
                ui.Text($"Due {DueText(_cardDue[card])}").Key(5).FontSize(Look.Small);
            }
            string[] steps = _cardSteps[card];
            using (ui.Column().Key(5).Gap(2).Role(Role.Group).Label("Checklist").Begin())
            {
                ui.Text("Checklist").Key(1).FontSize(Look.Caption).Bold().TextColor(t.MutedText).Padding(4, 4);
                for (int s = 0; s < steps.Length; s++)
                    ui.Checkbox((_cardDone[card] & 1 << s) != 0, new Msg(Act.BdStep, s), steps[s]).Key(s + 2);
                if (steps.Length == 0)
                    ui.Text("No steps.").Key(20).FontSize(Look.Small).TextColor(t.MutedText).Padding(4, 2);
            }
            using (ui.Segmented().Key(6).Label("Column").FillWidth().Begin())
                for (int m = 0; m < 4; m++)
                    ui.Segment(c == m, new Msg(Act.BdMoveTo, m), ColumnNames[m]).Key(m + 1).Grow()
                        .Disabled(m != c && Refuses(m, card, _columnCount, _column));
            using (ui.Row().Key(7).Gap(8).Begin())
            {
                ui.Button(new Msg(Act.BdDelete), "Delete", ButtonKind.Destructive).Key(1);
                ui.Spacer().Key(2);
                ui.Button(new Msg(Act.BdClose), "Done", ButtonKind.Primary).Key(3).Default().MinWidth(80);
            }
        }
    }

    private void UpdateBoard(Msg msg)
    {
        switch (msg.Action)
        {
            case Act.BdSearch: break; // the columns filter as they render
            case Act.BdTag: _tagFilter = msg.Id; break;
            case Act.BdDrop:
            {
                DragState drag = Drag;
                if (drag.Payload < BoardPayload || drag.Payload >= BoardPayload + MaxCards) break;
                int card = (int)(drag.Payload - BoardPayload), to = msg.Id;
                if (Refuses(to, card, _columnCount, _column)) break;
                int n = ShownIn(to, card);
                int slot = Slot(drag, n);
                // Before the card shown at the slot, or after the last one shown.
                int before = slot < n ? _shown[slot] : -1;
                Take(card);
                int at = before >= 0 ? Array.IndexOf(_column[to], before, 0, _columnCount[to])
                    : n > 0 ? Array.IndexOf(_column[to], _shown[n - 1], 0, _columnCount[to]) + 1 : _columnCount[to];
                Put(card, to, at);
                break;
            }
            case Act.BdKey:
            {
                int card = msg.Id, c = ColumnOf(card);
                int at = Array.IndexOf(_column[c], card, 0, _columnCount[c]);
                // A card in another column is a new element there, so the focus follows it by its key.
                if (_cardKey.Is(Keys.Left, KeyModifiers.Alt) && c > 0) { MoveCard(card, c - 1, at); Focus(100 + card); }
                else if (_cardKey.Is(Keys.Right, KeyModifiers.Alt) && c < 3) { MoveCard(card, c + 1, at); Focus(100 + card); }
                else if (_cardKey.Is(Keys.Up, KeyModifiers.Alt) && at > 0) { Take(card); Put(card, c, at - 1); }
                else if (_cardKey.Is(Keys.Down, KeyModifiers.Alt) && at < _columnCount[c] - 1) { Take(card); Put(card, c, at + 1); }
                else if (_cardKey.Is(Keys.Delete)) Remove(card);
                else _cardKey.Handled = false;
                break;
            }
            case Act.BdOpen: _openCard = msg.Id; break;
            case Act.BdClose: _openCard = -1; break;
            case Act.BdStep when _openCard >= 0:
                _cardDone[_openCard] ^= 1 << msg.Id;
                break;
            case Act.BdMoveTo when _openCard >= 0:
            {
                int c = ColumnOf(_openCard);
                if (msg.Id != c) MoveCard(_openCard, msg.Id, _columnCount[msg.Id]);
                break;
            }
            case Act.BdDelete when _openCard >= 0:
                Remove(_openCard);
                _openCard = -1;
                break;
            case Act.BdAdd when _cards < MaxCards:
            {
                // A new card takes the first free id.
                int id = 0;
                while (id < MaxCards && ColumnOf(id) >= 0) id++;
                if (id == MaxCards || Refuses(msg.Id, id, _columnCount, _column)) break;
                _added++;
                _cardTitle[id] = _added == 1 ? "New card" : $"New card {_added}";
                _cardAbout[id] = "Added just now. Open it to see it, or drag it where it belongs.";
                _cardSteps[id] = [];
                _cardTag[id] = _tagFilter >= 0 ? _tagFilter : _added % 4;
                _cardWho[id] = _added % 4;
                _cardDue[id] = Today + 7;
                _cardDone[id] = 0;
                _cardDesc[id] = null;
                Put(id, msg.Id, 0);
                _cards++;
                break;
            }
        }
    }

    // Moves a card to column `to` at `at` (clamped), unless the column refuses it.
    private void MoveCard(int card, int to, int at)
    {
        if (Refuses(to, card, _columnCount, _column)) return;
        Take(card);
        Put(card, to, Math.Min(at, _columnCount[to]));
    }

    private void Take(int card)
    {
        int c = ColumnOf(card);
        int at = Array.IndexOf(_column[c], card, 0, _columnCount[c]);
        Array.Copy(_column[c], at + 1, _column[c], at, _columnCount[c] - at - 1);
        _columnCount[c]--;
    }

    private void Put(int card, int c, int at)
    {
        Array.Copy(_column[c], at, _column[c], at + 1, _columnCount[c] - at);
        _column[c][at] = card;
        _columnCount[c]++;
        _movedCard = card;
    }

    private void Remove(int card)
    {
        Take(card);
        _cards--;
        if (_movedCard == card) _movedCard = -1;
    }
}
