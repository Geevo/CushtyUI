// Dialogs and notices: modal dialogs, banners, toasts, progress, native file dialogs and more windows.

using GpuCs;
using GpuCs.Desktop;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.UI;
using static Parts;

public sealed partial class GalleryApp
{
    private const int NoDialog = 0;
    private const int RenameDialog = 1;
    private const int DeleteDialog = 2;
    private const int DiscardDialog = 3;
    private const int AboutDialog = 4;

    private int _dialog;
    private string _docName = "Trip to the coast";
    private bool _docGone;
    private bool _docEdited = true;
    private string _dialogStatus = "";
    private readonly TextEditor _rename = new();

    // The banners: an update that restarts, low storage, a failed sync that retries, and a tip.
    private readonly bool[] _bannerShut = new bool[4];
    private int _update;      // 0 ready, 1 restarting, 2 up to date
    private int _retry;       // 0 failed, 1 retrying, 2 synced
    private double _bannerDue = double.PositiveInfinity;

    private readonly ToastState _toasts = new(3);
    private int _archived;
    private int _undoId;
    private int _toastCount;
    private string _toastLog = "";

    // An upload run by the app's timer, and a sync of unknown length.
    private float _upload;
    private bool _uploading;
    private int _uploadStep;
    private double _uploadNext = double.PositiveInfinity;
    private double _syncEnd = double.PositiveInfinity;
    private bool _syncing;
    private string _syncStatus = "Last synced an hour ago.";

    private string[] _picked = [];
    private string _pickTitle = "Nothing picked yet.";
    private FileDialogKind _pickKind;

    private AppWindow? _palette;
    private AppWindow? _export;
    private string _exportStatus = "";

    // How much of the file each tick of the upload sends: uneven, as a real upload goes.
    private static readonly float[] UploadSteps =
        [0.031f, 0.012f, 0.044f, 0.008f, 0.027f, 0.019f, 0.036f, 0.005f, 0.022f];
    private const float UploadMb = 8.4f;
    private const double UploadTick = 0.12; // seconds between the upload's steps

    private static readonly FileFilter[] ImageFilters = [new("Images", "png;jpg;jpeg;webp"), new("Every file", "*")];
    private static readonly FileFilter[] TextFilters = [new("Text", "txt;md")];

    private void ShowDialogs(Ui<Command> ui)
    {
        Header(ui, "COMPONENTS", "Dialogs and notices",
            "Dialogs that hold the keyboard until they're answered, banners and toasts that tell without taking the " +
            "focus, progress for work of known and unknown length, the desktop's own file dialogs, and more windows.");
        DialogCard(ui, 2);
        using (ui.Grid(key: 3, gap: 16, columns: 2))
        {
            BannerCard(ui, 1);
            ToastCard(ui, 2);
        }
        ProgressCard(ui, 4);
        using (ui.Grid(key: 5, gap: 16, columns: 2))
        {
            FileDialogCard(ui, 1);
            WindowCard(ui, 2);
        }
        OpenDialog(ui);
    }

    // A document with a rename, a delete and an About, each its own kind of dialog.
    private void DialogCard(Ui<Command> ui, int key)
    {
        Theme theme = ui.Theme;
        using (Card(ui, key, "Dialogs",
            "A dialog of your own, a confirm and a message box. Tab stays inside, Enter presses the default button, " +
            "Escape cancels, and the focus comes back to the button that opened it."))
        {
            using (ui.Row(
                key: 1,
                fillWidth: true,
                gap: 14,
                alignItems: Align.Center,
                padding: 14,
                radius: Look.ControlRadius,
                fill: StageFill(theme),
                border: (1, theme.Border)))
            {
                ColorF iconFill = theme.Accent.WithAlpha(theme.IsDark ? 0.18f : 0.10f);
                using (ui.Column(key: 1, role: Role.Decoration, size: 40, center: true, radius: 10, fill: iconFill))
                    ui.Icon(Look.Doc, key: 1, size: 20, textColor: theme.AccentText);
                using (ui.Column(key: 2, grow: true, gap: 2))
                {
                    string title = _docName;
                    ColorF titleColor = theme.Text;
                    string state = _docEdited ? "Edited, not saved" : "Saved";
                    if (_docGone)
                    {
                        title = "No document";
                        titleColor = theme.MutedText;
                        state = "Deleted. Bring it back to try again.";
                    }
                    ui.Text(title, key: 1, bold: true, textColor: titleColor);
                    ui.Text(state, key: 2, fontSize: Look.Small, textColor: theme.MutedText);
                }
                if (_docGone)
                {
                    ui.Button(new Msg(Act.DocRestore), "Bring it back", key: 3);
                }
                else
                {
                    ui.Button(new Msg(Act.DialogOpen, RenameDialog), "Rename", key: 3);
                    ui.Button(new Msg(Act.DialogOpen, DiscardDialog), "Discard changes", key: 4, disabled: !_docEdited);
                    ui.Button(new Msg(Act.DialogOpen, DeleteDialog), "Delete", ButtonKind.Destructive, key: 5);
                }
                ui.Button(new Msg(Act.DialogOpen, AboutDialog), "About", key: 6);
            }
            bool answered = _dialogStatus.Length > 0;
            Status(ui, 2, answered ? _dialogStatus : "No dialog answered yet.", answered);
        }
    }

    // The open dialog, described last so it is drawn above the page.
    private void OpenDialog(Ui<Command> ui)
    {
        switch (_dialog)
        {
            case RenameDialog:
                RenameDocumentDialog(ui);
                break;
            case DeleteDialog:
                ui.Confirm(
                    "Delete the document?",
                    "It goes for good, with its history. Enter presses Cancel here, so a slip of the key deletes " +
                    "nothing.",
                    "Delete",
                    new Msg(Act.DeleteYes),
                    new Msg(Act.DialogCancel),
                    ButtonKind.Destructive).Key(900);
                break;
            case DiscardDialog:
                ui.Confirm(
                    "Discard your changes?",
                    "The document goes back to how it was when you last saved it.",
                    "Discard",
                    new Msg(Act.DiscardYes),
                    new Msg(Act.DialogCancel)).Key(900);
                break;
            case AboutDialog:
                ui.MessageBox(
                    "About the gallery",
                    "Every control on these pages is gpu-cs, drawn on the GPU. Nothing here is a picture of one.",
                    new Msg(Act.DialogCancel)).Key(900);
                break;
        }
    }

    private void RenameDocumentDialog(Ui<Command> ui)
    {
        Theme theme = ui.Theme;
        using (ui.Dialog(key: 900, onDismiss: new Msg(Act.DialogCancel)).LabelledBy("gpu-cs.dialog.title"))
        {
            ui.DialogTitle("Rename the document");
            ui.Text("A name shows in the list and on the tab.", key: 2, wrap: true, textColor: theme.MutedText);
            ui.TextField(
                _rename,
                "A name",
                key: "rename",
                label: "Name",
                fillWidth: true,
                onChange: new Msg(Act.RenameEdit));
            bool empty = _rename.Text.Trim().Length == 0;
            if (empty)
                ui.Text("The name can't be empty.", key: 4, fontSize: Look.Small, textColor: theme.Error);
            using (ui.Row(key: 5, gap: 8, justify: Justify.End))
            {
                ui.Button(new Msg(Act.DialogCancel), "Cancel", key: 1, minWidth: 80);
                ui.Button(
                    new Msg(Act.RenameSave),
                    "Rename",
                    ButtonKind.Primary,
                    key: 2,
                    minWidth: 80,
                    disabled: empty).Default();
            }
        }
    }

    // Four banners, each closable; three with an action that changes it.
    private void BannerCard(Ui<Command> ui, int key)
    {
        using (Card(ui, key, "Banners",
            "Across the top of what they're about. Read out when they appear, without taking the focus; an error " +
            "reads as an alert."))
        {
            using (ui.Column(key: 1, fillWidth: true, gap: 10))
            {
                if (!_bannerShut[0])
                    UpdateBanner(ui);
                if (!_bannerShut[1])
                {
                    using (ui.Banner(
                        NoticeKind.Warning,
                        "Storage is 92% full.",
                        new Msg(Act.BannerClose, 1),
                        key: 2).Begin())
                    {
                        ui.Button(new Msg(Act.BannerAction, 1), "Free up space", key: 5);
                    }
                }
                if (!_bannerShut[2])
                    SyncBanner(ui);
                if (!_bannerShut[3])
                {
                    ui.Banner(
                        NoticeKind.Info,
                        "A banner without a close button stays until the app takes it away.",
                        key: 4);
                }
            }
            bool any = false;
            for (int i = 0; i < _bannerShut.Length; i++)
                any |= _bannerShut[i];
            if (any || _update != 0 || _retry != 0)
                ui.Button(new Msg(Act.BannersReset), "Bring them back", key: 2);
        }
    }

    // A new version: Restart shows a spinner, then that it's up to date.
    private void UpdateBanner(Ui<Command> ui)
    {
        var close = new Msg(Act.BannerClose, 0);
        if (_update == 2)
        {
            ui.Banner(NoticeKind.Success, "You're up to date.", close, key: 1);
            return;
        }
        bool restarting = _update == 1;
        string text = restarting ? "Restarting..." : "A new version is ready.";
        using (ui.Banner(NoticeKind.Info, text, close, key: 1).Begin())
        {
            if (restarting)
                ui.Spinner(key: 5, size: 18, label: "Restarting");
            else
                ui.Button(new Msg(Act.BannerAction, 0), "Restart", key: 5);
        }
    }

    // A failed sync: Retry shows a spinner, then that it worked.
    private void SyncBanner(Ui<Command> ui)
    {
        var close = new Msg(Act.BannerClose, 2);
        if (_retry == 2)
        {
            ui.Banner(NoticeKind.Success, "All 3 files synced.", close, key: 3);
            return;
        }
        bool retrying = _retry == 1;
        string text = retrying ? "Trying again..." : "3 files didn't sync.";
        using (ui.Banner(NoticeKind.Error, text, close, key: 3).Begin())
        {
            if (retrying)
                ui.Spinner(key: 5, size: 18, label: "Trying again");
            else
                ui.Button(new Msg(Act.BannerAction, 2), "Retry", key: 5);
        }
    }

    // Toasts in the window's corner: one with an Undo, one that stays, and a burst that queues.
    private void ToastCard(Ui<Command> ui, int key)
    {
        using (Card(ui, key, "Toasts",
            "Stacked in the corner, newest at the bottom. They wait while the pointer is over them or the focus is " +
            "in them; F6 takes the focus there and back. An error stays until closed."))
        {
            using (ui.Row(key: 1, gap: 8, wrapItems: true))
            {
                ui.Button(new Msg(Act.ToastSave), "Save", key: 1);
                ui.Button(new Msg(Act.ToastArchive), "Archive", ButtonKind.Primary, key: 2);
                ui.Button(new Msg(Act.ToastFail), "Send offline", key: 3);
                ui.Button(new Msg(Act.ToastBurst), "Five at once", key: 4);
            }
            Span<char> buffer = stackalloc char[64];
            ui.Text(
                Format(buffer, $"{_archived} archived. {_toasts.Count} toasts held; three show at once."),
                key: 2,
                fontSize: Look.Small,
                textColor: ui.Theme.MutedText);
            bool closed = _toastLog.Length > 0;
            Status(ui, 3, closed ? _toastLog : "No toast has closed yet.", closed);
        }
    }

    private void ProgressCard(Ui<Command> ui, int key)
    {
        Theme theme = ui.Theme;
        using (Card(ui, key, "Progress",
            "A bar for work of known length that springs to each new value, and a bar and a spinner for waits of " +
            "unknown length. Those two draw frames only while they're on screen."))
        using (ui.Grid(key: 1, gap: 16, columns: 2))
        {
            UploadPanel(ui, theme);
            SyncPanel(ui, theme);
        }
    }

    private void UploadPanel(Ui<Command> ui, Theme theme)
    {
        Span<char> buffer = stackalloc char[48];
        using (ui.Column(
            key: 1,
            gap: 12,
            padding: 16,
            radius: Look.ControlRadius,
            fill: StageFill(theme),
            border: (1, theme.Border)))
        {
            using (ui.Row(key: 1, fillWidth: true, gap: 10, alignItems: Align.Center))
            {
                ui.Icon(Look.Doc, key: 1, size: 18, textColor: theme.MutedText, role: Role.Decoration);
                ui.Text("holiday-photos.zip", key: 2, grow: true, bold: true);
                ReadOnlySpan<char> sent = _upload >= 1
                    ? "Uploaded"
                    : Format(buffer, $"{_upload * UploadMb:0.0} of {UploadMb:0.0} MB");
                ui.Text(sent, key: 3, fontSize: Look.Small, textColor: theme.MutedText);
            }
            ui.Progress(_upload, key: 2, fillWidth: true, label: "Upload");
            using (ui.Row(key: 3, gap: 8))
            {
                if (_upload >= 1)
                {
                    ui.Button(new Msg(Act.UploadReset), "Upload again", key: 1);
                }
                else
                {
                    string label = "Upload";
                    if (_uploading)
                        label = "Pause";
                    else if (_upload > 0)
                        label = "Resume";
                    ButtonKind kind = _uploading ? ButtonKind.Standard : ButtonKind.Primary;
                    ui.Button(new Msg(Act.UploadRun), label, kind, key: 1);
                    ui.Button(new Msg(Act.UploadReset), "Cancel", key: 2, disabled: _upload == 0);
                }
            }
        }
    }

    private void SyncPanel(Ui<Command> ui, Theme theme)
    {
        using (ui.Column(
            key: 2,
            gap: 12,
            padding: 16,
            radius: Look.ControlRadius,
            fill: StageFill(theme),
            border: (1, theme.Border)))
        {
            using (ui.Row(key: 1, fillWidth: true, gap: 10, alignItems: Align.Center))
            {
                if (_syncing)
                    ui.Spinner(key: 1, size: 18, label: "Syncing");
                else
                    ui.Icon(Look.Check, key: 1, size: 18, textColor: theme.Success, role: Role.Decoration);
                ui.Text("Mail", key: 2, grow: true, bold: true);
                ui.Text(
                    _syncing ? "Syncing..." : _syncStatus,
                    key: 3,
                    fontSize: Look.Small,
                    textColor: theme.MutedText);
            }
            if (_syncing)
                ui.Progress(key: 2, fillWidth: true, label: "Sync");
            else
                ui.Box(key: 3, fillWidth: true, height: 6, radius: 3, fill: theme.Track, role: Role.Decoration);
            using (ui.Row(key: 4, gap: 8))
                ui.Button(new Msg(Act.SyncRun), _syncing ? "Stop" : "Sync now", key: 1);
        }
    }

    private void FileDialogCard(Ui<Command> ui, int key)
    {
        Theme theme = ui.Theme;
        using (Card(ui, key, "File dialogs",
            "The desktop's own dialogs for opening files, saving one and picking a folder. The app carries on " +
            "while one is open; the answer comes as a message."))
        {
            using (ui.Row(key: 1, gap: 8, wrapItems: true))
            {
                ui.Button(new Msg(Act.PickFile, (int)FileDialogKind.Open), "Open images", key: 1);
                ui.Button(new Msg(Act.PickFile, (int)FileDialogKind.Save), "Save as", key: 2);
                ui.Button(new Msg(Act.PickFile, (int)FileDialogKind.Folder), "Pick a folder", key: 3);
            }
            using (ui.Column(
                key: 2,
                fillWidth: true,
                gap: 6,
                padding: 12,
                minHeight: 96,
                radius: Look.ControlRadius,
                fill: StageFill(theme),
                border: (1, theme.Border)))
            {
                ColorF titleColor = _picked.Length == 0 ? theme.MutedText : theme.Text;
                ui.Text(_pickTitle, key: 1, fontSize: Look.Small, bold: true, textColor: titleColor);
                int shown = Math.Min(_picked.Length, 4);
                VectorPath icon = _pickKind == FileDialogKind.Folder ? Look.Folder : Look.Doc;
                for (int i = 0; i < shown; i++)
                {
                    using (ui.Row(key: 10 + i, gap: 8, alignItems: Align.Center))
                    {
                        ui.Icon(icon, key: 1, size: 15, textColor: theme.MutedText, role: Role.Decoration);
                        ui.Text(_picked[i], key: 2, fontSize: Look.Small, grow: true, ellipsis: true);
                    }
                }
                if (_picked.Length > shown)
                {
                    Span<char> buffer = stackalloc char[32];
                    ui.Text(
                        Format(buffer, $"and {_picked.Length - shown} more"),
                        key: 20,
                        fontSize: Look.Small,
                        textColor: theme.MutedText);
                }
            }
        }
    }

    private void WindowCard(Ui<Command> ui, int key)
    {
        bool paletteOpen = _palette is { IsOpen: true };
        bool exportOpen = _export is { IsOpen: true };
        using (Card(ui, key, "More windows",
            "A window of its own that stays above this one and talks to it, and a modal one that holds this window " +
            "until it closes."))
        {
            using (ui.Row(key: 1, gap: 8, wrapItems: true))
            {
                ui.Button(new Msg(Act.PaletteOpen), paletteOpen ? "Close the palette" : "Open a palette", key: 1);
                ui.Button(new Msg(Act.ExportOpen), "Export...", ButtonKind.Primary, key: 2, disabled: exportOpen);
            }
            string palette = paletteOpen
                ? "The palette is open: pick an accent there."
                : "The palette changes this window's accent.";
            Status(ui, 2, palette, paletteOpen);
            bool exported = _exportStatus.Length > 0;
            Status(ui, 3, exported ? _exportStatus : "Nothing exported yet.", exported);
        }
    }

    private static void Status(Ui<Command> ui, int key, ReadOnlySpan<char> text, bool lit)
    {
        Theme theme = ui.Theme;
        using (ui.Row(key: key, gap: 8, alignItems: Align.Center))
        {
            ui.Box(key: 1, size: 8, radius: 4, fill: lit ? theme.Success : theme.Track, role: Role.Decoration);
            ui.Text(text, key: 2, fontSize: Look.Small, textColor: theme.MutedText, wrap: true);
        }
    }

    // The soonest of every page's timers: the window sleeps until then.
    protected override double NextTick(UiContext ui)
    {
        double next = Math.Min(_uploadNext, _syncEnd);
        next = Math.Min(next, _bannerDue);
        next = Math.Min(next, _saveDue);
        double pages = Math.Min(Math.Min(StocksNextTick(), RmmNextTick()), ChatNextTick());
        return Math.Min(next, pages);
    }

    protected override void OnTick(UiContext ui)
    {
        double now = ui.Now;
        StocksTick(now);
        RmmTick(now);
        ChatTick(now);
        if (now >= _uploadNext)
        {
            float step = UploadSteps[_uploadStep % UploadSteps.Length];
            _uploadStep++;
            _upload = MathF.Min(1, _upload + step);
            if (_upload >= 1)
            {
                _uploading = false;
                _uploadNext = double.PositiveInfinity;
            }
            else
            {
                _uploadNext = now + UploadTick;
            }
        }
        if (now >= _syncEnd)
        {
            _syncing = false;
            _syncEnd = double.PositiveInfinity;
            _syncStatus = "Synced just now. 12 new.";
        }
        if (now >= _bannerDue)
        {
            _bannerDue = double.PositiveInfinity;
            if (_update == 1)
                _update = 2;
            if (_retry == 1)
                _retry = 2;
        }
        MotionTick(now);
        Invalidate();
    }

    private void UpdateDialogs(UiContext ctx, Msg msg)
    {
        const double BannerWait = 1.6; // seconds a banner's action pretends to take
        switch (msg.Action)
        {
            case Act.DialogOpen:
                _dialog = msg.Id;
                if (_dialog == RenameDialog)
                {
                    _rename.SetText(_docName);
                    _rename.SelectAll();
                }
                break;
            case Act.DialogCancel:
                _dialogStatus = _dialog switch
                {
                    AboutDialog => "Read the About box.",
                    RenameDialog => "Kept the old name.",
                    _ => "Cancelled. Nothing changed.",
                };
                _dialog = NoDialog;
                break;
            case Act.RenameEdit:
                break;
            case Act.RenameSave:
                ReadOnlySpan<char> name = _rename.Text.Trim();
                if (name.Length == 0)
                    break;
                if (!name.SequenceEqual(_docName))
                {
                    _docName = name.ToString();
                    _docEdited = true;
                }
                _dialogStatus = "Renamed it.";
                _dialog = NoDialog;
                break;
            case Act.DeleteYes:
                _docGone = true;
                _dialogStatus = "Deleted it.";
                _dialog = NoDialog;
                break;
            case Act.DiscardYes:
                _docEdited = false;
                _dialogStatus = "Discarded the changes.";
                _dialog = NoDialog;
                break;
            case Act.DocRestore:
                _docGone = false;
                _docName = "Trip to the coast";
                _docEdited = true;
                _dialogStatus = "";
                break;

            case Act.BannerClose:
                _bannerShut[msg.Id] = true;
                break;
            case Act.BannerAction:
                if (msg.Id == 0)
                {
                    _update = 1;
                    _bannerDue = ctx.Now + BannerWait;
                }
                else if (msg.Id == 2)
                {
                    _retry = 1;
                    _bannerDue = ctx.Now + BannerWait;
                }
                else
                {
                    _bannerShut[1] = true;
                }
                break;
            case Act.BannersReset:
                Array.Clear(_bannerShut);
                _update = 0;
                _retry = 0;
                _bannerDue = double.PositiveInfinity;
                break;

            case Act.ToastSave:
                _toasts.Show("Saved.", NoticeKind.Success, timeout: 3);
                break;
            case Act.ToastArchive:
                _archived++;
                _undoId = _toasts.Show("Conversation archived.", NoticeKind.Info, "Undo");
                break;
            case Act.ToastFail:
                _toasts.Show("Couldn't send: you're offline. It stays until you close it.", NoticeKind.Error);
                break;
            case Act.ToastBurst:
                for (int i = 0; i < 5; i++)
                {
                    _toasts.Show(BurstTexts[_toastCount % BurstTexts.Length], NoticeKind.Info, timeout: 4);
                    _toastCount++;
                }
                break;
            case Act.ToastChanged:
                bool undo = _toasts.Event == ToastEvent.Action && _toasts.Target == _undoId;
                if (undo)
                    _archived--;
                _toastLog = _toasts.Event switch
                {
                    ToastEvent.Action when undo => "Undo pressed: the conversation is back.",
                    ToastEvent.Action => "An action was pressed.",
                    ToastEvent.Closed => "A toast was closed.",
                    ToastEvent.TimedOut => "A toast timed out.",
                    _ => _toastLog,
                };
                break;

            case Act.UploadRun:
                _uploading = !_uploading;
                _uploadNext = _uploading ? ctx.Now + UploadTick : double.PositiveInfinity;
                break;
            case Act.UploadReset:
                _upload = 0;
                _uploadStep = 0;
                _uploading = false;
                _uploadNext = double.PositiveInfinity;
                break;
            case Act.SyncRun:
                _syncing = !_syncing;
                _syncEnd = _syncing ? ctx.Now + 2.5 : double.PositiveInfinity;
                if (!_syncing)
                    _syncStatus = "Stopped. Nothing new.";
                break;

            case Act.PickFile:
                _pickKind = (FileDialogKind)msg.Id;
                ShowFileDialog(ctx, MakeFileDialog(_pickKind), new Msg(Act.FilePicked));
                break;
            case Act.FilePicked:
                _picked = FileDialogAnswer.Paths;
                _pickTitle = PickTitle(FileDialogAnswer);
                break;

            case Act.PaletteOpen:
                if (_palette is { IsOpen: true })
                {
                    _palette.Close();
                }
                else
                {
                    var options = new WindowOptions { Title = "Palette", Width = 300, Height = 360, Resizable = false };
                    _palette = ctx.OpenWindow(new PaletteApp(this) { Theme = Theme }, options);
                }
                break;
            case Act.ExportOpen:
                {
                    var options = new WindowOptions
                    {
                        Title = "Export",
                        Width = 420,
                        Height = 330,
                        Resizable = false,
                        Modal = true,
                    };
                    _export = ctx.OpenWindow(new ExportApp(this) { Theme = Theme }, options);
                    break;
                }
            case Act.Exported:
                _exportStatus = msg.Id switch
                {
                    0 => "Exported as PDF.",
                    1 => "Exported as HTML.",
                    _ => "Exported as plain text.",
                };
                break;
            case Act.WindowClosed:
                break; // a window closed: the buttons read it as they render
        }
    }

    private static FileDialog MakeFileDialog(FileDialogKind kind)
    {
        return kind switch
        {
            FileDialogKind.Open => new FileDialog
            {
                Kind = FileDialogKind.Open,
                Title = "Open images",
                AllowMany = true,
                Filters = ImageFilters,
            },
            FileDialogKind.Save => new FileDialog
            {
                Kind = FileDialogKind.Save,
                Title = "Save the note as",
                Filters = TextFilters,
            },
            _ => new FileDialog { Kind = FileDialogKind.Folder, Title = "Pick a folder" },
        };
    }

    // The line over what a file dialog gave back.
    private string PickTitle(FileDialogResult answer)
    {
        if (answer.Error != null)
            return "The dialog couldn't open: " + answer.Error;
        if (answer.Cancelled)
            return "Cancelled.";
        switch (_pickKind)
        {
            case FileDialogKind.Open:
                return answer.Paths.Length == 1 ? "Opened one image:" : $"Opened {answer.Paths.Length} images:";
            case FileDialogKind.Save:
                return "Saving to:";
            default:
                return "Picked the folder:";
        }
    }

    private static readonly string[] BurstTexts =
    [
        "Photo 1 of 5 uploaded.",
        "Photo 2 of 5 uploaded.",
        "Photo 3 of 5 uploaded.",
        "Photo 4 of 5 uploaded.",
        "Photo 5 of 5 uploaded.",
    ];

    // Keeps the other windows in this window's look when its mode or accent changes.
    private void ThemeWindows()
    {
        if (_palette is { IsOpen: true, App: PaletteApp palette })
            palette.Theme = Theme;
        if (_export is { IsOpen: true, App: ExportApp export })
            export.Theme = Theme;
    }
}

public readonly record struct WinMsg(int Act, int Id = 0);

// A small window of accents: picking one changes the gallery's.
internal sealed class PaletteApp(GalleryApp gallery) : UiApp<WinMsg>
{
    private const int PickAccent = 1;

    private int _accent = gallery.Accent;

    protected override void Render(Ui<WinMsg> ui)
    {
        Theme theme = ui.Theme;
        ui.Root.Fill(theme.Background).Padding(18).Gap(14);
        ui.Text("Accent", key: 1, fontSize: Look.Lead, bold: true);
        ui.Text("Changes the gallery behind.", key: 2, fontSize: Look.Small, textColor: theme.MutedText);
        using (ui.RadioGroup(key: 3, gap: 4, label: "Accent"))
        {
            for (int i = 0; i < Look.AccentNames.Length; i++)
            {
                bool picked = i == _accent;
                ColorF fill = picked ? theme.Selection : ColorF.Transparent;
                ColorF hoverFill = picked ? theme.Selection : theme.Hover;
                using (ui.Row(
                    key: i + 1,
                    label: Look.AccentNames[i],
                    gap: 12,
                    alignItems: Align.Center,
                    padding: (8, 6),
                    radius: Look.ControlRadius,
                    fill: fill,
                    hoverFill: hoverFill,
                    pressedFill: theme.Pressed,
                    onClick: new WinMsg(PickAccent, i)).Role(Role.RadioButton, picked).RingsFocus())
                {
                    ui.Box(key: 1, size: 18, radius: 9, fill: Look.Accents[i], role: Role.Decoration);
                    ui.Text(Look.AccentNames[i], key: 2);
                }
            }
        }
    }

    protected override void Update(UiContext ui, WinMsg msg)
    {
        _accent = msg.Id;
        gallery.Post(new Msg(Act.Accent, msg.Id));
    }

    public override void OnClosed(UiContext ui) => gallery.Post(new Msg(Act.WindowClosed));
}

// A modal export window: the gallery takes no input until it closes.
internal sealed class ExportApp(GalleryApp gallery) : UiApp<WinMsg>
{
    private const int PickFormat = 1;
    private const int ToggleImages = 2;
    private const int CancelExport = 3;
    private const int ConfirmExport = 4;

    private static readonly string[] Formats = ["PDF", "HTML", "Plain text"];
    private int _format;
    private bool _images = true;

    protected override void Render(Ui<WinMsg> ui)
    {
        Theme theme = ui.Theme;
        ui.Root.Fill(theme.Background).Padding(20).Gap(14);
        ui.Text("Export the note", key: 1, fontSize: Look.Lead, bold: true);
        ui.Text(
            "The gallery waits until this window closes.",
            key: 2,
            fontSize: Look.Small,
            textColor: theme.MutedText);
        using (ui.RadioGroup(key: 3, gap: 6, label: "Format"))
        {
            for (int i = 0; i < Formats.Length; i++)
                ui.Radio(_format == i, new WinMsg(PickFormat, i), Formats[i], key: i + 1);
        }
        ui.Checkbox(_images, new WinMsg(ToggleImages), "Include images", key: 4);
        ui.Spacer(key: 5);
        using (ui.Row(key: 6, gap: 8, justify: Justify.End))
        {
            ui.Button(new WinMsg(CancelExport), "Cancel", key: 1, minWidth: 80);
            ui.Button(new WinMsg(ConfirmExport), "Export", ButtonKind.Primary, key: 2, minWidth: 80).Default();
        }
        ui.Shortcut(Keys.Escape, KeyModifiers.None, new WinMsg(CancelExport));
    }

    protected override void Update(UiContext ui, WinMsg msg)
    {
        switch (msg.Act)
        {
            case PickFormat:
                _format = msg.Id;
                break;
            case ToggleImages:
                _images = !_images;
                break;
            case CancelExport:
                ui.CloseWindow();
                break;
            case ConfirmExport:
                gallery.Post(new Msg(Act.Exported, _format));
                ui.CloseWindow();
                break;
        }
    }

    public override void OnClosed(UiContext ui) => gallery.Post(new Msg(Act.WindowClosed));
}
