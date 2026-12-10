using GpuCs;
using GpuCs.UI;
using GpuCs.Web;

public readonly record struct DemoMsg(int Kind, int Value = 0);

// A page like a desktop one, Render() in bare calls: ComponentView gives the calls and the Render(Ui) the web host
// calls through IWebApp.
public sealed class DemoWebApp : ComponentView<DemoMsg>, IWebApp<DemoMsg>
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

    protected override void Render()
    {
        using (Column().Grow().Pad(32).Gap(18).Fill(Colors.Background))
        {
            using (Row().FillWidth().ItemsCenter().Gap(12))
            {
                Text("gpu-cs on WebAssembly (WebGPU)").FontSize(22).Bold();
                Spacer();
                Button(_dark ? "Light" : "Dark", new DemoMsg(MsgToggleTheme), ButtonKind.Ghost);
            }

            Text("Provider-agnostic GpuCs.Web + WebGPU WGSL + Canvas2D text, idle = 0 rAF ticks.")
                .FontSize(13)
                .Muted();

            using (Segmented(label: "View").Accent().SelfStart())
            {
                Segment("Overview", _tab == 0, new DemoMsg(MsgPickTab, 0));
                Segment("Interactive", _tab == 1, new DemoMsg(MsgPickTab, 1));
                Segment("Benchmarks", _tab == 2, new DemoMsg(MsgPickTab, 2));
            }

            using (Card(Axis.Row).Pad(20).Gap(16).ItemsCenter().SelfStart())
            {
                Button("−", new DemoMsg(MsgDecrement)).Label("Decrement");
                Text($"Count: {_count}").FontSize(18).Bold();
                Button("+", new DemoMsg(MsgIncrement), ButtonKind.Primary).Label("Increment");
            }
        }
    }
}
