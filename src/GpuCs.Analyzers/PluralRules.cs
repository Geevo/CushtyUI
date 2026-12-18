using System;
using System.Collections.Generic;

namespace GpuCs.Analyzers;

/// <summary>
/// CLDR's plural rules for whole numbers, written by hand from its tables for the languages gpu-cs knows, and each
/// language's name in itself. The generator writes into an app only the rules of the languages it ships. Fractions
/// (CLDR's v and f operands) come with the first app that needs them.
/// </summary>
internal static class PluralRules
{
    private const string Form = "global::GpuCs.UI.PluralForm.";

    // One rule a method, its body over n, a whole number not below 0.
    private static readonly Dictionary<string, string> Bodies = new(StringComparer.Ordinal)
    {
        ["_oneOther"] = $"n == 1 ? {Form}One : {Form}Other",
        ["_otherOnly"] = $"{Form}Other",
        // Spanish, Italian and European Portuguese: "1 millón de", a million and its multiples taking 'many'.
        ["_oneManyOther"] = $"n == 1 ? {Form}One : n % 1000000 == 0 && n != 0 ? {Form}Many : {Form}Other",
        // French and Brazilian Portuguese: 0 and 1 take 'one'.
        ["_zeroOneManyOther"] = $"n <= 1 ? {Form}One : n % 1000000 == 0 ? {Form}Many : {Form}Other",
        ["_polish"] = $"n == 1 ? {Form}One : n % 10 is >= 2 and <= 4 && n % 100 is < 12 or > 14 ? {Form}Few "
            + $": {Form}Many",
        ["_eastSlavic"] = $"n % 10 == 1 && n % 100 != 11 ? {Form}One "
            + $": n % 10 is >= 2 and <= 4 && n % 100 is < 12 or > 14 ? {Form}Few : {Form}Many",
        ["_westSlavic"] = $"n == 1 ? {Form}One : n is >= 2 and <= 4 ? {Form}Few : {Form}Other",
        ["_arabic"] = $"n switch {{ 0 => {Form}Zero, 1 => {Form}One, 2 => {Form}Two, _ => (n % 100) switch "
            + $"{{ >= 3 and <= 10 => {Form}Few, >= 11 => {Form}Many, _ => {Form}Other }} }}",
        ["_hebrew"] = $"n == 1 ? {Form}One : n == 2 ? {Form}Two : {Form}Other",
    };

    // The forms whole numbers reach in each rule: what a key in that language should have.
    private static readonly Dictionary<string, string[]> Needs = new(StringComparer.Ordinal)
    {
        ["_oneOther"] = ["one", "other"],
        ["_otherOnly"] = ["other"],
        ["_oneManyOther"] = ["one", "many", "other"],
        ["_zeroOneManyOther"] = ["one", "many", "other"],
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
            ["da"] = ("_oneOther", "Dansk"),
            ["nb"] = ("_oneOther", "Norsk bokmål"),
            ["nn"] = ("_oneOther", "Norsk nynorsk"),
            ["no"] = ("_oneOther", "Norsk"),
            ["fi"] = ("_oneOther", "Suomi"),
            ["et"] = ("_oneOther", "Eesti"),
            ["el"] = ("_oneOther", "Ελληνικά"),
            ["hu"] = ("_oneOther", "Magyar"),
            ["tr"] = ("_oneOther", "Türkçe"),
            ["bg"] = ("_oneOther", "Български"),
            ["es"] = ("_oneManyOther", "Español"),
            ["it"] = ("_oneManyOther", "Italiano"),
            ["pt-PT"] = ("_oneManyOther", "Português"),
            ["pt"] = ("_zeroOneManyOther", "Português"),
            ["fr"] = ("_zeroOneManyOther", "Français"),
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

    /// <summary>The rule for a tag, by itself or its language without the region; null for one gpu-cs lacks.</summary>
    public static PluralRule? For(string tag) =>
        Find(tag) is (string rule, _) ? new PluralRule(rule, Needs[rule]) : null;

    /// <summary>The language's name in itself, or its tag.</summary>
    public static string NameOf(string tag) => Find(tag) is (_, string name) ? name : tag;

    /// <summary>The C# expression a rule's method returns.</summary>
    public static string Body(string method) => Bodies[method];

    /// <summary>The rule a language gpu-cs has none for is given: 'one' for 1 and 'other' for the rest.</summary>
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
