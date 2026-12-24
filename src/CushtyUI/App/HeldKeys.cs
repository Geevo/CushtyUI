using CushtyUI.Platform;

namespace CushtyUI;

/// <summary>
/// The keys down in a window, from the press until the release or the window losing the keyboard, each with the element
/// whose <c>OnKeyUp</c> hears it let go.
/// </summary>
internal sealed class HeldKeys
{
    // More than fingers: a key past these is pressed and let go as ever, but isn't known to be held.
    private const int Most = 16;

    private readonly HeldKey[] _held = new HeldKey[Most];
    private int _count;

    /// <summary>Whether the app has asked for a held key: from then on a key going down or up renders.</summary>
    public bool Asked { get; private set; }

    public bool IsHeld(int key)
    {
        Asked = true;
        return IndexOf(Same(key), scanCode: 0) >= 0;
    }

    /// <summary>Notes a key going down; false for one already held, as a repeat is.</summary>
    public bool Press(in PlatformEvent platformEvent)
    {
        int key = Same(platformEvent.Key);
        if (key == 0 || _count == Most || IndexOf(key, platformEvent.ScanCode) >= 0)
        {
            return false;
        }

        _held[_count++] = new HeldKey { Key = key, ScanCode = platformEvent.ScanCode, Element = -1 };
        return true;
    }

    /// <summary>Which element hears the key let go.</summary>
    public void TellElement(int key, int element, uint identity)
    {
        int index = IndexOf(Same(key), scanCode: 0);
        if (index >= 0)
        {
            _held[index].Element = element;
            _held[index].Identity = identity;
        }
    }

    /// <summary>Takes the key an event lets go; false when it wasn't held.</summary>
    public bool TryRelease(in PlatformEvent platformEvent, out HeldKey released) =>
        TryTake(IndexOf(Same(platformEvent.Key), platformEvent.ScanCode), out released);

    /// <summary>
    /// Takes one key of those still held, for a window that won't hear them let go; false when none is left. The
    /// modifiers stay with <paramref name="keepModifiers"/>.
    /// </summary>
    public bool TryTakeAny(bool keepModifiers, out HeldKey released)
    {
        int index = _count - 1;
        while (keepModifiers && index >= 0 && Keys.IsModifier(_held[index].Key))
        {
            index--;
        }

        return TryTake(index, out released);
    }

    private bool TryTake(int index, out HeldKey released)
    {
        if (index < 0)
        {
            released = default;
            return false;
        }

        released = _held[index];
        _held[index] = _held[--_count];
        return true;
    }

    // By the key, or by its place on the keyboard: the layout may have changed since it went down.
    private int IndexOf(int key, uint scanCode)
    {
        for (int i = 0; i < _count; i++)
        {
            if (_held[i].Key == key || (scanCode != 0 && _held[i].ScanCode == scanCode))
            {
                return i;
            }
        }

        return -1;
    }

    // The keypad's Enter is Enter, as it is to OnKey.
    private static int Same(int key) => key == Keys.KeypadEnter ? Keys.Enter : key;
}

internal struct HeldKey
{
    public int Key;
    public uint ScanCode;
    public int Element; // the visual id of what hears it let go, or -1
    public uint Identity; // which element that was, its id being used again once it's gone
}
