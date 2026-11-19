// Buttons and choices: buttons of each kind, checkboxes, radios, switches, segmented controls and chips, each
// in its states, and each doing what it says.

using GpuCs;
using GpuCs.UI;

public sealed partial class GalleryApp
{
    private static readonly string[] ButtonNames = ["Save changes", "Cancel", "Delete", "New item"];
    private static readonly string[] Deliveries = ["Standard, 3 to 5 days", "Express, next day", "Pick up in store"];
    private static readonly string[] Ranges = ["Day", "Week", "Month", "Year"];
    private static readonly string[] Toppings = ["Basil", "Mozzarella", "Olives", "Chilli", "Mushrooms"];
    private static readonly string[] Topics = ["Design", "Motion", "Text", "Glass", "Speed"];

    // Act.Check's id for the topic chips: 10 and up, under it the checkboxes.
    private const int TopicCheck = 10;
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

    private void ButtonsPage(Ui<Command> ui)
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
            using (ui.Row().Key(1).Gap(12).WrapItems().AlignItems(Align.Center).Begin())
            {
                ui.Button(new Msg(Act.Click, 0), ButtonNames[0], ButtonKind.Primary).Key(1);
                ui.Button(new Msg(Act.Click, 1), ButtonNames[1]).Key(2);
                ui.Button(new Msg(Act.Click, 2), ButtonNames[2], ButtonKind.Destructive).Key(3);
                ui.Button(new Msg(Act.None), "Disabled", ButtonKind.Primary).Key(4).Disabled();
                ui.Box().Key(5).Role(Role.Decoration).Size(1, 28).Fill(theme.Border);
                // Made from a row, an icon and text: a button needs nothing more than a click and a role.
                ColorF tint = theme.Accent.WithAlpha(theme.IsDark ? 0.18f : 0.10f);
                ColorF hoverTint = theme.Accent.WithAlpha(theme.IsDark ? 0.26f : 0.16f);
                ColorF pressedTint = theme.Accent.WithAlpha(theme.IsDark ? 0.34f : 0.22f);
                ColorF tintText = theme.Readable(theme.Accent, tint);
                using (ui.Row().Key(6).Role(Role.Button).Label(ButtonNames[3])
                    .Gap(8).Padding(14, 7).AlignItems(Align.Center)
                    .Radius(theme.Radius).Fill(tint).HoverFill(hoverTint).PressedFill(pressedTint)
                    .OnClick(new Msg(Act.Click, 3))
                    .Begin())
                {
                    ui.Icon(Look.Plus).Key(1).Role(Role.Decoration).Size(16, 16).TextColor(tintText);
                    ui.Text(ButtonNames[3]).Key(2).Role(Role.Decoration).TextColor(tintText).Bold();
                }
                ColorF likeFill = _liked ? theme.Error.WithAlpha(0.14f) : ColorF.Transparent;
                ColorF heart = _liked ? theme.Error : theme.MutedText;
                using (ui.Box().Key(7).Role(Role.Switch, _liked).Label("Like").Tooltip(_liked ? "Liked" : "Like")
                    .Size(36, 36).Center()
                    .Radius(18).Border(1, theme.Border).Fill(likeFill).HoverFill(theme.Hover)
                    .OnClick(new Msg(Act.Like))
                    .Begin())
                    ui.Icon(Look.Heart).Key(1).Role(Role.Decoration).Size(18, 18).TextColor(heart);
            }
            Result(ui, 2, _lastButton < 0 ? "Nothing pressed yet." : null);
        }

        using (ui.Grid().Key(3).Columns(3).Gap(16).Begin())
        {
            using (Card(ui, 1, "Checkboxes", "Any number at once."))
            using (ui.Column().Key(1).Gap(12).Begin())
            {
                ui.Checkbox(_checks[0], new Msg(Act.Check, 0), "Email me a receipt").Key(1);
                ui.Checkbox(_checks[1], new Msg(Act.Check, 1), "Gift wrap it").Key(2);
                ui.Checkbox(_checks[2], new Msg(Act.Check, 2), "Remember me").Key(3);
                ui.Checkbox(true, new Msg(Act.None), "Disabled, on").Key(4).Disabled();
                ui.Checkbox(false, new Msg(Act.None), "Disabled, off").Key(5).Disabled();
            }

            using (Card(ui, 2, "Radio buttons", "One of a few, all in view."))
            using (ui.RadioGroup().Key(1).Gap(12).Label("Delivery").Begin())
            {
                for (int i = 0; i < Deliveries.Length; i++)
                    ui.Radio(_delivery == i, new Msg(Act.Radio, i), Deliveries[i]).Key(i + 1);
                ui.Radio(false, new Msg(Act.None), "By drone, disabled").Key(9).Disabled();
            }

            using (Card(ui, 3, "Switches", "On and off, taking effect at once."))
            using (ui.Column().Key(1).Gap(14).Begin())
            {
                ui.Switch(_switches[0], new Msg(Act.Switch, 0), "Wi-Fi").Key(1);
                ui.Switch(_switches[1], new Msg(Act.Switch, 1), "Bluetooth").Key(2);
                ui.Switch(true, new Msg(Act.None), "Location, disabled").Key(3).Disabled();
                string radios = (_switches[0], _switches[1]) switch
                {
                    (true, true) => "Both radios on.",
                    (true, false) => "Wi-Fi only.",
                    (false, true) => "Bluetooth only.",
                    _ => "Both radios off.",
                };
                ui.Text(radios).Key(4).FontSize(Look.Small).TextColor(theme.MutedText);
            }
        }

        using (ui.Grid().Key(4).Columns(2).Gap(16).Begin())
        {
            using (Card(
                ui,
                1,
                "Segmented controls",
                "One of a few views, side by side. The highlight springs to the choice."))
            {
                using (ui.Segmented().Key(1).Label("Range").AlignSelf(Align.Start).Begin())
                {
                    for (int i = 0; i < Ranges.Length; i++)
                        ui.Segment(_range == i, new Msg(Act.Segment, i), Ranges[i]).Key(i + 1);
                }
                Bars(ui, 2);
            }

            using (Card(
                ui,
                2,
                "Chips",
                "Small choices in a row. Remove ones you don't want, or toggle topics on and off."))
            {
                using (ui.Row().Key(1).Gap(8).WrapItems().Begin())
                {
                    int left = 0;
                    for (int i = 0; i < Toppings.Length; i++)
                    {
                        if (!_toppings[i])
                            continue;
                        ui.Chip(Toppings[i], new Msg(Act.RemoveChip, i)).Key(i + 1);
                        left++;
                    }
                    if (left < Toppings.Length)
                        ui.Button(new Msg(Act.ResetChips), "Put them back").Key(20);
                }
                using (ui.Row().Key(2).Gap(8).WrapItems().Begin())
                {
                    for (int i = 0; i < Topics.Length; i++)
                    {
                        bool on = _topics[i];
                        ColorF fill = on ? theme.Accent : ColorF.Transparent;
                        ColorF border = on ? theme.Accent : theme.FieldBorder;
                        ColorF hoverFill = on ? theme.Accent.Mix(theme.Text, 0.1f) : theme.Hover;
                        ColorF text = on ? theme.OnAccent : theme.Text;
                        using (ui.Row().Key(i + 1).Role(Role.Checkbox, on).Label(Topics[i])
                            .Gap(6).Padding(12, 6).AlignItems(Align.Center)
                            .Radius(99).Fill(fill).Border(1, border).HoverFill(hoverFill).Animate(theme.Spring)
                            .OnClick(new Msg(Act.Check, TopicCheck + i))
                            .Begin())
                        {
                            if (on)
                                ui.Icon(Look.Check).Key(1).Role(Role.Decoration).Size(14, 14).TextColor(theme.OnAccent);
                            ui.Text(Topics[i]).Key(2).Role(Role.Decoration).FontSize(Look.Small).TextColor(text);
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
        using (ui.Row().Key(key).Gap(8).AlignItems(Align.Center).Begin())
        {
            ColorF dot = _lastButton switch
            {
                < 0 => theme.Track,
                DeleteButton => theme.Error,
                _ => theme.Success,
            };
            ui.Box().Key(1).Role(Role.Decoration).Size(8, 8).Radius(4).Fill(dot);
            if (empty != null)
            {
                ui.Text(empty).Key(2).FontSize(Look.Small).TextColor(theme.MutedText);
            }
            else
            {
                ui.Text($"{ButtonNames[_lastButton]} pressed. {_buttonClicks} presses so far.").Key(2)
                    .FontSize(Look.Small).TextColor(theme.MutedText);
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
        using (ui.Row().Key(key).Role(Role.Decoration).Height(96).Gap(10).AlignItems(Align.End).Begin())
        {
            for (int i = 0; i < series.Length; i++)
            {
                // A bar 12 px at 0 to the row's 96 at 1, and fainter the shorter it is.
                float value = series[i];
                ui.Box().Key(i + 1)
                    .Grow().Height(12 + (84 * value))
                    .Radius(6).LinearGradient(theme.Accent, Look.Partner(_accent), 180)
                    .Opacity(0.55f + (0.45f * value)).Animate(theme.Spring);
            }
        }
    }

    private void UpdateButtons(Msg msg)
    {
        switch (msg.Action)
        {
            case Act.Click:
                _lastButton = msg.Id;
                _buttonClicks++;
                break;
            case Act.Like:
                _liked = !_liked;
                break;
            case Act.Check:
                if (msg.Id >= TopicCheck)
                    _topics[msg.Id - TopicCheck] = !_topics[msg.Id - TopicCheck];
                else
                    _checks[msg.Id] = !_checks[msg.Id];
                break;
            case Act.Radio:
                _delivery = msg.Id;
                break;
            case Act.Switch:
                _switches[msg.Id] = !_switches[msg.Id];
                break;
            case Act.Segment:
                _range = msg.Id;
                break;
            case Act.RemoveChip:
                _toppings[msg.Id] = false;
                break;
            case Act.ResetChips:
                Array.Fill(_toppings, true);
                break;
        }
    }
}
