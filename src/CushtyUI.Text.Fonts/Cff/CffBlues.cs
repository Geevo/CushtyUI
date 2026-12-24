// Follows FreeType 2.14.3's src/psaux/psblues.c, the Adobe engine's blue zones (FreeType License; Adobe Systems
// Incorporated).

namespace CushtyUI.Text.Fonts.Cff;

/// <summary>One alignment zone: its edges in character space and its flat edge in both spaces.</summary>
internal struct CffBlueZone
{
    public int Bottom;
    public int Top;
    public int FlatEdge;
    public int DeviceFlatEdge;
    public bool BottomZone;
}

/// <summary>
/// The Private DICT's alignment zones at a scale, CF2_BluesRec: which capture the stem hints near them and set
/// where their edges land. The port builds no stem darkening, so the zones are never raised for it.
/// </summary>
internal sealed class CffBlues
{
    // CF2_ICF_Top and CF2_ICF_Bottom: an ideographic em box's dummy zones.
    private static readonly int IcfTop = CffFixed.FromInt(880);
    private static readonly int IcfBottom = CffFixed.FromInt(-120);

    // CF2_MIN_COUNTER: half a pixel.
    public const int MinimumCounter = 0x8000;

    private const int MaximumZones = 12;

    // cf2_doubleToFixed( .6 ): the boost at the smallest sizes.
    private const int LargestBoost = 39322;

    public readonly CffBlueZone[] Zones = new CffBlueZone[MaximumZones];
    public int Count;
    public int Scale;
    public int BlueScale;
    public int BlueShift;
    public int BlueFuzz;
    public bool SuppressOvershoot;
    public int Boost;
    public bool UseIdeographicBox;
    public CffHintEdge IdeographicBottom;
    public CffHintEdge IdeographicTop;

    /// <summary>cf2_blues_init: the zones of <paramref name="priv"/> at the vertical scale given.</summary>
    public void Init(CffPrivateDict priv, int scale)
    {
        Count = 0;
        Boost = 0;
        SuppressOvershoot = false;
        UseIdeographicBox = false;
        IdeographicBottom = default;
        IdeographicTop = default;
        Scale = scale;

        // cf2_getBlueMetrics: FreeType keeps a thousand times BlueScale, and divides it at its own size.
        BlueScale = (int)FixedMath.DivFix(priv.BlueScale, CffFixed.FromInt(1000));
        BlueShift = CffFixed.FromInt(priv.BlueShift);
        BlueFuzz = CffFixed.FromInt(priv.BlueFuzz);
        int blueCount = priv.BlueValueCount;
        long[] blueValues = priv.BlueValues;

        // The synthetic em box of an ideographic font with no real zones, which then ignores its zones.
        if (priv.LanguageGroup == 1
            && (blueCount == 0
                || (blueCount == 4
                    && blueValues[0] < IcfBottom
                    && blueValues[1] < IcfBottom
                    && blueValues[2] > IcfTop
                    && blueValues[3] > IcfTop)))
        {
            SetIdeographicBox();
            return;
        }

        int maximumZoneHeight = 0;
        for (int i = 0; i < blueCount; i += 2)
        {
            // The first pair is a bottom zone; the others are top zones.
            AddZone((int)blueValues[i], (int)blueValues[i + 1], i == 0, ref maximumZoneHeight);
        }

        for (int i = 0; i < priv.OtherBlueCount; i += 2)
        {
            AddZone((int)priv.OtherBlues[i], (int)priv.OtherBlues[i + 1], true, ref maximumZoneHeight);
        }

        UseFamilyEdges(priv);
        if (maximumZoneHeight > 0 && BlueScale > CffFixed.DivFix(CffFixed.One, maximumZoneHeight))
        {
            BlueScale = CffFixed.DivFix(CffFixed.One, maximumZoneHeight);
        }

        // Overshoot suppressed, and the zones boosted, at small sizes.
        if (Scale < BlueScale)
        {
            SuppressOvershoot = true;
            Boost = LargestBoost - CffFixed.MulDiv(LargestBoost, Scale, BlueScale);
            if (Boost > 0x7FFF)
            {
                Boost = 0x7FFF;
            }
        }

        for (int i = 0; i < Count; i++)
        {
            ref CffBlueZone zone = ref Zones[i];
            int scaled = CffFixed.MulFix(zone.FlatEdge, Scale);
            zone.DeviceFlatEdge = CffFixed.Round(zone.BottomZone ? scaled - Boost : scaled + Boost);
        }
    }

    private void SetIdeographicBox()
    {
        IdeographicBottom.CharacterY = IcfBottom - 1;
        int bottom = CffFixed.MulFix(IdeographicBottom.CharacterY, Scale);
        IdeographicBottom.DeviceY = CffFixed.Round(bottom) - MinimumCounter;
        IdeographicBottom.Scale = Scale;
        IdeographicBottom.Flags = CffHintEdge.GhostBottom | CffHintEdge.Locked | CffHintEdge.Synthetic;
        IdeographicTop.CharacterY = IcfTop + 1;
        int top = CffFixed.MulFix(IdeographicTop.CharacterY, Scale);
        IdeographicTop.DeviceY = CffFixed.Round(top) + MinimumCounter;
        IdeographicTop.Scale = Scale;
        IdeographicTop.Flags = CffHintEdge.GhostTop | CffHintEdge.Locked | CffHintEdge.Synthetic;
        UseIdeographicBox = true;
    }

    private void AddZone(int bottom, int top, bool bottomZone, ref int maximumZoneHeight)
    {
        int height = top - bottom;
        if (height < 0)
        {
            return;
        }

        maximumZoneHeight = Math.Max(maximumZoneHeight, height);
        Zones[Count] = new CffBlueZone
        {
            Bottom = bottom,
            Top = top,
            FlatEdge = bottomZone ? top : bottom,
            BottomZone = bottomZone,
        };
        Count++;
    }

    // A zone's flat edge moved to the nearest family edge within one device pixel.
    private void UseFamilyEdges(CffPrivateDict priv)
    {
        int pixel = CffFixed.DivFix(CffFixed.One, Scale);
        long[] familyBlues = priv.FamilyBlues;
        long[] familyOtherBlues = priv.FamilyOtherBlues;
        for (int i = 0; i < Count; i++)
        {
            ref CffBlueZone zone = ref Zones[i];
            int flatEdge = zone.FlatEdge;
            int nearest = CffFixed.Maximum;
            if (zone.BottomZone)
            {
                // A bottom zone's flat edge is its top: family other blues' tops, then family blues' first.
                for (int j = 0; j < priv.FamilyOtherBlueCount; j += 2)
                {
                    int familyEdge = (int)familyOtherBlues[j + 1];
                    int distance = CffFixed.Abs(flatEdge - familyEdge);
                    if (distance < nearest && distance < pixel)
                    {
                        zone.FlatEdge = familyEdge;
                        nearest = distance;
                        if (distance == 0)
                        {
                            break;
                        }
                    }
                }

                if (priv.FamilyBlueCount >= 2)
                {
                    int familyEdge = (int)familyBlues[1];
                    int distance = CffFixed.Abs(flatEdge - familyEdge);
                    if (distance < nearest && distance < pixel)
                    {
                        zone.FlatEdge = familyEdge;
                    }
                }

                continue;
            }

            // A top zone's flat edge is its bottom: family blues' bottoms past the first zone.
            for (int j = 2; j < priv.FamilyBlueCount; j += 2)
            {
                int familyEdge = (int)familyBlues[j];
                int distance = CffFixed.Abs(flatEdge - familyEdge);
                if (distance < nearest && distance < pixel)
                {
                    zone.FlatEdge = familyEdge;
                    nearest = distance;
                    if (distance == 0)
                    {
                        break;
                    }
                }
            }
        }
    }

    /// <summary>
    /// cf2_blues_capture: whether a zone captures the hint, an edge of it within the zone; if so both its valid
    /// edges move by the same amount, to the flat edge, a pixel past it, or rounded, and are locked.
    /// </summary>
    public bool Capture(ref CffHintEdge bottom, ref CffHintEdge top)
    {
        int fuzz = BlueFuzz;
        int move = 0;
        bool captured = false;
        for (int i = 0; i < Count; i++)
        {
            ref CffBlueZone zone = ref Zones[i];
            if (zone.BottomZone && bottom.IsBottom)
            {
                if (zone.Bottom - fuzz <= bottom.CharacterY && bottom.CharacterY <= zone.Top + fuzz)
                {
                    int moved;
                    if (SuppressOvershoot)
                    {
                        moved = zone.DeviceFlatEdge;
                    }
                    else if (zone.Top - bottom.CharacterY >= BlueShift)
                    {
                        // At least a pixel of overshoot.
                        moved = Math.Min(CffFixed.Round(bottom.DeviceY), zone.DeviceFlatEdge - CffFixed.One);
                    }
                    else
                    {
                        moved = CffFixed.Round(bottom.DeviceY);
                    }

                    move = moved - bottom.DeviceY;
                    captured = true;
                    break;
                }
            }

            if (!zone.BottomZone && top.IsTop)
            {
                if (zone.Bottom - fuzz <= top.CharacterY && top.CharacterY <= zone.Top + fuzz)
                {
                    int moved;
                    if (SuppressOvershoot)
                    {
                        moved = zone.DeviceFlatEdge;
                    }
                    else if (top.CharacterY - zone.Bottom >= BlueShift)
                    {
                        moved = Math.Max(CffFixed.Round(top.DeviceY), zone.DeviceFlatEdge + CffFixed.One);
                    }
                    else
                    {
                        moved = CffFixed.Round(top.DeviceY);
                    }

                    move = moved - top.DeviceY;
                    captured = true;
                    break;
                }
            }
        }

        if (captured)
        {
            if (bottom.IsValid)
            {
                bottom.DeviceY += move;
                bottom.Flags |= CffHintEdge.Locked;
            }

            if (top.IsValid)
            {
                top.DeviceY += move;
                top.Flags |= CffHintEdge.Locked;
            }
        }

        return captured;
    }
}
