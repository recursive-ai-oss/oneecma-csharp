using System.Collections.Concurrent;
using System.Globalization;
using RecursiveAI.OneEcma.Intl.Data;

namespace RecursiveAI.OneEcma.Intl;

/// <summary>
/// The names a Gregorian pattern needs for one locale: months, weekdays, eras, am/pm and flexible day periods
/// (CLDR <c>ca-gregorian</c> and the supplemental day period rules). Loaded once per locale.
/// </summary>
internal sealed class DateNames
{
    private static readonly ConcurrentDictionary<string, DateNames> Cache = new(StringComparer.Ordinal);
    private static readonly string[] DayKeys = ["sun", "mon", "tue", "wed", "thu", "fri", "sat"];
    private static readonly string[] Widths = ["abbreviated", "wide", "narrow", "short"];

    private readonly Dictionary<string, string>[] _months = new Dictionary<string, string>[2 * 3];     // [standalone * 3 + width] -> month key -> name; width: abbreviated, wide, narrow
    private readonly Dictionary<string, string> _leapPatterns = new(StringComparer.Ordinal);       // "format|abbreviated" ... "numeric" -> pattern with {0}
    private readonly string[][] _days = new string[2 * 4][];       // [standalone * 4 + width], width: abbreviated, wide, narrow, short
    private readonly Dictionary<string, string>[] _eras = new Dictionary<string, string>[3];   // abbreviated, wide, narrow: era key -> name
    private readonly string[][] _gregorianEras = new string[3][];
    private readonly Dictionary<string, string>[] _cyclicYears = new Dictionary<string, string>[3];   // abbreviated, wide, narrow: cycle index (1..60) -> name
    private readonly Dictionary<string, string>[] _periods = new Dictionary<string, string>[3];   // format: abbreviated, wide, narrow
    private readonly List<(string Name, int From, int Before)> _rules = [];
    private readonly bool _hasNoon;

    private DateNames(DataTree d, CalendarData cal)
    {
        for (int s = 0; s < 2; s++)
        {
            string ctx = s == 0 ? "format" : "stand-alone";
            for (int w = 0; w < 3; w++)
            {
                var months = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (string key in cal.GetKeys("months", ctx, Widths[w]))
                {
                    if (cal.GetString("months", ctx, Widths[w], key) is { } name)
                    {
                        months[key] = name;
                    }
                }

                _months[(s * 3) + w] = months;
                if (cal.GetString("monthPatterns", ctx, Widths[w], "leap") is { } leap)
                {
                    _leapPatterns[ctx + "|" + Widths[w]] = leap;
                }
            }

            for (int w = 0; w < 4; w++)
            {
                var days = new string[7];
                for (int i = 0; i < 7; i++)
                {
                    days[i] = d.GetString("gregorian", "days", ctx, Widths[w], DayKeys[i]) ?? "";
                }

                _days[(s * 4) + w] = days;
            }
        }

        string[] eraKeys = ["eraAbbr", "eraNames", "eraNarrow"];
        for (int i = 0; i < 3; i++)
        {
            var eras = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string key in cal.GetKeys("eras", eraKeys[i]))
            {
                if (cal.GetString("eras", eraKeys[i], key) is { } name)
                {
                    eras[key] = name;
                }
            }

            _eras[i] = eras;
        }

        for (int i = 0; i < 3; i++)
        {
            _gregorianEras[i] = [d.GetString("gregorian", "eras", eraKeys[i], "0") ?? "", d.GetString("gregorian", "eras", eraKeys[i], "1") ?? ""];
        }

        if (cal.GetString("monthPatterns", "numeric", "all", "leap") is { } numericLeap)
        {
            _leapPatterns["numeric"] = numericLeap;
        }

        // Cyclic year names (Chinese and Dangi calendars), the sexagenary cycle.
        for (int w = 0; w < 3; w++)
        {
            var names = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string key in cal.GetKeys("cyclicNameSets", "years", "format", Widths[w]))
            {
                if (cal.GetString("cyclicNameSets", "years", "format", Widths[w], key) is { } name)
                {
                    names[key] = name;
                }
            }

            _cyclicYears[w] = names;
        }

        for (int w = 0; w < 3; w++)
        {
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string key in d.GetKeys("gregorian", "dayPeriods", "format", Widths[w]))
            {
                if (d.GetString("gregorian", "dayPeriods", "format", Widths[w], key) is { } v)
                {
                    map[key] = v;
                }
            }

            _periods[w] = map;
        }

        // A locale that has wide AM/PM names of its own but no abbreviated ones would show the root's "AM"/"PM" through inheritance;
        // the reference formatter shows its wide names instead (ko: "오전"/"오후"), so an abbreviated name equal to the root's is replaced.
        DataTree rootData = CldrData.GetLocale("und");
        foreach (string key in new[] { "am", "pm" })
        {
            if (d.Id != "und" && _periods[0].TryGetValue(key, out string? abbr) && abbr == rootData.GetString("gregorian", "dayPeriods", "format", Widths[0], key)
                && _periods[1].TryGetValue(key, out string? wide))
            {
                _periods[0][key] = wide;
            }
        }

        // Flexible day period rules: by language, e.g. "en" or "es" (the regional data locale falls back to its language).
        DataTree sup = CldrData.Supplemental;
        string lang = d.Id.Split('-')[0];
        string? rulesKey = sup.GetKeys("dayPeriodRules").Contains(d.Id.Replace('-', '_')) ? d.Id.Replace('-', '_') : sup.GetKeys("dayPeriodRules").Contains(lang) ? lang : null;
        if (rulesKey is not null)
        {
            foreach (string period in sup.GetKeys("dayPeriodRules", rulesKey))
            {
                if (period == "noon")
                {
                    _hasNoon = true;
                }
                else if (sup.GetString("dayPeriodRules", rulesKey, period, "_from") is { } from && sup.GetString("dayPeriodRules", rulesKey, period, "_before") is { } before)
                {
                    _rules.Add((period, Minutes(from), Minutes(before)));
                }
            }
        }
    }

    private static int Minutes(string hhmm) => (int.Parse(hhmm[..2], NumberFormatInfo.InvariantInfo) * 60) + int.Parse(hhmm[3..5], NumberFormatInfo.InvariantInfo);

    internal static DateNames For(string dataLocale, DataTree data, CalendarData calendar) =>
        Cache.GetOrAdd(dataLocale + "|" + calendar.CalendarId, _ => new DateNames(data, calendar));

    private static int WidthIndex(int count) => count switch { <= 3 => 0, 4 => 1, _ => 2 };

    /// <summary>The era name for a CLDR era key (<c>0</c>, <c>1</c>, a Japanese era number); empty when the calendar has none.</summary>
    internal string Era(int count, string eraKey)
    {
        // Before the first Japanese era the calendar counts Gregorian years and uses the Gregorian era names.
        if (eraKey is "ce" or "bce")
        {
            return _gregorianEras[WidthIndex(count)][eraKey == "ce" ? 1 : 0];
        }

        return _eras[WidthIndex(count)].TryGetValue(eraKey, out string? name) ? name : "";
    }

    /// <summary>The month name for a CLDR month key (<c>5</c>, <c>7-yeartype-leap</c>); a leap month is the name inside the locale's leap pattern.</summary>
    internal string Month(string monthKey, int count, bool standalone, bool leap)
    {
        int w = WidthIndex(count);
        string name = _months[((standalone ? 1 : 0) * 3) + w].TryGetValue(monthKey, out string? n) ? n : "";
        if (leap && _leapPatterns.TryGetValue((standalone ? "stand-alone" : "format") + "|" + Widths[w], out string? pattern))
        {
            return pattern.Replace("{0}", name, StringComparison.Ordinal);
        }

        return name;
    }

    /// <summary>A numeric month written for a leap month of a lunisolar calendar (<c>5bis</c>).</summary>
    internal string NumericLeapMonth(string digits) =>
        _leapPatterns.TryGetValue("numeric", out string? pattern) ? pattern.Replace("{0}", digits, StringComparison.Ordinal) : digits;

    /// <summary>The name of year <paramref name="cycleIndex"/> (1..60) of the sexagenary cycle; empty when the calendar has none.</summary>
    internal string CyclicYear(int count, int cycleIndex) =>
        _cyclicYears[WidthIndex(count)].TryGetValue(cycleIndex.ToString(NumberFormatInfo.InvariantInfo), out string? name) ? name : "";

    internal string Weekday(int weekday, int count, bool standalone) =>
        _days[((standalone ? 1 : 0) * 4) + (count == 6 ? 3 : WidthIndex(count))][weekday];

    internal string AmPm(bool pm, int count) => Period(pm ? "pm" : "am", count) ?? "";

    private string? Period(string key, int count) => _periods[WidthIndex(count)].TryGetValue(key, out string? v) ? v : null;

    /// <summary>Pattern letter <c>b</c>: am, pm, and noon or midnight at exactly 12:00 and 00:00.</summary>
    internal string AmPmNoonMidnight(int hour, int minute, int second, int count)
    {
        if (minute == 0 && second == 0)
        {
            if (hour == 12 && Period("noon", count) is { } noon)
            {
                return noon;
            }

            if (hour == 0 && Period("midnight", count) is { } midnight)
            {
                return midnight;
            }
        }

        return AmPm(hour >= 12, count);
    }

    /// <summary>
    /// Pattern letter <c>B</c>: the flexible day period (morning, afternoon, ...) of the locale's rules (UTS #35, Day Periods).
    /// Noon is used at exactly 12:00; midnight is not used, the hour 0 belongs to the night.
    /// </summary>
    internal string Flexible(int hour, int minute, int second, int count)
    {
        if (hour == 12 && minute == 0 && second == 0 && _hasNoon && Period("noon", count) is { } noon)
        {
            return noon;
        }

        int at = (hour * 60) + minute;
        foreach (var (name, from, before) in _rules)
        {
            bool inside = from < before ? at >= from && at < before : at >= from || at < before;
            if (inside && Period(name, count) is { } v)
            {
                return v;
            }
        }

        return AmPm(hour >= 12, count);
    }
}
