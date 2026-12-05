using System.Globalization;
using System.Text;
using RecursiveAI.OneEcma.Intl.Data;

namespace RecursiveAI.OneEcma.Intl;

/// <summary>One piece of a formatted date (ECMA-402 <c>formatToParts</c> element); <see cref="Source"/> is set for range formatting.</summary>
internal readonly record struct DateTimePart(string Type, string Value, string? Source = null);

/// <summary>Inputs for <see cref="DateTimeFormatService"/> (the Intl.DateTimeFormat constructor options). Null means undefined.</summary>
internal sealed record DateTimeFormatOptions
{
    internal string? LocaleMatcher { get; init; }
    internal string? Calendar { get; init; }
    internal string? NumberingSystem { get; init; }

    /// <summary><c>hour12</c>; when set, <see cref="HourCycle"/> is ignored (ECMA-402 11.1.2).</summary>
    internal bool? Hour12 { get; init; }

    internal string? HourCycle { get; init; }
    internal string? TimeZone { get; init; }
    internal string? Weekday { get; init; }
    internal string? Era { get; init; }
    internal string? Year { get; init; }
    internal string? Month { get; init; }
    internal string? Day { get; init; }
    internal string? DayPeriod { get; init; }
    internal string? Hour { get; init; }
    internal string? Minute { get; init; }
    internal string? Second { get; init; }

    /// <summary>The integer 1 to 3, already converted from the option value.</summary>
    internal int? FractionalSecondDigits { get; init; }

    internal string? TimeZoneName { get; init; }
    internal string? FormatMatcher { get; init; }
    internal string? DateStyle { get; init; }
    internal string? TimeStyle { get; init; }
}

/// <summary>
/// Intl.DateTimeFormat (ECMA-402 section 11) over CLDR patterns for the Gregorian calendar and Latin digits. The instant is
/// epoch milliseconds, the zone offset comes from an <see cref="ITimeZoneSource"/>; nothing reads the machine clock or zone.
/// </summary>
internal sealed partial class DateTimeFormatService
{
    private readonly ITimeZoneSource _zones;
    private DataTree _data = null!;
    private List<PatternToken> _tokens = [];
    private bool _hasMinute, _hasSecond;
    private string _dataLocale = "";
    private string? _datePart, _timePart, _glue, _skeleton;
    private char _hourLetter = 'H';
    private Func<bool, bool, bool, DateTimeFormatService>? _widen;
    private string _zoneKey = "UTC";
    private Calendars.CalendarSystem _cal = null!;
    private CalendarData _calData = null!;

    private DateTimeFormatService(ITimeZoneSource zones) => _zones = zones;

    /// <summary>The resolved locale tag.</summary>
    internal string Locale { get; private set; } = "";

    /// <summary>The resolved calendar type, such as <c>gregory</c> or <c>islamic-umalqura</c>.</summary>
    internal string Calendar => _calData.CalendarId;

    /// <summary>The resolved numbering system; the numeric fields are written with its digits.</summary>
    internal string NumberingSystem { get; init; } = "latn";

    /// <summary>The canonical time zone id (an IANA name, <c>UTC</c> or an offset such as <c>+05:30</c>).</summary>
    internal string TimeZone { get; private set; } = "UTC";

    /// <summary>The resolved <c>hourCycle</c> (<c>h11</c>, <c>h12</c>, <c>h23</c>, <c>h24</c>); null when the format shows no hour.</summary>
    internal string? HourCycle { get; private set; }

    /// <summary>True for 12-hour cycles; null when <see cref="HourCycle"/> is null.</summary>
    internal bool? Hour12 => HourCycle is null ? null : HourCycle is "h11" or "h12";

    internal string? Weekday { get; private set; }
    internal string? Era { get; private set; }
    internal string? Year { get; private set; }
    internal string? Month { get; private set; }
    internal string? Day { get; private set; }
    internal string? DayPeriod { get; private set; }
    internal string? Hour { get; private set; }
    internal string? Minute { get; private set; }
    internal string? Second { get; private set; }
    internal int? FractionalSecondDigits { get; private set; }
    internal string? TimeZoneName { get; private set; }
    internal string? DateStyle { get; private set; }
    internal string? TimeStyle { get; private set; }

    /// <summary>The CLDR pattern in use, for example <c>MMM d, y</c>.</summary>
    internal string Pattern { get; private set; } = "";

    // ---------------------------------------------------------------- formatting

    /// <summary>Formats an instant (epoch milliseconds) as one string.</summary>
    /// <exception cref="IntlException">The value is not a finite time value within the Date range (RangeError).</exception>
    internal string Format(double epochMs) => Join(FormatToParts(epochMs));

    /// <summary>Formats an instant as typed parts (ECMA-402 11.5.5 PartitionDateTimePattern).</summary>
    /// <exception cref="IntlException">The value is not a finite time value within the Date range (RangeError).</exception>
    internal List<DateTimePart> FormatToParts(double epochMs, bool clip = true)
    {
        double t = clip ? CheckTime(epochMs) : Math.Floor(epochMs) + 0.0;
        return FormatWith(_tokens, t, Fields(t), null);
    }

    internal static string Join(List<DateTimePart> parts)
    {
        var sb = new StringBuilder();
        foreach (DateTimePart p in parts)
        {
            sb.Append(p.Value);
        }

        return sb.ToString();
    }

    internal static double CheckTime(double epochMs)
    {
        if (!double.IsFinite(epochMs) || Math.Abs(epochMs) > 8.64e15)
        {
            throw IntlException.Range("Invalid time value");
        }

        return Math.Truncate(epochMs) + 0.0;
    }

    /// <summary>The calendar fields of an instant in the format's time zone.</summary>
    internal readonly record struct LocalFields(long Year, int Month, int Day, int Weekday, int Hour, int Minute, int Second, int Millisecond, TimeZoneOffset Offset, double Instant)
    {
        /// <summary>The CLDR era key of the date (<c>0</c>, <c>1</c>, a Japanese era number); null when the calendar has no eras.</summary>
        internal string? EraKey { get; init; }

        /// <summary>The year within its era, as the pattern letter <c>y</c> writes it.</summary>
        internal long EraYear { get; init; }

        /// <summary>The CLDR month key naming the month (<c>5</c>, <c>7-yeartype-leap</c>); null means the ordinal <see cref="Month"/>.</summary>
        internal string? MonthKey { get; init; }

        /// <summary>True in a leap month of a lunisolar calendar, which has its own name pattern.</summary>
        internal bool LeapMonth { get; init; }

        /// <summary>The month number a numeric month shows (the month code's number for lunisolar calendars, the ordinal month otherwise).</summary>
        internal int MonthNumber { get; init; }
    }

    internal LocalFields Fields(double t)
    {
        TimeZoneOffset off;
        if (TimeZoneData.IsOffsetId(_zoneKey))
        {
            off = new TimeZoneOffset(TimeZoneData.OffsetOf(_zoneKey), false);
        }
        else if (!_zones.TryGetOffset(_zoneKey, t, out off))
        {
            throw IntlException.Range($"Invalid time zone specified: {_zoneKey}");
        }

        double local = t + off.OffsetMs;
        double dayD = Math.Floor(local / 86400000.0);
        int msInDay = (int)(local - (dayD * 86400000.0));
        long days = (long)dayD;
        if (!_calData.IsGregorian)
        {
            return CalendarFields(t, off, days, msInDay);
        }

        // Days to civil date in the proleptic Gregorian calendar.
        long z = days + 719468;
        long era = (z >= 0 ? z : z - 146096) / 146097;
        long doe = z - (era * 146097);
        long yoe = (doe - (doe / 1460) + (doe / 36524) - (doe / 146096)) / 365;
        long y = yoe + (era * 400);
        long doy = doe - ((365 * yoe) + (yoe / 4) - (yoe / 100));
        long mp = ((5 * doy) + 2) / 153;
        int d = (int)(doy - (((153 * mp) + 2) / 5) + 1);
        int m = (int)(mp < 10 ? mp + 3 : mp - 9);
        if (m <= 2)
        {
            y++;
        }

        int weekday = (int)(((days % 7) + 11) % 7);   // 1970-01-01 was a Thursday (4)
        return new LocalFields(y, m, d, weekday, msInDay / 3600000, msInDay / 60000 % 60, msInDay / 1000 % 60, msInDay % 1000, off, t)
        {
            EraKey = y > 0 ? "1" : "0",
            EraYear = y > 0 ? y : 1 - y,
            MonthNumber = m,
        };
    }

    // The fields of a date in a non-Gregorian calendar, from the calendar core.
    private LocalFields CalendarFields(double t, TimeZoneOffset off, long days, int msInDay)
    {
        Calendars.CalendarDate cd = _cal.FromEpochDays(days);
        int weekday = (int)(((days % 7) + 11) % 7);
        string id = _calData.CalendarId;
        string? eraKey = cd.Era is null ? null : EraKeyOf(id, cd.Era);
        long eraYear = cd.EraYear is { } ey ? ey : (id == "iso8601" && cd.Year <= 0 ? 1 - cd.Year : cd.Year);
        string? monthKey = null;
        bool leap = false;
        int number = cd.Month;
        if (Calendars.MonthCodes.TryParse(cd.MonthCode, out int codeNumber, out bool codeLeap))
        {
            switch (id)
            {
                case "chinese" or "dangi":
                    monthKey = codeNumber.ToString(NumberFormatInfo.InvariantInfo);
                    leap = codeLeap;
                    number = codeNumber;
                    break;
                case "hebrew":
                    // CLDR numbers the Hebrew months of a leap year 1 to 13 with Adar I as 6; Adar is 7, and Adar II 7 of a leap year.
                    monthKey = codeLeap ? "6" : codeNumber == 6 ? (_cal.IsLeapYear(cd.Year) ? "7-yeartype-leap" : "7") : (codeNumber > 6 ? codeNumber + 1 : codeNumber).ToString(NumberFormatInfo.InvariantInfo);
                    break;
            }
        }

        return new LocalFields(cd.Year, cd.Month, cd.Day, weekday, msInDay / 3600000, msInDay / 60000 % 60, msInDay / 1000 % 60, msInDay % 1000, off, t)
        {
            EraKey = eraKey,
            EraYear = eraYear,
            MonthKey = monthKey,
            LeapMonth = leap,
            MonthNumber = number,
        };
    }

    // CLDR numbers eras by position in the calendar's era list (ca-*.json, eras): Gregorian 0 = BC, 1 = AD; Japanese 232 = Meiji ... 236 = Reiwa.
    private static string EraKeyOf(string calendar, string era) => era switch
    {
        "ce" => calendar == "japanese" ? "ce" : "1",
        "bce" => calendar == "japanese" ? "bce" : "0",
        "roc" or "bh" => "1",
        "am" => calendar == "hebrew" ? "0" : "1",
        "meiji" => "232",
        "taisho" => "233",
        "showa" => "234",
        "heisei" => "235",
        "reiwa" => "236",
        _ => "0",
    };

    internal List<DateTimePart> FormatWith(List<PatternToken> tokens, double t, LocalFields f, string? source)
    {
        var parts = new List<DateTimePart>(tokens.Count);
        foreach (PatternToken tok in tokens)
        {
            if (!tok.IsField)
            {
                parts.Add(new DateTimePart("literal", LiteralText(tok.Literal), source));
                continue;
            }

            (string type, string value) = Field(tok, f);
            if (value.Length > 0)
            {
                parts.Add(new DateTimePart(type, value, source));
            }
        }

        return parts;
    }

    // Fields written as digits: the names of months and weekdays are words and keep their text.
    private static bool IsNumericField(PatternToken tok, string type) => type switch
    {
        "year" or "day" or "hour" or "minute" or "second" or "fractionalSecond" or "timeZoneName" => true,
        "month" or "weekday" => tok.Count <= 2,
        _ => false,
    };

    private static string Pad(long n, int width)
    {
        string s = n.ToString(NumberFormatInfo.InvariantInfo);
        return s.Length >= width ? s : new string('0', width - s.Length) + s;
    }

    // The text of one field with the digits of the numbering system.
    private (string Type, string Value) Field(PatternToken tok, LocalFields f)
    {
        (string type, string value) = RawField(tok, f);
        if (NumberingSystem != "latn" && IsNumericField(tok, type))
        {
            value = NumberingSystems.Map(value, NumberingSystem);
        }

        return (type, value);
    }

    // Literal pattern text: the placeholder the pattern generator leaves for the decimal separator becomes the numbering system's.
    internal string LiteralText(string literal)
    {
        if (literal.IndexOf(DateTimePatternGenerator.DecimalPlaceholder) < 0)
        {
            return literal;
        }

        string sym = NumberingSystems.DataSuffix(_data, "symbols", NumberingSystem);
        string dec = _data.GetString("numbers", "symbols" + sym, "decimal") ?? ".";
        return literal.Replace(DateTimePatternGenerator.DecimalPlaceholder.ToString(), dec, StringComparison.Ordinal);
    }

    private (string Type, string Value) RawField(PatternToken tok, LocalFields f)
    {
        int n = tok.Count;
        DateNames names = DateNames.For(_dataLocale, _data, _calData);
        switch (tok.Letter)
        {
            case 'G':
                return ("era", f.EraKey is null ? "" : names.Era(n, f.EraKey));
            case 'y':
            case 'Y':
                return ("year", n == 2 ? Pad(f.EraYear % 100, 2) : Pad(f.EraYear, n));
            case 'u':
                return ("year", Pad(f.Year, n));
            case 'r':
                // The Gregorian year in which the year of a lunisolar calendar begins; for the calendars without a cycle it is the year itself.
                return (_calData.CalendarId is "chinese" or "dangi" ? "relatedYear" : "year", Pad(f.Year, n));
            case 'U':
                return ("yearName", names.CyclicYear(n, (int)(Calendars.Floor.Mod(f.Year - 4, 60) + 1)));
            case 'M':
            case 'L':
                if (n <= 2)
                {
                    string digits = Pad(f.MonthNumber, n);
                    return ("month", f.LeapMonth ? names.NumericLeapMonth(digits) : digits);
                }

                return ("month", names.Month(f.MonthKey ?? f.Month.ToString(NumberFormatInfo.InvariantInfo), n, tok.Letter == 'L', f.LeapMonth));
            case 'd':
                return ("day", Pad(f.Day, n));
            case 'E':
                return ("weekday", names.Weekday(f.Weekday, n, false));
            case 'c':
            case 'e':
                return ("weekday", n <= 2 ? Pad(f.Weekday == 0 ? 7 : f.Weekday, n) : names.Weekday(f.Weekday, n, tok.Letter == 'c'));
            case 'a':
                return ("dayPeriod", names.AmPm(f.Hour >= 12, n));
            case 'b':
                return ("dayPeriod", names.AmPmNoonMidnight(f.Hour, f.Minute, f.Second, n));
            case 'B':
                return ("dayPeriod", names.Flexible(f.Hour, _hasMinute ? f.Minute : 0, _hasSecond ? f.Second : 0, n));
            case 'h':
                return ("hour", Pad(f.Hour % 12 == 0 ? 12 : f.Hour % 12, n));
            case 'H':
                return ("hour", Pad(f.Hour, n));
            case 'K':
                return ("hour", Pad(f.Hour % 12, n));
            case 'k':
                return ("hour", Pad(f.Hour == 0 ? 24 : f.Hour, n));
            case 'm':
                return ("minute", Pad(f.Minute, n));
            case 's':
                return ("second", Pad(f.Second, n));
            case 'S':
            {
                // Digits are truncated, never rounded (ECMA-402 11.5.5 step on fractionalSecondDigits).
                string ms = Pad(f.Millisecond, 3);
                return ("fractionalSecond", n <= 3 ? ms[..n] : ms + new string('0', n - 3));
            }

            case 'z':
                return ("timeZoneName", ZoneName(n >= 4 ? ZoneNameStyle.Long : ZoneNameStyle.Short, f));
            case 'v':
                return ("timeZoneName", ZoneName(n >= 4 ? ZoneNameStyle.LongGeneric : ZoneNameStyle.ShortGeneric, f));
            case 'O':
                return ("timeZoneName", ZoneName(n >= 4 ? ZoneNameStyle.LongOffset : ZoneNameStyle.ShortOffset, f));
            case 'Z':
            case 'V':
            case 'X':
            case 'x':
                return ("timeZoneName", ZoneName(ZoneNameStyle.LongOffset, f));
            default:
                return ("unknown", new string(tok.Letter, n));
        }
    }

    private string ZoneName(ZoneNameStyle style, LocalFields f) =>
        TimeZoneNames.Format(_data, _zoneKey, f.Instant, f.Offset, style, t => _zones.TryGetOffset(_zoneKey, t, out TimeZoneOffset o) ? o : null);
}
