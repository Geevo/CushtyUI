// Fields: text, with checking as you type; passwords with a strength meter; numbers that add up; a date with its
// calendar and a colour with its picker; and choosing from lists: a dropdown, a combo box and a chip field.

using System.Globalization;
using GpuCs;
using GpuCs.Text;
using GpuCs.UI;

public sealed partial class GalleryApp
{
    private static readonly string[] Cities =
    [
        "Amsterdam", "Athens", "Barcelona", "Berlin", "Bristol", "Brussels", "Budapest", "Copenhagen", "Dublin",
        "Edinburgh", "Florence", "Geneva", "Hamburg", "Helsinki", "Krakow", "Lisbon", "London", "Lyon", "Madrid",
        "Manchester", "Milan", "Munich", "Naples", "Oslo", "Paris", "Porto", "Prague", "Reykjavik", "Riga", "Rome",
        "Seville", "Stockholm", "Tallinn", "Valencia", "Venice", "Vienna", "Vilnius", "Warsaw", "Zurich",
    ];

    private static readonly string[] Labels =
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

    private void FieldsPage(Ui<Command> ui)
    {
        Theme theme = ui.Theme;
        Header(
            ui,
            "COMPONENTS",
            "Fields",
            "Places to type and to pick. Every field edits with the keys you know, undoes and redoes, copies and " +
            "pastes, and takes input methods for other languages.");

        using (ui.Grid().Key(2).Columns(2).Gap(16).Begin())
        {
            using (Card(ui, 1, "Text", "A placeholder until something is typed; checked as you go."))
            using (ui.Column().Key(1).Gap(14).Begin())
            {
                FieldLabel(ui, 1, "Name");
                ui.TextField(_name, "Your name").Key(2).FillWidth().Label("Name");
                bool bad = !LooksLikeEmail(_email.Text);
                FieldLabel(ui, 3, "Email");
                ui.TextField(_email, "you@example.com").Key(4).Label("Email").DescribedBy(5)
                    .FillWidth()
                    .Border(1, bad ? theme.Error : theme.FieldBorder)
                    .OnChange(new Msg(Act.Field));
                string verdict = bad ? "That doesn't look like an email address yet." : "Looks good.";
                ui.Text(verdict).Key(5).FontSize(Look.Small).TextColor(bad ? theme.Error : theme.Success);
                FieldLabel(ui, 6, "Disabled");
                ui.TextField(_locked).Key(7).FillWidth().Label("Disabled").Disabled();
            }

            using (Card(ui, 2, "Several lines", "Enter starts a new line; the field scrolls when it is full."))
            {
                ui.TextField(_notes, "Notes").Key(1).Label("Notes")
                    .FillWidth().Height(118)
                    .OnChange(new Msg(Act.Field));
                ui.Text($"{_notes.Text.Length} characters").Key(2).FontSize(Look.Small).TextColor(theme.MutedText);
            }
        }

        using (ui.Grid().Key(3).Columns(2).Gap(16).Begin())
        {
            using (Card(ui, 1, "Passwords", "Dots, not copied, and shown only when you ask."))
            {
                ui.PasswordField(_password, "At least 12 characters", _revealed, new Msg(Act.Reveal)).Key(1)
                    .Label("Password")
                    .FillWidth()
                    .OnChange(new Msg(Act.Field));
                // Four bars, as many lit as the score, red for weak, amber for fair and green past that.
                int score = Strength(_password.Text);
                ColorF lit = score switch
                {
                    <= 1 => theme.Error,
                    2 => theme.Warning,
                    _ => theme.Success,
                };
                using (ui.Row().Key(2).Gap(6).Begin())
                {
                    for (int i = 0; i < 4; i++)
                    {
                        ColorF fill = i < score ? lit : theme.Track;
                        ui.Box().Key(i + 1).Role(Role.Decoration).Grow().Height(6).Radius(3).Fill(fill);
                    }
                }
                ui.Text(StrengthText[score]).Key(3).FontSize(Look.Small).TextColor(theme.MutedText);
            }

            using (Card(ui, 2, "Numbers", "Type, use Up and Down, or hold a stepper. Values stay in range."))
            {
                using (ui.Row().Key(1).Gap(16).AlignItems(Align.End).Begin())
                {
                    using (ui.Column().Key(1).Gap(6).Begin())
                    {
                        FieldLabel(ui, 1, "Quantity");
                        ui.NumberField(_quantity, new Msg(Act.Field)).Key(2).Width(120).Label("Quantity");
                    }
                    using (ui.Column().Key(2).Gap(6).Begin())
                    {
                        FieldLabel(ui, 1, "Price, £");
                        ui.NumberField(_price, new Msg(Act.Field)).Key(2).Width(140).Label("Price in pounds");
                    }
                }
                using (ui.Row().Key(2).Gap(8).AlignItems(Align.End).Begin())
                {
                    ui.Text("Total").Key(1).FontSize(Look.Small).TextColor(theme.MutedText);
                    ui.Text($"£{_quantity.Value * _price.Value:N2}").Key(2).FontSize(Look.Heading + 4).Bold();
                }
            }
        }

        using (ui.Grid().Key(4).Columns(2).Gap(16).Begin())
        {
            using (Card(ui, 1, "Date", "Enter or Alt+Down opens the calendar; arrows move by day and week."))
            {
                ui.DateField(_date, new Msg(Act.Field)).Key(1).Width(200).Label("Arrival");
                int nights = _date.Value.DayNumber - (_date.Today ?? _date.Value).DayNumber;
                ui.Text(_date.Culture, $"{_date.Value:dddd d MMMM}, in {nights} days.").Key(2)
                    .FontSize(Look.Small).TextColor(theme.MutedText);
            }

            using (Card(ui, 2, "Colour", "Drag in the square, or type a hex value."))
            using (ui.Row().Key(1).Gap(16).AlignItems(Align.Center).Begin())
            {
                ui.ColorField(_colour, new Msg(Act.Field)).Key(1).Width(170).Label("Colour");
                ColorF faded = _colour.Color.Mix(theme.Background, 0.5f);
                ui.Box().Key(2).Role(Role.Decoration)
                    .Size(44, 44)
                    .Radius(12).LinearGradient(_colour.Color, faded, 135).Border(1, theme.Border);
            }
        }

        using (Card(
            ui,
            5,
            "Choosing from a list",
            "A dropdown of fixed choices, a combo box that suggests as you type, and a chip field that collects " +
            "several."))
        using (ui.Grid().Key(1).Columns(3).Gap(20).Begin())
        {
            using (ui.Column().Key(1).Gap(6).Begin())
            {
                FieldLabel(ui, 1, "Plan");
                ui.Select(_plan, Plans, new Msg(Act.Field)).Key(2).FillWidth().Label("Plan");
                ui.Text(Plans[_plan.Selected].Secondary ?? "").Key(3).FontSize(Look.Small).TextColor(theme.MutedText);
            }
            using (ui.Column().Key(2).Gap(6).Begin())
            {
                FieldLabel(ui, 1, "City");
                ui.ComboBox(_city, _cityMatches, new Msg(Act.City), "Start typing a city").Key(2)
                    .Label("City")
                    .FillWidth();
                string city = _city.Value.Length == 0 ? "None picked yet." : _city.Value;
                ui.Text(city).Key(3).FontSize(Look.Small).TextColor(theme.MutedText);
            }
            using (ui.Column().Key(3).Gap(6).Begin())
            {
                FieldLabel(ui, 1, "Labels");
                ui.ChipField(_labels, _labelMatches, new Msg(Act.Labels), "Add a label").Key(2)
                    .Label("Labels")
                    .FillWidth();
                ui.Text($"{_labels.Chips.Count} labels").Key(3).FontSize(Look.Small).TextColor(theme.MutedText);
            }
        }
    }

    private static void FieldLabel(Ui<Command> ui, int key, string text) =>
        ui.Text(text).Key(key).Role(Role.Decoration).FontSize(Look.Small).Bold().TextColor(ui.Theme.MutedText);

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
    private static void Match(string[] all, ReadOnlySpan<char> text, List<string> into, List<string>? except = null)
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

    private void UpdateFields(Msg msg)
    {
        switch (msg.Action)
        {
            case Act.Reveal:
                _revealed = !_revealed;
                break;
            case Act.City:
                if (_city.Event == ComboEvent.Edited)
                    Match(Cities, _city.Editor.Text, _cityMatches);
                break;
            case Act.Labels:
                if (_labels.Event is ComboEvent.Edited or ComboEvent.ChipAdded or ComboEvent.ChipRemoved)
                    Match(Labels, _labels.Editor.Text, _labelMatches, _labels.Chips);
                break;
        }
    }
}
