using System.ComponentModel;
using System.Globalization;

namespace CushtyUI;

/// <summary>
/// A language's way of writing numbers and dates as a culture .NET formats with, cloned from the invariant one and
/// filled in from CLDR's data: what the generator writes into an app for each language it ships, so a hole and every
/// <c>TryFormat</c> follow the language with no culture data in the system (CushtyUI builds with invariant
/// globalisation).
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class LanguageCulture
{
    private const char Field = '|';
    private const char Item = ';';

    /// <summary>A culture from the generator's data: fields split by '|', a list's items by ';'.</summary>
    public static CultureInfo Make(string data)
    {
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        NumberFormatInfo numbers = culture.NumberFormat;
        DateTimeFormatInfo dates = culture.DateTimeFormat;
        var fields = new FieldReader(data);
        numbers.NumberDecimalSeparator = numbers.PercentDecimalSeparator = numbers.CurrencyDecimalSeparator =
            fields.Next();
        numbers.NumberGroupSeparator = numbers.PercentGroupSeparator = numbers.CurrencyGroupSeparator = fields.Next();
        numbers.PercentSymbol = fields.Next();
        string[] percent = fields.List();
        numbers.PercentPositivePattern = int.Parse(percent[0], CultureInfo.InvariantCulture);
        numbers.PercentNegativePattern = int.Parse(percent[1], CultureInfo.InvariantCulture);
        string[] currency = fields.List();
        numbers.CurrencyPositivePattern = int.Parse(currency[0], CultureInfo.InvariantCulture);
        numbers.CurrencyNegativePattern = int.Parse(currency[1], CultureInfo.InvariantCulture);
        dates.MonthNames = dates.MonthGenitiveNames = [.. fields.List(), ""];
        dates.AbbreviatedMonthNames = dates.AbbreviatedMonthGenitiveNames = [.. fields.List(), ""];
        dates.DayNames = fields.List();
        dates.AbbreviatedDayNames = fields.List();
        dates.ShortestDayNames = fields.List();
        dates.FirstDayOfWeek = (DayOfWeek)int.Parse(fields.Next(), CultureInfo.InvariantCulture);
        dates.ShortDatePattern = fields.Next();
        dates.LongDatePattern = fields.Next();
        dates.ShortTimePattern = fields.Next();
        dates.LongTimePattern = fields.Next();
        dates.MonthDayPattern = fields.Next();
        dates.YearMonthPattern = fields.Next();
        dates.AMDesignator = fields.Next();
        dates.PMDesignator = fields.Next();
        dates.DateSeparator = fields.Next();
        dates.FullDateTimePattern = dates.LongDatePattern + " " + dates.LongTimePattern;
        return culture;
    }

    private ref struct FieldReader(string data)
    {
        private int _at;

        public string Next()
        {
            int end = data.IndexOf(Field, _at);
            end = end < 0 ? data.Length : end;
            string field = data[_at..end];
            _at = end + 1;
            return field;
        }

        public string[] List() => Next().Split(Item);
    }
}
