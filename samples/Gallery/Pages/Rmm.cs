// RMM: the console a small managed service provider watches all day. 24 devices across six made-up clients report
// their processor and memory every second. Sort and filter the table, pick a device for its live charts, disks and
// activity, and act on it: restart it, wake it, run a script or install its updates, each taking the time it would.
// Alerts come from what the devices do (a server's processor pinned, a disk nearly full, a backup that failed) and
// clear when the cause goes away; acknowledge them to take them off the feed.

using GpuCs;
using GpuCs.Desktop;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.UI;

public sealed partial class GalleryApp
{
    private const int RmHistory = 60, RmAlertMax = 24, RmLogMax = 64;
    private const float FactsInARow = 1300; // a device's four facts share one row from this window width

    private enum RmState : byte { Online, Offline, Restarting, Waking }
    private enum RmAlert : byte { Cpu, Disk, Offline, Backup, Antivirus }
    private enum RmLog : byte { Scan, BackupDone, RestartAsked, Back, WakeAsked, Woke, Script, UpdatesStarted, UpdatesDone }

    private sealed class RmDevice
    {
        public string Name = "", Who = "", Ip = "";
        public int Client, Os, Kind; // kind: 0 desktop, 1 laptop, 2 server
        public float RamGb, DiskGb, Disk2Gb, CpuBase, Cpu, MemBase, Mem, DiskUsed, Disk2Used;
        public int Patches, PatchesStart, Script = -1, Hot;
        public RmState State;
        public double Since, JobEnd; // up since, or offline since; when the job in hand next moves
        public bool Updating, NeedsReboot, Spiky;
        public readonly PlotSeries CpuHist = new(RmHistory), MemHist = new(RmHistory);
    }

    private static readonly string[] RmClients =
        ["Alder & Finch Law", "Bluewater Dental", "Copperline Logistics", "Fernhill School", "Harbour Street Bakery", "Northgate Vets"];
    private static readonly string[] RmOsNames =
        ["Windows 11 Pro", "Windows 10 Pro", "Windows Server 2022", "Windows Server 2019", "Ubuntu 24.04 LTS", "macOS 15"];
    private static readonly string[] RmKinds = ["Desktop", "Laptop", "Server"];
    private static readonly string[] RmFilters = ["All", "Online", "Offline", "With alerts"];
    private static readonly string[] RmScripts = ["Clean up disk", "Flush DNS cache", "Restart print spooler", "Run backup now"];
    private static readonly double[] RmScriptSeconds = [4, 2, 3, 6];
    private static readonly string[] RmAlertNames = ["Processor alert", "Disk alert", "Offline alert", "Backup alert", "Antivirus alert"];

    private RmDevice[]? _rmDev;
    private readonly int[] _rmRows = new int[24];
    private int _rmCount, _rmSel, _rmFilter, _rmSearchVersion;
    private readonly TextEditor _rmSearch = new(32) { KeepsUndo = false };
    private readonly TableState _rmTable = new(new TableColumn("Device", 176, 120), new TableColumn("Client", 164, 90),
        new TableColumn("OS", 146, 80), new TableColumn("Processor", 120, 90), new TableColumn("Memory", 84, 70, Align: TextAlign.End),
        new TableColumn("Disk", 68, 60, Align: TextAlign.End), new TableColumn("Updates", 80, 60, Align: TextAlign.End),
        new TableColumn("Last seen", 96, 80)) { SortColumn = 0, ScrollSideways = true };
    private bool _rmConfirm, _rmMenu;
    private uint _rmRng = 0x2545F491;
    private double _rmStart = -1, _rmClock, _rmNext;

    // Alerts, newest first: what, on which device, how bad, since when, cleared or not.
    private readonly int[] _alId = new int[RmAlertMax], _alDev = new int[RmAlertMax];
    private readonly RmAlert[] _alKind = new RmAlert[RmAlertMax];
    private readonly bool[] _alCritical = new bool[RmAlertMax], _alCleared = new bool[RmAlertMax];
    private readonly double[] _alAt = new double[RmAlertMax];
    private readonly float[] _alArg = new float[RmAlertMax];
    private readonly int[] _alRepeats = new int[RmAlertMax];
    private int _alCount, _alNextId = 1;

    // What happened to each device, a ring of the latest across all of them.
    private readonly int[] _lgDev = new int[RmLogMax], _lgId = new int[RmLogMax];
    private readonly RmLog[] _lgKind = new RmLog[RmLogMax];
    private readonly float[] _lgArg = new float[RmLogMax];
    private readonly double[] _lgAt = new double[RmLogMax];
    private int _lgNext;

    private float RmRand()
    {
        uint x = _rmRng;
        x ^= x << 13;
        x ^= x >> 17;
        x ^= x << 5;
        _rmRng = x;
        return x / 4294967296f;
    }

    private float RmGauss() => MathF.Sqrt(-2 * MathF.Log(RmRand() + 1e-7f)) * MathF.Cos(2 * MathF.PI * RmRand());

    private static RmDevice RmMake(string name, int client, int os, int kind, string who, int host, float ram, float disk, float disk2,
        float cpu, float mem, float used, float used2, int patches) => new()
    {
        Name = name, Client = client, Os = os, Kind = kind, Who = who, Ip = $"10.{10 + client}.0.{host}", RamGb = ram, DiskGb = disk,
        Disk2Gb = disk2, CpuBase = cpu, Cpu = cpu, MemBase = mem, Mem = mem, DiskUsed = used, Disk2Used = used2, Patches = patches,
    };

    private void RmInit()
    {
        _rmDev =
        [
            RmMake("AF-DC-01", 0, 2, 2, "Domain controller", 10, 32, 480, 0, 9, 41, 0.38f, 0, 0),
            RmMake("AF-PARTNER-01", 0, 0, 0, "Eleanor Finch", 21, 16, 512, 0, 12, 58, 0.61f, 0, 0),
            RmMake("AF-PARTNER-03", 0, 0, 1, "Tom Alder", 23, 16, 512, 0, 8, 52, 0.47f, 0, 4),
            RmMake("AF-PARALEGAL-02", 0, 0, 0, "Sana Qureshi", 32, 16, 256, 0, 15, 63, 0.72f, 0, 0),
            RmMake("AF-RECEPTION", 0, 1, 0, "Front desk", 40, 8, 256, 0, 6, 71, 0.55f, 0, 7),
            RmMake("BW-IMAGING-01", 1, 2, 2, "X-ray imaging", 10, 64, 960, 4000, 35, 66, 0.52f, 0.71f, 0),
            RmMake("BW-SURGERY-1", 1, 0, 0, "Surgery 1", 31, 16, 512, 0, 11, 49, 0.33f, 0, 0),
            RmMake("BW-SURGERY-2", 1, 0, 0, "Surgery 2", 32, 16, 512, 0, 10, 47, 0.36f, 0, 0),
            RmMake("BW-FRONT-01", 1, 0, 0, "Reception", 40, 8, 256, 0, 14, 74, 0.62f, 0, 2),
            RmMake("CL-FS-01", 2, 2, 2, "File server", 10, 32, 1920, 0, 18, 55, 0.94f, 0, 0),
            RmMake("CL-WMS-01", 2, 4, 2, "Warehouse system", 11, 32, 480, 0, 27, 62, 0.44f, 0, 3),
            RmMake("CL-DISPATCH-01", 2, 0, 0, "Dispatch", 30, 16, 512, 0, 22, 68, 0.58f, 0, 0),
            RmMake("CL-DRIVER-07", 2, 0, 1, "Marcus Bell", 57, 8, 256, 0, 7, 61, 0.49f, 0, 3),
            RmMake("CL-ACCOUNTS-MAC", 2, 5, 1, "Julia Okafor", 61, 16, 512, 0, 9, 57, 0.66f, 0, 1),
            RmMake("FH-SRV-01", 3, 3, 2, "Domain controller", 10, 32, 960, 0, 12, 48, 0.57f, 0, 0),
            RmMake("FH-LAB-04", 3, 0, 0, "IT lab", 104, 8, 256, 0, 5, 39, 0.41f, 0, 0),
            RmMake("FH-LAB-07", 3, 0, 0, "IT lab", 107, 8, 256, 0, 5, 38, 0.40f, 0, 0),
            RmMake("FH-OFFICE-02", 3, 1, 0, "School office", 22, 8, 256, 0, 13, 76, 0.81f, 0, 12),
            RmMake("FH-HEAD-01", 3, 5, 1, "Head teacher", 25, 16, 512, 0, 8, 54, 0.39f, 0, 0),
            RmMake("HS-POS-01", 4, 1, 0, "Till 1", 20, 8, 128, 0, 4, 46, 0.52f, 0, 0),
            RmMake("HS-OFFICE", 4, 0, 1, "Dee Harbour", 21, 16, 512, 0, 9, 59, 0.44f, 0, 0),
            RmMake("NV-SRV-01", 5, 2, 2, "Practice server", 10, 32, 960, 0, 16, 51, 0.63f, 0, 0),
            RmMake("NV-CONSULT-1", 5, 0, 0, "Consult room 1", 31, 16, 256, 0, 10, 56, 0.48f, 0, 0),
            RmMake("NV-RECEPTION-02", 5, 0, 1, "Reception", 40, 8, 256, 0, 8, 60, 0.57f, 0, 5),
        ];
        _rmDev[5].Spiky = true;
        RmDevice lab = _rmDev[16], reception = _rmDev[23];
        lab.State = reception.State = RmState.Offline;
        lab.Since = -2 * 3600 - 640;
        reception.Since = -3 * 86400 - 5000;

        // A minute of history for each, as if the console had been open all along. The ones offline have none.
        for (int i = 0; i < _rmDev.Length; i++)
        {
            RmDevice d = _rmDev[i];
            d.CpuHist.SetRange(0, 100);
            d.MemHist.SetRange(0, 100);
            if (d.State == RmState.Online) d.Since = -(1 + RmRand() * 20) * 86400;
            for (int k = 0; k < RmHistory; k++)
            {
                RmSample(d, k);
                d.CpuHist.Add(d.State == RmState.Online ? d.Cpu : float.NaN);
                d.MemHist.Add(d.State == RmState.Online ? d.Mem : float.NaN);
            }
        }

        RmRaise(9, RmAlert.Disk, true, 94, -26 * 60);
        RmRaise(23, RmAlert.Offline, false, 0, reception.Since + 900);
        RmRaise(19, RmAlert.Backup, true, 0, -7 * 3600 - 1200);
        RmRaise(16, RmAlert.Offline, false, 0, lab.Since + 900);
        RmRaise(2, RmAlert.Antivirus, false, 6, -50 * 60);
        for (int i = 0; i < _rmDev.Length; i++)
            if (i != 19 && _rmDev[i].State == RmState.Online) RmNote(i, RmLog.BackupDone, 4 + _rmDev[i].DiskGb * _rmDev[i].DiskUsed / 40, -(7 * 3600 - i * 61));
        for (int i = 0; i < _rmDev.Length; i++)
            if (_rmDev[i].State == RmState.Online) RmNote(i, RmLog.Scan, _rmDev[i].Patches, -(3 * 3600 + i * 97));
        _rmSel = 5;
        RmRebuild();
    }

    // One second of a device: its processor wanders about its usual load with the odd burst, its memory drifts.
    // The imaging server renders a scan every minute and a half and pins its processor while it does.
    private void RmSample(RmDevice d, int second)
    {
        float target = d.CpuBase;
        if (d.Spiky && second % 90 is >= 62 and < 76) target = 97;
        else if (RmRand() < 0.03f) target += 30;
        d.Cpu = Math.Clamp(d.Cpu + (target - d.Cpu) * (d.Spiky ? 0.45f : 0.3f) + RmGauss() * (d.Spiky ? 1.5f : 2.5f), 1, 100);
        d.Mem = Math.Clamp(d.Mem + (d.MemBase - d.Mem) * 0.05f + RmGauss() * 0.5f, 5, 99);
    }

    private double RmmNextTick() => _page != Page.Rmm || _rmDev == null ? double.PositiveInfinity : _rmNext;

    private void RmmTick(double now)
    {
        if (_page != Page.Rmm || _rmDev == null || now < _rmNext) return;
        if (_rmStart < 0) _rmStart = now;
        _rmClock = now - _rmStart;
        _rmNext = now + 1;
        int second = (int)_rmClock;
        bool changed = false;
        for (int i = 0; i < _rmDev.Length; i++)
        {
            RmDevice d = _rmDev[i];
            if (d.State == RmState.Online)
            {
                RmSample(d, second);
                RmWatch(i);
            }
            d.CpuHist.Add(d.State == RmState.Online ? d.Cpu : float.NaN);
            d.MemHist.Add(d.State == RmState.Online ? d.Mem : float.NaN);
            if (_rmClock >= d.JobEnd && d.JobEnd > 0) changed |= RmJob(i);
        }
        if (changed) RmRebuild();
    }

    // Raises the processor alert after five seconds pinned, and clears it once the load is back down.
    private void RmWatch(int i)
    {
        RmDevice d = _rmDev![i];
        if (d.Cpu > 90)
        {
            if (++d.Hot == 5 && RmOpen(i, RmAlert.Cpu) < 0) RmRaise(i, RmAlert.Cpu, true, d.Cpu, _rmClock);
        }
        else if (d.Cpu < 70)
        {
            d.Hot = 0;
            RmClear(i, RmAlert.Cpu);
        }
    }

    // The job in hand moves on: a restart or wake finishes, an update installs, a script ends. True when the
    // device came back online, so the table's filters and sort see it.
    private bool RmJob(int i)
    {
        RmDevice d = _rmDev![i];
        d.JobEnd = 0;
        switch (d.State)
        {
            case RmState.Restarting or RmState.Waking:
                bool woke = d.State == RmState.Waking;
                d.State = RmState.Online;
                d.Since = _rmClock;
                d.NeedsReboot = false;
                d.Cpu = 70; // starting up
                d.Mem = d.MemBase * 0.7f;
                RmNote(i, woke ? RmLog.Woke : RmLog.Back, 0, _rmClock);
                RmClear(i, RmAlert.Offline);
                _toasts.Show(woke ? $"{d.Name} is awake." : $"{d.Name} restarted and is back online.", NoticeKind.Success, timeout: 4);
                return true;
        }
        if (d.Updating)
        {
            d.Patches--;
            if (d.Patches > 0)
            {
                d.JobEnd = _rmClock + 0.5 + RmRand() * 1.2; // one or two seconds each
                return false;
            }
            d.Updating = false;
            d.NeedsReboot = d.Os < 4;
            RmNote(i, RmLog.UpdatesDone, d.PatchesStart, _rmClock);
            RmClear(i, RmAlert.Antivirus);
            _toasts.Show(d.NeedsReboot ? $"{d.Name}: {d.PatchesStart} updates installed. Restart to finish." : $"{d.Name}: {d.PatchesStart} updates installed.",
                NoticeKind.Success, timeout: 5);
            return true;
        }
        if (d.Script >= 0)
        {
            int s = d.Script;
            d.Script = -1;
            float arg = 0;
            switch (s)
            {
                case 0:
                    // Temp files, old updates and logs: a few percent of the system disk back.
                    float freed = MathF.Min(d.DiskUsed - 0.2f, 0.05f + RmRand() * 0.03f);
                    arg = freed * d.DiskGb;
                    d.DiskUsed -= freed;
                    if (d.DiskUsed < 0.9f) RmClear(i, RmAlert.Disk);
                    break;
                case 3:
                    arg = 6 + d.DiskGb * d.DiskUsed / 40;
                    RmClear(i, RmAlert.Backup);
                    break;
            }
            RmNote(i, RmLog.Script, s * 100_000 + arg, _rmClock);
            _toasts.Show($"{RmScripts[s]} finished on {d.Name}.", NoticeKind.Success, timeout: 3);
            return true;
        }
        return false;
    }

    private void RmRaise(int dev, RmAlert kind, bool critical, float arg, double at)
    {
        // The same thing again on the same device opens its cleared alert again, at the top, not another one.
        for (int a = 0; a < _alCount; a++)
        {
            if (_alDev[a] != dev || _alKind[a] != kind) continue;
            _alCleared[a] = false;
            _alAt[a] = at;
            _alArg[a] = arg;
            _alRepeats[a]++;
            RmSortAlerts();
            if (_rmFilter == 3) RmRebuild();
            return;
        }
        int n = Math.Min(_alCount, RmAlertMax - 1);
        // Newest first: the older ones move down one, and the oldest goes when the feed is full.
        for (int a = n; a > 0; a--)
        {
            _alId[a] = _alId[a - 1];
            _alDev[a] = _alDev[a - 1];
            _alKind[a] = _alKind[a - 1];
            _alCritical[a] = _alCritical[a - 1];
            _alCleared[a] = _alCleared[a - 1];
            _alAt[a] = _alAt[a - 1];
            _alArg[a] = _alArg[a - 1];
            _alRepeats[a] = _alRepeats[a - 1];
        }
        _alId[0] = _alNextId++;
        _alDev[0] = dev;
        _alKind[0] = kind;
        _alCritical[0] = critical;
        _alCleared[0] = false;
        _alAt[0] = at;
        _alArg[0] = arg;
        _alRepeats[0] = 0;
        _alCount = n + 1;
        RmSortAlerts(); // the seeded ones arrive out of order
        if (_rmFilter == 3) RmRebuild();
    }

    private void RmSortAlerts()
    {
        for (int a = 1; a < _alCount; a++)
            for (int b = a; b > 0 && _alAt[b] > _alAt[b - 1]; b--) RmSwapAlerts(b, b - 1);
    }

    private void RmSwapAlerts(int a, int b)
    {
        (_alId[a], _alId[b]) = (_alId[b], _alId[a]);
        (_alDev[a], _alDev[b]) = (_alDev[b], _alDev[a]);
        (_alKind[a], _alKind[b]) = (_alKind[b], _alKind[a]);
        (_alCritical[a], _alCritical[b]) = (_alCritical[b], _alCritical[a]);
        (_alCleared[a], _alCleared[b]) = (_alCleared[b], _alCleared[a]);
        (_alAt[a], _alAt[b]) = (_alAt[b], _alAt[a]);
        (_alArg[a], _alArg[b]) = (_alArg[b], _alArg[a]);
        (_alRepeats[a], _alRepeats[b]) = (_alRepeats[b], _alRepeats[a]);
    }

    // The alert of this kind on this device that hasn't cleared, or -1.
    private int RmOpen(int dev, RmAlert kind)
    {
        for (int a = 0; a < _alCount; a++)
            if (_alDev[a] == dev && _alKind[a] == kind && !_alCleared[a]) return a;
        return -1;
    }

    private void RmClear(int dev, RmAlert kind)
    {
        int a = RmOpen(dev, kind);
        if (a < 0) return;
        _alCleared[a] = true;
        if (_rmFilter == 3) RmRebuild();
    }

    private void RmAck(int id)
    {
        for (int a = 0; a < _alCount; a++)
        {
            if (_alId[a] != id) continue;
            for (int b = a; b < _alCount - 1; b++) RmSwapAlerts(b, b + 1);
            _alCount--;
            break;
        }
        if (_rmFilter == 3) RmRebuild();
    }

    private bool RmHasAlert(int dev)
    {
        for (int a = 0; a < _alCount; a++)
            if (_alDev[a] == dev && !_alCleared[a]) return true;
        return false;
    }

    private int RmAlertsOpen(bool critical)
    {
        int n = 0;
        for (int a = 0; a < _alCount; a++)
            if (!_alCleared[a] && _alCritical[a] == critical) n++;
        return n;
    }

    private void RmNote(int dev, RmLog kind, float arg, double at)
    {
        int k = _lgNext % RmLogMax;
        _lgDev[k] = dev;
        _lgKind[k] = kind;
        _lgArg[k] = arg;
        _lgAt[k] = at;
        _lgId[k] = ++_lgNext;
    }

    // The table's rows: the devices that pass the filter and the search, in the column's order.
    private void RmRebuild()
    {
        RmDevice[] dev = _rmDev!;
        ReadOnlySpan<char> q = _rmSearch.Text.Trim();
        int n = 0;
        for (int i = 0; i < dev.Length; i++)
        {
            RmDevice d = dev[i];
            bool pass = _rmFilter switch
            {
                1 => d.State == RmState.Online,
                2 => d.State != RmState.Online,
                3 => RmHasAlert(i),
                _ => true,
            };
            if (pass && q.Length > 0)
                pass = d.Name.AsSpan().Contains(q, StringComparison.OrdinalIgnoreCase) || d.Who.AsSpan().Contains(q, StringComparison.OrdinalIgnoreCase)
                    || RmClients[d.Client].AsSpan().Contains(q, StringComparison.OrdinalIgnoreCase);
            if (pass) _rmRows[n++] = i;
        }
        _rmCount = n;
        for (int a = 1; a < n; a++)
            for (int b = a; b > 0 && RmCompare(_rmRows[b], _rmRows[b - 1]) < 0; b--) (_rmRows[b], _rmRows[b - 1]) = (_rmRows[b - 1], _rmRows[b]);
        _rmTable.Reset(n);
        int r = Array.IndexOf(_rmRows, _rmSel, 0, n);
        if (r >= 0)
        {
            _rmTable.Select(r);
            _rmTable.FocusRow = _rmTable.Anchor = r;
        }
    }

    private int RmCompare(int a, int b)
    {
        RmDevice x = _rmDev![a], y = _rmDev[b];
        int c = _rmTable.SortColumn switch
        {
            1 => string.CompareOrdinal(RmClients[x.Client], RmClients[y.Client]),
            2 => string.CompareOrdinal(RmOsNames[x.Os], RmOsNames[y.Os]),
            3 => RmCpuKey(x).CompareTo(RmCpuKey(y)),
            4 => RmMemKey(x).CompareTo(RmMemKey(y)),
            5 => x.DiskUsed.CompareTo(y.DiskUsed),
            6 => x.Patches.CompareTo(y.Patches),
            7 => RmSeenKey(x).CompareTo(RmSeenKey(y)),
            _ => 0,
        };
        if (c == 0) c = string.CompareOrdinal(x.Name, y.Name);
        return _rmTable.SortDescending ? -c : c;
    }

    private static float RmCpuKey(RmDevice d) => d.State == RmState.Online ? d.Cpu : -1;
    private static float RmMemKey(RmDevice d) => d.State == RmState.Online ? d.Mem : -1;
    private double RmSeenKey(RmDevice d) => d.State == RmState.Offline ? _rmClock - d.Since : 0;

    private static ReadOnlySpan<char> RmAgo(Span<char> b, double seconds)
    {
        if (seconds < 60) return "just now";
        int n;
        if (seconds < 3600) b.TryWrite($"{(int)(seconds / 60)} min ago", out n);
        else if (seconds < 86400) b.TryWrite($"{(int)(seconds / 3600)} h ago", out n);
        else b.TryWrite($"{(int)(seconds / 86400)} d ago", out n);
        return b[..n];
    }

    private static ColorF RmLoad(Theme t, float pct) => pct >= 90 ? t.Error : pct >= 75 ? t.Warning : t.Accent;

    private ColorF RmDot(Theme t, int i)
    {
        RmDevice d = _rmDev![i];
        if (d.State != RmState.Online) return d.State == RmState.Offline ? t.MutedText.WithAlpha(0.6f) : t.Accent;
        for (int a = 0; a < _alCount; a++)
            if (_alDev[a] == i && !_alCleared[a] && _alCritical[a]) return t.Error;
        return RmHasAlert(i) ? t.Warning : t.Success;
    }

    private void RmmPage(Ui<Msg> ui)
    {
        if (_rmDev == null) RmInit();
        Theme t = ui.Theme;
        Header(ui, "SHOWCASE", "RMM",
            "The console a managed service provider watches all day: 24 devices at six made-up clients, each reporting every second. Sort and filter the table, pick a device for its live charts, then restart it, wake it, run a script or install its updates. Alerts come from what the devices do and clear when the cause goes away.");
        RmSummary(ui, 2, t);
        RmDevices(ui, 3, t);
        using (ui.Row().Key(4).FillWidth().Gap(20).AlignItems(Align.Stretch).Begin())
        {
            RmDetail(ui, 1, t);
            RmAlerts(ui, 2, t);
        }
        if (_rmConfirm)
        {
            Span<char> title = stackalloc char[48];
            ui.Confirm(Format(title, $"Restart {_rmDev![_rmSel].Name}?"),
                "Whoever is using it gets a minute's warning, then it restarts. It's back in about ten seconds.", "Restart",
                new Msg(Act.RmRestartYes), new Msg(Act.RmRestartNo)).Key(5);
        }
    }

    private void RmSummary(Ui<Msg> ui, int key, Theme t)
    {
        RmDevice[] dev = _rmDev!;
        int online = 0, patched = 0, waiting = 0, behind = 0, backups = 0;
        for (int i = 0; i < dev.Length; i++)
        {
            RmDevice d = dev[i];
            if (d.State == RmState.Online) online++;
            if (d.Patches == 0) patched++;
            else { waiting += d.Patches; behind++; }
            if (RmOpen(i, RmAlert.Backup) < 0) backups++;
        }
        int critical = RmAlertsOpen(true), warnings = RmAlertsOpen(false);
        using (ui.Grid().Key(key).FillWidth().Columns(ui.ByWidth(Wide, 2, 4)).Gap(20).Begin())
        {
            using (SummaryTile(ui, 1, t, "Devices"))
            {
                ui.Text($"{online} online").Key(2).FontSize(28).Bold();
                ui.Text($"of {dev.Length} · {dev.Length - online} not responding").Key(3).FontSize(Look.Small).Wrap().TextColor(t.MutedText);
            }
            using (SummaryTile(ui, 2, t, "Alerts"))
            {
                ui.Text($"{critical + warnings} open").Key(2).FontSize(28).Bold().TextColor(critical > 0 ? t.Error : warnings > 0 ? t.Warning : t.Success)
                    .Animate(t.Spring);
                ui.Text($"{critical} critical · {warnings} {(warnings == 1 ? "warning" : "warnings")}").Key(3).FontSize(Look.Small).Wrap().TextColor(t.MutedText);
            }
            using (SummaryTile(ui, 3, t, "Patching"))
            {
                ui.Text($"{patched * 100 / dev.Length}%").Key(2).FontSize(28).Bold();
                if (waiting == 0) ui.Text("Every device is up to date").Key(3).FontSize(Look.Small).Wrap().TextColor(t.MutedText);
                else ui.Text($"up to date · {waiting} updates waiting on {behind} {(behind == 1 ? "device" : "devices")}").Key(3).FontSize(Look.Small).Wrap().TextColor(t.MutedText);
            }
            using (SummaryTile(ui, 4, t, "Backups"))
            {
                ui.Text($"{backups} of {dev.Length}").Key(2).FontSize(28).Bold();
                ui.Text("Last night at 01:00").Key(3).FontSize(Look.Small).Wrap().TextColor(t.MutedText);
            }
        }
    }

    private void RmDevices(Ui<Msg> ui, int key, Theme t)
    {
        using (ui.Column().Key(key).FillWidth().Height(480).Radius(Look.CardRadius).Fill(t.Surface).Border(1, t.Border).Clip().Begin())
        {
            using (ui.Row().Key(1).FillWidth().Padding(14, 10).Gap(12).AlignItems(Align.Center).Begin())
            {
                ui.Text("Devices").Key(1).FontSize(Look.Lead).Bold();
                ui.Text($"{_rmCount} shown").Key(2).FontSize(Look.Caption).TextColor(t.MutedText).Grow();
                using (ui.Segmented().Key(3).Label("Show").Begin())
                    for (int f = 0; f < RmFilters.Length; f++)
                        ui.Segment(_rmFilter == f, new Msg(Act.RmFilter, f), RmFilters[f]).Key(f + 1);
                using (ui.Row().Key(4).Width(230).Height(36).Gap(8).AlignItems(Align.Center).Padding(10, 0).Radius(Look.ControlRadius)
                    .Fill(t.Field).Border(1, t.FieldBorder).RingsFocus().Begin())
                {
                    ui.Icon(Look.Search).Key(1).Size(16, 16).TextColor(t.MutedText).Role(Role.Decoration);
                    ui.TextField(_rmSearch, "Device, client or user").Key("rm-search").Grow().Fill(ColorF.Transparent).Border(0, ColorF.Transparent)
                        .Padding(0, 6).Label("Search devices").OnChange(new Msg(Act.RmSearch));
                }
            }
            ui.Box().Key(2).FillWidth().Height(1).Fill(t.Border).Role(Role.Decoration);
            using (ui.Column().Key(3).FillWidth().Grow().Fill(t.Background).Begin())
            {
                using (ChildScope<Msg> rows = ui.Table(_rmTable, _rmCount, new Msg(Act.RmTable)).Key("rm-table").Label("Devices").Begin())
                    for (int r = rows.First; r < rows.End; r++) RmRow(ui, t, r);
                if (_rmCount == 0)
                    ui.Text("No device matches.").Key(2).Absolute(0, 70).FillWidth().TextAlign(TextAlign.Center).TextColor(t.MutedText);
            }
        }
    }

    private void RmRow(Ui<Msg> ui, Theme t, int r)
    {
        int i = _rmRows[r];
        RmDevice d = _rmDev![i];
        bool on = d.State == RmState.Online;
        // Muted text on a selected row reads on the selection, not the page.
        ColorF muted = t.Readable(t.MutedText, _rmTable.IsSelected(r) ? t.Selection : default);
        using (ui.TableRow(_rmTable, r).Begin())
        {
            using (ui.Row().Key(1).Gap(10).AlignItems(Align.Center).Begin())
            {
                ui.Box().Key(1).Size(8, 8).Radius(4).Fill(RmDot(t, i)).Role(Role.Decoration);
                ui.Text(d.Name).Key(2).Bold().Ellipsis().Grow();
            }
            ui.Text(RmClients[d.Client]).Key(2).TextColor(muted);
            ui.Text(RmOsNames[d.Os]).Key(3).TextColor(muted);
            if (on)
                using (ui.Row().Key(4).Gap(8).AlignItems(Align.Center).Begin())
                {
                    using (ui.Box().Key(1).Size(52, 6).Radius(3).Fill(t.Track).Clip().Role(Role.Decoration).Begin())
                        ui.Box().Key(1).Size(MathF.Max(3, 52 * d.Cpu / 100), 6).Radius(3).Fill(RmLoad(t, d.Cpu));
                    ui.Text($"{d.Cpu:0}%").Key(2);
                }
            else ui.Text("—").Key(4).TextColor(muted);
            if (on) ui.Text($"{d.Mem:0}%").Key(5);
            else ui.Text("—").Key(5).TextColor(muted);
            ui.Text($"{d.DiskUsed * 100:0}%").Key(6).TextColor(d.DiskUsed >= 0.9f ? t.Error : t.Text);
            if (d.Patches == 0) ui.Text("None").Key(7).TextColor(muted);
            else ui.Text($"{d.Patches}").Key(7).TextColor(t.Warning).Bold();
            switch (d.State)
            {
                case RmState.Online: ui.Text("Now").Key(8).TextColor(muted); break;
                case RmState.Restarting: ui.Text("Restarting…").Key(8).TextColor(t.AccentText); break;
                case RmState.Waking: ui.Text("Waking…").Key(8).TextColor(t.AccentText); break;
                default:
                    Span<char> b = stackalloc char[24];
                    ui.Text(RmAgo(b, _rmClock - d.Since)).Key(8).TextColor(muted);
                    break;
            }
        }
    }

    // The device picked in the table: who it is, what it's doing, its charts, disks and what happened to it.
    private void RmDetail(Ui<Msg> ui, int key, Theme t)
    {
        RmDevice d = _rmDev![_rmSel];
        bool on = d.State == RmState.Online, busy = d.Updating || d.Script >= 0;
        using (ui.Column().Key(key).Share().Gap(18).Padding(20).Radius(Look.CardRadius).Fill(t.Surface).Border(1, t.Border)
            .Role(Role.Group).Label("Device").Begin())
        {
            using (ui.Row().Key(1).FillWidth().Gap(14).AlignItems(Align.Center).Begin())
            {
                using (ui.Box().Key(1).Size(44, 44).Radius(12).Fill(t.Accent.WithAlpha(0.14f)).Center().Role(Role.Decoration).Begin())
                    ui.Icon(d.Kind == 2 ? Look.Server : d.Kind == 1 ? Look.Laptop : Look.Monitor).Key(1).Size(22, 22).TextColor(t.AccentText);
                using (ui.Column().Key(2).Gap(3).Grow().Begin())
                {
                    ui.Text(d.Name).Key(1).FontSize(Look.Lead + 2).Bold();
                    ui.Text($"{RmClients[d.Client]} · {d.Who}").Key(2).FontSize(Look.Small).Wrap().TextColor(t.MutedText);
                }
                RmPill(ui, 3, t, d);
            }
            using (ui.Row().Key(2).FillWidth().Gap(8).AlignItems(Align.Center).WrapItems().Begin())
            {
                if (d.State == RmState.Offline)
                {
                    bool wakes = d.Kind != 1;
                    ui.Button(new Msg(Act.RmWake), "Wake").Key(1).Disabled(!wakes)
                        .Tooltip(wakes ? "Send a wake-on-LAN packet from another device on its network" : "Laptops don't wake over the network");
                }
                else ui.Button(new Msg(Act.RmRestart), "Restart").Key(2).Disabled(!on || busy);
                using (ui.Row().Key(3).Gap(6).Padding(12, 0).Height(36).Radius(Look.ControlRadius).AlignItems(Align.Center).Border(1, t.FieldBorder)
                    .HoverFill(t.Hover).PressedFill(t.Pressed).OnClick(new Msg(_rmMenu ? Act.RmMenuClose : Act.RmMenu)).Disabled(!on || busy)
                    .Role(Role.Button).Label("Run script").Expanded(_rmMenu).Begin())
                {
                    ui.Text("Run script").Key(1).Role(Role.Decoration);
                    ui.Icon(Look.Chevron).Key(2).Size(14, 14).Rotate(90).TextColor(t.MutedText).Role(Role.Decoration);
                    if (_rmMenu)
                        using (ui.Menu().Key(3).OnDismiss(new Msg(Act.RmMenuClose)).Label("Scripts").Begin())
                            for (int s = 0; s < RmScripts.Length; s++)
                                ui.MenuItem(new Msg(Act.RmScript, s), RmScripts[s]).Key(s + 1).Disabled(s == 2 && d.Os >= 4);
                }
                if (d.Patches > 0 && !d.Updating)
                {
                    Span<char> label = stackalloc char[32];
                    ui.Button(new Msg(Act.RmUpdates), d.Patches == 1 ? "Install 1 update" : Format(label, $"Install {d.Patches} updates"), ButtonKind.Primary)
                        .Key(4).Disabled(!on || busy);
                }
                if (d.NeedsReboot)
                    using (ui.Row().Key(5).Gap(6).Padding(10, 6).Radius(8).Fill(t.Warning.WithAlpha(0.14f)).AlignItems(Align.Center).Begin())
                    {
                        ui.Icon(Look.Revert).Key(1).Size(14, 14).TextColor(t.Warning).Role(Role.Decoration);
                        ui.Text("Restart to finish installing").Key(2).FontSize(Look.Small).TextColor(t.Warning);
                    }
            }
            RmJobLine(ui, 3, t, d);
            // The operating system is the longest fact ("Windows Server 2022"): its column is the widest.
            // Two to a row until the window has room for four, wider than the rest of the page needs.
            Element<Msg> facts = ui.Below(FactsInARow) ? ui.Grid().Columns(Track.Fr(1), Track.Fr(1)) : ui.Grid().Columns(Track.Fr(1.6f), Track.Fr(1.1f), Track.Fr(1), Track.Fr(1.1f));
            using (facts.Key(4).FillWidth().Gap(16).Begin())
            {
                using (RmFact(ui, 1, t, "Operating system")) ui.Text(RmOsNames[d.Os]).Key(2).Wrap();
                using (RmFact(ui, 2, t, "IP address")) ui.Text(d.Ip).Key(2);
                using (RmFact(ui, 3, t, on ? "Up for" : "Offline for"))
                {
                    double s = on ? _rmClock - d.Since : d.State == RmState.Offline ? _rmClock - d.Since : 0;
                    if (d.State is RmState.Restarting or RmState.Waking) ui.Text("Starting up").Key(2);
                    else if (s < 3600) ui.Text($"{(int)(s / 60)} min").Key(2);
                    else if (s < 86400) ui.Text($"{(int)(s / 3600)} h {(int)(s % 3600 / 60)} min").Key(2);
                    else ui.Text($"{(int)(s / 86400)} d {(int)(s % 86400 / 3600)} h").Key(2);
                }
                using (RmFact(ui, 4, t, "Hardware")) ui.Text($"{RmKinds[d.Kind]}, {d.RamGb:0} GB").Key(2);
            }
            using (ui.Row().Key(5).FillWidth().Gap(16).Begin())
            {
                RmChart(ui, 1, t, d, d.CpuHist, "Processor", "Processor, the last minute", on ? d.Cpu : float.NaN);
                RmChart(ui, 2, t, d, d.MemHist, "Memory", "Memory, the last minute", on ? d.Mem : float.NaN);
            }
            using (ui.Row().Key(6).FillWidth().Gap(24).AlignItems(Align.Start).Begin())
            {
                using (ui.Column().Key(1).Share().Gap(12).Begin())
                {
                    ui.Text("Disks").Key(1).FontSize(Look.Caption).Bold().TextColor(t.MutedText);
                    RmVolume(ui, 2, t, "C:", d.DiskUsed, d.DiskGb);
                    if (d.Disk2Gb > 0) RmVolume(ui, 3, t, "D:", d.Disk2Used, d.Disk2Gb);
                }
                using (ui.Column().Key(2).Share().Gap(10).Begin())
                {
                    ui.Text("Activity").Key(1).FontSize(Look.Caption).Bold().TextColor(t.MutedText);
                    using (ui.Column().Key(2).FillWidth().Gap(8).Animate(t.Spring).Role(Role.List).Label("Activity").Begin())
                    {
                        int shown = 0;
                        for (int n = 1; n <= RmLogMax && shown < 4; n++)
                        {
                            int k = ((_lgNext - n) % RmLogMax + RmLogMax) % RmLogMax;
                            if (_lgId[k] == 0 || _lgNext - n < 0) break;
                            if (_lgDev[k] != _rmSel) continue;
                            RmLogLine(ui, t, k);
                            shown++;
                        }
                    }
                }
            }
        }
    }

    private static void RmPill(Ui<Msg> ui, int key, Theme t, RmDevice d)
    {
        ColorF c = d.State switch { RmState.Online => t.Success, RmState.Offline => t.MutedText, _ => t.Accent };
        using (ui.Row().Key(key).Gap(7).Padding(11, 5).Radius(14).Fill(c.WithAlpha(0.14f)).AlignItems(Align.Center).Animate(t.Spring).Begin())
        {
            ui.Box().Key(1).Size(8, 8).Radius(4).Fill(c).Role(Role.Decoration);
            ui.Text(d.State switch { RmState.Online => "Online", RmState.Offline => "Offline", RmState.Restarting => "Restarting", _ => "Waking" })
                .Key(2).FontSize(Look.Small).Bold().TextColor(t.Readable(c, c.WithAlpha(0.14f)));
        }
    }

    // What the device is doing now, if anything: a restart, an update, a script.
    private void RmJobLine(Ui<Msg> ui, int key, Theme t, RmDevice d)
    {
        bool waiting = d.State is RmState.Restarting or RmState.Waking;
        if (!waiting && !d.Updating && d.Script < 0) return;
        using (ui.Column().Key(key).FillWidth().Gap(8).Padding(14, 12).Radius(10).Fill(t.Accent.WithAlpha(0.08f)).Border(1, t.Accent.WithAlpha(0.25f)).Begin())
        {
            using (ui.Row().Key(1).Gap(10).AlignItems(Align.Center).Begin())
            {
                ui.Spinner().Key(1).Size(16, 16).Label("Working");
                if (d.State == RmState.Restarting) ui.Text("Restarting. It reports in again once Windows is up.").Key(2).FontSize(Look.Small);
                else if (d.State == RmState.Waking) ui.Text("Wake packet sent. Waiting for it to start.").Key(2).FontSize(Look.Small);
                else if (d.Updating) ui.Text($"Installing update {d.PatchesStart - d.Patches + 1} of {d.PatchesStart}").Key(2).FontSize(Look.Small);
                else ui.Text($"Running {RmScripts[d.Script]}…").Key(2).FontSize(Look.Small);
            }
            if (d.Updating) ui.Progress((d.PatchesStart - d.Patches) / (float)d.PatchesStart).Key(2).FillWidth().Label("Updates installed");
        }
    }

    private static ChildScope<Msg> RmFact(Ui<Msg> ui, int key, Theme t, string name)
    {
        ChildScope<Msg> fact = ui.Column().Key(key).Gap(4).Role(Role.Group).Label(name).Begin();
        ui.Text(name).Key(1).FontSize(Look.Caption).TextColor(t.MutedText);
        return fact;
    }

    private static void RmChart(Ui<Msg> ui, int key, Theme t, RmDevice d, PlotSeries series, string name, string label, float now)
    {
        ColorF tone = float.IsNaN(now) ? t.MutedText : RmLoad(t, now);
        using (ui.Column().Key(key).Share().Gap(8).Padding(14, 12).Radius(10).Border(1, t.Border).Begin())
        {
            using (ui.Row().Key(1).FillWidth().AlignItems(Align.Center).Begin())
            {
                ui.Text(name).Key(1).FontSize(Look.Caption).Bold().TextColor(t.MutedText).Grow();
                if (float.IsNaN(now)) ui.Text("No data").Key(2).FontSize(Look.Small).TextColor(t.MutedText);
                else ui.Text($"{now:0}%").Key(2).Bold().TextColor(t.Readable(tone)).Animate(t.Spring);
            }
            using (ui.Box().Key(2).FillWidth().Height(96).Clip().Snap().Begin())
            {
                for (int k = 1; k <= 3; k++)
                    ui.Box().Key(10 + k).Absolute(0, 24 * k).FillWidth().Height(1).Fill(t.Border.WithAlpha(0.6f)).Role(Role.Decoration);
                ui.Plot(series, 1.75f, t.IsDark ? 0.3f : 0.2f).Key(1).Absolute(0, 0).FillWidth().Height(96).TextColor(tone).Animate(t.Spring).Label(label);
            }
            using (ui.Row().Key(3).FillWidth().Begin())
            {
                ui.Text("60 s ago").Key(1).FontSize(Look.Caption).TextColor(t.MutedText).Grow();
                ui.Text("Now").Key(2).FontSize(Look.Caption).TextColor(t.MutedText);
            }
        }
    }

    private static void RmVolume(Ui<Msg> ui, int key, Theme t, string name, float used, float size)
    {
        ColorF c = used >= 0.9f ? t.Error : used >= 0.8f ? t.Warning : t.Accent;
        using (ui.Column().Key(key).FillWidth().Gap(6).Role(Role.Group).Label(name).Begin())
        {
            using (ui.Row().Key(1).FillWidth().Begin())
            {
                ui.Text(name).Key(1).Bold().Grow();
                if (size >= 1000)
                    ui.Text($"{used * size / 1000:0.0} of {size / 1000:0.0} TB").Key(2).FontSize(Look.Small).TextColor(t.MutedText);
                else ui.Text($"{used * size:0} of {size:0} GB").Key(2).FontSize(Look.Small).TextColor(t.MutedText);
            }
            using (ui.Row().Key(2).FillWidth().Height(8).Radius(4).Fill(t.Track).Clip().Role(Role.Decoration).Begin())
            {
                ui.Box().Key(1).Share(used).FillHeight().Radius(4).Fill(c);
                ui.Box().Key(2).Share(1 - used);
            }
        }
    }

    private void RmLogLine(Ui<Msg> ui, Theme t, int k)
    {
        float arg = _lgArg[k];
        Span<char> b = stackalloc char[24];
        using (ui.Row().Key(1000 + _lgId[k]).FillWidth().Gap(10).AlignItems(Align.Start).Begin())
        {
            using (ui.Box().Key(1).Size(6, 18).Center().Role(Role.Decoration).Begin())
                ui.Box().Key(1).Size(6, 6).Radius(3).Fill(_lgKind[k] is RmLog.Back or RmLog.Woke or RmLog.UpdatesDone ? t.Success : t.Border);
            using (ui.Column().Key(2).Grow().Gap(2).Begin())
            {
                switch (_lgKind[k])
                {
                    case RmLog.Scan when arg == 0: ui.Text("Patch scan: up to date").Key(1).FontSize(Look.Small).Wrap(); break;
                    case RmLog.Scan: ui.Text($"Patch scan: {arg:0} updates available").Key(1).FontSize(Look.Small).Wrap(); break;
                    case RmLog.BackupDone: ui.Text($"Backup finished, {arg:0.0} GB").Key(1).FontSize(Look.Small).Wrap(); break;
                    case RmLog.RestartAsked: ui.Text("Restart sent by you").Key(1).FontSize(Look.Small).Wrap(); break;
                    case RmLog.Back: ui.Text("Back online after a restart").Key(1).FontSize(Look.Small).Wrap(); break;
                    case RmLog.WakeAsked: ui.Text("Wake sent by you").Key(1).FontSize(Look.Small).Wrap(); break;
                    case RmLog.Woke: ui.Text("Woke up and reported in").Key(1).FontSize(Look.Small).Wrap(); break;
                    case RmLog.UpdatesStarted: ui.Text($"Installing {arg:0} updates, sent by you").Key(1).FontSize(Look.Small).Wrap(); break;
                    case RmLog.UpdatesDone: ui.Text($"Installed {arg:0} updates").Key(1).FontSize(Look.Small).Wrap(); break;
                    case RmLog.Script:
                        int s = (int)(arg / 100_000);
                        float v = arg - s * 100_000;
                        switch (s)
                        {
                            case 0: ui.Text($"Clean up disk: {v:0.0} GB freed").Key(1).FontSize(Look.Small).Wrap(); break;
                            case 3: ui.Text($"Run backup now: {v:0.0} GB backed up").Key(1).FontSize(Look.Small).Wrap(); break;
                            default: ui.Text($"{RmScripts[s]}: done").Key(1).FontSize(Look.Small).Wrap(); break;
                        }
                        break;
                }
                ui.Text(RmAgo(b, _rmClock - _lgAt[k])).Key(2).FontSize(Look.Caption).TextColor(t.MutedText);
            }
        }
    }

    // The alerts feed: newest first. Click one to show its device; the tick acknowledges it.
    private void RmAlerts(Ui<Msg> ui, int key, Theme t)
    {
        using (ui.Column().Key(key).Width(340).Gap(12).Padding(new Edges(16, 18, 16, 16)).Radius(Look.CardRadius).Fill(t.Surface).Border(1, t.Border)
            .Role(Role.Group).Label("Alerts").Begin())
        {
            using (ui.Row().Key(1).FillWidth().Gap(8).AlignItems(Align.Center).Begin())
            {
                // The badge counts what still needs looking at, as the summary does; cleared ones wait to be acknowledged.
                int open = 0;
                for (int a = 0; a < _alCount; a++) if (!_alCleared[a]) open++;
                ui.Text("Alerts").Key(1).FontSize(Look.Lead).Bold();
                ui.Text($"{open}").Key(2).FontSize(Look.Caption).Bold().Padding(7, 2).Radius(9)
                    .Fill(open == 0 ? t.Track : t.Error.WithAlpha(0.16f)).TextColor(open == 0 ? t.MutedText : t.Readable(t.Error, t.Error.WithAlpha(0.16f)))
                    .Tooltip("Open alerts");
                ui.Spacer().Key(3);
                ui.Button(new Msg(Act.RmAckAll), "Acknowledge all").Key(4).Disabled(_alCount == 0);
            }
            using (ui.Column().Key(2).FillWidth().Grow().MinHeight(200).Gap(8).Scroll().Animate(t.Spring).Role(Role.List).Label("Alerts").Begin())
            {
                for (int a = 0; a < _alCount; a++) RmAlertRow(ui, t, a);
                if (_alCount == 0)
                    using (ui.Column().Key(1).FillWidth().Padding(0, 40).Gap(8).AlignItems(Align.Center).Begin())
                    {
                        ui.Icon(Look.Check).Key(1).Size(28, 28).TextColor(t.Success).Role(Role.Decoration);
                        ui.Text("All clear").Key(2).Bold();
                        ui.Text("New alerts show up here.").Key(3).FontSize(Look.Small).TextColor(t.MutedText);
                    }
            }
        }
    }

    private void RmAlertRow(Ui<Msg> ui, Theme t, int a)
    {
        RmDevice d = _rmDev![_alDev[a]];
        bool cleared = _alCleared[a];
        ColorF c = cleared ? t.Success : _alCritical[a] ? t.Error : t.Warning;
        float arg = _alArg[a];
        Span<char> b = stackalloc char[24];
        using (ui.Row().Key(10_000 + _alId[a]).FillWidth().Gap(10).Padding(10, 10).Radius(10).AlignItems(Align.Start)
            .Fill(_alDev[a] == _rmSel ? t.Selection : ColorF.Transparent).HoverFill(_alDev[a] == _rmSel ? t.Selection : t.Hover)
            .Border(1, t.Border).OnClick(new Msg(Act.RmAlertOpen, _alDev[a])).Transition(Transition.Slide(TransitionEdge.Right)).Role(Role.ListItem).Label(RmAlertNames[(int)_alKind[a]]).Begin())
        {
            ui.Box().Key(1).Size(4, 36).Radius(2).Fill(c).Role(Role.Decoration);
            using (ui.Column().Key(2).Grow().Gap(3).Begin())
            {
                switch (_alKind[a])
                {
                    case RmAlert.Cpu: ui.Text("Processor above 90%").Key(1).Bold().Wrap(); break;
                    case RmAlert.Disk: ui.Text($"Disk C: {arg:0}% full").Key(1).Bold().Wrap(); break;
                    case RmAlert.Offline: ui.Text("Not responding").Key(1).Bold().Wrap(); break;
                    case RmAlert.Backup: ui.Text("Backup failed: destination unreachable").Key(1).Bold().Wrap(); break;
                    default: ui.Text($"Antivirus definitions {arg:0} days old").Key(1).Bold().Wrap(); break;
                }
                ui.Text($"{d.Name} · {RmAgo(b, _rmClock - _alAt[a])}").Key(2).FontSize(Look.Small).TextColor(t.MutedText);
                if (cleared) ui.Text("Cleared").Key(3).FontSize(Look.Caption).Bold().TextColor(t.Success);
                else if (_alRepeats[a] > 0)
                    (_alRepeats[a] == 1 ? ui.Text("Back again") : ui.Text($"Back again, {_alRepeats[a] + 1} times now")).Key(3).FontSize(Look.Caption).Bold().TextColor(c);
            }
            IconButton(ui, 3, Look.Check, "Acknowledge", t.MutedText, new Msg(Act.RmAck, _alId[a]));
        }
    }

    private void UpdateRmm(UiContext ctx, Msg msg)
    {
        if (_rmDev == null) return;
        RmDevice d = _rmDev[_rmSel];
        switch (msg.Action)
        {
            case Act.RmFilter:
                _rmFilter = msg.Id;
                RmRebuild();
                break;
            case Act.RmSearch:
                if (_rmSearchVersion == _rmSearch.TextVersion) break;
                _rmSearchVersion = _rmSearch.TextVersion;
                RmRebuild();
                break;
            case Act.RmTable:
                switch (_rmTable.Action)
                {
                    case TableAction.Sort: RmRebuild(); break;
                    case TableAction.Select or TableAction.Activate:
                        int r = _rmTable.FocusRow;
                        if ((uint)r >= (uint)_rmCount) break;
                        // One device at a time: the panel below shows it.
                        _rmTable.ClearSelection();
                        _rmTable.Select(r);
                        if (_rmSel != _rmRows[r])
                        {
                            _rmSel = _rmRows[r];
                            _rmMenu = false;
                        }
                        break;
                }
                break;
            case Act.RmAlertOpen:
                _rmSel = msg.Id;
                _rmMenu = false;
                if (Array.IndexOf(_rmRows, _rmSel, 0, _rmCount) < 0)
                {
                    _rmFilter = 0;
                    _rmSearch.SetText("");
                    _rmSearchVersion = _rmSearch.TextVersion;
                }
                RmRebuild();
                ScrollToRow("rm-table", Array.IndexOf(_rmRows, _rmSel, 0, _rmCount));
                break;
            case Act.RmAck: RmAck(msg.Id); break;
            case Act.RmAckAll:
                _alCount = 0;
                if (_rmFilter == 3) RmRebuild();
                break;
            case Act.RmRestart: _rmConfirm = true; break;
            case Act.RmRestartNo: _rmConfirm = false; break;
            case Act.RmRestartYes:
                _rmConfirm = false;
                if (d.State != RmState.Online) break;
                d.State = RmState.Restarting;
                d.JobEnd = _rmClock + 9;
                d.Hot = 0;
                RmClear(_rmSel, RmAlert.Cpu);
                RmNote(_rmSel, RmLog.RestartAsked, 0, _rmClock);
                RmRebuild();
                break;
            case Act.RmWake:
                if (d.State != RmState.Offline || d.Kind == 1) break;
                d.State = RmState.Waking;
                d.JobEnd = _rmClock + 7;
                RmNote(_rmSel, RmLog.WakeAsked, 0, _rmClock);
                RmRebuild();
                break;
            case Act.RmMenu: _rmMenu = true; break;
            case Act.RmMenuClose: _rmMenu = false; break;
            case Act.RmScript:
                _rmMenu = false;
                if (d.State != RmState.Online || d.Updating || d.Script >= 0) break;
                d.Script = msg.Id;
                d.JobEnd = _rmClock + RmScriptSeconds[msg.Id];
                break;
            case Act.RmUpdates:
                if (d.State != RmState.Online || d.Patches == 0 || d.Updating || d.Script >= 0) break;
                d.Updating = true;
                d.PatchesStart = d.Patches;
                d.JobEnd = _rmClock + 1.6;
                RmNote(_rmSel, RmLog.UpdatesStarted, d.Patches, _rmClock);
                break;
        }
    }
}
