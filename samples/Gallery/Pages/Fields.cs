// Fields: text, with checking as you type; passwords with a strength meter; numbers that add up; a date with its
// calendar and a colour with its picker; and choosing from lists: a dropdown, a combo box and a chip field.

using System.Globalization;
using GpuCs;
using GpuCs.Text;
using GpuCs.UI;
using static Parts;

public sealed partial class FieldsPage
{
    internal static readonly string[] Cities =
    [
        "Amsterdam", "Athens", "Barcelona", "Berlin", "Bristol", "Brussels", "Budapest", "Copenhagen", "Dublin",
        "Edinburgh", "Florence", "Geneva", "Hamburg", "Helsinki", "Krakow", "Lisbon", "London", "Lyon", "Madrid",
        "Manchester", "Milan", "Munich", "Naples", "Oslo", "Paris", "Porto", "Prague", "Reykjavik", "Riga", "Rome",
        "Seville", "Stockholm", "Tallinn", "Valencia", "Venice", "Vienna", "Vilnius", "Warsaw", "Zurich",
    ];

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
    private readonly TextEditor _password = new();
    private bool _revealed;
    private readonly NumberState _quantity = new(3, 1, 99);
    private readonly NumberState _price = new(12.5, 0, 1000, 0.5, decimals: 2);
    private readonly DateState _date = MakeDate();
    private readonly ColorState _colour = new(ColorF.FromRgb(0x18B6F5));
    private readonly SelectState _plan = new(1);
    private readonly ComboState _city = new();
    private readonly List<string> _cityMatches = new(Cities.Length);
    private readonly ChipState _labels = MakeLabels();
    private readonly List<string> _labelMatches = new(Labels.Length);

    public FieldsPage()
    {
        Match(Cities, "", _cityMatches);
        Match(Labels, "", _labelMatches, _labels.Chips);
    }

    private static DateState MakeDate()
    {
        var today = new DateOnly(2026, 11, 15);
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        culture.DateTimeFormat.FirstDayOfWeek = DayOfWeek.Monday;
        return new DateState(today.AddDays(12), today, today.AddYears(1), culture) { Today = today };
    }

    private static ChipState MakeLabels()
    {
        var labels = new ChipState();
        labels.Chips.Add("design");
        labels.Chips.Add("motion");
        return labels;
    }

    public void Render(Ui<Command> ui)
    {
        Theme theme = ui.Theme;
        Header(
            ui,
            "COMPONENTS",
            "Fields",
            "Places to type and to pick. Every field edits with the keys you know, undoes and redoes, copies and " +
            "pastes, and takes input methods for other languages.");

        using (ui.Grid(key: 2, gap: 16, columns: 2))
        {
            using (Card(ui, 1, "Text", "A placeholder until something is typed; checked as you go."))
            using (ui.Column(key: 1, gap: 14))
            {
                FieldLabel(ui, 1, "Name");
                ui.TextField(_name, "Your name", key: 2, fillWidth: true, label: "Name");
                bool bad = !LooksLikeEmail(_email.Text);
                FieldLabel(ui, 3, "Email");
                ui.TextField(
                    _email,
                    "you@example.com",
                    key: 4,
                    label: "Email",
                    fillWidth: true,
                    border: (1, bad ? theme.Error : theme.FieldBorder)).DescribedBy(5);
                string verdict = bad ? "That doesn't look like an email address yet." : "Looks good.";
                ui.Text(verdict, key: 5, fontSize: Look.Small, textColor: bad ? theme.Error : theme.Success);
                FieldLabel(ui, 6, "Disabled");
                ui.TextField(_locked, key: 7, fillWidth: true, label: "Disabled", disabled: true);
            }

            using (Card(ui, 2, "Several lines", "Enter starts a new line; the field scrolls when it is full."))
            {
                ui.TextField(
                    _notes,
                    "Notes",
                    key: 1,
                    label: "Notes",
                    fillWidth: true,
                    height: 118);
                ui.Text($"{_notes.Text.Length} characters", key: 2, fontSize: Look.Small, textColor: theme.MutedText);
            }
        }

        using (ui.Grid(key: 3, gap: 16, columns: 2))
        {
            using (Card(ui, 1, "Passwords", "Dots, not copied, and shown only when you ask."))
            {
                ui.PasswordField(
                    _password,
                    "At least 12 characters",
                    _revealed,
                    RevealCommand,
                    key: 1,
                    label: "Password",
                    fillWidth: true);
                // Four bars, as many lit as the score, red for weak, amber for fair and green past that.
                int score = Strength(_password.Text);
                ColorF lit = score switch
                {
                    <= 1 => theme.Error,
                    2 => theme.Warning,
                    _ => theme.Success,
                };
                using (ui.Row(key: 2, gap: 6))
                {
                    for (int i = 0; i < 4; i++)
                    {
                        ColorF fill = i < score ? lit : theme.Track;
                        ui.Box(key: i + 1, role: Role.Decoration, grow: true, height: 6, radius: 3, fill: fill);
                    }
                }
                ui.Text(StrengthText[score], key: 3, fontSize: Look.Small, textColor: theme.MutedText);
            }

            using (Card(ui, 2, "Numbers", "Type, use Up and Down, or hold a stepper. Values stay in range."))
            {
                using (ui.Row(key: 1, gap: 16, alignItems: Align.End))
                {
                    using (ui.Column(key: 1, gap: 6))
                    {
                        FieldLabel(ui, 1, "Quantity");
                        ui.NumberField(_quantity, key: 2, width: 120, label: "Quantity");
                    }
                    using (ui.Column(key: 2, gap: 6))
                    {
                        FieldLabel(ui, 1, "Price, £");
                        ui.NumberField(_price, key: 2, width: 140, label: "Price in pounds");
                    }
                }
                using (ui.Row(key: 2, gap: 8, alignItems: Align.End))
                {
                    ui.Text("Total", key: 1, fontSize: Look.Small, textColor: theme.MutedText);
                    ui.Text($"£{_quantity.Value * _price.Value:N2}", key: 2, fontSize: Look.Heading + 4, bold: true);
                }
            }
        }

        using (ui.Grid(key: 4, gap: 16, columns: 2))
        {
            using (Card(ui, 1, "Date", "Enter or Alt+Down opens the calendar; arrows move by day and week."))
            {
                ui.DateField(_date, key: 1, width: 200, label: "Arrival");
                int nights = _date.Value.DayNumber - (_date.Today ?? _date.Value).DayNumber;
                ui.Text(
                    _date.Culture,
                    $"{_date.Value:dddd d MMMM}, in {nights} days.",
                    key: 2,
                    fontSize: Look.Small,
                    textColor: theme.MutedText);
            }

            using (Card(ui, 2, "Colour", "Drag in the square, or type a hex value."))
            using (ui.Row(key: 1, gap: 16, alignItems: Align.Center))
            {
                ui.ColorField(_colour, key: 1, width: 170, label: "Colour");
                ColorF faded = _colour.Color.Mix(theme.Background, 0.5f);
                ui.Box(
                    key: 2,
                    role: Role.Decoration,
                    size: 44,
                    radius: 12).LinearGradient(_colour.Color, faded, 135).Border(1, theme.Border);
            }
        }

        using (Card(
            ui,
            5,
            "Choosing from a list",
            "A dropdown of fixed choices, a combo box that suggests as you type, and a chip field that collects " +
            "several."))
        using (ui.Grid(key: 1, gap: 20, columns: 3))
        {
            using (ui.Column(key: 1, gap: 6))
            {
                FieldLabel(ui, 1, "Plan");
                ui.Select(_plan, Plans, key: 2, fillWidth: true, label: "Plan");
                ui.Text(
                    Plans[_plan.Selected].Secondary ?? "",
                    key: 3,
                    fontSize: Look.Small,
                    textColor: theme.MutedText);
            }
            using (ui.Column(key: 2, gap: 6))
            {
                FieldLabel(ui, 1, "City");
                ui.ComboBox(
                    _city,
                    _cityMatches,
                    CityChangedCommand,
                    "Start typing a city",
                    key: 2,
                    label: "City",
                    fillWidth: true);
                string city = _city.Value.Length == 0 ? "None picked yet." : _city.Value;
                ui.Text(city, key: 3, fontSize: Look.Small, textColor: theme.MutedText);
            }
            using (ui.Column(key: 3, gap: 6))
            {
                FieldLabel(ui, 1, "Labels");
                ui.ChipField(
                    _labels,
                    _labelMatches,
                    LabelsChangedCommand,
                    "Add a label",
                    key: 2,
                    label: "Labels",
                    fillWidth: true);
                ui.Text($"{_labels.Chips.Count} labels", key: 3, fontSize: Look.Small, textColor: theme.MutedText);
            }
        }
    }

    private static void FieldLabel(Ui<Command> ui, int key, string text) =>
        ui.Text(text, key: key, role: Role.Decoration, fontSize: Look.Small, bold: true, textColor: ui.Theme.MutedText);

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
            return 0;
        bool upper = false;
        bool lower = false;
        bool digit = false;
        bool other = false;
        foreach (char character in password)
        {
            if (char.IsUpper(character))
                upper = true;
            else if (char.IsLower(character))
                lower = true;
            else if (char.IsDigit(character))
                digit = true;
            else
                other = true;
        }
        int kinds = (upper ? 1 : 0) + (lower ? 1 : 0) + (digit ? 1 : 0) + (other ? 1 : 0);
        if (password.Length < 8)
            return 1;
        if (password.Length < 12 || kinds < 2)
            return 2;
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
                into.Add(item);
        }
    }

    [Command]
    private void Reveal() => _revealed = !_revealed;

    // What is typed in the combo box or the chip field picks the suggestions under it.
    [Command]
    private void CityChanged()
    {
        if (_city.Event == ComboEvent.Edited)
            Match(Cities, _city.Editor.Text, _cityMatches);
    }

    [Command]
    private void LabelsChanged()
    {
        if (_labels.Event is ComboEvent.Edited or ComboEvent.ChipAdded or ComboEvent.ChipRemoved)
            Match(Labels, _labels.Editor.Text, _labelMatches, _labels.Chips);
    }
}

// Until every page is a class of its own, the shell reaches this one through these.
public sealed partial class GalleryApp
{
    private readonly FieldsPage _fieldsPage = new();

    private void ShowFields(Ui<Command> ui) => _fieldsPage.Render(ui);

    private static void UpdateFields(Msg msg)
    {
    }

    // GalleryApp's constructor still fills the suggestions FieldsPage now fills in its own; these take them until
    // those two lines go.
    private static string[] Cities => FieldsPage.Cities;
    private static string[] Labels => FieldsPage.Labels;
    private readonly List<string> _cityMatches = [];
    private readonly List<string> _labelMatches = [];
    private readonly ChipState _labels = new();

    private static void Match(string[] all, ReadOnlySpan<char> text, List<string> into, List<string>? except = null) =>
        FieldsPage.Match(all, text, into, except);
}
