using System.Runtime.InteropServices;

namespace GpuCs.Platform.AtSpi;

/// <summary>Appends arguments to a message. Containers nest on a fixed native stack of iterators.</summary>
internal sealed unsafe class DBusWriter : IDisposable
{
    private const int MaxDepth = 32;
    private readonly DBus.Iter* _iters = (DBus.Iter*)NativeMemory.AllocZeroed((nuint)(MaxDepth * sizeof(DBus.Iter)));
    private int _top;

    private DBus.Iter* Top => _iters + _top;

    public void Begin(nint message)
    {
        _top = 0;
        DBus.dbus_message_iter_init_append(message, _iters);
    }

    public void Int32(int v) => DBus.dbus_message_iter_append_basic(Top, DBus.TypeInt32, &v);
    public void UInt32(uint v) => DBus.dbus_message_iter_append_basic(Top, DBus.TypeUInt32, &v);
    public void Int16(short v) => DBus.dbus_message_iter_append_basic(Top, DBus.TypeInt16, &v);
    public void Double(double v) => DBus.dbus_message_iter_append_basic(Top, DBus.TypeDouble, &v);

    public void Bool(bool v)
    {
        uint b = v ? 1u : 0u; // dbus_bool_t is 32 bits
        DBus.dbus_message_iter_append_basic(Top, DBus.TypeBoolean, &b);
    }

    public void String(string s) => Basic(DBus.TypeString, s);
    public void ObjectPath(string s) => Basic(DBus.TypeObjectPath, s);

    private void Basic(int type, string s)
    {
        byte* p = DBus.Utf8(s);
        DBus.dbus_message_iter_append_basic(Top, type, &p);
        DBus.Free(p);
    }

    /// <summary>Opens an array ('a', element signature), struct ('r'), dict entry ('e') or variant ('v', contained signature).</summary>
    public void Open(int type, string? signature = null)
    {
        if (_top + 1 >= MaxDepth) throw new InvalidOperationException("D-Bus message nested too deeply.");
        byte* sig = signature == null ? null : DBus.Utf8(signature);
        DBus.dbus_message_iter_open_container(Top, type, sig, Top + 1);
        if (sig != null) DBus.Free(sig);
        _top++;
    }

    public void Close()
    {
        _top--;
        DBus.dbus_message_iter_close_container(Top, Top + 1);
    }

    /// <summary>An object reference: (so) of bus name and path.</summary>
    public void Reference(string bus, string path)
    {
        Open(DBus.TypeStruct);
        String(bus);
        ObjectPath(path);
        Close();
    }

    public void VariantString(string s) { Open(DBus.TypeVariant, "s"); String(s); Close(); }
    public void VariantInt32(int v) { Open(DBus.TypeVariant, "i"); Int32(v); Close(); }
    public void VariantUInt32(uint v) { Open(DBus.TypeVariant, "u"); UInt32(v); Close(); }
    public void VariantDouble(double v) { Open(DBus.TypeVariant, "d"); Double(v); Close(); }
    public void VariantReference(string bus, string path) { Open(DBus.TypeVariant, "(so)"); Reference(bus, path); Close(); }

    /// <summary>An empty a{ss} or a{sv} (the signature names the entry).</summary>
    public void EmptyArray(string elementSignature) { Open(DBus.TypeArray, elementSignature); Close(); }

    public void Dispose() => NativeMemory.Free(_iters);
}

/// <summary>Reads a message's arguments in order. Throws <see cref="ArgumentException"/> on a type mismatch.</summary>
internal sealed unsafe class DBusReader : IDisposable
{
    private const int MaxDepth = 32;
    private readonly DBus.Iter* _iters = (DBus.Iter*)NativeMemory.AllocZeroed((nuint)(MaxDepth * sizeof(DBus.Iter)));
    private int _top;
    private bool _empty;

    private DBus.Iter* Top => _iters + _top;

    public void Begin(nint message)
    {
        _top = 0;
        _empty = DBus.dbus_message_iter_init(message, _iters) == 0;
    }

    public int Type => _empty ? DBus.TypeInvalid : DBus.dbus_message_iter_get_arg_type(Top);

    private void Expect(int type)
    {
        int actual = Type;
        if (actual != type)
            throw new ArgumentException($"expected D-Bus type '{(char)type}', found '{(actual == 0 ? '-' : (char)actual)}'");
    }

    public int Int32() { Expect(DBus.TypeInt32); int v = 0; DBus.dbus_message_iter_get_basic(Top, &v); DBus.dbus_message_iter_next(Top); return v; }
    public uint UInt32() { Expect(DBus.TypeUInt32); uint v = 0; DBus.dbus_message_iter_get_basic(Top, &v); DBus.dbus_message_iter_next(Top); return v; }
    public bool Bool() { Expect(DBus.TypeBoolean); uint v = 0; DBus.dbus_message_iter_get_basic(Top, &v); DBus.dbus_message_iter_next(Top); return v != 0; }

    public double Double()
    {
        // Values arrive as whatever the client chose; accept the numeric ones.
        int t = Type;
        if (t == DBus.TypeDouble) { double v = 0; DBus.dbus_message_iter_get_basic(Top, &v); DBus.dbus_message_iter_next(Top); return v; }
        if (t == DBus.TypeInt32) return Int32();
        if (t == DBus.TypeUInt32) return UInt32();
        Expect(DBus.TypeDouble);
        return 0;
    }

    /// <summary>A string, object path or signature.</summary>
    public string String()
    {
        int t = Type;
        if (t != DBus.TypeString && t != DBus.TypeObjectPath && t != DBus.TypeSignature) Expect(DBus.TypeString);
        byte* p = null;
        DBus.dbus_message_iter_get_basic(Top, &p);
        DBus.dbus_message_iter_next(Top);
        return DBus.Str(p) ?? "";
    }

    /// <summary>Steps into the container at the current position (array, struct, variant, dict entry).</summary>
    public void Enter()
    {
        if (_top + 1 >= MaxDepth) throw new ArgumentException("D-Bus message nested too deeply.");
        DBus.dbus_message_iter_recurse(Top, Top + 1);
        _top++;
    }

    /// <summary>Leaves the current container and moves past it.</summary>
    public void Leave()
    {
        _top--;
        DBus.dbus_message_iter_next(Top);
    }

    public void Dispose() => NativeMemory.Free(_iters);
}
