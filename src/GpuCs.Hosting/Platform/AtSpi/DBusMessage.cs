using System.Runtime.InteropServices;

namespace GpuCs.Platform.AtSpi;

/// <summary>Appends arguments to a message. Containers nest on a fixed native stack of iterators.</summary>
internal sealed unsafe class DBusWriter : IDisposable
{
    private const int MaxDepth = 32;
    private readonly DBus.Iter* _iterators =
        (DBus.Iter*)NativeMemory.AllocZeroed((nuint)(MaxDepth * sizeof(DBus.Iter)));
    private int _top;

    private DBus.Iter* Top => _iterators + _top;

    public void Begin(nint message)
    {
        _top = 0;
        DBus.dbus_message_iter_init_append(message, _iterators);
    }

    public void Int32(int value) => DBus.dbus_message_iter_append_basic(Top, DBus.TypeInt32, &value);
    public void UInt32(uint value) => DBus.dbus_message_iter_append_basic(Top, DBus.TypeUInt32, &value);
    public void Int16(short value) => DBus.dbus_message_iter_append_basic(Top, DBus.TypeInt16, &value);
    public void Double(double value) => DBus.dbus_message_iter_append_basic(Top, DBus.TypeDouble, &value);

    public void Bool(bool value)
    {
        uint dbusBool = value ? 1u : 0u; // dbus_bool_t is 32 bits
        DBus.dbus_message_iter_append_basic(Top, DBus.TypeBoolean, &dbusBool);
    }

    public void String(string text) => Basic(DBus.TypeString, text);
    public void ObjectPath(string text) => Basic(DBus.TypeObjectPath, text);

    private void Basic(int type, string text)
    {
        byte* utf8 = DBus.Utf8(text);
        DBus.dbus_message_iter_append_basic(Top, type, &utf8);
        DBus.Free(utf8);
    }

    /// <summary>
    /// Opens an array ('a', element signature), struct ('r'), dict entry ('e') or variant ('v', contained signature).
    /// </summary>
    public void Open(int type, string? signature = null)
    {
        if (_top + 1 >= MaxDepth)
        {
            throw new InvalidOperationException("D-Bus message nested too deeply.");
        }

        byte* utf8Signature = signature == null ? null : DBus.Utf8(signature);
        DBus.dbus_message_iter_open_container(Top, type, utf8Signature, Top + 1);
        if (utf8Signature != null)
        {
            DBus.Free(utf8Signature);
        }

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

    public void VariantString(string text)
    {
        Open(DBus.TypeVariant, "s");
        String(text);
        Close();
    }

    public void VariantInt32(int value)
    {
        Open(DBus.TypeVariant, "i");
        Int32(value);
        Close();
    }

    public void VariantUInt32(uint value)
    {
        Open(DBus.TypeVariant, "u");
        UInt32(value);
        Close();
    }

    public void VariantBool(bool value)
    {
        Open(DBus.TypeVariant, "b");
        Bool(value);
        Close();
    }

    public void VariantDouble(double value)
    {
        Open(DBus.TypeVariant, "d");
        Double(value);
        Close();
    }

    public void VariantReference(string bus, string path)
    {
        Open(DBus.TypeVariant, "(so)");
        Reference(bus, path);
        Close();
    }

    /// <summary>An empty a{ss} or a{sv} (the signature names the entry).</summary>
    public void EmptyArray(string elementSignature)
    {
        Open(DBus.TypeArray, elementSignature);
        Close();
    }

    public void Dispose() => NativeMemory.Free(_iterators);
}

/// <summary>Reads a message's arguments in order. Throws <see cref="ArgumentException"/> on a type mismatch.</summary>
internal sealed unsafe class DBusReader : IDisposable
{
    private const int MaxDepth = 32;
    private readonly DBus.Iter* _iterators =
        (DBus.Iter*)NativeMemory.AllocZeroed((nuint)(MaxDepth * sizeof(DBus.Iter)));
    private int _top;
    private bool _empty;

    private DBus.Iter* Top => _iterators + _top;

    public void Begin(nint message)
    {
        _top = 0;
        _empty = DBus.dbus_message_iter_init(message, _iterators) == 0;
    }

    public int Type => _empty ? DBus.TypeInvalid : DBus.dbus_message_iter_get_arg_type(Top);

    private void Expect(int type)
    {
        int actual = Type;
        if (actual != type)
        {
            char found = actual == 0 ? '-' : (char)actual;
            throw new ArgumentException($"expected D-Bus type '{(char)type}', found '{found}'");
        }
    }

    public int Int32()
    {
        Expect(DBus.TypeInt32);
        int value = 0;
        DBus.dbus_message_iter_get_basic(Top, &value);
        DBus.dbus_message_iter_next(Top);
        return value;
    }

    public uint UInt32()
    {
        Expect(DBus.TypeUInt32);
        uint value = 0;
        DBus.dbus_message_iter_get_basic(Top, &value);
        DBus.dbus_message_iter_next(Top);
        return value;
    }

    public bool Bool()
    {
        Expect(DBus.TypeBoolean);
        uint value = 0;
        DBus.dbus_message_iter_get_basic(Top, &value);
        DBus.dbus_message_iter_next(Top);
        return value != 0;
    }

    public double Double()
    {
        // Values arrive as whatever the client chose; accept the numeric ones.
        int type = Type;
        if (type == DBus.TypeDouble)
        {
            double value = 0;
            DBus.dbus_message_iter_get_basic(Top, &value);
            DBus.dbus_message_iter_next(Top);
            return value;
        }

        if (type == DBus.TypeInt32)
        {
            return Int32();
        }

        if (type == DBus.TypeUInt32)
        {
            return UInt32();
        }

        Expect(DBus.TypeDouble);
        return 0;
    }

    /// <summary>A string, object path or signature.</summary>
    public string String()
    {
        int type = Type;
        if (type is not DBus.TypeString and not DBus.TypeObjectPath and not DBus.TypeSignature)
        {
            Expect(DBus.TypeString);
        }

        byte* utf8 = null;
        DBus.dbus_message_iter_get_basic(Top, &utf8);
        DBus.dbus_message_iter_next(Top);
        return DBus.Str(utf8) ?? "";
    }

    /// <summary>Steps into the container at the current position (array, struct, variant, dict entry).</summary>
    public void Enter()
    {
        if (_top + 1 >= MaxDepth)
        {
            throw new ArgumentException("D-Bus message nested too deeply.");
        }

        DBus.dbus_message_iter_recurse(Top, Top + 1);
        _top++;
    }

    /// <summary>Leaves the current container and moves past it.</summary>
    public void Leave()
    {
        _top--;
        DBus.dbus_message_iter_next(Top);
    }

    public void Dispose() => NativeMemory.Free(_iterators);
}
