// Fields: text, with checking as you type; passwords with a strength meter; numbers that add up; a date with its
// calendar and a colour with its picker; and choosing from lists: a dropdown, a combo box and a chip field.

using System.Globalization;
using GpuCs;
using GpuCs.Text;
using GpuCs.UI;

public sealed partial class FieldsPage : GalleryView
{
    internal static readonly string[] Labels =
        ["design", "bug", "docs", "motion", "speed", "text", "glass", "keyboard", "screen reader"];

    private static readonly SelectOption[] Plans =
    [
        new("Starter", "Free, for trying it out"),
        new("Team", "£8 a person, a month"),
        new("Business", "£15 a person, a month"),
        new("Enterprise", "Talk to us", Disabled: true),
    ];

    private readonly TextEditor _name = new("Ada Lovelace");
    private readonly TextEditor _email = new("ada@example");
    private readonly TextEditor _notes = new(
        "Fields grow with what is typed into them when they are multiline, and scroll once they reach their height.")
    {
        Multiline = true,
    };
    private readonly TextEditor _locked = new("Read only, for now");
    private readonly TextEditor _code = new(
        "// Coloured as you type, its lines numbered\nvar total = 0;\nforeach (int price in Prices(\"basket\"))\n{\n"
        + "    total += price * 2;\n}")
    {
        Multiline = true,
    };
    private readonly List<StyledRun> _codeRuns = [];
    private readonly List<TextMark> _codeMarks = [];
    private int _codeVersion = -1;
    private const string Undeclared = "Prices";
    private readonly TextEditor _password = new();
    private bool _revealed;
    private readonly NumberState _quantity = new(3, 1, 99);
    private readonly NumberState _price = new(12.5, 0, 1000, 0.5, decimals: 2);
    private readonly DateState _date = MakeDate();
    private readonly DateState _leaving = MakeDate(optional: true);
    private readonly ColorState _colour = new(ColorF.FromRgb(0x18B6F5));
    private readonly SelectState _plan = new(1);
    private readonly ComboState _city = new();
    private readonly List<string> _cityMatches = new(SampleData.Cities.Length);
    private readonly ChipState _labels = MakeLabels();
    private readonly List<string> _labelMatches = new(Labels.Length);

    public FieldsPage()
    {
        Match(SampleData.Cities, "", _cityMatches);
        Match(Labels, "", _labelMatches, _labels.Chips);
    }

    // The code's runs, a token a run named by its kind, and its marks, a wavy line under each use of a name it
    // doesn't declare, read again when the text changes.
    private void HighlightCode()
    {
        if (_code.TextVersion == _codeVersion)
        {
            return;
        }

        _codeVersion = _code.TextVersion;
        _codeRuns.Clear();
        _codeMarks.Clear();
        ReadOnlySpan<char> code = _code.Text;
        for (int at = 0; at < code.Length;)
        {
            (CodeToken kind, int length) = CodeTokenizer.Next(code, at, "csharp");
            if (kind != CodeToken.Plain)
            {
                _codeRuns.Add(new StyledRun(at, length, (int)kind));
            }

            if (code.Slice(at, length).SequenceEqual(Undeclared))
            {
                _codeMarks.Add(new TextMark(at, length, NoticeKind.Error));
            }

            at += length;
        }
    }

    // An optional date starts with none: a departure not yet known.
    private static DateState MakeDate(bool optional = false)
    {
        var today = new DateOnly(2026, 11, 15);
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        culture.DateTimeFormat.FirstDayOfWeek = DayOfWeek.Monday;
        DateOnly? first = optional ? null : today.AddDays(12);
        return new DateState(first, today, today.AddYears(1), culture) { Today = today };
    }

    private static ChipState MakeLabels()
    {
        var labels = new ChipState();
        labels.Chips.Add("design");
        labels.Chips.Add("motion");
        return labels;
    }

    protected override void Render()
    {
        Header(
            "COMPONENTS",
            "Fields",
            "Places to type and to pick. Every field edits with the keys you know, undoes and redoes, copies and " +
            "pastes, and takes input methods for other languages.");

        using (Grid().Gap(16).Columns(2))
        {
            using (Card(1, "Text", "A placeholder until something is typed; checked as you go."))
            using (Column().Gap(14))
            {
                FieldLabel(1, "Name");
                TextField(_name, "Your name", label: "Name").FillWidth();
                bool bad = !LooksLikeEmail(_email.Text);
                FieldLabel(3, "Email");
                TextField(_email, "you@example.com", label: "Email")
                    .FillWidth()
                    .Border(1, bad ? Colors.Error : Colors.FieldBorder).DescribedBy(5);
                string verdict = bad ? "That doesn't look like an email address yet." : "Looks good.";
                Text(verdict).Small().TextColor(bad ? Colors.Error : Colors.Success);
                FieldLabel(6, "Disabled");
                TextField(_locked, label: "Disabled").FillWidth().Disabled();
            }

            using (Card(2, "Several lines", "Enter starts a new line; the field scrolls when it is full."))
            {
                TextField(_notes, "Notes", label: "Notes").Height(118).FillWidth();
                Text($"{_notes.Text.Length} characters").Small().Muted();
            }
        }

        using (Card(6, "Code", "Its own colours for each kind of word, a number for each line, and a wavy line under "
            + "a name it doesn't know."))
        {
            HighlightCode();
            CodeColors syntax = CodeColors.For(Colors);
            Span<ColorF> kinds = stackalloc ColorF[(int)CodeToken.Constant + 1];
            for (int kind = 0; kind < kinds.Length; kind++)
            {
                kinds[kind] = syntax.Of((CodeToken)kind);
            }

            TextField(_code, label: "Code")
                .Height(150).FillWidth()
                .Font(FontId.Monospace)
                .TextColors(_codeRuns, kinds).TextMarks(_codeMarks).LineNumbers();
        }

        using (Grid().Gap(16).Columns(2))
        {
            using (Card(1, "Passwords", "Dots, not copied, and shown only when you ask."))
            {
                PasswordField(
                    _password, "At least 12 characters", _revealed, RevealCommand, label: "Password")
                    .FillWidth();
                // Four bars, as many lit as the score, red for weak, amber for fair and green past that.
                int score = Strength(_password.Text);
                ColorF lit = score switch
                {
                    <= 1 => Colors.Error,
                    2 => Colors.Warning,
                    _ => Colors.Success,
                };
                using (Row().Gap(6))
                {
                    for (int i = 0; i < 4; i++)
                    {
                        ColorF fill = i < score ? lit : Colors.Track;
                        Box(id: i + 1).Decorative().Height(6).Grow().Fill(fill).Radius(3);
                    }
                }

                Text(StrengthText[score]).Small().Muted();
            }

            using (Card(2, "Numbers", "Type, use Up and Down, or hold a stepper. Values stay in range."))
            {
                using (Row().Gap(16).ItemsEnd())
                {
                    using (Column().Gap(6))
                    {
                        FieldLabel(1, "Quantity");
                        NumberField(_quantity, label: "Quantity").Width(120);
                    }

                    using (Column().Gap(6))
                    {
                        FieldLabel(1, "Price, £");
                        NumberField(_price, label: "Price in pounds").Width(140);
                    }
                }

                using (Row().Gap(8).ItemsEnd())
                {
                    Text("Total").Small().Muted();
                    Text($"£{_quantity.Value * _price.Value:N2}").FontSize(Look.Heading + 4).Bold();
                }
            }
        }

        using (Grid().Gap(16).Columns(2))
        {
            using (Card(1, "Date", "Enter or Alt+Down opens the calendar; arrows move by day and week."))
            {
                DateField(_date, label: "Arrival").Width(200);
                int nights = _date.Value.DayNumber - (_date.Today ?? _date.Value).DayNumber;
                Text(_date.Culture, $"{_date.Value:dddd d MMMM}, in {nights} days.")
                    .Small().Muted();
                DateField(_leaving, label: "Departure, if known").Width(200);
            }

            using (Card(2, "Colour", "Drag in the square, or type a hex value."))
            using (Row().Gap(16).ItemsCenter())
            {
                ColorField(_colour, label: "Colour").Width(170);
                ColorF faded = _colour.Color.Mix(Colors.Background, 0.5f);
                Box().Decorative()
                    .Size(44)
                    .Radius(12).LinearGradient(_colour.Color, faded, 135).Border(1, Colors.Border);
            }
        }

        using (Card(
            5,
            "Choosing from a list",
            "A dropdown of fixed choices, a combo box that suggests as you type, and a chip field that collects " +
            "several."))
        using (Grid().Gap(20).Columns(3))
        {
            using (Column().Gap(6))
            {
                FieldLabel(1, "Plan");
                Select(_plan, Plans, label: "Plan").FillWidth();
                Text(Plans[_plan.Selected].Secondary ?? "").Small().Muted();
            }

            using (Column().Gap(6))
            {
                FieldLabel(1, "City");
                ComboBox(_city, _cityMatches, CityChangedCommand, "Start typing a city", label: "City")
                    .FillWidth();
                string city = _city.Value.Length == 0 ? "None picked yet." : _city.Value;
                Text(city).Small().Muted();
            }

            using (Column().Gap(6))
            {
                FieldLabel(1, "Labels");
                ChipField(_labels, _labelMatches, LabelsChangedCommand, "Add a label", label: "Labels")
                    .FillWidth();
                Text($"{_labels.Chips.Count} labels").Small().Muted();
            }
        }
    }

    private void FieldLabel(int key, string text) =>
        Text(text, id: key).Decorative().Small().Bold().Muted();

    // Something before an @, and a dot in what follows it that isn't the last character.
    private static bool LooksLikeEmail(ReadOnlySpan<char> text)
    {
        int at = text.IndexOf('@');
        return at > 0 && text[(at + 1)..].IndexOf('.') > 0 && text[^1] != '.';
    }

    private static readonly string[] StrengthText =
        ["Type a password.", "Weak: make it longer.", "Fair: add numbers or symbols.", "Good.", "Strong."];

    // 0 for nothing typed, then by length and how many kinds of character it mixes: 1 weak to 4 strong.
    private static int Strength(ReadOnlySpan<char> password)
    {
        if (password.Length == 0)
        {
            return 0;
        }

        bool upper = false;
        bool lower = false;
        bool digit = false;
        bool other = false;
        foreach (char character in password)
        {
            if (char.IsUpper(character))
            {
                upper = true;
            }
            else if (char.IsLower(character))
            {
                lower = true;
            }
            else if (char.IsDigit(character))
            {
                digit = true;
            }
            else
            {
                other = true;
            }
        }

        int kinds = (upper ? 1 : 0) + (lower ? 1 : 0) + (digit ? 1 : 0) + (other ? 1 : 0);
        if (password.Length < 8)
        {
            return 1;
        }

        if (password.Length < 12 || kinds < 2)
        {
            return 2;
        }

        return kinds >= 3 && password.Length >= 14 ? 4 : 3;
    }

    // Suggestions for what is typed: the app's own list, filtered into a list kept from render to render.
    internal static void Match(string[] all, ReadOnlySpan<char> text, List<string> into, List<string>? except = null)
    {
        into.Clear();
        text = text.Trim();
        foreach (string item in all)
        {
            bool starts = item.AsSpan().StartsWith(text, StringComparison.OrdinalIgnoreCase);
            if (starts && (except == null || !except.Contains(item)))
            {
                into.Add(item);
            }
        }
    }

    [Command]
    private void Reveal() => _revealed = !_revealed;

    // What is typed in the combo box or the chip field picks the suggestions under it.
    [Command]
    private void CityChanged()
    {
        if (_city.Event == ComboEvent.Edited)
        {
            Match(SampleData.Cities, _city.Editor.Text, _cityMatches);
        }
    }

    [Command]
    private void LabelsChanged()
    {
        if (_labels.Event is ComboEvent.Edited or ComboEvent.ChipAdded or ComboEvent.ChipRemoved)
        {
            Match(Labels, _labels.Editor.Text, _labelMatches, _labels.Chips);
        }
    }
}
