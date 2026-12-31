using System.Diagnostics;
using CushtyUI.Compositing;
using CushtyUI.Diagnostics;
using CushtyUI.Platform;

namespace CushtyUI;

/// <summary>
/// What each of a window's events means to its app, the same in every host: a window on the desktop, one drawn with no
/// window, a page in a browser. A host turns what its system says into a <see cref="PlatformEvent"/> and gives it here.
/// </summary>
internal static class WindowEvents
{
    /// <summary>
    /// After a batch of events: tells <paramref name="app"/> what changed about its window since it last heard (its
    /// state, size, screen, scale...), once, and has its views render again for it.
    /// </summary>
    internal static void TellChanges(AppBase app, UiContext ui)
    {
        if (ui.Window is { } window && window.Changes() is var changes && changes != WindowChanges.None)
        {
            app.HearWindowChanged(ui, changes);
        }
    }

    /// <summary>
    /// Has the window drawn with the desktop blurred behind it, or solid, as it now should be. No event of the
    /// system's says so where the app reduced transparency or its renderer went to software, so the app is told here
    /// and what it renders for it comes in the same frame.
    /// </summary>
    internal static void FollowBlur(AppBase app, UiContext ui)
    {
        if (ui.Window is not { BlurChanged: true } window)
        {
            return;
        }

        TellChanges(app, ui);
        app.OnEventsHandled(ui);
        window.FollowBlur();
    }

    /// <summary>Has <paramref name="app"/> handle one event of its window.</summary>
    internal static void Deliver(AppBase app, UiContext ui, in PlatformEvent platformEvent)
    {
        if (platformEvent.Kind is not (PlatformEventKind.None or PlatformEventKind.DisplayChanged
            or PlatformEventKind.Wake or PlatformEventKind.PresentationChanged))
        {
            ui.MarkActive();
        }

        switch (platformEvent.Kind)
        {
            case PlatformEventKind.None:
            case PlatformEventKind.DisplayChanged:
            case PlatformEventKind.Wake:
                return;
            case PlatformEventKind.Activated:
            case PlatformEventKind.Deactivated:
                FocusChanged(app, ui, in platformEvent);
                return;
            case PlatformEventKind.Quit:
                ui.Quit();
                return;
            case PlatformEventKind.CloseRequested:
                CloseRequested(app, ui, platformEvent.CloseReason);
                return;
            case PlatformEventKind.Resized:
                Resized(app, ui, in platformEvent);
                return;
            case PlatformEventKind.Hidden:
                ui.Send(CompositorCommand.WindowHidden(true, ui.Now)); // a spinner stops drawing frames
                return;
            case PlatformEventKind.Shown:
                ui.Send(CompositorCommand.WindowHidden(false, ui.Now));
                return;
            case PlatformEventKind.ScreenLocked:
                ui.Send(CompositorCommand.ScreenLocked(true, ui.Now));
                return;
            case PlatformEventKind.ScreenUnlocked:
                ui.Send(CompositorCommand.ScreenLocked(false, ui.Now));
                return;
            case PlatformEventKind.Reopened:
                if (ui.Window is { IsMain: true, IsVisible: false } main)
                {
                    main.Show();
                }

                return;
            case PlatformEventKind.OpenRequested:
                app.HearOpen(ui, in platformEvent);
                return;
            case PlatformEventKind.Exposed:
                Exposed(ui, in platformEvent);
                return;
            case PlatformEventKind.SystemThemeChanged:
                ui.SystemTheme = platformEvent.SystemTheme;
                app.OnEvent(ui, in platformEvent);
                return;
            case PlatformEventKind.PresentationChanged:
            case PlatformEventKind.WindowStateChanged:
            case PlatformEventKind.SystemPreferencesChanged:
                app.OnEvent(ui, in platformEvent); // not user input: no latency stamp
                return;
            default:
                Input(app, ui, in platformEvent);
                return;
        }
    }

    /// <summary>
    /// The window is <paramref name="pixelWidth"/> by <paramref name="pixelHeight"/>, its surface that and
    /// <paramref name="inset"/> round it.
    /// </summary>
    internal static void Resize(UiContext ui, int pixelWidth, int pixelHeight, float scale, int inset = 0)
    {
        ui.Scale = scale;
        ui.Width = pixelWidth / scale;
        ui.Height = pixelHeight / scale;
        SendViewport(ui, pixelWidth, pixelHeight, scale, inset);
    }

    private static void SendViewport(UiContext ui, int pixelWidth, int pixelHeight, float scale, int inset)
    {
        int surfaceWidth = pixelWidth + (2 * inset);
        int surfaceHeight = pixelHeight + (2 * inset);
        ui.Send(CompositorCommand.Viewport(surfaceWidth, surfaceHeight, scale, ui.Now, inset));
    }

    private static void FocusChanged(AppBase app, UiContext ui, in PlatformEvent platformEvent)
    {
        bool active = platformEvent.Kind == PlatformEventKind.Activated;
        // A frame of the window's own changes its shadow with focus, as the desktop's frames do.
        ui.Send(CompositorCommand.WindowActive(active, ui.Now));
        app.OnEvent(ui, in platformEvent); // a drag under way ends as the focus goes
        // Back from another app, which may have installed a font: characters that had none may have one.
        if (active && ui.Shaper?.RefreshFonts() == true)
        {
            app.OnEvent(ui, new PlatformEvent { Kind = PlatformEventKind.FontsChanged });
        }
    }

    private static void CloseRequested(AppBase app, UiContext ui, CloseReason reason)
    {
        bool sessionEnding = reason is CloseReason.Shutdown or CloseReason.LogOff;
        if (ui.Blocked && !sessionEnding)
        {
            // A dialog is open over it.
            ui.Window!.ModalChild?.Raise();
            return;
        }

        bool closing = app.OnCloseRequested(ui, reason);
        ui.WindowControls?.AnswerClose(closing);
        if (closing)
        {
            ui.CloseWindow();
        }
        else
        {
            app.RenderAgain(); // what it asks about the unsaved changes shows
        }
    }

    private static void Resized(AppBase app, UiContext ui, in PlatformEvent platformEvent)
    {
        long started = Stopwatch.GetTimestamp();
        Resize(ui, platformEvent.Width, platformEvent.Height, platformEvent.Scale, platformEvent.Inset);
        ui.Send(CompositorCommand.WindowHidden(false, ui.Now)); // shown, restored or resized: visible
        app.OnResize(ui);
        if (ResizeTrace.Enabled)
        {
            double took = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            ResizeTrace.Log("main", $"app resized to {platformEvent.Width}x{platformEvent.Height} in {took:F2} ms");
        }
    }

    private static void Exposed(UiContext ui, in PlatformEvent platformEvent)
    {
        ui.Send(CompositorCommand.WindowHidden(false, ui.Now));
        // Sending the unchanged viewport again marks the compositor dirty, so the render thread presents once; the
        // renderer skips reconfiguring for an unchanged size.
        SendViewport(ui, platformEvent.Width, platformEvent.Height, platformEvent.Scale, platformEvent.Inset);
        if (ResizeTrace.Enabled)
        {
            ResizeTrace.Log("main", "exposed: forcing a present");
        }
    }

    private static void Input(AppBase app, UiContext ui, in PlatformEvent platformEvent)
    {
        if (ui.Blocked && BlockedByModal(platformEvent.Kind))
        {
            if (platformEvent.Kind == PlatformEventKind.PointerDown)
            {
                ui.Window!.ModalChild?.Raise();
            }

            return;
        }

        ui.BeginInput(platformEvent.Timestamp);
        app.OnEvent(ui, in platformEvent);
        ui.EndInput();
    }

    // What a window with a modal child open doesn't get: leaving, focus, size changes and a key let go still arrive.
    private static bool BlockedByModal(PlatformEventKind kind) => kind
        is PlatformEventKind.PointerMove
        or PlatformEventKind.PointerDown
        or PlatformEventKind.PointerUp
        or PlatformEventKind.Wheel
        or PlatformEventKind.KeyDown
        or PlatformEventKind.TextInput
        or PlatformEventKind.TextEditing
        or PlatformEventKind.DropBegin
        or PlatformEventKind.DropPosition
        or PlatformEventKind.DropFile
        or PlatformEventKind.DropText
        or PlatformEventKind.DropComplete;
}
