// A page with a web view that prints how the view's start went, then quits.
public sealed partial class WebApp : App
{
    private readonly WebViewState _web = new("about:blank");
    private double _reportAt = -1;

    [Command]
    private void Report()
    {
        Console.WriteLine($"web view: {_web.Status} {_web.Problem}");
        Context.Quit();
    }

    protected override void Render()
    {
        if (_reportAt < 0)
        {
            _reportAt = Now + 2;
        }

        At(_reportAt, ReportCommand);
        WebView(_web, id: "web").FillWidth().Height(200);
    }
}
