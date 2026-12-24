using System.Runtime.InteropServices;
using CushtyUI.Platform.Android;

/// <summary>
/// The apps on this TV, asked of Android's PackageManager through JNI: those its own home screen lists
/// (LEANBACK_LAUNCHER). An app's id is the activity that opens it, <c>package/class</c>.
/// </summary>
internal sealed partial class TvApps(string filesFolder, nint nativeActivity) : AppSource
{
    private const string LeanbackLauncher = "android.intent.category.LEANBACK_LAUNCHER";
    private const int NewTask = 0x10000000, ResetTask = 0x00200000;
    private const int BannerWidth = 320, BannerHeight = 180, MostWidth = 480;
    private const int IconSize = 144;
    private const int WifiTransport = 1, EthernetTransport = 3, VpnTransport = 4; // NetworkCapabilities
    private const int IsValidated = 16;                         // it has reached the internet
    private const uint FlagKeepScreenOn = 0x80; // WindowManager.LayoutParams

    // What each place takes a search as, with the package that answers it.
    private static readonly (string Place, string Package, string Address)[] Searches =
    [
        ("Play Store", "com.android.vending", "market://search?c=apps&q="),
        ("YouTube", "com.google.android.youtube.tv", "https://www.youtube.com/results?search_query="),
    ];

    private const string HomeButton = "dev.cushtyui.launcher.HomeButton"; // the service, in Android/java

    private int _sequence = -1; // Android's count of package changes, as last read

    public override string Folder => filesFolder;

    public override Task<List<ShelfApp>> List() => Java.Run(ReadList);

    public override Task<Artwork> ReadArtwork(string id) => Java.Run(() => ReadPicture(id));

    public override IReadOnlyList<string> SearchPlaces { get; } = [.. Searches.Select(search => search.Place)];

    public override Task<bool> Open(string id) => Java.Run(() => StartActivity(id));

    public override Task<TvNews> Look() => Java.Run(
        () => new TvNews(ReadChanged(), ReadInstalls(), ReadNetwork(), ReadHomeButton(), ReadNotices()));

    public override Task<bool> SearchIn(string place, string text) => Java.Run(() => StartSearch(place, text));

    // Asked of Android, which shows it over the app in front: Google's search turns away an app that starts it.
    public override Task<bool> OpenAssistant() =>
        Java.Run(() => Java.CallBool(Jni.Activity, "showAssist", "(Landroid/os/Bundle;)Z", 0));

    public override Task<bool> OpenSystemSettings() =>
        Java.Run(() => Start(IntentFor("android.settings.SETTINGS")));

    public override Task<bool> ReturnHomeButton() => Java.Run(StopHomeButton);

    public override void KeepScreenOn(bool on) =>
        ANativeActivity_setWindowFlags(nativeActivity, on ? FlagKeepScreenOn : 0, on ? 0 : FlagKeepScreenOn);

    public override void Play(ClickSound sound, ClickKind kind) => TvClicks.Play(filesFolder, sound, kind);

    private static nint PackageManager() =>
        Java.Call(Jni.Activity, "getPackageManager", "()Landroid/content/pm/PackageManager;");

    // Whether the launcher's service is among those turned on in the TV's settings.
    private static bool ReadHomeButton() => IsTurnedOn("enabled_accessibility_services");

    private static bool IsTurnedOn(string setting)
    {
        nint resolver = Java.Call(Jni.Activity, "getContentResolver", "()Landroid/content/ContentResolver;");
        nint settings = Jni.Class("android/provider/Settings$Secure");
        nint read = Jni.Method(
            settings, "getString", "(Landroid/content/ContentResolver;Ljava/lang/String;)Ljava/lang/String;",
            isStatic: true);
        string? services = Java.Text(Jni.CallStatic(
            settings, read, resolver, Jni.JavaString(setting)));
        return services != null && services.Contains("dev.cushtyui.launcher/", StringComparison.Ordinal);
    }

    // The service turns itself off: an app can't change what's turned on in the TV's settings.
    private static bool StopHomeButton()
    {
        nint intent = IntentFor("dev.cushtyui.launcher.TURN_OFF");
        Java.Call(
            intent, "setClassName", "(Landroid/content/Context;Ljava/lang/String;)Landroid/content/Intent;",
            Jni.Activity, Jni.JavaString(HomeButton));
        return Java.Call(
            Jni.Activity, "startService", "(Landroid/content/Intent;)Landroid/content/ComponentName;", intent) != 0;
    }

    // The packages added, updated or removed since the last time; none the first time, when all are read anyway.
    private List<string> ReadChanged()
    {
        var packages = new List<string>();
        bool isFirst = _sequence < 0;
        nint changes = Java.Call(
            PackageManager(), "getChangedPackages", "(I)Landroid/content/pm/ChangedPackages;", Math.Max(0, _sequence));
        if (changes == 0)
        {
            _sequence = Math.Max(0, _sequence);
            return packages;
        }

        _sequence = Java.CallInt(changes, "getSequenceNumber", "()I");
        nint names = Java.Call(changes, "getPackageNames", "()Ljava/util/List;");
        int count = isFirst ? 0 : Java.CallInt(names, "size", "()I");
        for (int index = 0; index < count; index++)
        {
            using (Java.Scope())
            {
                packages.Add(Java.TextOf(Java.Call(names, "get", "(I)Ljava/lang/Object;", index)));
            }
        }

        return packages;
    }

    // Every install under way that says what it installs, whoever began it. One waiting its turn has no progress yet.
    private static List<AppInstall> ReadInstalls()
    {
        var installs = new List<AppInstall>();
        nint installer = Java.Call(
            PackageManager(), "getPackageInstaller", "()Landroid/content/pm/PackageInstaller;");
        nint sessions = Java.Call(installer, "getAllSessions", "()Ljava/util/List;");
        int count = sessions == 0 ? 0 : Java.CallInt(sessions, "size", "()I");
        for (int index = 0; index < count; index++)
        {
            using (Java.Scope())
            {
                nint session = Java.Call(sessions, "get", "(I)Ljava/lang/Object;", index);
                string? package = Java.Text(Java.Call(session, "getAppPackageName", "()Ljava/lang/String;"));
                float progress = Java.CallFloat(session, "getProgress", "()F");
                if (package == null || progress <= 0 || installs.Exists(install => install.Package == package))
                {
                    continue;
                }

                nint label = Java.Call(session, "getAppLabel", "()Ljava/lang/CharSequence;");
                string name = label == 0 ? "" : Java.TextOf(label);
                installs.Add(new AppInstall(package, name.Length > 0 ? name : "New app", Math.Min(1, progress)));
            }
        }

        return installs;
    }

    // The network in use now. A VPN says what it runs over as well as that it's one.
    private static NetworkStatus ReadNetwork()
    {
        nint manager = Java.Call(
            Jni.Activity, "getSystemService", "(Ljava/lang/String;)Ljava/lang/Object;",
            Jni.JavaString("connectivity"));
        nint network = Java.Call(manager, "getActiveNetwork", "()Landroid/net/Network;");
        nint abilities = network == 0 ? 0 : Java.Call(
            manager, "getNetworkCapabilities", "(Landroid/net/Network;)Landroid/net/NetworkCapabilities;", network);
        if (abilities == 0)
        {
            return new NetworkStatus(NetworkLink.None, false);
        }

        NetworkLink link = NetworkLink.Other;
        if (Java.CallBool(abilities, "hasTransport", "(I)Z", EthernetTransport))
        {
            link = NetworkLink.Lan;
        }
        else if (Java.CallBool(abilities, "hasTransport", "(I)Z", WifiTransport))
        {
            link = NetworkLink.Wifi;
        }

        return new NetworkStatus(
            link, Java.CallBool(abilities, "hasCapability", "(I)Z", IsValidated),
            Java.CallBool(abilities, "hasTransport", "(I)Z", VpnTransport));
    }

    private static bool StartSearch(string place, string text)
    {
        (_, string package, string address) = Array.Find(Searches, search => search.Place == place);
        nint uris = Jni.Class("android/net/Uri");
        nint parse = Jni.Method(uris, "parse", "(Ljava/lang/String;)Landroid/net/Uri;", isStatic: true);
        nint uri = Jni.CallStatic(uris, parse, Jni.JavaString(address + Uri.EscapeDataString(text)));
        nint intent = Jni.New(
            Jni.Class("android/content/Intent"), "(Ljava/lang/String;Landroid/net/Uri;)V",
            Jni.JavaString("android.intent.action.VIEW"), uri);
        Java.Call(intent, "setPackage", "(Ljava/lang/String;)Landroid/content/Intent;", Jni.JavaString(package));
        return Start(intent);
    }

    private static List<ShelfApp> ReadList()
    {
        var apps = new List<ShelfApp>();
        nint manager = PackageManager();
        nint found = Java.Call(
            manager, "queryIntentActivities", "(Landroid/content/Intent;I)Ljava/util/List;", LauncherIntent(), 0);
        int count = Java.CallInt(found, "size", "()I");
        string own = Java.Text(Java.Call(Jni.Activity, "getPackageName", "()Ljava/lang/String;")) ?? "";
        for (int index = 0; index < count; index++)
        {
            using (Java.Scope())
            {
                nint activity = Java.Field(
                    Java.Call(found, "get", "(I)Ljava/lang/Object;", index),
                    "activityInfo", "Landroid/content/pm/ActivityInfo;");
                string? package = Java.Text(Java.Field(activity, "packageName", "Ljava/lang/String;"));
                string? type = Java.Text(Java.Field(activity, "name", "Ljava/lang/String;"));
                if (package == null || type == null || package == own)
                {
                    continue;
                }

                string name = Java.TextOf(Java.Call(
                    activity, "loadLabel", "(Landroid/content/pm/PackageManager;)Ljava/lang/CharSequence;", manager));
                apps.Add(new ShelfApp($"{package}/{type}", name.Length > 0 ? name : package, KindOf(activity)));
            }
        }

        return apps;
    }

    // The category the app gives itself ("Movies & Video"), in the TV's language; most give none.
    private static string KindOf(nint activity)
    {
        nint application = Java.Field(activity, "applicationInfo", "Landroid/content/pm/ApplicationInfo;");
        int category = Java.IntField(application, "category");
        nint type = Jni.Class("android/content/pm/ApplicationInfo");
        nint title = Jni.Method(
            type, "getCategoryTitle", "(Landroid/content/Context;I)Ljava/lang/CharSequence;", isStatic: true);
        return category < 0 ? "" : Java.TextOf(Jni.CallStatic(type, title, Jni.Activity, category));
    }

    private static nint IntentFor(string action) =>
        Jni.New(Jni.Class("android/content/Intent"), "(Ljava/lang/String;)V", Jni.JavaString(action));

    private static nint LauncherIntent()
    {
        nint intent = IntentFor("android.intent.action.MAIN");
        Java.Call(
            intent, "addCategory", "(Ljava/lang/String;)Landroid/content/Intent;", Jni.JavaString(LeanbackLauncher));
        return intent;
    }

    // As the TV's own home screen does: the app in a task of its own, or brought back as it was left.
    private static bool StartActivity(string id)
    {
        (string package, string type) = Split(id);
        nint intent = LauncherIntent();
        Java.Call(
            intent, "setClassName", "(Ljava/lang/String;Ljava/lang/String;)Landroid/content/Intent;",
            Jni.JavaString(package), Jni.JavaString(type));
        return Start(intent);
    }

    // One of the animations in res/anim, by name.
    private static int Animation(string name)
    {
        nint resources = Java.Call(Jni.Activity, "getResources", "()Landroid/content/res/Resources;");
        nint package = Java.Call(Jni.Activity, "getPackageName", "()Ljava/lang/String;");
        return Java.CallInt(
            resources, "getIdentifier", "(Ljava/lang/String;Ljava/lang/String;Ljava/lang/String;)I",
            Jni.JavaString(name), Jni.JavaString("anim"), package);
    }

    // What opens fades in over the launcher, which holds still: Android's own way goes dark between the two.
    private static bool Start(nint intent)
    {
        Java.Call(intent, "addFlags", "(I)Landroid/content/Intent;", NewTask | ResetTask);
        return Java.CallVoid(
            Jni.Activity, "startActivity", "(Landroid/content/Intent;Landroid/os/Bundle;)V", intent, FadesIn());
    }

    private static nint FadesIn()
    {
        nint type = Jni.Class("android/app/ActivityOptions");
        nint make = Jni.Method(
            type, "makeCustomAnimation", "(Landroid/content/Context;II)Landroid/app/ActivityOptions;", isStatic: true);
        nint options = Jni.CallStatic(type, make, Jni.Activity, Animation("arrive"), Animation("hold"));
        return Java.Call(options, "toBundle", "()Landroid/os/Bundle;");
    }

    private static (string Package, string Type) Split(string id)
    {
        int slash = id.IndexOf('/');
        return (id[..slash], id[(slash + 1)..]);
    }

    private static Artwork ReadPicture(string id)
    {
        (string package, string type) = Split(id);
        nint manager = PackageManager();
        nint name = Jni.New(
            Jni.Class("android/content/ComponentName"), "(Ljava/lang/String;Ljava/lang/String;)V",
            Jni.JavaString(package), Jni.JavaString(type));
        nint activity = Java.Call(
            manager, "getActivityInfo",
            "(Landroid/content/ComponentName;I)Landroid/content/pm/ActivityInfo;", name, 0);
        const string Loads = "(Landroid/content/pm/PackageManager;)Landroid/graphics/drawable/Drawable;";
        nint banner = Java.Call(activity, "loadBanner", Loads, manager);
        if (banner != 0)
        {
            int width = Java.CallInt(banner, "getIntrinsicWidth", "()I");
            int height = Java.CallInt(banner, "getIntrinsicHeight", "()I");
            if (width <= 0 || height <= 0)
            {
                (width, height) = (BannerWidth, BannerHeight);
            }

            if (width > MostWidth)
            {
                (width, height) = (MostWidth, Math.Max(1, height * MostWidth / width));
            }

            return Draw(banner, width, height, isBanner: true);
        }

        nint icon = Java.Call(activity, "loadIcon", Loads, manager);
        return icon == 0 ? Artwork.None : Draw(icon, IconSize, IconSize, isBanner: false);
    }

    // Any drawable (a picture, a vector, an icon in layers) drawn into a bitmap, and that read.
    private static unsafe Artwork Draw(nint drawable, int width, int height, bool isBanner)
    {
        nint configs = Jni.Class("android/graphics/Bitmap$Config");
        nint named = Jni.Method(
            configs, "valueOf", "(Ljava/lang/String;)Landroid/graphics/Bitmap$Config;", isStatic: true);
        nint config = Jni.CallStatic(configs, named, Jni.JavaString("ARGB_8888"));
        nint bitmaps = Jni.Class("android/graphics/Bitmap");
        nint create = Jni.Method(
            bitmaps, "createBitmap", "(IILandroid/graphics/Bitmap$Config;)Landroid/graphics/Bitmap;", isStatic: true);
        nint bitmap = Jni.CallStatic(bitmaps, create, width, height, config);
        nint canvas = Jni.New(Jni.Class("android/graphics/Canvas"), "(Landroid/graphics/Bitmap;)V", bitmap);
        Java.CallVoid(drawable, "setBounds", "(IIII)V", 0, 0, width, height);
        Java.CallVoid(drawable, "draw", "(Landroid/graphics/Canvas;)V", canvas);
        if (bitmap == 0 || AndroidBitmap_getInfo(Jni.Env, bitmap, out BitmapInfo info) != 0
            || AndroidBitmap_lockPixels(Jni.Env, bitmap, out byte* locked) != 0)
        {
            return Artwork.None;
        }

        byte[] pixels = new byte[width * height * 4];
        for (int row = 0; row < height; row++)
        {
            new ReadOnlySpan<byte>(locked + (row * info.Stride), width * 4).CopyTo(pixels.AsSpan(row * width * 4));
        }

        _ = AndroidBitmap_unlockPixels(Jni.Env, bitmap);
        Java.CallVoid(bitmap, "recycle", "()V");
        Straighten(pixels);
        (ColorF color, ColorF second) = Palette.Of(width, height, pixels);
        if (isBanner)
        {
            Palette.Under(width, height, pixels, color, second);
        }

        return new Artwork(ImageSource.FromPixels(width, height, pixels), isBanner, color, second);
    }

    // Android's pixels are multiplied by their alpha; CushtyUI takes them as they are.
    private static void Straighten(Span<byte> pixels)
    {
        for (int at = 0; at < pixels.Length; at += 4)
        {
            int alpha = pixels[at + 3];
            if (alpha is 0 or 255)
            {
                continue;
            }

            for (int channel = at; channel < at + 3; channel++)
            {
                pixels[channel] = (byte)Math.Min(255, ((pixels[channel] * 255) + (alpha / 2)) / alpha);
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        public uint Width, Height, Stride;
        public int Format;
        public uint Flags;
    }

    [LibraryImport("libandroid.so")]
    private static partial void ANativeActivity_setWindowFlags(nint activity, uint added, uint removed);

    [LibraryImport("libjnigraphics.so")]
    private static partial int AndroidBitmap_getInfo(nint env, nint bitmap, out BitmapInfo info);

    [LibraryImport("libjnigraphics.so")]
    private static unsafe partial int AndroidBitmap_lockPixels(nint env, nint bitmap, out byte* pixels);

    [LibraryImport("libjnigraphics.so")]
    private static partial int AndroidBitmap_unlockPixels(nint env, nint bitmap);
}
