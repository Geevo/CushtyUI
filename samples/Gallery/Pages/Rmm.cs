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
    private const int RmDeviceCount = 24;
    private const int RmHistory = 60;      // seconds of processor and memory kept for the charts
    private const int RmAlertMax = 24;
    private const int RmLogMax = 64;
    private const float FactsInARow = 1300; // a device's four facts share one row from this window width

    // Kinds of device, an index into RmKinds; 0 is a desktop.
    private const int RmLaptop = 1;
    private const int RmServer = 2;

    // The table's filters, an index into RmFilters.
    private const int RmShowOnline = 1;
    private const int RmShowOffline = 2;
    private const int RmShowAlerts = 3;

    // Scripts with something to report, an index into RmScripts.
    private const int RmScriptCleanUp = 0;
    private const int RmScriptPrintSpooler = 2;
    private const int RmScriptBackup = 3;
    // A script's log entry keeps which script it was in the hundred thousands and what it did below them.
    private const int RmScriptStride = 100_000;

    private enum RmState : byte { Online, Offline, Restarting, Waking }

    private enum RmAlert : byte { Cpu, Disk, Offline, Backup, Antivirus }

    private enum RmLog : byte
    {
        Scan,
        BackupDone,
        RestartAsked,
        Back,
        WakeAsked,
        Woke,
        Script,
        UpdatesStarted,
        UpdatesDone,
    }

    private sealed class RmDevice
    {
        public string Name = "";
        public string Who = "";
        public string Ip = "";
        public int Client;
        public int Os;
        public int Kind;             // a desktop (0), RmLaptop or RmServer
        public float RamGb;
        public float DiskGb;
        public float Disk2Gb;
        public float CpuBase;
        public float Cpu;
        public float MemBase;
        public float Mem;
        public float DiskUsed;
        public float Disk2Used;
        public int Patches;
        public int PatchesStart;
        public int Script = -1;
        public int Hot;              // seconds the processor has been over 90%
        public RmState State;
        public double Since;         // up since, or offline since
        public double JobEnd;        // when the job in hand next moves
        public bool Updating;
        public bool NeedsReboot;
        public bool Spiky;
        public readonly PlotSeries CpuHist = new(RmHistory);
        public readonly PlotSeries MemHist = new(RmHistory);
    }

    private static readonly string[] RmClients =
    [
        "Alder & Finch Law", "Bluewater Dental", "Copperline Logistics", "Fernhill School", "Harbour Street Bakery",
        "Northgate Vets",
    ];
    private static readonly string[] RmOsNames =
    [
        "Windows 11 Pro", "Windows 10 Pro", "Windows Server 2022", "Windows Server 2019", "Ubuntu 24.04 LTS",
        "macOS 15",
    ];
    private static readonly string[] RmKinds = ["Desktop", "Laptop", "Server"];
    private static readonly string[] RmFilters = ["All", "Online", "Offline", "With alerts"];
    private static readonly string[] RmScripts =
    [
        "Clean up disk", "Flush DNS cache", "Restart print spooler", "Run backup now",
    ];
    private static readonly double[] RmScriptSeconds = [4, 2, 3, 6];
    private static readonly string[] RmAlertNames =
    [
        "Processor alert", "Disk alert", "Offline alert", "Backup alert", "Antivirus alert",
    ];

    private RmDevice[]? _rmDevices;
    private readonly int[] _rmRows = new int[RmDeviceCount];
    private int _rmCount;
    private int _rmSelected;
    private int _rmFilter;
    private int _rmSearchVersion;
    private readonly TextEditor _rmSearch = new(32) { KeepsUndo = false };
    private readonly TableState _rmTable = new(
        new TableColumn("Device", 176, 120),
        new TableColumn("Client", 164, 90),
        new TableColumn("OS", 146, 80),
        new TableColumn("Processor", 120, 90),
        new TableColumn("Memory", 84, 70, Align: TextAlign.End),
        new TableColumn("Disk", 68, 60, Align: TextAlign.End),
        new TableColumn("Updates", 80, 60, Align: TextAlign.End),
        new TableColumn("Last seen", 96, 80))
    {
        SortColumn = 0,
        ScrollSideways = true,
    };
    private bool _rmConfirm;
    private bool _rmMenu;
    private uint _rmRng = 0x2545F491;
    private double _rmStart = -1;
    private double _rmClock;
    private double _rmNext;

    // Alerts, newest first: what, on which device, how bad, since when, cleared or not.
    private readonly int[] _rmAlertId = new int[RmAlertMax];
    private readonly int[] _rmAlertDevice = new int[RmAlertMax];
    private readonly RmAlert[] _rmAlertKind = new RmAlert[RmAlertMax];
    private readonly bool[] _rmAlertCritical = new bool[RmAlertMax];
    private readonly bool[] _rmAlertCleared = new bool[RmAlertMax];
    private readonly double[] _rmAlertAt = new double[RmAlertMax];
    private readonly float[] _rmAlertArg = new float[RmAlertMax];
    private readonly int[] _rmAlertRepeats = new int[RmAlertMax];
    private int _rmAlertCount;
    private int _rmAlertNextId = 1;

    // What happened to each device, a ring of the latest across all of them.
    private readonly int[] _rmLogDevice = new int[RmLogMax];
    private readonly int[] _rmLogId = new int[RmLogMax];
    private readonly RmLog[] _rmLogKind = new RmLog[RmLogMax];
    private readonly float[] _rmLogArg = new float[RmLogMax];
    private readonly double[] _rmLogAt = new double[RmLogMax];
    private int _rmLogNext;

    // A number from 0 up to 1: xorshift32, the same sequence every run, so the page draws the same each time.
    private float RmRand()
    {
        uint state = _rmRng;
        state ^= state << 13;
        state ^= state >> 17;
        state ^= state << 5;
        _rmRng = state;
        return state / 4294967296f; // 2^32
    }

    // A normally distributed number, mean 0 and standard deviation 1, by the Box-Muller transform.
    private float RmGauss() => MathF.Sqrt(-2 * MathF.Log(RmRand() + 1e-7f)) * MathF.Cos(2 * MathF.PI * RmRand());

    // The first four operating systems in RmOsNames.
    private static bool RmIsWindows(RmDevice device) => device.Os < 4;

    private static RmDevice RmMake(
        string name,
        int client,
        int os,
        int kind,
        string who,
        int host,
        float ram,
        float disk,
        float disk2,
        float cpu,
        float mem,
        float used,
        float used2,
        int patches)
    {
        return new RmDevice
        {
            Name = name,
            Client = client,
            Os = os,
            Kind = kind,
            Who = who,
            Ip = $"10.{10 + client}.0.{host}",
            RamGb = ram,
            DiskGb = disk,
            Disk2Gb = disk2,
            CpuBase = cpu,
            Cpu = cpu,
            MemBase = mem,
            Mem = mem,
            DiskUsed = used,
            Disk2Used = used2,
            Patches = patches,
        };
    }

    private void RmInit()
    {
        // Name, client, operating system, kind, who uses it, the IP address's last part, memory and disks in GB,
        // the usual processor and memory load in percent, how full the disks are, and updates waiting.
        _rmDevices =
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
        const int ImagingServer = 5;
        const int FileServer = 9;
        const int Till = 19;
        const int Lab = 16;
        const int Reception = 23;
        const int Partner = 2;
        _rmDevices[ImagingServer].Spiky = true;
        RmDevice lab = _rmDevices[Lab];
        RmDevice reception = _rmDevices[Reception];
        lab.State = RmState.Offline;
        reception.State = RmState.Offline;
        lab.Since = -2 * 3600 - 640;         // off since a couple of hours ago
        reception.Since = -3 * 86400 - 5000; // and since three days ago

        // A minute of history for each, as if the console had been open all along. The ones offline have none.
        for (int i = 0; i < _rmDevices.Length; i++)
        {
            RmDevice device = _rmDevices[i];
            device.CpuHist.SetRange(0, 100);
            device.MemHist.SetRange(0, 100);
            bool online = device.State == RmState.Online;
            if (online)
                device.Since = -(1 + RmRand() * 20) * 86400; // up for one to 21 days
            for (int k = 0; k < RmHistory; k++)
            {
                RmSample(device, k);
                device.CpuHist.Add(online ? device.Cpu : float.NaN);
                device.MemHist.Add(online ? device.Mem : float.NaN);
            }
        }

        RmRaise(FileServer, RmAlert.Disk, true, 94, -26 * 60);
        RmRaise(Reception, RmAlert.Offline, false, 0, reception.Since + 900);
        RmRaise(Till, RmAlert.Backup, true, 0, -7 * 3600 - 1200);
        RmRaise(Lab, RmAlert.Offline, false, 0, lab.Since + 900);
        RmRaise(Partner, RmAlert.Antivirus, false, 6, -50 * 60);
        // Last night's backups, seven hours ago and a minute apart, each 4 GB and a fortieth of the disk's contents;
        // all but the till's, which failed.
        for (int i = 0; i < _rmDevices.Length; i++)
        {
            RmDevice device = _rmDevices[i];
            if (i != Till && device.State == RmState.Online)
                RmNote(i, RmLog.BackupDone, 4 + device.DiskGb * device.DiskUsed / 40, -(7 * 3600 - i * 61));
        }
        // This morning's patch scans, three hours ago.
        for (int i = 0; i < _rmDevices.Length; i++)
        {
            if (_rmDevices[i].State == RmState.Online)
                RmNote(i, RmLog.Scan, _rmDevices[i].Patches, -(3 * 3600 + i * 97));
        }
        _rmSelected = ImagingServer;
        RmRebuild();
    }

    // One second of a device: its processor wanders about its usual load with the odd burst, its memory drifts.
    // The imaging server renders a scan every minute and a half and pins its processor for 14 s while it does.
    private void RmSample(RmDevice device, int second)
    {
        float target = device.CpuBase;
        if (device.Spiky && second % 90 is >= 62 and < 76)
            target = 97;
        else if (RmRand() < 0.03f)
            target += 30;
        float pull = device.Spiky ? 0.45f : 0.3f; // how much of the way to the target it goes each second
        float noise = device.Spiky ? 1.5f : 2.5f;
        device.Cpu = Math.Clamp(device.Cpu + (target - device.Cpu) * pull + RmGauss() * noise, 1, 100);
        device.Mem = Math.Clamp(device.Mem + (device.MemBase - device.Mem) * 0.05f + RmGauss() * 0.5f, 5, 99);
    }

    private double RmmNextTick() => _page != Page.Rmm || _rmDevices == null ? double.PositiveInfinity : _rmNext;

    private void RmmTick(double now)
    {
        if (_page != Page.Rmm || _rmDevices == null || now < _rmNext)
            return;
        if (_rmStart < 0)
            _rmStart = now;
        _rmClock = now - _rmStart;
        _rmNext = now + 1;
        int second = (int)_rmClock;
        bool changed = false;
        for (int i = 0; i < _rmDevices.Length; i++)
        {
            RmDevice device = _rmDevices[i];
            if (device.State == RmState.Online)
            {
                RmSample(device, second);
                RmWatch(i);
            }
            device.CpuHist.Add(device.State == RmState.Online ? device.Cpu : float.NaN);
            device.MemHist.Add(device.State == RmState.Online ? device.Mem : float.NaN);
            if (_rmClock >= device.JobEnd && device.JobEnd > 0)
                changed |= RmJob(i);
        }
        if (changed)
            RmRebuild();
    }

    // Raises the processor alert after five seconds pinned, and clears it once the load is back down.
    private void RmWatch(int index)
    {
        RmDevice device = _rmDevices![index];
        if (device.Cpu > 90)
        {
            if (++device.Hot == 5 && RmOpen(index, RmAlert.Cpu) < 0)
                RmRaise(index, RmAlert.Cpu, true, device.Cpu, _rmClock);
        }
        else if (device.Cpu < 70)
        {
            device.Hot = 0;
            RmClear(index, RmAlert.Cpu);
        }
    }

    // The job in hand moves on: a restart or wake finishes, an update installs, a script ends. True when the
    // device came back online, so the table's filters and sort see it.
    private bool RmJob(int index)
    {
        RmDevice device = _rmDevices![index];
        device.JobEnd = 0;
        if (device.State is RmState.Restarting or RmState.Waking)
        {
            bool woke = device.State == RmState.Waking;
            device.State = RmState.Online;
            device.Since = _rmClock;
            device.NeedsReboot = false;
            device.Cpu = 70; // starting up
            device.Mem = device.MemBase * 0.7f;
            RmNote(index, woke ? RmLog.Woke : RmLog.Back, 0, _rmClock);
            RmClear(index, RmAlert.Offline);
            if (woke)
                _toasts.Show($"{device.Name} is awake.", NoticeKind.Success, timeout: 4);
            else
                _toasts.Show($"{device.Name} restarted and is back online.", NoticeKind.Success, timeout: 4);
            return true;
        }
        if (device.Updating)
        {
            device.Patches--;
            if (device.Patches > 0)
            {
                device.JobEnd = _rmClock + 0.5 + RmRand() * 1.2; // one or two seconds each
                return false;
            }
            device.Updating = false;
            device.NeedsReboot = RmIsWindows(device);
            RmNote(index, RmLog.UpdatesDone, device.PatchesStart, _rmClock);
            RmClear(index, RmAlert.Antivirus);
            if (device.NeedsReboot)
            {
                _toasts.Show($"{device.Name}: {device.PatchesStart} updates installed. Restart to finish.",
                    NoticeKind.Success, timeout: 5);
            }
            else
            {
                _toasts.Show($"{device.Name}: {device.PatchesStart} updates installed.",
                    NoticeKind.Success, timeout: 5);
            }
            return true;
        }
        if (device.Script >= 0)
        {
            int script = device.Script;
            device.Script = -1;
            float result = 0;
            switch (script)
            {
                case RmScriptCleanUp:
                    // Temp files, old updates and logs: a few percent of the system disk back.
                    float freed = MathF.Min(device.DiskUsed - 0.2f, 0.05f + RmRand() * 0.03f);
                    result = freed * device.DiskGb;
                    device.DiskUsed -= freed;
                    if (device.DiskUsed < 0.9f)
                        RmClear(index, RmAlert.Disk);
                    break;
                case RmScriptBackup:
                    result = 6 + device.DiskGb * device.DiskUsed / 40; // GB backed up
                    RmClear(index, RmAlert.Backup);
                    break;
            }
            RmNote(index, RmLog.Script, script * RmScriptStride + result, _rmClock);
            _toasts.Show($"{RmScripts[script]} finished on {device.Name}.", NoticeKind.Success, timeout: 3);
            return true;
        }
        return false;
    }

    private void RmRaise(int device, RmAlert kind, bool critical, float arg, double at)
    {
        // The same thing again on the same device opens its cleared alert again, at the top, not another one.
        for (int i = 0; i < _rmAlertCount; i++)
        {
            if (_rmAlertDevice[i] != device || _rmAlertKind[i] != kind)
                continue;
            _rmAlertCleared[i] = false;
            _rmAlertAt[i] = at;
            _rmAlertArg[i] = arg;
            _rmAlertRepeats[i]++;
            RmSortAlerts();
            if (_rmFilter == RmShowAlerts)
                RmRebuild();
            return;
        }
        int kept = Math.Min(_rmAlertCount, RmAlertMax - 1);
        // Newest first: the older ones move down one, and the oldest goes when the feed is full.
        for (int i = kept; i > 0; i--)
        {
            _rmAlertId[i] = _rmAlertId[i - 1];
            _rmAlertDevice[i] = _rmAlertDevice[i - 1];
            _rmAlertKind[i] = _rmAlertKind[i - 1];
            _rmAlertCritical[i] = _rmAlertCritical[i - 1];
            _rmAlertCleared[i] = _rmAlertCleared[i - 1];
            _rmAlertAt[i] = _rmAlertAt[i - 1];
            _rmAlertArg[i] = _rmAlertArg[i - 1];
            _rmAlertRepeats[i] = _rmAlertRepeats[i - 1];
        }
        _rmAlertId[0] = _rmAlertNextId++;
        _rmAlertDevice[0] = device;
        _rmAlertKind[0] = kind;
        _rmAlertCritical[0] = critical;
        _rmAlertCleared[0] = false;
        _rmAlertAt[0] = at;
        _rmAlertArg[0] = arg;
        _rmAlertRepeats[0] = 0;
        _rmAlertCount = kept + 1;
        RmSortAlerts(); // the seeded ones arrive out of order
        if (_rmFilter == RmShowAlerts)
            RmRebuild();
    }

    // Newest first, by insertion sort: the feed is short and nearly in order.
    private void RmSortAlerts()
    {
        for (int i = 1; i < _rmAlertCount; i++)
        {
            for (int j = i; j > 0 && _rmAlertAt[j] > _rmAlertAt[j - 1]; j--)
                RmSwapAlerts(j, j - 1);
        }
    }

    private void RmSwapAlerts(int i, int j)
    {
        (_rmAlertId[i], _rmAlertId[j]) = (_rmAlertId[j], _rmAlertId[i]);
        (_rmAlertDevice[i], _rmAlertDevice[j]) = (_rmAlertDevice[j], _rmAlertDevice[i]);
        (_rmAlertKind[i], _rmAlertKind[j]) = (_rmAlertKind[j], _rmAlertKind[i]);
        (_rmAlertCritical[i], _rmAlertCritical[j]) = (_rmAlertCritical[j], _rmAlertCritical[i]);
        (_rmAlertCleared[i], _rmAlertCleared[j]) = (_rmAlertCleared[j], _rmAlertCleared[i]);
        (_rmAlertAt[i], _rmAlertAt[j]) = (_rmAlertAt[j], _rmAlertAt[i]);
        (_rmAlertArg[i], _rmAlertArg[j]) = (_rmAlertArg[j], _rmAlertArg[i]);
        (_rmAlertRepeats[i], _rmAlertRepeats[j]) = (_rmAlertRepeats[j], _rmAlertRepeats[i]);
    }

    // The alert of this kind on this device that hasn't cleared, or -1.
    private int RmOpen(int device, RmAlert kind)
    {
        for (int i = 0; i < _rmAlertCount; i++)
        {
            if (_rmAlertDevice[i] == device && _rmAlertKind[i] == kind && !_rmAlertCleared[i])
                return i;
        }
        return -1;
    }

    private void RmClear(int device, RmAlert kind)
    {
        int alert = RmOpen(device, kind);
        if (alert < 0)
            return;
        _rmAlertCleared[alert] = true;
        if (_rmFilter == RmShowAlerts)
            RmRebuild();
    }

    private void RmAck(int id)
    {
        for (int i = 0; i < _rmAlertCount; i++)
        {
            if (_rmAlertId[i] != id)
                continue;
            // Moved to the end, the rest keeping their order, and dropped.
            for (int j = i; j < _rmAlertCount - 1; j++)
                RmSwapAlerts(j, j + 1);
            _rmAlertCount--;
            break;
        }
        if (_rmFilter == RmShowAlerts)
            RmRebuild();
    }

    private bool RmHasAlert(int device)
    {
        for (int i = 0; i < _rmAlertCount; i++)
        {
            if (_rmAlertDevice[i] == device && !_rmAlertCleared[i])
                return true;
        }
        return false;
    }

    private int RmAlertsOpen(bool critical)
    {
        int count = 0;
        for (int i = 0; i < _rmAlertCount; i++)
        {
            if (!_rmAlertCleared[i] && _rmAlertCritical[i] == critical)
                count++;
        }
        return count;
    }

    private void RmNote(int device, RmLog kind, float arg, double at)
    {
        int slot = _rmLogNext % RmLogMax;
        _rmLogDevice[slot] = device;
        _rmLogKind[slot] = kind;
        _rmLogArg[slot] = arg;
        _rmLogAt[slot] = at;
        _rmLogId[slot] = ++_rmLogNext;
    }

    // The table's rows: the devices that pass the filter and the search, in the column's order.
    private void RmRebuild()
    {
        RmDevice[] devices = _rmDevices!;
        ReadOnlySpan<char> query = _rmSearch.Text.Trim();
        int count = 0;
        for (int i = 0; i < devices.Length; i++)
        {
            RmDevice device = devices[i];
            bool pass = _rmFilter switch
            {
                RmShowOnline => device.State == RmState.Online,
                RmShowOffline => device.State != RmState.Online,
                RmShowAlerts => RmHasAlert(i),
                _ => true,
            };
            if (pass && query.Length > 0)
                pass = RmMatches(device, query);
            if (pass)
                _rmRows[count++] = i;
        }
        _rmCount = count;
        // Insertion sort: there are 24 at most, and no delegate to allocate.
        for (int i = 1; i < count; i++)
        {
            for (int j = i; j > 0 && RmCompare(_rmRows[j], _rmRows[j - 1]) < 0; j--)
                (_rmRows[j], _rmRows[j - 1]) = (_rmRows[j - 1], _rmRows[j]);
        }
        _rmTable.Reset(count);
        int row = Array.IndexOf(_rmRows, _rmSelected, 0, count);
        if (row >= 0)
        {
            _rmTable.Select(row);
            _rmTable.FocusRow = _rmTable.Anchor = row;
        }
    }

    // The search finds a device by its name, who uses it, or its client.
    private static bool RmMatches(RmDevice device, ReadOnlySpan<char> query)
    {
        return device.Name.AsSpan().Contains(query, StringComparison.OrdinalIgnoreCase)
            || device.Who.AsSpan().Contains(query, StringComparison.OrdinalIgnoreCase)
            || RmClients[device.Client].AsSpan().Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    private int RmCompare(int left, int right)
    {
        RmDevice first = _rmDevices![left];
        RmDevice second = _rmDevices[right];
        int order = _rmTable.SortColumn switch
        {
            1 => string.CompareOrdinal(RmClients[first.Client], RmClients[second.Client]),
            2 => string.CompareOrdinal(RmOsNames[first.Os], RmOsNames[second.Os]),
            3 => RmCpuKey(first).CompareTo(RmCpuKey(second)),
            4 => RmMemKey(first).CompareTo(RmMemKey(second)),
            5 => first.DiskUsed.CompareTo(second.DiskUsed),
            6 => first.Patches.CompareTo(second.Patches),
            7 => RmSeenKey(first).CompareTo(RmSeenKey(second)),
            _ => 0,
        };
        if (order == 0)
            order = string.CompareOrdinal(first.Name, second.Name);
        return _rmTable.SortDescending ? -order : order;
    }

    // Sort keys: a device that isn't reporting sorts below any load, and one offline longest sorts last.
    private static float RmCpuKey(RmDevice device) => device.State == RmState.Online ? device.Cpu : -1;
    private static float RmMemKey(RmDevice device) => device.State == RmState.Online ? device.Mem : -1;
    private double RmSeenKey(RmDevice device) => device.State == RmState.Offline ? _rmClock - device.Since : 0;

    private static ReadOnlySpan<char> RmAgo(Span<char> buffer, double seconds)
    {
        if (seconds < 60)
            return "just now";
        int length;
        if (seconds < 3600)
            buffer.TryWrite($"{(int)(seconds / 60)} min ago", out length);
        else if (seconds < 86400)
            buffer.TryWrite($"{(int)(seconds / 3600)} h ago", out length);
        else
            buffer.TryWrite($"{(int)(seconds / 86400)} d ago", out length);
        return buffer[..length];
    }

    private static ColorF RmLoad(Theme t, float percent)
    {
        return percent switch
        {
            >= 90 => t.Error,
            >= 75 => t.Warning,
            _ => t.Accent,
        };
    }

    // A device's dot in the table: grey offline, accent while starting, otherwise the worst of its alerts.
    private ColorF RmDot(Theme t, int index)
    {
        RmDevice device = _rmDevices![index];
        if (device.State != RmState.Online)
            return device.State == RmState.Offline ? t.MutedText.WithAlpha(0.6f) : t.Accent;
        for (int i = 0; i < _rmAlertCount; i++)
        {
            if (_rmAlertDevice[i] == index && !_rmAlertCleared[i] && _rmAlertCritical[i])
                return t.Error;
        }
        return RmHasAlert(index) ? t.Warning : t.Success;
    }

    private void RmmPage(Ui<Msg> ui)
    {
        if (_rmDevices == null)
            RmInit();
        Theme t = ui.Theme;
        Header(ui, "SHOWCASE", "RMM",
            "The console a managed service provider watches all day: 24 devices at six made-up clients, each " +
            "reporting every second. Sort and filter the table, pick a device for its live charts, then restart " +
            "it, wake it, run a script or install its updates. Alerts come from what the devices do and clear " +
            "when the cause goes away.");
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
            ui.Confirm(
                Format(title, $"Restart {_rmDevices![_rmSelected].Name}?"),
                "Whoever is using it gets a minute's warning, then it restarts. It's back in about ten seconds.",
                "Restart",
                new Msg(Act.RmRestartYes),
                new Msg(Act.RmRestartNo)).Key(5);
        }
    }

    private void RmSummary(Ui<Msg> ui, int key, Theme t)
    {
        RmDevice[] devices = _rmDevices!;
        int online = 0;
        int patched = 0;
        int waiting = 0;
        int behind = 0;
        int backups = 0;
        for (int i = 0; i < devices.Length; i++)
        {
            RmDevice device = devices[i];
            if (device.State == RmState.Online)
                online++;
            if (device.Patches == 0)
            {
                patched++;
            }
            else
            {
                waiting += device.Patches;
                behind++;
            }
            if (RmOpen(i, RmAlert.Backup) < 0)
                backups++;
        }
        int critical = RmAlertsOpen(true);
        int warnings = RmAlertsOpen(false);
        ColorF alertsColour;
        if (critical > 0)
            alertsColour = t.Error;
        else if (warnings > 0)
            alertsColour = t.Warning;
        else
            alertsColour = t.Success;
        using (ui.Grid().Key(key).FillWidth().Columns(ui.ByWidth(Wide, 2, 4)).Gap(20).Begin())
        {
            using (SummaryTile(ui, 1, t, "Devices"))
            {
                ui.Text($"{online} online").Key(2).FontSize(28).Bold();
                ui.Text($"of {devices.Length} · {devices.Length - online} not responding").Key(3)
                    .Wrap().FontSize(Look.Small).TextColor(t.MutedText);
            }
            using (SummaryTile(ui, 2, t, "Alerts"))
            {
                ui.Text($"{critical + warnings} open").Key(2)
                    .FontSize(28).Bold().TextColor(alertsColour)
                    .Animate(t.Spring);
                ui.Text($"{critical} critical · {warnings} {(warnings == 1 ? "warning" : "warnings")}").Key(3)
                    .Wrap().FontSize(Look.Small).TextColor(t.MutedText);
            }
            using (SummaryTile(ui, 3, t, "Patching"))
            {
                ui.Text($"{patched * 100 / devices.Length}%").Key(2).FontSize(28).Bold();
                if (waiting == 0)
                {
                    ui.Text("Every device is up to date").Key(3).FontSize(Look.Small).Wrap().TextColor(t.MutedText);
                }
                else
                {
                    string devicesWord = behind == 1 ? "device" : "devices";
                    ui.Text($"up to date · {waiting} updates waiting on {behind} {devicesWord}").Key(3)
                        .Wrap().FontSize(Look.Small).TextColor(t.MutedText);
                }
            }
            using (SummaryTile(ui, 4, t, "Backups"))
            {
                ui.Text($"{backups} of {devices.Length}").Key(2).FontSize(28).Bold();
                ui.Text("Last night at 01:00").Key(3).FontSize(Look.Small).Wrap().TextColor(t.MutedText);
            }
        }
    }

    private void RmDevices(Ui<Msg> ui, int key, Theme t)
    {
        using (ui.Column().Key(key)
            .FillWidth().Height(480)
            .Radius(Look.CardRadius).Fill(t.Surface).Border(1, t.Border).Clip()
            .Begin())
        {
            using (ui.Row().Key(1).FillWidth().Padding(14, 10).Gap(12).AlignItems(Align.Center).Begin())
            {
                ui.Text("Devices").Key(1).FontSize(Look.Lead).Bold();
                ui.Text($"{_rmCount} shown").Key(2).FontSize(Look.Caption).TextColor(t.MutedText).Grow();
                using (ui.Segmented().Key(3).Label("Show").Begin())
                {
                    for (int i = 0; i < RmFilters.Length; i++)
                        ui.Segment(_rmFilter == i, new Msg(Act.RmFilter, i), RmFilters[i]).Key(i + 1);
                }
                using (ui.Row().Key(4)
                    .Width(230).Height(36).Gap(8).AlignItems(Align.Center).Padding(10, 0)
                    .Radius(Look.ControlRadius).Fill(t.Field).Border(1, t.FieldBorder).RingsFocus()
                    .Begin())
                {
                    ui.Icon(Look.Search).Key(1).Size(16, 16).TextColor(t.MutedText).Role(Role.Decoration);
                    ui.TextField(_rmSearch, "Device, client or user").Key("rm-search").Label("Search devices")
                        .Grow().Padding(0, 6)
                        .Fill(ColorF.Transparent).Border(0, ColorF.Transparent)
                        .OnChange(new Msg(Act.RmSearch));
                }
            }
            ui.Box().Key(2).FillWidth().Height(1).Fill(t.Border).Role(Role.Decoration);
            using (ui.Column().Key(3).FillWidth().Grow().Fill(t.Background).Begin())
            {
                using (ChildScope<Msg> rows = ui.Table(_rmTable, _rmCount, new Msg(Act.RmTable))
                    .Key("rm-table").Label("Devices")
                    .Begin())
                {
                    for (int row = rows.First; row < rows.End; row++)
                        RmRow(ui, t, row);
                }
                if (_rmCount == 0)
                {
                    ui.Text("No device matches.").Key(2)
                        .Absolute(0, 70).FillWidth()
                        .TextAlign(TextAlign.Center).TextColor(t.MutedText);
                }
            }
        }
    }

    private void RmRow(Ui<Msg> ui, Theme t, int row)
    {
        int index = _rmRows[row];
        RmDevice device = _rmDevices![index];
        bool online = device.State == RmState.Online;
        // Muted text on a selected row reads on the selection, not the page.
        ColorF muted = t.Readable(t.MutedText, _rmTable.IsSelected(row) ? t.Selection : default);
        using (ui.TableRow(_rmTable, row).Begin())
        {
            using (ui.Row().Key(1).Gap(10).AlignItems(Align.Center).Begin())
            {
                ui.Box().Key(1).Size(8, 8).Radius(4).Fill(RmDot(t, index)).Role(Role.Decoration);
                ui.Text(device.Name).Key(2).Bold().Ellipsis().Grow();
            }
            ui.Text(RmClients[device.Client]).Key(2).TextColor(muted);
            ui.Text(RmOsNames[device.Os]).Key(3).TextColor(muted);
            if (online)
            {
                // The processor's load as a bar 52 px long, never less than a sliver.
                using (ui.Row().Key(4).Gap(8).AlignItems(Align.Center).Begin())
                {
                    float barWidth = MathF.Max(3, 52 * device.Cpu / 100);
                    using (ui.Box().Key(1).Size(52, 6).Radius(3).Fill(t.Track).Clip().Role(Role.Decoration).Begin())
                        ui.Box().Key(1).Size(barWidth, 6).Radius(3).Fill(RmLoad(t, device.Cpu));
                    ui.Text($"{device.Cpu:0}%").Key(2);
                }
            }
            else
            {
                ui.Text("—").Key(4).TextColor(muted);
            }
            if (online)
                ui.Text($"{device.Mem:0}%").Key(5);
            else
                ui.Text("—").Key(5).TextColor(muted);
            ColorF diskColour = device.DiskUsed >= 0.9f ? t.Error : t.Text;
            ui.Text($"{device.DiskUsed * 100:0}%").Key(6).TextColor(diskColour);
            if (device.Patches == 0)
                ui.Text("None").Key(7).TextColor(muted);
            else
                ui.Text($"{device.Patches}").Key(7).TextColor(t.Warning).Bold();
            switch (device.State)
            {
                case RmState.Online:
                    ui.Text("Now").Key(8).TextColor(muted);
                    break;
                case RmState.Restarting:
                    ui.Text("Restarting…").Key(8).TextColor(t.AccentText);
                    break;
                case RmState.Waking:
                    ui.Text("Waking…").Key(8).TextColor(t.AccentText);
                    break;
                default:
                    Span<char> buffer = stackalloc char[24];
                    ui.Text(RmAgo(buffer, _rmClock - device.Since)).Key(8).TextColor(muted);
                    break;
            }
        }
    }

    // The device picked in the table: who it is, what it's doing, its charts, disks and what happened to it.
    private void RmDetail(Ui<Msg> ui, int key, Theme t)
    {
        RmDevice device = _rmDevices![_rmSelected];
        bool online = device.State == RmState.Online;
        using (ui.Column().Key(key).Role(Role.Group).Label("Device")
            .Share().Gap(18).Padding(20)
            .Radius(Look.CardRadius).Fill(t.Surface).Border(1, t.Border)
            .Begin())
        {
            RmDetailTitle(ui, 1, t, device);
            RmActions(ui, 2, t, device);
            RmJobLine(ui, 3, t, device);
            RmFacts(ui, 4, t, device);
            using (ui.Row().Key(5).FillWidth().Gap(16).Begin())
            {
                float cpuNow = online ? device.Cpu : float.NaN;
                float memNow = online ? device.Mem : float.NaN;
                RmChart(ui, 1, t, device.CpuHist, "Processor", "Processor, the last minute", cpuNow);
                RmChart(ui, 2, t, device.MemHist, "Memory", "Memory, the last minute", memNow);
            }
            using (ui.Row().Key(6).FillWidth().Gap(24).AlignItems(Align.Start).Begin())
            {
                using (ui.Column().Key(1).Share().Gap(12).Begin())
                {
                    ui.Text("Disks").Key(1).FontSize(Look.Caption).Bold().TextColor(t.MutedText);
                    RmVolume(ui, 2, t, "C:", device.DiskUsed, device.DiskGb);
                    if (device.Disk2Gb > 0)
                        RmVolume(ui, 3, t, "D:", device.Disk2Used, device.Disk2Gb);
                }
                RmActivity(ui, 2, t);
            }
        }
    }

    private static void RmDetailTitle(Ui<Msg> ui, int key, Theme t, RmDevice device)
    {
        using (ui.Row().Key(key).FillWidth().Gap(14).AlignItems(Align.Center).Begin())
        {
            GpuCs.Imaging.VectorPath icon = device.Kind switch
            {
                RmServer => Look.Server,
                RmLaptop => Look.Laptop,
                _ => Look.Monitor,
            };
            using (ui.Box().Key(1).Role(Role.Decoration)
                .Size(44, 44).Center()
                .Radius(12).Fill(t.Accent.WithAlpha(0.14f))
                .Begin())
                ui.Icon(icon).Key(1).Size(22, 22).TextColor(t.AccentText);
            using (ui.Column().Key(2).Gap(3).Grow().Begin())
            {
                ui.Text(device.Name).Key(1).FontSize(Look.Lead + 2).Bold();
                ui.Text($"{RmClients[device.Client]} · {device.Who}").Key(2)
                    .Wrap().FontSize(Look.Small).TextColor(t.MutedText);
            }
            RmPill(ui, 3, t, device);
        }
    }

    // What can be done to the device: wake or restart it, run a script, install its updates.
    private void RmActions(Ui<Msg> ui, int key, Theme t, RmDevice device)
    {
        bool online = device.State == RmState.Online;
        bool busy = device.Updating || device.Script >= 0;
        using (ui.Row().Key(key).FillWidth().Gap(8).AlignItems(Align.Center).WrapItems().Begin())
        {
            if (device.State == RmState.Offline)
            {
                bool wakes = device.Kind != RmLaptop;
                string tip = wakes
                    ? "Send a wake-on-LAN packet from another device on its network"
                    : "Laptops don't wake over the network";
                ui.Button(new Msg(Act.RmWake), "Wake").Key(1).Disabled(!wakes).Tooltip(tip);
            }
            else
            {
                ui.Button(new Msg(Act.RmRestart), "Restart").Key(2).Disabled(!online || busy);
            }
            Act menuClick = _rmMenu ? Act.RmMenuClose : Act.RmMenu;
            using (ui.Row().Key(3).Role(Role.Button).Label("Run script").Expanded(_rmMenu).Disabled(!online || busy)
                .Gap(6).Padding(12, 0).Height(36).AlignItems(Align.Center)
                .Radius(Look.ControlRadius).Border(1, t.FieldBorder).HoverFill(t.Hover).PressedFill(t.Pressed)
                .OnClick(new Msg(menuClick))
                .Begin())
            {
                ui.Text("Run script").Key(1).Role(Role.Decoration);
                ui.Icon(Look.Chevron).Key(2).Size(14, 14).Rotate(90).TextColor(t.MutedText).Role(Role.Decoration);
                if (_rmMenu)
                {
                    using (ui.Menu().Key(3).OnDismiss(new Msg(Act.RmMenuClose)).Label("Scripts").Begin())
                    {
                        for (int i = 0; i < RmScripts.Length; i++)
                        {
                            // The print spooler is Windows' own.
                            bool unavailable = i == RmScriptPrintSpooler && !RmIsWindows(device);
                            ui.MenuItem(new Msg(Act.RmScript, i), RmScripts[i]).Key(i + 1).Disabled(unavailable);
                        }
                    }
                }
            }
            if (device.Patches > 0 && !device.Updating)
            {
                Span<char> buffer = stackalloc char[32];
                ReadOnlySpan<char> install = device.Patches == 1
                    ? "Install 1 update"
                    : Format(buffer, $"Install {device.Patches} updates");
                ui.Button(new Msg(Act.RmUpdates), install, ButtonKind.Primary).Key(4).Disabled(!online || busy);
            }
            if (device.NeedsReboot)
            {
                using (ui.Row().Key(5)
                    .Gap(6).Padding(10, 6).AlignItems(Align.Center)
                    .Radius(8).Fill(t.Warning.WithAlpha(0.14f))
                    .Begin())
                {
                    ui.Icon(Look.Revert).Key(1).Size(14, 14).TextColor(t.Warning).Role(Role.Decoration);
                    ui.Text("Restart to finish installing").Key(2).FontSize(Look.Small).TextColor(t.Warning);
                }
            }
        }
    }

    // Its operating system, address, how long it's been up or down, and what it is.
    private void RmFacts(Ui<Msg> ui, int key, Theme t, RmDevice device)
    {
        bool online = device.State == RmState.Online;
        // The operating system is the longest fact ("Windows Server 2022"): its column is the widest.
        // Two to a row until the window has room for four, wider than the rest of the page needs.
        Element<Msg> facts;
        if (ui.Below(FactsInARow))
            facts = ui.Grid().Columns(Track.Fr(1), Track.Fr(1));
        else
            facts = ui.Grid().Columns(Track.Fr(1.6f), Track.Fr(1.1f), Track.Fr(1), Track.Fr(1.1f));
        using (facts.Key(key).FillWidth().Gap(16).Begin())
        {
            using (RmFact(ui, 1, t, "Operating system"))
                ui.Text(RmOsNames[device.Os]).Key(2).Wrap();
            using (RmFact(ui, 2, t, "IP address"))
                ui.Text(device.Ip).Key(2);
            using (RmFact(ui, 3, t, online ? "Up for" : "Offline for"))
            {
                double seconds = device.State is RmState.Online or RmState.Offline ? _rmClock - device.Since : 0;
                if (device.State is RmState.Restarting or RmState.Waking)
                    ui.Text("Starting up").Key(2);
                else if (seconds < 3600)
                    ui.Text($"{(int)(seconds / 60)} min").Key(2);
                else if (seconds < 86400)
                    ui.Text($"{(int)(seconds / 3600)} h {(int)(seconds % 3600 / 60)} min").Key(2);
                else
                    ui.Text($"{(int)(seconds / 86400)} d {(int)(seconds % 86400 / 3600)} h").Key(2);
            }
            using (RmFact(ui, 4, t, "Hardware"))
                ui.Text($"{RmKinds[device.Kind]}, {device.RamGb:0} GB").Key(2);
        }
    }

    // The selected device's latest four log entries, newest first.
    private void RmActivity(Ui<Msg> ui, int key, Theme t)
    {
        using (ui.Column().Key(key).Share().Gap(10).Begin())
        {
            ui.Text("Activity").Key(1).FontSize(Look.Caption).Bold().TextColor(t.MutedText);
            using (ui.Column().Key(2).Role(Role.List).Label("Activity")
                .FillWidth().Gap(8)
                .Animate(t.Spring)
                .Begin())
            {
                int shown = 0;
                // Back through the ring from the newest; a slot never written, or one before the first, ends it.
                for (int back = 1; back <= RmLogMax && shown < 4; back++)
                {
                    int slot = ((_rmLogNext - back) % RmLogMax + RmLogMax) % RmLogMax;
                    if (_rmLogId[slot] == 0 || _rmLogNext - back < 0)
                        break;
                    if (_rmLogDevice[slot] != _rmSelected)
                        continue;
                    RmLogLine(ui, t, slot);
                    shown++;
                }
            }
        }
    }

    private static void RmPill(Ui<Msg> ui, int key, Theme t, RmDevice device)
    {
        ColorF colour = device.State switch
        {
            RmState.Online => t.Success,
            RmState.Offline => t.MutedText,
            _ => t.Accent,
        };
        string state = device.State switch
        {
            RmState.Online => "Online",
            RmState.Offline => "Offline",
            RmState.Restarting => "Restarting",
            _ => "Waking",
        };
        ColorF fill = colour.WithAlpha(0.14f);
        using (ui.Row().Key(key)
            .Gap(7).Padding(11, 5).AlignItems(Align.Center)
            .Radius(14).Fill(fill)
            .Animate(t.Spring)
            .Begin())
        {
            ui.Box().Key(1).Size(8, 8).Radius(4).Fill(colour).Role(Role.Decoration);
            ui.Text(state).Key(2).FontSize(Look.Small).Bold().TextColor(t.Readable(colour, fill));
        }
    }

    // What the device is doing now, if anything: a restart, an update, a script.
    private void RmJobLine(Ui<Msg> ui, int key, Theme t, RmDevice device)
    {
        bool waiting = device.State is RmState.Restarting or RmState.Waking;
        if (!waiting && !device.Updating && device.Script < 0)
            return;
        using (ui.Column().Key(key)
            .FillWidth().Gap(8).Padding(14, 12)
            .Radius(10).Fill(t.Accent.WithAlpha(0.08f)).Border(1, t.Accent.WithAlpha(0.25f))
            .Begin())
        {
            using (ui.Row().Key(1).Gap(10).AlignItems(Align.Center).Begin())
            {
                ui.Spinner().Key(1).Size(16, 16).Label("Working");
                if (device.State == RmState.Restarting)
                {
                    ui.Text("Restarting. It reports in again once Windows is up.").Key(2).FontSize(Look.Small);
                }
                else if (device.State == RmState.Waking)
                {
                    ui.Text("Wake packet sent. Waiting for it to start.").Key(2).FontSize(Look.Small);
                }
                else if (device.Updating)
                {
                    ui.Text($"Installing update {device.PatchesStart - device.Patches + 1} of {device.PatchesStart}")
                        .Key(2).FontSize(Look.Small);
                }
                else
                {
                    ui.Text($"Running {RmScripts[device.Script]}…").Key(2).FontSize(Look.Small);
                }
            }
            if (device.Updating)
            {
                float done = (device.PatchesStart - device.Patches) / (float)device.PatchesStart;
                ui.Progress(done).Key(2).FillWidth().Label("Updates installed");
            }
        }
    }

    private static ChildScope<Msg> RmFact(Ui<Msg> ui, int key, Theme t, string name)
    {
        ChildScope<Msg> fact = ui.Column().Key(key).Gap(4).Role(Role.Group).Label(name).Begin();
        ui.Text(name).Key(1).FontSize(Look.Caption).TextColor(t.MutedText);
        return fact;
    }

    private static void RmChart(Ui<Msg> ui, int key, Theme t, PlotSeries series, string name, string label, float now)
    {
        ColorF tone = float.IsNaN(now) ? t.MutedText : RmLoad(t, now);
        using (ui.Column().Key(key).Share().Gap(8).Padding(14, 12).Radius(10).Border(1, t.Border).Begin())
        {
            using (ui.Row().Key(1).FillWidth().AlignItems(Align.Center).Begin())
            {
                ui.Text(name).Key(1).FontSize(Look.Caption).Bold().TextColor(t.MutedText).Grow();
                if (float.IsNaN(now))
                    ui.Text("No data").Key(2).FontSize(Look.Small).TextColor(t.MutedText);
                else
                    ui.Text($"{now:0}%").Key(2).Bold().TextColor(t.Readable(tone)).Animate(t.Spring);
            }
            using (ui.Box().Key(2).FillWidth().Height(96).Clip().Snap().Begin())
            {
                // Grid lines at 75, 50 and 25%.
                for (int i = 1; i <= 3; i++)
                {
                    ui.Box().Key(10 + i).Role(Role.Decoration)
                        .Absolute(0, 24 * i).FillWidth().Height(1)
                        .Fill(t.Border.WithAlpha(0.6f));
                }
                float areaAlpha = t.IsDark ? 0.3f : 0.2f;
                ui.Plot(series, 1.75f, areaAlpha).Key(1).Label(label)
                    .Absolute(0, 0).FillWidth().Height(96)
                    .TextColor(tone)
                    .Animate(t.Spring);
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
        ColorF colour = used switch
        {
            >= 0.9f => t.Error,
            >= 0.8f => t.Warning,
            _ => t.Accent,
        };
        using (ui.Column().Key(key).FillWidth().Gap(6).Role(Role.Group).Label(name).Begin())
        {
            using (ui.Row().Key(1).FillWidth().Begin())
            {
                ui.Text(name).Key(1).Bold().Grow();
                if (size >= 1000)
                {
                    ui.Text($"{used * size / 1000:0.0} of {size / 1000:0.0} TB").Key(2)
                        .FontSize(Look.Small).TextColor(t.MutedText);
                }
                else
                {
                    ui.Text($"{used * size:0} of {size:0} GB").Key(2).FontSize(Look.Small).TextColor(t.MutedText);
                }
            }
            using (ui.Row().Key(2).FillWidth().Height(8).Radius(4).Fill(t.Track).Clip().Role(Role.Decoration).Begin())
            {
                ui.Box().Key(1).Share(used).FillHeight().Radius(4).Fill(colour);
                ui.Box().Key(2).Share(1 - used);
            }
        }
    }

    private void RmLogLine(Ui<Msg> ui, Theme t, int slot)
    {
        float arg = _rmLogArg[slot];
        RmLog kind = _rmLogKind[slot];
        Span<char> buffer = stackalloc char[24];
        using (ui.Row().Key(1000 + _rmLogId[slot]).FillWidth().Gap(10).AlignItems(Align.Start).Begin())
        {
            bool good = kind is RmLog.Back or RmLog.Woke or RmLog.UpdatesDone;
            ColorF dot = good ? t.Success : t.Border;
            using (ui.Box().Key(1).Size(6, 18).Center().Role(Role.Decoration).Begin())
                ui.Box().Key(1).Size(6, 6).Radius(3).Fill(dot);
            using (ui.Column().Key(2).Grow().Gap(2).Begin())
            {
                switch (kind)
                {
                    case RmLog.Scan when arg == 0:
                        ui.Text("Patch scan: up to date").Key(1).FontSize(Look.Small).Wrap();
                        break;
                    case RmLog.Scan:
                        ui.Text($"Patch scan: {arg:0} updates available").Key(1).FontSize(Look.Small).Wrap();
                        break;
                    case RmLog.BackupDone:
                        ui.Text($"Backup finished, {arg:0.0} GB").Key(1).FontSize(Look.Small).Wrap();
                        break;
                    case RmLog.RestartAsked:
                        ui.Text("Restart sent by you").Key(1).FontSize(Look.Small).Wrap();
                        break;
                    case RmLog.Back:
                        ui.Text("Back online after a restart").Key(1).FontSize(Look.Small).Wrap();
                        break;
                    case RmLog.WakeAsked:
                        ui.Text("Wake sent by you").Key(1).FontSize(Look.Small).Wrap();
                        break;
                    case RmLog.Woke:
                        ui.Text("Woke up and reported in").Key(1).FontSize(Look.Small).Wrap();
                        break;
                    case RmLog.UpdatesStarted:
                        ui.Text($"Installing {arg:0} updates, sent by you").Key(1).FontSize(Look.Small).Wrap();
                        break;
                    case RmLog.UpdatesDone:
                        ui.Text($"Installed {arg:0} updates").Key(1).FontSize(Look.Small).Wrap();
                        break;
                    case RmLog.Script:
                        int script = (int)(arg / RmScriptStride);
                        float result = arg - script * RmScriptStride;
                        switch (script)
                        {
                            case RmScriptCleanUp:
                                ui.Text($"Clean up disk: {result:0.0} GB freed").Key(1).FontSize(Look.Small).Wrap();
                                break;
                            case RmScriptBackup:
                                ui.Text($"Run backup now: {result:0.0} GB backed up").Key(1)
                                    .FontSize(Look.Small).Wrap();
                                break;
                            default:
                                ui.Text($"{RmScripts[script]}: done").Key(1).FontSize(Look.Small).Wrap();
                                break;
                        }
                        break;
                }
                ui.Text(RmAgo(buffer, _rmClock - _rmLogAt[slot])).Key(2).FontSize(Look.Caption).TextColor(t.MutedText);
            }
        }
    }

    // The alerts feed: newest first. Click one to show its device; the tick acknowledges it.
    private void RmAlerts(Ui<Msg> ui, int key, Theme t)
    {
        using (ui.Column().Key(key).Role(Role.Group).Label("Alerts")
            .Width(340).Gap(12).Padding(new Edges(16, 18, 16, 16))
            .Radius(Look.CardRadius).Fill(t.Surface).Border(1, t.Border)
            .Begin())
        {
            using (ui.Row().Key(1).FillWidth().Gap(8).AlignItems(Align.Center).Begin())
            {
                // The badge counts what still needs looking at, as the summary does; cleared ones wait to be
                // acknowledged.
                int open = 0;
                for (int i = 0; i < _rmAlertCount; i++)
                {
                    if (!_rmAlertCleared[i])
                        open++;
                }
                ColorF errorTint = t.Error.WithAlpha(0.16f);
                ColorF badgeFill = open == 0 ? t.Track : errorTint;
                ColorF badgeInk = open == 0 ? t.MutedText : t.Readable(t.Error, errorTint);
                ui.Text("Alerts").Key(1).FontSize(Look.Lead).Bold();
                ui.Text($"{open}").Key(2)
                    .Padding(7, 2)
                    .Radius(9).Fill(badgeFill).TextColor(badgeInk).FontSize(Look.Caption).Bold()
                    .Tooltip("Open alerts");
                ui.Spacer().Key(3);
                ui.Button(new Msg(Act.RmAckAll), "Acknowledge all").Key(4).Disabled(_rmAlertCount == 0);
            }
            using (ui.Column().Key(2).Role(Role.List).Label("Alerts")
                .FillWidth().Grow().MinHeight(200).Gap(8)
                .Scroll().Animate(t.Spring)
                .Begin())
            {
                for (int i = 0; i < _rmAlertCount; i++)
                    RmAlertRow(ui, t, i);
                if (_rmAlertCount == 0)
                {
                    using (ui.Column().Key(1).FillWidth().Padding(0, 40).Gap(8).AlignItems(Align.Center).Begin())
                    {
                        ui.Icon(Look.Check).Key(1).Size(28, 28).TextColor(t.Success).Role(Role.Decoration);
                        ui.Text("All clear").Key(2).Bold();
                        ui.Text("New alerts show up here.").Key(3).FontSize(Look.Small).TextColor(t.MutedText);
                    }
                }
            }
        }
    }

    private void RmAlertRow(Ui<Msg> ui, Theme t, int alert)
    {
        int index = _rmAlertDevice[alert];
        RmDevice device = _rmDevices![index];
        bool cleared = _rmAlertCleared[alert];
        ColorF colour;
        if (cleared)
            colour = t.Success;
        else if (_rmAlertCritical[alert])
            colour = t.Error;
        else
            colour = t.Warning;
        bool selected = index == _rmSelected;
        ColorF fill = selected ? t.Selection : ColorF.Transparent;
        ColorF hover = selected ? t.Selection : t.Hover;
        float arg = _rmAlertArg[alert];
        Span<char> buffer = stackalloc char[24];
        string name = RmAlertNames[(int)_rmAlertKind[alert]];
        using (ui.Row().Key(10_000 + _rmAlertId[alert]).Role(Role.ListItem).Label(name)
            .FillWidth().Gap(10).Padding(10, 10).AlignItems(Align.Start)
            .Radius(10).Fill(fill).HoverFill(hover).Border(1, t.Border)
            .OnClick(new Msg(Act.RmAlertOpen, index)).Transition(Transition.Slide(TransitionEdge.Right))
            .Begin())
        {
            ui.Box().Key(1).Size(4, 36).Radius(2).Fill(colour).Role(Role.Decoration);
            using (ui.Column().Key(2).Grow().Gap(3).Begin())
            {
                switch (_rmAlertKind[alert])
                {
                    case RmAlert.Cpu:
                        ui.Text("Processor above 90%").Key(1).Bold().Wrap();
                        break;
                    case RmAlert.Disk:
                        ui.Text($"Disk C: {arg:0}% full").Key(1).Bold().Wrap();
                        break;
                    case RmAlert.Offline:
                        ui.Text("Not responding").Key(1).Bold().Wrap();
                        break;
                    case RmAlert.Backup:
                        ui.Text("Backup failed: destination unreachable").Key(1).Bold().Wrap();
                        break;
                    default:
                        ui.Text($"Antivirus definitions {arg:0} days old").Key(1).Bold().Wrap();
                        break;
                }
                ui.Text($"{device.Name} · {RmAgo(buffer, _rmClock - _rmAlertAt[alert])}").Key(2)
                    .FontSize(Look.Small).TextColor(t.MutedText);
                if (cleared)
                {
                    ui.Text("Cleared").Key(3).FontSize(Look.Caption).Bold().TextColor(t.Success);
                }
                else if (_rmAlertRepeats[alert] > 0)
                {
                    // Each its own ui.Text: an interpolation inside a ?: is made into a string first, every render.
                    Element<Msg> again;
                    if (_rmAlertRepeats[alert] == 1)
                        again = ui.Text("Back again");
                    else
                        again = ui.Text($"Back again, {_rmAlertRepeats[alert] + 1} times now");
                    again.Key(3).FontSize(Look.Caption).Bold().TextColor(colour);
                }
            }
            IconButton(ui, 3, Look.Check, "Acknowledge", t.MutedText, new Msg(Act.RmAck, _rmAlertId[alert]));
        }
    }

    private void UpdateRmm(UiContext ctx, Msg msg)
    {
        if (_rmDevices == null)
            return;
        RmDevice device = _rmDevices[_rmSelected];
        switch (msg.Action)
        {
            case Act.RmFilter:
                _rmFilter = msg.Id;
                RmRebuild();
                break;
            case Act.RmSearch:
                if (_rmSearchVersion == _rmSearch.TextVersion)
                    break;
                _rmSearchVersion = _rmSearch.TextVersion;
                RmRebuild();
                break;
            case Act.RmTable:
                switch (_rmTable.Action)
                {
                    case TableAction.Sort:
                        RmRebuild();
                        break;
                    case TableAction.Select or TableAction.Activate:
                        int row = _rmTable.FocusRow;
                        if (row < 0 || row >= _rmCount)
                            break;
                        // One device at a time: the panel below shows it.
                        _rmTable.ClearSelection();
                        _rmTable.Select(row);
                        if (_rmSelected != _rmRows[row])
                        {
                            _rmSelected = _rmRows[row];
                            _rmMenu = false;
                        }
                        break;
                }
                break;
            case Act.RmAlertOpen:
                _rmSelected = msg.Id;
                _rmMenu = false;
                // A device the filter or search hides: show everything again, so it's in the table.
                if (Array.IndexOf(_rmRows, _rmSelected, 0, _rmCount) < 0)
                {
                    _rmFilter = 0;
                    _rmSearch.SetText("");
                    _rmSearchVersion = _rmSearch.TextVersion;
                }
                RmRebuild();
                ScrollToRow("rm-table", Array.IndexOf(_rmRows, _rmSelected, 0, _rmCount));
                break;
            case Act.RmAck:
                RmAck(msg.Id);
                break;
            case Act.RmAckAll:
                _rmAlertCount = 0;
                if (_rmFilter == RmShowAlerts)
                    RmRebuild();
                break;
            case Act.RmRestart:
                _rmConfirm = true;
                break;
            case Act.RmRestartNo:
                _rmConfirm = false;
                break;
            case Act.RmRestartYes:
                _rmConfirm = false;
                if (device.State != RmState.Online)
                    break;
                device.State = RmState.Restarting;
                device.JobEnd = _rmClock + 9;
                device.Hot = 0;
                RmClear(_rmSelected, RmAlert.Cpu);
                RmNote(_rmSelected, RmLog.RestartAsked, 0, _rmClock);
                RmRebuild();
                break;
            case Act.RmWake:
                if (device.State != RmState.Offline || device.Kind == RmLaptop)
                    break;
                device.State = RmState.Waking;
                device.JobEnd = _rmClock + 7;
                RmNote(_rmSelected, RmLog.WakeAsked, 0, _rmClock);
                RmRebuild();
                break;
            case Act.RmMenu:
                _rmMenu = true;
                break;
            case Act.RmMenuClose:
                _rmMenu = false;
                break;
            case Act.RmScript:
                _rmMenu = false;
                if (device.State != RmState.Online || device.Updating || device.Script >= 0)
                    break;
                device.Script = msg.Id;
                device.JobEnd = _rmClock + RmScriptSeconds[msg.Id];
                break;
            case Act.RmUpdates:
                if (device.State != RmState.Online || device.Patches == 0 || device.Updating || device.Script >= 0)
                    break;
                device.Updating = true;
                device.PatchesStart = device.Patches;
                device.JobEnd = _rmClock + 1.6;
                RmNote(_rmSelected, RmLog.UpdatesStarted, device.Patches, _rmClock);
                break;
        }
    }
}
