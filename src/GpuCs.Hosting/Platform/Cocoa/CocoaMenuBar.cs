using GpuCs.Hosting;
using GpuCs.UI;

namespace GpuCs.Platform.Cocoa;

/// <summary>
/// The active window's menu bar (<c>MenuBar()</c>) in the Mac's menu bar, as a Mac app's follows its key window: its
/// titles between the app's menu and the Window menu, each menu read from the app as it opens, its items' shortcuts
/// shown the Mac's way ("⇧⌘S"), and an item chosen there done as a click on it in the window would. The titles are read
/// again only when the window's <see cref="ISemanticTree.MenuBarSignature"/> changes, so typing, scrolling and an idle
/// window allocate nothing here.
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("macos")]
internal sealed class CocoaMenuBar : ICocoaMenuHost
{
    private readonly ISemanticTree _tree;
    private readonly MenuHarvest _harvest;
    private readonly IReadOnlyList<DesktopWindow> _windows;
    private readonly Action _wake;
    private readonly Queue<Action> _queue = new();
    private long _version = long.MinValue;
    private long _signature;
    private AppWindow? _shown;

    private CocoaMenuBar(WindowSemantics semantics, IReadOnlyList<DesktopWindow> windows, Action wake)
    {
        _tree = semantics;
        _harvest = new MenuHarvest(semantics, semantics);
        (_windows, _wake) = (windows, wake);
    }

    /// <summary>The main window's menu bar, mirrored in the Mac's.</summary>
    internal static CocoaMenuBar Start(DesktopWindows windows, Action wake) =>
        new(windows.Semantics, windows.Open, wake);

    // The window whose menus are shown: the active one if it has a bar, as a document window's are; the main one's
    // while a window with none (a dialog, a palette) is active, or none is.
    private AppWindow? Showing
    {
        get
        {
            foreach (DesktopWindow open in _windows)
            {
                if (open.Handle.IsActive && open.Handle.App.SemanticTree?.MenuBarSignature is not (null or 0))
                {
                    return open.Handle;
                }
            }

            return _windows.Count > 0 ? _windows[0].Handle : null;
        }
    }

    // Its root in the combined tree; -1 before the tree was first described, where the first bar in it is taken.
    private int Root => _shown?.FrameId ?? -1;

    /// <summary>Runs what was chosen from a menu, on the app thread.</summary>
    public void Pump()
    {
        while (_queue.TryDequeue(out Action? action))
        {
            action();
        }
    }

    /// <summary>After a commit: the titles, read again when the tree has changed.</summary>
    public void AfterCommit()
    {
        long version = _tree.SemanticVersion;
        if (version == _version)
        {
            return;
        }

        _version = version;
        AppWindow? showing = Showing;
        long signature = showing?.App.SemanticTree?.MenuBarSignature ?? 0;
        if (ReferenceEquals(showing, _shown) && signature == _signature)
        {
            return;
        }

        (_shown, _signature) = (showing, signature);
        CocoaMenus.SetAppMenus(signature == 0 ? [] : _harvest.Titles(Root), this);
    }

    public IReadOnlyList<CocoaMenuItem> Items(IReadOnlyList<int> path)
    {
        List<HarvestedItem> items = _harvest.Items(Root, path);
        var shown = new CocoaMenuItem[items.Count];
        for (int index = 0; index < items.Count; index++)
        {
            HarvestedItem item = items[index];
            shown[index] = new CocoaMenuItem(item.Name, item.Shortcut, item.Enabled, item.Checked, item.HasMenu);
        }

        return shown;
    }

    public void Choose(IReadOnlyList<int> path, int item, string title)
    {
        int[] at = [.. path];
        _queue.Enqueue(() => _harvest.Choose(Root, at, item, title));
        _wake();
    }
}
