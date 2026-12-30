namespace CushtyUI.Platform.Cocoa;

/// <summary>
/// An autorelease pool open until it's disposed: what AppKit's calls leave to be let go of later goes then. AppKit's
/// own loop has one round each turn, but CushtyUI runs its own, where without one all of it is kept until the app
/// ends.
/// Off a Mac, as <c>default</c>, it's none.
/// </summary>
internal readonly ref struct CocoaPool
{
    private readonly nint _pool;

    private CocoaPool(nint pool) => _pool = pool;

    public static CocoaPool Open() => Objc.Load() ? new CocoaPool(Objc.PoolPush()) : default;

    public void Dispose()
    {
        if (OperatingSystem.IsMacOS() && _pool != 0)
        {
            Objc.PoolPop(_pool);
        }
    }
}
