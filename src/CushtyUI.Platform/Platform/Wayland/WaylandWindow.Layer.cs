namespace CushtyUI.Platform.Wayland;

// A window that is part of the desktop (LayerOptions): its surface is a wlr-layer-shell one in place of an
// xdg_toplevel, so there is no xdg object and what those are asked for (a title, a state, a parent, a move) isn't.
internal sealed unsafe partial class WaylandWindow
{
    private readonly LayerRequest? _layer; // null for an ordinary window
    private nint _layerSurface; // made again as _toplevel is, when the window is hidden
    private bool _layerClosed; // the compositor has done with _layerSurface

    /// <inheritdoc/>
    public bool IsLayer => _layer != null;

    /// <summary>
    /// The compositor took the layer off the screen, as the screen it was on was unplugged: nothing drawn is seen till
    /// it's hidden, and shown again where <see cref="HasScreen"/> says there is one.
    /// </summary>
    public bool WasTakenDown => _layerClosed && IsShown;

    /// <summary>
    /// There is a screen to show it on. Only a layer needs one: without, it's never configured, and a frame drawn to it
    /// then ends the app's connection. The compositor keeps an ordinary window till a screen comes back.
    /// </summary>
    public bool HasScreen => _layer == null || WaylandConnection.HasOutput;

    private void MakeLayerSurface(LayerRequest layer)
    {
        const uint GetLayerSurface = 0, SetAnchor = 1, SetExclusiveZone = 2, SetMargin = 3, SetKeyboard = 4;
        LayerOptions options = layer.Options;
        fixed (byte* name = Wl.Utf8(options.Name ?? DesktopAppId))
        {
            _layerSurface = Wl.Create(
                WaylandConnection.LayerShell, GetLayerSurface, WaylandProtocols.LayerSurface,
                [
                    default, WlArgument.Of(_surface),
                    WlArgument.Of((nint)0), // the output: the one the compositor picks
                    WlArgument.Of((uint)options.Layer), WlArgument.Of((nint)name),
                ]);
        }

        WaylandConnection.Listen(_layerSurface, WaylandObject.LayerSurface, Id);
        SendLayerSize();
        Wl.Request(_layerSurface, SetAnchor, [WlArgument.Of((uint)options.Edges)]);
        Wl.Request(_layerSurface, SetExclusiveZone, [WlArgument.Of(Math.Max(-1, options.ReservedSpace))]);
        (int top, int right, int bottom, int left) = MarginsOf(options.Margin);
        Wl.Request(
            _layerSurface, SetMargin,
            [WlArgument.Of(top), WlArgument.Of(right), WlArgument.Of(bottom), WlArgument.Of(left)]);
        uint keyboard = KeyboardOf(options.Keyboard, Wl.wl_proxy_get_version(_layerSurface));
        Wl.Request(_layerSurface, SetKeyboard, [WlArgument.Of(keyboard)]);
    }

    /// <summary>What set_margin is sent, in its order.</summary>
    internal static (int Top, int Right, int Bottom, int Left) MarginsOf(LayerMargin margin) =>
        (margin.Top, margin.Right, margin.Bottom, margin.Left);

    /// <summary>What set_keyboard_interactivity is sent: on_demand came with version 4, an error before it.</summary>
    internal static uint KeyboardOf(LayerKeyboard keyboard, uint version)
    {
        const uint None = 0, Exclusive = 1, OnDemand = 2, OnDemandSince = 4;
        return keyboard switch
        {
            LayerKeyboard.Always => Exclusive,
            LayerKeyboard.WhenClicked when version >= OnDemandSince => OnDemand,
            _ => None,
        };
    }

    private void DestroyLayerSurface()
    {
        const uint DestroyRequest = 7;
        Wl.Destroy(_layerSurface, DestroyRequest);
        _layerSurface = 0;
        _layerClosed = false;
    }

    // The size asked for, 0 the way the screen says it. Taken with the next commit.
    private void SendLayerSize()
    {
        const uint SetSize = 0;
        uint width = _layer!.StretchesAcross ? 0 : (uint)_width;
        uint height = _layer.StretchesDown ? 0 : (uint)_height;
        Wl.Request(_layerSurface, SetSize, [WlArgument.Of(width), WlArgument.Of(height)]);
    }

    private void OnLayer(uint opcode, WlArgument* args)
    {
        switch (opcode)
        {
            case 0: // configure(serial, width, height), a 0 leaving that one to the window
                (int width, int height) = (args[1].Int, args[2].Int);
                (_configureWidth, _configureHeight) = (width > 0 ? width : _width, height > 0 ? height : _height);
                OnSurfaceConfigure(args[0].Unsigned);
                break;
            case 1: // closed
                _layerClosed = true;
                WaylandConnection.Enqueue(new PlatformEvent { Kind = PlatformEventKind.Wake, WindowId = Id });
                break;
            default:
                break;
        }
    }

    // A new size of the app's own, the ways it has one.
    private void SetLayerSize(int width, int height)
    {
        _width = _layer!.StretchesAcross ? _width : width;
        _height = _layer.StretchesDown ? _height : height;
        SendLayerSize();
        if (IsShown)
        {
            QueueSizeChange(force: false); // the frame's commit carries it
        }
    }
}
