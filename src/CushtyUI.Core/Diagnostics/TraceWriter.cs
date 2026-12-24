using System.Text;

namespace CushtyUI.Diagnostics;

/// <summary>
/// Writes diagnostic lines from a thread of its own, so the thread that draws never waits on the terminal, a pipe
/// or a file: a line is copied into a ring and written out as it arrives. When the output falls so far behind that
/// the ring is full, lines are dropped and counted, and a line saying how many goes out once it catches up.
/// <see cref="Standard"/> writes to the standard output, waiting up to a second at the process's exit for what it
/// holds. Copying a line in allocates nothing.
/// </summary>
/// <param name="output">Where the lines go.</param>
/// <param name="capacity">The ring's size in bytes.</param>
internal sealed class TraceWriter(Stream output, int capacity)
{
    /// <summary>The ring's size for <see cref="Standard"/>: about 2,000 lines of 128 bytes.</summary>
    public const int StandardCapacity = 256 * 1024;

    private static TraceWriter? s_standard;
    private readonly Stream _output = output;
    private readonly byte[] _ring = new byte[capacity];
    private readonly object _gate = new();
    private readonly AutoResetEvent _arrived = new(false);
    private byte[] _encoded = new byte[256];
    private long _copied; // bytes copied into the ring since the start
    private long _written; // bytes written out since the start
    private int _dropped; // lines dropped and not yet in a notice written out
    private Thread? _thread;

    /// <summary>The writer to the standard output, made at its first use.</summary>
    public static TraceWriter Standard
    {
        get
        {
            if (Volatile.Read(ref s_standard) is { } standard)
            {
                return standard;
            }

            var made = new TraceWriter(Console.OpenStandardOutput(), StandardCapacity);
            if (Interlocked.CompareExchange(ref s_standard, made, null) is { } other)
            {
                return other;
            }

            AppDomain.CurrentDomain.ProcessExit += (_, _) => made.Flush(TimeSpan.FromSeconds(1));
            return made;
        }
    }

    /// <summary>Lines dropped because the ring was full, since the writer was made.</summary>
    public int DroppedLines { get; private set; }

    /// <summary>Copies <paramref name="line"/> and a line break in, to be written out.</summary>
    public void WriteLine(ReadOnlySpan<char> line)
    {
        lock (_gate)
        {
            int length = Encode(line, 0);
            Append(length, newLine: true);
        }
    }

    /// <summary>
    /// Copies <paramref name="text"/> in as it is, a line break at its end included, to be written out.
    /// </summary>
    public void Write(StringBuilder text)
    {
        lock (_gate)
        {
            int length = 0;
            foreach (ReadOnlyMemory<char> chunk in text.GetChunks())
            {
                length = Encode(chunk.Span, length);
            }

            Append(length, newLine: false);
        }
    }

    /// <summary>
    /// Waits until everything copied in before the call is written out, and the notice of any lines dropped, or
    /// <paramref name="timeout"/> passes; returns whether it was.
    /// </summary>
    public bool Flush(TimeSpan timeout)
    {
        long deadline = Environment.TickCount64 + (long)timeout.TotalMilliseconds;
        lock (_gate)
        {
            long target = _copied;
            while (_written < target || _dropped > 0)
            {
                long left = deadline - Environment.TickCount64;
                if (left <= 0)
                {
                    return false;
                }

                Monitor.Wait(_gate, (int)left);
            }

            return true;
        }
    }

    // Encodes into _encoded from offset on, growing it if need be; returns the length encoded so far.
    private int Encode(ReadOnlySpan<char> text, int offset)
    {
        int most = offset + Encoding.UTF8.GetMaxByteCount(text.Length) + 1;
        if (_encoded.Length < most)
        {
            Array.Resize(ref _encoded, Math.Max(most, _encoded.Length * 2));
        }

        return offset + Encoding.UTF8.GetBytes(text, _encoded.AsSpan(offset));
    }

    // Copies the encoded line into the ring, or drops it if it doesn't fit. Called holding _gate.
    private void Append(int length, bool newLine)
    {
        if (newLine)
        {
            _encoded[length++] = (byte)'\n';
        }

        if (length > _ring.Length - (_copied - _written))
        {
            _dropped++;
            DroppedLines++;
            return;
        }

        int at = (int)(_copied % _ring.Length);
        int first = Math.Min(length, _ring.Length - at);
        _encoded.AsSpan(0, first).CopyTo(_ring.AsSpan(at));
        _encoded.AsSpan(first, length - first).CopyTo(_ring);
        _copied += length;
        if (_thread == null)
        {
            _thread = new Thread(WriteOut) { IsBackground = true, Name = "CushtyUI trace" };
            _thread.Start();
        }

        _arrived.Set();
    }

    private void WriteOut()
    {
        while (true)
        {
            _arrived.WaitOne();
            while (true)
            {
                long from, to;
                int dropped;
                lock (_gate)
                {
                    from = _written;
                    to = _copied;
                    dropped = _dropped; // taken off once its notice is out, so Flush waits for it
                }

                if (from == to && dropped == 0)
                {
                    break;
                }

                try
                {
                    WriteRange(from, to);
                    if (dropped > 0)
                    {
                        _output.Write(Encoding.UTF8.GetBytes($"[cushtyui] {dropped} trace lines dropped\n"));
                    }

                    _output.Flush();
                }
                catch (Exception error) when (error is IOException or ObjectDisposedException)
                {
                    // The output closed (a pipe whose reader left, or a stream its owner disposed): drop what is held.
                }

                lock (_gate)
                {
                    _written = to;
                    _dropped -= dropped;
                    Monitor.PulseAll(_gate);
                }
            }
        }
    }

    // Writes the ring's bytes between the two positions, which a copy in can't overwrite until _written moves.
    private void WriteRange(long from, long to)
    {
        while (from < to)
        {
            int at = (int)(from % _ring.Length);
            int count = (int)Math.Min(to - from, _ring.Length - at);
            _output.Write(_ring, at, count);
            from += count;
        }
    }
}
