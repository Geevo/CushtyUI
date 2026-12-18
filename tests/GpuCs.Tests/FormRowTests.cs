using GpuCs.Diagnostics;
using GpuCs.Hosting;
using GpuCs.Imaging;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

// Fields side by side with a button after them. Aligned to their ends, so the button sat level with the controls, an
// error under one field moved every control and the button down by its height. Aligned to their tops, with the button
// in a field with no label to line it up, the error grows its own field and moves nothing in the row.
public partial class FormRowTests
{
    private sealed partial class RowApp(bool byTops) : App
    {
        private readonly TextEditor _title = new();
        private readonly SelectState _who = new();

        public string? Error { get; private set; }

        [Command]
        private void Add()
        {
            Error = "Give it a title";
        }

        protected override void Render()
        {
            using (Content("Add").Pad(16).Gap(12))
            {
                using (Row().Gap(12).AlignItems(byTops ? Align.Start : Align.End))
                {
                    using (Field("Title", Error))
                    {
                        TextField(_title).Width(180);
                    }

                    using (Field("Who"))
                    {
                        Select(_who, ["Ada", "Grace"]);
                    }

                    if (byTops)
                    {
                        using (Field(""))
                        {
                            Button("Add", AddCommand, ButtonKind.Primary);
                        }
                    }
                    else
                    {
                        Button("Add", AddCommand, ButtonKind.Primary);
                    }
                }

                Text("Below the row");
            }
        }
    }

    private static (float Title, float Who, float Add) Tops(HeadlessHost host) =>
        (host.Find("Title", Role.TextField).Bounds.Y,
            host.Find("Who", Role.ComboBox).Bounds.Y,
            host.Find("Add", Role.Button).Bounds.Y);

    private static void Shoot(HeadlessHost host, string name)
    {
        if (Environment.GetEnvironmentVariable("GPUCS_FORM_ROW_SHOTS") is { Length: > 0 } folder)
        {
            Png.Save(host.Capture(), Path.Combine(folder, name));
        }
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task AnErrorUnderAFieldMovesNothingInARowAlignedToItsTops(bool byTops)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(
            new RowApp(byTops),
            new HeadlessOptions { Width = 520, Height = 160, Fonts = fonts });
        host.Settle();
        (float Title, float Who, float Add) before = Tops(host);
        Shoot(host, byTops ? "row-tops-before.png" : "row-ends-before.png");
        host.Click("Add", Role.Button);
        host.Settle();
        (float Title, float Who, float Add) after = Tops(host);
        Shoot(host, byTops ? "row-tops-after.png" : "row-ends-after.png");

        await Assert.That(host.Find("Title", Role.TextField).Is(SemanticState.Invalid)).IsTrue();
        bool moved = after != before;
        await Assert.That(moved).IsEqualTo(!byTops);
        if (byTops)
        {
            // The button's field names nothing: the button keeps its own name, the label line is no one's.
            await Assert.That(after.Add).IsEqualTo(after.Who);
            await Assert.That(Semantics.FindUnnamed(host.Semantics())).IsEmpty();
        }
    }
}
