// Buttons and choices: buttons of each kind, checkboxes, radios, switches, segmented controls and chips, each
// in its states, and each doing what it says.

using GpuCs;
using GpuCs.UI;
using static Parts;

public sealed partial class ButtonsPage(GalleryApp app)
{
    private static readonly string[] ButtonNames = ["Save changes", "Cancel", "Delete", "New item"];
    private static readonly string[] Deliveries = ["Standard, 3 to 5 days", "Express, next day", "Pick up in store"];
    private static readonly string[] Ranges = ["Day", "Week", "Month", "Year"];
    private static readonly string[] Toppings = ["Basil", "Mozzarella", "Olives", "Chilli", "Mushrooms"];
    private static readonly string[] Topics = ["Design", "Motion", "Text", "Glass", "Speed"];

    // The button whose press shows red: Delete.
    private const int DeleteButton = 2;

    private int _lastButton = -1;
    private int _buttonClicks;
    private bool _liked;
    private readonly bool[] _checks = [true, false, true];
    private int _delivery = 1;
    private int _range = 1;
    private readonly bool[] _switches = [true, false];
    private readonly bool[] _toppings = [true, true, true, true, true];
    private readonly bool[] _topics = [true, false, true, false, false];

    public void Render(Ui<Command> ui)
    {
        Theme theme = ui.Theme;
        Header(
            ui,
            "COMPONENTS",
            "Buttons and choices",
            "Buttons for actions, and the controls for picking one thing, many things or on and off. " +
            "Hover them, press them, and move through them with Tab and the arrow keys.");

        using (Card(
            ui,
            2,
            "Buttons",
            "Primary for the main action, standard for the rest, destructive for what can't be undone. " +
            "Disabled ones can't be pressed or focused."))
        {
            using (ui.Row(key: 1, gap: 12, wrapItems: true, alignItems: Align.Center))
            {
                ui.Button(PressCommand(0), ButtonNames[0], ButtonKind.Primary, key: 1);
                ui.Button(PressCommand(1), ButtonNames[1], key: 2);
                ui.Button(PressCommand(2), ButtonNames[2], ButtonKind.Destructive, key: 3);
                ui.Button(default, "Disabled", ButtonKind.Primary, key: 4, disabled: true);
                ui.Box(key: 5, role: Role.Decoration, width: 1, height: 28, fill: theme.Border);
                // Made from a row, an icon and text: a button needs nothing more than a click and a role.
                ColorF tint = theme.Accent.WithAlpha(theme.IsDark ? 0.18f : 0.10f);
                ColorF hoverTint = theme.Accent.WithAlpha(theme.IsDark ? 0.26f : 0.16f);
                ColorF pressedTint = theme.Accent.WithAlpha(theme.IsDark ? 0.34f : 0.22f);
                ColorF tintText = theme.Readable(theme.Accent, tint);
                using (ui.Row(
                    key: 6,
                    role: Role.Button,
                    label: ButtonNames[3],
                    gap: 8,
                    padding: (14, 7),
                    alignItems: Align.Center,
                    radius: theme.Radius,
                    fill: tint,
                    hoverFill: hoverTint,
                    pressedFill: pressedTint,
                    onClick: PressCommand(3)))
                {
                    ui.Icon(Look.Plus, key: 1, role: Role.Decoration, size: 16, textColor: tintText);
                    ui.Text(ButtonNames[3], key: 2, role: Role.Decoration, textColor: tintText, bold: true);
                }
                ColorF likeFill = _liked ? theme.Error.WithAlpha(0.14f) : ColorF.Transparent;
                ColorF heart = _liked ? theme.Error : theme.MutedText;
                using (ui.Column(
                    key: 7,
                    label: "Like",
                    tooltip: _liked ? "Liked" : "Like",
                    size: 36,
                    center: true,
                    radius: 18,
                    border: (1, theme.Border),
                    fill: likeFill,
                    hoverFill: theme.Hover,
                    onClick: LikeCommand).Role(Role.Switch, _liked))
                    ui.Icon(Look.Heart, key: 1, role: Role.Decoration, size: 18, textColor: heart);
            }
            Result(ui, 2, _lastButton < 0 ? "Nothing pressed yet." : null);
        }

        using (ui.Grid(key: 3, gap: 16, columns: 3))
        {
            using (Card(ui, 1, "Checkboxes", "Any number at once."))
            using (ui.Column(key: 1, gap: 12))
            {
                ui.Checkbox(_checks[0], CheckCommand(0), "Email me a receipt", key: 1);
                ui.Checkbox(_checks[1], CheckCommand(1), "Gift wrap it", key: 2);
                ui.Checkbox(_checks[2], CheckCommand(2), "Remember me", key: 3);
                ui.Checkbox(true, default, "Disabled, on", key: 4, disabled: true);
                ui.Checkbox(false, default, "Disabled, off", key: 5, disabled: true);
            }

            using (Card(ui, 2, "Radio buttons", "One of a few, all in view."))
            using (ui.RadioGroup(key: 1, gap: 12, label: "Delivery"))
            {
                for (int i = 0; i < Deliveries.Length; i++)
                    ui.Radio(_delivery == i, DeliverCommand(i), Deliveries[i], key: i + 1);
                ui.Radio(false, default, "By drone, disabled", key: 9, disabled: true);
            }

            using (Card(ui, 3, "Switches", "On and off, taking effect at once."))
            using (ui.Column(key: 1, gap: 14))
            {
                ui.Switch(_switches[0], SwitchCommand(0), "Wi-Fi", key: 1);
                ui.Switch(_switches[1], SwitchCommand(1), "Bluetooth", key: 2);
                ui.Switch(true, default, "Location, disabled", key: 3, disabled: true);
                string radios = (_switches[0], _switches[1]) switch
                {
                    (true, true) => "Both radios on.",
                    (true, false) => "Wi-Fi only.",
                    (false, true) => "Bluetooth only.",
                    _ => "Both radios off.",
                };
                ui.Text(radios, key: 4, fontSize: Look.Small, textColor: theme.MutedText);
            }
        }

        using (ui.Grid(key: 4, gap: 16, columns: 2))
        {
            using (Card(
                ui,
                1,
                "Segmented controls",
                "One of a few views, side by side. The highlight springs to the choice."))
            {
                using (ui.Segmented(key: 1, label: "Range", alignSelf: Align.Start))
                {
                    for (int i = 0; i < Ranges.Length; i++)
                        ui.Segment(_range == i, PickRangeCommand(i), Ranges[i], key: i + 1);
                }
                Bars(ui, 2);
            }

            using (Card(
                ui,
                2,
                "Chips",
                "Small choices in a row. Remove ones you don't want, or toggle topics on and off."))
            {
                using (ui.Row(key: 1, gap: 8, wrapItems: true))
                {
                    int left = 0;
                    for (int i = 0; i < Toppings.Length; i++)
                    {
                        if (!_toppings[i])
                            continue;
                        ui.Chip(Toppings[i], RemoveToppingCommand(i), key: i + 1);
                        left++;
                    }
                    if (left < Toppings.Length)
                        ui.Button(PutToppingsBackCommand, "Put them back", key: 20);
                }
                using (ui.Row(key: 2, gap: 8, wrapItems: true))
                {
                    for (int i = 0; i < Topics.Length; i++)
                    {
                        bool on = _topics[i];
                        ColorF fill = on ? theme.Accent : ColorF.Transparent;
                        ColorF border = on ? theme.Accent : theme.FieldBorder;
                        ColorF hoverFill = on ? theme.Accent.Mix(theme.Text, 0.1f) : theme.Hover;
                        ColorF text = on ? theme.OnAccent : theme.Text;
                        using (ui.Row(
                            key: i + 1,
                            label: Topics[i],
                            gap: 6,
                            padding: (12, 6),
                            alignItems: Align.Center,
                            radius: 99,
                            fill: fill,
                            border: (1, border),
                            hoverFill: hoverFill,
                            animate: theme.Spring,
                            onClick: ToggleTopicCommand(i)).Role(Role.Checkbox, on))
                        {
                            if (on)
                                ui.Icon(Look.Check, key: 1, role: Role.Decoration, size: 14, textColor: theme.OnAccent);
                            ui.Text(Topics[i], key: 2, role: Role.Decoration, fontSize: Look.Small, textColor: text);
                        }
                    }
                }
            }
        }
    }

    // What the last button did, so pressing one visibly does something.
    private void Result(Ui<Command> ui, int key, string? empty)
    {
        Theme theme = ui.Theme;
        using (ui.Row(key: key, gap: 8, alignItems: Align.Center))
        {
            ColorF dot = _lastButton switch
            {
                < 0 => theme.Track,
                DeleteButton => theme.Error,
                _ => theme.Success,
            };
            ui.Box(key: 1, role: Role.Decoration, size: 8, radius: 4, fill: dot);
            if (empty != null)
            {
                ui.Text(empty, key: 2, fontSize: Look.Small, textColor: theme.MutedText);
            }
            else
            {
                ui.Text(
                    $"{ButtonNames[_lastButton]} pressed. {_buttonClicks} presses so far.",
                    key: 2,
                    fontSize: Look.Small,
                    textColor: theme.MutedText);
            }
        }
    }

    // A small chart that changes with the range, so the segmented control has something to switch.
    private static readonly float[][] Series =
    [
        [0.3f, 0.5f, 0.4f, 0.8f, 0.6f, 0.9f, 0.7f],
        [0.6f, 0.4f, 0.7f, 0.5f, 0.9f, 0.3f, 0.6f],
        [0.2f, 0.4f, 0.6f, 0.5f, 0.7f, 0.8f, 1.0f],
        [0.9f, 0.7f, 0.8f, 0.6f, 0.5f, 0.7f, 0.4f],
    ];

    private void Bars(Ui<Command> ui, int key)
    {
        Theme theme = ui.Theme;
        float[] series = Series[_range];
        using (ui.Row(key: key, role: Role.Decoration, height: 96, gap: 10, alignItems: Align.End))
        {
            for (int i = 0; i < series.Length; i++)
            {
                // A bar 12 px at 0 to the row's 96 at 1, and fainter the shorter it is.
                float value = series[i];
                ui.Box(
                    key: i + 1,
                    grow: true,
                    height: 12 + (84 * value),
                    radius: 6)
                    .LinearGradient(theme.Accent, Look.Partner(app.Accent), 180)
                    .Opacity(0.55f + (0.45f * value))
                    .Animate(theme.Spring);
            }
        }
    }

    [Command]
    private void Press(int button)
    {
        _lastButton = button;
        _buttonClicks++;
    }

    [Command]
    private void Like() => _liked = !_liked;

    [Command]
    private void Check(int box) => _checks[box] = !_checks[box];

    [Command]
    private void ToggleTopic(int topic) => _topics[topic] = !_topics[topic];

    [Command]
    private void Deliver(int delivery) => _delivery = delivery;

    [Command]
    private void Switch(int radio) => _switches[radio] = !_switches[radio];

    [Command]
    private void PickRange(int range) => _range = range;

    [Command]
    private void RemoveTopping(int topping) => _toppings[topping] = false;

    [Command]
    private void PutToppingsBack() => Array.Fill(_toppings, true);
}

// Until every page is a class of its own, the shell reaches this one through these.
public sealed partial class GalleryApp
{
    private ButtonsPage? _buttonsPage;

    private void ShowButtons(Ui<Command> ui) => (_buttonsPage ??= new ButtonsPage(this)).Render(ui);

    private static void UpdateButtons(Msg msg)
    {
    }
}
