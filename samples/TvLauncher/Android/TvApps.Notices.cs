using CushtyUI.Platform.Android;

/// <summary>
/// The TV's notifications, from the launcher's own service (Android/java), the only one Android lets read them.
/// </summary>
internal sealed partial class TvApps
{
    private const string NoticesService = "dev.cushtyui.launcher.Notifications";
    private const int NoticeTexts = 7; // what the service says of each
    private const int NoticeIconSize = 96;

    private readonly Dictionary<string, ImageSource?> _noticeIcons = []; // by package

    public override Task<bool> OpenNotice(string key) => Java.Run(() => Java.CallBool(
        Service(), "open", "(Ljava/lang/String;Landroid/os/Bundle;)Z", Jni.JavaString(key), FadesIn()));

    public override void ClearNotices(IReadOnlyList<string> keys) => _ = Java.Run(() =>
    {
        nint service = Service();
        foreach (string key in keys)
        {
            using (Java.Scope())
            {
                Java.CallVoid(service, "cancelNotification", "(Ljava/lang/String;)V", Jni.JavaString(key));
            }
        }

        return true;
    });

    // The service Android runs, in this same process; 0 while it's off. Its class is one of the app's own, which only
    // the app's loader finds from here.
    private static nint Service()
    {
        nint loader = Java.Call(Jni.Activity, "getClassLoader", "()Ljava/lang/ClassLoader;");
        nint type = Java.Call(
            loader, "loadClass", "(Ljava/lang/String;)Ljava/lang/Class;", Jni.JavaString(NoticesService));
        nint running = type == 0 ? 0 : Jni.Method(
            type, "running", "()Ldev/cushtyui/launcher/Notifications;", isStatic: true);
        return running == 0 ? 0 : Jni.CallStatic(type, running);
    }

    // Null while it's turned off; none for the moment Android takes to start it.
    private List<Notice>? ReadNotices()
    {
        if (!IsTurnedOn("enabled_notification_listeners"))
        {
            return null;
        }

        var notices = new List<Notice>();
        nint service = Service();
        nint read = service == 0 ? 0 : Java.Call(service, "read", "()Ljava/util/List;");
        int count = read == 0 ? 0 : Java.CallInt(read, "size", "()I");
        for (int first = 0; first + NoticeTexts <= count; first += NoticeTexts)
        {
            using (Java.Scope())
            {
                string app = Notice.Tidy(NoticeText(read, first + 2));
                string title = Notice.Tidy(NoticeText(read, first + 3));
                string marks = NoticeText(read, first + 6);
                string key = NoticeText(read, first);
                _ = long.TryParse(NoticeText(read, first + 5), out long posted);
                notices.Add(new Notice(
                    key, app, title.Length > 0 ? title : app, Notice.Tidy(NoticeText(read, first + 4)),
                    DateTimeOffset.FromUnixTimeMilliseconds(posted))
                {
                    Icon = NoticeIcon(service, key, NoticeText(read, first + 1)),
                    Opens = marks.Contains('o'),
                    Updates = marks.Contains('u'),
                });
            }
        }

        return notices;
    }

    private static string NoticeText(nint list, int index) =>
        Java.TextOf(Java.Call(list, "get", "(I)Ljava/lang/Object;", index));

    private ImageSource? NoticeIcon(nint service, string key, string package)
    {
        if (!_noticeIcons.TryGetValue(package, out ImageSource? icon))
        {
            nint drawable = Java.Call(
                service, "icon", "(Ljava/lang/String;)Landroid/graphics/drawable/Drawable;", Jni.JavaString(key));
            icon = drawable == 0 ? null : Draw(drawable, NoticeIconSize, NoticeIconSize, isBanner: false).Picture;
            _noticeIcons.Add(package, icon);
        }

        return icon;
    }
}
