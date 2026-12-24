using System.Buffers.Binary;

/// <summary>What the remote's keys sound like: the TV's own clicks, one of ours, or nothing.</summary>
public enum ClickSound
{
    Tv,
    Soft,
    Crisp,
    Off,
}

/// <summary>What a click is for, each a little different to the ear.</summary>
public enum ClickKind
{
    Move,
    Press,
    Back,
}

/// <summary>Our own clicks, worked out as sound waves rather than recorded: one a kind, in two styles.</summary>
public static class Clicks
{
    private const int Rate = 48000;
    private const int HeaderLength = 44;

    /// <summary>A click as a WAV file: mono, 16 bits, a few hundredths of a second.</summary>
    public static byte[] Wave(ClickSound sound, ClickKind kind)
    {
        int length = Rate * (sound == ClickSound.Soft ? 90 : 40) / 1000;
        byte[] file = new byte[HeaderLength + (length * 2)];
        WriteHeader(file, length * 2);
        var noise = new Random(7);
        double phase = 0;
        for (int i = 0; i < length; i++)
        {
            double time = (double)i / Rate;
            double sample = sound == ClickSound.Soft ? Soft(kind, time, ref phase) : Crisp(kind, time, noise);
            double fade = Math.Min(1, (length - i) / (Rate * 0.004)); // to silence, so its end isn't a click of its own
            BinaryPrimitives.WriteInt16LittleEndian(
                file.AsSpan(HeaderLength + (i * 2)), (short)(Math.Clamp(sample * fade, -1, 1) * short.MaxValue));
        }

        return file;
    }

    // A drop: one low note that falls as it fades.
    private static double Soft(ClickKind kind, double time, ref double phase)
    {
        (double from, double to, double loudness) = kind switch
        {
            ClickKind.Press => (430, 620, 0.55), // the one that rises: something opens
            ClickKind.Back => (420, 240, 0.5),
            _ => (520, 400, 0.38),
        };
        double pitch = to + ((from - to) * Math.Exp(-time / 0.012));
        phase += Math.Tau * pitch / Rate;
        double rise = Math.Min(1, time / 0.002);
        return loudness * rise * Math.Exp(-time / 0.018) * Math.Sin(phase);
    }

    // A switch: a touch of noise, then a short ring over a shorter knock.
    private static double Crisp(ClickKind kind, double time, Random noise)
    {
        (double ring, double knock, double loudness) = kind switch
        {
            ClickKind.Press => (1700, 340, 0.6),
            ClickKind.Back => (1250, 260, 0.5),
            _ => (2300, 480, 0.36),
        };
        double tick = ((noise.NextDouble() * 2) - 1) * Math.Exp(-time / 0.0008);
        double body = Math.Sin(Math.Tau * ring * time) * Math.Exp(-time / 0.0035);
        double under = Math.Sin(Math.Tau * knock * time) * Math.Exp(-time / 0.007);
        return loudness * ((0.35 * tick) + (0.5 * body) + (0.6 * under));
    }

    private static void WriteHeader(Span<byte> file, int dataLength)
    {
        "RIFF"u8.CopyTo(file);
        BinaryPrimitives.WriteInt32LittleEndian(file[4..], HeaderLength - 8 + dataLength);
        "WAVEfmt "u8.CopyTo(file[8..]);
        BinaryPrimitives.WriteInt32LittleEndian(file[16..], 16);
        BinaryPrimitives.WriteInt16LittleEndian(file[20..], 1); // plain samples
        BinaryPrimitives.WriteInt16LittleEndian(file[22..], 1); // one channel
        BinaryPrimitives.WriteInt32LittleEndian(file[24..], Rate);
        BinaryPrimitives.WriteInt32LittleEndian(file[28..], Rate * 2);
        BinaryPrimitives.WriteInt16LittleEndian(file[32..], 2);
        BinaryPrimitives.WriteInt16LittleEndian(file[34..], 16);
        "data"u8.CopyTo(file[36..]);
        BinaryPrimitives.WriteInt32LittleEndian(file[40..], dataLength);
    }
}
