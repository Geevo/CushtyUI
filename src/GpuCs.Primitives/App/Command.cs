using System.ComponentModel;
using System.Runtime.CompilerServices;


namespace GpuCs.UI;

/// <summary>
/// What a click, a change or a key does: a method of a page, and the value it's called with. Mark the method
/// <c>[Command]</c> and the build makes the command for it, <c>SaveCommand</c> for <c>Save()</c> and
/// <c>SelectCommand(section)</c> for <c>Select(Section section)</c>; a control takes it where it took a message,
/// <c>ui.Button(SaveCommand, "Save")</c>, <c>.OnClick(SelectCommand(section))</c>. An app whose messages are
/// commands derives from <see cref="UiApp"/>, which calls each one as it comes.
/// </summary>
/// <remarks>
/// A command holds the page, a delegate made once for the program's life and the value, so making one each render
/// allocates nothing, where a lambda that uses the page (<c>() =&gt; _section = section</c>) is a new delegate every
/// render, about 80 bytes each, measured. The value is a value type of up to 8 bytes (an int, an enum, a double)
/// or a reference; a command taking two, <c>MoveCommand(card, -1)</c>, takes values of up to 8 bytes together (two
/// ints) or one reference and one such value.
/// </remarks>
public readonly struct Command : IEquatable<Command>
{
    private readonly object? _target;
    private readonly Delegate? _handler;
    private readonly Invoker? _invoke;
    private readonly long _value;
    private readonly object? _reference;

    private delegate void Invoker(object target, Delegate handler, long value, object? reference, UiContext ui);

    private Command(object? target, Delegate handler, Invoker invoke, long value, object? reference)
    {
        _target = target;
        _handler = handler;
        _invoke = invoke;
        _value = value;
        _reference = reference;
    }

    /// <summary>Whether this is a command or the default value, which does nothing.</summary>
    public bool IsSet => _handler != null;

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Delegate, string> Names =
        new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// Gives <paramref name="handler"/> a name a report can use, <c>InboxPage.Archive</c>; the build does it for each
    /// <c>[Command]</c> method, once, as its handler is made.
    /// </summary>
    public static THandler Named<THandler>(THandler handler, string name)
        where THandler : Delegate
    {
        ArgumentNullException.ThrowIfNull(handler);
        Names.TryAdd(handler, name);
        return handler;
    }

    /// <summary>
    /// This command with only what names it, for a report to keep: not its target and values, which a kept command
    /// would hold alive.
    /// </summary>
    internal Command ForReport() => _handler != null ? new(null, _handler, _invoke!, 0, null) : default;

    /// <summary>The method this command calls, as <see cref="Named"/> gave it; null for one never named.</summary>
    public string? Name => _handler != null && Names.TryGetValue(_handler, out string? name) ? name : null;

    /// <summary>A command that calls <paramref name="handler"/> on <paramref name="target"/>.</summary>
    public static Command Of<TTarget>(TTarget target, Action<TTarget> handler)
        where TTarget : class
        => new(target, handler, Calls<TTarget>.Plain, 0, null);

    /// <summary>
    /// A command that calls <paramref name="handler"/> on <paramref name="target"/> with the window's context.
    /// </summary>
    public static Command Of<TTarget>(TTarget target, Action<TTarget, UiContext> handler)
        where TTarget : class
        => new(target, handler, Calls<TTarget>.WithContext, 0, null);

    /// <summary>
    /// A command that calls <paramref name="handler"/> on <paramref name="target"/> with <paramref name="value"/>.
    /// </summary>
    public static Command Of<TTarget, TValue>(TTarget target, Action<TTarget, TValue> handler, TValue value)
        where TTarget : class
    {
        (long bits, object? reference) = Pack(value);
        return new(target, handler, Calls<TTarget, TValue>.Plain, bits, reference);
    }

    /// <summary>
    /// A command that calls <paramref name="handler"/> on <paramref name="target"/> with the window's context and
    /// <paramref name="value"/>.
    /// </summary>
    public static Command Of<TTarget, TValue>(TTarget target, Action<TTarget, UiContext, TValue> handler, TValue value)
        where TTarget : class
    {
        (long bits, object? reference) = Pack(value);
        return new(target, handler, Calls<TTarget, TValue>.WithContext, bits, reference);
    }

    /// <summary>
    /// A command that calls <paramref name="handler"/> on <paramref name="target"/> with two values: together up to
    /// 8 bytes (two ints), or one a reference and the other up to 8 bytes.
    /// </summary>
    public static Command Of<TTarget, TFirst, TSecond>(
        TTarget target, Action<TTarget, TFirst, TSecond> handler, TFirst first, TSecond second)
        where TTarget : class
    {
        (long bits, object? reference) = Pair<TFirst, TSecond>.Pack(first, second);
        return new(target, handler, Calls<TTarget, TFirst, TSecond>.Plain, bits, reference);
    }

    /// <summary>
    /// A command that calls <paramref name="handler"/> on <paramref name="target"/> with the window's context and
    /// two values, as <see cref="Of{TTarget, TFirst, TSecond}(TTarget, Action{TTarget, TFirst, TSecond}, TFirst,
    /// TSecond)"/>.
    /// </summary>
    public static Command Of<TTarget, TFirst, TSecond>(
        TTarget target, Action<TTarget, UiContext, TFirst, TSecond> handler, TFirst first, TSecond second)
        where TTarget : class
    {
        (long bits, object? reference) = Pair<TFirst, TSecond>.Pack(first, second);
        return new(target, handler, Calls<TTarget, TFirst, TSecond>.WithContext, bits, reference);
    }

    /// <summary>
    /// A command for the app itself, whichever instance runs it: a bridge from an app's own messages,
    /// <c>implicit operator Command(Msg msg) =&gt; Command.ForApp&lt;MyApp, Msg&gt;(Handle, msg)</c>.
    /// </summary>
    public static Command ForApp<TApp, TValue>(Action<TApp, UiContext, TValue> handler, TValue value)
        where TApp : class
    {
        (long bits, object? reference) = Pack(value);
        return new(null, handler, Calls<TApp, TValue>.WithContext, bits, reference);
    }

    /// <summary>
    /// Calls the command. <paramref name="app"/> is the target of a command made by <see cref="ForApp"/>.
    /// The default command does nothing.
    /// </summary>
    public void Invoke(UiContext ui, object app)
    {
        if (_handler == null)
        {
            return;
        }

        _invoke!(_target ?? app, _handler, _value, _reference, ui);
    }

    /// <summary>
    /// The value the command carries, read back as <typeparamref name="TValue"/> (a test, a drop target).
    /// </summary>
    public TValue Value<TValue>()
    {
        if (!RuntimeHelpers.IsReferenceOrContainsReferences<TValue>())
        {
            long bits = _value;
            return Unsafe.As<long, TValue>(ref bits);
        }

        return (TValue)_reference!;
    }

    private static (long Bits, object? Reference) Pack<TValue>(TValue value)
    {
        if (RuntimeHelpers.IsReferenceOrContainsReferences<TValue>())
        {
            if (typeof(TValue).IsValueType)
            {
                throw new ArgumentException(
                    "A command's value is a value type without references, or a reference; "
                        + $"{typeof(TValue).Name} is a struct holding references.");
            }

            return (0, value);
        }

        if (Unsafe.SizeOf<TValue>() > sizeof(long))
        {
            throw new ArgumentException(
                $"A command's value is up to 8 bytes; {typeof(TValue).Name} is {Unsafe.SizeOf<TValue>()}.");
        }

        long bits = 0;
        Unsafe.As<long, TValue>(ref bits) = value;
        return (bits, null);
    }

    // One invoker a shape and type, made once: a command never allocates one.
    private static class Calls<TTarget>
        where TTarget : class
    {
        public static readonly Invoker Plain = static (target, handler, _, _, _) =>
            ((Action<TTarget>)handler)((TTarget)target);

        public static readonly Invoker WithContext = static (target, handler, _, _, ui) =>
            ((Action<TTarget, UiContext>)handler)((TTarget)target, ui);
    }

    private static class Calls<TTarget, TValue>
        where TTarget : class
    {
        public static readonly Invoker Plain = static (target, handler, bits, reference, _) =>
            ((Action<TTarget, TValue>)handler)((TTarget)target, Unpack(bits, reference));

        public static readonly Invoker WithContext = static (target, handler, bits, reference, ui) =>
            ((Action<TTarget, UiContext, TValue>)handler)((TTarget)target, ui, Unpack(bits, reference));

        private static TValue Unpack(long bits, object? reference)
        {
            if (RuntimeHelpers.IsReferenceOrContainsReferences<TValue>())
            {
                return (TValue)reference!;
            }

            return Unsafe.As<long, TValue>(ref bits);
        }
    }

    private static class Calls<TTarget, TFirst, TSecond>
        where TTarget : class
    {
        public static readonly Invoker Plain = static (target, handler, bits, reference, _) =>
        {
            (TFirst first, TSecond second) = Pair<TFirst, TSecond>.Unpack(bits, reference);
            ((Action<TTarget, TFirst, TSecond>)handler)((TTarget)target, first, second);
        };

        public static readonly Invoker WithContext = static (target, handler, bits, reference, ui) =>
        {
            (TFirst first, TSecond second) = Pair<TFirst, TSecond>.Unpack(bits, reference);
            ((Action<TTarget, UiContext, TFirst, TSecond>)handler)((TTarget)target, ui, first, second);
        };
    }

    // Two values in the command's 8 bytes and its reference: two plain values side by side, the first at the start
    // and the second after it, unaligned, so no padding byte (which could be anything) makes two equal commands
    // differ; or a reference in the reference and the other value in the bits.
    private static class Pair<TFirst, TSecond>
    {
        private static readonly bool FirstIsReference = RuntimeHelpers.IsReferenceOrContainsReferences<TFirst>();
        private static readonly bool SecondIsReference = RuntimeHelpers.IsReferenceOrContainsReferences<TSecond>();

        public static (long Bits, object? Reference) Pack(TFirst first, TSecond second)
        {
            if (FirstIsReference && SecondIsReference)
            {
                throw new ArgumentException(
                    $"A command's two values hold one reference at most; {typeof(TFirst).Name} and "
                        + $"{typeof(TSecond).Name} are both references.");
            }

            if (FirstIsReference)
            {
                (long bits, _) = Command.Pack(second);
                return (bits, Command.Pack(first).Reference);
            }

            if (SecondIsReference)
            {
                (long bits, _) = Command.Pack(first);
                return (bits, Command.Pack(second).Reference);
            }

            int size = Unsafe.SizeOf<TFirst>() + Unsafe.SizeOf<TSecond>();
            if (size > sizeof(long))
            {
                throw new ArgumentException(
                    $"A command's two values are up to 8 bytes together; {typeof(TFirst).Name} and "
                        + $"{typeof(TSecond).Name} are {size}.");
            }

            long packed = 0;
            ref byte start = ref Unsafe.As<long, byte>(ref packed);
            Unsafe.WriteUnaligned(ref start, first);
            Unsafe.WriteUnaligned(ref Unsafe.Add(ref start, Unsafe.SizeOf<TFirst>()), second);
            return (packed, null);
        }

        public static (TFirst First, TSecond Second) Unpack(long bits, object? reference)
        {
            if (FirstIsReference)
            {
                return ((TFirst)reference!, Unsafe.As<long, TSecond>(ref bits));
            }

            if (SecondIsReference)
            {
                return (Unsafe.As<long, TFirst>(ref bits), (TSecond)reference!);
            }

            ref byte start = ref Unsafe.As<long, byte>(ref bits);
            return (
                Unsafe.ReadUnaligned<TFirst>(ref start),
                Unsafe.ReadUnaligned<TSecond>(ref Unsafe.Add(ref start, Unsafe.SizeOf<TFirst>())));
        }
    }

    /// <summary>Whether both call the same method of the same page with the same value.</summary>
    public bool Equals(Command other) =>
        ReferenceEquals(_target, other._target) && ReferenceEquals(_handler, other._handler)
        && _value == other._value && ReferenceEquals(_reference, other._reference);

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is Command other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode() =>
        HashCode.Combine(RuntimeHelpers.GetHashCode(_target), RuntimeHelpers.GetHashCode(_handler), _value);

    /// <inheritdoc cref="Equals(Command)"/>
    public static bool operator ==(Command left, Command right) => left.Equals(right);

    /// <summary>Whether they call different methods, or with different values.</summary>
    public static bool operator !=(Command left, Command right) => !left.Equals(right);
}

/// <summary>
/// Makes <c>NameCommand</c> for this method, a <see cref="Command"/> that calls it: a property for a method
/// with no parameters, or one taking a <see cref="UiContext"/>, and a method taking the value for one with a value
/// (after the context, if it takes one). The class must be <c>partial</c>.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class CommandAttribute : Attribute;

/// <summary>
/// An app whose messages are <see cref="Command"/>s: each is called as it comes, and the window renders again.
/// </summary>
public abstract partial class UiApp : UiApp<Command>
{
    /// <inheritdoc/>
    [EditorBrowsable(EditorBrowsableState.Never)]
    protected sealed override void Update(UiContext ui, Command command) => command.Invoke(ui, this);
}
