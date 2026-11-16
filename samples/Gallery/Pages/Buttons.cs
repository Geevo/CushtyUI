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

    private int _lastButton = -1, _buttonClicks;
    private bool _liked;
    private readonly bool[] _checks = [true, false, true];
    private int _delivery = 1, _range = 1;
    private readonly bool[] _switches = [true, false];
    private readonly bool[] _toppings = [true, true, true, true, true];
    private readonly bool[] _topics = [true, false, true, false, false];

    private void ButtonsPage(Ui<Msg> ui)
    {
        Theme t = ui.Theme;
        Header(ui, "COMPONENTS", "Buttons and choices",
            "Buttons for actions, and the controls for picking one thing, many things or on and off. Hover them, press them, and move through them with Tab and the arrow keys.");

        using (Card(ui, 2, "Buttons", "Primary for the main action, standard for the rest, destructive for what can't be undone. Disabled ones can't be pressed or focused."))
        {
            using (ui.Row().Key(1).Gap(12).WrapItems().AlignItems(Align.Center).Begin())
            {
                ui.Button(new Msg(Act.Click, 0), ButtonNames[0], ButtonKind.Primary).Key(1);
                ui.Button(new Msg(Act.Click, 1), ButtonNames[1]).Key(2);
                ui.Button(new Msg(Act.Click, 2), ButtonNames[2], ButtonKind.Destructive).Key(3);
                ui.Button(new Msg(Act.None), "Disabled", ButtonKind.Primary).Key(4).Disabled();
                ui.Box().Key(5).Size(1, 28).Fill(t.Border).Role(Role.Decoration);
                // Made from a row, an icon and text: a button needs nothing more than a click and a role.
                using (ui.Row().Key(6).Gap(8).Padding(14, 7).Radius(t.Radius).AlignItems(Align.Center)
                    .Fill(t.Accent.WithAlpha(t.IsDark ? 0.18f : 0.10f)).HoverFill(t.Accent.WithAlpha(t.IsDark ? 0.26f : 0.16f))
                    .PressedFill(t.Accent.WithAlpha(t.IsDark ? 0.34f : 0.22f))
                    .OnClick(new Msg(Act.Click, 3)).Role(Role.Button).Label(ButtonNames[3]).Begin())
                {
                    ui.Icon(Look.Plus).Key(1).Size(16, 16).TextColor(t.Readable(t.Accent, t.Accent.WithAlpha(t.IsDark ? 0.18f : 0.10f))).Role(Role.Decoration);
                    ui.Text(ButtonNames[3]).Key(2).TextColor(t.Readable(t.Accent, t.Accent.WithAlpha(t.IsDark ? 0.18f : 0.10f))).Bold().Role(Role.Decoration);
                }
                using (ui.Box().Key(7).Size(36, 36).Radius(18).Center().Border(1, t.Border)
                    .Fill(_liked ? t.Error.WithAlpha(0.14f) : ColorF.Transparent).HoverFill(t.Hover)
                    .OnClick(new Msg(Act.Like)).Role(Role.Switch, _liked).Label("Like").Tooltip(_liked ? "Liked" : "Like").Begin())
                    ui.Icon(Look.Heart).Key(1).Size(18, 18).TextColor(_liked ? t.Error : t.MutedText).Role(Role.Decoration);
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
                ui.Text(_switches[0] && _switches[1] ? "Both radios on." : _switches[0] ? "Wi-Fi only." : _switches[1] ? "Bluetooth only." : "Both radios off.")
                    .Key(4).FontSize(Look.Small).TextColor(t.MutedText);
            }
        }

        using (ui.Grid().Key(4).Columns(2).Gap(16).Begin())
        {
            using (Card(ui, 1, "Segmented controls", "One of a few views, side by side. The highlight springs to the choice."))
            {
                using (ui.Segmented().Key(1).Label("Range").AlignSelf(Align.Start).Begin())
                    for (int i = 0; i < Ranges.Length; i++)
                        ui.Segment(_range == i, new Msg(Act.Segment, i), Ranges[i]).Key(i + 1);
                Bars(ui, 2);
            }

            using (Card(ui, 2, "Chips", "Small choices in a row. Remove ones you don't want, or toggle topics on and off."))
            {
                using (ui.Row().Key(1).Gap(8).WrapItems().Begin())
                {
                    int left = 0;
                    for (int i = 0; i < Toppings.Length; i++)
                    {
                        if (!_toppings[i]) continue;
                        ui.Chip(Toppings[i], new Msg(Act.RemoveChip, i)).Key(i + 1);
                        left++;
                    }
                    if (left < Toppings.Length) ui.Button(new Msg(Act.ResetChips), "Put them back").Key(20);
                }
                using (ui.Row().Key(2).Gap(8).WrapItems().Begin())
                    for (int i = 0; i < Topics.Length; i++)
                    {
                        bool on = _topics[i];
                        using (ui.Row().Key(i + 1).Gap(6).Padding(12, 6).Radius(99).AlignItems(Align.Center)
                            .Fill(on ? t.Accent : ColorF.Transparent).Border(1, on ? t.Accent : t.FieldBorder)
                            .HoverFill(on ? t.Accent.Mix(t.Text, 0.1f) : t.Hover).Animate(t.Spring)
                            .OnClick(new Msg(Act.Check, 10 + i)).Role(Role.Checkbox, on).Label(Topics[i]).Begin())
                        {
                            if (on) ui.Icon(Look.Check).Key(1).Size(14, 14).TextColor(t.OnAccent).Role(Role.Decoration);
                            ui.Text(Topics[i]).Key(2).FontSize(Look.Small).TextColor(on ? t.OnAccent : t.Text).Role(Role.Decoration);
                        }
                    }
            }
        }
    }

    // What the last button did, so pressing one visibly does something.
    private void Result(Ui<Msg> ui, int key, string? empty)
    {
        Theme t = ui.Theme;
        using (ui.Row().Key(key).Gap(8).AlignItems(Align.Center).Begin())
        {
            ui.Box().Key(1).Size(8, 8).Radius(4).Fill(_lastButton < 0 ? t.Track : _lastButton == 2 ? t.Error : t.Success).Role(Role.Decoration);
            if (empty != null) ui.Text(empty).Key(2).FontSize(Look.Small).TextColor(t.MutedText);
            else ui.Text($"{ButtonNames[_lastButton]} pressed. {_buttonClicks} presses so far.").Key(2).FontSize(Look.Small).TextColor(t.MutedText);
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

    private void Bars(Ui<Msg> ui, int key)
    {
        Theme t = ui.Theme;
        float[] s = Series[_range];
        using (ui.Row().Key(key).Height(96).Gap(10).AlignItems(Align.End).Role(Role.Decoration).Begin())
            for (int i = 0; i < s.Length; i++)
                ui.Box().Key(i + 1).Grow().Height(12 + 84 * s[i]).Radius(6)
                    .LinearGradient(t.Accent, Look.Partner(_accent), 180).Opacity(0.55f + 0.45f * s[i]).Animate(t.Spring);
    }

    private void UpdateButtons(Msg msg)
    {
        switch (msg.Action)
        {
            case Act.Click: _lastButton = msg.Id; _buttonClicks++; break;
            case Act.Like: _liked = !_liked; break;
            case Act.Check:
                if (msg.Id >= 10) _topics[msg.Id - 10] = !_topics[msg.Id - 10];
                else _checks[msg.Id] = !_checks[msg.Id];
                break;
            case Act.Radio: _delivery = msg.Id; break;
            case Act.Switch: _switches[msg.Id] = !_switches[msg.Id]; break;
            case Act.Segment: _range = msg.Id; break;
            case Act.RemoveChip: _toppings[msg.Id] = false; break;
            case Act.ResetChips: Array.Fill(_toppings, true); break;
        }
    }
}
