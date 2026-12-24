/// <summary>The room behind the tiles, and one scene giving way to another.</summary>
public sealed partial class LauncherApp
{
    private const double RoomFades = 0.8; // a scene on its way out is gone by then

    private Scene _room;
    private Scene? _leavingRoom;
    private double _roomLeftAt;
    private int _roomNumber = 1;    // each scene shown is an element of its own

    private void Room(Artwork light)
    {
        // Still under glass that moves, or has a page sliding over it, which then blurs it once.
        double glidesUntil = Math.Max(_glidesUntil, _turnsUntil);
        bool gliding = Now < glidesUntil;
        if (gliding)
        {
            RenderAt(glidesUntil);
        }

        bool held = _opened != null || gliding;
        (_room.Shown, _room.Moves, _room.Held) = (light, _options.RoomMoves, held);
        using (Column(id: _roomNumber).Absolute(0, 0).Size(ScreenWidth, ScreenHeight).HitTest(false))
        {
            Place(_room);
        }

        if (_leavingRoom is { } leaving)
        {
            At(_roomLeftAt + RoomFades, ForgetRoomCommand);
            (leaving.Shown, leaving.Held) = (light, true);
            using (Column(id: _roomNumber - 1).Absolute(0, 0).Size(ScreenWidth, ScreenHeight).HitTest(false)
                .Opacity(0).Animate(SpringSpec.Smooth))
            {
                Place(leaving);
            }
        }
    }

    private static Scene NewRoom(RoomScene scene) => scene switch
    {
        RoomScene.Processor => new Processor(),
        RoomScene.CircuitBoard => new CircuitBoard(),
        RoomScene.Microchip => new Microchip(),
        RoomScene.Schematic => new Schematic(),
        RoomScene.Wafer => new Wafer(),
        RoomScene.None => new Plain(),
        _ => new Backdrop(),
    };

    private void ChangeRoom()
    {
        _leavingRoom?.Forget();
        _leavingRoom = _room;
        _roomLeftAt = Now;
        _roomNumber++;
        _room = NewRoom(_options.Scene);
    }

    [Command]
    private void ForgetRoom()
    {
        _leavingRoom?.Forget();
        _leavingRoom = null;
    }
}
