namespace CushtyUI.Text.Unicode;

/// <summary>
/// A character's Bidi_Class (UAX #9, table 4), by Unicode's long names. The order is the generated table's
/// (eng/unicode-tables.cs).
/// </summary>
public enum BidiClass : byte
{
    LeftToRight,
    RightToLeft,
    ArabicLetter,
    EuropeanNumber,
    EuropeanSeparator,
    EuropeanTerminator,
    ArabicNumber,
    CommonSeparator,
    NonspacingMark,
    BoundaryNeutral,
    ParagraphSeparator,
    SegmentSeparator,
    WhiteSpace,
    OtherNeutral,
    LeftToRightEmbedding,
    LeftToRightOverride,
    RightToLeftEmbedding,
    RightToLeftOverride,
    PopDirectionalFormat,
    LeftToRightIsolate,
    RightToLeftIsolate,
    FirstStrongIsolate,
    PopDirectionalIsolate,
}

/// <summary>The direction a paragraph is laid out in when nothing in it says otherwise.</summary>
public enum BidiDirection : byte
{
    /// <summary>The first strong character's direction (rules P2 and P3), left to right when there is none.</summary>
    FirstStrong,
    LeftToRight,
    RightToLeft,
}
