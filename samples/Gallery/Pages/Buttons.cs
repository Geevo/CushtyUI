// Buttons and choices: buttons of each kind, checkboxes, radios, switches, segmented controls and chips, each
// in its states, and each doing what it says.

using GpuCs;
using GpuCs.UI;

public sealed partial class ButtonsPage(GalleryApp app) : GalleryView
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

    protected override void Render()
    {
        Header(
            "COMPONENTS",
            "Buttons and choices",
            "Buttons for actions, and the controls for picking one thing, many things or on and off. " +
            "Hover them, press them, and move through them with Tab and the arrow keys.");

        using (Card(
            2,
            "Buttons",
            "Primary for the main action, standard for the rest, destructive for what can't be undone. " +
            "Disabled ones can't be pressed or focused."))
        {
            using (Row().Gap(12).ItemsCenter().WrapItems())
            {
                Button(PressCommand(0), ButtonNames[0], ButtonKind.Primary);
                Button(PressCommand(1), ButtonNames[1]);
                Button(PressCommand(2), ButtonNames[2], ButtonKind.Destructive);
                Button(default, "Disabled", ButtonKind.Primary).Disabled();
                Box(role: Role.Decoration).Width(1).Height(28).Fill(Colors.Border);
                // Made from a row, an icon and text: a button needs nothing more than a click and a role.
                ColorF tint = Colors.Accent.WithAlpha(Colors.IsDark ? 0.18f : 0.10f);
                ColorF hoverTint = Colors.Accent.WithAlpha(Colors.IsDark ? 0.26f : 0.16f);
                ColorF pressedTint = Colors.Accent.WithAlpha(Colors.IsDark ? 0.34f : 0.22f);
                ColorF tintText = Colors.Readable(Colors.Accent, tint);
                using (Row(role: Role.Button, label: ButtonNames[3])
                    .Pad(14, 7).Gap(8).ItemsCenter()
                    .Fill(tint).HoverFill(hoverTint).PressedFill(pressedTint).Radius(Colors.Radius)
                    .OnClick(PressCommand(3)))
                {
                    Icon(Look.Plus, role: Role.Decoration).Size(16).TextColor(tintText);
                    Text(ButtonNames[3], role: Role.Decoration).Bold().TextColor(tintText);
                }

                ColorF likeFill = _liked ? Colors.Error.WithAlpha(0.14f) : ColorF.Transparent;
                ColorF heart = _liked ? Colors.Error : Colors.MutedText;
                using (Column(label: "Like")
                    .Size(36).Center()
                    .Fill(likeFill).HoverFill(Colors.Hover).Radius(18).Border(1, Colors.Border)
                    .Tooltip(_liked ? "Liked" : "Like").OnClick(LikeCommand).Role(Role.Switch, _liked))
                {
                    Icon(Look.Heart, role: Role.Decoration).Size(18).TextColor(heart);
                }
            }

            Result(2, _lastButton < 0 ? "Nothing pressed yet." : null);
        }

        using (Grid().Gap(16).Columns(3))
        {
            using (Card(1, "Checkboxes", "Any number at once."))
            using (Column().Gap(12))
            {
                Checkbox(_checks[0], CheckCommand(0), "Email me a receipt");
                Checkbox(_checks[1], CheckCommand(1), "Gift wrap it");
                Checkbox(_checks[2], CheckCommand(2), "Remember me");
                Checkbox(true, default, "Disabled, on").Disabled();
                Checkbox(false, default, "Disabled, off").Disabled();
            }

            using (Card(2, "Radio buttons", "One of a few, all in view."))
            using (RadioGroup(label: "Delivery").Gap(12))
            {
                for (int i = 0; i < Deliveries.Length; i++)
                {
                    Radio(_delivery == i, DeliverCommand(i), Deliveries[i], id: i + 1);
                }

                Radio(false, default, "By drone, disabled").Disabled();
            }

            using (Card(3, "Switches", "On and off, taking effect at once."))
            using (Column().Gap(14))
            {
                Switch(_switches[0], SwitchCommand(0), "Wi-Fi");
                Switch(_switches[1], SwitchCommand(1), "Bluetooth");
                Switch(true, default, "Location, disabled").Disabled();
                string radios = (_switches[0], _switches[1]) switch
                {
                    (true, true) => "Both radios on.",
                    (true, false) => "Wi-Fi only.",
                    (false, true) => "Bluetooth only.",
                    _ => "Both radios off.",
                };
                Text(radios).FontSize(Look.Small).TextColor(Colors.MutedText);
            }
        }

        using (Grid().Gap(16).Columns(2))
        {
            using (Card(
                1,
                "Segmented controls",
                "One of a few views, side by side. The highlight springs to the choice."))
            {
                using (Segmented(label: "Range").SelfStart())
                {
                    for (int i = 0; i < Ranges.Length; i++)
                    {
                        Segment(_range == i, PickRangeCommand(i), Ranges[i], id: i + 1);
                    }
                }

                Bars(2);
            }

            using (Card(
                2,
                "Chips",
                "Small choices in a row. Remove ones you don't want, or toggle topics on and off."))
            {
                using (Row().Gap(8).WrapItems())
                {
                    int left = 0;
                    for (int i = 0; i < Toppings.Length; i++)
                    {
                        if (!_toppings[i])
                        {
                            continue;
                        }

                        Chip(Toppings[i], RemoveToppingCommand(i), id: i + 1);
                        left++;
                    }

                    if (left < Toppings.Length)
                    {
                        Button(PutToppingsBackCommand, "Put them back");
                    }
                }

                using (Row().Gap(8).WrapItems())
                {
                    for (int i = 0; i < Topics.Length; i++)
                    {
                        bool on = _topics[i];
                        ColorF fill = on ? Colors.Accent : ColorF.Transparent;
                        ColorF border = on ? Colors.Accent : Colors.FieldBorder;
                        ColorF hoverFill = on ? Colors.Accent.Mix(Colors.Text, 0.1f) : Colors.Hover;
                        ColorF text = on ? Colors.OnAccent : Colors.Text;
                        using (Row(id: i + 1, label: Topics[i])
                            .Pad(12, 6).Gap(6).ItemsCenter()
                            .Fill(fill).HoverFill(hoverFill).Radius(99).Border(1, border).Animate(Colors.Spring)
                            .OnClick(ToggleTopicCommand(i)).Role(Role.Checkbox, on))
                        {
                            if (on)
                            {
                                Icon(Look.Check, role: Role.Decoration).Size(14).TextColor(Colors.OnAccent);
                            }

                            Text(Topics[i], role: Role.Decoration).FontSize(Look.Small).TextColor(text);
                        }
                    }
                }
            }
        }
    }

    // What the last button did, so pressing one visibly does something.
    private void Result(int key, string? empty)
    {
        using (Row(id: key).Gap(8).ItemsCenter())
        {
            ColorF dot = _lastButton switch
            {
                < 0 => Colors.Track,
                DeleteButton => Colors.Error,
                _ => Colors.Success,
            };
            Box(role: Role.Decoration).Size(8).Fill(dot).Radius(4);
            if (empty != null)
            {
                Text(empty).FontSize(Look.Small).TextColor(Colors.MutedText);
            }
            else
            {
                Text($"{ButtonNames[_lastButton]} pressed. {_buttonClicks} presses so far.")
                    .FontSize(Look.Small).TextColor(Colors.MutedText);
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

    private void Bars(int key)
    {
        float[] series = Series[_range];
        using (Row(id: key, role: Role.Decoration).Height(96).Gap(10).ItemsEnd())
        {
            for (int i = 0; i < series.Length; i++)
            {
                // A bar 12 px at 0 to the row's 96 at 1, and fainter the shorter it is.
                float value = series[i];
                Box(id: i + 1).Height(12 + (84 * value)).Grow().Radius(6)
                    .LinearGradient(Colors.Accent, Look.Partner(app.Accent), 180)
                    .Opacity(0.55f + (0.45f * value))
                    .Animate(Colors.Spring);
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
