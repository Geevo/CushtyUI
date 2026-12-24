using System;
using System.Collections.Generic;

namespace CushtyUI.Analyzers;

/// <summary>
/// How each language CushtyUI knows writes numbers and dates, from CLDR, written by hand: what the generator gives an
/// app for each language it ships (and nothing for one it doesn't), read at run time by <c>LanguageCulture.Make</c>
/// into a culture cloned from the invariant one. English is the invariant culture's own, so it has none. One string a
/// language, its fields split by '|' and a list's items by ';', in <c>LanguageCulture</c>'s order:
/// decimal | group | percent symbol | percent patterns (positive;negative) | currency patterns (positive;negative)
/// | months | abbreviated months | days, Sunday first | abbreviated days | shortest days | first day of week
/// | short date | long date | short time | long time | month and day | year and month | AM | PM | date separator.
/// Digits are Latin in every language: .NET writes no others.
/// </summary>
internal static class CultureData
{
    private static readonly Dictionary<string, string[]> Languages = new(StringComparer.OrdinalIgnoreCase)
    {
        ["fr"] =
        [
            ",", "\u202F", "\u202F%", "1;1", "3;8",
            "janvier;février;mars;avril;mai;juin;juillet;août;septembre;octobre;novembre;décembre",
            "janv.;févr.;mars;avr.;mai;juin;juil.;août;sept.;oct.;nov.;déc.",
            "dimanche;lundi;mardi;mercredi;jeudi;vendredi;samedi",
            "dim.;lun.;mar.;mer.;jeu.;ven.;sam.",
            "D;L;M;M;J;V;S",
            "1", "dd/MM/yyyy", "dddd d MMMM yyyy", "HH:mm", "HH:mm:ss", "d MMMM", "MMMM yyyy", "AM", "PM", "/",
        ],
        ["de"] =
        [
            ",", ".", "\u00A0%", "1;1", "3;8",
            "Januar;Februar;März;April;Mai;Juni;Juli;August;September;Oktober;November;Dezember",
            "Jan.;Feb.;März;Apr.;Mai;Juni;Juli;Aug.;Sept.;Okt.;Nov.;Dez.",
            "Sonntag;Montag;Dienstag;Mittwoch;Donnerstag;Freitag;Samstag",
            "So.;Mo.;Di.;Mi.;Do.;Fr.;Sa.",
            "S;M;D;M;D;F;S",
            "1", "dd.MM.yyyy", "dddd, d. MMMM yyyy", "HH:mm", "HH:mm:ss", "d. MMMM", "MMMM yyyy", "AM", "PM", ".",
        ],
        ["es"] =
        [
            ",", ".", "\u00A0%", "1;1", "3;8",
            "enero;febrero;marzo;abril;mayo;junio;julio;agosto;septiembre;octubre;noviembre;diciembre",
            "ene;feb;mar;abr;may;jun;jul;ago;sept;oct;nov;dic",
            "domingo;lunes;martes;miércoles;jueves;viernes;sábado",
            "dom;lun;mar;mié;jue;vie;sáb",
            "D;L;M;X;J;V;S",
            "1", "dd/MM/yyyy", "dddd, d 'de' MMMM 'de' yyyy", "H:mm", "H:mm:ss", "d 'de' MMMM", "MMMM 'de' yyyy",
            "a.\u00A0m.", "p.\u00A0m.", "/",
        ],
        // Arabic with Latin digits, as in much of North Africa and on most screens; Saturday first, as CLDR's ar
        // (Egypt) has it.
        ["ar"] =
        [
            ".", ",", "\u200E%\u200E", "1;1", "3;8",
            "يناير;فبراير;مارس;أبريل;مايو;يونيو;يوليو;أغسطس;سبتمبر;أكتوبر;نوفمبر;ديسمبر",
            "يناير;فبراير;مارس;أبريل;مايو;يونيو;يوليو;أغسطس;سبتمبر;أكتوبر;نوفمبر;ديسمبر",
            "الأحد;الاثنين;الثلاثاء;الأربعاء;الخميس;الجمعة;السبت",
            "الأحد;الاثنين;الثلاثاء;الأربعاء;الخميس;الجمعة;السبت",
            "ح;ن;ث;ر;خ;ج;س",
            "6", "d\u200F/M\u200F/yyyy", "dddd، d MMMM yyyy", "h:mm tt", "h:mm:ss tt", "d MMMM", "MMMM yyyy",
            "ص", "م", "/",
        ],
        ["he"] =
        [
            ".", ",", "%", "1;1", "3;8",
            "ינואר;פברואר;מרץ;אפריל;מאי;יוני;יולי;אוגוסט;ספטמבר;אוקטובר;נובמבר;דצמבר",
            "ינו׳;פבר׳;מרץ;אפר׳;מאי;יוני;יולי;אוג׳;ספט׳;אוק׳;נוב׳;דצמ׳",
            "יום ראשון;יום שני;יום שלישי;יום רביעי;יום חמישי;יום שישי;יום שבת",
            "יום א׳;יום ב׳;יום ג׳;יום ד׳;יום ה׳;יום ו׳;שבת",
            "א׳;ב׳;ג׳;ד׳;ה׳;ו׳;ש׳",
            "0", "d.M.yyyy", "dddd, d בMMMM yyyy", "H:mm", "H:mm:ss", "d בMMMM", "MMMM yyyy", "לפנה״צ", "אחה״צ", ".",
        ],
    };

    /// <summary>
    /// The language's data as one string; null where it writes as English does, or CushtyUI lacks it.
    /// </summary>
    public static string? For(string tag)
    {
        if (!Languages.TryGetValue(tag, out string[]? fields))
        {
            int dash = tag.IndexOf('-');
            if (dash <= 0 || !Languages.TryGetValue(tag.Substring(0, dash), out fields))
            {
                return null;
            }
        }

        return string.Join("|", fields);
    }

    /// <summary>Whether CushtyUI has the language's number and date data (or it writes as English does).</summary>
    public static bool Has(string tag) =>
        For(tag) != null
        || tag.StartsWith("en", StringComparison.OrdinalIgnoreCase)
        || tag.StartsWith("pseudo", StringComparison.Ordinal);
}
