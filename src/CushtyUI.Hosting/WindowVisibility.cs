using System.Diagnostics;
using CushtyUI.Platform;

namespace CushtyUI.Hosting;

/// <summary>
/// Puts the desktop host's windows on the screen and takes them off it, each with the windows it owns. A window leaves
/// in three steps, over a batch or two: its render loop stops drawing, the platform hides it, and what is as large as
/// the window is let go of. The other way round, its last frame would be seen to go before it did, and on Wayland a
/// frame that lands on a hidden window ends the app's connection.
/// </summary>
internal sealed class WindowVisibility(List<DesktopWindow> open)
{
    private readonly List<DesktopWindow> _open = open;

    /// <summary>
    /// Shows a window just made, unless it opens hidden, in the state it was asked to open in: maximised as it's
    /// shown, minimised or full screen asked for once it is.
    /// </summary>
    public void Open(DesktopWindow window)
    {
        if (window.Concealed || window.WasShown || WaitsForScreen(window))
        {
            return;
        }

        window.Window.Show();
        window.WasShown = true;
        WindowState state = window.Handle.Options.State;
        if (state is WindowState.Minimized or WindowState.FullScreen)
        {
            window.Window.SetState(state);
        }
    }

    /// <summary>What the app asked for, carried out between batches.</summary>
    public void Set(DesktopWindow window, bool visible)
    {
        if (visible)
        {
            Show(window);
        }
        else if (window.Handle.Can(WindowCapabilities.Hide))
        {
            window.HiddenWithOwner = window.WaitsForScreen = false;
            Hide(window);
        }
    }

    /// <summary>
    /// Takes the windows that have stopped drawing off the screen, after each batch, and moves those whose screen was
    /// unplugged to another, or keeps them till there is one.
    /// </summary>
    public void Follow()
    {
        FollowScreens();

        // Those it owns before it, which are the later ones: taken off the screen with it, macOS would leave them what
        // they are drawn into.
        for (int i = _open.Count - 1; i >= 0; i--)
        {
            DesktopWindow window = _open[i];
            if (!window.Leaving || !window.Render.HasStoppedDrawing || WaitsForOwned(window))
            {
                continue;
            }

            window.Leaving = false;
            window.Window.Hide();
            window.Render.ReleaseWindowSized();
            window.Window.WakePlain(); // the app hears in the next batch that it's hidden
        }
    }

    private void FollowScreens()
    {
        for (int i = 0; i < _open.Count; i++)
        {
            DesktopWindow window = _open[i];
            if (window.Window.WasTakenDown && !window.Concealed)
            {
                Hide(window);
                window.WaitsForScreen = true;
            }
            else if (window.WaitsForScreen && !window.Leaving && window.Window.HasScreen)
            {
                Show(window);
            }
        }
    }

    // Whether there's no screen to show it on yet, which FollowScreens then waits for.
    private static bool WaitsForScreen(DesktopWindow window)
    {
        if (window.Window.IsShown || window.Window.HasScreen)
        {
            return false;
        }

        window.Concealed = window.WaitsForScreen = true;
        window.Render.StopDrawing();
        return true;
    }

    private bool WaitsForOwned(DesktopWindow window)
    {
        foreach (DesktopWindow other in _open)
        {
            if (other.Leaving && IsOwnedBy(other, window))
            {
                return true;
            }
        }

        return false;
    }

    private void Hide(DesktopWindow window)
    {
        if (window.Concealed)
        {
            return;
        }

        window.Concealed = true;
        foreach (DesktopWindow owned in _open)
        {
            if (IsOwnedBy(owned, window) && !owned.Concealed)
            {
                owned.HiddenWithOwner = true;
                Hide(owned);
            }
        }

        window.Leaving = true;
        window.Render.StopDrawing();
    }

    private void Show(DesktopWindow window)
    {
        DesktopWindow? owner = _open.Find(other => IsOwnedBy(window, other));
        if (owner is { Concealed: true })
        {
            window.HiddenWithOwner = window.Concealed;
            return;
        }

        // One taken down leaves the screen first: what it was shown on is gone.
        if (window.Window.WasTakenDown || WaitsForScreen(window))
        {
            window.WaitsForScreen = true;
            return;
        }

        bool concealed = window.Concealed;
        (window.Concealed, window.HiddenWithOwner, window.WaitsForScreen) = (false, false, false);
        if (concealed)
        {
            PutBack(window, owner);
        }

        window.Window.Raise();
        foreach (DesktopWindow owned in _open)
        {
            if (owned.HiddenWithOwner && IsOwnedBy(owned, window))
            {
                Show(owned);
            }
        }
    }

    private void PutBack(DesktopWindow window, DesktopWindow? owner)
    {
        if (window.Leaving)
        {
            // Still on screen: it only has to go on drawing.
            window.Leaving = false;
            window.Render.ResumeDrawing();
            return;
        }

        if (window.Window.DrawsOnlyOnceShown)
        {
            window.DrawsAfterBatch = true;
        }
        else
        {
            window.Render.ResumeDrawing();
            WaitForFrame(window);
        }

        if (owner != null)
        {
            // The owner may have been made anew since (Wayland), or have let go of it (macOS).
            window.Window.SetParent(owner.Window, window.Handle.Options.Modal);
        }

        if (window.WasShown)
        {
            window.Window.Show();
        }
        else
        {
            Open(window);
        }
    }

    // Until the window has its page drawn, so that it isn't shown empty first; not for long, as it may have none coming
    // (the screen is locked, or it was minimised as it was hidden).
    private static void WaitForFrame(DesktopWindow window)
    {
        const int LongestWaitMs = 100;
        const int StepMs = 5;
        long start = Stopwatch.GetTimestamp();
        while (window.Render.PresentedPixelSize.Width == 0
            && window.Window.State != WindowState.Minimized
            && Stopwatch.GetElapsedTime(start).TotalMilliseconds < LongestWaitMs)
        {
            window.Render.WaitForSizeStep(StepMs);
        }
    }

    private static bool IsOwnedBy(DesktopWindow window, DesktopWindow owner) =>
        window.Handle.IsOwned && window.Handle.Parent == owner.Handle;
}
