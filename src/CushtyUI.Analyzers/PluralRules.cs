using System;
using System.Collections.Generic;

namespace CushtyUI.Analyzers;

/// <summary>
/// CLDR's plural rules, whole numbers and fractions (its i, v and f operands), written by hand from its tables for the
/// languages CushtyUI knows, and each language's name in itself. The generator writes into an app only the rules of the
/// languages it ships.
/// </summary>
internal static class PluralRules
{
    private const string Form = "global::CushtyUI.PluralForm.";

    // One rule a method, its body over n, a CushtyUI.PluralNumber: n.Whole the whole part (CLDR's i), n.Digits how
    // many fraction digits are shown (v), n.Fraction those digits (f and t), n.Is(1) "n = 1" (1 and 1.0, not 1.5).
    private const string Million = "n.Digits == 0 && n.Whole != 0 && n.Whole % 1000000 == 0";

    private static readonly Dictionary<string, string> Bodies = new(StringComparer.Ordinal)
    {
        // English, German and most: "i = 1 and v = 0", so 1 hour, 1.0 hours, 1.5 hours.
        ["_oneOther"] = $"n.Whole == 1 && n.Digits == 0 ? {Form}One : {Form}Other",
        // Greek, Hungarian, Turkish, Bulgarian, Norwegian: "n = 1", 1.0 taking 'one' too.
        ["_nIsOne"] = $"n.Is(1) ? {Form}One : {Form}Other",
        // Danish: "n = 1 or t != 0 and i = 0,1", 0.5 and 1.5 taking 'one'.
        ["_danish"] = $"n.Is(1) || (n.Fraction != 0 && n.Whole <= 1) ? {Form}One : {Form}Other",
        ["_otherOnly"] = $"{Form}Other",
        // Spanish: "1 millón de", a million and its multiples taking 'many'.
        ["_spanish"] = $"n.Is(1) ? {Form}One : {Million} ? {Form}Many : {Form}Other",
        // Italian and European Portuguese.
        ["_italian"] = $"n.Whole == 1 && n.Digits == 0 ? {Form}One : {Million} ? {Form}Many : {Form}Other",
        // French and Brazilian Portuguese: "i = 0,1", so 0, 1 and 1.5 take 'one'.
        ["_french"] = $"n.Whole <= 1 ? {Form}One : {Million} ? {Form}Many : {Form}Other",
        ["_polish"] = $"n.Digits != 0 ? {Form}Other : n.Whole == 1 ? {Form}One "
            + $": n.Whole % 10 is >= 2 and <= 4 && n.Whole % 100 is < 12 or > 14 ? {Form}Few : {Form}Many",
        ["_eastSlavic"] = $"n.Digits != 0 ? {Form}Other : n.Whole % 10 == 1 && n.Whole % 100 != 11 ? {Form}One "
            + $": n.Whole % 10 is >= 2 and <= 4 && n.Whole % 100 is < 12 or > 14 ? {Form}Few : {Form}Many",
        ["_westSlavic"] = $"n.Digits != 0 ? {Form}Many : n.Whole == 1 ? {Form}One "
            + $": n.Whole is >= 2 and <= 4 ? {Form}Few : {Form}Other",
        ["_arabic"] = $"n.Fraction != 0 ? {Form}Other "
            + $": n.Whole switch {{ 0 => {Form}Zero, 1 => {Form}One, 2 => {Form}Two, "
            + $"_ => (n.Whole % 100) switch {{ >= 3 and <= 10 => {Form}Few, >= 11 => {Form}Many, "
            + $"_ => {Form}Other }} }}",
        ["_hebrew"] = $"(n.Whole == 1 && n.Digits == 0) || (n.Whole == 0 && n.Digits != 0) ? {Form}One "
            + $": n.Whole == 2 && n.Digits == 0 ? {Form}Two : {Form}Other",
    };

    // The forms whole numbers reach in each rule: what a key in that language should have. (Czech's 'many' is for
    // fractions alone; a key without it shows them in 'other'.)
    private static readonly Dictionary<string, string[]> Needs = new(StringComparer.Ordinal)
    {
        ["_oneOther"] = ["one", "other"],
        ["_nIsOne"] = ["one", "other"],
        ["_danish"] = ["one", "other"],
        ["_otherOnly"] = ["other"],
        ["_spanish"] = ["one", "many", "other"],
        ["_italian"] = ["one", "many", "other"],
        ["_french"] = ["one", "many", "other"],
        ["_polish"] = ["one", "few", "many", "other"],
        ["_eastSlavic"] = ["one", "few", "many", "other"],
        ["_westSlavic"] = ["one", "few", "other"],
        ["_arabic"] = ["zero", "one", "two", "few", "many", "other"],
        ["_hebrew"] = ["one", "two", "other"],
    };

    // Each language: its rule and its name in itself.
    private static readonly Dictionary<string, (string Rule, string Name)> Languages =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["en"] = ("_oneOther", "English"),
            ["de"] = ("_oneOther", "Deutsch"),
            ["nl"] = ("_oneOther", "Nederlands"),
            ["sv"] = ("_oneOther", "Svenska"),
            ["da"] = ("_danish", "Dansk"),
            ["nb"] = ("_nIsOne", "Norsk bokmål"),
            ["nn"] = ("_nIsOne", "Norsk nynorsk"),
            ["no"] = ("_nIsOne", "Norsk"),
            ["fi"] = ("_oneOther", "Suomi"),
            ["et"] = ("_oneOther", "Eesti"),
            ["el"] = ("_nIsOne", "Ελληνικά"),
            ["hu"] = ("_nIsOne", "Magyar"),
            ["tr"] = ("_nIsOne", "Türkçe"),
            ["bg"] = ("_nIsOne", "Български"),
            ["es"] = ("_spanish", "Español"),
            ["it"] = ("_italian", "Italiano"),
            ["pt-PT"] = ("_italian", "Português"),
            ["pt"] = ("_french", "Português"),
            ["fr"] = ("_french", "Français"),
            ["pl"] = ("_polish", "Polski"),
            ["ru"] = ("_eastSlavic", "Русский"),
            ["uk"] = ("_eastSlavic", "Українська"),
            ["cs"] = ("_westSlavic", "Čeština"),
            ["sk"] = ("_westSlavic", "Slovenčina"),
            ["ar"] = ("_arabic", "العربية"),
            ["he"] = ("_hebrew", "עברית"),
            ["ja"] = ("_otherOnly", "日本語"),
            ["zh"] = ("_otherOnly", "中文"),
            ["ko"] = ("_otherOnly", "한국어"),
            ["vi"] = ("_otherOnly", "Tiếng Việt"),
            ["th"] = ("_otherOnly", "ไทย"),
            ["id"] = ("_otherOnly", "Bahasa Indonesia"),
            ["ms"] = ("_otherOnly", "Bahasa Melayu"),
        };

    /// <summary>
    /// The rule for a tag, by itself or its language without the region; null for one CushtyUI lacks.
    /// </summary>
    public static PluralRule? For(string tag) =>
        Find(tag) is (string rule, _) ? new PluralRule(rule, Needs[rule]) : null;

    /// <summary>The language's name in itself, or its tag.</summary>
    public static string NameOf(string tag) => Find(tag) is (_, string name) ? name : tag;

    /// <summary>The C# expression a rule's method returns.</summary>
    public static string Body(string method) => Bodies[method];

    /// <summary>The rule a language CushtyUI has none for is given: 'one' for 1 and 'other' for the rest.</summary>
    public const string Fallback = "_oneOther";

    private static (string Rule, string Name)? Find(string tag)
    {
        if (Languages.TryGetValue(tag, out (string Rule, string Name) found))
        {
            return found;
        }

        int dash = tag.IndexOf('-');
        return dash > 0 && Languages.TryGetValue(tag.Substring(0, dash), out found) ? found : null;
    }
}

internal sealed class PluralRule(string method, string[] needs)
{
    public string Method { get; } = method;

    public string[] Needs { get; } = needs;
}
