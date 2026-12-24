namespace CushtyUI.Platform.Android;

/// <summary>
/// The system's services a desktop has too, through the framework's own classes: the clipboard (ClipboardManager),
/// and a link opened in the app for it (an ACTION_VIEW intent).
/// </summary>
internal static class AndroidSystem
{
    private const string ClipLabel = "CushtyUI";
    private const string ViewAction = "android.intent.action.VIEW";

    /// <summary>Puts text, and HTML with it where there is some, on the system's clipboard.</summary>
    public static void SetClipboard(ReadOnlySpan<char> text, ReadOnlySpan<char> html)
    {
        if (!Jni.Push())
        {
            return;
        }

        try
        {
            nint manager = ClipboardManager();
            nint clipData = Jni.Class("android/content/ClipData");
            nint label = Jni.JavaString(ClipLabel);
            nint clip = html.IsEmpty
                ? Jni.CallStatic(clipData, Jni.Method(clipData, "newPlainText",
                    "(Ljava/lang/CharSequence;Ljava/lang/CharSequence;)Landroid/content/ClipData;", isStatic: true),
                    label, Jni.JavaString(text))
                : Jni.CallStatic(clipData, Jni.Method(clipData, "newHtmlText",
                    "(Ljava/lang/CharSequence;Ljava/lang/CharSequence;Ljava/lang/String;)Landroid/content/ClipData;",
                    isStatic: true), label, Jni.JavaString(text), Jni.JavaString(html));
            nint set = Jni.Method(Jni.ClassOf(manager), "setPrimaryClip", "(Landroid/content/ClipData;)V");
            if (clip != 0)
            {
                Jni.CallVoid(manager, set, clip);
            }
        }
        finally
        {
            Jni.Pop();
        }
    }

    /// <summary>Reads the clipboard's text into <paramref name="buffer"/>; its length, 0 when there is none.</summary>
    public static int GetClipboardText(ref char[] buffer) => ReadClip(ref buffer, html: false);

    /// <summary>Reads the clipboard's HTML into <paramref name="buffer"/>; its length, 0 when there is none.</summary>
    public static int GetClipboardHtml(ref char[] buffer) => ReadClip(ref buffer, html: true);

    private static int ReadClip(ref char[] buffer, bool html)
    {
        if (!Jni.Push())
        {
            return 0;
        }

        try
        {
            nint manager = ClipboardManager();
            nint clip = Jni.CallObject(manager,
                Jni.Method(Jni.ClassOf(manager), "getPrimaryClip", "()Landroid/content/ClipData;"));
            nint clipType = clip != 0 ? Jni.ClassOf(clip) : 0;
            if (Jni.CallInt(clip, Jni.Method(clipType, "getItemCount", "()I")) <= 0)
            {
                return 0;
            }

            nint item = Jni.CallObject(clip,
                Jni.Method(clipType, "getItemAt", "(I)Landroid/content/ClipData$Item;"), 0);
            nint itemType = item != 0 ? Jni.ClassOf(item) : 0;
            if (html)
            {
                return Jni.Read(Jni.CallObject(item, Jni.Method(itemType, "getHtmlText", "()Ljava/lang/String;")),
                    ref buffer);
            }

            // Text as the clip would paste it, whatever it holds: a URI or an intent as text.
            nint text = Jni.CallObject(item,
                Jni.Method(itemType, "coerceToText", "(Landroid/content/Context;)Ljava/lang/CharSequence;"),
                Jni.Activity);
            nint asString = Jni.CallObject(text,
                Jni.Method(Jni.Class("java/lang/Object"), "toString", "()Ljava/lang/String;"));
            return Jni.Read(asString, ref buffer);
        }
        finally
        {
            Jni.Pop();
        }
    }

    private static nint ClipboardManager()
    {
        nint activity = Jni.Activity;
        nint service = Jni.Method(Jni.ClassOf(activity), "getSystemService",
            "(Ljava/lang/String;)Ljava/lang/Object;");
        return Jni.CallObject(activity, service, Jni.JavaString("clipboard"));
    }

    /// <summary>
    /// Opens <paramref name="url"/> in the app the system has for it: false where none takes it. With
    /// <paramref name="start"/> false it only finds that app, and writes it to the log.
    /// </summary>
    public static bool OpenUrl(string url, bool start = true)
    {
        if (!Links.CanOpen(url) || !Jni.Push())
        {
            return false;
        }

        try
        {
            nint uriType = Jni.Class("android/net/Uri");
            nint uri = Jni.CallStatic(uriType,
                Jni.Method(uriType, "parse", "(Ljava/lang/String;)Landroid/net/Uri;", isStatic: true),
                Jni.JavaString(url));
            nint intent = Jni.New(Jni.Class("android/content/Intent"), "(Ljava/lang/String;Landroid/net/Uri;)V",
                Jni.JavaString(ViewAction), uri);
            nint activity = Jni.Activity;
            nint activityType = Jni.ClassOf(activity);
            nint packages = Jni.CallObject(activity,
                Jni.Method(activityType, "getPackageManager", "()Landroid/content/pm/PackageManager;"));
            nint component = Jni.CallObject(intent, Jni.Method(Jni.ClassOf(intent), "resolveActivity",
                "(Landroid/content/pm/PackageManager;)Landroid/content/ComponentName;"), packages);
            nint componentType = Jni.Class("android/content/ComponentName");
            string? opener = Jni.Read(Jni.CallObject(component,
                Jni.Method(componentType, "flattenToShortString", "()Ljava/lang/String;")));
            if (opener == null)
            {
                Console.Error.WriteLine($"[cushtyui] no app opens {url}");
                return false;
            }

            if (!start)
            {
                Console.Error.WriteLine($"[cushtyui] {url} would open in {opener}");
                return true;
            }

            return Jni.CallVoid(activity,
                Jni.Method(activityType, "startActivity", "(Landroid/content/Intent;)V"), intent);
        }
        finally
        {
            Jni.Pop();
        }
    }

    /// <summary>
    /// A link the activity was started to check (<c>am start ... --es cushtyui.check-link URL</c>): the app it would
    /// open in goes to the log, and nothing is opened. Null when it wasn't.
    /// </summary>
    public static string? LinkToCheck()
    {
        if (!Jni.Push())
        {
            return null;
        }

        try
        {
            nint activity = Jni.Activity;
            nint intent = Jni.CallObject(activity,
                Jni.Method(Jni.ClassOf(activity), "getIntent", "()Landroid/content/Intent;"));
            return Jni.Read(Jni.CallObject(intent, Jni.Method(Jni.ClassOf(intent), "getStringExtra",
                "(Ljava/lang/String;)Ljava/lang/String;"), Jni.JavaString("cushtyui.check-link")));
        }
        finally
        {
            Jni.Pop();
        }
    }
}
