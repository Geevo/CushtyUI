/// <summary>
/// What's being installed: a bar on the tile of an app being updated, and a tile for one on its way, which becomes the
/// app when it's there. Android tells only Java code of an install, so the launcher looks every second or two while
/// it's in front.
/// </summary>
public sealed partial class LauncherApp
{
    private const double RestingLook = 2.5;
    private const double BusyLook = 0.7;

    private readonly List<ShelfApp> _coming = [];
    private NetworkStatus? _network; // null until the first look
    private double _lookAt;
    private bool _readAgain;

    // A thin bar along the foot of the tile.
    private void InstallBar(float progress, TileSize size)
    {
        const float Height = 5;
        float width = size.Width - 28;
        using (Row().Decorative().HitTest(false).Absolute(0, size.Height - 22).Size(size.Width, 22)
            .PadX(14).ItemsCenter().Fill(Slate.WithAlpha(0.72f)))
        {
            using (Row().Size(width, Height).Radius(Height / 2).Fill(White.WithAlpha(0.25f)))
            {
                Box().Size(MathF.Max(Height, width * progress), Height).Radius(Height / 2).Fill(White)
                    .Animate(SpringSpec.Smooth);
            }
        }
    }

    [Command]
    private async void Look()
    {
        _lookAt = double.PositiveInfinity;
        TvNews news = await _source.Look();
        _network = news.Network;
        TakeHomeButton(news.HasHomeButton);
        TakeNotices(news.Notices);
        _lookAt = Now + (news.Installs.Count > 0 ? BusyLook : RestingLook);
        foreach (ShelfApp app in _installed.Concat(_coming))
        {
            app.Progress = news.Installs.FirstOrDefault(install => install.Package == app.Package)?.Progress;
        }

        bool came = false;
        foreach (AppInstall install in news.Installs)
        {
            if (!_installed.Concat(_coming).Any(app => app.Package == install.Package))
            {
                _coming.Add(new ShelfApp(install.Package, install.Name, "Installing")
                {
                    IsComing = true,
                    Progress = install.Progress,
                });
                came = true;
            }
        }

        // One that has stopped is either there now, which reading the apps again finds, or was given up.
        bool stopped = _coming.Exists(app => app.Progress == null);
        if (news.Changed.Count > 0 || stopped)
        {
            _drawn.RemoveWhere(id => news.Changed.Contains(id.Split('/')[0]));
            Read();
        }
        else if (came)
        {
            Arrange();
            KeepFocus();
        }
    }

    // Its tile may have moved to another row, where it's drawn anew: the focus goes with it. A menu open on a tile
    // still there keeps it.
    private void KeepFocus()
    {
        bool choosing = _menuFor != null && Find(_menuFor) != null;
        if (OnHome && !OnButtons && !choosing)
        {
            _menuFor = null;
            Focus(_focused.Length > 0 ? _focused : SettingsButton);
        }
    }

    // Those that have come, from the list just read, said once each; what's still on its way keeps its tile.
    private void TakeArrived(List<ShelfApp> apps)
    {
        foreach (ShelfApp coming in _coming.ToList())
        {
            ShelfApp? arrived = apps.Find(app => app.Package == coming.Package);
            if (arrived == null && coming.Progress != null)
            {
                continue;
            }

            _coming.Remove(coming);
            if (arrived != null)
            {
                _toasts.Show($"{arrived.Name} is ready to open.", NoticeKind.Success);
                _focused = _focused == coming.Id ? arrived.Id : _focused;
            }
        }
    }
}
