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
    private const int BoardPayload = 400;
    private const int MaxCards = 24;
    private const int DoingLimit = 3;
    private const int ToDoColumn = 1;
    private const int DoingColumn = 2;
    private const int DoneColumn = 3;
    private const float BoardCardHeight = 104;
    private const float BoardCardGap = 8;
    private const float BoardPad = 8;

    // A card's element is keyed 100 + its id, and its morph key, shared with the drag preview, is 9500 + its id.
    private const int CardKeyBase = 100;
    private const int CardMorphBase = 9500;

    private static readonly string[] ColumnNames = ["Ideas", "To do", "Doing", "Done"];
    private static readonly string[] TagNames = ["Design", "Build", "Write", "Research"];
    private static readonly ColorF[] TagColors =
    [
        ColorF.FromRgb(0x8B5CF6), ColorF.FromRgb(0x3B82F6), ColorF.FromRgb(0xE09A10), ColorF.FromRgb(0x14A894),
    ];
    private static readonly string[] People = ["Maya", "Jonah", "Priya", "Leo"];
    private static readonly string[] Initials = ["MA", "JO", "PR", "LE"];
    private static readonly ColorF[] PeopleColors =
    [
        ColorF.FromRgb(0xF2506A), ColorF.FromRgb(0x2BB894), ColorF.FromRgb(0x4F8CFF), ColorF.FromRgb(0xF29A16),
    ];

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

    private readonly string[] _cardTitle = new string[MaxCards];
    private readonly string[] _cardAbout = new string[MaxCards];
    private readonly string[][] _cardSteps = new string[MaxCards][];
    private readonly int[] _cardTag = new int[MaxCards];
    private readonly int[] _cardWho = new int[MaxCards];
    private readonly int[] _cardDue = new int[MaxCards];
    private readonly int[] _cardDone = new int[MaxCards]; // a bit for each step of the checklist, set when done
    private readonly int[][] _column = [new int[MaxCards], new int[MaxCards], new int[MaxCards], new int[MaxCards]];
    private readonly int[] _columnCount = new int[4];
    private readonly int[] _shown = new int[MaxCards]; // scratch: the cards a column shows
    private int _cards;
    private int _added;
    private int _tagFilter = -1;
    private int _openCard = -1;
    private int _movedCard = -1;
    private readonly string?[] _cardDesc = new string?[MaxCards];
    private readonly int[] _descColumn = new int[MaxCards];
    private readonly int[] _descDone = new int[MaxCards];
    private static readonly string[] AddLabels =
        ["Add a card to Ideas", "Add a card to To do", "Add a card to Doing", "Add a card to Done"];
    private readonly TextEditor _boardSearch = new();
    private readonly KeyState _cardKey = new();

    private void InitBoard()
    {
        _cards = 0;
        _added = 0;
        Array.Clear(_columnCount);
        for (int i = 0; i < SeedCards.Length; i++)
        {
            (string title, int tag, int who, int due, int column, string about) = SeedCards[i];
            _cardTitle[i] = title;
            _cardAbout[i] = about;
            _cardSteps[i] = SeedSteps[i];
            _cardTag[i] = tag;
            _cardWho[i] = who;
            _cardDue[i] = due;
            // Done cards have every step done; the others some, by how far along their column is.
            int steps = SeedSteps[i].Length;
            int done = column switch
            {
                DoneColumn => steps,
                DoingColumn => (steps + 1) / 2,
                ToDoColumn when i % 2 == 0 => 1,  // every other card in To do has made a start
                _ => 0,
            };
            _cardDone[i] = (1 << done) - 1; // the first `done` steps
            _column[column][_columnCount[column]++] = i;
            _cards++;
        }
        _openCard = -1;
        _movedCard = -1;
    }

    private void BoardPage(Ui<Command> ui)
    {
        if (_cards == 0)
            InitBoard();
        Theme theme = ui.Theme;
        Header(ui, "SHOWCASE", "Board",
            "A project board on gpu-cs. Drag a card to another column or another place in its own, and the cards "
            + "part to make room. Doing takes three at a time. Search, filter by tag, open a card for its "
            + "checklist, or move the focused card with Alt and the arrows.");
        BoardToolbar(ui, 2, theme);
        int dragged = DraggedCard();
        using (ui.Row().Key(3).FillWidth().Gap(12).AlignItems(Align.Stretch).Begin())
        {
            for (int column = 0; column < 4; column++)
                BoardColumn(ui, column, dragged, theme);
        }
        BoardPreview(ui, theme);
        if (_openCard >= 0)
            CardDialog(ui, theme);
    }

    // The card being dragged within the window, or -1 when no card is.
    private int DraggedCard()
    {
        DragState drag = Drag;
        bool isCard = drag.Active && !drag.External
            && drag.Payload >= BoardPayload && drag.Payload < BoardPayload + MaxCards;
        return isCard ? (int)(drag.Payload - BoardPayload) : -1;
    }

    // The search, the tags, and how far along the board is.
    private void BoardToolbar(Ui<Command> ui, int key, Theme theme)
    {
        using (ui.Row().Key(key).FillWidth().Gap(14).AlignItems(Align.Center).WrapItems().Begin())
        {
            using (ui.Row().Key(1)
                .Width(250).Shrink().MinWidth(160).Height(36).Gap(8).AlignItems(Align.Center).Padding(10, 0)
                .Radius(Look.ControlRadius).Fill(theme.Field).Border(1, theme.FieldBorder).RingsFocus()
                .Begin())
            {
                ui.Icon(Look.Search).Key(1).Role(Role.Decoration).Size(16, 16).TextColor(theme.MutedText);
                ui.TextField(_boardSearch, "Search cards").Key("board-search").Label("Search cards")
                    .Grow().Padding(0, 6)
                    .Fill(ColorF.Transparent).Border(0, ColorF.Transparent)
                    .OnChange(new Msg(Act.BoardSearch));
            }
            using (ui.Segmented().Key(2).Label("Tag").Begin())
            {
                ui.Segment(_tagFilter < 0, new Msg(Act.BoardTag, -1), "All").Key(1);
                for (int tag = 0; tag < TagNames.Length; tag++)
                    ui.Segment(_tagFilter == tag, new Msg(Act.BoardTag, tag), TagNames[tag]).Key(tag + 2);
            }
            ui.Spacer().Key(3);
            int done = _columnCount[DoneColumn];
            using (ui.Column().Key(4).Width(180).Gap(6).Begin())
            {
                ui.Text($"{done} of {_cards} done").Key(1).FontSize(Look.Small).TextColor(theme.MutedText);
                ui.Progress(_cards == 0 ? 0 : (float)done / _cards).Key(2).Label("Cards done").FillWidth();
            }
            // Who is on the board: 30 px faces, each 24 px along, so they overlap.
            using (ui.Box().Key(5).Role(Role.Decoration).Size(30 + (24 * (People.Length - 1)), 30).Begin())
            {
                for (int person = 0; person < People.Length; person++)
                    Face(ui, person + 1, person, 30, theme).Absolute(24 * person, 0).Border(2, theme.Surface);
            }
        }
    }

    private static Element<Command> Face(Ui<Command> ui, int key, int who, float size, Theme theme)
    {
        Element<Command> face = ui.Box().Key(key).Tooltip(People[who])
            .Size(size, size).Center()
            .Radius(size / 2).Fill(PeopleColors[who].ReadableOn(ColorF.White));
        using (face.Begin())
        {
            ui.Text(Initials[who]).Key(1).Role(Role.Decoration)
                .FontSize(size * 0.34f).Bold().TextColor(ColorF.White);
        }
        return face;
    }

    private bool Passes(int card)
    {
        if (_tagFilter >= 0 && _cardTag[card] != _tagFilter)
            return false;
        ReadOnlySpan<char> query = _boardSearch.Text.Trim();
        return query.Length == 0 || _cardTitle[card].AsSpan().Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    // The cards a column shows, in order, leaving out the one being dragged; into _shown.
    private int ShownIn(int column, int dragged)
    {
        int count = 0;
        for (int i = 0; i < _columnCount[column]; i++)
        {
            int card = _column[column][i];
            if (card != dragged && Passes(card))
                _shown[count++] = card;
        }
        return count;
    }

    // Doing refuses a card from another column once it holds its limit.
    private static bool Refuses(int column, int dragged, int[] count, int[][] columns) =>
        column == DoingColumn
        && count[column] >= DoingLimit
        && Array.IndexOf(columns[column], dragged, 0, count[column]) < 0;

    private int ColumnOf(int card)
    {
        for (int column = 0; column < 4; column++)
        {
            if (Array.IndexOf(_column[column], card, 0, _columnCount[column]) >= 0)
                return column;
        }
        return -1;
    }

    private void BoardColumn(Ui<Command> ui, int column, int dragged, Theme theme)
    {
        bool refuses = dragged >= 0 && Refuses(column, dragged, _columnCount, _column);
        var drop = new Msg(Act.BoardDrop, column);
        bool over = dragged >= 0 && !refuses && ui.IsDragOver(drop);
        int shown = ShownIn(column, dragged);
        // The gap: where the card would land while it's over this column, or where it came from while it's over
        // none.
        int gap = -1;
        if (over)
        {
            gap = Math.Clamp(Drag.Slot, 0, shown);
        }
        else if (dragged >= 0 && ColumnOf(dragged) == column && !AnyColumnOver(ui, dragged))
        {
            gap = 0;
            for (int i = 0; i < _columnCount[column] && _column[column][i] != dragged; i++)
            {
                if (Passes(_column[column][i]))
                    gap++;
            }
        }

        ColorF dot = column switch
        {
            0 => theme.MutedText,
            1 => theme.Accent,
            2 => theme.Warning,
            _ => theme.Success,
        };
        ColorF fill = over ? theme.Accent.WithAlpha(theme.IsDark ? 0.10f : 0.06f) : StageFill(theme);
        ColorF border;
        if (refuses)
            border = theme.Error.WithAlpha(0.6f);
        else if (over)
            border = theme.Accent.WithAlpha(0.5f);
        else
            border = theme.Border;
        using (ui.Column().Key(column + 1).Role(Role.Group).Label(ColumnNames[column])
            .Share().Gap(10).Padding(new Edges(8, 12, 8, 8))
            .Radius(Look.CardRadius).Fill(fill).Border(1, border)
            .Begin())
        {
            ColumnHeader(ui, column, refuses, dot, theme);
            if (refuses)
            {
                ui.Text("Doing is full. Finish something first.").Key(2)
                    .Padding(6, 0).FontSize(Look.Caption).TextColor(theme.Error);
            }
            // The list is the drop target.
            using (ui.Column().Key(3)
                .FillWidth().Grow().MinHeight(BoardCardHeight * 2).Padding(BoardPad).Gap(BoardCardGap)
                .OnDrop(drop)
                .Begin())
            {
                // The cards, with the gap before the card at its slot, or after the last.
                int next = 0;
                for (int slot = 0; slot <= shown; slot++)
                {
                    if (slot == gap)
                        ui.DropGap().Key(99).Radius(12);
                    if (next < shown)
                        BoardCard(ui, _shown[next++], column, theme);
                }
                if (shown == 0 && gap < 0)
                {
                    string empty = _columnCount[column] == 0 ? "Nothing here yet." : "No card matches.";
                    ui.Text(empty).Key(98).Padding(8, 10).FontSize(Look.Small).TextColor(theme.MutedText);
                }
            }
        }
    }

    // A column's name, its count of cards, and its button to add one.
    private void ColumnHeader(Ui<Command> ui, int column, bool refuses, ColorF dot, Theme theme)
    {
        using (ui.Row().Key(1).Gap(8).AlignItems(Align.Center).Padding(6, 0).Height(30).Begin())
        {
            ui.Box().Key(1).Role(Role.Decoration).Size(8, 8).Radius(4).Fill(dot);
            ui.Text(ColumnNames[column]).Key(2).FontSize(Look.Small + 1).Bold();
            Element<Command> count = column == DoingColumn
                ? ui.Text($"{_columnCount[column]}/{DoingLimit}")
                : ui.Text($"{_columnCount[column]}");
            ColorF countFill = theme.IsDark ? new ColorF(1, 1, 1, 0.06f) : new ColorF(0, 0, 0, 0.05f);
            count.Key(3)
                .Padding(7, 1)
                .FontSize(Look.Caption).TextColor(refuses ? theme.Error : theme.MutedText).Radius(9).Fill(countFill);
            ui.Spacer().Key(4);
            bool doingFull = column == DoingColumn && _columnCount[column] >= DoingLimit;
            bool cannotAdd = doingFull || _cards >= MaxCards;
            using (ui.Box().Key(5).Role(Role.Button).Label(AddLabels[column]).Tooltip("Add a card")
                .Size(28, 28).Center()
                .Radius(8).HoverFill(theme.Hover).PressedFill(theme.Pressed)
                .OnClick(new Msg(Act.BoardAdd, column)).Disabled(cannotAdd)
                .Begin())
                ui.Icon(Look.Plus).Key(1).Role(Role.Decoration).Size(16, 16).TextColor(theme.MutedText);
        }
    }

    private bool AnyColumnOver(Ui<Command> ui, int dragged)
    {
        for (int column = 0; column < 4; column++)
        {
            if (!Refuses(column, dragged, _columnCount, _column) && ui.IsDragOver(new Msg(Act.BoardDrop, column)))
                return true;
        }
        return false;
    }

    private void BoardCard(Ui<Command> ui, int card, int column, Theme theme)
    {
        int steps = _cardSteps[card].Length;
        int done = System.Numerics.BitOperations.PopCount((uint)_cardDone[card]);
        ColorF border = _movedCard == card ? theme.Accent.WithAlpha(0.6f) : theme.Border;
        var shadow = new ColorF(0, 0, 0, theme.IsDark ? 0.3f : 0.06f);
        using (ui.Column().Key(CardKeyBase + card)
            .Role(Role.Button).Label(_cardTitle[card]).Description(CardDescription(card, column, done, steps))
            .FillWidth().Height(BoardCardHeight).Padding(12).Gap(8)
            .Radius(12).Fill(theme.RaisedSurface).Border(1, border).Shadow(0, 1, 3, shadow)
            .Morph(CardMorphBase + card)
            .Draggable(BoardPayload + card).Cursor(PointerCursor.Grab)
            .OnClick(new Msg(Act.BoardOpen, card)).OnKey(_cardKey, new Msg(Act.BoardKey, card)).Focusable()
            .Begin())
            CardFace(ui, card, theme, steps, done);
    }

    // What a screen reader hears after the title, made again only when the column or the checklist changes.
    private string CardDescription(int card, int column, int done, int steps)
    {
        if (_cardDesc[card] is null || _descColumn[card] != column || _descDone[card] != done)
        {
            string tag = TagNames[_cardTag[card]];
            string person = People[_cardWho[card]];
            string due = DueText(_cardDue[card]);
            _cardDesc[card] = $"{ColumnNames[column]}, {tag}, {person}, due {due}, {done} of {steps} steps done";
            _descColumn[card] = column;
            _descDone[card] = done;
        }
        return _cardDesc[card]!;
    }

    // Days are counted from 1 November: day 31 is 1 December.
    private static string DueText(int day) => day > 30 ? $"Dec {day - 30}" : $"Nov {day}";

    // What a card shows: its tag, its title, who has it, when it is due and its checklist.
    private void CardFace(Ui<Command> ui, int card, Theme theme, int steps, int done)
    {
        ColorF tag = TagColors[_cardTag[card]];
        ColorF tagFill = tag.WithAlpha(theme.IsDark ? 0.22f : 0.12f);
        ui.Text(TagNames[_cardTag[card]]).Key(1).Role(Role.Decoration)
            .Padding(7, 2).AlignSelf(Align.Start)
            .FontSize(Look.Caption - 0.5f).Bold().TextColor(theme.Readable(tag, tagFill, theme.RaisedSurface))
            .Radius(6).Fill(tagFill);
        ui.Text(_cardTitle[card]).Key(2).Role(Role.Decoration).FontSize(Look.Body).Bold().Ellipsis();
        using (ui.Row().Key(3).Role(Role.Decoration).Gap(10).AlignItems(Align.Center).Begin())
        {
            Face(ui, 1, _cardWho[card], 22, theme);
            ui.Spacer().Key(2);
            int due = _cardDue[card];
            bool late = due < Today && done < steps;
            ColorF dueColour = late ? theme.Error : theme.MutedText;
            ui.Icon(Look.Clock).Key(3).Size(14, 14).TextColor(dueColour);
            // Each $"..." on its own: under a ?: it would be a string made every frame.
            Element<Command> dueText = due > 30 ? ui.Text($"Dec {due - 30}") : ui.Text($"Nov {due}");
            dueText.Key(4).FontSize(Look.Caption).TextColor(dueColour);
            ColorF stepColour = steps > 0 && done == steps ? theme.Success : theme.MutedText;
            ui.Icon(Look.Steps).Key(5).Size(14, 14).TextColor(stepColour);
            ui.Text($"{done}/{steps}").Key(6).FontSize(Look.Caption).TextColor(stepColour);
        }
    }

    // The card under the pointer: lifted, a little larger, on a soft shadow. No tilt: it makes the edges and text
    // jagged.
    private void BoardPreview(Ui<Command> ui, Theme theme)
    {
        DragState drag = Drag;
        if (!drag.Active || drag.External || drag.Payload < BoardPayload || drag.Payload >= BoardPayload + MaxCards)
            return;
        int card = (int)(drag.Payload - BoardPayload);
        int steps = _cardSteps[card].Length;
        int done = System.Numerics.BitOperations.PopCount((uint)_cardDone[card]);
        using (ui.DragPreview().Key(903).Begin())
        using (ui.Column().Key(1)
            .Size(drag.SourceSize.X, drag.SourceSize.Y).Padding(12).Gap(8)
            .Radius(12).Fill(theme.RaisedSurface).Lifted()
            .Morph(CardMorphBase + card)
            .Begin())
            CardFace(ui, card, theme, steps, done);
    }

    // A card opened: what it is, who has it, its checklist, and where it is.
    private void CardDialog(Ui<Command> ui, Theme theme)
    {
        int card = _openCard;
        int column = ColumnOf(card);
        using (ui.Dialog().Key(904).LabelledBy("gpu-cs.dialog.title")
            .Width(460)
            .OnDismiss(new Msg(Act.BoardClose))
            .Begin())
        {
            ColorF tag = TagColors[_cardTag[card]];
            ColorF tagFill = tag.WithAlpha(theme.IsDark ? 0.22f : 0.12f);
            using (ui.Row().Key(1).Gap(8).AlignItems(Align.Center).Begin())
            {
                ui.Text(TagNames[_cardTag[card]]).Key(1)
                    .Padding(7, 2)
                    .FontSize(Look.Caption).Bold().TextColor(theme.Readable(tag, tagFill, theme.RaisedSurface))
                    .Radius(6).Fill(tagFill);
                ui.Text($"in {ColumnNames[column]}").Key(2).FontSize(Look.Small).TextColor(theme.MutedText);
            }
            ui.DialogTitle(_cardTitle[card]);
            ui.Text(_cardAbout[card]).Key(3).Wrap().TextColor(theme.MutedText).LineHeight(1.4f);
            using (ui.Row().Key(4).Gap(10).AlignItems(Align.Center).Begin())
            {
                Face(ui, 1, _cardWho[card], 26, theme);
                ui.Text(People[_cardWho[card]]).Key(2).FontSize(Look.Small);
                ui.Spacer().Key(3);
                ui.Icon(Look.Clock).Key(4).Role(Role.Decoration).Size(15, 15).TextColor(theme.MutedText);
                ui.Text($"Due {DueText(_cardDue[card])}").Key(5).FontSize(Look.Small);
            }
            string[] steps = _cardSteps[card];
            using (ui.Column().Key(5).Role(Role.Group).Label("Checklist").Gap(2).Begin())
            {
                ui.Text("Checklist").Key(1).Padding(4, 4).FontSize(Look.Caption).Bold().TextColor(theme.MutedText);
                for (int step = 0; step < steps.Length; step++)
                {
                    bool stepDone = (_cardDone[card] & (1 << step)) != 0;
                    ui.Checkbox(stepDone, new Msg(Act.BoardStep, step), steps[step]).Key(step + 2);
                }
                if (steps.Length == 0)
                    ui.Text("No steps.").Key(20).Padding(4, 2).FontSize(Look.Small).TextColor(theme.MutedText);
            }
            using (ui.Segmented().Key(6).Label("Column").FillWidth().Begin())
            {
                for (int other = 0; other < 4; other++)
                {
                    bool refused = other != column && Refuses(other, card, _columnCount, _column);
                    ui.Segment(column == other, new Msg(Act.BoardMoveTo, other), ColumnNames[other]).Key(other + 1)
                        .Grow().Disabled(refused);
                }
            }
            using (ui.Row().Key(7).Gap(8).Begin())
            {
                ui.Button(new Msg(Act.BoardDelete), "Delete", ButtonKind.Destructive).Key(1);
                ui.Spacer().Key(2);
                ui.Button(new Msg(Act.BoardClose), "Done", ButtonKind.Primary).Key(3).Default().MinWidth(80);
            }
        }
    }

    private void UpdateBoard(Msg msg)
    {
        switch (msg.Action)
        {
            case Act.BoardSearch:
                break; // the columns filter as they render
            case Act.BoardTag:
                _tagFilter = msg.Id;
                break;
            case Act.BoardDrop:
                DropCard(msg.Id);
                break;
            case Act.BoardKey:
                CardKey(msg.Id);
                break;
            case Act.BoardOpen:
                _openCard = msg.Id;
                break;
            case Act.BoardClose:
                _openCard = -1;
                break;
            case Act.BoardStep when _openCard >= 0:
                _cardDone[_openCard] ^= 1 << msg.Id;
                break;
            case Act.BoardMoveTo when _openCard >= 0:
                if (msg.Id != ColumnOf(_openCard))
                    MoveCard(_openCard, msg.Id, _columnCount[msg.Id]);
                break;
            case Act.BoardDelete when _openCard >= 0:
                Remove(_openCard);
                _openCard = -1;
                break;
            case Act.BoardAdd when _cards < MaxCards:
                AddCard(msg.Id);
                break;
        }
    }

    // The dragged card dropped on column `to`, at the slot the gap showed.
    private void DropCard(int to)
    {
        DragState drag = Drag;
        if (drag.Payload < BoardPayload || drag.Payload >= BoardPayload + MaxCards)
            return;
        int card = (int)(drag.Payload - BoardPayload);
        if (Refuses(to, card, _columnCount, _column))
            return;
        int shown = ShownIn(to, card);
        int slot = Math.Clamp(drag.Slot, 0, shown);
        // Before the card shown at the slot, or after the last one shown.
        int before = slot < shown ? _shown[slot] : -1;
        Take(card);
        int at;
        if (before >= 0)
            at = Array.IndexOf(_column[to], before, 0, _columnCount[to]);
        else if (shown > 0)
            at = Array.IndexOf(_column[to], _shown[shown - 1], 0, _columnCount[to]) + 1;
        else
            at = _columnCount[to];
        Put(card, to, at);
    }

    // Alt and an arrow move the focused card to the next column or along its own; Delete removes it.
    private void CardKey(int card)
    {
        int column = ColumnOf(card);
        int at = Array.IndexOf(_column[column], card, 0, _columnCount[column]);
        // A card in another column is a new element there, so the focus follows it by its key.
        if (_cardKey.Is(Keys.Left, KeyModifiers.Alt) && column > 0)
        {
            MoveCard(card, column - 1, at);
            Focus(CardKeyBase + card);
        }
        else if (_cardKey.Is(Keys.Right, KeyModifiers.Alt) && column < 3)
        {
            MoveCard(card, column + 1, at);
            Focus(CardKeyBase + card);
        }
        else if (_cardKey.Is(Keys.Up, KeyModifiers.Alt) && at > 0)
        {
            Take(card);
            Put(card, column, at - 1);
        }
        else if (_cardKey.Is(Keys.Down, KeyModifiers.Alt) && at < _columnCount[column] - 1)
        {
            Take(card);
            Put(card, column, at + 1);
        }
        else if (_cardKey.Is(Keys.Delete))
        {
            Remove(card);
        }
        else
        {
            _cardKey.Handled = false;
        }
    }

    private void AddCard(int column)
    {
        // A new card takes the first free id.
        int id = 0;
        while (id < MaxCards && ColumnOf(id) >= 0)
            id++;
        if (id == MaxCards || Refuses(column, id, _columnCount, _column))
            return;
        _added++;
        _cardTitle[id] = _added == 1 ? "New card" : $"New card {_added}";
        _cardAbout[id] = "Added just now. Open it to see it, or drag it where it belongs.";
        _cardSteps[id] = [];
        _cardTag[id] = _tagFilter >= 0 ? _tagFilter : _added % 4;
        _cardWho[id] = _added % 4;
        _cardDue[id] = Today + 7;
        _cardDone[id] = 0;
        _cardDesc[id] = null;
        Put(id, column, 0);
        _cards++;
    }

    // Moves a card to column `to` at `at` (clamped), unless the column refuses it.
    private void MoveCard(int card, int to, int at)
    {
        if (Refuses(to, card, _columnCount, _column))
            return;
        Take(card);
        Put(card, to, Math.Min(at, _columnCount[to]));
    }

    private void Take(int card)
    {
        int column = ColumnOf(card);
        int at = Array.IndexOf(_column[column], card, 0, _columnCount[column]);
        Array.Copy(_column[column], at + 1, _column[column], at, _columnCount[column] - at - 1);
        _columnCount[column]--;
    }

    private void Put(int card, int column, int at)
    {
        Array.Copy(_column[column], at, _column[column], at + 1, _columnCount[column] - at);
        _column[column][at] = card;
        _columnCount[column]++;
        _movedCard = card;
    }

    private void Remove(int card)
    {
        Take(card);
        _cards--;
        if (_movedCard == card)
            _movedCard = -1;
    }
}
