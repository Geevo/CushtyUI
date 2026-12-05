// A page of many plain elements, none in a virtual list, with one counter in its header: a click changes that
// one thing and the page describes all of its rows again. Four elements a row.
public sealed partial class StressApp(int rows) : UiApp
{
    private int _count;

    protected override void Render(Ui<Command> ui)
    {
        Theme theme = ui.Theme;
        using (ui.Column().Grow().Padding(16).Gap(8).Fill(theme.Background))
        {
            using (ui.Row().Gap(12))
            {
                ui.Text($"{rows} rows, count {_count}");
                ui.Button(BumpCommand, "Bump", ButtonKind.Primary);
            }

            using (ui.Column().Grow().Gap(4).Scroll(ScrollMode.Vertical).Scrollbars())
            {
                for (int row = 0; row < rows; row++)
                {
                    using (ui.Row(id: row).Gap(8).Padding(8, 4).Fill(theme.Surface).Radius(6))
                    {
                        ui.Text($"Row {row}").Grow();
                        ui.Text($"{row * 7 % 1000}").TextColor(theme.MutedText);
                        ui.Box().Width(40).Height(12).Fill(theme.Accent).Radius(4);
                    }
                }
            }
        }
    }

    [Command]
    private void Bump() => _count++;
}
