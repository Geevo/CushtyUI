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
    private const int FleetDeviceCount = 24;
    private const int FleetHistory = 60;      // seconds of processor and memory kept for the charts
    private const int FleetAlertMax = 24;
    private const int FleetLogMax = 64;
    private const float FactsInARow = 1300; // a device's four facts share one row from this window width

    // Kinds of device, an index into FleetKinds; 0 is a desktop.
    private const int FleetLaptop = 1;
    private const int FleetServer = 2;

    // The table's filters, an index into FleetFilters.
    private const int FleetShowOnline = 1;
    private const int FleetShowOffline = 2;
    private const int FleetShowAlerts = 3;

    // Scripts with something to report, an index into FleetScripts.
    private const int FleetScriptCleanUp = 0;
    private const int FleetScriptPrintSpooler = 2;
    private const int FleetScriptBackup = 3;
    // A script's log entry keeps which script it was in the hundred thousands and what it did below them.
    private const int FleetScriptStride = 100_000;

    private enum FleetState : byte { Online, Offline, Restarting, Waking }

    private enum FleetAlert : byte { Cpu, Disk, Offline, Backup, Antivirus }

    private enum FleetLog : byte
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

    private sealed class FleetDevice
    {
        public string Name = "";
        public string Who = "";
        public string Ip = "";
        public int Client;
        public int Os;
        public int Kind;             // a desktop (0), FleetLaptop or FleetServer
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
        public FleetState State;
        public double Since;         // up since, or offline since
        public double JobEnd;        // when the job in hand next moves
        public bool Updating;
        public bool NeedsReboot;
        public bool Spiky;
        public readonly PlotSeries CpuHist = new(FleetHistory);
        public readonly PlotSeries MemHist = new(FleetHistory);
    }

    private static readonly string[] FleetClients =
    [
        "Alder & Finch Law", "Bluewater Dental", "Copperline Logistics", "Fernhill School", "Harbour Street Bakery",
        "Northgate Vets",
    ];
    private static readonly string[] FleetOsNames =
    [
        "Windows 11 Pro", "Windows 10 Pro", "Windows Server 2022", "Windows Server 2019", "Ubuntu 24.04 LTS",
        "macOS 15",
    ];
    private static readonly string[] FleetKinds = ["Desktop", "Laptop", "Server"];
    private static readonly string[] FleetFilters = ["All", "Online", "Offline", "With alerts"];
    private static readonly string[] FleetScripts =
    [
        "Clean up disk", "Flush DNS cache", "Restart print spooler", "Run backup now",
    ];
    private static readonly double[] FleetScriptSeconds = [4, 2, 3, 6];
    private static readonly string[] FleetAlertNames =
    [
        "Processor alert", "Disk alert", "Offline alert", "Backup alert", "Antivirus alert",
    ];

    private FleetDevice[]? _fleetDevices;
    private readonly int[] _fleetRows = new int[FleetDeviceCount];
    private int _fleetCount;
    private int _fleetSelected;
    private int _fleetFilter;
    private int _fleetSearchVersion;
    private readonly TextEditor _fleetSearch = new(32) { KeepsUndo = false };
    private readonly TableState _fleetTable = new(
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
    private bool _fleetConfirm;
    private bool _fleetMenu;
    private uint _fleetRng = 0x2545F491;
    private double _fleetStart = -1;
    private double _fleetClock;
    private double _fleetNext;

    // Alerts, newest first: what, on which device, how bad, since when, cleared or not.
    private readonly int[] _fleetAlertId = new int[FleetAlertMax];
    private readonly int[] _fleetAlertDevice = new int[FleetAlertMax];
    private readonly FleetAlert[] _fleetAlertKind = new FleetAlert[FleetAlertMax];
    private readonly bool[] _fleetAlertCritical = new bool[FleetAlertMax];
    private readonly bool[] _fleetAlertCleared = new bool[FleetAlertMax];
    private readonly double[] _fleetAlertAt = new double[FleetAlertMax];
    private readonly float[] _fleetAlertArg = new float[FleetAlertMax];
    private readonly int[] _fleetAlertRepeats = new int[FleetAlertMax];
    private int _fleetAlertCount;
    private int _fleetAlertNextId = 1;

    // What happened to each device, a ring of the latest across all of them.
    private readonly int[] _fleetLogDevice = new int[FleetLogMax];
    private readonly int[] _fleetLogId = new int[FleetLogMax];
    private readonly FleetLog[] _fleetLogKind = new FleetLog[FleetLogMax];
    private readonly float[] _fleetLogArg = new float[FleetLogMax];
    private readonly double[] _fleetLogAt = new double[FleetLogMax];
    private int _fleetLogNext;

    // A number from 0 up to 1: xorshift32, the same sequence every run, so the page draws the same each time.
    private float FleetRand()
    {
        uint state = _fleetRng;
        state ^= state << 13;
        state ^= state >> 17;
        state ^= state << 5;
        _fleetRng = state;
        return state / 4294967296f; // 2^32
    }

    // A normally distributed number, mean 0 and standard deviation 1, by the Box-Muller transform.
    private float FleetGauss()
    {
        float radial = FleetRand() + 1e-7f; // never 0, for the log
        float angular = FleetRand();
        return MathF.Sqrt(-2 * MathF.Log(radial)) * MathF.Cos(2 * MathF.PI * angular);
    }

    // The first four operating systems in FleetOsNames.
    private static bool FleetIsWindows(FleetDevice device) => device.Os < 4;

    private static FleetDevice FleetMake(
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
        return new FleetDevice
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

    private void FleetInit()
    {
        // Name, client, operating system, kind, who uses it, the IP address's last part, memory and disks in GB,
        // the usual processor and memory load in percent, how full the disks are, and updates waiting.
        _fleetDevices =
        [
            FleetMake("AF-DC-01", 0, 2, 2, "Domain controller", 10, 32, 480, 0, 9, 41, 0.38f, 0, 0),
            FleetMake("AF-PARTNER-01", 0, 0, 0, "Eleanor Finch", 21, 16, 512, 0, 12, 58, 0.61f, 0, 0),
            FleetMake("AF-PARTNER-03", 0, 0, 1, "Tom Alder", 23, 16, 512, 0, 8, 52, 0.47f, 0, 4),
            FleetMake("AF-PARALEGAL-02", 0, 0, 0, "Sana Qureshi", 32, 16, 256, 0, 15, 63, 0.72f, 0, 0),
            FleetMake("AF-RECEPTION", 0, 1, 0, "Front desk", 40, 8, 256, 0, 6, 71, 0.55f, 0, 7),
            FleetMake("BW-IMAGING-01", 1, 2, 2, "X-ray imaging", 10, 64, 960, 4000, 35, 66, 0.52f, 0.71f, 0),
            FleetMake("BW-SURGERY-1", 1, 0, 0, "Surgery 1", 31, 16, 512, 0, 11, 49, 0.33f, 0, 0),
            FleetMake("BW-SURGERY-2", 1, 0, 0, "Surgery 2", 32, 16, 512, 0, 10, 47, 0.36f, 0, 0),
            FleetMake("BW-FRONT-01", 1, 0, 0, "Reception", 40, 8, 256, 0, 14, 74, 0.62f, 0, 2),
            FleetMake("CL-FS-01", 2, 2, 2, "File server", 10, 32, 1920, 0, 18, 55, 0.94f, 0, 0),
            FleetMake("CL-WMS-01", 2, 4, 2, "Warehouse system", 11, 32, 480, 0, 27, 62, 0.44f, 0, 3),
            FleetMake("CL-DISPATCH-01", 2, 0, 0, "Dispatch", 30, 16, 512, 0, 22, 68, 0.58f, 0, 0),
            FleetMake("CL-DRIVER-07", 2, 0, 1, "Marcus Bell", 57, 8, 256, 0, 7, 61, 0.49f, 0, 3),
            FleetMake("CL-ACCOUNTS-MAC", 2, 5, 1, "Julia Okafor", 61, 16, 512, 0, 9, 57, 0.66f, 0, 1),
            FleetMake("FH-SRV-01", 3, 3, 2, "Domain controller", 10, 32, 960, 0, 12, 48, 0.57f, 0, 0),
            FleetMake("FH-LAB-04", 3, 0, 0, "IT lab", 104, 8, 256, 0, 5, 39, 0.41f, 0, 0),
            FleetMake("FH-LAB-07", 3, 0, 0, "IT lab", 107, 8, 256, 0, 5, 38, 0.40f, 0, 0),
            FleetMake("FH-OFFICE-02", 3, 1, 0, "School office", 22, 8, 256, 0, 13, 76, 0.81f, 0, 12),
            FleetMake("FH-HEAD-01", 3, 5, 1, "Head teacher", 25, 16, 512, 0, 8, 54, 0.39f, 0, 0),
            FleetMake("HS-POS-01", 4, 1, 0, "Till 1", 20, 8, 128, 0, 4, 46, 0.52f, 0, 0),
            FleetMake("HS-OFFICE", 4, 0, 1, "Dee Harbour", 21, 16, 512, 0, 9, 59, 0.44f, 0, 0),
            FleetMake("NV-SRV-01", 5, 2, 2, "Practice server", 10, 32, 960, 0, 16, 51, 0.63f, 0, 0),
            FleetMake("NV-CONSULT-1", 5, 0, 0, "Consult room 1", 31, 16, 256, 0, 10, 56, 0.48f, 0, 0),
            FleetMake("NV-RECEPTION-02", 5, 0, 1, "Reception", 40, 8, 256, 0, 8, 60, 0.57f, 0, 5),
        ];
        const int ImagingServer = 5;
        const int FileServer = 9;
        const int Till = 19;
        const int Lab = 16;
        const int Reception = 23;
        const int Partner = 2;
        _fleetDevices[ImagingServer].Spiky = true;
        FleetDevice lab = _fleetDevices[Lab];
        FleetDevice reception = _fleetDevices[Reception];
        lab.State = FleetState.Offline;
        reception.State = FleetState.Offline;
        lab.Since = -2 * 3600 - 640;         // off since a couple of hours ago
        reception.Since = -3 * 86400 - 5000; // and since three days ago

        // A minute of history for each, as if the console had been open all along. The ones offline have none.
        for (int i = 0; i < _fleetDevices.Length; i++)
        {
            FleetDevice device = _fleetDevices[i];
            device.CpuHist.SetRange(0, 100);
            device.MemHist.SetRange(0, 100);
            bool online = device.State == FleetState.Online;
            if (online)
                device.Since = -(1 + FleetRand() * 20) * 86400; // up for one to 21 days
            for (int sample = 0; sample < FleetHistory; sample++)
            {
                FleetSample(device, sample);
                device.CpuHist.Add(online ? device.Cpu : float.NaN);
                device.MemHist.Add(online ? device.Mem : float.NaN);
            }
        }

        FleetRaise(FileServer, FleetAlert.Disk, true, 94, -26 * 60);
        FleetRaise(Reception, FleetAlert.Offline, false, 0, reception.Since + 900);
        FleetRaise(Till, FleetAlert.Backup, true, 0, -7 * 3600 - 1200);
        FleetRaise(Lab, FleetAlert.Offline, false, 0, lab.Since + 900);
        FleetRaise(Partner, FleetAlert.Antivirus, false, 6, -50 * 60);
        // Last night's backups, seven hours ago and a minute apart, each 4 GB and a fortieth of the disk's contents;
        // all but the till's, which failed.
        for (int i = 0; i < _fleetDevices.Length; i++)
        {
            FleetDevice device = _fleetDevices[i];
            if (i != Till && device.State == FleetState.Online)
                FleetNote(i, FleetLog.BackupDone, 4 + device.DiskGb * device.DiskUsed / 40, -(7 * 3600 - i * 61));
        }
        // This morning's patch scans, three hours ago.
        for (int i = 0; i < _fleetDevices.Length; i++)
        {
            if (_fleetDevices[i].State == FleetState.Online)
                FleetNote(i, FleetLog.Scan, _fleetDevices[i].Patches, -(3 * 3600 + i * 97));
        }
        _fleetSelected = ImagingServer;
        FleetRebuild();
    }

    // One second of a device: its processor wanders about its usual load with the odd burst, its memory drifts.
    // The imaging server renders a scan every minute and a half and pins its processor for 14 s while it does.
    private void FleetSample(FleetDevice device, int second)
    {
        float target = device.CpuBase;
        if (device.Spiky && second % 90 is >= 62 and < 76)
            target = 97;
        else if (FleetRand() < 0.03f)
            target += 30;
        float pull = device.Spiky ? 0.45f : 0.3f; // how much of the way to the target it goes each second
        float noise = device.Spiky ? 1.5f : 2.5f;
        device.Cpu = Math.Clamp(device.Cpu + (target - device.Cpu) * pull + FleetGauss() * noise, 1, 100);
        device.Mem = Math.Clamp(device.Mem + (device.MemBase - device.Mem) * 0.05f + FleetGauss() * 0.5f, 5, 99);
    }

    private double RmmNextTick() => _page != Page.Rmm || _fleetDevices == null ? double.PositiveInfinity : _fleetNext;

    private void RmmTick(double now)
    {
        if (_page != Page.Rmm || _fleetDevices == null || now < _fleetNext)
            return;
        if (_fleetStart < 0)
            _fleetStart = now;
        _fleetClock = now - _fleetStart;
        _fleetNext = now + 1;
        int second = (int)_fleetClock;
        bool changed = false;
        for (int i = 0; i < _fleetDevices.Length; i++)
        {
            FleetDevice device = _fleetDevices[i];
            if (device.State == FleetState.Online)
            {
                FleetSample(device, second);
                FleetWatch(i);
            }
            device.CpuHist.Add(device.State == FleetState.Online ? device.Cpu : float.NaN);
            device.MemHist.Add(device.State == FleetState.Online ? device.Mem : float.NaN);
            if (_fleetClock >= device.JobEnd && device.JobEnd > 0)
                changed |= FleetJob(i);
        }
        if (changed)
            FleetRebuild();
    }

    // Raises the processor alert after five seconds pinned, and clears it once the load is back down.
    private void FleetWatch(int index)
    {
        FleetDevice device = _fleetDevices![index];
        if (device.Cpu > 90)
        {
            if (++device.Hot == 5 && FleetOpen(index, FleetAlert.Cpu) < 0)
                FleetRaise(index, FleetAlert.Cpu, true, device.Cpu, _fleetClock);
        }
        else if (device.Cpu < 70)
        {
            device.Hot = 0;
            FleetClear(index, FleetAlert.Cpu);
        }
    }

    // The job in hand moves on: a restart or wake finishes, an update installs, a script ends. True when the
    // device came back online, so the table's filters and sort see it.
    private bool FleetJob(int index)
    {
        FleetDevice device = _fleetDevices![index];
        device.JobEnd = 0;
        if (device.State is FleetState.Restarting or FleetState.Waking)
        {
            bool woke = device.State == FleetState.Waking;
            device.State = FleetState.Online;
            device.Since = _fleetClock;
            device.NeedsReboot = false;
            device.Cpu = 70; // starting up
            device.Mem = device.MemBase * 0.7f;
            FleetNote(index, woke ? FleetLog.Woke : FleetLog.Back, 0, _fleetClock);
            FleetClear(index, FleetAlert.Offline);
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
                device.JobEnd = _fleetClock + 0.5 + FleetRand() * 1.2; // one or two seconds each
                return false;
            }
            device.Updating = false;
            device.NeedsReboot = FleetIsWindows(device);
            FleetNote(index, FleetLog.UpdatesDone, device.PatchesStart, _fleetClock);
            FleetClear(index, FleetAlert.Antivirus);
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
                case FleetScriptCleanUp:
                    // Temp files, old updates and logs: a few percent of the system disk back.
                    float freed = MathF.Min(device.DiskUsed - 0.2f, 0.05f + FleetRand() * 0.03f);
                    result = freed * device.DiskGb;
                    device.DiskUsed -= freed;
                    if (device.DiskUsed < 0.9f)
                        FleetClear(index, FleetAlert.Disk);
                    break;
                case FleetScriptBackup:
                    result = 6 + device.DiskGb * device.DiskUsed / 40; // GB backed up
                    FleetClear(index, FleetAlert.Backup);
                    break;
            }
            FleetNote(index, FleetLog.Script, script * FleetScriptStride + result, _fleetClock);
            _toasts.Show($"{FleetScripts[script]} finished on {device.Name}.", NoticeKind.Success, timeout: 3);
            return true;
        }
        return false;
    }

    private void FleetRaise(int device, FleetAlert kind, bool critical, float arg, double at)
    {
        // The same thing again on the same device opens its cleared alert again, at the top, not another one.
        for (int i = 0; i < _fleetAlertCount; i++)
        {
            if (_fleetAlertDevice[i] != device || _fleetAlertKind[i] != kind)
                continue;
            _fleetAlertCleared[i] = false;
            _fleetAlertAt[i] = at;
            _fleetAlertArg[i] = arg;
            _fleetAlertRepeats[i]++;
            FleetSortAlerts();
            if (_fleetFilter == FleetShowAlerts)
                FleetRebuild();
            return;
        }
        int kept = Math.Min(_fleetAlertCount, FleetAlertMax - 1);
        // Newest first: the older ones move down one, and the oldest goes when the feed is full.
        for (int i = kept; i > 0; i--)
        {
            _fleetAlertId[i] = _fleetAlertId[i - 1];
            _fleetAlertDevice[i] = _fleetAlertDevice[i - 1];
            _fleetAlertKind[i] = _fleetAlertKind[i - 1];
            _fleetAlertCritical[i] = _fleetAlertCritical[i - 1];
            _fleetAlertCleared[i] = _fleetAlertCleared[i - 1];
            _fleetAlertAt[i] = _fleetAlertAt[i - 1];
            _fleetAlertArg[i] = _fleetAlertArg[i - 1];
            _fleetAlertRepeats[i] = _fleetAlertRepeats[i - 1];
        }
        _fleetAlertId[0] = _fleetAlertNextId++;
        _fleetAlertDevice[0] = device;
        _fleetAlertKind[0] = kind;
        _fleetAlertCritical[0] = critical;
        _fleetAlertCleared[0] = false;
        _fleetAlertAt[0] = at;
        _fleetAlertArg[0] = arg;
        _fleetAlertRepeats[0] = 0;
        _fleetAlertCount = kept + 1;
        FleetSortAlerts(); // the seeded ones arrive out of order
        if (_fleetFilter == FleetShowAlerts)
            FleetRebuild();
    }

    // Newest first, by insertion sort: the feed is short and nearly in order.
    private void FleetSortAlerts()
    {
        for (int i = 1; i < _fleetAlertCount; i++)
        {
            for (int j = i; j > 0 && _fleetAlertAt[j] > _fleetAlertAt[j - 1]; j--)
                FleetSwapAlerts(j, j - 1);
        }
    }

    private static void Swap<T>(T[] items, int first, int second)
        => (items[first], items[second]) = (items[second], items[first]);

    private void FleetSwapAlerts(int first, int second)
    {
        Swap(_fleetAlertId, first, second);
        Swap(_fleetAlertDevice, first, second);
        Swap(_fleetAlertKind, first, second);
        Swap(_fleetAlertCritical, first, second);
        Swap(_fleetAlertCleared, first, second);
        Swap(_fleetAlertAt, first, second);
        Swap(_fleetAlertArg, first, second);
        Swap(_fleetAlertRepeats, first, second);
    }

    // The alert of this kind on this device that hasn't cleared, or -1.
    private int FleetOpen(int device, FleetAlert kind)
    {
        for (int i = 0; i < _fleetAlertCount; i++)
        {
            if (_fleetAlertDevice[i] == device && _fleetAlertKind[i] == kind && !_fleetAlertCleared[i])
                return i;
        }
        return -1;
    }

    private void FleetClear(int device, FleetAlert kind)
    {
        int alert = FleetOpen(device, kind);
        if (alert < 0)
            return;
        _fleetAlertCleared[alert] = true;
        if (_fleetFilter == FleetShowAlerts)
            FleetRebuild();
    }

    private void FleetAck(int id)
    {
        for (int i = 0; i < _fleetAlertCount; i++)
        {
            if (_fleetAlertId[i] != id)
                continue;
            // Moved to the end, the rest keeping their order, and dropped.
            for (int j = i; j < _fleetAlertCount - 1; j++)
                FleetSwapAlerts(j, j + 1);
            _fleetAlertCount--;
            break;
        }
        if (_fleetFilter == FleetShowAlerts)
            FleetRebuild();
    }

    private bool FleetHasAlert(int device)
    {
        for (int i = 0; i < _fleetAlertCount; i++)
        {
            if (_fleetAlertDevice[i] == device && !_fleetAlertCleared[i])
                return true;
        }
        return false;
    }

    private int FleetAlertsOpen(bool critical)
    {
        int count = 0;
        for (int i = 0; i < _fleetAlertCount; i++)
        {
            if (!_fleetAlertCleared[i] && _fleetAlertCritical[i] == critical)
                count++;
        }
        return count;
    }

    private void FleetNote(int device, FleetLog kind, float arg, double at)
    {
        int slot = _fleetLogNext % FleetLogMax;
        _fleetLogDevice[slot] = device;
        _fleetLogKind[slot] = kind;
        _fleetLogArg[slot] = arg;
        _fleetLogAt[slot] = at;
        _fleetLogId[slot] = ++_fleetLogNext;
    }

    // The table's rows: the devices that pass the filter and the search, in the column's order.
    private void FleetRebuild()
    {
        FleetDevice[] devices = _fleetDevices!;
        ReadOnlySpan<char> query = _fleetSearch.Text.Trim();
        int count = 0;
        for (int i = 0; i < devices.Length; i++)
        {
            FleetDevice device = devices[i];
            bool pass = _fleetFilter switch
            {
                FleetShowOnline => device.State == FleetState.Online,
                FleetShowOffline => device.State != FleetState.Online,
                FleetShowAlerts => FleetHasAlert(i),
                _ => true,
            };
            if (pass && query.Length > 0)
                pass = FleetMatches(device, query);
            if (pass)
                _fleetRows[count++] = i;
        }
        _fleetCount = count;
        // Insertion sort: there are 24 at most, and no delegate to allocate.
        for (int i = 1; i < count; i++)
        {
            for (int j = i; j > 0 && FleetCompare(_fleetRows[j], _fleetRows[j - 1]) < 0; j--)
                (_fleetRows[j], _fleetRows[j - 1]) = (_fleetRows[j - 1], _fleetRows[j]);
        }
        _fleetTable.Reset(count);
        int row = Array.IndexOf(_fleetRows, _fleetSelected, 0, count);
        if (row >= 0)
        {
            _fleetTable.Select(row);
            _fleetTable.FocusRow = _fleetTable.Anchor = row;
        }
    }

    // The search finds a device by its name, who uses it, or its client.
    private static bool FleetMatches(FleetDevice device, ReadOnlySpan<char> query)
    {
        return device.Name.AsSpan().Contains(query, StringComparison.OrdinalIgnoreCase)
            || device.Who.AsSpan().Contains(query, StringComparison.OrdinalIgnoreCase)
            || FleetClients[device.Client].AsSpan().Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    private int FleetCompare(int left, int right)
    {
        FleetDevice first = _fleetDevices![left];
        FleetDevice second = _fleetDevices[right];
        int order = _fleetTable.SortColumn switch
        {
            1 => string.CompareOrdinal(FleetClients[first.Client], FleetClients[second.Client]),
            2 => string.CompareOrdinal(FleetOsNames[first.Os], FleetOsNames[second.Os]),
            3 => FleetCpuKey(first).CompareTo(FleetCpuKey(second)),
            4 => FleetMemKey(first).CompareTo(FleetMemKey(second)),
            5 => first.DiskUsed.CompareTo(second.DiskUsed),
            6 => first.Patches.CompareTo(second.Patches),
            7 => FleetSeenKey(first).CompareTo(FleetSeenKey(second)),
            _ => 0,
        };
        if (order == 0)
            order = string.CompareOrdinal(first.Name, second.Name);
        return _fleetTable.SortDescending ? -order : order;
    }

    // Sort keys: a device that isn't reporting sorts below any load, and one offline longest sorts last.
    private static float FleetCpuKey(FleetDevice device) => device.State == FleetState.Online ? device.Cpu : -1;
    private static float FleetMemKey(FleetDevice device) => device.State == FleetState.Online ? device.Mem : -1;
    private double FleetSeenKey(FleetDevice device)
    {
        return device.State == FleetState.Offline ? _fleetClock - device.Since : 0;
    }

    private static ReadOnlySpan<char> FleetAgo(Span<char> buffer, double seconds)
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

    private static ColorF FleetLoad(Theme theme, float percent)
    {
        return percent switch
        {
            >= 90 => theme.Error,
            >= 75 => theme.Warning,
            _ => theme.Accent,
        };
    }

    // A device's dot in the table: grey offline, accent while starting, otherwise the worst of its alerts.
    private ColorF FleetDot(Theme theme, int index)
    {
        FleetDevice device = _fleetDevices![index];
        if (device.State != FleetState.Online)
            return device.State == FleetState.Offline ? theme.MutedText.WithAlpha(0.6f) : theme.Accent;
        for (int i = 0; i < _fleetAlertCount; i++)
        {
            if (_fleetAlertDevice[i] == index && !_fleetAlertCleared[i] && _fleetAlertCritical[i])
                return theme.Error;
        }
        return FleetHasAlert(index) ? theme.Warning : theme.Success;
    }

    private void RmmPage(Ui<Command> ui)
    {
        if (_fleetDevices == null)
            FleetInit();
        Theme theme = ui.Theme;
        Header(ui, "SHOWCASE", "RMM",
            "The console a managed service provider watches all day: 24 devices at six made-up clients, each " +
            "reporting every second. Sort and filter the table, pick a device for its live charts, then restart " +
            "it, wake it, run a script or install its updates. Alerts come from what the devices do and clear " +
            "when the cause goes away.");
        FleetSummary(ui, 2, theme);
        FleetDevices(ui, 3, theme);
        using (ui.Row().Key(4).FillWidth().Gap(20).AlignItems(Align.Stretch).Begin())
        {
            FleetDetail(ui, 1, theme);
            FleetAlerts(ui, 2, theme);
        }
        if (_fleetConfirm)
        {
            Span<char> title = stackalloc char[48];
            ui.Confirm(
                Format(title, $"Restart {_fleetDevices![_fleetSelected].Name}?"),
                "Whoever is using it gets a minute's warning, then it restarts. It's back in about ten seconds.",
                "Restart",
                new Msg(Act.FleetRestartYes),
                new Msg(Act.FleetRestartNo)).Key(5);
        }
    }

    private void FleetSummary(Ui<Command> ui, int key, Theme theme)
    {
        FleetDevice[] devices = _fleetDevices!;
        int online = 0;
        int patched = 0;
        int waiting = 0;
        int behind = 0;
        int backups = 0;
        for (int i = 0; i < devices.Length; i++)
        {
            FleetDevice device = devices[i];
            if (device.State == FleetState.Online)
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
            if (FleetOpen(i, FleetAlert.Backup) < 0)
                backups++;
        }
        int critical = FleetAlertsOpen(true);
        int warnings = FleetAlertsOpen(false);
        ColorF alertsColour;
        if (critical > 0)
            alertsColour = theme.Error;
        else if (warnings > 0)
            alertsColour = theme.Warning;
        else
            alertsColour = theme.Success;
        using (ui.Grid().Key(key).FillWidth().Columns(ui.ByWidth(Wide, 2, 4)).Gap(20).Begin())
        {
            using (SummaryTile(ui, 1, theme, "Devices"))
            {
                ui.Text($"{online} online").Key(2).FontSize(28).Bold();
                ui.Text($"of {devices.Length} · {devices.Length - online} not responding").Key(3)
                    .Wrap().FontSize(Look.Small).TextColor(theme.MutedText);
            }
            using (SummaryTile(ui, 2, theme, "Alerts"))
            {
                ui.Text($"{critical + warnings} open").Key(2)
                    .FontSize(28).Bold().TextColor(alertsColour)
                    .Animate(theme.Spring);
                ui.Text($"{critical} critical · {warnings} {(warnings == 1 ? "warning" : "warnings")}").Key(3)
                    .Wrap().FontSize(Look.Small).TextColor(theme.MutedText);
            }
            using (SummaryTile(ui, 3, theme, "Patching"))
            {
                ui.Text($"{patched * 100 / devices.Length}%").Key(2).FontSize(28).Bold();
                if (waiting == 0)
                {
                    ui.Text("Every device is up to date").Key(3).FontSize(Look.Small).Wrap().TextColor(theme.MutedText);
                }
                else
                {
                    string devicesWord = behind == 1 ? "device" : "devices";
                    ui.Text($"up to date · {waiting} updates waiting on {behind} {devicesWord}").Key(3)
                        .Wrap().FontSize(Look.Small).TextColor(theme.MutedText);
                }
            }
            using (SummaryTile(ui, 4, theme, "Backups"))
            {
                ui.Text($"{backups} of {devices.Length}").Key(2).FontSize(28).Bold();
                ui.Text("Last night at 01:00").Key(3).FontSize(Look.Small).Wrap().TextColor(theme.MutedText);
            }
        }
    }

    private void FleetDevices(Ui<Command> ui, int key, Theme theme)
    {
        using (ui.Column().Key(key)
            .FillWidth().Height(480)
            .Radius(Look.CardRadius).Fill(theme.Surface).Border(1, theme.Border).Clip()
            .Begin())
        {
            using (ui.Row().Key(1).FillWidth().Padding(14, 10).Gap(12).AlignItems(Align.Center).Begin())
            {
                ui.Text("Devices").Key(1).FontSize(Look.Lead).Bold();
                ui.Text($"{_fleetCount} shown").Key(2).FontSize(Look.Caption).TextColor(theme.MutedText).Grow();
                using (ui.Segmented().Key(3).Label("Show").Begin())
                {
                    for (int i = 0; i < FleetFilters.Length; i++)
                        ui.Segment(_fleetFilter == i, new Msg(Act.FleetFilter, i), FleetFilters[i]).Key(i + 1);
                }
                using (ui.Row().Key(4)
                    .Width(230).Height(36).Gap(8).AlignItems(Align.Center).Padding(10, 0)
                    .Radius(Look.ControlRadius).Fill(theme.Field).Border(1, theme.FieldBorder).RingsFocus()
                    .Begin())
                {
                    ui.Icon(Look.Search).Key(1).Size(16, 16).TextColor(theme.MutedText).Role(Role.Decoration);
                    ui.TextField(_fleetSearch, "Device, client or user").Key("rm-search").Label("Search devices")
                        .Grow().Padding(0, 6)
                        .Fill(ColorF.Transparent).Border(0, ColorF.Transparent)
                        .OnChange(new Msg(Act.FleetSearch));
                }
            }
            ui.Box().Key(2).FillWidth().Height(1).Fill(theme.Border).Role(Role.Decoration);
            using (ui.Column().Key(3).FillWidth().Grow().Fill(theme.Background).Begin())
            {
                using (ChildScope<Command> rows = ui.Table(_fleetTable, _fleetCount, new Msg(Act.FleetTable))
                    .Key("rm-table").Label("Devices")
                    .Begin())
                {
                    for (int row = rows.First; row < rows.End; row++)
                        FleetRow(ui, theme, row);
                }
                if (_fleetCount == 0)
                {
                    ui.Text("No device matches.").Key(2)
                        .Absolute(0, 70).FillWidth()
                        .TextAlign(TextAlign.Center).TextColor(theme.MutedText);
                }
            }
        }
    }

    private void FleetRow(Ui<Command> ui, Theme theme, int row)
    {
        int index = _fleetRows[row];
        FleetDevice device = _fleetDevices![index];
        bool online = device.State == FleetState.Online;
        // Muted text on a selected row reads on the selection, not the page.
        ColorF muted = theme.Readable(theme.MutedText, _fleetTable.IsSelected(row) ? theme.Selection : default);
        using (ui.TableRow(_fleetTable, row).Begin())
        {
            using (ui.Row().Key(1).Gap(10).AlignItems(Align.Center).Begin())
            {
                ui.Box().Key(1).Size(8, 8).Radius(4).Fill(FleetDot(theme, index)).Role(Role.Decoration);
                ui.Text(device.Name).Key(2).Bold().Ellipsis().Grow();
            }
            ui.Text(FleetClients[device.Client]).Key(2).TextColor(muted);
            ui.Text(FleetOsNames[device.Os]).Key(3).TextColor(muted);
            if (online)
            {
                // The processor's load as a bar 52 px long, never less than a sliver.
                using (ui.Row().Key(4).Gap(8).AlignItems(Align.Center).Begin())
                {
                    float barWidth = MathF.Max(3, 52 * device.Cpu / 100);
                    using (ui.Box().Key(1).Size(52, 6).Radius(3).Fill(theme.Track).Clip().Role(Role.Decoration).Begin())
                        ui.Box().Key(1).Size(barWidth, 6).Radius(3).Fill(FleetLoad(theme, device.Cpu));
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
            ColorF diskColour = device.DiskUsed >= 0.9f ? theme.Error : theme.Text;
            ui.Text($"{device.DiskUsed * 100:0}%").Key(6).TextColor(diskColour);
            if (device.Patches == 0)
                ui.Text("None").Key(7).TextColor(muted);
            else
                ui.Text($"{device.Patches}").Key(7).TextColor(theme.Warning).Bold();
            switch (device.State)
            {
                case FleetState.Online:
                    ui.Text("Now").Key(8).TextColor(muted);
                    break;
                case FleetState.Restarting:
                    ui.Text("Restarting…").Key(8).TextColor(theme.AccentText);
                    break;
                case FleetState.Waking:
                    ui.Text("Waking…").Key(8).TextColor(theme.AccentText);
                    break;
                default:
                    Span<char> buffer = stackalloc char[24];
                    ui.Text(FleetAgo(buffer, _fleetClock - device.Since)).Key(8).TextColor(muted);
                    break;
            }
        }
    }

    // The device picked in the table: who it is, what it's doing, its charts, disks and what happened to it.
    private void FleetDetail(Ui<Command> ui, int key, Theme theme)
    {
        FleetDevice device = _fleetDevices![_fleetSelected];
        bool online = device.State == FleetState.Online;
        using (ui.Column().Key(key).Role(Role.Group).Label("Device")
            .Share().Gap(18).Padding(20)
            .Radius(Look.CardRadius).Fill(theme.Surface).Border(1, theme.Border)
            .Begin())
        {
            FleetDetailTitle(ui, 1, theme, device);
            FleetActions(ui, 2, theme, device);
            FleetJobLine(ui, 3, theme, device);
            FleetFacts(ui, 4, theme, device);
            using (ui.Row().Key(5).FillWidth().Gap(16).Begin())
            {
                float cpuNow = online ? device.Cpu : float.NaN;
                float memNow = online ? device.Mem : float.NaN;
                FleetChart(ui, 1, theme, device.CpuHist, "Processor", "Processor, the last minute", cpuNow);
                FleetChart(ui, 2, theme, device.MemHist, "Memory", "Memory, the last minute", memNow);
            }
            using (ui.Row().Key(6).FillWidth().Gap(24).AlignItems(Align.Start).Begin())
            {
                using (ui.Column().Key(1).Share().Gap(12).Begin())
                {
                    ui.Text("Disks").Key(1).FontSize(Look.Caption).Bold().TextColor(theme.MutedText);
                    FleetVolume(ui, 2, theme, "C:", device.DiskUsed, device.DiskGb);
                    if (device.Disk2Gb > 0)
                        FleetVolume(ui, 3, theme, "D:", device.Disk2Used, device.Disk2Gb);
                }
                FleetActivity(ui, 2, theme);
            }
        }
    }

    private static void FleetDetailTitle(Ui<Command> ui, int key, Theme theme, FleetDevice device)
    {
        using (ui.Row().Key(key).FillWidth().Gap(14).AlignItems(Align.Center).Begin())
        {
            GpuCs.Imaging.VectorPath icon = device.Kind switch
            {
                FleetServer => Look.Server,
                FleetLaptop => Look.Laptop,
                _ => Look.Monitor,
            };
            using (ui.Box().Key(1).Role(Role.Decoration)
                .Size(44, 44).Center()
                .Radius(12).Fill(theme.Accent.WithAlpha(0.14f))
                .Begin())
                ui.Icon(icon).Key(1).Size(22, 22).TextColor(theme.AccentText);
            using (ui.Column().Key(2).Gap(3).Grow().Begin())
            {
                ui.Text(device.Name).Key(1).FontSize(Look.Lead + 2).Bold();
                ui.Text($"{FleetClients[device.Client]} · {device.Who}").Key(2)
                    .Wrap().FontSize(Look.Small).TextColor(theme.MutedText);
            }
            FleetPill(ui, 3, theme, device);
        }
    }

    // What can be done to the device: wake or restart it, run a script, install its updates.
    private void FleetActions(Ui<Command> ui, int key, Theme theme, FleetDevice device)
    {
        bool online = device.State == FleetState.Online;
        bool busy = device.Updating || device.Script >= 0;
        using (ui.Row().Key(key).FillWidth().Gap(8).AlignItems(Align.Center).WrapItems().Begin())
        {
            if (device.State == FleetState.Offline)
            {
                bool wakes = device.Kind != FleetLaptop;
                string tip = wakes
                    ? "Send a wake-on-LAN packet from another device on its network"
                    : "Laptops don't wake over the network";
                ui.Button(new Msg(Act.FleetWake), "Wake").Key(1).Disabled(!wakes).Tooltip(tip);
            }
            else
            {
                ui.Button(new Msg(Act.FleetRestart), "Restart").Key(2).Disabled(!online || busy);
            }
            Act menuClick = _fleetMenu ? Act.FleetMenuClose : Act.FleetMenu;
            using (ui.Row().Key(3).Role(Role.Button).Label("Run script").Expanded(_fleetMenu).Disabled(!online || busy)
                .Gap(6).Padding(12, 0).Height(36).AlignItems(Align.Center)
                .Radius(Look.ControlRadius).Border(1, theme.FieldBorder).HoverFill(theme.Hover)
                .PressedFill(theme.Pressed)
                .OnClick(new Msg(menuClick))
                .Begin())
            {
                ui.Text("Run script").Key(1).Role(Role.Decoration);
                ui.Icon(Look.Chevron).Key(2).Size(14, 14).Rotate(90).TextColor(theme.MutedText).Role(Role.Decoration);
                if (_fleetMenu)
                {
                    using (ui.Menu().Key(3).OnDismiss(new Msg(Act.FleetMenuClose)).Label("Scripts").Begin())
                    {
                        for (int i = 0; i < FleetScripts.Length; i++)
                        {
                            // The print spooler is Windows' own.
                            bool unavailable = i == FleetScriptPrintSpooler && !FleetIsWindows(device);
                            ui.MenuItem(new Msg(Act.FleetScript, i), FleetScripts[i]).Key(i + 1)
                                .Disabled(unavailable);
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
                ui.Button(new Msg(Act.FleetUpdates), install, ButtonKind.Primary).Key(4).Disabled(!online || busy);
            }
            if (device.NeedsReboot)
            {
                using (ui.Row().Key(5)
                    .Gap(6).Padding(10, 6).AlignItems(Align.Center)
                    .Radius(8).Fill(theme.Warning.WithAlpha(0.14f))
                    .Begin())
                {
                    ui.Icon(Look.Revert).Key(1).Size(14, 14).TextColor(theme.Warning).Role(Role.Decoration);
                    ui.Text("Restart to finish installing").Key(2).FontSize(Look.Small).TextColor(theme.Warning);
                }
            }
        }
    }

    // Its operating system, address, how long it's been up or down, and what it is.
    private void FleetFacts(Ui<Command> ui, int key, Theme theme, FleetDevice device)
    {
        bool online = device.State == FleetState.Online;
        // The operating system is the longest fact ("Windows Server 2022"): its column is the widest.
        // Two to a row until the window has room for four, wider than the rest of the page needs.
        Element<Command> facts;
        if (ui.Below(FactsInARow))
            facts = ui.Grid().Columns(Track.Fr(1), Track.Fr(1));
        else
            facts = ui.Grid().Columns(Track.Fr(1.6f), Track.Fr(1.1f), Track.Fr(1), Track.Fr(1.1f));
        using (facts.Key(key).FillWidth().Gap(16).Begin())
        {
            using (FleetFact(ui, 1, theme, "Operating system"))
                ui.Text(FleetOsNames[device.Os]).Key(2).Wrap();
            using (FleetFact(ui, 2, theme, "IP address"))
                ui.Text(device.Ip).Key(2);
            using (FleetFact(ui, 3, theme, online ? "Up for" : "Offline for"))
            {
                bool settled = device.State is FleetState.Online or FleetState.Offline;
                double seconds = settled ? _fleetClock - device.Since : 0;
                if (device.State is FleetState.Restarting or FleetState.Waking)
                    ui.Text("Starting up").Key(2);
                else if (seconds < 3600)
                    ui.Text($"{(int)(seconds / 60)} min").Key(2);
                else if (seconds < 86400)
                    ui.Text($"{(int)(seconds / 3600)} h {(int)(seconds % 3600 / 60)} min").Key(2);
                else
                    ui.Text($"{(int)(seconds / 86400)} d {(int)(seconds % 86400 / 3600)} h").Key(2);
            }
            using (FleetFact(ui, 4, theme, "Hardware"))
                ui.Text($"{FleetKinds[device.Kind]}, {device.RamGb:0} GB").Key(2);
        }
    }

    // The selected device's latest four log entries, newest first.
    private void FleetActivity(Ui<Command> ui, int key, Theme theme)
    {
        using (ui.Column().Key(key).Share().Gap(10).Begin())
        {
            ui.Text("Activity").Key(1).FontSize(Look.Caption).Bold().TextColor(theme.MutedText);
            using (ui.Column().Key(2).Role(Role.List).Label("Activity")
                .FillWidth().Gap(8)
                .Animate(theme.Spring)
                .Begin())
            {
                int shown = 0;
                // Back through the ring from the newest; a slot never written, or one before the first, ends it.
                for (int back = 1; back <= FleetLogMax && shown < 4; back++)
                {
                    int slot = ((_fleetLogNext - back) % FleetLogMax + FleetLogMax) % FleetLogMax;
                    if (_fleetLogId[slot] == 0 || _fleetLogNext - back < 0)
                        break;
                    if (_fleetLogDevice[slot] != _fleetSelected)
                        continue;
                    FleetLogLine(ui, theme, slot);
                    shown++;
                }
            }
        }
    }

    private static void FleetPill(Ui<Command> ui, int key, Theme theme, FleetDevice device)
    {
        ColorF colour = device.State switch
        {
            FleetState.Online => theme.Success,
            FleetState.Offline => theme.MutedText,
            _ => theme.Accent,
        };
        string state = device.State switch
        {
            FleetState.Online => "Online",
            FleetState.Offline => "Offline",
            FleetState.Restarting => "Restarting",
            _ => "Waking",
        };
        ColorF fill = colour.WithAlpha(0.14f);
        using (ui.Row().Key(key)
            .Gap(7).Padding(11, 5).AlignItems(Align.Center)
            .Radius(14).Fill(fill)
            .Animate(theme.Spring)
            .Begin())
        {
            ui.Box().Key(1).Size(8, 8).Radius(4).Fill(colour).Role(Role.Decoration);
            ui.Text(state).Key(2).FontSize(Look.Small).Bold().TextColor(theme.Readable(colour, fill));
        }
    }

    // What the device is doing now, if anything: a restart, an update, a script.
    private void FleetJobLine(Ui<Command> ui, int key, Theme theme, FleetDevice device)
    {
        bool waiting = device.State is FleetState.Restarting or FleetState.Waking;
        if (!waiting && !device.Updating && device.Script < 0)
            return;
        using (ui.Column().Key(key)
            .FillWidth().Gap(8).Padding(14, 12)
            .Radius(10).Fill(theme.Accent.WithAlpha(0.08f)).Border(1, theme.Accent.WithAlpha(0.25f))
            .Begin())
        {
            using (ui.Row().Key(1).Gap(10).AlignItems(Align.Center).Begin())
            {
                ui.Spinner().Key(1).Size(16, 16).Label("Working");
                if (device.State == FleetState.Restarting)
                {
                    ui.Text("Restarting. It reports in again once Windows is up.").Key(2).FontSize(Look.Small);
                }
                else if (device.State == FleetState.Waking)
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
                    ui.Text($"Running {FleetScripts[device.Script]}…").Key(2).FontSize(Look.Small);
                }
            }
            if (device.Updating)
            {
                float done = (device.PatchesStart - device.Patches) / (float)device.PatchesStart;
                ui.Progress(done).Key(2).FillWidth().Label("Updates installed");
            }
        }
    }

    private static ChildScope<Command> FleetFact(Ui<Command> ui, int key, Theme theme, string name)
    {
        ChildScope<Command> fact = ui.Column().Key(key).Gap(4).Role(Role.Group).Label(name).Begin();
        ui.Text(name).Key(1).FontSize(Look.Caption).TextColor(theme.MutedText);
        return fact;
    }

    private static void FleetChart(
        Ui<Command> ui, int key, Theme theme, PlotSeries series, string name, string label, float now)
    {
        ColorF tone = float.IsNaN(now) ? theme.MutedText : FleetLoad(theme, now);
        using (ui.Column().Key(key).Share().Gap(8).Padding(14, 12).Radius(10).Border(1, theme.Border).Begin())
        {
            using (ui.Row().Key(1).FillWidth().AlignItems(Align.Center).Begin())
            {
                ui.Text(name).Key(1).FontSize(Look.Caption).Bold().TextColor(theme.MutedText).Grow();
                if (float.IsNaN(now))
                    ui.Text("No data").Key(2).FontSize(Look.Small).TextColor(theme.MutedText);
                else
                    ui.Text($"{now:0}%").Key(2).Bold().TextColor(theme.Readable(tone)).Animate(theme.Spring);
            }
            using (ui.Box().Key(2).FillWidth().Height(96).Clip().Snap().Begin())
            {
                // Grid lines at 75, 50 and 25%.
                for (int i = 1; i <= 3; i++)
                {
                    ui.Box().Key(10 + i).Role(Role.Decoration)
                        .Absolute(0, 24 * i).FillWidth().Height(1)
                        .Fill(theme.Border.WithAlpha(0.6f));
                }
                float areaAlpha = theme.IsDark ? 0.3f : 0.2f;
                ui.Plot(series, 1.75f, areaAlpha).Key(1).Label(label)
                    .Absolute(0, 0).FillWidth().Height(96)
                    .TextColor(tone)
                    .Animate(theme.Spring);
            }
            using (ui.Row().Key(3).FillWidth().Begin())
            {
                ui.Text("60 s ago").Key(1).FontSize(Look.Caption).TextColor(theme.MutedText).Grow();
                ui.Text("Now").Key(2).FontSize(Look.Caption).TextColor(theme.MutedText);
            }
        }
    }

    private static void FleetVolume(Ui<Command> ui, int key, Theme theme, string name, float used, float size)
    {
        ColorF colour = used switch
        {
            >= 0.9f => theme.Error,
            >= 0.8f => theme.Warning,
            _ => theme.Accent,
        };
        using (ui.Column().Key(key).FillWidth().Gap(6).Role(Role.Group).Label(name).Begin())
        {
            using (ui.Row().Key(1).FillWidth().Begin())
            {
                ui.Text(name).Key(1).Bold().Grow();
                if (size >= 1000)
                {
                    ui.Text($"{used * size / 1000:0.0} of {size / 1000:0.0} TB").Key(2)
                        .FontSize(Look.Small).TextColor(theme.MutedText);
                }
                else
                {
                    ui.Text($"{used * size:0} of {size:0} GB").Key(2).FontSize(Look.Small).TextColor(theme.MutedText);
                }
            }
            using (ui.Row().Key(2).Role(Role.Decoration)
                .FillWidth().Height(8)
                .Radius(4).Fill(theme.Track).Clip()
                .Begin())
            {
                ui.Box().Key(1).Share(used).FillHeight().Radius(4).Fill(colour);
                ui.Box().Key(2).Share(1 - used);
            }
        }
    }

    private void FleetLogLine(Ui<Command> ui, Theme theme, int slot)
    {
        float arg = _fleetLogArg[slot];
        FleetLog kind = _fleetLogKind[slot];
        Span<char> buffer = stackalloc char[24];
        using (ui.Row().Key(1000 + _fleetLogId[slot]).FillWidth().Gap(10).AlignItems(Align.Start).Begin())
        {
            bool good = kind is FleetLog.Back or FleetLog.Woke or FleetLog.UpdatesDone;
            ColorF dot = good ? theme.Success : theme.Border;
            using (ui.Box().Key(1).Size(6, 18).Center().Role(Role.Decoration).Begin())
                ui.Box().Key(1).Size(6, 6).Radius(3).Fill(dot);
            using (ui.Column().Key(2).Grow().Gap(2).Begin())
            {
                switch (kind)
                {
                    case FleetLog.Scan when arg == 0:
                        ui.Text("Patch scan: up to date").Key(1).FontSize(Look.Small).Wrap();
                        break;
                    case FleetLog.Scan:
                        ui.Text($"Patch scan: {arg:0} updates available").Key(1).FontSize(Look.Small).Wrap();
                        break;
                    case FleetLog.BackupDone:
                        ui.Text($"Backup finished, {arg:0.0} GB").Key(1).FontSize(Look.Small).Wrap();
                        break;
                    case FleetLog.RestartAsked:
                        ui.Text("Restart sent by you").Key(1).FontSize(Look.Small).Wrap();
                        break;
                    case FleetLog.Back:
                        ui.Text("Back online after a restart").Key(1).FontSize(Look.Small).Wrap();
                        break;
                    case FleetLog.WakeAsked:
                        ui.Text("Wake sent by you").Key(1).FontSize(Look.Small).Wrap();
                        break;
                    case FleetLog.Woke:
                        ui.Text("Woke up and reported in").Key(1).FontSize(Look.Small).Wrap();
                        break;
                    case FleetLog.UpdatesStarted:
                        ui.Text($"Installing {arg:0} updates, sent by you").Key(1).FontSize(Look.Small).Wrap();
                        break;
                    case FleetLog.UpdatesDone:
                        ui.Text($"Installed {arg:0} updates").Key(1).FontSize(Look.Small).Wrap();
                        break;
                    case FleetLog.Script:
                        int script = (int)(arg / FleetScriptStride);
                        float result = arg - script * FleetScriptStride;
                        switch (script)
                        {
                            case FleetScriptCleanUp:
                                ui.Text($"Clean up disk: {result:0.0} GB freed").Key(1).FontSize(Look.Small).Wrap();
                                break;
                            case FleetScriptBackup:
                                ui.Text($"Run backup now: {result:0.0} GB backed up").Key(1)
                                    .FontSize(Look.Small).Wrap();
                                break;
                            default:
                                ui.Text($"{FleetScripts[script]}: done").Key(1).FontSize(Look.Small).Wrap();
                                break;
                        }
                        break;
                }
                ui.Text(FleetAgo(buffer, _fleetClock - _fleetLogAt[slot])).Key(2).FontSize(Look.Caption)
                    .TextColor(theme.MutedText);
            }
        }
    }

    // The alerts feed: newest first. Click one to show its device; the tick acknowledges it.
    private void FleetAlerts(Ui<Command> ui, int key, Theme theme)
    {
        using (ui.Column().Key(key).Role(Role.Group).Label("Alerts")
            .Width(340).Gap(12).Padding(new Edges(16, 18, 16, 16))
            .Radius(Look.CardRadius).Fill(theme.Surface).Border(1, theme.Border)
            .Begin())
        {
            using (ui.Row().Key(1).FillWidth().Gap(8).AlignItems(Align.Center).Begin())
            {
                // The badge counts what still needs looking at, as the summary does; cleared ones wait to be
                // acknowledged.
                int open = 0;
                for (int i = 0; i < _fleetAlertCount; i++)
                {
                    if (!_fleetAlertCleared[i])
                        open++;
                }
                ColorF errorTint = theme.Error.WithAlpha(0.16f);
                ColorF badgeFill = open == 0 ? theme.Track : errorTint;
                ColorF badgeInk = open == 0 ? theme.MutedText : theme.Readable(theme.Error, errorTint);
                ui.Text("Alerts").Key(1).FontSize(Look.Lead).Bold();
                ui.Text($"{open}").Key(2)
                    .Padding(7, 2)
                    .Radius(9).Fill(badgeFill).TextColor(badgeInk).FontSize(Look.Caption).Bold()
                    .Tooltip("Open alerts");
                ui.Spacer().Key(3);
                ui.Button(new Msg(Act.FleetAckAll), "Acknowledge all").Key(4).Disabled(_fleetAlertCount == 0);
            }
            using (ui.Column().Key(2).Role(Role.List).Label("Alerts")
                .FillWidth().Grow().MinHeight(200).Gap(8)
                .Scroll().Animate(theme.Spring)
                .Begin())
            {
                for (int i = 0; i < _fleetAlertCount; i++)
                    FleetAlertRow(ui, theme, i);
                if (_fleetAlertCount == 0)
                {
                    using (ui.Column().Key(1).FillWidth().Padding(0, 40).Gap(8).AlignItems(Align.Center).Begin())
                    {
                        ui.Icon(Look.Check).Key(1).Size(28, 28).TextColor(theme.Success).Role(Role.Decoration);
                        ui.Text("All clear").Key(2).Bold();
                        ui.Text("New alerts show up here.").Key(3).FontSize(Look.Small).TextColor(theme.MutedText);
                    }
                }
            }
        }
    }

    private void FleetAlertRow(Ui<Command> ui, Theme theme, int alert)
    {
        int index = _fleetAlertDevice[alert];
        FleetDevice device = _fleetDevices![index];
        bool cleared = _fleetAlertCleared[alert];
        ColorF colour;
        if (cleared)
            colour = theme.Success;
        else if (_fleetAlertCritical[alert])
            colour = theme.Error;
        else
            colour = theme.Warning;
        bool selected = index == _fleetSelected;
        ColorF fill = selected ? theme.Selection : ColorF.Transparent;
        ColorF hover = selected ? theme.Selection : theme.Hover;
        float arg = _fleetAlertArg[alert];
        Span<char> buffer = stackalloc char[24];
        string name = FleetAlertNames[(int)_fleetAlertKind[alert]];
        using (ui.Row().Key(10_000 + _fleetAlertId[alert]).Role(Role.ListItem).Label(name)
            .FillWidth().Gap(10).Padding(10, 10).AlignItems(Align.Start)
            .Radius(10).Fill(fill).HoverFill(hover).Border(1, theme.Border)
            .OnClick(new Msg(Act.FleetAlertOpen, index)).Transition(Transition.Slide(TransitionEdge.Right))
            .Begin())
        {
            ui.Box().Key(1).Size(4, 36).Radius(2).Fill(colour).Role(Role.Decoration);
            using (ui.Column().Key(2).Grow().Gap(3).Begin())
            {
                switch (_fleetAlertKind[alert])
                {
                    case FleetAlert.Cpu:
                        ui.Text("Processor above 90%").Key(1).Bold().Wrap();
                        break;
                    case FleetAlert.Disk:
                        ui.Text($"Disk C: {arg:0}% full").Key(1).Bold().Wrap();
                        break;
                    case FleetAlert.Offline:
                        ui.Text("Not responding").Key(1).Bold().Wrap();
                        break;
                    case FleetAlert.Backup:
                        ui.Text("Backup failed: destination unreachable").Key(1).Bold().Wrap();
                        break;
                    default:
                        ui.Text($"Antivirus definitions {arg:0} days old").Key(1).Bold().Wrap();
                        break;
                }
                ui.Text($"{device.Name} · {FleetAgo(buffer, _fleetClock - _fleetAlertAt[alert])}").Key(2)
                    .FontSize(Look.Small).TextColor(theme.MutedText);
                if (cleared)
                {
                    ui.Text("Cleared").Key(3).FontSize(Look.Caption).Bold().TextColor(theme.Success);
                }
                else if (_fleetAlertRepeats[alert] > 0)
                {
                    // Each its own ui.Text: an interpolation inside a ?: is made into a string first, every render.
                    Element<Command> again;
                    if (_fleetAlertRepeats[alert] == 1)
                        again = ui.Text("Back again");
                    else
                        again = ui.Text($"Back again, {_fleetAlertRepeats[alert] + 1} times now");
                    again.Key(3).FontSize(Look.Caption).Bold().TextColor(colour);
                }
            }
            IconButton(ui, 3, Look.Check, "Acknowledge", theme.MutedText, new Msg(Act.FleetAck, _fleetAlertId[alert]));
        }
    }

    private void UpdateRmm(UiContext ctx, Msg msg)
    {
        if (_fleetDevices == null)
            return;
        FleetDevice device = _fleetDevices[_fleetSelected];
        switch (msg.Action)
        {
            case Act.FleetFilter:
                _fleetFilter = msg.Id;
                FleetRebuild();
                break;
            case Act.FleetSearch:
                if (_fleetSearchVersion == _fleetSearch.TextVersion)
                    break;
                _fleetSearchVersion = _fleetSearch.TextVersion;
                FleetRebuild();
                break;
            case Act.FleetTable:
                switch (_fleetTable.Action)
                {
                    case TableAction.Sort:
                        FleetRebuild();
                        break;
                    case TableAction.Select or TableAction.Activate:
                        int row = _fleetTable.FocusRow;
                        if (row < 0 || row >= _fleetCount)
                            break;
                        // One device at a time: the panel below shows it.
                        _fleetTable.ClearSelection();
                        _fleetTable.Select(row);
                        if (_fleetSelected != _fleetRows[row])
                        {
                            _fleetSelected = _fleetRows[row];
                            _fleetMenu = false;
                        }
                        break;
                }
                break;
            case Act.FleetAlertOpen:
                _fleetSelected = msg.Id;
                _fleetMenu = false;
                // A device the filter or search hides: show everything again, so it's in the table.
                if (Array.IndexOf(_fleetRows, _fleetSelected, 0, _fleetCount) < 0)
                {
                    _fleetFilter = 0;
                    _fleetSearch.SetText("");
                    _fleetSearchVersion = _fleetSearch.TextVersion;
                }
                FleetRebuild();
                ScrollToRow("rm-table", Array.IndexOf(_fleetRows, _fleetSelected, 0, _fleetCount));
                break;
            case Act.FleetAck:
                FleetAck(msg.Id);
                break;
            case Act.FleetAckAll:
                _fleetAlertCount = 0;
                if (_fleetFilter == FleetShowAlerts)
                    FleetRebuild();
                break;
            case Act.FleetRestart:
                _fleetConfirm = true;
                break;
            case Act.FleetRestartNo:
                _fleetConfirm = false;
                break;
            case Act.FleetRestartYes:
                _fleetConfirm = false;
                if (device.State != FleetState.Online)
                    break;
                device.State = FleetState.Restarting;
                device.JobEnd = _fleetClock + 9;
                device.Hot = 0;
                FleetClear(_fleetSelected, FleetAlert.Cpu);
                FleetNote(_fleetSelected, FleetLog.RestartAsked, 0, _fleetClock);
                FleetRebuild();
                break;
            case Act.FleetWake:
                if (device.State != FleetState.Offline || device.Kind == FleetLaptop)
                    break;
                device.State = FleetState.Waking;
                device.JobEnd = _fleetClock + 7;
                FleetNote(_fleetSelected, FleetLog.WakeAsked, 0, _fleetClock);
                FleetRebuild();
                break;
            case Act.FleetMenu:
                _fleetMenu = true;
                break;
            case Act.FleetMenuClose:
                _fleetMenu = false;
                break;
            case Act.FleetScript:
                _fleetMenu = false;
                if (device.State != FleetState.Online || device.Updating || device.Script >= 0)
                    break;
                device.Script = msg.Id;
                device.JobEnd = _fleetClock + FleetScriptSeconds[msg.Id];
                break;
            case Act.FleetUpdates:
                if (device.State != FleetState.Online || device.Patches == 0 || device.Updating || device.Script >= 0)
                    break;
                device.Updating = true;
                device.PatchesStart = device.Patches;
                device.JobEnd = _fleetClock + 1.6;
                FleetNote(_fleetSelected, FleetLog.UpdatesStarted, device.Patches, _fleetClock);
                break;
        }
    }
}
