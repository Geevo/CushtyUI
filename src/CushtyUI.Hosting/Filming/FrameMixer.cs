using CushtyUI.Diagnostics;
using CushtyUI.Scene;

namespace CushtyUI.Hosting.Filming;

/// <summary>
/// Makes a film's frame of one or more pictures: each is brought to the film's size, and what moves between them blurs
/// as a shutter left open would blur it.
/// </summary>
internal sealed class FrameMixer(int width, int height)
{
    private const int Channels = 3;
    private const int RowsAPiece = 32; // what one thread mixes at a time
    private readonly float[] _sum = new float[width * height * Channels];
    private readonly Samples _across = new(width);
    private readonly Samples _down = new(height);
    private readonly RgbaImage _frame = new(width, height);
    private int _pictures;

    /// <summary>
    /// Adds what a picture shows of <paramref name="view"/>, in units of <paramref name="scale"/> of its pixels.
    /// </summary>
    public void Add(RgbaImage picture, RectF view, float scale)
    {
        _across.Take(view.X * scale, view.Width * scale, picture.Width);
        _down.Take(view.Y * scale, view.Height * scale, picture.Height);
        SharedWork.Run((height + RowsAPiece - 1) / RowsAPiece, piece =>
        {
            int end = Math.Min(height, (piece + 1) * RowsAPiece);
            for (int y = piece * RowsAPiece; y < end; y++)
            {
                AddRow(picture, y);
            }
        });
        _pictures++;
    }

    private void AddRow(RgbaImage picture, int y)
    {
        Span<float> row = _sum.AsSpan(y * width * Channels, width * Channels);
        ReadOnlySpan<float> rowShares = _down.SharesOf(y);
        for (int line = 0; line < rowShares.Length; line++)
        {
            if (rowShares[line] == 0)
            {
                continue;
            }

            int start = (_down.First[y] + line) * picture.Width * 4;
            ReadOnlySpan<byte> pixels = picture.Pixels.AsSpan(start, picture.Width * 4);
            AddLine(row, pixels, rowShares[line]);
        }
    }

    private void AddLine(Span<float> row, ReadOnlySpan<byte> pixels, float rowShare)
    {
        for (int x = 0; x < width; x++)
        {
            ReadOnlySpan<float> shares = _across.SharesOf(x);
            int at = _across.First[x] * 4;
            float red = 0, green = 0, blue = 0;
            for (int i = 0; i < shares.Length; i++, at += 4)
            {
                float share = shares[i];
                if (share == 0)
                {
                    continue;
                }

                red += pixels[at] * share;
                green += pixels[at + 1] * share;
                blue += pixels[at + 2] * share;
            }

            row[x * Channels] += red * rowShare;
            row[(x * Channels) + 1] += green * rowShare;
            row[(x * Channels) + 2] += blue * rowShare;
        }
    }

    /// <summary>The frame the pictures since the last one make, opaque. The next begins empty.</summary>
    public RgbaImage Finish()
    {
        float share = 1f / _pictures;
        for (int pixel = 0; pixel < width * height; pixel++)
        {
            for (int channel = 0; channel < Channels; channel++)
            {
                _frame.Pixels[(pixel * 4) + channel] = (byte)((_sum[(pixel * Channels) + channel] * share) + 0.5f);
            }

            _frame.Pixels[(pixel * 4) + 3] = byte.MaxValue;
        }

        Array.Clear(_sum);
        _pictures = 0;
        return _frame;
    }

    // Which of the picture's pixels each of the film's covers along one side, and how much of each it takes: their mean
    // where the picture is the larger, a blend of the nearest two where the camera is closer than the picture's pixels.
    private sealed class Samples(int count)
    {
        private const int Most = 4; // the picture is twice the film's size: 2 of its pixels, and one more at each end
        private readonly float[] _shares = new float[count * Most];
        private int _used;

        public int[] First { get; } = new int[count];

        public ReadOnlySpan<float> SharesOf(int index) => _shares.AsSpan(index * Most, _used);

        public void Take(float from, float length, int pixels)
        {
            float step = length / count;
            float reach = Math.Max(step, 1);
            _used = Math.Min(Most, Math.Min(pixels, (int)MathF.Ceiling(reach) + 1));
            Array.Clear(_shares);
            for (int i = 0; i < count; i++)
            {
                float start = from + ((i + 0.5f) * step) - (reach / 2);
                int first = Math.Clamp((int)MathF.Floor(start), 0, pixels - _used);
                First[i] = first;
                Span<float> shares = _shares.AsSpan(i * Most, _used);
                float total = 0;
                for (int pixel = 0; pixel < _used; pixel++)
                {
                    float left = Math.Max(start, first + pixel);
                    float right = Math.Min(start + reach, first + pixel + 1);
                    shares[pixel] = Math.Max(0, right - left);
                    total += shares[pixel];
                }

                // At the picture's edge part of the reach is past it.
                foreach (ref float share in shares)
                {
                    share /= total;
                }
            }
        }
    }
}
