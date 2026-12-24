namespace CushtyUI.Platform.Android;

/// <summary>
/// The few calls into Android's Java framework the platform needs (the clipboard, a link's intent), through JNI from
/// C#, with no Java of the app's own. A thread is attached to the VM the first time it calls, and stays attached. A
/// call that throws in Java clears the exception and comes back as nothing (0, null or false).
/// </summary>
internal static unsafe class Jni
{
    // Where each function is in JNIEnv's table and JavaVM's, as jni.h lists them.
    private const int FindClassAt = 6, ExceptionClearAt = 17, PushLocalFrameAt = 19, PopLocalFrameAt = 20;
    private const int NewObjectAAt = 30, GetObjectClassAt = 31, GetMethodIdAt = 33, CallObjectMethodAAt = 36;
    private const int CallIntMethodAAt = 51, CallVoidMethodAAt = 63, GetStaticMethodIdAt = 113;
    private const int CallStaticObjectMethodAAt = 116, NewStringAt = 163, GetStringLengthAt = 164;
    private const int GetStringRegionAt = 220, ExceptionCheckAt = 228;
    private const int AttachCurrentThreadAt = 4;
    private const int LocalRefs = 32;

    private static nint s_vm;

    [ThreadStatic]
    private static nint s_env;

    /// <summary>The activity, a global reference the framework keeps for as long as it lives.</summary>
    public static nint Activity { get; private set; }

    /// <summary>Takes the VM and the activity from <c>ANativeActivity</c>.</summary>
    public static void Start(nint vm, nint activity)
    {
        s_vm = vm;
        Activity = activity;
    }

    /// <summary>This thread's JNIEnv, attaching it to the VM if it isn't yet; 0 with no VM.</summary>
    public static nint Env
    {
        get
        {
            if (s_env != 0 || s_vm == 0)
            {
                return s_env;
            }

            nint env;
            var attach = (delegate* unmanaged<nint, nint*, nint, int>)(*(nint**)s_vm)[AttachCurrentThreadAt];
            s_env = attach(s_vm, &env, 0) == 0 ? env : 0;
            return s_env;
        }
    }

    private static nint Function(nint env, int at) => (*(nint**)env)[at];

    /// <summary>Opens a frame of local references, all let go by <see cref="Pop"/>: false with no VM.</summary>
    public static bool Push()
    {
        nint env = Env;
        return env != 0 && ((delegate* unmanaged<nint, int, int>)Function(env, PushLocalFrameAt))(env, LocalRefs) == 0;
    }

    /// <summary>Lets go of the local references made since <see cref="Push"/>.</summary>
    public static void Pop()
    {
        nint env = Env;
        ((delegate* unmanaged<nint, nint, nint>)Function(env, PopLocalFrameAt))(env, 0);
    }

    // True, clearing it, when the last call threw.
    private static bool Threw(nint env)
    {
        if (((delegate* unmanaged<nint, byte>)Function(env, ExceptionCheckAt))(env) == 0)
        {
            return false;
        }

        ((delegate* unmanaged<nint, void>)Function(env, ExceptionClearAt))(env);
        return true;
    }

    /// <summary>A framework class by its JNI name (<c>android/net/Uri</c>), or 0.</summary>
    public static nint Class(string name)
    {
        nint env = Env;
        nint found;
        fixed (byte* utf8 = Utf8(name))
        {
            found = ((delegate* unmanaged<nint, byte*, nint>)Function(env, FindClassAt))(env, utf8);
        }

        return Threw(env) ? 0 : found;
    }

    /// <summary>The class of <paramref name="instance"/>.</summary>
    public static nint ClassOf(nint instance)
    {
        nint env = Env;
        if (instance == 0)
        {
            return 0;
        }

        return ((delegate* unmanaged<nint, nint, nint>)Function(env, GetObjectClassAt))(env, instance);
    }

    /// <summary>A method of <paramref name="type"/> by name and JNI signature, or 0.</summary>
    public static nint Method(nint type, string name, string signature, bool isStatic = false)
    {
        nint env = Env;
        if (type == 0)
        {
            return 0;
        }

        nint method;
        int at = isStatic ? GetStaticMethodIdAt : GetMethodIdAt;
        fixed (byte* utf8Name = Utf8(name))
        fixed (byte* utf8Signature = Utf8(signature))
        {
            method = ((delegate* unmanaged<nint, nint, byte*, byte*, nint>)Function(env, at))(
                env, type, utf8Name, utf8Signature);
        }

        return Threw(env) ? 0 : method;
    }

    /// <summary>Calls a method returning an object, or 0 (null, or it threw). Arguments are jvalues.</summary>
    public static nint CallObject(nint instance, nint method, params ReadOnlySpan<long> arguments)
    {
        nint env = Env;
        if (instance == 0 || method == 0)
        {
            return 0;
        }

        nint result;
        fixed (long* values = arguments)
        {
            result = ((delegate* unmanaged<nint, nint, nint, long*, nint>)Function(env, CallObjectMethodAAt))(
                env, instance, method, values);
        }

        return Threw(env) ? 0 : result;
    }

    /// <summary>Calls a method returning an int, or 0.</summary>
    public static int CallInt(nint instance, nint method, params ReadOnlySpan<long> arguments)
    {
        nint env = Env;
        if (instance == 0 || method == 0)
        {
            return 0;
        }

        int result;
        fixed (long* values = arguments)
        {
            result = ((delegate* unmanaged<nint, nint, nint, long*, int>)Function(env, CallIntMethodAAt))(
                env, instance, method, values);
        }

        return Threw(env) ? 0 : result;
    }

    /// <summary>Calls a method returning nothing: false if it couldn't, or threw.</summary>
    public static bool CallVoid(nint instance, nint method, params ReadOnlySpan<long> arguments)
    {
        nint env = Env;
        if (instance == 0 || method == 0)
        {
            return false;
        }

        fixed (long* values = arguments)
        {
            ((delegate* unmanaged<nint, nint, nint, long*, void>)Function(env, CallVoidMethodAAt))(
                env, instance, method, values);
        }

        return !Threw(env);
    }

    /// <summary>Calls a static method returning an object, or 0.</summary>
    public static nint CallStatic(nint type, nint method, params ReadOnlySpan<long> arguments)
    {
        nint env = Env;
        if (type == 0 || method == 0)
        {
            return 0;
        }

        nint result;
        fixed (long* values = arguments)
        {
            result = ((delegate* unmanaged<nint, nint, nint, long*, nint>)Function(env, CallStaticObjectMethodAAt))(
                env, type, method, values);
        }

        return Threw(env) ? 0 : result;
    }

    /// <summary>Makes an object with the constructor of the given signature, or 0.</summary>
    public static nint New(nint type, string signature, params ReadOnlySpan<long> arguments)
    {
        nint env = Env;
        nint constructor = Method(type, "<init>", signature);
        if (constructor == 0)
        {
            return 0;
        }

        nint made;
        fixed (long* values = arguments)
        {
            made = ((delegate* unmanaged<nint, nint, nint, long*, nint>)Function(env, NewObjectAAt))(
                env, type, constructor, values);
        }

        return Threw(env) ? 0 : made;
    }

    /// <summary>A Java string of <paramref name="text"/>.</summary>
    public static nint JavaString(ReadOnlySpan<char> text)
    {
        nint env = Env;
        fixed (char* chars = text)
        {
            return ((delegate* unmanaged<nint, char*, int, nint>)Function(env, NewStringAt))(env, chars, text.Length);
        }
    }

    /// <summary>
    /// Copies a Java string into <paramref name="buffer"/> (grown if needed); its length, 0 for none.
    /// </summary>
    public static int Read(nint javaString, ref char[] buffer)
    {
        nint env = Env;
        if (javaString == 0)
        {
            return 0;
        }

        int length = ((delegate* unmanaged<nint, nint, int>)Function(env, GetStringLengthAt))(env, javaString);
        if (buffer.Length < length)
        {
            buffer = new char[length];
        }

        fixed (char* chars = buffer)
        {
            ((delegate* unmanaged<nint, nint, int, int, char*, void>)Function(env, GetStringRegionAt))(
                env, javaString, 0, length, chars);
        }

        return length;
    }

    /// <summary>A Java string as a C# one; null for none.</summary>
    public static string? Read(nint javaString)
    {
        char[] buffer = [];
        int length = Read(javaString, ref buffer);
        return javaString == 0 ? null : new string(buffer, 0, length);
    }

    // A name or signature in modified UTF-8, which for these ASCII names is UTF-8, ended by a zero.
    private static byte[] Utf8(string text) => System.Text.Encoding.UTF8.GetBytes(text + '\0');
}
