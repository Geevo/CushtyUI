using CushtyUI.Platform;
using CushtyUI.Platform.Linux;
using CushtyUI.Platform.Wayland;

namespace CushtyUI.Tests;

// CushtyUI's own windows on Wayland (CUSHTY_PLATFORM=wayland). What needs a compositor was tried on KDE Plasma by hand;
// these are the parts that don't: Linux's key codes as the app's keys, and C strings read no further than their end.
public class WaylandWindowTests
{
    [Test]
    [Arguments(1u, Keys.Escape), Arguments(28u, Keys.Enter), Arguments(14u, Keys.Backspace)]
    [Arguments(15u, Keys.Tab), Arguments(111u, Keys.Delete), Arguments(103u, Keys.Up), Arguments(108u, Keys.Down)]
    [Arguments(105u, Keys.Left), Arguments(106u, Keys.Right), Arguments(102u, Keys.Home), Arguments(107u, Keys.End)]
    [Arguments(104u, Keys.PageUp), Arguments(109u, Keys.PageDown), Arguments(158u, Keys.BrowserBack)]
    public async Task KeysThatTypeNothingAreTheAppsKeys(uint evdev, int key)
    {
        await Assert.That(LinuxKeys.Fixed(evdev)).IsEqualTo(key);
    }

    // The Gallery's 1320 x 860 on a 1536 x 864 screen with a 44 px panel: KDE gives 1536 x 820 of room, and a
    // window opened taller than that ran under the panel and off the screen, drawing rows no one could see.
    [Test]
    [Arguments(1320, 860, 1536, 820, 1320, 820)]
    [Arguments(1320, 860, 0, 0, 1320, 860)]
    [Arguments(1320, 860, 1000, 400, 1000, 500)]
    [Arguments(640, 480, 1536, 820, 640, 480)]
    public async Task AWindowOpensNoLargerThanTheRoomTheCompositorGives(
        int width, int height, int boundsWidth, int boundsHeight, int fittedWidth, int fittedHeight)
    {
        (int Width, int Height) fitted =
            WaylandWindow.FitBounds(width, height, boundsWidth, boundsHeight, minWidth: 360, minHeight: 500);
        await Assert.That(fitted).IsEqualTo((fittedWidth, fittedHeight));
    }

    [Test]
    public async Task AKeyThatTypesALetterIsTheLetterUnshifted()
    {
        await Assert.That(LinuxKeys.Fixed(30)).IsEqualTo(0); // A: read from the keymap
        await Assert.That(LinuxKeys.FromCharacter('A')).IsEqualTo('a');
        await Assert.That(LinuxKeys.FromCharacter('é')).IsEqualTo('é');
        await Assert.That(LinuxKeys.FromCharacter(0x1B)).IsEqualTo(0);
    }

    [Test]
    public async Task AnInterfaceNameIsMatchedWhole()
    {
        await Assert.That(Matches("wl_seat"u8, "wl_seat"u8)).IsTrue();
        await Assert.That(Matches("wl_seat_extra"u8, "wl_seat"u8)).IsFalse();
        await Assert.That(Matches("wl_se"u8, "wl_seat"u8)).IsFalse();
    }

    [Test]
    public async Task AnIconIsAPremultipliedBgraSquareWithTheImageCentred()
    {
        // 2 wide, 1 high: half-transparent red, then opaque blue; in a 2 by 2 square, its second row empty
        byte[] rgba = [255, 0, 0, 128, 0, 0, 255, 255];
        byte[] square = WaylandIcon.Square(rgba, 2, 1);
        await Assert.That(square.Length).IsEqualTo(2 * 2 * 4);
        await Assert.That(string.Join(",", square[..8])).IsEqualTo("0,0,128,128,255,0,0,255");
        await Assert.That(square[8..].All(channel => channel == 0)).IsTrue();
    }

    [Test]
    public async Task ATallIconIsCentredAcross()
    {
        byte[] rgba = [10, 20, 30, 255, 40, 50, 60, 255, 70, 80, 90, 255];
        byte[] square = WaylandIcon.Square(rgba, 1, 3);
        int middleOfFirstRow = 1 * 4;
        string middle = string.Join(",", square[middleOfFirstRow..(middleOfFirstRow + 4)]);
        await Assert.That(middle).IsEqualTo("30,20,10,255");
        await Assert.That(square[0..4].All(channel => channel == 0)).IsTrue();
    }

    // The requests sent by number name what the protocols' XML gives them: a wrong number is a different request.
    [Test]
    [Arguments("xdg_toplevel_icon_manager_v1", 1, "create_icon")]
    [Arguments("xdg_toplevel_icon_manager_v1", 2, "set_icon")]
    [Arguments("xdg_toplevel_icon_v1", 2, "add_buffer"), Arguments("xdg_activation_v1", 1, "get_activation_token")]
    [Arguments("xdg_activation_v1", 2, "activate"), Arguments("xdg_activation_token_v1", 0, "set_serial")]
    [Arguments("xdg_activation_token_v1", 2, "set_surface"), Arguments("xdg_activation_token_v1", 3, "commit")]
    [Arguments("xdg_activation_token_v1", 4, "destroy"), Arguments("xdg_wm_dialog_v1", 1, "get_xdg_dialog")]
    [Arguments("xdg_dialog_v1", 1, "set_modal"), Arguments("xdg_dialog_v1", 2, "unset_modal")]
    [Arguments("zwp_primary_selection_device_manager_v1", 0, "create_source")]
    [Arguments("zwp_primary_selection_device_manager_v1", 1, "get_device")]
    [Arguments("zwp_primary_selection_device_v1", 0, "set_selection")]
    [Arguments("zwp_primary_selection_offer_v1", 0, "receive")]
    [Arguments("zwp_primary_selection_source_v1", 1, "destroy")]
    [Arguments("wl_data_device_manager", 0, "create_data_source")]
    [Arguments("wl_data_source", 1, "destroy"), Arguments("wl_data_source", 2, "set_actions")]
    [Arguments("wl_data_device", 0, "start_drag")]
    [Arguments("zwlr_layer_shell_v1", 0, "get_layer_surface")]
    [Arguments("zwlr_layer_surface_v1", 0, "set_size"), Arguments("zwlr_layer_surface_v1", 1, "set_anchor")]
    [Arguments("zwlr_layer_surface_v1", 2, "set_exclusive_zone"), Arguments("zwlr_layer_surface_v1", 3, "set_margin")]
    [Arguments("zwlr_layer_surface_v1", 4, "set_keyboard_interactivity")]
    [Arguments("zwlr_layer_surface_v1", 6, "ack_configure"), Arguments("zwlr_layer_surface_v1", 7, "destroy")]
    public async Task ARequestSentByNumberIsTheOneMeant(string protocol, int opcode, string request)
    {
        if (!OperatingSystem.IsLinux())
        {
            return; // the protocols are made beside libwayland-client, which only Linux has
        }

        await Assert.That(RequestName(protocol, opcode)).IsEqualTo(request);
    }

    // A drag out of the window: what a target may do with it, and how the one it did is told.
    [Test]
    [Arguments(DragOutActions.None, 0u), Arguments(DragOutActions.Copy, 1u), Arguments(DragOutActions.Move, 2u)]
    [Arguments(DragOutActions.Copy | DragOutActions.Move, 3u)]
    public async Task ADragOutAllowsTheActionsTheAppGives(DragOutActions actions, uint bits)
    {
        await Assert.That(WaylandConnection.ActionsOf(actions)).IsEqualTo(bits);
    }

    [Test]
    [Arguments(0u, DragOutResult.Copied), Arguments(1u, DragOutResult.Copied), Arguments(2u, DragOutResult.Moved)]
    public async Task ADragOutEndsAsTheTargetTookIt(uint action, DragOutResult result)
    {
        await Assert.That(WaylandConnection.ResultOf(action)).IsEqualTo(result);
    }

    // A slow app was still taking our files when another app's were dropped on us: the drop gave ours again.
    [Test]
    public async Task ADropFromAnotherAppDuringOurDragIsNotOurs()
    {
        List<string> ours = ["text/uri-list", "text/plain", WaylandConnection.OwnDrag];
        List<string> theirs = ["text/uri-list", "text/plain"];
        await Assert.That(WaylandConnection.IsOwnDrag(dragging: true, ours)).IsTrue();
        await Assert.That(WaylandConnection.IsOwnDrag(dragging: true, theirs)).IsFalse();
        await Assert.That(WaylandConnection.IsOwnDrag(dragging: false, ours)).IsFalse();
        await Assert.That(WaylandConnection.IsOwnDrag(dragging: true, null)).IsFalse();
    }

    private static unsafe string? RequestName(string protocol, int opcode)
    {
        WlInterface* made = protocol switch
        {
            "xdg_toplevel_icon_manager_v1" => WaylandProtocols.IconManager,
            "xdg_toplevel_icon_v1" => WaylandProtocols.Icon,
            "xdg_activation_v1" => WaylandProtocols.Activation,
            "xdg_activation_token_v1" => WaylandProtocols.ActivationToken,
            "xdg_wm_dialog_v1" => WaylandProtocols.WmDialog,
            "xdg_dialog_v1" => WaylandProtocols.Dialog,
            "zwp_primary_selection_device_manager_v1" => WaylandProtocols.PrimaryManager,
            "zwp_primary_selection_device_v1" => WaylandProtocols.PrimaryDevice,
            "wl_data_device_manager" => WaylandProtocols.DataDeviceManager,
            "wl_data_source" => WaylandProtocols.DataSource,
            "wl_data_device" => WaylandProtocols.DataDevice,
            "zwlr_layer_shell_v1" => WaylandProtocols.LayerShell,
            "zwlr_layer_surface_v1" => WaylandProtocols.LayerSurface,
            "zwp_primary_selection_offer_v1" => WaylandProtocols.PrimaryOffer,
            _ => WaylandProtocols.PrimarySource,
        };
        return Wl.Text(made->Methods[opcode].Name);
    }

    private static unsafe bool Matches(ReadOnlySpan<byte> name, ReadOnlySpan<byte> want)
    {
        byte[] terminated = [.. name, 0];
        fixed (byte* text = terminated)
        {
            return Wl.Is(text, want);
        }
    }
}
