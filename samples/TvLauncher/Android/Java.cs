using CushtyUI.Platform.Android;

/// <summary>
/// What the launcher needs of JNI past CushtyUI's own (<see cref="Jni"/>, compiled in from its source): a thread to
/// call on, methods called by name, and fields.
/// </summary>
internal static unsafe class Java
{
    // Where each function is in JNIEnv's table and JavaVM's, as jni.h lists them.
    private const int ExceptionClearAt = 17, GetFieldIdAt = 94, GetObjectFieldAt = 95, GetIntFieldAt = 100;
    private const int CallBooleanMethodAAt = 39, CallFloatMethodAAt = 57;
    private const int DetachCurrentThreadAt = 5;

    private static nint s_vm;

    public static void Start(nint vm, nint activity)
    {
        s_vm = vm;
        Jni.Start(vm, activity);
    }

    /// <summary>
    /// Runs <paramref name="work"/> on a thread of its own, attached to Java for as long as it takes: Android ends the
    /// process if a thread ends still attached, as one of the pool's would.
    /// </summary>
    public static Task<T> Run<T>(Func<T> work)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                T result;
                using (Scope())
                {
                    result = work();
                }

                done.SetResult(result);
            }
            catch (Exception problem)
            {
                done.SetException(problem);
            }
            finally
            {
                ((delegate* unmanaged<nint, int>)(*(nint**)s_vm)[DetachCurrentThreadAt])(s_vm);
            }
        })
        { IsBackground = true, Name = "java" };
        thread.Start();
        return done.Task;
    }

    /// <summary>Lets go of the Java objects got inside its <c>using</c>.</summary>
    public static Frame Scope() => new(Jni.Push());

    internal readonly ref struct Frame(bool isOpen)
    {
        public void Dispose()
        {
            if (isOpen)
            {
                Jni.Pop();
            }
        }
    }

    public static nint Call(nint instance, string name, string signature, params ReadOnlySpan<long> arguments) =>
        Jni.CallObject(instance, Jni.Method(Jni.ClassOf(instance), name, signature), arguments);

    public static int CallInt(nint instance, string name, string signature, params ReadOnlySpan<long> arguments) =>
        Jni.CallInt(instance, Jni.Method(Jni.ClassOf(instance), name, signature), arguments);

    /// <summary>Calls a method with no arguments returning a float, or 0.</summary>
    public static float CallFloat(nint instance, string name, string signature)
    {
        nint env = Jni.Env;
        nint method = instance == 0 ? 0 : Jni.Method(Jni.ClassOf(instance), name, signature);
        if (method == 0)
        {
            return 0;
        }

        float result = ((delegate* unmanaged<nint, nint, nint, long*, float>)Function(env, CallFloatMethodAAt))(
            env, instance, method, null);
        ((delegate* unmanaged<nint, void>)Function(env, ExceptionClearAt))(env);
        return result;
    }

    /// <summary>Calls a method returning a boolean, false if it can't.</summary>
    public static bool CallBool(nint instance, string name, string signature, params ReadOnlySpan<long> arguments)
    {
        nint env = Jni.Env;
        nint method = instance == 0 ? 0 : Jni.Method(Jni.ClassOf(instance), name, signature);
        if (method == 0)
        {
            return false;
        }

        byte result;
        fixed (long* first = arguments)
        {
            result = ((delegate* unmanaged<nint, nint, nint, long*, byte>)Function(env, CallBooleanMethodAAt))(
                env, instance, method, first);
        }

        ((delegate* unmanaged<nint, void>)Function(env, ExceptionClearAt))(env);
        return result != 0;
    }

    public static bool CallVoid(nint instance, string name, string signature, params ReadOnlySpan<long> arguments) =>
        Jni.CallVoid(instance, Jni.Method(Jni.ClassOf(instance), name, signature), arguments);

    public static string? Text(nint javaString) => Jni.Read(javaString);

    /// <summary>What an object says as text (a CharSequence), empty for none.</summary>
    public static string TextOf(nint instance) => Text(Call(instance, "toString", "()Ljava/lang/String;")) ?? "";

    public static nint Field(nint instance, string name, string signature)
    {
        nint env = Jni.Env;
        nint field = FieldId(env, instance, name, signature);
        return field == 0 ? 0 : ((delegate* unmanaged<nint, nint, nint, nint>)Function(env, GetObjectFieldAt))(
            env, instance, field);
    }

    /// <summary>An int field, or -1 with no such field.</summary>
    public static int IntField(nint instance, string name)
    {
        nint env = Jni.Env;
        nint field = FieldId(env, instance, name, "I");
        return field == 0 ? -1 : ((delegate* unmanaged<nint, nint, nint, int>)Function(env, GetIntFieldAt))(
            env, instance, field);
    }

    private static nint FieldId(nint env, nint instance, string name, string signature)
    {
        if (instance == 0)
        {
            return 0;
        }

        nint field;
        fixed (byte* utf8Name = System.Text.Encoding.UTF8.GetBytes(name + '\0'))
        fixed (byte* utf8Signature = System.Text.Encoding.UTF8.GetBytes(signature + '\0'))
        {
            field = ((delegate* unmanaged<nint, nint, byte*, byte*, nint>)Function(env, GetFieldIdAt))(
                env, Jni.ClassOf(instance), utf8Name, utf8Signature);
        }

        if (field == 0)
        {
            ((delegate* unmanaged<nint, void>)Function(env, ExceptionClearAt))(env);
        }

        return field;
    }

    private static nint Function(nint env, int at) => (*(nint**)env)[at];
}
