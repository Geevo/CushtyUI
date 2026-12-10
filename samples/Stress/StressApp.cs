// A page of many plain elements, none in a virtual list, with one counter in its header: a click changes that
// one thing and the page describes all of its rows again. Four elements a row.
public sealed partial class StressApp(int rows) : ComponentApp
{
    private int _count;

    protected override void Render()
    {
        Theme theme = Colors;
        using (Column().Grow().Pad(16).Gap(8).Fill(theme.Background))
        {
            using (Row().Gap(12))
            {
                Text($"{rows} rows, count {_count}");
                Button(BumpCommand, "Bump", ButtonKind.Primary);
            }

            using (Column().Grow().Gap(4).Scroll(ScrollMode.Vertical).Scrollbars())
            {
                for (int row = 0; row < rows; row++)
                {
                    using (Row(id: row).Gap(8).Pad(8, 4).Fill(theme.Surface).Radius(6))
                    {
                        Text($"Row {row}").Grow();
                        Text($"{row * 7 % 1000}").TextColor(theme.MutedText);
                        Box().Width(40).Height(12).Fill(theme.Accent).Radius(4);
                    }
                }
            }
        }
    }

    [Command]
    private void Bump() => _count++;
}
