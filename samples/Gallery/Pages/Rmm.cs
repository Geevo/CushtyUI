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
using static Parts;

public sealed partial class RmmPage
{
    private const int DeviceCount = 24;
    private const int HistorySeconds = 60;  // of processor and memory, kept for the charts
    private const int AlertMax = 24;
    private const int LogMax = 64;
    private const float FactsInARow = 1300; // a device's four facts share one row from this window width

    // Kinds of device, an index into Kinds; 0 is a desktop.
    private const int Laptop = 1;
    private const int Server = 2;

    // The table's filters, an index into Filters.
    private const int ShowOnline = 1;
    private const int ShowOffline = 2;
    private const int ShowAlerts = 3;

    // Scripts with something to report, an index into Scripts.
    private const int ScriptCleanUp = 0;
    private const int ScriptPrintSpooler = 2;
    private const int ScriptBackup = 3;
    // A script's log entry keeps which script it was in the hundred thousands and what it did below them.
    private const int ScriptStride = 100_000;

    private enum DeviceState : byte { Online, Offline, Restarting, Waking }

    private enum AlertKind : byte { Cpu, Disk, Offline, Backup, Antivirus }

    private enum LogKind : byte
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

    private sealed class Device
    {
        public string Name = "";
        public string Who = "";
        public string Ip = "";
        public int Client;
        public int Os;
        public int Kind;             // a desktop (0), Laptop or Server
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
        public DeviceState State;
        public double Since;         // up since, or offline since
        public double JobEnd;        // when the job in hand next moves
        public bool Updating;
        public bool NeedsReboot;
        public bool Spiky;
        public readonly PlotSeries CpuHist = new(HistorySeconds);
        public readonly PlotSeries MemHist = new(HistorySeconds);
    }

    private static readonly string[] Clients =
    [
        "Alder & Finch Law", "Bluewater Dental", "Copperline Logistics", "Fernhill School", "Harbour Street Bakery",
        "Northgate Vets",
    ];
    private static readonly string[] OperatingSystems =
    [
        "Windows 11 Pro", "Windows 10 Pro", "Windows Server 2022", "Windows Server 2019", "Ubuntu 24.04 LTS",
        "macOS 15",
    ];
    private static readonly string[] Kinds = ["Desktop", "Laptop", "Server"];
    private static readonly string[] Filters = ["All", "Online", "Offline", "With alerts"];
    private static readonly string[] Scripts =
    [
        "Clean up disk", "Flush DNS cache", "Restart print spooler", "Run backup now",
    ];
    private static readonly double[] ScriptSeconds = [4, 2, 3, 6];
    private static readonly string[] AlertNames =
    [
        "Processor alert", "Disk alert", "Offline alert", "Backup alert", "Antivirus alert",
    ];

    private readonly ToastState _toasts;
    private readonly Action<string, int> _scrollToRow;
    private readonly Device[] _devices;
    private readonly int[] _rows = new int[DeviceCount];
    private int _rowCount;
    private int _selected;
    private int _filter;
    private int _searchVersion;
    private readonly TextEditor _search = new(32) { KeepsUndo = false };
    private readonly TableState _table = new(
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
    private bool _confirmRestart;
    private bool _scriptMenu;
    private uint _random = 0x2545F491;
    private double _start = -1;
    private double _clock;
    private double _nextSecond;

    // Alerts, newest first: what, on which device, how bad, since when, cleared or not.
    private readonly int[] _alertId = new int[AlertMax];
    private readonly int[] _alertDevice = new int[AlertMax];
    private readonly AlertKind[] _alertKind = new AlertKind[AlertMax];
    private readonly bool[] _alertCritical = new bool[AlertMax];
    private readonly bool[] _alertCleared = new bool[AlertMax];
    private readonly double[] _alertAt = new double[AlertMax];
    private readonly float[] _alertArg = new float[AlertMax];
    private readonly int[] _alertRepeats = new int[AlertMax];
    private int _alertCount;
    private int _alertNextId = 1;

    // What happened to each device, a ring of the latest across all of them.
    private readonly int[] _logDevice = new int[LogMax];
    private readonly int[] _logId = new int[LogMax];
    private readonly LogKind[] _logKind = new LogKind[LogMax];
    private readonly float[] _logArg = new float[LogMax];
    private readonly double[] _logAt = new double[LogMax];
    private int _logNext;

    // A number from 0 up to 1: xorshift32, the same sequence every run, so the page draws the same each time.
    private float NextRandom()
    {
        uint state = _random;
        state ^= state << 13;
        state ^= state >> 17;
        state ^= state << 5;
        _random = state;
        return state / 4294967296f; // 2^32
    }

    // A normally distributed number, mean 0 and standard deviation 1, by the Box-Muller transform.
    private float Gauss()
    {
        float radial = NextRandom() + 1e-7f; // never 0, for the log
        float angular = NextRandom();
        return MathF.Sqrt(-2 * MathF.Log(radial)) * MathF.Cos(2 * MathF.PI * angular);
    }

    // The first four operating systems in OperatingSystems.
    private static bool IsWindows(Device device) => device.Os < 4;

    private static Device MakeDevice(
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
        return new Device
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

    // The devices, a minute of their history, and the alerts and log entries from before the console opened.
    public RmmPage(ToastState toasts, Action<string, int> scrollToRow)
    {
        _toasts = toasts;
        _scrollToRow = scrollToRow;
        // Name, client, operating system, kind, who uses it, the IP address's last part, memory and disks in GB,
        // the usual processor and memory load in percent, how full the disks are, and updates waiting.
        _devices =
        [
            MakeDevice("AF-DC-01", 0, 2, 2, "Domain controller", 10, 32, 480, 0, 9, 41, 0.38f, 0, 0),
            MakeDevice("AF-PARTNER-01", 0, 0, 0, "Eleanor Finch", 21, 16, 512, 0, 12, 58, 0.61f, 0, 0),
            MakeDevice("AF-PARTNER-03", 0, 0, 1, "Tom Alder", 23, 16, 512, 0, 8, 52, 0.47f, 0, 4),
            MakeDevice("AF-PARALEGAL-02", 0, 0, 0, "Sana Qureshi", 32, 16, 256, 0, 15, 63, 0.72f, 0, 0),
            MakeDevice("AF-RECEPTION", 0, 1, 0, "Front desk", 40, 8, 256, 0, 6, 71, 0.55f, 0, 7),
            MakeDevice("BW-IMAGING-01", 1, 2, 2, "X-ray imaging", 10, 64, 960, 4000, 35, 66, 0.52f, 0.71f, 0),
            MakeDevice("BW-SURGERY-1", 1, 0, 0, "Surgery 1", 31, 16, 512, 0, 11, 49, 0.33f, 0, 0),
            MakeDevice("BW-SURGERY-2", 1, 0, 0, "Surgery 2", 32, 16, 512, 0, 10, 47, 0.36f, 0, 0),
            MakeDevice("BW-FRONT-01", 1, 0, 0, "Reception", 40, 8, 256, 0, 14, 74, 0.62f, 0, 2),
            MakeDevice("CL-FS-01", 2, 2, 2, "File server", 10, 32, 1920, 0, 18, 55, 0.94f, 0, 0),
            MakeDevice("CL-WMS-01", 2, 4, 2, "Warehouse system", 11, 32, 480, 0, 27, 62, 0.44f, 0, 3),
            MakeDevice("CL-DISPATCH-01", 2, 0, 0, "Dispatch", 30, 16, 512, 0, 22, 68, 0.58f, 0, 0),
            MakeDevice("CL-DRIVER-07", 2, 0, 1, "Marcus Bell", 57, 8, 256, 0, 7, 61, 0.49f, 0, 3),
            MakeDevice("CL-ACCOUNTS-MAC", 2, 5, 1, "Julia Okafor", 61, 16, 512, 0, 9, 57, 0.66f, 0, 1),
            MakeDevice("FH-SRV-01", 3, 3, 2, "Domain controller", 10, 32, 960, 0, 12, 48, 0.57f, 0, 0),
            MakeDevice("FH-LAB-04", 3, 0, 0, "IT lab", 104, 8, 256, 0, 5, 39, 0.41f, 0, 0),
            MakeDevice("FH-LAB-07", 3, 0, 0, "IT lab", 107, 8, 256, 0, 5, 38, 0.40f, 0, 0),
            MakeDevice("FH-OFFICE-02", 3, 1, 0, "School office", 22, 8, 256, 0, 13, 76, 0.81f, 0, 12),
            MakeDevice("FH-HEAD-01", 3, 5, 1, "Head teacher", 25, 16, 512, 0, 8, 54, 0.39f, 0, 0),
            MakeDevice("HS-POS-01", 4, 1, 0, "Till 1", 20, 8, 128, 0, 4, 46, 0.52f, 0, 0),
            MakeDevice("HS-OFFICE", 4, 0, 1, "Dee Harbour", 21, 16, 512, 0, 9, 59, 0.44f, 0, 0),
            MakeDevice("NV-SRV-01", 5, 2, 2, "Practice server", 10, 32, 960, 0, 16, 51, 0.63f, 0, 0),
            MakeDevice("NV-CONSULT-1", 5, 0, 0, "Consult room 1", 31, 16, 256, 0, 10, 56, 0.48f, 0, 0),
            MakeDevice("NV-RECEPTION-02", 5, 0, 1, "Reception", 40, 8, 256, 0, 8, 60, 0.57f, 0, 5),
        ];
        const int ImagingServer = 5;
        const int FileServer = 9;
        const int Till = 19;
        const int Lab = 16;
        const int Reception = 23;
        const int Partner = 2;
        _devices[ImagingServer].Spiky = true;
        Device lab = _devices[Lab];
        Device reception = _devices[Reception];
        lab.State = DeviceState.Offline;
        reception.State = DeviceState.Offline;
        lab.Since = -2 * 3600 - 640;         // off since a couple of hours ago
        reception.Since = -3 * 86400 - 5000; // and since three days ago

        // A minute of history for each, as if the console had been open all along. The ones offline have none.
        for (int i = 0; i < _devices.Length; i++)
        {
            Device device = _devices[i];
            device.CpuHist.SetRange(0, 100);
            device.MemHist.SetRange(0, 100);
            bool online = device.State == DeviceState.Online;
            if (online)
            {
                device.Since = -(1 + NextRandom() * 20) * 86400; // up for one to 21 days
            }

            for (int sample = 0; sample < HistorySeconds; sample++)
            {
                Sample(device, sample);
                device.CpuHist.Add(online ? device.Cpu : float.NaN);
                device.MemHist.Add(online ? device.Mem : float.NaN);
            }
        }

        Raise(FileServer, AlertKind.Disk, true, 94, -26 * 60);
        Raise(Reception, AlertKind.Offline, false, 0, reception.Since + 900);
        Raise(Till, AlertKind.Backup, true, 0, -7 * 3600 - 1200);
        Raise(Lab, AlertKind.Offline, false, 0, lab.Since + 900);
        Raise(Partner, AlertKind.Antivirus, false, 6, -50 * 60);
        // Last night's backups, seven hours ago and a minute apart, each 4 GB and a fortieth of the disk's contents;
        // all but the till's, which failed.
        for (int i = 0; i < _devices.Length; i++)
        {
            Device device = _devices[i];
            if (i != Till && device.State == DeviceState.Online)
            {
                Note(i, LogKind.BackupDone, 4 + device.DiskGb * device.DiskUsed / 40, -(7 * 3600 - i * 61));
            }
        }

        // This morning's patch scans, three hours ago.
        for (int i = 0; i < _devices.Length; i++)
        {
            if (_devices[i].State == DeviceState.Online)
            {
                Note(i, LogKind.Scan, _devices[i].Patches, -(3 * 3600 + i * 97));
            }
        }

        _selected = ImagingServer;
        Rebuild();
    }

    // One second of a device: its processor wanders about its usual load with the odd burst, its memory drifts.
    // The imaging server renders a scan every minute and a half and pins its processor for 14 s while it does.
    private void Sample(Device device, int second)
    {
        float target = device.CpuBase;
        if (device.Spiky && second % 90 is >= 62 and < 76)
        {
            target = 97;
        }
        else if (NextRandom() < 0.03f)
        {
            target += 30;
        }

        float pull = device.Spiky ? 0.45f : 0.3f; // how much of the way to the target it goes each second
        float noise = device.Spiky ? 1.5f : 2.5f;
        device.Cpu = Math.Clamp(device.Cpu + (target - device.Cpu) * pull + Gauss() * noise, 1, 100);
        device.Mem = Math.Clamp(device.Mem + (device.MemBase - device.Mem) * 0.05f + Gauss() * 0.5f, 5, 99);
    }

    // A tick a second: every device reports.
    public double NextTick() => _nextSecond;

    public void Tick(double now)
    {
        if (now < _nextSecond)
        {
            return;
        }

        if (_start < 0)
        {
            _start = now;
        }

        _clock = now - _start;
        _nextSecond = now + 1;
        int second = (int)_clock;
        bool changed = false;
        for (int i = 0; i < _devices.Length; i++)
        {
            Device device = _devices[i];
            if (device.State == DeviceState.Online)
            {
                Sample(device, second);
                Watch(i);
            }

            device.CpuHist.Add(device.State == DeviceState.Online ? device.Cpu : float.NaN);
            device.MemHist.Add(device.State == DeviceState.Online ? device.Mem : float.NaN);
            if (_clock >= device.JobEnd && device.JobEnd > 0)
            {
                changed |= AdvanceJob(i);
            }
        }

        if (changed)
        {
            Rebuild();
        }
    }

    // Raises the processor alert after five seconds pinned, and clears it once the load is back down.
    private void Watch(int index)
    {
        Device device = _devices[index];
        if (device.Cpu > 90)
        {
            if (++device.Hot == 5 && OpenAlert(index, AlertKind.Cpu) < 0)
            {
                Raise(index, AlertKind.Cpu, true, device.Cpu, _clock);
            }
        }
        else if (device.Cpu < 70)
        {
            device.Hot = 0;
            ClearAlert(index, AlertKind.Cpu);
        }
    }

    // The job in hand moves on: a restart or wake finishes, an update installs, a script ends. True when the
    // device came back online, so the table's filters and sort see it.
    private bool AdvanceJob(int index)
    {
        Device device = _devices[index];
        device.JobEnd = 0;
        if (device.State is DeviceState.Restarting or DeviceState.Waking)
        {
            bool woke = device.State == DeviceState.Waking;
            device.State = DeviceState.Online;
            device.Since = _clock;
            device.NeedsReboot = false;
            device.Cpu = 70; // starting up
            device.Mem = device.MemBase * 0.7f;
            Note(index, woke ? LogKind.Woke : LogKind.Back, 0, _clock);
            ClearAlert(index, AlertKind.Offline);
            if (woke)
            {
                _toasts.Show($"{device.Name} is awake.", NoticeKind.Success, timeout: 4);
            }
            else
            {
                _toasts.Show($"{device.Name} restarted and is back online.", NoticeKind.Success, timeout: 4);
            }

            return true;
        }

        if (device.Updating)
        {
            device.Patches--;
            if (device.Patches > 0)
            {
                device.JobEnd = _clock + 0.5 + NextRandom() * 1.2; // one or two seconds each
                return false;
            }

            device.Updating = false;
            device.NeedsReboot = IsWindows(device);
            Note(index, LogKind.UpdatesDone, device.PatchesStart, _clock);
            ClearAlert(index, AlertKind.Antivirus);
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
                case ScriptCleanUp:
                    // Temp files, old updates and logs: a few percent of the system disk back.
                    float freed = MathF.Min(device.DiskUsed - 0.2f, 0.05f + NextRandom() * 0.03f);
                    result = freed * device.DiskGb;
                    device.DiskUsed -= freed;
                    if (device.DiskUsed < 0.9f)
                    {
                        ClearAlert(index, AlertKind.Disk);
                    }

                    break;
                case ScriptBackup:
                    result = 6 + device.DiskGb * device.DiskUsed / 40; // GB backed up
                    ClearAlert(index, AlertKind.Backup);
                    break;
            }

            Note(index, LogKind.Script, script * ScriptStride + result, _clock);
            _toasts.Show($"{Scripts[script]} finished on {device.Name}.", NoticeKind.Success, timeout: 3);
            return true;
        }

        return false;
    }

    private void Raise(int device, AlertKind kind, bool critical, float arg, double at)
    {
        // The same thing again on the same device opens its cleared alert again, at the top, not another one.
        for (int i = 0; i < _alertCount; i++)
        {
            if (_alertDevice[i] != device || _alertKind[i] != kind)
            {
                continue;
            }

            _alertCleared[i] = false;
            _alertAt[i] = at;
            _alertArg[i] = arg;
            _alertRepeats[i]++;
            SortAlerts();
            if (_filter == ShowAlerts)
            {
                Rebuild();
            }

            return;
        }

        int kept = Math.Min(_alertCount, AlertMax - 1);
        // Newest first: the older ones move down one, and the oldest goes when the feed is full.
        for (int i = kept; i > 0; i--)
        {
            _alertId[i] = _alertId[i - 1];
            _alertDevice[i] = _alertDevice[i - 1];
            _alertKind[i] = _alertKind[i - 1];
            _alertCritical[i] = _alertCritical[i - 1];
            _alertCleared[i] = _alertCleared[i - 1];
            _alertAt[i] = _alertAt[i - 1];
            _alertArg[i] = _alertArg[i - 1];
            _alertRepeats[i] = _alertRepeats[i - 1];
        }

        _alertId[0] = _alertNextId++;
        _alertDevice[0] = device;
        _alertKind[0] = kind;
        _alertCritical[0] = critical;
        _alertCleared[0] = false;
        _alertAt[0] = at;
        _alertArg[0] = arg;
        _alertRepeats[0] = 0;
        _alertCount = kept + 1;
        SortAlerts(); // the seeded ones arrive out of order
        if (_filter == ShowAlerts)
        {
            Rebuild();
        }
    }

    // Newest first, by insertion sort: the feed is short and nearly in order.
    private void SortAlerts()
    {
        for (int i = 1; i < _alertCount; i++)
        {
            for (int j = i; j > 0 && _alertAt[j] > _alertAt[j - 1]; j--)
            {
                SwapAlerts(j, j - 1);
            }
        }
    }

    private static void Swap<T>(T[] items, int first, int second)
        => (items[first], items[second]) = (items[second], items[first]);

    private void SwapAlerts(int first, int second)
    {
        Swap(_alertId, first, second);
        Swap(_alertDevice, first, second);
        Swap(_alertKind, first, second);
        Swap(_alertCritical, first, second);
        Swap(_alertCleared, first, second);
        Swap(_alertAt, first, second);
        Swap(_alertArg, first, second);
        Swap(_alertRepeats, first, second);
    }

    // The alert of this kind on this device that hasn't cleared, or -1.
    private int OpenAlert(int device, AlertKind kind)
    {
        for (int i = 0; i < _alertCount; i++)
        {
            if (_alertDevice[i] == device && _alertKind[i] == kind && !_alertCleared[i])
            {
                return i;
            }
        }

        return -1;
    }

    private void ClearAlert(int device, AlertKind kind)
    {
        int alert = OpenAlert(device, kind);
        if (alert < 0)
        {
            return;
        }

        _alertCleared[alert] = true;
        if (_filter == ShowAlerts)
        {
            Rebuild();
        }
    }

    [Command]
    private void Acknowledge(int id)
    {
        for (int i = 0; i < _alertCount; i++)
        {
            if (_alertId[i] != id)
            {
                continue;
            }

            // Moved to the end, the rest keeping their order, and dropped.
            for (int j = i; j < _alertCount - 1; j++)
            {
                SwapAlerts(j, j + 1);
            }

            _alertCount--;
            break;
        }

        if (_filter == ShowAlerts)
        {
            Rebuild();
        }
    }

    private bool HasAlert(int device)
    {
        for (int i = 0; i < _alertCount; i++)
        {
            if (_alertDevice[i] == device && !_alertCleared[i])
            {
                return true;
            }
        }

        return false;
    }

    private int AlertsOpen(bool critical)
    {
        int count = 0;
        for (int i = 0; i < _alertCount; i++)
        {
            if (!_alertCleared[i] && _alertCritical[i] == critical)
            {
                count++;
            }
        }

        return count;
    }

    private void Note(int device, LogKind kind, float arg, double at)
    {
        int slot = _logNext % LogMax;
        _logDevice[slot] = device;
        _logKind[slot] = kind;
        _logArg[slot] = arg;
        _logAt[slot] = at;
        _logId[slot] = ++_logNext;
    }

    // The table's rows: the devices that pass the filter and the search, in the column's order.
    private void Rebuild()
    {
        Device[] devices = _devices;
        ReadOnlySpan<char> query = _search.Text.Trim();
        int count = 0;
        for (int i = 0; i < devices.Length; i++)
        {
            Device device = devices[i];
            bool pass = _filter switch
            {
                ShowOnline => device.State == DeviceState.Online,
                ShowOffline => device.State != DeviceState.Online,
                ShowAlerts => HasAlert(i),
                _ => true,
            };
            if (pass && query.Length > 0)
            {
                pass = Matches(device, query);
            }

            if (pass)
            {
                _rows[count++] = i;
            }
        }

        _rowCount = count;
        // Insertion sort: there are 24 at most, and no delegate to allocate.
        for (int i = 1; i < count; i++)
        {
            for (int j = i; j > 0 && Compare(_rows[j], _rows[j - 1]) < 0; j--)
            {
                (_rows[j], _rows[j - 1]) = (_rows[j - 1], _rows[j]);
            }
        }

        _table.Reset(count);
        int row = Array.IndexOf(_rows, _selected, 0, count);
        if (row >= 0)
        {
            _table.Select(row);
            _table.FocusRow = _table.Anchor = row;
        }
    }

    // The search finds a device by its name, who uses it, or its client.
    private static bool Matches(Device device, ReadOnlySpan<char> query)
    {
        return device.Name.AsSpan().Contains(query, StringComparison.OrdinalIgnoreCase)
            || device.Who.AsSpan().Contains(query, StringComparison.OrdinalIgnoreCase)
            || Clients[device.Client].AsSpan().Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    private int Compare(int left, int right)
    {
        Device first = _devices[left];
        Device second = _devices[right];
        int order = _table.SortColumn switch
        {
            1 => string.CompareOrdinal(Clients[first.Client], Clients[second.Client]),
            2 => string.CompareOrdinal(OperatingSystems[first.Os], OperatingSystems[second.Os]),
            3 => CpuKey(first).CompareTo(CpuKey(second)),
            4 => MemKey(first).CompareTo(MemKey(second)),
            5 => first.DiskUsed.CompareTo(second.DiskUsed),
            6 => first.Patches.CompareTo(second.Patches),
            7 => SeenKey(first).CompareTo(SeenKey(second)),
            _ => 0,
        };
        if (order == 0)
        {
            order = string.CompareOrdinal(first.Name, second.Name);
        }

        return _table.SortDescending ? -order : order;
    }

    // Sort keys: a device that isn't reporting sorts below any load, and one offline longest sorts last.
    private static float CpuKey(Device device) => device.State == DeviceState.Online ? device.Cpu : -1;
    private static float MemKey(Device device) => device.State == DeviceState.Online ? device.Mem : -1;
    private double SeenKey(Device device)
    {
        return device.State == DeviceState.Offline ? _clock - device.Since : 0;
    }

    private static ReadOnlySpan<char> Ago(Span<char> buffer, double seconds)
    {
        if (seconds < 60)
        {
            return "just now";
        }

        int length;
        if (seconds < 3600)
        {
            buffer.TryWrite($"{(int)(seconds / 60)} min ago", out length);
        }
        else if (seconds < 86400)
        {
            buffer.TryWrite($"{(int)(seconds / 3600)} h ago", out length);
        }
        else
        {
            buffer.TryWrite($"{(int)(seconds / 86400)} d ago", out length);
        }

        return buffer[..length];
    }

    private static ColorF LoadColour(Theme theme, float percent)
    {
        return percent switch
        {
            >= 90 => theme.Error,
            >= 75 => theme.Warning,
            _ => theme.Accent,
        };
    }

    // A device's dot in the table: grey offline, accent while starting, otherwise the worst of its alerts.
    private ColorF Dot(Theme theme, int index)
    {
        Device device = _devices[index];
        if (device.State != DeviceState.Online)
        {
            return device.State == DeviceState.Offline ? theme.MutedText.WithAlpha(0.6f) : theme.Accent;
        }

        for (int i = 0; i < _alertCount; i++)
        {
            if (_alertDevice[i] == index && !_alertCleared[i] && _alertCritical[i])
            {
                return theme.Error;
            }
        }

        return HasAlert(index) ? theme.Warning : theme.Success;
    }

    public void Render(Ui<Command> ui)
    {
        Theme theme = ui.Theme;
        Header(ui, "SHOWCASE", "RMM",
            "The console a managed service provider watches all day: 24 devices at six made-up clients, each " +
            "reporting every second. Sort and filter the table, pick a device for its live charts, then restart " +
            "it, wake it, run a script or install its updates. Alerts come from what the devices do and clear " +
            "when the cause goes away.");
        Summary(ui, 2, theme);
        DeviceTable(ui, 3, theme);
        using (ui.Row(key: 4, fillWidth: true, gap: 20, alignItems: Align.Stretch))
        {
            Detail(ui, 1, theme);
            AlertsCard(ui, 2, theme);
        }

        if (_confirmRestart)
        {
            Span<char> title = stackalloc char[48];
            ui.Confirm(
                Format(title, $"Restart {_devices[_selected].Name}?"),
                "Whoever is using it gets a minute's warning, then it restarts. It's back in about ten seconds.",
                "Restart",
                RestartCommand,
                CancelRestartCommand).Key(5);
        }
    }

    private void Summary(Ui<Command> ui, int key, Theme theme)
    {
        Device[] devices = _devices;
        int online = 0;
        int patched = 0;
        int waiting = 0;
        int behind = 0;
        int backups = 0;
        for (int i = 0; i < devices.Length; i++)
        {
            Device device = devices[i];
            if (device.State == DeviceState.Online)
            {
                online++;
            }

            if (device.Patches == 0)
            {
                patched++;
            }
            else
            {
                waiting += device.Patches;
                behind++;
            }

            if (OpenAlert(i, AlertKind.Backup) < 0)
            {
                backups++;
            }
        }

        int critical = AlertsOpen(true);
        int warnings = AlertsOpen(false);
        ColorF alertsColour;
        if (critical > 0)
        {
            alertsColour = theme.Error;
        }
        else if (warnings > 0)
        {
            alertsColour = theme.Warning;
        }
        else
        {
            alertsColour = theme.Success;
        }

        using (ui.Grid(key: key, fillWidth: true, gap: 20, columns: ui.ByWidth(GalleryApp.Wide, 2, 4)))
        {
            using (SummaryTile(ui, 1, theme, "Devices"))
            {
                ui.Text($"{online} online", key: 2, fontSize: 28, bold: true);
                ui.Text(
                    $"of {devices.Length} · {devices.Length - online} not responding",
                    key: 3,
                    wrap: true,
                    fontSize: Look.Small,
                    textColor: theme.MutedText);
            }

            using (SummaryTile(ui, 2, theme, "Alerts"))
            {
                ui.Text(
                    $"{critical + warnings} open",
                    key: 2,
                    fontSize: 28,
                    bold: true,
                    textColor: alertsColour,
                    animate: theme.Spring);
                ui.Text(
                    $"{critical} critical · {warnings} {(warnings == 1 ? "warning" : "warnings")}",
                    key: 3,
                    wrap: true,
                    fontSize: Look.Small,
                    textColor: theme.MutedText);
            }

            using (SummaryTile(ui, 3, theme, "Patching"))
            {
                ui.Text($"{patched * 100 / devices.Length}%", key: 2, fontSize: 28, bold: true);
                if (waiting == 0)
                {
                    ui.Text(
                        "Every device is up to date",
                        key: 3,
                        fontSize: Look.Small,
                        wrap: true,
                        textColor: theme.MutedText);
                }
                else
                {
                    string devicesWord = behind == 1 ? "device" : "devices";
                    ui.Text(
                        $"up to date · {waiting} updates waiting on {behind} {devicesWord}",
                        key: 3,
                        wrap: true,
                        fontSize: Look.Small,
                        textColor: theme.MutedText);
                }
            }

            using (SummaryTile(ui, 4, theme, "Backups"))
            {
                ui.Text($"{backups} of {devices.Length}", key: 2, fontSize: 28, bold: true);
                ui.Text("Last night at 01:00", key: 3, fontSize: Look.Small, wrap: true, textColor: theme.MutedText);
            }
        }
    }

    private void DeviceTable(Ui<Command> ui, int key, Theme theme)
    {
        using (ui.Column(
            key: key,
            fillWidth: true,
            height: 480,
            radius: Look.CardRadius,
            fill: theme.Surface,
            border: (1, theme.Border),
            clip: true))
        {
            using (ui.Row(key: 1, fillWidth: true, padding: (14, 10), gap: 12, alignItems: Align.Center))
            {
                ui.Text("Devices", key: 1, fontSize: Look.Lead, bold: true);
                ui.Text($"{_rowCount} shown", key: 2, fontSize: Look.Caption, textColor: theme.MutedText, grow: true);
                using (ui.Segmented(key: 3, label: "Show"))
                {
                    for (int i = 0; i < Filters.Length; i++)
                    {
                        ui.Segment(_filter == i, PickFilterCommand(i), Filters[i], key: i + 1);
                    }
                }

                using (ui.Row(
                    key: 4,
                    width: 230,
                    height: 36,
                    gap: 8,
                    alignItems: Align.Center,
                    padding: (10, 0),
                    radius: Look.ControlRadius,
                    fill: theme.Field,
                    border: (1, theme.FieldBorder)).RingsFocus())
                {
                    ui.Icon(Look.Search, key: 1, size: 16, textColor: theme.MutedText, role: Role.Decoration);
                    ui.TextField(
                        _search,
                        "Device, client or user",
                        key: "rm-search",
                        label: "Search devices",
                        grow: true,
                        padding: (0, 6),
                        fill: ColorF.Transparent,
                        border: (0, ColorF.Transparent),
                        onChange: SearchChangedCommand);
                }
            }

            ui.Box(key: 2, fillWidth: true, height: 1, fill: theme.Border, role: Role.Decoration);
            using (ui.Column(key: 3, fillWidth: true, grow: true, fill: theme.Background))
            {
                using (Element<Command> table = ui.Table(
                    _table,
                    _rowCount,
                    TableChangedCommand,
                    key: "rm-table",
                    label: "Devices"))
                {
                    VirtualWindow rows = table.RowsOnScreen;
                    for (int row = rows.First; row < rows.End; row++)
                    {
                        DeviceRow(ui, theme, row);
                    }
                }

                if (_rowCount == 0)
                {
                    ui.Text(
                        "No device matches.",
                        key: 2,
                        fillWidth: true,
                        textAlign: TextAlign.Center,
                        textColor: theme.MutedText,
                        absolute: (0, 70));
                }
            }
        }
    }

    private void DeviceRow(Ui<Command> ui, Theme theme, int row)
    {
        int index = _rows[row];
        Device device = _devices[index];
        bool online = device.State == DeviceState.Online;
        // Muted text on a selected row reads on the selection, not the page.
        ColorF muted = theme.Readable(theme.MutedText, _table.IsSelected(row) ? theme.Selection : default);
        using (ui.TableRow(_table, row))
        {
            using (ui.Row(key: 1, gap: 10, alignItems: Align.Center))
            {
                ui.Box(key: 1, size: 8, radius: 4, fill: Dot(theme, index), role: Role.Decoration);
                ui.Text(device.Name, key: 2, bold: true, ellipsis: true, grow: true);
            }

            ui.Text(Clients[device.Client], key: 2, textColor: muted);
            ui.Text(OperatingSystems[device.Os], key: 3, textColor: muted);
            if (online)
            {
                // The processor's load as a bar 52 px long, never less than a sliver.
                using (ui.Row(key: 4, gap: 8, alignItems: Align.Center))
                {
                    float barWidth = MathF.Max(3, 52 * device.Cpu / 100);
                    using (ui.Column(
                        key: 1,
                        width: 52,
                        height: 6,
                        radius: 3,
                        fill: theme.Track,
                        clip: true,
                        role: Role.Decoration))
                    {
                        ui.Box(key: 1, width: barWidth, height: 6, radius: 3, fill: LoadColour(theme, device.Cpu));
                    }

                    ui.Text($"{device.Cpu:0}%", key: 2);
                }
            }
            else
            {
                ui.Text("—", key: 4, textColor: muted);
            }

            if (online)
            {
                ui.Text($"{device.Mem:0}%", key: 5);
            }
            else
            {
                ui.Text("—", key: 5, textColor: muted);
            }

            ColorF diskColour = device.DiskUsed >= 0.9f ? theme.Error : theme.Text;
            ui.Text($"{device.DiskUsed * 100:0}%", key: 6, textColor: diskColour);
            if (device.Patches == 0)
            {
                ui.Text("None", key: 7, textColor: muted);
            }
            else
            {
                ui.Text($"{device.Patches}", key: 7, textColor: theme.Warning, bold: true);
            }

            switch (device.State)
            {
                case DeviceState.Online:
                    ui.Text("Now", key: 8, textColor: muted);
                    break;
                case DeviceState.Restarting:
                    ui.Text("Restarting…", key: 8, textColor: theme.AccentText);
                    break;
                case DeviceState.Waking:
                    ui.Text("Waking…", key: 8, textColor: theme.AccentText);
                    break;
                default:
                    Span<char> buffer = stackalloc char[24];
                    ui.Text(Ago(buffer, _clock - device.Since), key: 8, textColor: muted);
                    break;
            }
        }
    }

    // The device picked in the table: who it is, what it's doing, its charts, disks and what happened to it.
    private void Detail(Ui<Command> ui, int key, Theme theme)
    {
        Device device = _devices[_selected];
        bool online = device.State == DeviceState.Online;
        using (ui.Column(
            key: key,
            role: Role.Group,
            label: "Device",
            share: true,
            gap: 18,
            padding: 20,
            radius: Look.CardRadius,
            fill: theme.Surface,
            border: (1, theme.Border)))
        {
            DetailTitle(ui, 1, theme, device);
            Actions(ui, 2, theme, device);
            JobLine(ui, 3, theme, device);
            Facts(ui, 4, theme, device);
            using (ui.Row(key: 5, fillWidth: true, gap: 16))
            {
                float cpuNow = online ? device.Cpu : float.NaN;
                float memNow = online ? device.Mem : float.NaN;
                Chart(ui, 1, theme, device.CpuHist, "Processor", "Processor, the last minute", cpuNow);
                Chart(ui, 2, theme, device.MemHist, "Memory", "Memory, the last minute", memNow);
            }

            using (ui.Row(key: 6, fillWidth: true, gap: 24, alignItems: Align.Start))
            {
                using (ui.Column(key: 1, share: true, gap: 12))
                {
                    ui.Text("Disks", key: 1, fontSize: Look.Caption, bold: true, textColor: theme.MutedText);
                    Volume(ui, 2, theme, "C:", device.DiskUsed, device.DiskGb);
                    if (device.Disk2Gb > 0)
                    {
                        Volume(ui, 3, theme, "D:", device.Disk2Used, device.Disk2Gb);
                    }
                }

                Activity(ui, 2, theme);
            }
        }
    }

    private static void DetailTitle(Ui<Command> ui, int key, Theme theme, Device device)
    {
        using (ui.Row(key: key, fillWidth: true, gap: 14, alignItems: Align.Center))
        {
            GpuCs.Imaging.VectorPath icon = device.Kind switch
            {
                Server => Look.Server,
                Laptop => Look.Laptop,
                _ => Look.Monitor,
            };
            using (ui.Column(
                key: 1,
                role: Role.Decoration,
                size: 44,
                center: true,
                radius: 12,
                fill: theme.Accent.WithAlpha(0.14f)))
            {
                ui.Icon(icon, key: 1, size: 22, textColor: theme.AccentText);
            }

            using (ui.Column(key: 2, gap: 3, grow: true))
            {
                ui.Text(device.Name, key: 1, fontSize: Look.Lead + 2, bold: true);
                ui.Text(
                    $"{Clients[device.Client]} · {device.Who}",
                    key: 2,
                    wrap: true,
                    fontSize: Look.Small,
                    textColor: theme.MutedText);
            }

            StatePill(ui, 3, theme, device);
        }
    }

    // What can be done to the device: wake or restart it, run a script, install its updates.
    private void Actions(Ui<Command> ui, int key, Theme theme, Device device)
    {
        bool online = device.State == DeviceState.Online;
        bool busy = device.Updating || device.Script >= 0;
        using (ui.Row(key: key, fillWidth: true, gap: 8, alignItems: Align.Center, wrapItems: true))
        {
            if (device.State == DeviceState.Offline)
            {
                bool wakes = device.Kind != Laptop;
                string tip = wakes
                    ? "Send a wake-on-LAN packet from another device on its network"
                    : "Laptops don't wake over the network";
                ui.Button(WakeCommand, "Wake", key: 1, disabled: !wakes, tooltip: tip);
            }
            else
            {
                ui.Button(AskRestartCommand, "Restart", key: 2, disabled: !online || busy);
            }

            Command menuClick = _scriptMenu ? CloseScriptMenuCommand : OpenScriptMenuCommand;
            using (ui.Row(
                key: 3,
                role: Role.Button,
                label: "Run script",
                disabled: !online || busy,
                gap: 6,
                padding: (12, 0),
                height: 36,
                alignItems: Align.Center,
                radius: Look.ControlRadius,
                border: (1, theme.FieldBorder),
                hoverFill: theme.Hover,
                pressedFill: theme.Pressed,
                onClick: menuClick).Expanded(_scriptMenu))
            {
                ui.Text("Run script", key: 1, role: Role.Decoration);
                ui.Icon(Look.Chevron, key: 2, size: 14, textColor: theme.MutedText, role: Role.Decoration).Rotate(90);
                if (_scriptMenu)
                {
                    using (ui.Menu(key: 3, label: "Scripts", onDismiss: CloseScriptMenuCommand))
                    {
                        for (int i = 0; i < Scripts.Length; i++)
                        {
                            // The print spooler is Windows' own.
                            bool unavailable = i == ScriptPrintSpooler && !IsWindows(device);
                            ui.MenuItem(
                                RunScriptCommand(i),
                                Scripts[i],
                                key: i + 1,
                                disabled: unavailable);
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
                ui.Button(InstallUpdatesCommand, install, ButtonKind.Primary, key: 4, disabled: !online || busy);
            }

            if (device.NeedsReboot)
            {
                using (ui.Row(
                    key: 5,
                    gap: 6,
                    padding: (10, 6),
                    alignItems: Align.Center,
                    radius: 8,
                    fill: theme.Warning.WithAlpha(0.14f)))
                {
                    ui.Icon(Look.Revert, key: 1, size: 14, textColor: theme.Warning, role: Role.Decoration);
                    ui.Text("Restart to finish installing", key: 2, fontSize: Look.Small, textColor: theme.Warning);
                }
            }
        }
    }

    // Its operating system, address, how long it's been up or down, and what it is.
    private void Facts(Ui<Command> ui, int key, Theme theme, Device device)
    {
        bool online = device.State == DeviceState.Online;
        // The operating system is the longest fact ("Windows Server 2022"): its column is the widest.
        // Two to a row until the window has room for four, wider than the rest of the page needs.
        using (Element<Command> facts = ui.Grid(key: key, fillWidth: true, gap: 16))
        {
            if (ui.Below(FactsInARow))
            {
                facts.Columns(Track.Fr(1), Track.Fr(1));
            }
            else
            {
                facts.Columns(Track.Fr(1.6f), Track.Fr(1.1f), Track.Fr(1), Track.Fr(1.1f));
            }

            using (Fact(ui, 1, theme, "Operating system"))
            {
                ui.Text(OperatingSystems[device.Os], key: 2, wrap: true);
            }

            using (Fact(ui, 2, theme, "IP address"))
            {
                ui.Text(device.Ip, key: 2);
            }

            using (Fact(ui, 3, theme, online ? "Up for" : "Offline for"))
            {
                bool settled = device.State is DeviceState.Online or DeviceState.Offline;
                double seconds = settled ? _clock - device.Since : 0;
                if (device.State is DeviceState.Restarting or DeviceState.Waking)
                {
                    ui.Text("Starting up", key: 2);
                }
                else if (seconds < 3600)
                {
                    ui.Text($"{(int)(seconds / 60)} min", key: 2);
                }
                else if (seconds < 86400)
                {
                    ui.Text($"{(int)(seconds / 3600)} h {(int)(seconds % 3600 / 60)} min", key: 2);
                }
                else
                {
                    ui.Text($"{(int)(seconds / 86400)} d {(int)(seconds % 86400 / 3600)} h", key: 2);
                }
            }

            using (Fact(ui, 4, theme, "Hardware"))
            {
                ui.Text($"{Kinds[device.Kind]}, {device.RamGb:0} GB", key: 2);
            }
        }
    }

    // The selected device's latest four log entries, newest first.
    private void Activity(Ui<Command> ui, int key, Theme theme)
    {
        using (ui.Column(key: key, share: true, gap: 10))
        {
            ui.Text("Activity", key: 1, fontSize: Look.Caption, bold: true, textColor: theme.MutedText);
            using (ui.Column(
                key: 2,
                role: Role.List,
                label: "Activity",
                fillWidth: true,
                gap: 8,
                animate: theme.Spring))
            {
                int shown = 0;
                // Back through the ring from the newest; a slot never written, or one before the first, ends it.
                for (int back = 1; back <= LogMax && shown < 4; back++)
                {
                    int slot = ((_logNext - back) % LogMax + LogMax) % LogMax;
                    if (_logId[slot] == 0 || _logNext - back < 0)
                    {
                        break;
                    }

                    if (_logDevice[slot] != _selected)
                    {
                        continue;
                    }

                    LogLine(ui, theme, slot);
                    shown++;
                }
            }
        }
    }

    private static void StatePill(Ui<Command> ui, int key, Theme theme, Device device)
    {
        ColorF colour = device.State switch
        {
            DeviceState.Online => theme.Success,
            DeviceState.Offline => theme.MutedText,
            _ => theme.Accent,
        };
        string state = device.State switch
        {
            DeviceState.Online => "Online",
            DeviceState.Offline => "Offline",
            DeviceState.Restarting => "Restarting",
            _ => "Waking",
        };
        ColorF fill = colour.WithAlpha(0.14f);
        using (ui.Row(
            key: key,
            gap: 7,
            padding: (11, 5),
            alignItems: Align.Center,
            radius: 14,
            fill: fill,
            animate: theme.Spring))
        {
            ui.Box(key: 1, size: 8, radius: 4, fill: colour, role: Role.Decoration);
            ui.Text(state, key: 2, fontSize: Look.Small, bold: true, textColor: theme.Readable(colour, fill));
        }
    }

    // What the device is doing now, if anything: a restart, an update, a script.
    private void JobLine(Ui<Command> ui, int key, Theme theme, Device device)
    {
        bool waiting = device.State is DeviceState.Restarting or DeviceState.Waking;
        if (!waiting && !device.Updating && device.Script < 0)
        {
            return;
        }

        using (ui.Column(
            key: key,
            fillWidth: true,
            gap: 8,
            padding: (14, 12),
            radius: 10,
            fill: theme.Accent.WithAlpha(0.08f),
            border: (1, theme.Accent.WithAlpha(0.25f))))
        {
            using (ui.Row(key: 1, gap: 10, alignItems: Align.Center))
            {
                ui.Spinner(key: 1, size: 16, label: "Working");
                if (device.State == DeviceState.Restarting)
                {
                    ui.Text("Restarting. It reports in again once Windows is up.", key: 2, fontSize: Look.Small);
                }
                else if (device.State == DeviceState.Waking)
                {
                    ui.Text("Wake packet sent. Waiting for it to start.", key: 2, fontSize: Look.Small);
                }
                else if (device.Updating)
                {
                    ui.Text(
                        $"Installing update {device.PatchesStart - device.Patches + 1} of {device.PatchesStart}",
                        key: 2,
                        fontSize: Look.Small);
                }
                else
                {
                    ui.Text($"Running {Scripts[device.Script]}…", key: 2, fontSize: Look.Small);
                }
            }

            if (device.Updating)
            {
                float done = (device.PatchesStart - device.Patches) / (float)device.PatchesStart;
                ui.Progress(done, key: 2, fillWidth: true, label: "Updates installed");
            }
        }
    }

    private static Element<Command> Fact(Ui<Command> ui, int key, Theme theme, string name)
    {
        Element<Command> fact = ui.Column(key: key, gap: 4, role: Role.Group, label: name);
        ui.Text(name, key: 1, fontSize: Look.Caption, textColor: theme.MutedText);
        return fact;
    }

    private static void Chart(
        Ui<Command> ui, int key, Theme theme, PlotSeries series, string name, string label, float now)
    {
        ColorF tone = float.IsNaN(now) ? theme.MutedText : LoadColour(theme, now);
        using (ui.Column(key: key, share: true, gap: 8, padding: (14, 12), radius: 10, border: (1, theme.Border)))
        {
            using (ui.Row(key: 1, fillWidth: true, alignItems: Align.Center))
            {
                ui.Text(name, key: 1, fontSize: Look.Caption, bold: true, textColor: theme.MutedText, grow: true);
                if (float.IsNaN(now))
                {
                    ui.Text("No data", key: 2, fontSize: Look.Small, textColor: theme.MutedText);
                }
                else
                {
                    ui.Text($"{now:0}%", key: 2, bold: true, textColor: theme.Readable(tone), animate: theme.Spring);
                }
            }

            using (ui.Column(key: 2, fillWidth: true, height: 96, clip: true).Snap())
            {
                // Grid lines at 75, 50 and 25%.
                for (int i = 1; i <= 3; i++)
                {
                    ui.Box(
                        key: 10 + i,
                        role: Role.Decoration,
                        fillWidth: true,
                        height: 1,
                        fill: theme.Border.WithAlpha(0.6f),
                        absolute: (0, 24 * i));
                }

                float areaAlpha = theme.IsDark ? 0.3f : 0.2f;
                ui.Plot(
                    series,
                    1.75f,
                    areaAlpha,
                    key: 1,
                    label: label,
                    fillWidth: true,
                    height: 96,
                    textColor: tone,
                    animate: theme.Spring,
                    absolute: (0, 0));
            }

            using (ui.Row(key: 3, fillWidth: true))
            {
                ui.Text("60 s ago", key: 1, fontSize: Look.Caption, textColor: theme.MutedText, grow: true);
                ui.Text("Now", key: 2, fontSize: Look.Caption, textColor: theme.MutedText);
            }
        }
    }

    private static void Volume(Ui<Command> ui, int key, Theme theme, string name, float used, float size)
    {
        ColorF colour = used switch
        {
            >= 0.9f => theme.Error,
            >= 0.8f => theme.Warning,
            _ => theme.Accent,
        };
        using (ui.Column(key: key, fillWidth: true, gap: 6, role: Role.Group, label: name))
        {
            using (ui.Row(key: 1, fillWidth: true))
            {
                ui.Text(name, key: 1, bold: true, grow: true);
                if (size >= 1000)
                {
                    ui.Text(
                        $"{used * size / 1000:0.0} of {size / 1000:0.0} TB",
                        key: 2,
                        fontSize: Look.Small,
                        textColor: theme.MutedText);
                }
                else
                {
                    ui.Text(
                        $"{used * size:0} of {size:0} GB",
                        key: 2,
                        fontSize: Look.Small,
                        textColor: theme.MutedText);
                }
            }

            using (ui.Row(
                key: 2,
                role: Role.Decoration,
                fillWidth: true,
                height: 8,
                radius: 4,
                fill: theme.Track,
                clip: true))
            {
                ui.Box(key: 1, fillHeight: true, radius: 4, fill: colour).Share(used);
                ui.Box(key: 2).Share(1 - used);
            }
        }
    }

    private void LogLine(Ui<Command> ui, Theme theme, int slot)
    {
        float arg = _logArg[slot];
        LogKind kind = _logKind[slot];
        Span<char> buffer = stackalloc char[24];
        using (ui.Row(key: 1000 + _logId[slot], fillWidth: true, gap: 10, alignItems: Align.Start))
        {
            bool good = kind is LogKind.Back or LogKind.Woke or LogKind.UpdatesDone;
            ColorF dot = good ? theme.Success : theme.Border;
            using (ui.Column(key: 1, width: 6, height: 18, center: true, role: Role.Decoration))
            {
                ui.Box(key: 1, size: 6, radius: 3, fill: dot);
            }

            using (ui.Column(key: 2, grow: true, gap: 2))
            {
                switch (kind)
                {
                    case LogKind.Scan when arg == 0:
                        ui.Text("Patch scan: up to date", key: 1, fontSize: Look.Small, wrap: true);
                        break;
                    case LogKind.Scan:
                        ui.Text($"Patch scan: {arg:0} updates available", key: 1, fontSize: Look.Small, wrap: true);
                        break;
                    case LogKind.BackupDone:
                        ui.Text($"Backup finished, {arg:0.0} GB", key: 1, fontSize: Look.Small, wrap: true);
                        break;
                    case LogKind.RestartAsked:
                        ui.Text("Restart sent by you", key: 1, fontSize: Look.Small, wrap: true);
                        break;
                    case LogKind.Back:
                        ui.Text("Back online after a restart", key: 1, fontSize: Look.Small, wrap: true);
                        break;
                    case LogKind.WakeAsked:
                        ui.Text("Wake sent by you", key: 1, fontSize: Look.Small, wrap: true);
                        break;
                    case LogKind.Woke:
                        ui.Text("Woke up and reported in", key: 1, fontSize: Look.Small, wrap: true);
                        break;
                    case LogKind.UpdatesStarted:
                        ui.Text($"Installing {arg:0} updates, sent by you", key: 1, fontSize: Look.Small, wrap: true);
                        break;
                    case LogKind.UpdatesDone:
                        ui.Text($"Installed {arg:0} updates", key: 1, fontSize: Look.Small, wrap: true);
                        break;
                    case LogKind.Script:
                        int script = (int)(arg / ScriptStride);
                        float result = arg - script * ScriptStride;
                        switch (script)
                        {
                            case ScriptCleanUp:
                                ui.Text(
                                    $"Clean up disk: {result:0.0} GB freed",
                                    key: 1,
                                    fontSize: Look.Small,
                                    wrap: true);
                                break;
                            case ScriptBackup:
                                ui.Text(
                                    $"Run backup now: {result:0.0} GB backed up",
                                    key: 1,
                                    fontSize: Look.Small,
                                    wrap: true);
                                break;
                            default:
                                ui.Text($"{Scripts[script]}: done", key: 1, fontSize: Look.Small, wrap: true);
                                break;
                        }

                        break;
                }

                ui.Text(
                    Ago(buffer, _clock - _logAt[slot]),
                    key: 2,
                    fontSize: Look.Caption,
                    textColor: theme.MutedText);
            }
        }
    }

    // The alerts feed: newest first. Click one to show its device; the tick acknowledges it.
    private void AlertsCard(Ui<Command> ui, int key, Theme theme)
    {
        using (ui.Column(
            key: key,
            role: Role.Group,
            label: "Alerts",
            width: 340,
            gap: 12,
            padding: new Edges(16, 18, 16, 16),
            radius: Look.CardRadius,
            fill: theme.Surface,
            border: (1, theme.Border)))
        {
            using (ui.Row(key: 1, fillWidth: true, gap: 8, alignItems: Align.Center))
            {
                // The badge counts what still needs looking at, as the summary does; cleared ones wait to be
                // acknowledged.
                int open = 0;
                for (int i = 0; i < _alertCount; i++)
                {
                    if (!_alertCleared[i])
                    {
                        open++;
                    }
                }

                ColorF errorTint = theme.Error.WithAlpha(0.16f);
                ColorF badgeFill = open == 0 ? theme.Track : errorTint;
                ColorF badgeInk = open == 0 ? theme.MutedText : theme.Readable(theme.Error, errorTint);
                ui.Text("Alerts", key: 1, fontSize: Look.Lead, bold: true);
                ui.Text(
                    $"{open}",
                    key: 2,
                    padding: (7, 2),
                    radius: 9,
                    fill: badgeFill,
                    textColor: badgeInk,
                    fontSize: Look.Caption,
                    bold: true,
                    tooltip: "Open alerts");
                ui.Spacer(key: 3);
                ui.Button(AcknowledgeAllCommand, "Acknowledge all", key: 4, disabled: _alertCount == 0);
            }

            using (ui.Column(
                key: 2,
                role: Role.List,
                label: "Alerts",
                fillWidth: true,
                grow: true,
                minHeight: 200,
                gap: 8,
                scroll: ScrollMode.Vertical,
                animate: theme.Spring))
            {
                for (int i = 0; i < _alertCount; i++)
                {
                    AlertRow(ui, theme, i);
                }

                if (_alertCount == 0)
                {
                    using (ui.Column(key: 1, fillWidth: true, padding: (0, 40), gap: 8, alignItems: Align.Center))
                    {
                        ui.Icon(Look.Check, key: 1, size: 28, textColor: theme.Success, role: Role.Decoration);
                        ui.Text("All clear", key: 2, bold: true);
                        ui.Text("New alerts show up here.", key: 3, fontSize: Look.Small, textColor: theme.MutedText);
                    }
                }
            }
        }
    }

    private void AlertRow(Ui<Command> ui, Theme theme, int alert)
    {
        int index = _alertDevice[alert];
        Device device = _devices[index];
        bool cleared = _alertCleared[alert];
        ColorF colour;
        if (cleared)
        {
            colour = theme.Success;
        }
        else if (_alertCritical[alert])
        {
            colour = theme.Error;
        }
        else
        {
            colour = theme.Warning;
        }

        bool selected = index == _selected;
        ColorF fill = selected ? theme.Selection : ColorF.Transparent;
        ColorF hover = selected ? theme.Selection : theme.Hover;
        float arg = _alertArg[alert];
        Span<char> buffer = stackalloc char[24];
        string name = AlertNames[(int)_alertKind[alert]];
        using (ui.Row(
            key: 10_000 + _alertId[alert],
            role: Role.ListItem,
            label: name,
            fillWidth: true,
            gap: 10,
            padding: (10, 10),
            alignItems: Align.Start,
            radius: 10,
            fill: fill,
            hoverFill: hover,
            border: (1, theme.Border),
            onClick: ShowDeviceCommand(index),
            transition: Transition.Slide(TransitionEdge.Right)))
        {
            ui.Box(key: 1, width: 4, height: 36, radius: 2, fill: colour, role: Role.Decoration);
            using (ui.Column(key: 2, grow: true, gap: 3))
            {
                switch (_alertKind[alert])
                {
                    case AlertKind.Cpu:
                        ui.Text("Processor above 90%", key: 1, bold: true, wrap: true);
                        break;
                    case AlertKind.Disk:
                        ui.Text($"Disk C: {arg:0}% full", key: 1, bold: true, wrap: true);
                        break;
                    case AlertKind.Offline:
                        ui.Text("Not responding", key: 1, bold: true, wrap: true);
                        break;
                    case AlertKind.Backup:
                        ui.Text("Backup failed: destination unreachable", key: 1, bold: true, wrap: true);
                        break;
                    default:
                        ui.Text($"Antivirus definitions {arg:0} days old", key: 1, bold: true, wrap: true);
                        break;
                }

                ui.Text(
                    $"{device.Name} · {Ago(buffer, _clock - _alertAt[alert])}",
                    key: 2,
                    fontSize: Look.Small,
                    textColor: theme.MutedText);
                if (cleared)
                {
                    ui.Text("Cleared", key: 3, fontSize: Look.Caption, bold: true, textColor: theme.Success);
                }
                else if (_alertRepeats[alert] > 0)
                {
                    // Each its own ui.Text: an interpolation inside a ?: is made into a string first, every render.
                    Element<Command> again;
                    if (_alertRepeats[alert] == 1)
                    {
                        again = ui.Text("Back again");
                    }
                    else
                    {
                        again = ui.Text($"Back again, {_alertRepeats[alert] + 1} times now");
                    }

                    again.Key(3).FontSize(Look.Caption).Bold().TextColor(colour);
                }
            }

            IconButton(ui, 3, Look.Check, "Acknowledge", theme.MutedText, AcknowledgeCommand(_alertId[alert]));
        }
    }

    [Command]
    private void PickFilter(int filter)
    {
        _filter = filter;
        Rebuild();
    }

    [Command]
    private void SearchChanged()
    {
        if (_searchVersion == _search.TextVersion)
        {
            return;
        }

        _searchVersion = _search.TextVersion;
        Rebuild();
    }

    [Command]
    private void TableChanged()
    {
        switch (_table.Action)
        {
            case TableAction.Sort:
                Rebuild();
                break;
            case TableAction.Select or TableAction.Activate:
                int row = _table.FocusRow;
                if (row < 0 || row >= _rowCount)
                {
                    break;
                }

                // One device at a time: the panel below shows it.
                _table.ClearSelection();
                _table.Select(row);
                if (_selected != _rows[row])
                {
                    _selected = _rows[row];
                    _scriptMenu = false;
                }

                break;
        }
    }

    // An alert clicked: its device, in the table and the panel.
    [Command]
    private void ShowDevice(int device)
    {
        _selected = device;
        _scriptMenu = false;
        // A device the filter or search hides: show everything again, so it's in the table.
        if (Array.IndexOf(_rows, _selected, 0, _rowCount) < 0)
        {
            _filter = 0;
            _search.SetText("");
            _searchVersion = _search.TextVersion;
        }

        Rebuild();
        _scrollToRow("rm-table", Array.IndexOf(_rows, _selected, 0, _rowCount));
    }

    [Command]
    private void AcknowledgeAll()
    {
        _alertCount = 0;
        if (_filter == ShowAlerts)
        {
            Rebuild();
        }
    }

    [Command]
    private void AskRestart() => _confirmRestart = true;

    [Command]
    private void CancelRestart() => _confirmRestart = false;

    [Command]
    private void Restart()
    {
        _confirmRestart = false;
        Device device = _devices[_selected];
        if (device.State != DeviceState.Online)
        {
            return;
        }

        device.State = DeviceState.Restarting;
        device.JobEnd = _clock + 9;
        device.Hot = 0;
        ClearAlert(_selected, AlertKind.Cpu);
        Note(_selected, LogKind.RestartAsked, 0, _clock);
        Rebuild();
    }

    [Command]
    private void Wake()
    {
        Device device = _devices[_selected];
        if (device.State != DeviceState.Offline || device.Kind == Laptop)
        {
            return;
        }

        device.State = DeviceState.Waking;
        device.JobEnd = _clock + 7;
        Note(_selected, LogKind.WakeAsked, 0, _clock);
        Rebuild();
    }

    [Command]
    private void OpenScriptMenu() => _scriptMenu = true;

    [Command]
    private void CloseScriptMenu() => _scriptMenu = false;

    [Command]
    private void RunScript(int script)
    {
        _scriptMenu = false;
        Device device = _devices[_selected];
        if (device.State != DeviceState.Online || device.Updating || device.Script >= 0)
        {
            return;
        }

        device.Script = script;
        device.JobEnd = _clock + ScriptSeconds[script];
    }

    [Command]
    private void InstallUpdates()
    {
        Device device = _devices[_selected];
        if (device.State != DeviceState.Online || device.Patches == 0 || device.Updating || device.Script >= 0)
        {
            return;
        }

        device.Updating = true;
        device.PatchesStart = device.Patches;
        device.JobEnd = _clock + 1.6;
        Note(_selected, LogKind.UpdatesStarted, device.Patches, _clock);
    }
}
