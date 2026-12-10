// Board: a project board. Cards drag between four columns and within one, and the cards below part on springs
// to open a gap where the card will land. Doing takes three at most and refuses a fourth. A search and the tags
// filter the cards; a card opens into a dialog with its checklist; the keyboard moves the focused card.

using GpuCs;
using GpuCs.Imaging;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.UI;

public sealed partial class BoardPage(GalleryApp app) : GalleryView
{
    // A card is 400 + its id as a drag payload.
    private const int CardPayload = 400;
    private const int MaxCards = 24;
    private const int DoingLimit = 3;
    private const int ToDoColumn = 1;
    private const int DoingColumn = 2;
    private const int DoneColumn = 3;
    private const float CardHeight = 104;
    private const float CardGap = 8;
    private const float ListPadding = 8;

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
    private readonly TextEditor _search = new();
    private readonly GalleryApp _app = app;

    // The drag in progress, if any: the window's, which a drop's command reads too, outside Render, where the
    // page's own Drag (the render's) isn't there.
    private new DragState Drag => _app.Drag;

    private void Seed()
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

    protected override void Render()
    {
        if (_cards == 0)
        {
            Seed();
        }

        Header(
            "SHOWCASE",
            "Board",
            "A project board on gpu-cs. Drag a card to another column or another place in its own, and the cards "
            + "part to make room. Doing takes three at a time. Search, filter by tag, open a card for its "
            + "checklist, or move the focused card with Alt and the arrows.");
        Toolbar(2);
        int dragged = DraggedCard();
        using (Row().FillWidth().Gap(12).ItemsStretch())
        {
            for (int column = 0; column < 4; column++)
            {
                CardColumn(column, dragged);
            }
        }

        CardPreview();
        if (_openCard >= 0)
        {
            CardDialog();
        }
    }

    // The card being dragged within the window, or -1 when no card is.
    private int DraggedCard()
    {
        DragState drag = Drag;
        bool isCard = drag.Active && !drag.External
            && drag.Payload >= CardPayload && drag.Payload < CardPayload + MaxCards;
        return isCard ? (int)(drag.Payload - CardPayload) : -1;
    }

    // The search, the tags, and how far along the board is.
    private void Toolbar(int key)
    {
        using (Row(id: key).FillWidth().Gap(14).ItemsCenter().WrapItems())
        {
            using (Row()
                .Width(250).Height(36).MinWidth(160).Shrink(true).PadX(10).Gap(8).ItemsCenter()
                .Fill(Colors.Field).Radius(Look.ControlRadius).Border(1, Colors.FieldBorder).RingsFocus())
            {
                Icon(Look.Search).Decorative().Size(16).Muted();
                TextField(_search, "Search cards", id: "board-search", label: "Search cards")
                    .Grow().PadX(0).PadY(6)
                    .Fill(ColorF.Transparent).Border(0, ColorF.Transparent);
            }

            using (Segmented(label: "Tag"))
            {
                Segment("All", _tagFilter < 0, FilterByTagCommand(-1));
                for (int tag = 0; tag < TagNames.Length; tag++)
                {
                    Segment(TagNames[tag], _tagFilter == tag, FilterByTagCommand(tag), id: tag + 2);
                }
            }

            Spacer();
            int done = _columnCount[DoneColumn];
            using (Column().Width(180).Gap(6))
            {
                Text($"{done} of {_cards} done").Small().Muted();
                Progress(_cards == 0 ? 0 : (float)done / _cards, label: "Cards done").FillWidth();
            }

            // Who is on the board: 30 px faces, each 24 px along, so they overlap.
            using (Column().Decorative().Width(30 + (24 * (People.Length - 1))).Height(30))
            {
                for (int person = 0; person < People.Length; person++)
                {
                    Face(person + 1, person, 30).Absolute(24 * person, 0).Border(2, Colors.Surface);
                }
            }
        }
    }

    private Element Face(int key, int who, float size)
    {
        using (Container face = Column(id: key)
            .Size(size).Center()
            .Fill(PeopleColors[who].ReadableOn(ColorF.White)).Radius(size / 2)
            .Tooltip(People[who]))
        {
            Text(Initials[who]).Decorative().FontSize(size * 0.34f).Bold().TextColor(ColorF.White);
            return face;
        }
    }

    private bool Passes(int card)
    {
        if (_tagFilter >= 0 && _cardTag[card] != _tagFilter)
        {
            return false;
        }

        ReadOnlySpan<char> query = _search.Text.Trim();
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
            {
                _shown[count++] = card;
            }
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
            {
                return column;
            }
        }

        return -1;
    }

    private void CardColumn(int column, int dragged)
    {
        bool refuses = dragged >= 0 && Refuses(column, dragged, _columnCount, _column);
        Command drop = DropCardCommand(column);
        bool over = dragged >= 0 && !refuses && IsDragOver(drop);
        int shown = ShownIn(column, dragged);
        // The gap: where the card would land while it's over this column, or where it came from while it's over
        // none.
        int gap = -1;
        if (over)
        {
            gap = Math.Clamp(Drag.Slot, 0, shown);
        }
        else if (dragged >= 0 && ColumnOf(dragged) == column && !AnyColumnOver(dragged))
        {
            gap = 0;
            for (int i = 0; i < _columnCount[column] && _column[column][i] != dragged; i++)
            {
                if (Passes(_column[column][i]))
                {
                    gap++;
                }
            }
        }

        ColorF dot = column switch
        {
            0 => Colors.MutedText,
            1 => Colors.Accent,
            2 => Colors.Warning,
            _ => Colors.Success,
        };
        ColorF fill = over ? Colors.Accent.WithAlpha(Colors.IsDark ? 0.10f : 0.06f) : StageFill();
        ColorF border;
        if (refuses)
        {
            border = Colors.Error.WithAlpha(0.6f);
        }
        else if (over)
        {
            border = Colors.Accent.WithAlpha(0.5f);
        }
        else
        {
            border = Colors.Border;
        }

        using (Column(id: column + 1, role: Role.Group, label: ColumnNames[column])
            .Share().Pad(8).PadTop(12).Gap(10)
            .Fill(fill).Radius(Look.CardRadius).Border(1, border))
        {
            ColumnHeader(column, refuses, dot);
            if (refuses)
            {
                Text("Doing is full. Finish something first.")
                    .PadX(6)
                    .Caption().TextColor(Colors.Error);
            }

            // The list is the drop target.
            using (Column()
                .MinHeight(CardHeight * 2).FillWidth().Grow().Pad(ListPadding).Gap(CardGap).OnDrop(drop))
            {
                // The cards, with the gap before the card at its slot, or after the last.
                int next = 0;
                for (int slot = 0; slot <= shown; slot++)
                {
                    if (slot == gap)
                    {
                        DropGap(id: 99).Radius(12);
                    }

                    if (next < shown)
                    {
                        CardButton(_shown[next++], column);
                    }
                }

                if (shown == 0 && gap < 0)
                {
                    string empty = _columnCount[column] == 0 ? "Nothing here yet." : "No card matches.";
                    Text(empty).PadX(8).PadY(10).Small().Muted();
                }
            }
        }
    }

    // A column's name, its count of cards, and its button to add one.
    private void ColumnHeader(int column, bool refuses, ColorF dot)
    {
        using (Row().Height(30).PadX(6).Gap(8).ItemsCenter())
        {
            Box().Decorative().Size(8).Fill(dot).Radius(4);
            Text(ColumnNames[column]).FontSize(Look.Small + 1).Bold();
            ColorF countFill = Colors.IsDark ? new ColorF(1, 1, 1, 0.06f) : new ColorF(0, 0, 0, 0.05f);
            ColorF countText = refuses ? Colors.Error : Colors.MutedText;
            if (column == DoingColumn)
            {
                Text($"{_columnCount[column]}/{DoingLimit}")
                    .PadX(7).PadY(1)
                    .Fill(countFill).Radius(9).Caption().TextColor(countText);
            }
            else
            {
                Text($"{_columnCount[column]}")
                    .PadX(7).PadY(1)
                    .Fill(countFill).Radius(9).Caption().TextColor(countText);
            }

            Spacer();
            bool doingFull = column == DoingColumn && _columnCount[column] >= DoingLimit;
            bool cannotAdd = doingFull || _cards >= MaxCards;
            using (Column(role: Role.Button, label: AddLabels[column])
                .Size(28).Center()
                .HoverFill(Colors.Hover).PressedFill(Colors.Pressed).Radius(8)
                .Tooltip("Add a card").OnClick(AddCardCommand(column)).Disabled(cannotAdd))
            {
                Icon(Look.Plus).Decorative().Size(16).Muted();
            }
        }
    }

    private bool AnyColumnOver(int dragged)
    {
        for (int column = 0; column < 4; column++)
        {
            if (!Refuses(column, dragged, _columnCount, _column) && IsDragOver(DropCardCommand(column)))
            {
                return true;
            }
        }

        return false;
    }

    private void CardButton(int card, int column)
    {
        int steps = _cardSteps[card].Length;
        int done = System.Numerics.BitOperations.PopCount((uint)_cardDone[card]);
        ColorF border = _movedCard == card ? Colors.Accent.WithAlpha(0.6f) : Colors.Border;
        var shadow = new ColorF(0, 0, 0, Colors.IsDark ? 0.3f : 0.06f);
        using (Column(id: CardKeyBase + card, role: Role.Button, label: _cardTitle[card])
            .Height(CardHeight).FillWidth().Pad(12).Gap(8)
            .Fill(Colors.RaisedSurface).Radius(12).Border(1, border).Shadow(0, 1, 3, shadow)
            .Morph(CardMorphBase + card)
            .OnClick(OpenCardCommand(card)).Cursor(PointerCursor.Grab)
            .Description(CardDescription(card, column, done, steps))
            .Draggable(CardPayload + card)
            .OnKey(Keys.Left, KeyModifiers.Alt, MoveCardLeftCommand(card))
            .OnKey(Keys.Right, KeyModifiers.Alt, MoveCardRightCommand(card))
            .OnKey(Keys.Up, KeyModifiers.Alt, MoveCardUpCommand(card))
            .OnKey(Keys.Down, KeyModifiers.Alt, MoveCardDownCommand(card))
            .OnKey(Keys.Delete, DeleteCardCommand(card))
            .Focusable())
        {
            CardFace(card, steps, done);
        }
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
    private void CardFace(int card, int steps, int done)
    {
        ColorF tag = TagColors[_cardTag[card]];
        ColorF tagFill = tag.WithAlpha(Colors.IsDark ? 0.22f : 0.12f);
        Text(TagNames[_cardTag[card]]).Decorative()
            .PadX(7).PadY(2).SelfStart()
            .Fill(tagFill).Radius(6).FontSize(Look.Caption - 0.5f).Bold()
            .TextColor(Colors.Readable(tag, tagFill, Colors.RaisedSurface));
        Text(_cardTitle[card]).Decorative().Body().Bold().Ellipsis();
        using (Row().Decorative().Gap(10).ItemsCenter())
        {
            Face(1, _cardWho[card], 22);
            Spacer();
            int due = _cardDue[card];
            bool late = due < Today && done < steps;
            ColorF dueColour = late ? Colors.Error : Colors.MutedText;
            Icon(Look.Clock).Size(14).TextColor(dueColour);
            // Each $"..." on its own: under a ?: it would be a string made every frame.
            Element dueText = due > 30 ? Text($"Dec {due - 30}") : Text($"Nov {due}");
            dueText.Caption().TextColor(dueColour);
            ColorF stepColour = steps > 0 && done == steps ? Colors.Success : Colors.MutedText;
            Icon(Look.Steps).Size(14).TextColor(stepColour);
            Text($"{done}/{steps}").Caption().TextColor(stepColour);
        }
    }

    // The card under the pointer: lifted, a little larger, on a soft shadow. No tilt: it makes the edges and text
    // jagged.
    private void CardPreview()
    {
        DragState drag = Drag;
        if (!drag.Active || drag.External || drag.Payload < CardPayload || drag.Payload >= CardPayload + MaxCards)
        {
            return;
        }

        int card = (int)(drag.Payload - CardPayload);
        int steps = _cardSteps[card].Length;
        int done = System.Numerics.BitOperations.PopCount((uint)_cardDone[card]);
        using (DragPreview())
        using (Column()
            .Width(drag.SourceSize.X).Height(drag.SourceSize.Y).Pad(12).Gap(8)
            .Fill(Colors.RaisedSurface).Radius(12).Lifted().Morph(CardMorphBase + card))
        {
            CardFace(card, steps, done);
        }
    }

    // A card opened: what it is, who has it, its checklist, and where it is.
    private void CardDialog()
    {
        int card = _openCard;
        int column = ColumnOf(card);
        using (Dialog().Width(460).OnDismiss(CloseCardCommand).LabelledBy("gpu-cs.dialog.title"))
        {
            ColorF tag = TagColors[_cardTag[card]];
            ColorF tagFill = tag.WithAlpha(Colors.IsDark ? 0.22f : 0.12f);
            using (Row().Gap(8).ItemsCenter())
            {
                Text(TagNames[_cardTag[card]])
                    .PadX(7).PadY(2)
                    .Fill(tagFill).Radius(6).Caption().Bold()
                    .TextColor(Colors.Readable(tag, tagFill, Colors.RaisedSurface));
                Text($"in {ColumnNames[column]}").Small().Muted();
            }

            DialogTitle(_cardTitle[card]);
            Text(_cardAbout[card]).Muted().Wrap().LineHeight(1.4f);
            using (Row().Gap(10).ItemsCenter())
            {
                Face(1, _cardWho[card], 26);
                Text(People[_cardWho[card]]).Small();
                Spacer();
                Icon(Look.Clock).Decorative().Size(15).Muted();
                Text($"Due {DueText(_cardDue[card])}").Small();
            }

            string[] steps = _cardSteps[card];
            using (Column(role: Role.Group, label: "Checklist").Gap(2))
            {
                Text("Checklist").Pad(4).Caption().Bold().Muted();
                for (int step = 0; step < steps.Length; step++)
                {
                    bool stepDone = (_cardDone[card] & (1 << step)) != 0;
                    Checkbox(steps[step], stepDone, ToggleStepCommand(step), id: step + 2);
                }

                if (steps.Length == 0)
                {
                    Text("No steps.").PadX(4).PadY(2).Small().Muted();
                }
            }

            using (Segmented(label: "Column").FillWidth())
            {
                for (int other = 0; other < 4; other++)
                {
                    bool refused = other != column && Refuses(other, card, _columnCount, _column);
                    Segment(ColumnNames[other], column == other, MoveOpenCardCommand(other), id: other + 1)
                        .Grow()
                        .Disabled(refused);
                }
            }

            using (Row().Gap(8))
            {
                Button("Delete", DeleteOpenCardCommand, ButtonKind.Destructive);
                Spacer();
                Button("Done", CloseCardCommand, ButtonKind.Primary).MinWidth(80).Default();
            }
        }
    }

    // -1 shows every tag.
    [Command]
    private void FilterByTag(int tag) => _tagFilter = tag;

    [Command]
    private void OpenCard(int card) => _openCard = card;

    [Command]
    private void CloseCard() => _openCard = -1;

    // A step of the open card's checklist, done or not.
    [Command]
    private void ToggleStep(int step)
    {
        if (_openCard >= 0)
        {
            _cardDone[_openCard] ^= 1 << step;
        }
    }

    [Command]
    private void MoveOpenCard(int column)
    {
        if (_openCard >= 0 && column != ColumnOf(_openCard))
        {
            MoveCard(_openCard, column, _columnCount[column]);
        }
    }

    [Command]
    private void DeleteOpenCard()
    {
        if (_openCard < 0)
        {
            return;
        }

        Remove(_openCard);
        _openCard = -1;
    }

    // The dragged card dropped on column `to`, at the slot the gap showed.
    [Command]
    private void DropCard(int to)
    {
        DragState drag = Drag;
        if (drag.Payload < CardPayload || drag.Payload >= CardPayload + MaxCards)
        {
            return;
        }

        int card = (int)(drag.Payload - CardPayload);
        if (Refuses(to, card, _columnCount, _column))
        {
            return;
        }

        int shown = ShownIn(to, card);
        int slot = Math.Clamp(drag.Slot, 0, shown);
        // Before the card shown at the slot, or after the last one shown.
        int before = slot < shown ? _shown[slot] : -1;
        Take(card);
        int at;
        if (before >= 0)
        {
            at = Array.IndexOf(_column[to], before, 0, _columnCount[to]);
        }
        else if (shown > 0)
        {
            at = Array.IndexOf(_column[to], _shown[shown - 1], 0, _columnCount[to]) + 1;
        }
        else
        {
            at = _columnCount[to];
        }

        Put(card, to, at);
    }

    // Alt and an arrow move the focused card to the next column or along its own, and at an edge do nothing; Delete
    // removes it. A card in another column is a new element there, so the focus follows it by its key.
    [Command]
    private void MoveCardLeft(int card)
    {
        int column = ColumnOf(card);
        if (column > 0)
        {
            MoveCard(card, column - 1, PlaceOf(card, column));
            Focus(CardKeyBase + card);
        }
    }

    [Command]
    private void MoveCardRight(int card)
    {
        int column = ColumnOf(card);
        if (column < 3)
        {
            MoveCard(card, column + 1, PlaceOf(card, column));
            Focus(CardKeyBase + card);
        }
    }

    [Command]
    private void MoveCardUp(int card)
    {
        int column = ColumnOf(card);
        int at = PlaceOf(card, column);
        if (at > 0)
        {
            Take(card);
            Put(card, column, at - 1);
        }
    }

    [Command]
    private void MoveCardDown(int card)
    {
        int column = ColumnOf(card);
        int at = PlaceOf(card, column);
        if (at < _columnCount[column] - 1)
        {
            Take(card);
            Put(card, column, at + 1);
        }
    }

    [Command]
    private void DeleteCard(int card) => Remove(card);

    private int PlaceOf(int card, int column) => Array.IndexOf(_column[column], card, 0, _columnCount[column]);

    [Command]
    private void AddCard(int column)
    {
        if (_cards >= MaxCards)
        {
            return;
        }

        // A new card takes the first free id.
        int id = 0;
        while (id < MaxCards && ColumnOf(id) >= 0)
        {
            id++;
        }

        if (id == MaxCards || Refuses(column, id, _columnCount, _column))
        {
            return;
        }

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
        {
            return;
        }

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
        {
            _movedCard = -1;
        }
    }
}
