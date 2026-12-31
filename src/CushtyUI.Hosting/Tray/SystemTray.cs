using CushtyUI.Platform;
using CushtyUI.Platform.Cocoa;
using CushtyUI.Platform.Win32;

namespace CushtyUI.Hosting.Tray;

/// <summary>
/// The desktop's tray, made by an app's first <c>TrayIcon</c> or <c>HasTray</c>: the icons its windows describe, put
/// there once the frame that described them is done, so that a page changing one several times changes it once there.
/// All on the app's thread.
/// </summary>
internal abstract class SystemTray(Action wake) : IDisposable
{
    private readonly List<TrayEntry> _entries = [];
    private readonly Queue<Action> _chosen = new();

    /// <summary>This system's tray, which wakes the app's loop with <paramref name="wake"/>; null where none can be.
    /// </summary>
    public static SystemTray? Open(Action wake)
    {
        if (DesktopPlatform.UsesAndroid)
        {
            return null;
        }

        if (OperatingSystem.IsWindows())
        {
            return new WindowsTray(wake);
        }

        if (OperatingSystem.IsMacOS())
        {
            return DesktopPlatform.UsesCocoa ? new MacTray(wake) : null;
        }

        return OperatingSystem.IsLinux() ? new LinuxTray(wake) : null;
    }

    /// <summary>Whether the desktop shows such icons just now.</summary>
    public abstract bool HasTray { get; }

    /// <summary>Called on the app's thread when <see cref="HasTray"/> has changed.</summary>
    public Action? HasTrayChanged { get; set; }

    /// <summary>The icons described.</summary>
    protected IReadOnlyList<TrayEntry> Entries => _entries;

    /// <inheritdoc cref="IWindowSystem.ShowTray"/>
    public void Show(AppWindow window, int visualId, TrayLook look)
    {
        if (Find(window, visualId) is { } entry)
        {
            entry.Look = look;
            entry.Changed = true;
            return;
        }

        _entries.Add(new TrayEntry(window, visualId, Later) { Look = look });
    }

    /// <inheritdoc cref="IWindowSystem.HideTray"/>
    public void Hide(AppWindow window, int visualId)
    {
        if (Find(window, visualId) is { } entry)
        {
            Remove(entry);
        }
    }

    /// <summary>A window has closed: its icons go with it.</summary>
    public void Closed(AppWindow window)
    {
        for (int index = _entries.Count - 1; index >= 0; index--)
        {
            if (_entries[index].Window == window)
            {
                Remove(_entries[index]);
            }
        }
    }

    /// <summary>Does what was clicked and chosen in the tray since the last call.</summary>
    public virtual void Pump()
    {
        while (_chosen.TryDequeue(out Action? action))
        {
            action();
        }
    }

    /// <summary>After a commit: the icons that came or changed are put in the tray.</summary>
    public virtual void AfterCommit()
    {
        foreach (TrayEntry entry in _entries)
        {
            if (entry.Changed || (entry.IsLoading && !entry.PictureIsLoading))
            {
                entry.Changed = false;
                entry.IsLoading = entry.PictureIsLoading;
                Put(entry);
            }
        }
    }

    /// <summary>Puts an icon in the tray, or changes what is there for it.</summary>
    protected abstract void Put(TrayEntry entry);

    /// <summary>Every icon is put in the tray again: the tray or its colours changed.</summary>
    protected void PutAllAgain()
    {
        foreach (TrayEntry entry in _entries)
        {
            entry.Changed = true;
        }
    }

    public virtual void Dispose()
    {
        for (int index = _entries.Count - 1; index >= 0; index--)
        {
            Remove(_entries[index]);
        }
    }

    private void Later(Action action)
    {
        _chosen.Enqueue(action);
        wake();
    }

    private void Remove(TrayEntry entry)
    {
        entry.Shown?.Dispose();
        entry.Shown = null;
        _entries.Remove(entry);
    }

    private TrayEntry? Find(AppWindow window, int visualId)
    {
        foreach (TrayEntry entry in _entries)
        {
            if (entry.Window == window && entry.VisualId == visualId)
            {
                return entry;
            }
        }

        return null;
    }
}
