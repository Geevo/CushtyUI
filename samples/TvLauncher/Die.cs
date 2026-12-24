/// <summary>
/// A processor seen from above, drawn once: two rows of cores with the cache and its buses between them, and memory and
/// pads round the edge. As on a real one every core is the same, and those below are the ones above turned over.
/// </summary>
public sealed class Die
{
    public const float CoreWidth = 192;
    public const float CoreHeight = 172;
    public const int CoreColumns = 4;
    public const int CoreRows = 2;
    public const int PartsAcross = 2;
    public const int PartsDown = 2;

    private const int Density = 2; // the picture's pixels in each of the screen's units
    private const int Width = 960 * Density;
    private const int Height = 540 * Density;
    private const int CoreAcross = (int)CoreWidth * Density;
    private const int CoreDown = (int)CoreHeight * Density;
    private const int Seam = 3;
    private const int SmallestUnit = 34;
    private const int Seed = 4004;

    private readonly byte[] _pixels = new byte[Width * Height * 4];
    private readonly Random _random = new(Seed);

    private Die()
    {
    }

    private enum Pattern
    {
        Memory,   // a fine even grid, in banks
        Logic,    // small cells of every brightness
        DataPath, // long rows, broken here and there
    }

    /// <summary>The whole of it, clear enough to take the colour under it.</summary>
    public required ImageSource Picture { get; init; }

    /// <summary>The transistors that light in each part of a core, a row at a time.</summary>
    public required IReadOnlyList<ImageSource> Sparks { get; init; }

    /// <summary>Where a core is on the screen.</summary>
    public static (float X, float Y) CoreAt(int column, int row) =>
        (64 + (column * (CoreWidth + 21.33f)), row == 0 ? 26 : 540 - 26 - CoreHeight);

    /// <summary>Draws one; it takes a moment, so not on the app's own thread.</summary>
    public static Die Draw()
    {
        var drawing = new Die { Picture = null!, Sparks = [] };
        drawing.DrawAll();
        return new Die
        {
            Picture = ImageSource.FromPixels(Width, Height, drawing._pixels, Density),
            Sparks = [.. Enumerable.Range(0, PartsAcross * PartsDown).Select(drawing.DrawSparks)],
        };
    }

    private void DrawAll()
    {
        Pads();
        MemoryPorts();
        Cache();
        (float left, float top) = CoreAt(0, 0);
        int coreLeft = (int)(left * Density), coreTop = (int)(top * Density);
        Split(coreLeft, coreTop, CoreAcross, CoreDown, 0);
        for (int row = 0; row < CoreRows; row++)
        {
            for (int column = 0; column < CoreColumns; column++)
            {
                (float x, float y) = CoreAt(column, row);
                CopyCore(coreLeft, coreTop, (int)(x * Density), (int)(y * Density), turnedOver: row == 1);
            }
        }
    }

    private void CopyCore(int fromX, int fromY, int toX, int toY, bool turnedOver)
    {
        if (fromX == toX && fromY == toY)
        {
            return;
        }

        for (int line = 0; line < CoreDown; line++)
        {
            int target = toY + (turnedOver ? CoreDown - 1 - line : line);
            _pixels.AsSpan(At(fromX, fromY + line), CoreAcross * 4).CopyTo(_pixels.AsSpan(At(toX, target)));
        }
    }

    // Halved again and again, never evenly, into the core's units.
    private void Split(int x, int y, int width, int height, int depth)
    {
        bool across = width > height;
        int length = across ? width : height;
        if (length < SmallestUnit * 2 || (depth > 4 && _random.NextSingle() < 0.35f))
        {
            Unit(x, y, width - Seam, height - Seam);
            return;
        }

        int first = (int)(length * (0.32f + (0.36f * _random.NextSingle())));
        if (across)
        {
            Split(x, y, first, height, depth + 1);
            Split(x + first, y, width - first, height, depth + 1);
        }
        else
        {
            Split(x, y, width, first, depth + 1);
            Split(x, y + first, width, height - first, depth + 1);
        }
    }

    private void Unit(int x, int y, int width, int height)
    {
        Pattern pattern = _random.NextSingle() switch
        {
            < 0.36f => Pattern.Memory,
            < 0.78f => Pattern.Logic,
            _ => Pattern.DataPath,
        };
        Fill(x, y, width, height, pattern, 0.10f + (0.16f * _random.NextSingle()), Sheen());
    }

    // The faint colours a bare chip has, as the light catches it.
    private ColorF Sheen() => _random.Next(5) switch
    {
        0 => ColorF.FromRgb(0xBFE9FF),
        1 => ColorF.FromRgb(0xE2CCFF),
        2 => ColorF.FromRgb(0xFFE6BF),
        3 => ColorF.FromRgb(0xC8FFE9),
        _ => ColorF.FromRgb(0xFFFFFF),
    };

    private void Fill(int x, int y, int width, int height, Pattern pattern, float strength, ColorF sheen)
    {
        const int Bank = 30;
        for (int line = 0; line < height; line++)
        {
            float rowStrength = 0.4f + (0.6f * _random.NextSingle());
            float run = 1;
            for (int column = 0; column < width; column++)
            {
                float share;
                switch (pattern)
                {
                    case Pattern.Memory:
                        bool gap = line % Bank < 2 || column % (Bank * 2) < 3;
                        share = gap ? 0.15f : (line % 3 == 0 ? 0.45f : 0.8f) * (column % 4 == 0 ? 0.55f : 1);
                        break;
                    case Pattern.DataPath:
                        run = _random.Next(40) == 0 ? 0.3f + (0.9f * _random.NextSingle()) : run;
                        share = line % 4 < 2 ? rowStrength * run : 0.25f;
                        break;
                    default:
                        run = column % 3 == 0 ? _random.NextSingle() : run;
                        share = line % 3 == 2 ? 0.25f : 0.2f + (1.1f * run * run);
                        break;
                }

                bool edge = line == 0 || column == 0;
                Put(x + column, y + line, sheen, strength * (edge ? 1.5f : share));
            }
        }
    }

    private void Cache()
    {
        const int Slices = 8;
        (float left, float top) = CoreAt(0, 0);
        (float right, float below) = CoreAt(CoreColumns - 1, 1);
        int x = (int)(left * Density), width = (int)((right + CoreWidth) * Density) - x;
        int first = (int)((top + CoreHeight) * Density), end = (int)(below * Density);
        int middle = (first + end) / 2, slice = width / Slices;
        for (int index = 0; index < Slices; index++)
        {
            int at = x + (index * slice);
            Fill(at, first + 34, slice - 8, middle - first - 50, Pattern.Memory, 0.17f, ColorF.FromRgb(0xD6E6FF));
            Fill(at, middle + 16, slice - 8, end - middle - 50, Pattern.Memory, 0.17f, ColorF.FromRgb(0xD6E6FF));
        }

        // The buses: bundles of wires the length of the chip, over, through and under the cache.
        foreach (int bus in (ReadOnlySpan<int>)[first + 8, middle - 10, end - 28])
        {
            for (int wire = 0; wire < 5; wire++)
            {
                Line(x, bus + (wire * 4), width, 0.2f);
            }
        }
    }

    private void Line(int x, int y, int width, float strength)
    {
        for (int column = 0; column < width; column++)
        {
            Put(x + column, y, ColorF.FromRgb(0xFFFFFF), strength);
        }
    }

    private void MemoryPorts()
    {
        const int Port = 116;
        for (int y = 58; y + Port < Height - 40; y += Port + 6)
        {
            Fill(52, y, 60, Port, Pattern.DataPath, 0.17f, ColorF.FromRgb(0xFFE6BF));
            Fill(Width - 112, y, 60, Port, Pattern.DataPath, 0.17f, ColorF.FromRgb(0xFFE6BF));
        }
    }

    private void Pads()
    {
        const int Pitch = 30, Long = 18, Wide = 18;
        for (int x = 20; x < Width - Pitch; x += Pitch)
        {
            Pad(x, 14, Wide, Long);
            Pad(x, Height - 14 - Long, Wide, Long);
        }

        for (int y = 20 + Pitch; y < Height - (Pitch * 2); y += Pitch)
        {
            Pad(18, y, Long, Wide);
            Pad(Width - 18 - Long, y, Long, Wide);
        }
    }

    private void Pad(int x, int y, int width, int height)
    {
        for (int line = 0; line < height; line++)
        {
            for (int column = 0; column < width; column++)
            {
                bool rim = line < 2 || column < 2 || line >= height - 2 || column >= width - 2;
                Put(x + column, y + line, ColorF.FromRgb(0xFFD9A0), rim ? 0.24f : 0.1f);
            }
        }
    }

    // Points of light over one part of a core, more of them together in some places than in others.
    private ImageSource DrawSparks(int part)
    {
        const int Across = CoreAcross / PartsAcross, Down = CoreDown / PartsDown, Clusters = 9, InEach = 26;
        byte[] pixels = new byte[Across * Down * 4];
        var random = new Random(Seed + part);
        for (int cluster = 0; cluster < Clusters; cluster++)
        {
            int left = random.Next(Across - 60), top = random.Next(Down - 40);
            for (int spark = 0; spark < InEach; spark++)
            {
                int x = left + (random.Next(20) * 3), y = top + (random.Next(13) * 3);
                byte strength = (byte)(90 + random.Next(166));
                for (int dot = 0; dot < 4; dot++)
                {
                    int at = (((y + (dot / 2)) * Across) + x + (dot % 2)) * 4;
                    pixels.AsSpan(at, 3).Fill(255);
                    pixels[at + 3] = strength;
                }
            }
        }

        return ImageSource.FromPixels(Across, Down, pixels, Density);
    }

    private static int At(int x, int y) => ((y * Width) + x) * 4;

    private void Put(int x, int y, ColorF color, float strength)
    {
        Span<byte> pixel = _pixels.AsSpan(At(x, y), 4);
        pixel[0] = (byte)(color.R * 255);
        pixel[1] = (byte)(color.G * 255);
        pixel[2] = (byte)(color.B * 255);
        pixel[3] = (byte)(Math.Clamp(strength, 0, 1) * 255);
    }
}
