using CushtyUI.Text.Fonts.Tables;
namespace CushtyUI.Text.Fonts;

/// <summary>
/// A feature asked for when shaping, as hb_feature_t: its tag, its value (0 turns it off, 1 on, more picks an
/// alternate) and the clusters it applies to, all of them unless <see cref="Start"/> and <see cref="End"/> say.
/// </summary>
public readonly record struct FontFeature(uint Tag, uint Value, uint Start, uint End)
{
    /// <summary>A feature over the whole text.</summary>
    public FontFeature(uint tag, uint value)
        : this(tag, value, 0, uint.MaxValue)
    {
    }

    /// <summary>Whether the feature covers the whole text.</summary>
    public bool IsGlobal => Start == 0 && End == uint.MaxValue;
}

/// <summary>
/// What a shape plan is made for besides the features: the segment and the font's feature variations.
/// </summary>
internal readonly record struct ShapePlanKey(
    ShapingDirection Direction, uint Script, uint Language, uint SubstitutionVariations, uint PositioningVariations);

/// <summary>
/// A stage's pause: work a shaper does between two groups of lookups; true where it changed the glyphs.
/// </summary>
internal delegate bool PauseFunction(ShapePlan plan, ShapingFont font, ShapingBuffer buffer);

/// <summary>How the map builder is to take a feature, hb_ot_map_feature_flags_t.</summary>
internal static class FeatureFlags
{
    public const int None = 0;
    public const int Global = 0x01;
    public const int HasFallback = 0x02;
    public const int ManualZwnj = 0x04;
    public const int ManualZwj = 0x08;
    public const int ManualJoiners = ManualZwnj | ManualZwj;
    public const int GlobalManualJoiners = Global | ManualJoiners;
    public const int GlobalHasFallback = Global | HasFallback;
    public const int GlobalSearch = 0x10;
    public const int Random = 0x20;
    public const int PerSyllable = 0x40;
}

/// <summary>
/// The features and lookups of one segment's shaping, worked out once and kept by the font, as HarfBuzz's
/// hb_ot_shape_plan_t and hb_ot_map_t (Follows HarfBuzz 14.1.0's src/hb-ot-shape.cc, src/hb-ot-map.hh,
/// src/hb-ot-map.cc, src/hb-ot-layout.cc and src/hb-ot-tag.cc, Old MIT License).
/// </summary>
internal sealed class ShapePlan
{
    /// <summary>The largest value a feature takes, HB_OT_MAP_MAX_VALUE.</summary>
    public const uint MaxValue = 255;

    private const int MaxBits = 8;
    private const int GlobalBitShift = 31;
    private const uint GlobalBitMask = 1u << GlobalBitShift;
    private const uint DefaultScriptTag = 0x44464C54;
    private const uint DefaultLanguageTag = 0x64666C74;
    private const uint LatinScriptTag = 0x6C61746E;
    private const uint KernTag = 0x6B65726E;
    private const uint VerticalKernTag = 0x766B726E;

    private readonly FeatureMap[] _features;
    private readonly LookupMap[][] _lookups;
    private readonly StageMap[][] _stages;
    private readonly FontFeature[] _userFeatures;
    private readonly ComplexShaper _scriptShaper;
    private FontFeature[] _aatFeatures = [];
    private AatRangeFlags[][]? _aatMap;

    private ShapePlan(PlanBuilder builder, in ShapePlanKey key, FontFeature[] userFeatures)
    {
        Key = key;
        _userFeatures = userFeatures;
        Shaper = builder.Shaper;
        WantedShaper = builder.WantedShaper;
        _scriptShaper = builder.ScriptShaper;
        ApplyMorx = builder.ApplyMorx;
        ChosenScript = builder.ChosenScript;
        FoundScript = builder.FoundScript;
        (_features, _lookups, _stages, GlobalMask) = builder.Compile(key);
    }

    public ShapePlanKey Key { get; }

    public ComplexShaper Shaper { get; }

    /// <summary>
    /// The shaper HarfBuzz would use, which <see cref="Shaper"/> stands in for while it is not written.
    /// </summary>
    public ShaperKind WantedShaper { get; }

    public uint GlobalMask { get; }

    public uint[] ChosenScript { get; }

    public bool[] FoundScript { get; }

    public ShapingDirection Direction => Key.Direction;

    public uint Script => Key.Script;

    public uint FracMask { get; private set; }

    public uint NumrMask { get; private set; }

    public uint DnomMask { get; private set; }

    public uint RtlmMask { get; private set; }

    public uint KernMask { get; private set; }

    public bool HasFrac { get; private set; }

    public bool HasVert { get; private set; }

    public bool RequestedKerning { get; private set; }

    public bool FallbackGlyphClasses { get; private set; }

    public bool ApplyGpos { get; private set; }

    /// <summary>Whether morx substitutes in place of GSUB.</summary>
    public bool ApplyMorx { get; }

    /// <summary>Whether kerx positions, in place of GPOS where GPOS is not applied.</summary>
    public bool ApplyKerx { get; private set; }

    /// <summary>Whether trak adds its tracking after positioning.</summary>
    public bool ApplyTrak { get; private set; }

    public bool ApplyKern { get; private set; }

    public bool ZeroMarks { get; private set; }

    public bool HasGposMark { get; private set; }

    public bool AdjustMarkPositioningWhenZeroing { get; private set; }

    public bool FallbackMarkPositioning { get; private set; }

    /// <summary>What the shaper keeps for the plan, its data_create.</summary>
    public object? ShaperData { get; private set; }

    /// <summary>Makes the plan for a segment and its features on a font, hb_ot_shape_plan_t::init0.</summary>
    public static ShapePlan Create(ShapingFont font, in ShapePlanKey key, ReadOnlySpan<FontFeature> features)
    {
        var builder = new PlanBuilder(font, key);
        builder.Shaper = ComplexShaper.Categorize(key.Script, key.Direction, builder.ChosenScript[0]);
        builder.WantedShaper = ComplexShaper.KindOf(key.Script, key.Direction, builder.ChosenScript[0]);
        builder.ScriptShaper = builder.Shaper;
        builder.ApplyMorx = font.Aat.Morph.HasData &&
            (ShapingBuffer.IsHorizontal(key.Direction) || !font.Substitution.HasData);
        if (builder.ApplyMorx && builder.WantedShaper != ShaperKind.Default)
        {
            // A script's shaper would reorder and mask what morx shapes itself.
            builder.Shaper = ComplexShaper.Dumber;
            builder.WantedShaper = ShaperKind.Dumber;
        }

        CollectFeatures(builder, key.Direction, features);
        var plan = new ShapePlan(builder, key, features.ToArray());
        plan.Finish(font);
        plan.ShaperData = plan.Shaper.CreateData(plan, font);
        return plan;
    }

    /// <summary>Whether the plan was made for this key and these features, hb_shape_plan_key_t::equal.</summary>
    public bool Matches(in ShapePlanKey key, ReadOnlySpan<FontFeature> features)
    {
        if (Key != key || features.Length != _userFeatures.Length)
        {
            return false;
        }

        for (int i = 0; i < features.Length; i++)
        {
            FontFeature mine = _userFeatures[i];
            FontFeature theirs = features[i];
            if (mine.Tag != theirs.Tag || mine.Value != theirs.Value || mine.IsGlobal != theirs.IsGlobal)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>The mask of a feature, 0 where the plan has none, and the shift its value goes at.</summary>
    public uint GetMask(uint tag, out int shift)
    {
        int found = FindFeature(tag);
        shift = found >= 0 ? _features[found].Shift : 0;
        return found >= 0 ? _features[found].Mask : 0;
    }

    public uint GetMask(uint tag) => GetMask(tag, out _);

    /// <summary>The mask that turns a feature on with value 1.</summary>
    public uint Get1Mask(uint tag)
    {
        int found = FindFeature(tag);
        return found >= 0 ? _features[found].OneMask : 0;
    }

    public bool NeedsFallback(uint tag)
    {
        int found = FindFeature(tag);
        return found >= 0 && _features[found].NeedsFallback;
    }

    /// <summary>
    /// get_stage_lookups of get_feature_stage: the lookups of the stage a feature was added in, none where the
    /// plan has no such feature.
    /// </summary>
    public ReadOnlySpan<LookupMap> StageLookups(int table, uint tag)
    {
        int found = FindFeature(tag);
        if (found < 0)
        {
            return [];
        }

        int stage = _features[found].Stage(table);
        StageMap[] stages = _stages[table];
        LookupMap[] lookups = _lookups[table];
        if (stage > stages.Length)
        {
            return [];
        }

        int start = stage > 0 ? stages[stage - 1].LastLookup : 0;
        int end = stage < stages.Length ? stages[stage].LastLookup : lookups.Length;
        return lookups.AsSpan(start, end - start);
    }

    public int GetFeatureIndex(int table, uint tag)
    {
        int found = FindFeature(tag);
        return found >= 0 ? _features[found].Index(table) : LayoutTable.NoIndex;
    }

    private int FindFeature(uint tag)
    {
        int low = 0;
        int high = _features.Length - 1;
        while (low <= high)
        {
            int middle = (low + high) >>> 1;
            uint found = _features[middle].Tag;
            if (tag < found)
            {
                high = middle - 1;
            }
            else if (tag > found)
            {
                low = middle + 1;
            }
            else
            {
                return middle;
            }
        }

        return -1;
    }

    // hb_ot_shape_planner_t::compile, after the map: which tables apply and how marks are treated.
    private void Finish(ShapingFont font)
    {
        FracMask = Get1Mask(0x66726163);
        NumrMask = Get1Mask(0x6E756D72);
        DnomMask = Get1Mask(0x646E6F6D);
        HasFrac = FracMask != 0 || (NumrMask != 0 && DnomMask != 0);
        RtlmMask = Get1Mask(0x72746C6D);
        HasVert = Get1Mask(0x76657274) != 0;
        uint kernTag = ShapingBuffer.IsHorizontal(Direction) ? KernTag : VerticalKernTag;
        KernMask = GetMask(kernTag);
        RequestedKerning = KernMask != 0;
        bool hasGposKern = GetFeatureIndex(1, kernTag) != LayoutTable.NoIndex;
        bool disableGpos = Shaper.GposTag != 0 && Shaper.GposTag != ChosenScript[1];
        FallbackGlyphClasses = !font.Definitions.HasGlyphClasses;
        bool hasGpos = !disableGpos && font.Positioning.HasData;
        AatLayout aat = font.Aat;
        bool hasKerx = aat.Kerning.HasData;
        bool hasGsub = !ApplyMorx && font.Substitution.HasData;

        // GPOS is preferred to kerx where GSUB is there too.
        if (hasKerx && !(hasGsub && hasGpos))
        {
            ApplyKerx = true;
        }
        else
        {
            ApplyGpos = hasGpos;
        }

        bool scriptFallbackPosition = _scriptShaper.FallbackPosition;
        if (!ApplyKerx && (!hasGposKern || !ApplyGpos))
        {
            if (hasKerx)
            {
                ApplyKerx = true;
            }
            else if (font.Kerning.HasData)
            {
                ApplyKern = scriptFallbackPosition;
            }
        }

        bool scriptZeroMarks = _scriptShaper.ZeroWidthMarks != ZeroWidthMarks.None;
        ZeroMarks = scriptZeroMarks && !ApplyKerx && (!ApplyKern || !font.Kerning.HasStateMachine);
        HasGposMark = Get1Mask(0x6D61726B) != 0;
        AdjustMarkPositioningWhenZeroing = !ApplyGpos && !ApplyKerx &&
            (!ApplyKern || !font.Kerning.HasCrossStream);
        FallbackMarkPositioning = AdjustMarkPositioningWhenZeroing && scriptFallbackPosition;

        // Apple Color Emoji's sequences come out wrong where marks are moved after morx has shaped them.
        AdjustMarkPositioningWhenZeroing &= !ApplyMorx;
        ApplyTrak = aat.Tracking.HasData && aat.HasStyleAttributes;
    }

    // hb_ot_shape_collect_features.
    private static void CollectFeatures(PlanBuilder builder, ShapingDirection direction,
        ReadOnlySpan<FontFeature> userFeatures)
    {
        builder.IsSimple = true;
        builder.EnableFeature(0x7276726E);
        builder.AddGsubPause(null);
        switch (direction)
        {
            case ShapingDirection.LeftToRight:
                builder.EnableFeature(0x6C747261);
                builder.EnableFeature(0x6C74726D);
                break;

            case ShapingDirection.RightToLeft:
                builder.EnableFeature(0x72746C61);
                builder.AddFeature(0x72746C6D);
                break;

            default:
                break;
        }

        builder.AddFeature(0x66726163);
        builder.AddFeature(0x6E756D72);
        builder.AddFeature(0x646E6F6D);
        builder.EnableFeature(0x72616E64, FeatureFlags.Random, MaxValue);
        builder.EnableFeature(0x48617266);
        builder.EnableFeature(0x48415246);
        if (builder.Shaper.CollectsFeatures)
        {
            builder.IsSimple = false;
            builder.Shaper.CollectFeatures(builder);
        }

        builder.EnableFeature(0x42757A7A);
        builder.EnableFeature(0x42555A5A);
        builder.AddFeature(0x6162766D, FeatureFlags.Global);
        builder.AddFeature(0x626C776D, FeatureFlags.Global);
        builder.AddFeature(0x63636D70, FeatureFlags.Global);
        builder.AddFeature(0x6C6F636C, FeatureFlags.Global);
        builder.AddFeature(0x6D61726B, FeatureFlags.GlobalManualJoiners);
        builder.AddFeature(0x6D6B6D6B, FeatureFlags.GlobalManualJoiners);
        builder.AddFeature(0x726C6967, FeatureFlags.Global);
        if (ShapingBuffer.IsHorizontal(direction))
        {
            builder.AddFeature(0x63616C74, FeatureFlags.Global);
            builder.AddFeature(0x636C6967, FeatureFlags.Global);
            builder.AddFeature(0x63757273, FeatureFlags.Global);
            builder.AddFeature(0x64697374, FeatureFlags.Global);
            builder.AddFeature(KernTag, FeatureFlags.GlobalHasFallback);
            builder.AddFeature(0x6C696761, FeatureFlags.Global);
            builder.AddFeature(0x72636C74, FeatureFlags.Global);
        }
        else
        {
            builder.EnableFeature(0x76657274, FeatureFlags.GlobalSearch);
        }

        if (userFeatures.Length > 0)
        {
            builder.IsSimple = false;
        }

        foreach (FontFeature feature in userFeatures)
        {
            int flags = feature.IsGlobal ? FeatureFlags.Global : FeatureFlags.None;
            builder.AddFeature(feature.Tag, flags, feature.Value);
        }

        builder.Shaper.OverrideFeatures(builder);
    }

    /// <summary>Applies the plan's GSUB lookups, stage by stage, hb_ot_map_t::substitute.</summary>
    public void Substitute(ShapingFont font, ShapingBuffer buffer)
    {
        Apply(0, font, buffer);
    }

    /// <summary>
    /// Applies morx with the user's features, hb_aat_layout_substitute: their map is compiled once for each set of
    /// features and ranges and kept.
    /// </summary>
    public void SubstituteMorph(ShapingFont font, ShapingBuffer buffer, ReadOnlySpan<FontFeature> features)
    {
        AatLayout aat = font.Aat;
        AatRangeFlags[][] map = aat.DefaultMap;
        if (features.Length > 0)
        {
            if (_aatMap is null || !features.SequenceEqual(_aatFeatures))
            {
                _aatFeatures = features.ToArray();
                _aatMap = AatMap.Compile(aat.Morph, aat.Names, features);
            }

            map = _aatMap;
        }

        aat.Morph.Apply(font, buffer, map);
    }

    /// <summary>Applies the plan's GPOS lookups, or kerx or the kern table where they take their place.</summary>
    public void Position(ShapingFont font, ShapingBuffer buffer)
    {
        if (ApplyGpos)
        {
            Apply(1, font, buffer);
        }
        else if (ApplyKerx)
        {
            font.Aat.Kerning.Apply(this, font, buffer, font.Aat.Anchors);
        }

        if (ApplyKern)
        {
            font.Kerning.Apply(font.Face.FileSpan, font, buffer, KernMask, RequestedKerning);
        }

        if (ApplyTrak)
        {
            font.Aat.Tracking.Apply(font, buffer);
        }
    }

    /// <summary>The lookups the plan applies, GSUB's (0) or GPOS's (1), in order.</summary>
    internal ReadOnlySpan<LookupMap> Lookups(int table) => _lookups[table];

    // hb_ot_map_t::apply.
    private void Apply(int tableIndex, ShapingFont font, ShapingBuffer buffer)
    {
        LayoutTable table = tableIndex == 0 ? font.Substitution : font.Positioning;
        ReadOnlySpan<byte> data = table.Data;
        var context = new ApplyContext(data, font, buffer, tableIndex == 1);
        LookupMap[] lookups = _lookups[tableIndex];
        int mapped = 0;
        foreach (StageMap stage in _stages[tableIndex])
        {
            for (; mapped < stage.LastLookup; mapped++)
            {
                LookupMap entry = lookups[mapped];
                LayoutLookup? lookup = table.Lookup(data, entry.Index);
                if (lookup is null || !lookup.Digest.MayIntersect(buffer.Digest))
                {
                    continue;
                }

                context.LookupIndex = entry.Index;
                context.SetLookupMask(entry.Mask, initIterators: false);
                context.AutoZwj = entry.AutoZwj;
                context.AutoZwnj = entry.AutoZwnj;
                context.Random = entry.Random;
                context.PerSyllable = entry.PerSyllable;
                LayoutApply.ApplyString(ref context, lookup);
            }

            if (stage.Pause is not null && stage.Pause(this, font, buffer))
            {
                buffer.UpdateDigest();
            }
        }
    }

    /// <summary>A feature the plan turned on: its bits in the mask and where in each table it is.</summary>
    internal readonly record struct FeatureMap(
        uint Tag, int SubstitutionIndex, int PositioningIndex, int SubstitutionStage, int PositioningStage,
        int Shift, uint Mask, uint OneMask, bool NeedsFallback, bool AutoZwnj, bool AutoZwj, bool Random,
        bool PerSyllable)
    {
        public int Index(int table) => table == 0 ? SubstitutionIndex : PositioningIndex;

        public int Stage(int table) => table == 0 ? SubstitutionStage : PositioningStage;
    }

    /// <summary>A lookup the plan applies, with the mask of the features that brought it.</summary>
    internal record struct LookupMap(int Index, uint Mask, bool AutoZwnj, bool AutoZwj, bool Random, bool PerSyllable);

    /// <summary>The end of a stage in a table's lookups and the pause that follows it.</summary>
    internal readonly record struct StageMap(int LastLookup, PauseFunction? Pause);

    /// <summary>A feature as the builder collects it, hb_ot_map_builder_t::feature_info_t.</summary>
    internal record struct FeatureInfo(
        uint Tag, int Sequence, uint MaxValue, int Flags, uint DefaultValue, int SubstitutionStage,
        int PositioningStage);

    /// <summary>
    /// The features a plan is built from, in the order the shaper adds them, and the pauses between stages,
    /// hb_ot_map_builder_t.
    /// </summary>
    internal sealed class PlanBuilder
    {
        private readonly List<FeatureInfo> _infos = [];
        private readonly List<(int Index, PauseFunction? Pause)>[] _pauses = [[], []];
        private readonly int[] _currentStage = new int[2];
        private readonly int[] _scriptIndex = new int[2];
        private readonly int[] _languageIndex = new int[2];
        private readonly LayoutTable[] _tables;
        private readonly ShapingFont _font;

        public PlanBuilder(ShapingFont font, in ShapePlanKey key)
        {
            _font = font;
            Script = key.Script;
            _tables = [font.Substitution, font.Positioning];
            Span<uint> scriptTags = stackalloc uint[3];
            int scriptCount = ScriptTags(key.Script, scriptTags);
            for (int table = 0; table < 2; table++)
            {
                (_scriptIndex[table], ChosenScript[table], FoundScript[table]) =
                    SelectScript(_tables[table].Data, _tables[table], scriptTags[..scriptCount]);
                _languageIndex[table] = SelectLanguage(_tables[table].Data, _tables[table], _scriptIndex[table],
                    key.Language);
            }
        }

        public ComplexShaper Shaper { get; set; } = ComplexShaper.Default;

        /// <summary>The script the plan is made for, props.script.</summary>
        public uint Script { get; }

        public ShaperKind WantedShaper { get; set; }

        /// <summary>The script's own shaper, whose mark zeroing and fallback stand where morx dumbs it down.</summary>
        public ComplexShaper ScriptShaper { get; set; } = ComplexShaper.Default;

        public bool ApplyMorx { get; set; }

        public bool IsSimple { get; set; }

        public uint[] ChosenScript { get; } = new uint[2];

        public bool[] FoundScript { get; } = new bool[2];

        public ShapingFont Font => _font;

        public void AddFeature(uint tag, int flags = FeatureFlags.None, uint value = 1)
        {
            if (tag == 0)
            {
                return;
            }

            uint defaultValue = (flags & FeatureFlags.Global) != 0 ? value : 0;
            _infos.Add(new FeatureInfo(tag, _infos.Count + 1, value, flags, defaultValue, _currentStage[0],
                _currentStage[1]));
        }

        public void EnableFeature(uint tag, int flags = FeatureFlags.None, uint value = 1)
        {
            AddFeature(tag, FeatureFlags.Global | flags, value);
        }

        public void DisableFeature(uint tag)
        {
            AddFeature(tag, FeatureFlags.Global, 0);
        }

        public void AddGsubPause(PauseFunction? pause) => AddPause(0, pause);

        public void AddGposPause(PauseFunction? pause) => AddPause(1, pause);

        /// <summary>Whether the script and language systems chosen have a feature, has_feature.</summary>
        public bool HasFeature(uint tag)
        {
            for (int table = 0; table < 2; table++)
            {
                if (FindLanguageFeature(table, tag) != LayoutTable.NoIndex)
                {
                    return true;
                }
            }

            return false;
        }

        private int FindLanguageFeature(int table, uint tag)
        {
            ReadOnlySpan<byte> data = _tables[table].Data;
            int languageSystem = LanguageSystem(table);
            int count = LayoutTable.FeatureIndexCount(data, languageSystem);
            for (int i = 0; i < count; i++)
            {
                int index = LayoutTable.FeatureIndex(data, languageSystem, i);
                if (_tables[table].FeatureTag(data, index) == tag)
                {
                    return index;
                }
            }

            return LayoutTable.NoIndex;
        }

        private void AddPause(int table, PauseFunction? pause)
        {
            _pauses[table].Add((_currentStage[table], pause));
            _currentStage[table]++;
        }

        private int LanguageSystem(int table)
        {
            ReadOnlySpan<byte> data = _tables[table].Data;
            int script = _scriptIndex[table] == LayoutTable.NoIndex
                ? OpenType.Null
                : _tables[table].Script(data, _scriptIndex[table]);
            return script == OpenType.Null
                ? OpenType.Null
                : LayoutTable.LanguageSystem(data, script, _languageIndex[table]);
        }

        // hb_ot_map_builder_t::compile.
        public (FeatureMap[] Features, LookupMap[][] Lookups, StageMap[][] Stages, uint GlobalMask) Compile(
            in ShapePlanKey key)
        {
            uint globalMask = GlobalBitMask;
            Span<int> requiredIndex = stackalloc int[2];
            Span<uint> requiredTag = stackalloc uint[2];
            Span<int> requiredStage = stackalloc int[2];
            for (int table = 0; table < 2; table++)
            {
                ReadOnlySpan<byte> data = _tables[table].Data;
                int languageSystem = LanguageSystem(table);
                requiredIndex[table] = LayoutTable.RequiredFeature(data, languageSystem);
                requiredTag[table] = requiredIndex[table] == LayoutTable.NoIndex
                    ? 0
                    : _tables[table].FeatureTag(data, requiredIndex[table]);
            }

            List<FeatureInfo> infos = MergeInfos();
            var featureIndices = new Dictionary<uint, int>[2];
            for (int table = 0; table < 2; table++)
            {
                featureIndices[table] = CollectFeaturesMap(table);
            }

            int nextBit = 4;
            var features = new List<FeatureMap>(infos.Count);
            Span<int> featureIndex = stackalloc int[2];
            foreach (FeatureInfo info in infos)
            {
                bool global = (info.Flags & FeatureFlags.Global) != 0;
                int bitsNeeded = global && info.MaxValue == 1 ? 0 : Math.Min(MaxBits, BitStorage(info.MaxValue));
                if (info.MaxValue == 0 || nextBit + bitsNeeded >= GlobalBitShift)
                {
                    continue;
                }

                bool found = false;
                for (int table = 0; table < 2; table++)
                {
                    if (requiredTag[table] == info.Tag)
                    {
                        requiredStage[table] = table == 0 ? info.SubstitutionStage : info.PositioningStage;
                    }

                    if (featureIndices[table].TryGetValue(info.Tag, out int index))
                    {
                        featureIndex[table] = index;
                        found = true;
                    }
                    else
                    {
                        featureIndex[table] = LayoutTable.NoIndex;
                    }
                }

                if (!found && (info.Flags & FeatureFlags.GlobalSearch) != 0)
                {
                    for (int table = 0; table < 2; table++)
                    {
                        featureIndex[table] = FindTableFeature(table, info.Tag);
                        found |= featureIndex[table] != LayoutTable.NoIndex;
                    }
                }

                if (!found && (info.Flags & FeatureFlags.HasFallback) == 0)
                {
                    continue;
                }

                int shift;
                uint mask;
                if (global && info.MaxValue == 1)
                {
                    shift = GlobalBitShift;
                    mask = GlobalBitMask;
                }
                else
                {
                    shift = nextBit;
                    mask = (uint)((1L << (nextBit + bitsNeeded)) - (1L << nextBit));
                    nextBit += bitsNeeded;
                    globalMask |= (info.DefaultValue << shift) & mask;
                }

                features.Add(new FeatureMap(info.Tag, featureIndex[0], featureIndex[1], info.SubstitutionStage,
                    info.PositioningStage, shift, mask, (1u << shift) & mask, !found,
                    (info.Flags & FeatureFlags.ManualZwnj) == 0, (info.Flags & FeatureFlags.ManualZwj) == 0,
                    (info.Flags & FeatureFlags.Random) != 0, (info.Flags & FeatureFlags.PerSyllable) != 0));
            }

            if (IsSimple)
            {
                features.Sort((first, second) => first.Tag.CompareTo(second.Tag));
            }

            AddGsubPause(null);
            AddGposPause(null);
            var lookups = new LookupMap[2][];
            var stages = new StageMap[2][];
            for (int table = 0; table < 2; table++)
            {
                (lookups[table], stages[table]) = CompileTable(table, key, features, requiredIndex[table],
                    requiredStage[table]);
            }

            return (features.ToArray(), lookups, stages, globalMask);
        }

        private (LookupMap[] Lookups, StageMap[] Stages) CompileTable(int table,
            in ShapePlanKey key, List<FeatureMap> features, int requiredIndex, int requiredStage)
        {
            ReadOnlySpan<byte> data = _tables[table].Data;
            uint variations = table == 0 ? key.SubstitutionVariations : key.PositioningVariations;
            var lookups = new List<LookupMap>();
            var stages = new List<StageMap>();
            List<(int Index, PauseFunction? Pause)> pauses = _pauses[table];
            int stageIndex = 0;
            int lastCount = 0;
            for (int stage = 0; stage < _currentStage[table]; stage++)
            {
                if (requiredIndex != LayoutTable.NoIndex && requiredStage == stage)
                {
                    AddLookups(table, requiredIndex, variations, GlobalBitMask, true, true, false, false,
                        lookups);
                }

                foreach (FeatureMap feature in features)
                {
                    if (feature.Stage(table) == stage)
                    {
                        AddLookups(table, feature.Index(table), variations, feature.Mask, feature.AutoZwnj,
                            feature.AutoZwj, feature.Random, feature.PerSyllable, lookups);
                    }
                }

                if (lastCount + 1 < lookups.Count)
                {
                    MergeLookups(lookups, lastCount);
                }

                lastCount = lookups.Count;
                if (stageIndex < pauses.Count && pauses[stageIndex].Index == stage)
                {
                    stages.Add(new StageMap(lastCount, pauses[stageIndex].Pause));
                    stageIndex++;
                }
            }

            return (lookups.ToArray(), stages.ToArray());
        }

        // The stage's new lookups sorted by index, one entry each: masks joined, joiners automatic only if both.
        private static void MergeLookups(List<LookupMap> lookups, int start)
        {
            lookups.Sort(start, lookups.Count - start, Comparer<LookupMap>.Create(
                (first, second) => first.Index.CompareTo(second.Index)));
            int kept = start;
            for (int i = kept + 1; i < lookups.Count; i++)
            {
                if (lookups[i].Index != lookups[kept].Index)
                {
                    kept++;
                    lookups[kept] = lookups[i];
                }
                else
                {
                    LookupMap merged = lookups[kept];
                    merged.Mask |= lookups[i].Mask;
                    merged.AutoZwnj &= lookups[i].AutoZwnj;
                    merged.AutoZwj &= lookups[i].AutoZwj;
                    lookups[kept] = merged;
                }
            }

            lookups.RemoveRange(kept + 1, lookups.Count - (kept + 1));
        }

        private void AddLookups(int table, int featureIndex, uint variations, uint mask,
            bool autoZwnj, bool autoZwj, bool random, bool perSyllable, List<LookupMap> lookups)
        {
            ReadOnlySpan<byte> data = _tables[table].Data;
            LayoutTable layout = _tables[table];
            int feature = layout.FeatureWithVariations(data, featureIndex, variations);
            int count = LayoutTable.LookupIndexCount(data, feature);
            for (int i = 0; i < count; i++)
            {
                int index = LayoutTable.LookupIndex(data, feature, i);
                if (index >= layout.LookupCount)
                {
                    continue;
                }

                lookups.Add(new LookupMap(index, mask, autoZwnj, autoZwj, random, perSyllable));
            }
        }

        // The features as the shaper added them, sorted by tag unless simple, and each tag's entries made one.
        private List<FeatureInfo> MergeInfos()
        {
            var infos = new List<FeatureInfo>(_infos);
            if (infos.Count == 0)
            {
                return infos;
            }

            if (!IsSimple)
            {
                infos.Sort((first, second) => first.Tag != second.Tag
                    ? first.Tag.CompareTo(second.Tag)
                    : first.Sequence.CompareTo(second.Sequence));
            }

            int kept = 0;
            for (int i = 1; i < infos.Count; i++)
            {
                FeatureInfo next = infos[i];
                if (next.Tag != infos[kept].Tag)
                {
                    kept++;
                    infos[kept] = next;
                    continue;
                }

                FeatureInfo merged = infos[kept];
                if ((next.Flags & FeatureFlags.Global) != 0)
                {
                    merged.Flags |= FeatureFlags.Global;
                    merged.MaxValue = next.MaxValue;
                    merged.DefaultValue = next.DefaultValue;
                }
                else
                {
                    merged.Flags &= ~FeatureFlags.Global;
                    merged.MaxValue = Math.Max(merged.MaxValue, next.MaxValue);
                }

                merged.Flags |= next.Flags & FeatureFlags.HasFallback;
                merged.SubstitutionStage = Math.Min(merged.SubstitutionStage, next.SubstitutionStage);
                merged.PositioningStage = Math.Min(merged.PositioningStage, next.PositioningStage);
                infos[kept] = merged;
            }

            infos.RemoveRange(kept + 1, infos.Count - (kept + 1));
            return infos;
        }

        // hb_ot_layout_collect_features_map: walked backwards so the first of a tag wins.
        private Dictionary<uint, int> CollectFeaturesMap(int table)
        {
            ReadOnlySpan<byte> data = _tables[table].Data;
            var map = new Dictionary<uint, int>();
            int languageSystem = LanguageSystem(table);
            int count = LayoutTable.FeatureIndexCount(data, languageSystem);
            for (int i = count; i > 0; i--)
            {
                int index = LayoutTable.FeatureIndex(data, languageSystem, i - 1);
                map[_tables[table].FeatureTag(data, index)] = index;
            }

            return map;
        }

        // hb_ot_layout_table_find_feature: the first feature in the whole list with the tag.
        private int FindTableFeature(int table, uint tag)
        {
            ReadOnlySpan<byte> data = _tables[table].Data;
            int count = _tables[table].FeatureCount(data);
            for (int i = 0; i < count; i++)
            {
                if (_tables[table].FeatureTag(data, i) == tag)
                {
                    return i;
                }
            }

            return LayoutTable.NoIndex;
        }

        private static int BitStorage(uint value) => 32 - System.Numerics.BitOperations.LeadingZeroCount(value);

        // hb_ot_all_tags_from_script: the new Indic tags first, then the old one.
        private static int ScriptTags(uint script, Span<uint> tags)
        {
            int count = 0;
            uint newTag = NewTagFromScript(script);
            if (newTag != DefaultScriptTag)
            {
                if (newTag != 0x6D796D32)
                {
                    tags[count++] = newTag | '3';
                }

                tags[count++] = newTag;
            }

            uint oldTag = OldTagFromScript(script);
            if (oldTag != DefaultScriptTag)
            {
                tags[count++] = oldTag;
            }

            return count;
        }

        private static uint NewTagFromScript(uint script)
        {
            return script switch
            {
                0x42656E67 => 0x626E6732,
                0x44657661 => 0x64657632,
                0x47756A72 => 0x676A7232,
                0x47757275 => 0x67757232,
                0x4B6E6461 => 0x6B6E6432,
                0x4D6C796D => 0x6D6C6D32,
                0x4F727961 => 0x6F727932,
                0x54616D6C => 0x746D6C32,
                0x54656C75 => 0x74656C32,
                0x4D796D72 => 0x6D796D32,
                _ => DefaultScriptTag,
            };
        }

        private static uint OldTagFromScript(uint script)
        {
            return script switch
            {
                0 => DefaultScriptTag,
                0x5A6D7468 => 0x6D617468,
                0x48697261 => 0x6B616E61,
                0x4C616F6F => 0x6C616F20,
                0x59696969 => 0x79692020,
                0x4E6B6F6F => 0x6E6B6F20,
                0x56616969 => 0x76616920,
                _ => script | 0x20000000u,
            };
        }

        // hb_ot_layout_table_select_script.
        private static (int Index, uint Chosen, bool Found) SelectScript(ReadOnlySpan<byte> data, LayoutTable table,
            ReadOnlySpan<uint> tags)
        {
            foreach (uint tag in tags)
            {
                int index = table.FindScript(data, tag);
                if (index >= 0)
                {
                    return (index, tag, true);
                }
            }

            ReadOnlySpan<uint> fallbacks = [DefaultScriptTag, DefaultLanguageTag, LatinScriptTag];
            foreach (uint tag in fallbacks)
            {
                int index = table.FindScript(data, tag);
                if (index >= 0)
                {
                    return (index, tag, false);
                }
            }

            return (LayoutTable.NoIndex, 0, false);
        }

        // hb_ot_layout_script_select_language: the language's tag, then dflt, then the default language system.
        private static int SelectLanguage(ReadOnlySpan<byte> data, LayoutTable table, int scriptIndex, uint language)
        {
            int script = scriptIndex == LayoutTable.NoIndex ? OpenType.Null : table.Script(data, scriptIndex);
            if (script == OpenType.Null)
            {
                return LayoutTable.NoIndex;
            }

            if (language != 0)
            {
                int index = LayoutTable.FindLanguage(data, script, language);
                if (index >= 0)
                {
                    return index;
                }
            }

            int fallback = LayoutTable.FindLanguage(data, script, DefaultLanguageTag);
            return fallback >= 0 ? fallback : LayoutTable.NoIndex;
        }
    }
}
