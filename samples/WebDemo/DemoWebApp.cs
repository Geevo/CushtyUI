using GpuCs;
using GpuCs.UI;
using GpuCs.Web;

public readonly record struct DemoMsg(int Kind, int Value = 0);

public sealed class DemoWebApp : IWebApp<DemoMsg>
{
    private const int MsgIncrement = 1;
    private const int MsgDecrement = 2;
    private const int MsgToggleTheme = 3;
    private const int MsgPickTab = 4;

    private int _count;
    private int _tab = 1;
    private bool _dark = true;

    public Theme Theme => _dark ? Theme.Dark : Theme.Light;

    public void Update(DemoMsg message)
    {
        switch (message.Kind)
        {
            case MsgIncrement:
                _count++;
                break;
            case MsgDecrement:
                _count--;
                break;
            case MsgToggleTheme:
                _dark = !_dark;
                break;
            case MsgPickTab:
                _tab = message.Value;
                break;
        }
    }

    public void Render(Ui<DemoMsg> ui)
    {
        Theme colors = ui.Theme;
        using (ui.Column().Grow().Pad(32).Gap(18).Fill(colors.Background))
        {
            using (ui.Row().FillWidth().ItemsCenter().Gap(12))
            {
                ui.Text("gpu-cs on WebAssembly (WebGPU)").FontSize(22).Bold();
                ui.Spacer();
                ui.Button(_dark ? "Light" : "Dark", new DemoMsg(MsgToggleTheme), ButtonKind.Ghost);
            }

            ui.Text("Provider-agnostic GpuCs.Web + WebGPU WGSL + Canvas2D text, idle = 0 rAF ticks.")
                .FontSize(13)
                .Muted();

            using (ui.Segmented(label: "View").Accent().SelfStart())
            {
                ui.Segment("Overview", _tab == 0, new DemoMsg(MsgPickTab, 0));
                ui.Segment("Interactive", _tab == 1, new DemoMsg(MsgPickTab, 1));
                ui.Segment("Benchmarks", _tab == 2, new DemoMsg(MsgPickTab, 2));
            }

            using (ui.Card(Axis.Row).Pad(20).Gap(16).ItemsCenter().SelfStart())
            {
                ui.Button("−", new DemoMsg(MsgDecrement)).Label("Decrement");
                ui.Text($"Count: {_count}").FontSize(18).Bold();
                ui.Button("+", new DemoMsg(MsgIncrement), ButtonKind.Primary).Label("Increment");
            }
        }
    }
}
