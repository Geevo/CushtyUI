// Dialogs and notices: modal dialogs, banners, toasts, progress, skeletons, native file dialogs and more windows.

using GpuCs;
using GpuCs.Desktop;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.UI;
using static Parts;

// The page opens windows and file dialogs through the gallery, and shows its toasts in the gallery's stack.
public sealed partial class DialogsPage(GalleryApp gallery, ToastState toasts)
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

    private int _archived;
    private int _undoId;
    private int _toastCount;
    private string _toastLog = "";

    // An upload run by the app's timer, and a sync of unknown length.
    private float _upload;
    private int _storage = 60; // the ring's value, in percent
    private bool _uploading;
    private int _uploadStep;
    private double _uploadNext = double.PositiveInfinity;
    private double _syncEnd = double.PositiveInfinity;
    private bool _syncing;
    private string _syncStatus = "Last synced an hour ago.";

    // A profile shown as skeletons while it loads.
    private bool _profileLoading = true;
    private int _profileLoads; // which load is the latest: an earlier one coming back late is ignored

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

    public void Render(Ui<Command> ui)
    {
        Header(ui, "COMPONENTS", "Dialogs and notices",
            "Dialogs that hold the keyboard until they're answered, banners and toasts that tell without taking the " +
            "focus, progress for work of known and unknown length, skeletons while a page loads, the desktop's own " +
            "file dialogs, and more windows.");
        DialogCard(ui, 2);
        using (ui.Grid(key: 3, gap: 16, columns: 2))
        {
            BannerCard(ui, 1);
            ToastCard(ui, 2);
        }

        ProgressCard(ui, 4);
        SkeletonCard(ui, 6);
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
                {
                    ui.Icon(Look.Doc, key: 1, size: 20, textColor: theme.AccentText);
                }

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
                    ui.Button(RestoreDocumentCommand, "Bring it back", key: 3);
                }
                else
                {
                    ui.Button(ShowDialogCommand(RenameDialog), "Rename", key: 3);
                    ui.Button(
                        ShowDialogCommand(DiscardDialog),
                        "Discard changes",
                        key: 4,
                        disabled: !_docEdited);
                    ui.Button(ShowDialogCommand(DeleteDialog), "Delete", ButtonKind.Destructive, key: 5);
                }

                ui.Button(ShowDialogCommand(AboutDialog), "About", key: 6);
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
                    DeleteDocumentCommand,
                    CancelDialogCommand,
                    ButtonKind.Destructive).Key(900);
                break;
            case DiscardDialog:
                ui.Confirm(
                    "Discard your changes?",
                    "The document goes back to how it was when you last saved it.",
                    "Discard",
                    DiscardChangesCommand,
                    CancelDialogCommand).Key(900);
                break;
            case AboutDialog:
                ui.MessageBox(
                    "About the gallery",
                    "Every control on these pages is gpu-cs, drawn on the GPU. Nothing here is a picture of one.",
                    CancelDialogCommand).Key(900);
                break;
        }
    }

    private void RenameDocumentDialog(Ui<Command> ui)
    {
        Theme theme = ui.Theme;
        using (ui.Dialog(key: 900, onDismiss: CancelDialogCommand).LabelledBy("gpu-cs.dialog.title"))
        {
            ui.DialogTitle("Rename the document");
            ui.Text("A name shows in the list and on the tab.", key: 2, wrap: true, textColor: theme.MutedText);
            ui.TextField(
                _rename,
                "A name",
                key: "rename",
                label: "Name",
                fillWidth: true);
            bool empty = _rename.Text.Trim().Length == 0;
            if (empty)
            {
                ui.Text("The name can't be empty.", key: 4, fontSize: Look.Small, textColor: theme.Error);
            }

            using (ui.Row(key: 5, gap: 8, justify: Justify.End))
            {
                ui.Button(CancelDialogCommand, "Cancel", key: 1, minWidth: 80);
                ui.Button(
                    SaveNameCommand,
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
                {
                    UpdateBanner(ui);
                }

                if (!_bannerShut[1])
                {
                    using (ui.Banner(
                        NoticeKind.Warning,
                        "Storage is 92% full.",
                        CloseBannerCommand(1),
                        key: 2).Begin())
                    {
                        ui.Button(BannerActionCommand(1), "Free up space", key: 5);
                    }
                }

                if (!_bannerShut[2])
                {
                    SyncBanner(ui);
                }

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
            {
                any |= _bannerShut[i];
            }

            if (any || _update != 0 || _retry != 0)
            {
                ui.Button(ResetBannersCommand, "Bring them back", key: 2);
            }
        }
    }

    // A new version: Restart shows a spinner, then that it's up to date.
    private void UpdateBanner(Ui<Command> ui)
    {
        Command close = CloseBannerCommand(0);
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
            {
                ui.Spinner(key: 5, size: 18, label: "Restarting");
            }
            else
            {
                ui.Button(BannerActionCommand(0), "Restart", key: 5);
            }
        }
    }

    // A failed sync: Retry shows a spinner, then that it worked.
    private void SyncBanner(Ui<Command> ui)
    {
        Command close = CloseBannerCommand(2);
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
            {
                ui.Spinner(key: 5, size: 18, label: "Trying again");
            }
            else
            {
                ui.Button(BannerActionCommand(2), "Retry", key: 5);
            }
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
                ui.Button(SaveToastCommand, "Save", key: 1);
                ui.Button(ArchiveToastCommand, "Archive", ButtonKind.Primary, key: 2);
                ui.Button(OfflineToastCommand, "Send offline", key: 3);
                ui.Button(BurstToastsCommand, "Five at once", key: 4);
            }

            Span<char> buffer = stackalloc char[64];
            ui.Text(
                Format(buffer, $"{_archived} archived. {toasts.Count} toasts held; three show at once."),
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
        Axis direction = ui.ByWidth(GalleryApp.Wide, Axis.Column, Axis.Row);
        using (Card(ui, key, "Progress",
            "A ring and a bar for work of known length that spring to each new value, and a bar and a spinner for " +
            "waits of unknown length. Those two draw frames only while they're on screen."))
        using (ui.Row(key: 1, gap: 16).Direction(direction))
        {
            RingPanel(ui, theme);
            using (ui.Column(key: 2, gap: 16, grow: true))
            {
                UploadPanel(ui, theme);
                SyncPanel(ui, theme);
            }
        }
    }

    // A ring gauge in the accent going to its partner colour, with the figure and what it counts inside.
    private void RingPanel(Ui<Command> ui, Theme theme)
    {
        Span<char> buffer = stackalloc char[8];
        ColorF partner = Look.Partner(gallery.Accent);
        using (ui.Column(
            key: 3,
            gap: 14,
            padding: 16,
            alignItems: Align.Center,
            radius: Look.ControlRadius,
            fill: StageFill(theme),
            border: (1, theme.Border)))
        {
            using (ui.ProgressRing(
                _storage / 100f,
                12,
                theme.Accent,
                partner,
                key: 1,
                label: "Storage used",
                size: 132))
            {
                ui.Text(Format(buffer, $"{_storage} %"), key: 1, fontSize: Look.Title, bold: true);
                // The figure on the ring's centre, and what it counts under it, out of the flow.
                ui.Text(
                    "used",
                    key: 2,
                    pin: (Align.Center, Align.Center, 0, 26),
                    fontSize: Look.Small,
                    textColor: theme.MutedText);
            }

            using (ui.Row(key: 2, gap: 8))
            {
                ui.Button(StorageCommand(-10), "Less", key: 1, disabled: _storage == 0);
                ui.Button(StorageCommand(10), "More", key: 2, disabled: _storage == 100);
            }
        }
    }

    [Command]
    private void Storage(int change)
    {
        _storage = Math.Clamp(_storage + change, 0, 100);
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
                    ui.Button(ResetUploadCommand, "Upload again", key: 1);
                }
                else
                {
                    string label = "Upload";
                    if (_uploading)
                    {
                        label = "Pause";
                    }
                    else if (_upload > 0)
                    {
                        label = "Resume";
                    }

                    ButtonKind kind = _uploading ? ButtonKind.Standard : ButtonKind.Primary;
                    ui.Button(RunUploadCommand, label, kind, key: 1);
                    ui.Button(ResetUploadCommand, "Cancel", key: 2, disabled: _upload == 0);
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
                {
                    ui.Spinner(key: 1, size: 18, label: "Syncing");
                }
                else
                {
                    ui.Icon(Look.Check, key: 1, size: 18, textColor: theme.Success, role: Role.Decoration);
                }

                ui.Text("Mail", key: 2, grow: true, bold: true);
                ui.Text(
                    _syncing ? "Syncing..." : _syncStatus,
                    key: 3,
                    fontSize: Look.Small,
                    textColor: theme.MutedText);
            }

            if (_syncing)
            {
                ui.Progress(key: 2, fillWidth: true, label: "Sync");
            }
            else
            {
                ui.Box(key: 3, fillWidth: true, height: 6, radius: 3, fill: theme.Track, role: Role.Decoration);
            }

            using (ui.Row(key: 4, gap: 8))
            {
                ui.Button(RunSyncCommand, _syncing ? "Stop" : "Sync now", key: 1);
            }
        }
    }

    // Skeletons stand in for a profile while it loads, laid out as it will be, so nothing moves when it comes.
    private void SkeletonCard(Ui<Command> ui, int key)
    {
        Theme theme = ui.Theme;
        using (Card(ui, key, "Skeleton screens",
            "Skeleton blocks stand where content will be while it loads, so the page has its shape at once and " +
            "nothing jumps when it comes. One light sweeps across them all, run by the compositor: the app " +
            "doesn't render while it waits. busy: true tells a screen reader the profile is loading."))
        using (ui.Column(
            key: 1,
            fillWidth: true,
            gap: 18,
            padding: 22,
            radius: Look.ControlRadius,
            fill: StageFill(theme),
            border: (1, theme.Border)))
        {
            string action = _profileLoading ? "Finish loading" : "Load again";
            ui.Button(ProfileLoadCommand, action, key: 1, alignSelf: Align.Start);
            using (ui.Column(
                key: 2,
                label: "Profile",
                busy: _profileLoading,
                fillWidth: true,
                maxWidth: 460,
                gap: 14))
            {
                if (_profileLoading)
                {
                    ProfileSkeleton(ui);
                }
                else
                {
                    Profile(ui, theme);
                }
            }
        }
    }

    // The profile's shape: an avatar, a name and a role, a cover and three lines of text.
    private static void ProfileSkeleton(Ui<Command> ui)
    {
        using (ui.Row(key: 1, gap: 12, alignItems: Align.Center))
        {
            ui.Skeleton(key: 1, size: ProfileAvatar, radius: ProfileAvatar / 2);
            using (ui.Column(key: 2, gap: 8))
            {
                ui.Skeleton(key: 1, width: 150, shrink: true);
                ui.Skeleton(key: 2, width: 100, height: 10, shrink: true);
            }
        }

        ui.Skeleton(key: 2, fillWidth: true, height: ProfileCover, radius: 10);
        using (ui.Column(key: 3, fillWidth: true, gap: 8))
        {
            ui.Skeleton(key: 1, fillWidth: true, height: 12);
            ui.Skeleton(key: 2, fillWidth: true, height: 12);
            ui.Skeleton(key: 3, width: 220, height: 12, shrink: true);
        }
    }

    private static void Profile(Ui<Command> ui, Theme theme)
    {
        Transition appear = Transition.Fade();
        using (ui.Row(key: 11, gap: 12, alignItems: Align.Center, transition: appear))
        {
            using (ui.Column(
                key: 1,
                role: Role.Decoration,
                size: ProfileAvatar,
                center: true,
                radius: ProfileAvatar / 2,
                fill: theme.AccentFill))
            {
                ui.Text("MO", key: 1, bold: true, textColor: theme.OnAccent);
            }

            using (ui.Column(key: 2, gap: 2))
            {
                ui.Text("Mara Okafor", key: 1, bold: true);
                ui.Text("Design lead at Maple & Oak", key: 2, fontSize: Look.Small, textColor: theme.MutedText);
            }
        }

        using (ui.Column(
            key: 12,
            fillWidth: true,
            height: ProfileCover,
            justify: Justify.End,
            padding: 14,
            radius: 10,
            gradient: GradientFill.Linear(theme.AccentFill, theme.Accent, 135),
            transition: appear))
        {
            ui.Text("The spring catalogue", key: 1, bold: true, textColor: theme.OnAccent);
        }

        ui.Text(
            "Forty new pieces in oak and ash, each made to order in the workshop. The catalogue is out on Monday; " +
            "the first twenty orders come with a hand-finished stool.",
            key: 13,
            wrap: true,
            lineHeight: 1.4f,
            transition: appear);
    }

    private const float ProfileAvatar = 44;
    private const float ProfileCover = 120;

    // Loading again shows the skeletons until the pretend fetch comes back; finishing shows the profile at once.
    [Command]
    private void ProfileLoad()
    {
        _profileLoads++;
        _profileLoading = !_profileLoading;
        if (!_profileLoading)
        {
            return;
        }

        int load = _profileLoads;
        gallery.Run(
            async () =>
            {
                await System.Threading.Tasks.Task.Delay(ProfileDelay).ConfigureAwait(false);
                return load;
            },
            ProfileLoadedCommand,
            error => ProfileLoadedCommand(load));
    }

    [Command]
    private void ProfileLoaded(int load)
    {
        if (load == _profileLoads)
        {
            _profileLoading = false;
        }
    }

    /// <summary>How long the pretend profile takes to load, in ms.</summary>
    public int ProfileDelay { get; set; } = 2500;

    private void FileDialogCard(Ui<Command> ui, int key)
    {
        Theme theme = ui.Theme;
        using (Card(ui, key, "File dialogs",
            "The desktop's own dialogs for opening files, saving one and picking a folder. The app carries on " +
            "while one is open; the answer comes as a message."))
        {
            using (ui.Row(key: 1, gap: 8, wrapItems: true))
            {
                ui.Button(PickFileCommand(FileDialogKind.Open), "Open images", key: 1);
                ui.Button(PickFileCommand(FileDialogKind.Save), "Save as", key: 2);
                ui.Button(PickFileCommand(FileDialogKind.Folder), "Pick a folder", key: 3);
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
                ui.Button(TogglePaletteCommand, paletteOpen ? "Close the palette" : "Open a palette", key: 1);
                ui.Button(OpenExportCommand, "Export...", ButtonKind.Primary, key: 2, disabled: exportOpen);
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

    // The soonest of the page's timers: the upload's next step, the sync's end and a banner's action.
    internal double NextTick() => Math.Min(Math.Min(_uploadNext, _syncEnd), _bannerDue);

    internal void Tick(double now)
    {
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
            {
                _update = 2;
            }

            if (_retry == 1)
            {
                _retry = 2;
            }
        }
    }

    // ---- The document's dialogs ----

    [Command]
    private void ShowDialog(int dialog)
    {
        _dialog = dialog;
        if (_dialog == RenameDialog)
        {
            _rename.SetText(_docName);
            _rename.SelectAll();
        }
    }

    [Command]
    private void CancelDialog()
    {
        _dialogStatus = _dialog switch
        {
            AboutDialog => "Read the About box.",
            RenameDialog => "Kept the old name.",
            _ => "Cancelled. Nothing changed.",
        };
        _dialog = NoDialog;
    }

    [Command]
    private void SaveName()
    {
        ReadOnlySpan<char> name = _rename.Text.Trim();
        if (name.Length == 0)
        {
            return;
        }

        if (!name.SequenceEqual(_docName))
        {
            _docName = name.ToString();
            _docEdited = true;
        }

        _dialogStatus = "Renamed it.";
        _dialog = NoDialog;
    }

    [Command]
    private void DeleteDocument()
    {
        _docGone = true;
        _dialogStatus = "Deleted it.";
        _dialog = NoDialog;
    }

    [Command]
    private void DiscardChanges()
    {
        _docEdited = false;
        _dialogStatus = "Discarded the changes.";
        _dialog = NoDialog;
    }

    [Command]
    private void RestoreDocument()
    {
        _docGone = false;
        _docName = "Trip to the coast";
        _docEdited = true;
        _dialogStatus = "";
    }

    // ---- Banners ----

    [Command]
    private void CloseBanner(int banner) => _bannerShut[banner] = true;

    // Restart and Retry pretend to take a moment; Free up space closes its banner.
    [Command]
    private void BannerAction(UiContext ui, int banner)
    {
        const double BannerWait = 1.6; // seconds a banner's action pretends to take
        if (banner == 0)
        {
            _update = 1;
            _bannerDue = ui.Now + BannerWait;
        }
        else if (banner == 2)
        {
            _retry = 1;
            _bannerDue = ui.Now + BannerWait;
        }
        else
        {
            _bannerShut[1] = true;
        }
    }

    [Command]
    private void ResetBanners()
    {
        Array.Clear(_bannerShut);
        _update = 0;
        _retry = 0;
        _bannerDue = double.PositiveInfinity;
    }

    // ---- Toasts ----

    [Command]
    private void SaveToast() => toasts.Show("Saved.", NoticeKind.Success, timeout: 3);

    [Command]
    private void ArchiveToast()
    {
        _archived++;
        _undoId = toasts.Show("Conversation archived.", NoticeKind.Info, "Undo");
    }

    [Command]
    private void OfflineToast() =>
        toasts.Show("Couldn't send: you're offline. It stays until you close it.", NoticeKind.Error);

    [Command]
    private void BurstToasts()
    {
        for (int i = 0; i < 5; i++)
        {
            toasts.Show(BurstTexts[_toastCount % BurstTexts.Length], NoticeKind.Info, timeout: 4);
            _toastCount++;
        }
    }

    // A toast in the gallery's stack was closed, timed out or had its action pressed.
    internal void ToastChanged()
    {
        bool undo = toasts.Event == ToastEvent.Action && toasts.Target == _undoId;
        if (undo)
        {
            _archived--;
        }

        _toastLog = toasts.Event switch
        {
            ToastEvent.Action when undo => "Undo pressed: the conversation is back.",
            ToastEvent.Action => "An action was pressed.",
            ToastEvent.Closed => "A toast was closed.",
            ToastEvent.TimedOut => "A toast timed out.",
            _ => _toastLog,
        };
    }

    // ---- Progress ----

    [Command]
    private void RunUpload(UiContext ui)
    {
        _uploading = !_uploading;
        _uploadNext = _uploading ? ui.Now + UploadTick : double.PositiveInfinity;
    }

    [Command]
    private void ResetUpload()
    {
        _upload = 0;
        _uploadStep = 0;
        _uploading = false;
        _uploadNext = double.PositiveInfinity;
    }

    [Command]
    private void RunSync(UiContext ui)
    {
        _syncing = !_syncing;
        _syncEnd = _syncing ? ui.Now + 2.5 : double.PositiveInfinity;
        if (!_syncing)
        {
            _syncStatus = "Stopped. Nothing new.";
        }
    }

    // ---- File dialogs and windows ----

    [Command]
    private void PickFile(UiContext ui, FileDialogKind kind)
    {
        _pickKind = kind;
        gallery.ShowFileDialog(ui, MakeFileDialog(_pickKind), FilePickedCommand);
    }

    [Command]
    private void FilePicked()
    {
        FileDialogResult answer = gallery.FileDialogAnswer;
        _picked = answer.Paths;
        _pickTitle = PickTitle(answer);
    }

    [Command]
    private void TogglePalette(UiContext ui)
    {
        if (_palette is { IsOpen: true })
        {
            _palette.Close();
        }
        else
        {
            var options = new WindowOptions { Title = "Palette", Width = 300, Height = 360, Resizable = false };
            _palette = ui.OpenWindow(new PaletteApp(gallery, this) { Theme = gallery.Theme }, options);
        }
    }

    [Command]
    private void OpenExport(UiContext ui)
    {
        var options = new WindowOptions
        {
            Title = "Export",
            Width = 420,
            Height = 330,
            Resizable = false,
            Modal = true,
        };
        _export = ui.OpenWindow(new ExportApp(gallery, this) { Theme = gallery.Theme }, options);
    }

    // The export window's answer.
    [Command]
    internal void Exported(int format)
    {
        _exportStatus = format switch
        {
            0 => "Exported as PDF.",
            1 => "Exported as HTML.",
            _ => "Exported as plain text.",
        };
    }

    // A window closed: the buttons read it as they render.
    [Command]
    internal void WindowClosed()
    {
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
        {
            return "The dialog couldn't open: " + answer.Error;
        }

        if (answer.Cancelled)
        {
            return "Cancelled.";
        }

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

    // Keeps the other windows in the gallery's look when its mode or accent changes.
    internal void ThemeWindows(Theme theme)
    {
        if (_palette is { IsOpen: true, App: PaletteApp palette })
        {
            palette.Theme = theme;
        }

        if (_export is { IsOpen: true, App: ExportApp export })
        {
            export.Theme = theme;
        }
    }
}

public readonly record struct WinMsg(int Act, int Id = 0);

// A small window of accents: picking one changes the gallery's.
internal sealed class PaletteApp(GalleryApp gallery, DialogsPage page) : UiApp<WinMsg>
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
        gallery.Post(gallery.PickAccentCommand(msg.Id));
    }

    public override void OnClosed(UiContext ui) => gallery.Post(page.WindowClosedCommand);
}

// A modal export window: the gallery takes no input until it closes.
internal sealed class ExportApp(GalleryApp gallery, DialogsPage page) : UiApp<WinMsg>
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
            {
                ui.Radio(_format == i, new WinMsg(PickFormat, i), Formats[i], key: i + 1);
            }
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
                gallery.Post(page.ExportedCommand(_format));
                ui.CloseWindow();
                break;
        }
    }

    public override void OnClosed(UiContext ui) => gallery.Post(page.WindowClosedCommand);
}
