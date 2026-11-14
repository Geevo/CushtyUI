// Settings: a sample. An account settings form: text fields, a password with a reveal button and its
// confirmation, number fields with steppers, a date with a calendar and an accent colour that recolours the window.
//
//   (no args)                                         interactive
//   --shot <file.png> [light] [2x] [calendar|colour]  a screenshot, with the calendar or the colour picker open
//
// Number fields: type, or Up and Down (Page keys for ten steps), or hold a stepper; Enter or leaving the field reads
// what was typed. Date: Enter, Space or Alt+Down opens the calendar; arrows move by day and week, Page keys by month,
// Enter picks. Colour: drag the square or use its arrows, drag hue and opacity, or type a hex and press Enter.

using System.Globalization;
using GpuCs;
using GpuCs.Desktop;
using GpuCs.Diagnostics;
using GpuCs.Imaging;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.Text.FreeType;
using GpuCs.UI;

if (args.Length > 1 && args[0] == "--shot")
{
    string open = Array.IndexOf(args, "calendar") > 1 ? "calendar" : Array.IndexOf(args, "colour") > 1 ? "colour" : "";
    return SettingsShot.Run(args[1], Array.IndexOf(args, "light") > 1, Array.IndexOf(args, "2x") > 1 ? 2 : 1, open);
}

return DesktopHost.Run(new SettingsApp(), new DesktopOptions { Title = "gpu-cs · Settings", Width = SettingsApp.Width, Height = SettingsApp.Height });

public enum Act : byte { Number, Reveal, Date, Accent, Save, Reset }

public readonly record struct Msg(Act Action);

public sealed class SettingsApp : UiApp<Msg>
{
    public const int Width = 720, Height = 740;

    private readonly TextEditor _name = new("Robin Example");
    private readonly TextEditor _email = new("robin@example.org");
    private readonly TextEditor _password = new();
    private readonly TextEditor _confirm = new();
    private readonly NumberState _perPage = new(25, 10, 200, 5);
    private readonly NumberState _fontSize = new(14, 10, 24, 0.5, decimals: 1);
    private readonly DateState _holiday;
    private readonly ColorState _accent;
    private Theme _base = Theme.Dark;
    private bool _revealed;
    private string _status = "No changes saved yet.";

    public SettingsApp(DateOnly? today = null)
    {
        DateOnly now = today ?? DateOnly.FromDateTime(DateTime.Today);
        // Globalization is invariant (no culture data ships): weeks there start on Sunday, so set Monday by hand.
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        culture.DateTimeFormat.FirstDayOfWeek = DayOfWeek.Monday;
        _holiday = new DateState(now.AddDays(10), now, now.AddYears(1), culture) { Today = now };
        _accent = new ColorState(_base.Accent);
    }

    /// <summary>The theme the accent colour is put on: dark or light.</summary>
    public Theme BaseTheme
    {
        get => _base;
        set { _base = value; Theme = value.WithAccent(_accent.Color); }
    }

    private bool PasswordsDiffer => !_password.Text.SequenceEqual(_confirm.Text);

    protected override void Render(Ui<Msg> ui)
    {
        Theme t = ui.Theme;
        ui.Root.Fill(t.Background).Padding(24);
        using (ui.Column().Key(1).Grow().Gap(16).Scroll().Begin())
        {
            ui.Text("Settings").Key(1).FontSize(t.FontSize + 8);

            using (Section(ui, 2, "Profile"))
            {
                using (Field(ui, 1, "Name")) ui.TextField(_name).Key(2).Width(280).Label("Name");
                using (Field(ui, 2, "Email")) ui.TextField(_email).Key(2).Width(280).Label("Email");
            }

            using (Section(ui, 3, "Security"))
            {
                using (Field(ui, 1, "New password"))
                    ui.PasswordField(_password, "At least 8 characters", _revealed, new Msg(Act.Reveal)).Key(2).Width(280).Label("New password");
                using (Field(ui, 2, "Confirm"))
                    ui.PasswordField(_confirm, "Type it again").Key(2).Width(280).Label("Confirm password");
                bool differ = PasswordsDiffer;
                using (ui.Row().Key(3).Padding(new Edges(136, 0, 0, 0)).Begin())
                    ui.Text(differ ? "The passwords don't match." : _password.Text.Length == 0 ? "Leave empty to keep the current password." : "The passwords match.")
                        .Key(1).FontSize(t.FontSize - 2).TextColor(differ ? t.Error : t.MutedText);
            }

            using (Section(ui, 4, "Preferences"))
            {
                using (Field(ui, 1, "Items per page")) ui.NumberField(_perPage, new Msg(Act.Number)).Key(2).Width(120).Label("Items per page");
                using (Field(ui, 2, "Text size")) ui.NumberField(_fontSize, new Msg(Act.Number)).Key(2).Width(120).Label("Text size");
                using (Field(ui, 3, "Holiday from")) ui.DateField(_holiday, new Msg(Act.Date)).Key(2).Width(180).Label("Holiday from");
                using (Field(ui, 4, "Accent")) ui.ColorField(_accent, new Msg(Act.Accent)).Key(2).Width(160).Label("Accent");
            }

            using (ui.Row().Key(5).Gap(12).AlignItems(Align.Center).Begin())
            {
                ui.Text(_status).Key(1).Grow().FontSize(t.FontSize - 2).TextColor(t.MutedText);
                ui.Button(new Msg(Act.Reset), "Reset accent").Key(2);
                ui.Button(new Msg(Act.Save), "Save", ButtonKind.Primary).Key(3).Disabled(PasswordsDiffer);
            }
        }
    }

    private static ChildScope<Msg> Section(Ui<Msg> ui, int key, string title)
    {
        ChildScope<Msg> card = ui.Column().Key(key).Gap(12).Padding(16).Radius(12).Fill(ui.Theme.Surface)
            .Border(1, ui.Theme.Border).Begin();
        ui.Text(title).Key(100).FontSize(ui.Theme.FontSize + 2);
        return card;
    }

    private static ChildScope<Msg> Field(Ui<Msg> ui, int key, string label)
    {
        ChildScope<Msg> row = ui.Row().Key(key).Gap(16).AlignItems(Align.Center).Begin();
        ui.Text(label).Key(1).Width(120).TextColor(ui.Theme.MutedText).Role(Role.Decoration);
        return row;
    }

    protected override void Update(UiContext ctx, Msg msg)
    {
        switch (msg.Action)
        {
            case Act.Reveal: _revealed = !_revealed; break;
            case Act.Accent: Theme = _base.WithAccent(_accent.Color); break;
            case Act.Reset:
                _accent.Set(_base == Theme.Light ? Theme.Light.Accent : Theme.Dark.Accent);
                Theme = _base.WithAccent(_accent.Color);
                break;
            case Act.Save:
                _status = $"Saved: {_perPage.Value} per page, text {_fontSize.Value:0.0}, holiday from {_holiday.Value.ToString("d MMM yyyy", _holiday.Culture)}.";
                _password.SetText("");
                _confirm.SetText("");
                break;
        }
    }
}

public static class SettingsShot
{
    public static int Run(string path, bool light, float scale, string open)
    {
        using FontLibrary fonts = FontLibrary.CreateDefault() ?? throw new InvalidOperationException("No fonts.");
        var app = new SettingsApp(new DateOnly(2026, 11, 14)) { BaseTheme = light ? Theme.Light : Theme.Dark };
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = SettingsApp.Width, Height = SettingsApp.Height, Scale = scale, Fonts = fonts });
        host.Settle();
        host.Focus("New password", Role.PasswordText);
        host.Type("hunter22");
        if (open == "calendar")
        {
            host.Focus("Holiday from", Role.ComboBox);
            host.Key(Keys.Enter);
        }
        else if (open == "colour") host.Click("Accent", Role.ComboBox);
        else host.Focus("Items per page", Role.SpinButton);
        host.Settle();
        Png.Save(host.Capture(), path);
        Console.WriteLine($"wrote {path}");
        return 0;
    }
}
