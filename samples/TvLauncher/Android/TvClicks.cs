using System.Collections.Concurrent;
using CushtyUI.Platform.Android;

/// <summary>
/// Plays clicks on a thread of its own, so none holds up a frame: the TV's through Android's AudioManager, which keeps
/// to the TV's own sound setting, and ours through a SoundPool, which holds them ready to play.
/// </summary>
internal static class TvClicks
{
    private const int KeyClick = 0, FocusMove = 1; // AudioManager's FX_KEY_CLICK and FX_FOCUS_NAVIGATION_UP
    private const int UsageSonification = 13, ContentSonification = 4; // AudioAttributes
    private const int MostWaiting = 2;
    private const int LoadTries = 30, LoadWait = 10; // a click just loaded is ready within this many milliseconds

    private static readonly BlockingCollection<(ClickSound Sound, ClickKind Kind)> Waiting = [];
    private static bool s_started;

    public static void Play(string folder, ClickSound sound, ClickKind kind)
    {
        if (!s_started)
        {
            s_started = true;
            _ = Java.Run(() => PlayAll(folder));
        }

        if (Waiting.Count < MostWaiting)
        {
            Waiting.Add((sound, kind));
        }
    }

    // The thread's whole life: what's got here outside the inner scope stays as long as it does.
    private static bool PlayAll(string folder)
    {
        nint audio = Java.Call(
            Jni.Activity, "getSystemService", "(Ljava/lang/String;)Ljava/lang/Object;", Jni.JavaString("audio"));
        nint pool = 0;
        var loaded = new Dictionary<(ClickSound, ClickKind), int>();
        foreach ((ClickSound sound, ClickKind kind) in Waiting.GetConsumingEnumerable())
        {
            if (sound == ClickSound.Tv)
            {
                Java.CallVoid(audio, "playSoundEffect", "(I)V", kind == ClickKind.Move ? FocusMove : KeyClick);
                continue;
            }

            if (pool == 0)
            {
                pool = MakePool();
            }

            if (!loaded.ContainsKey((sound, kind)))
            {
                Load(pool, folder, sound, loaded);
            }

            PlayLoaded(pool, loaded[(sound, kind)]);
        }

        return true;
    }

    private static nint MakePool()
    {
        nint attributes = Jni.New(Jni.Class("android/media/AudioAttributes$Builder"), "()V");
        Java.Call(attributes, "setUsage", "(I)Landroid/media/AudioAttributes$Builder;", UsageSonification);
        Java.Call(attributes, "setContentType", "(I)Landroid/media/AudioAttributes$Builder;", ContentSonification);
        nint builder = Jni.New(Jni.Class("android/media/SoundPool$Builder"), "()V");
        Java.Call(builder, "setMaxStreams", "(I)Landroid/media/SoundPool$Builder;", 3);
        Java.Call(
            builder, "setAudioAttributes", "(Landroid/media/AudioAttributes;)Landroid/media/SoundPool$Builder;",
            Java.Call(attributes, "build", "()Landroid/media/AudioAttributes;"));
        return Java.Call(builder, "build", "()Landroid/media/SoundPool;");
    }

    // A SoundPool reads files, so each of a style's clicks becomes one first.
    private static void Load(
        nint pool, string folder, ClickSound sound, Dictionary<(ClickSound, ClickKind), int> loaded)
    {
        foreach (ClickKind kind in Enum.GetValues<ClickKind>())
        {
            using (Java.Scope())
            {
                string path = Path.Combine(folder, $"click-{sound}-{kind}.wav");
                File.WriteAllBytes(path, Clicks.Wave(sound, kind));
                loaded[(sound, kind)] = Java.CallInt(
                    pool, "load", "(Ljava/lang/String;I)I", Jni.JavaString(path), 1);
            }
        }
    }

    // It plays nothing, and says so, until the sound has been read.
    private static void PlayLoaded(nint pool, int sound)
    {
        long full = BitConverter.SingleToInt32Bits(1);
        for (int i = 0; i < LoadTries; i++)
        {
            if (Java.CallInt(pool, "play", "(IFFIIF)I", sound, full, full, 0, 0, full) != 0)
            {
                return;
            }

            Thread.Sleep(LoadWait);
        }
    }
}
