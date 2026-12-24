using CushtyUI.Text.Fonts.Tables;

namespace CushtyUI.Text.Fonts;

/// <summary>
/// The feature name table, feat (Follows HarfBuzz 14.1.0's src/hb-aat-layout-feat-table.hh, Old MIT License): the
/// feature types a font exposes and whether each one's settings exclude each other. Only what mapping OpenType
/// features onto morx's needs is read.
/// </summary>
internal sealed class FeatureNames
{
    private const uint Tag = 0x66656174;
    private const int Exclusive = 0x8000;

    private readonly ushort[] _types;
    private readonly ushort[] _settingCounts;
    private readonly ushort[] _flags;

    private FeatureNames(ushort[] types, ushort[] settingCounts, ushort[] flags)
    {
        _types = types;
        _settingCounts = settingCounts;
        _flags = flags;
    }

    public static FeatureNames Empty { get; } = new([], [], []);

    public bool HasData { get; private init; }

    public static FeatureNames Load(ReadOnlyMemory<byte> file, SfntDirectory? directory, int glyphCount)
    {
        ReadOnlyMemory<byte> table = AatTables.Find(file, directory, Tag);
        if (table.IsEmpty)
        {
            return Empty;
        }

        var sanitizer = new AatSanitizer(table.Span, glyphCount);
        uint count = sanitizer.U16(4);
        if (!sanitizer.CheckStruct(0, 12) || sanitizer.U16(0) != 1 || !sanitizer.CheckArray(12, count, 12))
        {
            return Empty;
        }

        var types = new ushort[count];
        var settingCounts = new ushort[count];
        var flags = new ushort[count];
        for (uint i = 0; i < count; i++)
        {
            long name = 12 + (i * 12L);
            uint settings = sanitizer.U16(name + 2);
            if (!sanitizer.CheckStruct(name, 12) || !sanitizer.CheckStruct(name + 4, 4) ||
                !sanitizer.CheckArray(sanitizer.U32(name + 4), settings, 4))
            {
                return Empty;
            }

            types[i] = (ushort)sanitizer.U16(name);
            settingCounts[i] = (ushort)settings;
            flags[i] = (ushort)sanitizer.U16(name + 8);
        }

        // A version of 0.0 reads as no table, as HarfBuzz's has_data takes it.
        bool hasData = sanitizer.U32(0) != 0;
        return new FeatureNames(types, settingCounts, flags) { HasData = hasData };
    }

    /// <summary>
    /// get_feature: the index of the feature type's name, -1 where the table has none with settings.
    /// </summary>
    public int Find(int type)
    {
        int min = 0;
        int max = _types.Length - 1;
        while (min <= max)
        {
            int middle = (int)(((uint)min + (uint)max) / 2);
            int compared = type - _types[middle];
            if (compared < 0)
            {
                max = middle - 1;
            }
            else if (compared > 0)
            {
                min = middle + 1;
            }
            else
            {
                return _settingCounts[middle] != 0 ? middle : -1;
            }
        }

        return -1;
    }

    public bool IsExclusive(int index) => (_flags[index] & Exclusive) != 0;
}

/// <summary>A feature setting a range of the text asks morx for, hb_aat_map_builder_t::feature_info_t.</summary>
internal readonly record struct AatFeatureInfo(int Type, int Setting, bool IsExclusive, int Sequence)
{
    /// <summary>The order active settings are sorted in: type, setting where not exclusive, then order.</summary>
    public static int Compare(AatFeatureInfo first, AatFeatureInfo second)
    {
        if (first.Type != second.Type)
        {
            return first.Type < second.Type ? -1 : 1;
        }

        if (!first.IsExclusive && (first.Setting & ~1) != (second.Setting & ~1))
        {
            return first.Setting < second.Setting ? -1 : 1;
        }

        return first.Sequence.CompareTo(second.Sequence);
    }

    /// <summary>The comparison of type and setting alone that searches use.</summary>
    public int CompareSetting(int type, int setting)
    {
        if (type != Type)
        {
            return type < Type ? -1 : 1;
        }

        return setting != Setting ? (setting < Setting ? -1 : 1) : 0;
    }
}

/// <summary>
/// Turns OpenType features into morx's flags, hb_aat_map_builder_t (Follows HarfBuzz 14.1.0's src/hb-aat-map.cc and
/// src/hb-aat-layout.cc, Old MIT License): each feature becomes a feature type and setting where feat exposes it,
/// and each chain's flags are compiled for every range of clusters with a different set of settings.
/// </summary>
internal static class AatMap
{
    private const uint AlternatesTag = 0x61616C74;
    private const int CharacterAlternativesType = 17;
    private const int LetterCaseType = 3;
    private const int SmallCapsSelector = 3;
    private const int LowerCaseType = 37;
    private const int LowerCaseSmallCapsSelector = 1;

    // hb_aat_feature_mapping_t, sorted by tag: the OpenType feature, the AAT type and the settings that turn it on
    // and off.
    private static ReadOnlySpan<uint> Mappings =>
    [
        0x61667263, 11, 1, 0, 0x63327063, 38, 2, 0, 0x63327363, 38, 1, 0, 0x63616C74, 36, 0, 1,
        0x63617365, 33, 0, 1, 0x636C6967, 1, 18, 19, 0x63707370, 33, 2, 3, 0x63737768, 36, 4, 5,
        0x646C6967, 1, 4, 5, 0x65787074, 20, 10, 16, 0x66726163, 11, 2, 0, 0x66776964, 22, 1, 7,
        0x68616C74, 22, 6, 7, 0x68697374, 40, 0, 1, 0x686B6E61, 34, 0, 1, 0x686C6967, 1, 20, 21,
        0x686E676C, 23, 1, 0, 0x686F6A6F, 20, 12, 16, 0x68776964, 22, 2, 7, 0x6974616C, 32, 2, 3,
        0x6A703034, 20, 11, 16, 0x6A703738, 20, 2, 16, 0x6A703833, 20, 3, 16, 0x6A703930, 20, 4, 16,
        0x6C696761, 1, 2, 3, 0x6C6E756D, 21, 1, 2, 0x6D67726B, 15, 10, 11, 0x6E6C636B, 20, 13, 16,
        0x6F6E756D, 21, 0, 2, 0x6F72646E, 10, 3, 0, 0x70616C74, 22, 5, 7, 0x70636170, 37, 2, 0,
        0x706B6E61, 22, 0, 7, 0x706E756D, 6, 1, 4, 0x70776964, 22, 0, 7, 0x71776964, 22, 4, 7,
        0x726C6967, 1, 0, 1, 0x72756279, 28, 2, 3, 0x73696E66, 10, 4, 0, 0x736D6370, 37, 1, 0,
        0x736D706C, 20, 1, 16, 0x73733031, 35, 2, 3, 0x73733032, 35, 4, 5, 0x73733033, 35, 6, 7,
        0x73733034, 35, 8, 9, 0x73733035, 35, 10, 11, 0x73733036, 35, 12, 13, 0x73733037, 35, 14, 15,
        0x73733038, 35, 16, 17, 0x73733039, 35, 18, 19, 0x73733130, 35, 20, 21, 0x73733131, 35, 22, 23,
        0x73733132, 35, 24, 25, 0x73733133, 35, 26, 27, 0x73733134, 35, 28, 29, 0x73733135, 35, 30, 31,
        0x73733136, 35, 32, 33, 0x73733137, 35, 34, 35, 0x73733138, 35, 36, 37, 0x73733139, 35, 38, 39,
        0x73733230, 35, 40, 41, 0x73756273, 10, 2, 0, 0x73757073, 10, 1, 0, 0x73777368, 36, 2, 3,
        0x7469746C, 19, 4, 0, 0x746E616D, 20, 14, 16, 0x746E756D, 6, 0, 4, 0x74726164, 20, 0, 16,
        0x74776964, 22, 3, 7, 0x756E6963, 3, 14, 15, 0x76616C74, 22, 5, 7, 0x76657274, 4, 0, 1,
        0x7668616C, 22, 6, 7, 0x766B6E61, 34, 2, 3, 0x7670616C, 22, 5, 7, 0x76727432, 4, 0, 1,
        0x76727472, 4, 2, 3, 0x7A65726F, 14, 4, 5,
    ];

    /// <summary>The map with no features: each chain's default flags over all the text, compile_map.</summary>
    public static AatRangeFlags[][] CompileDefault(MorphTable morph)
    {
        var map = new AatRangeFlags[morph.Chains.Length][];
        for (int i = 0; i < map.Length; i++)
        {
            uint flags = CompileFlags(morph.Chains[i], []);
            map[i] = [new AatRangeFlags(flags, 0, uint.MaxValue)];
        }

        return map;
    }

    /// <summary>
    /// The map for the user's features, hb_aat_map_builder_t::add_feature then compile: flags for each range of
    /// clusters where the active settings change.
    /// </summary>
    public static AatRangeFlags[][] Compile(MorphTable morph, FeatureNames names, ReadOnlySpan<FontFeature> features)
    {
        var infos = new List<(AatFeatureInfo Info, uint Start, uint End)>();
        foreach (FontFeature feature in features)
        {
            if (TryMap(names, feature, infos.Count + 1, out AatFeatureInfo info))
            {
                infos.Add((info, feature.Start, feature.End));
            }
        }

        if (infos.Count == 0)
        {
            return CompileDefault(morph);
        }

        var events = new List<(uint Index, bool Start, AatFeatureInfo Feature)>();
        foreach ((AatFeatureInfo info, uint start, uint end) in infos)
        {
            if (start == end)
            {
                continue;
            }

            events.Add((start, true, info));
            events.Add((end, false, info));
        }

        events.Sort(CompareEvents);
        events.Add((uint.MaxValue, false, new AatFeatureInfo(-1, -1, false, infos.Count + 1)));
        var map = new List<AatRangeFlags>[morph.Chains.Length];
        for (int i = 0; i < map.Length; i++)
        {
            map[i] = [];
        }

        var active = new List<AatFeatureInfo>();
        var current = new List<AatFeatureInfo>();
        uint lastIndex = 0;
        foreach ((uint index, bool start, AatFeatureInfo feature) in events)
        {
            if (index != lastIndex)
            {
                Snapshot(active, current);
                for (int i = 0; i < map.Length; i++)
                {
                    map[i].Add(new AatRangeFlags(CompileFlags(morph.Chains[i], current), lastIndex, index - 1));
                }

                lastIndex = index;
            }

            if (start)
            {
                active.Add(feature);
            }
            else
            {
                int found = active.FindIndex(other => other.Type == feature.Type && other.Setting == feature.Setting);
                if (found >= 0)
                {
                    active.RemoveAt(found);
                }
            }
        }

        var compiled = new AatRangeFlags[map.Length][];
        for (int i = 0; i < map.Length; i++)
        {
            List<AatRangeFlags> ranges = map[i];
            if (ranges.Count > 0)
            {
                ranges[^1] = ranges[^1] with { ClusterLast = uint.MaxValue };
            }

            compiled[i] = [.. ranges];
        }

        return compiled;
    }

    private static int CompareEvents((uint Index, bool Start, AatFeatureInfo Feature) first,
        (uint Index, bool Start, AatFeatureInfo Feature) second)
    {
        if (first.Index != second.Index)
        {
            return first.Index < second.Index ? -1 : 1;
        }

        if (first.Start != second.Start)
        {
            return first.Start ? 1 : -1;
        }

        return AatFeatureInfo.Compare(first.Feature, second.Feature);
    }

    // The active settings sorted, a setting dropped where an earlier one of its type sets the same thing.
    private static void Snapshot(List<AatFeatureInfo> active, List<AatFeatureInfo> current)
    {
        current.Clear();
        current.AddRange(active);
        if (current.Count == 0)
        {
            return;
        }

        current.Sort(AatFeatureInfo.Compare);
        int kept = 0;
        for (int i = 1; i < current.Count; i++)
        {
            AatFeatureInfo next = current[i];
            AatFeatureInfo last = current[kept];
            if (next.Type != last.Type || (!next.IsExclusive && (next.Setting & ~1) != (last.Setting & ~1)))
            {
                current[++kept] = next;
            }
        }

        current.RemoveRange(kept + 1, current.Count - kept - 1);
    }

    // hb_aat_map_builder_t::add_feature: the setting a feature asks for, where feat exposes its type.
    private static bool TryMap(FeatureNames names, FontFeature feature, int sequence, out AatFeatureInfo info)
    {
        info = default;
        if (!names.HasData)
        {
            return false;
        }

        if (feature.Tag == AlternatesTag)
        {
            if (names.Find(CharacterAlternativesType) < 0)
            {
                return false;
            }

            info = new AatFeatureInfo(CharacterAlternativesType, (int)feature.Value, true, sequence);
            return true;
        }

        int mapping = FindMapping(feature.Tag);
        if (mapping < 0)
        {
            return false;
        }

        ReadOnlySpan<uint> mappings = Mappings;
        int type = (int)mappings[mapping + 1];
        int enable = (int)mappings[mapping + 2];
        int disable = (int)mappings[mapping + 3];
        int name = names.Find(type);
        if (name < 0)
        {
            // Small capitals may be asked of the old letter case type instead, which compile_flags falls back to.
            if (type != LowerCaseType || enable != LowerCaseSmallCapsSelector)
            {
                return false;
            }

            name = names.Find(LetterCaseType);
            if (name < 0)
            {
                return false;
            }
        }

        info = new AatFeatureInfo(type, feature.Value != 0 ? enable : disable, names.IsExclusive(name), sequence);
        return true;
    }

    private static int FindMapping(uint tag)
    {
        ReadOnlySpan<uint> mappings = Mappings;
        int min = 0;
        int max = (mappings.Length / 4) - 1;
        while (min <= max)
        {
            int middle = (min + max) / 2;
            uint found = mappings[middle * 4];
            if (tag < found)
            {
                max = middle - 1;
            }
            else if (tag > found)
            {
                min = middle + 1;
            }
            else
            {
                return middle * 4;
            }
        }

        return -1;
    }

    // Chain::compile_flags: the default flags with each requested feature's turned on and off. A language tag
    // setting (type 39) would match the buffer's language through ltag; the reference compares BCP 47 tags and a
    // buffer here carries an OpenType one, so it is left out.
    private static uint CompileFlags(MorphChain chain, List<AatFeatureInfo> current)
    {
        uint flags = chain.DefaultFlags;
        foreach (MorphFeature feature in chain.Features)
        {
            int type = feature.Type;
            int setting = feature.Setting;
            if (Contains(current, type, setting) ||
                (type == LetterCaseType && setting == SmallCapsSelector &&
                    Contains(current, LowerCaseType, LowerCaseSmallCapsSelector)))
            {
                flags &= feature.Disable;
                flags |= feature.Enable;
            }
        }

        return flags;
    }

    // hb_sorted_vector_t::bsearch with the comparison of type and setting.
    private static bool Contains(List<AatFeatureInfo> current, int type, int setting)
    {
        int min = 0;
        int max = current.Count - 1;
        while (min <= max)
        {
            int middle = (int)(((uint)min + (uint)max) / 2);
            int compared = current[middle].CompareSetting(type, setting);
            if (compared < 0)
            {
                max = middle - 1;
            }
            else if (compared > 0)
            {
                min = middle + 1;
            }
            else
            {
                return true;
            }
        }

        return false;
    }
}
