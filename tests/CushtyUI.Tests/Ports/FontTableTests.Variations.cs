using System.Buffers.Binary;
using CushtyUI.Text.Fonts;
using FreeType = CushtyUI.Tests.Ports.Oracle.FreeTypeTables;

namespace CushtyUI.Tests.Ports;

/// <summary>
/// Variable fonts against FreeType: their axes and named instances, design coordinates normalised through avar,
/// and glyphs loaded at points of the design space.
/// </summary>
public partial class FontTableTests
{
    // FreeType's FT_FACE_FLAG_VARIATION.
    private const long VariationFlag = 1 << 15;

    private const long One = 0x10000;

    private static readonly string[] WindowsVariableFonts =
    [
        "bahnschrift.ttf", "CascadiaCode.ttf", "CascadiaMono.ttf", "SegUIVar.ttf", "SitkaVF.ttf", "SitkaVF-Italic.ttf",
    ];

    private static readonly string[] SystemVariableFonts =
    [
        "google-noto-vf/NotoSans[wght].ttf",
        "google-noto-vf/NotoSansArabic[wght].ttf",
        "vazirmatn-vf-fonts/Vazirmatn[wght].ttf",
    ];

    private static readonly Lazy<Font[]> VariableFonts = new(LoadVariableFonts);

    private static Font[] LoadVariableFonts()
    {
        var fonts = new List<Font>();
        string folder = OperatingSystem.IsWindows()
            ? Environment.GetFolderPath(Environment.SpecialFolder.Fonts)
            : "/usr/share/fonts";
        foreach (string file in OperatingSystem.IsWindows() ? WindowsVariableFonts : SystemVariableFonts)
        {
            string path = Path.Combine(folder, file);
            if (File.Exists(path))
            {
                fonts.Add(new Font(Path.GetFileName(file), File.ReadAllBytes(path)));
            }
        }

        return [.. fonts];
    }

    /// <summary>
    /// The points of a face's design space to compare at: each axis at its least, default and greatest value,
    /// past either end and at values between, the others at their defaults; every named instance; and every axis
    /// a third of the way and two thirds of the way to its least and greatest value at once.
    /// </summary>
    private static List<long[]> DesignPoints(IReadOnlyList<FontVariationAxis> axes, FontVariations variations)
    {
        long[] defaults = new long[axes.Count];
        for (int axis = 0; axis < axes.Count; axis++)
        {
            defaults[axis] = axes[axis].Default;
        }

        var points = new List<long[]>();
        for (int axis = 0; axis < axes.Count; axis++)
        {
            FontVariationAxis range = axes[axis];
            long below = range.Default - range.Minimum;
            long above = range.Maximum - range.Default;
            long[] values =
            [
                range.Minimum, range.Default, range.Maximum, range.Minimum - One, range.Maximum + One,
                range.Minimum + (below / 3), range.Default - (below / 7), range.Default + (above / 2),
                range.Default + (above / 5) + 1, range.Maximum - (above / 11),
            ];
            foreach (long value in values)
            {
                long[] point = (long[])defaults.Clone();
                point[axis] = value;
                points.Add(point);
            }
        }

        foreach (FontNamedInstance instance in variations.NamedInstances)
        {
            points.Add([.. instance.Coordinates]);
        }

        foreach (int sixths in (int[])[2, 4, -2, -4])
        {
            long[] point = new long[axes.Count];
            for (int axis = 0; axis < axes.Count; axis++)
            {
                FontVariationAxis range = axes[axis];
                long span = sixths > 0 ? range.Maximum - range.Default : range.Default - range.Minimum;
                point[axis] = range.Default + (Math.Sign(sixths) * (span * Math.Abs(sixths) / 6));
            }

            points.Add(point);
        }

        return points;
    }

    private static string Point(long[] point)
    {
        return string.Join(", ", point.Select(value => $"{value / (double)One:0.###}"));
    }

    /// <summary>
    /// The axes and named instances of every variable face as FreeType's FT_Get_MM_Var gives them, and of every
    /// face the same error where it has none.
    /// </summary>
    [Test]
    public async Task VariationAxesAndInstancesAreFreeTypes()
    {
        Oracle.Require();
        var differences = new Differences("variation axes and instances, the port against FreeType", shown: 40);
        int axesCompared = 0;
        int instancesCompared = 0;
        foreach (Font font in AllFonts.Value.Concat(VariableFonts.Value).DistinctBy(font => font.Name))
        {
            using FreeType.Face? oracle = FreeType.Face.Open(font.Data, 0, out _);
            FontFace? port = FontFace.Open(font.Data, 0, out _);
            if (oracle == null || port == null)
            {
                continue;
            }

            FontVariations? variations = CompareVariations(differences, font.Name, port, oracle);
            axesCompared += variations?.Axes.Count ?? 0;
            instancesCompared += variations?.NamedInstances.Count ?? 0;
        }

        Console.WriteLine($"Variations: {axesCompared} axes, {instancesCompared} named instances");
        differences.AssertNone();
        await Assert.That(axesCompared).IsGreaterThan(0);
    }

    /// <summary>
    /// A face's axes and named instances as the port and FreeType give them, or the same error; the port's where
    /// both give them.
    /// </summary>
    private static FontVariations? CompareVariations(
        Differences differences, string name, FontFace port, FreeType.Face oracle)
    {
        FontVariations? variations = port.GetVariations(out FontError error);
        int oracleError = oracle.Variations(out FreeType.Axis[] axes, out FreeType.NamedInstance[] instances);
        differences.Compare($"{name} variations (port {error}, FreeType 0x{oracleError:X2})",
            error == FontError.None, oracleError == 0);
        if (variations == null || oracleError != 0)
        {
            return null;
        }

        var portAxes = variations.Axes
            .Select(axis => new FreeType.Axis(
                axis.Tag, axis.Minimum, axis.Default, axis.Maximum, axis.NameId, axis.Flags))
            .ToArray();
        differences.Compare<string, FreeType.Axis>($"{name} axes", portAxes, axes);
        differences.Compare($"{name} named instances", variations.NamedInstances.Count, instances.Length);
        for (int i = 0; i < Math.Min(instances.Length, variations.NamedInstances.Count); i++)
        {
            FontNamedInstance instance = variations.NamedInstances[i];
            differences.Compare(
                $"{name} instance {i} names",
                ((uint)instance.StyleNameId, (uint)instance.PostScriptNameId),
                (instances[i].StyleNameId, instances[i].PostScriptNameId));
            differences.Compare<string, long>(
                $"{name} instance {i} coordinates", [.. instance.Coordinates], instances[i].Coordinates);
        }

        return variations;
    }

    /// <summary>
    /// Design coordinates set on each variable face as FreeType's FT_Set_Var_Design_Coordinates sets them, at
    /// every point <see cref="DesignPoints"/> gives and with fewer coordinates than axes and none: the same error,
    /// the same variation flag, and the same design and normalised coordinates read back.
    /// </summary>
    [Test]
    public async Task DesignCoordinatesNormaliseAsFreeTypesDo()
    {
        Oracle.Require();
        var differences = new Differences("design coordinates, the port against FreeType", shown: 40);
        int pointsCompared = 0;
        foreach (Font font in VariableFonts.Value)
        {
            using FreeType.Face? oracle = FreeType.Face.Open(font.Data, 0, out _);
            FontFace? port = FontFace.Open(font.Data, 0, out _);
            FontVariations? variations = port?.GetVariations(out _);
            if (oracle == null || port == null || variations == null)
            {
                differences.Compare($"{font.Name} opened with variations", false, true);
                continue;
            }

            // Read back before any are set, which picks the default instance.
            CompareCoordinates(differences, $"{font.Name} before any are set", port, oracle, variations.Axes.Count);
            List<long[]> points = DesignPoints(variations.Axes, variations);
            points.Add([]);
            points.Add([variations.Axes[0].Maximum]);
            points.Add([variations.Axes[0].Default]);
            points.Add([]);
            foreach (long[] point in points)
            {
                string at = $"{font.Name} at ({Point(point)})";
                FontError error = port.SetDesignCoordinates(point);
                int oracleError = oracle.SetDesign(point);
                differences.Compare($"{at} set (port {error}, FreeType 0x{oracleError:X2})",
                    error == FontError.None, oracleError == 0);
                differences.Compare(
                    $"{at} variation flag",
                    (port.FaceFlags & FontFaceFlags.Variation) != 0,
                    (oracle.FaceFlags & VariationFlag) != 0);
                CompareCoordinates(differences, at, port, oracle, variations.Axes.Count);
                pointsCompared++;
            }
        }

        Console.WriteLine($"Design coordinates: {pointsCompared} points");
        differences.AssertNone();
        await Assert.That(pointsCompared).IsGreaterThan(0);
    }

    private static void CompareCoordinates(
        Differences differences, string at, FontFace port, FreeType.Face oracle, int axisCount)
    {
        // The normalised ones one past the axes, to see it filled with 0 as FreeType fills it; FreeType's
        // TT_Get_Var_Design reads a default past the axes for a design one, from memory that isn't an axis.
        long[] design = new long[axisCount];
        long[] oracleDesign = new long[axisCount];
        long[] normalized = new long[axisCount + 1];
        long[] oracleNormalized = new long[axisCount + 1];
        FontError error = port.GetDesignCoordinates(design);
        int oracleError = oracle.GetDesign(oracleDesign);
        differences.Compare($"{at} design read (port {error}, FreeType 0x{oracleError:X2})",
            error == FontError.None, oracleError == 0);
        differences.Compare<string, long>($"{at} design", design, oracleDesign);
        error = port.GetNormalizedCoordinates(normalized);
        oracleError = oracle.GetNormalized(oracleNormalized);
        differences.Compare($"{at} normalised read (port {error}, FreeType 0x{oracleError:X2})",
            error == FontError.None, oracleError == 0);
        differences.Compare<string, long>($"{at} normalised", normalized, oracleNormalized);
    }

    /// <summary>
    /// A copy of a font with the table <paramref name="tag"/> replaced by <paramref name="table"/>, put at the end
    /// of the file: the directory's entry moved to it, its checksum left, as FreeType doesn't check one.
    /// </summary>
    private static byte[] WithTable(byte[] file, string tag, byte[] table)
    {
        int start = (file.Length + 3) & ~3;
        byte[] changed = new byte[start + table.Length];
        file.CopyTo(changed, 0);
        table.CopyTo(changed, start);
        int tables = BinaryPrimitives.ReadUInt16BigEndian(file.AsSpan(4));
        for (int i = 0; i < tables; i++)
        {
            int entry = 12 + (16 * i);
            if (System.Text.Encoding.ASCII.GetString(file, entry, 4) == tag)
            {
                BinaryPrimitives.WriteUInt32BigEndian(changed.AsSpan(entry + 8), (uint)start);
                BinaryPrimitives.WriteUInt32BigEndian(changed.AsSpan(entry + 12), (uint)table.Length);
                return changed;
            }
        }

        throw new InvalidOperationException($"no {tag} table");
    }

    /// <summary>
    /// Bahnschrift, whose axes are weight and width, with its avar made version 2: its own segment maps, then an
    /// item variation store that moves each axis by the other, and, where <paramref name="axisMap"/> says, an
    /// axis map that swaps which item each axis takes. No font of the system's has one.
    /// </summary>
    private static byte[] WithAxisVariationStore(byte[] bahnschrift, bool axisMap)
    {
        int avar = TableAt(bahnschrift, "avar");
        var table = new List<byte>();
        void Short(int value)
        {
            table.Add((byte)(value >> 8));
            table.Add((byte)value);
        }

        void Long(long value)
        {
            Short((int)(value >> 16));
            Short((int)value);
        }

        Long(0x00020000);
        Long(2);
        int at = avar + 8;
        for (int axis = 0; axis < 2; axis++)
        {
            int pairs = BinaryPrimitives.ReadUInt16BigEndian(bahnschrift.AsSpan(at));
            table.AddRange(bahnschrift.AsSpan(at, 2 + (4 * pairs)).ToArray());
            at += 2 + (4 * pairs);
        }

        int offsets = table.Count;
        Long(0);
        Long(0);
        int map = table.Count;
        if (axisMap)
        {
            // Format 0, one byte an entry, one bit of inner index: weight takes item 1, width item 0.
            table.AddRange([0, 0x00, 0, 2, 1, 0]);
        }

        int store = table.Count;
        Short(1);
        Long(8 + 4);
        Short(1);
        Long(8 + 4 + 4 + (2 * 2 * 6));

        // Regions: weight's upper half; width's lower half.
        Short(2);
        Short(2);
        foreach (int value in (int[])[0, 0x4000, 0x4000, 0, 0, 0, 0, 0, 0, -0x4000, -0x4000, 0])
        {
            Short(value);
        }

        // Two items, the first region's deltas in words, the second's in bytes.
        Short(2);
        Short(1);
        Short(2);
        Short(0);
        Short(1);
        Short(-2000);
        table.Add(50);
        Short(1500);
        table.Add(unchecked((byte)-100));
        byte[] bytes = [.. table];
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(offsets), axisMap ? (uint)map : 0);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(offsets + 4), (uint)store);
        return WithTable(bahnschrift, "avar", bytes);
    }

    /// <summary>
    /// avar 2's item variation store, with an axis map and without, normalises as FreeType's does: no font of the
    /// system's has one, so Bahnschrift is given one.
    /// </summary>
    [Test]
    public async Task AnAxisVariationStoreNormalisesAsFreeTypesDoes()
    {
        Oracle.Require();
        string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "bahnschrift.ttf");
        if (!OperatingSystem.IsWindows() || !File.Exists(path))
        {
            return;
        }

        var differences = new Differences("avar 2, the port against FreeType", shown: 40);
        byte[] bahnschrift = File.ReadAllBytes(path);
        int moved = 0;
        foreach (bool axisMap in (bool[])[false, true])
        {
            byte[] data = WithAxisVariationStore(bahnschrift, axisMap);
            using FreeType.Face oracle = FreeType.Face.Open(data, 0, out _)!;
            FontFace port = FontFace.Open(data, 0, out _)!;
            FontVariations variations = port.GetVariations(out _)!;
            using FreeType.Face plain = FreeType.Face.Open(bahnschrift, 0, out _)!;
            foreach (long[] point in DesignPoints(variations.Axes, variations))
            {
                string at = $"axis map {axisMap} at ({Point(point)})";
                FontError error = port.SetDesignCoordinates(point);
                int oracleError = oracle.SetDesign(point);
                differences.Compare($"{at} set (port {error}, FreeType 0x{oracleError:X2})",
                    error == FontError.None, oracleError == 0);
                CompareCoordinates(differences, at, port, oracle, variations.Axes.Count);
                long[] normalized = new long[2];
                long[] unmoved = new long[2];
                oracle.GetNormalized(normalized);
                plain.SetDesign(point);
                plain.GetNormalized(unmoved);
                moved += normalized.SequenceEqual(unmoved) ? 0 : 1;
            }
        }

        Console.WriteLine($"avar 2: {differences.Compared} compared, {moved} points the store moved");
        differences.AssertNone();
        await Assert.That(moved).IsGreaterThan(10);
    }

    /// <summary>A copy of a font whose directory misnames table <paramref name="tag"/>, so it isn't found.</summary>
    private static byte[] WithoutTable(byte[] file, string tag)
    {
        byte[] changed = (byte[])file.Clone();
        int tables = BinaryPrimitives.ReadUInt16BigEndian(file.AsSpan(4));
        for (int i = 0; i < tables; i++)
        {
            int entry = 12 + (16 * i);
            if (System.Text.Encoding.ASCII.GetString(file, entry, 4) == tag)
            {
                changed[entry + 3] ^= 0x20;
                return changed;
            }
        }

        throw new InvalidOperationException($"no {tag} table");
    }

    /// <summary>
    /// Every glyph of a variable font at every point <see cref="DesignPoints"/> gives, loaded by both after both
    /// are set to it, compared as <see cref="OutlinesAreFreeTypes"/> compares them.
    /// </summary>
    private static void CompareVariedGlyphs(
        Differences differences, Tally tally, string name, byte[] data, ref int moved)
    {
        using FreeType.Face? oracle = FreeType.Face.Open(data, 0, out _);
        FontFace? port = FontFace.Open(data, 0, out _);
        FontVariations? variations = port?.GetVariations(out _);
        if (oracle == null || port == null || variations == null)
        {
            differences.Compare($"{name} opened with variations", false, true);
            return;
        }

        tally.Files.Add(name);
        var outline = new FontGlyphOutline();
        var oracleOutline = new OracleOutline();
        FontFace unvaried = FontFace.Open(data, 0, out _)!;
        var unvariedOutline = new FontGlyphOutline();
        foreach (long[] point in DesignPoints(variations.Axes, variations))
        {
            string at = $"{name} at ({Point(point)})";
            port.SetDesignCoordinates(point);
            oracle.SetDesign(point);
            tally.Faces++;
            for (uint glyph = 0; glyph <= port.GlyphCount; glyph++)
            {
                CompareGlyph(differences, at, port, oracle, glyph, outline, oracleOutline);
                tally.Glyphs++;
                unvaried.LoadGlyph(glyph, unvariedOutline);
                bool same = outline.X.SequenceEqual(unvariedOutline.X) && outline.Y.SequenceEqual(unvariedOutline.Y)
                    && outline.HorizontalAdvance == unvariedOutline.HorizontalAdvance;
                moved += same ? 0 : 1;
            }
        }
    }

    /// <summary>
    /// Every glyph of every variable font loads as FreeType loads it at points across the design space: the same
    /// points, moved by gvar's deltas, the same bearings and box, and the same advances, from HVAR.
    /// </summary>
    [Test]
    public async Task VariedOutlinesAreFreeTypes()
    {
        Oracle.Require();
        var differences = new Differences("varied outlines, the port against FreeType", shown: 40);
        var tally = new Tally();
        int moved = 0;
        foreach (Font font in VariableFonts.Value)
        {
            CompareVariedGlyphs(differences, tally, font.Name, font.Data, ref moved);
        }

        Console.WriteLine(
            $"Varied outlines: {tally.Files.Count} fonts, {tally.Faces} points, {tally.Glyphs} glyphs, {moved} moved");
        differences.AssertNone();
        await Assert.That(moved).IsGreaterThan(1000);
    }

    /// <summary>
    /// The variable fonts with HVAR hidden, so that gvar's phantom points give each glyph's advance and linear
    /// advance, as FreeType then takes them: every glyph at every point compared whole.
    /// </summary>
    [Test]
    public async Task PhantomPointsVaryAdvancesAsFreeTypesDo()
    {
        Oracle.Require();
        var differences = new Differences("advances from phantom points, the port against FreeType", shown: 40);
        var tally = new Tally();
        int moved = 0;
        foreach (Font font in VariableFonts.Value)
        {
            byte[] data = WithoutTable(font.Data, "HVAR");
            CompareVariedGlyphs(differences, tally, $"{font.Name} without HVAR", data, ref moved);
        }

        Console.WriteLine(
            $"Phantom points: {tally.Files.Count} fonts, {tally.Faces} points, {tally.Glyphs} glyphs, {moved} moved");
        differences.AssertNone();
        await Assert.That(moved).IsGreaterThan(1000);
    }

    /// <summary>
    /// Loading every glyph of a variable face set away from its default allocates nothing once the outline has
    /// held each glyph once, its deltas and points included.
    /// </summary>
    [Test]
    [NotInParallel]
    public async Task LoadingVariedGlyphsAllocatesNothingOnceWarm()
    {
        if (VariableFonts.Value.Length == 0)
        {
            return;
        }

        FontFace face = FontFace.Open(VariableFonts.Value[0].Data, 0, out _)!;
        FontVariations variations = face.GetVariations(out _)!;
        long[] point = new long[variations.Axes.Count];
        for (int axis = 0; axis < point.Length; axis++)
        {
            FontVariationAxis range = variations.Axes[axis];
            point[axis] = range.Default + ((range.Maximum - range.Default) * 2 / 3);
        }

        await Assert.That(face.SetDesignCoordinates(point)).IsEqualTo(FontError.None);
        await Assert.That((face.FaceFlags & FontFaceFlags.Variation) != 0).IsTrue();
        var outline = new FontGlyphOutline();
        long warm = ReadAll(face, outline);

        long sum;
        long allocated;
        using (NoGc.Region())
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            sum = ReadAll(face, outline);
            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        }

        await Assert.That(sum).IsEqualTo(warm);
        await Allocations.AssertNone(allocated);
    }

    /// <summary>
    /// A copy of a variable font with one to four bytes changed in its fvar, avar, gvar or HVAR, most often near
    /// the table's start where its counts and offsets are.
    /// </summary>
    private static byte[] DamageVariations(byte[] file, Random random)
    {
        string[] tags = ["fvar", "avar", "gvar", "HVAR"];
        byte[] damaged = (byte[])file.Clone();
        int changes = random.Next(1, 5);
        for (int change = 0; change < changes; change++)
        {
            string tag = tags[random.Next(tags.Length)];
            int tables = BinaryPrimitives.ReadUInt16BigEndian(file.AsSpan(4));
            for (int i = 0; i < tables; i++)
            {
                int entry = 12 + (16 * i);
                if (System.Text.Encoding.ASCII.GetString(file, entry, 4) != tag)
                {
                    continue;
                }

                long start = BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(entry + 8));
                long length = BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(entry + 12));
                long within = random.Next(2) == 0 ? Math.Min(length, 64) : length;
                long at = start + (long)(random.NextDouble() * within);
                damaged[at] = random.Next(4) switch
                {
                    0 => 0,
                    1 => 0xFF,
                    2 => (byte)(damaged[at] ^ (1 << random.Next(8))),
                    _ => (byte)random.Next(256),
                };
            }
        }

        return damaged;
    }

    /// <summary>
    /// Variable fonts damaged in their variation tables, the same damage each run: the same axes and instances or
    /// the same error, coordinates set or refused alike, and every glyph loaded alike at two points.
    /// </summary>
    [Test]
    public async Task DamagedVariationTablesReadAsFreeTypeReadsThem()
    {
        Oracle.Require();
        var differences = new Differences("damaged variation tables, the port against FreeType", shown: 40);
        var random = new Random(31);
        int copies = 0;
        int glyphs = 0;
        int refused = 0;
        int refusedGlyphs = 0;
        var outline = new FontGlyphOutline();
        var oracleOutline = new OracleOutline();
        Font[] damagedFonts = [.. VariableFonts.Value.Where(font => font.Name is "bahnschrift.ttf" or "SitkaVF.ttf")];
        if (damagedFonts.Length == 0)
        {
            Skip.Test("no Bahnschrift or Sitka to damage");
        }

        foreach (Font font in damagedFonts)
        {
            for (int copy = 0; copy < 300; copy++)
            {
                byte[] damaged = DamageVariations(font.Data, random);
                string name = $"{font.Name} damaged {copy}";
                using FreeType.Face? oracle = FreeType.Face.Open(damaged, 0, out int oracleError);
                FontFace? port = FontFace.Open(damaged, 0, out FontError error);
                differences.Compare(
                    $"{name} opened (port {error}, FreeType {oracleError})", port != null, oracle != null);
                if (port == null || oracle == null)
                {
                    continue;
                }

                copies++;
                FontVariations? variations = CompareVariations(differences, name, port, oracle);
                if (variations == null)
                {
                    refused++;
                    continue;
                }

                foreach (int thirds in (int[])[2, -1])
                {
                    long[] point = new long[variations.Axes.Count];
                    for (int axis = 0; axis < point.Length; axis++)
                    {
                        FontVariationAxis range = variations.Axes[axis];
                        long span = thirds > 0 ? range.Maximum - range.Default : range.Default - range.Minimum;
                        point[axis] = range.Default + (span * thirds / 3);
                    }

                    string at = $"{name} at ({Point(point)})";
                    error = port.SetDesignCoordinates(point);
                    oracleError = oracle.SetDesign(point);
                    differences.Compare($"{at} set (port {error}, FreeType 0x{oracleError:X2})",
                        error == FontError.None, oracleError == 0);
                    refused += oracleError != 0 ? 1 : 0;
                    differences.Compare(
                        $"{at} variation flag",
                        (port.FaceFlags & FontFaceFlags.Variation) != 0,
                        (oracle.FaceFlags & VariationFlag) != 0);
                    CompareCoordinates(differences, at, port, oracle, variations.Axes.Count);
                    for (uint glyph = 0; glyph <= port.GlyphCount; glyph++)
                    {
                        CompareGlyph(differences, at, port, oracle, glyph, outline, oracleOutline);
                        glyphs++;
                        bool loaded = outline.Points > 0 || port.LoadGlyph(glyph, outline) == FontError.None;
                        refusedGlyphs += loaded ? 0 : 1;
                    }
                }
            }
        }

        Console.WriteLine($"Damaged variation tables: {copies} copies opened, {glyphs} glyphs; refused alike "
            + $"{refused} variations or coordinates and {refusedGlyphs} glyphs");
        differences.AssertNone();
        await Assert.That(copies).IsGreaterThan(100);
    }

    /// <summary>
    /// Any variable font, mutated, opens or is refused, and set to coordinates away from its default loads every
    /// glyph or refuses it, without an exception, a hang or memory without limit.
    /// </summary>
    [Test]
    public async Task AnyVariableFileVariesOrIsRefusedWithoutAnErrorOrALongWait()
    {
        List<byte[]> seeds = [.. VariableFonts.Value.Take(2).Select(font => font.Data)];
        if (seeds.Count == 0)
        {
            return;
        }

        var outline = new FontGlyphOutline();
        FuzzResult result = Fuzz.Run(
            "variable fonts",
            input =>
            {
                FontFace? face = FontFace.Open(input.ToArray(), 0, out _);
                FontVariations? variations = face?.GetVariations(out _);
                if (face == null || variations == null)
                {
                    return;
                }

                long[] point = new long[variations.Axes.Count];
                for (int axis = 0; axis < point.Length; axis++)
                {
                    FontVariationAxis range = variations.Axes[axis];
                    point[axis] = range.Default + ((range.Maximum - range.Default) * 2 / 3);
                }

                face.SetDesignCoordinates(point);
                ReadAll(face, outline);
            },
            seeds,
            TimeSpan.FromSeconds(5));

        Console.WriteLine($"Variable fonts fuzzed: {result.Inputs} inputs");
        result.AssertPassed();
        await Assert.That(result.Inputs).IsGreaterThan(50);
    }
}
