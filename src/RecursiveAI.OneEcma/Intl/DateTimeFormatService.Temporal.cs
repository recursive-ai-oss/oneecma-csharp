namespace RecursiveAI.OneEcma.Intl;

/// <summary>The Temporal types an Intl.DateTimeFormat can format; each has its own format (ECMA-402 Temporal integration).</summary>
internal enum TemporalKind { Date, YearMonth, MonthDay, Time, DateTime, Instant }

internal sealed partial class DateTimeFormatService
{
    /// <summary>What <see cref="Create"/> was given, so the per-type formats can be derived from the same options.</summary>
    private sealed record Origin(IReadOnlyList<string> Locales, DateTimeFormatOptions Options, string DefaultLocale, string DefaultTimeZone, ITimeZoneSource Zones, bool Zoned);

    private Origin? _origin;
    private readonly DateTimeFormatService?[] _temporal = new DateTimeFormatService?[6];
    private readonly bool[] _temporalDone = new bool[6];

    /// <summary>
    /// The format used for a Temporal type: [[TemporalPlainDateFormat]] and its siblings (ECMA-402 CreateDateTimeFormat steps on
    /// GetDateTimeFormat and AdjustDateTimeStyleFormat). Plain types read their fields as UTC wall-clock time, so their formats use the
    /// <c>+00:00</c> zone. Null when the options leave nothing to show for the type (a <c>TypeError</c> at format time).
    /// </summary>
    internal DateTimeFormatService? ForTemporal(TemporalKind kind)
    {
        int i = (int)kind;
        if (!_temporalDone[i])
        {
            _temporal[i] = DeriveTemporal(kind);
            _temporalDone[i] = true;
        }

        return _temporal[i];
    }

    private static readonly string[] AllFields = ["weekday", "era", "year", "month", "day", "dayPeriod", "hour", "minute", "second", "fractionalSecondDigits"];

    private static bool Has(DateTimeFormatOptions o, string field) => field switch
    {
        "weekday" => o.Weekday is not null,
        "era" => o.Era is not null,
        "year" => o.Year is not null,
        "month" => o.Month is not null,
        "day" => o.Day is not null,
        "dayPeriod" => o.DayPeriod is not null,
        "hour" => o.Hour is not null,
        "minute" => o.Minute is not null,
        "second" => o.Second is not null,
        _ => o.FractionalSecondDigits is not null,
    };

    private static DateTimeFormatOptions CopyField(DateTimeFormatOptions to, DateTimeFormatOptions from, string field) => field switch
    {
        "weekday" => to with { Weekday = from.Weekday },
        "era" => to with { Era = from.Era },
        "year" => to with { Year = from.Year },
        "month" => to with { Month = from.Month },
        "day" => to with { Day = from.Day },
        "dayPeriod" => to with { DayPeriod = from.DayPeriod },
        "hour" => to with { Hour = from.Hour },
        "minute" => to with { Minute = from.Minute },
        "second" => to with { Second = from.Second },
        _ => to with { FractionalSecondDigits = from.FractionalSecondDigits },
    };

    private static DateTimeFormatOptions Numeric(DateTimeFormatOptions o, string field) => field switch
    {
        "year" => o with { Year = "numeric" },
        "month" => o with { Month = "numeric" },
        "day" => o with { Day = "numeric" },
        "hour" => o with { Hour = "numeric" },
        "minute" => o with { Minute = "numeric" },
        _ => o with { Second = "numeric" },
    };

    private DateTimeFormatService? DeriveTemporal(TemporalKind kind)
    {
        Origin o = _origin!;
        DateTimeFormatOptions src = o.Options;
        string? zone = kind == TemporalKind.Instant ? src.TimeZone : "+00:00";
        DateTimeFormatService Make(DateTimeFormatOptions opts, string required, string defaults, bool zoned) =>
            Create(o.Locales, opts with { TimeZone = zone }, o.DefaultLocale, o.DefaultTimeZone, o.Zones, required, defaults, zoned);

        if (src.DateStyle is not null || src.TimeStyle is not null)
        {
            if (kind == TemporalKind.Instant)
            {
                return this;
            }

            string[] allowed = kind switch
            {
                TemporalKind.Date => ["weekday", "era", "year", "month", "day"],
                TemporalKind.YearMonth => ["era", "year", "month"],
                TemporalKind.MonthDay => ["month", "day"],
                TemporalKind.Time => ["dayPeriod", "hour", "minute", "second", "fractionalSecondDigits"],
                _ => AllFields[..^0],
            };
            if ((kind is TemporalKind.Date or TemporalKind.YearMonth or TemporalKind.MonthDay && src.DateStyle is null) || (kind == TemporalKind.Time && src.TimeStyle is null))
            {
                return null;
            }

            // AdjustDateTimeStyleFormat: keep the style's format when it only uses fields this type has, else the closest format that does.
            DateTimeFormatOptions have = new()
            {
                Weekday = Weekday, Era = Era, Year = Year, Month = Month, Day = Day, DayPeriod = DayPeriod, Hour = Hour, Minute = Minute, Second = Second,
                FractionalSecondDigits = FractionalSecondDigits,
            };
            bool conflict = TimeZoneName is not null || AllFields.Any(f => Has(have, f) && Array.IndexOf(allowed, f) < 0);
            if (!conflict)
            {
                return Make(src, "any", "date", false);
            }

            DateTimeFormatOptions adjusted = src with { DateStyle = null, TimeStyle = null, TimeZoneName = null };
            foreach (string f in allowed)
            {
                if (Has(have, f))
                {
                    adjusted = CopyField(adjusted, have, f);
                }
            }

            return Make(adjusted, "any", "none", false);
        }

        (string req, string def, bool inheritAll) = kind switch
        {
            TemporalKind.Date => ("date", "date", false),
            TemporalKind.YearMonth => ("year-month", "year-month", false),
            TemporalKind.MonthDay => ("month-day", "month-day", false),
            TemporalKind.Time => ("time", "time", false),
            TemporalKind.DateTime => ("any", "all", false),
            _ => ("any", o.Zoned ? "zoned-date-time" : "all", true),
        };
        string[] requiredProps = req switch
        {
            "date" => ["weekday", "year", "month", "day"],
            "time" => ["dayPeriod", "hour", "minute", "second", "fractionalSecondDigits"],
            "year-month" => ["year", "month"],
            "month-day" => ["month", "day"],
            _ => ["weekday", "year", "month", "day", "dayPeriod", "hour", "minute", "second", "fractionalSecondDigits"],
        };
        string[] defaultProps = def switch
        {
            "date" => ["year", "month", "day"],
            "time" => ["hour", "minute", "second"],
            "year-month" => ["year", "month"],
            "month-day" => ["month", "day"],
            _ => ["year", "month", "day", "hour", "minute", "second"],
        };
        DateTimeFormatOptions opts = inheritAll
            ? src
            : new DateTimeFormatOptions
            {
                LocaleMatcher = src.LocaleMatcher, Calendar = src.Calendar, NumberingSystem = src.NumberingSystem, Hour12 = src.Hour12, HourCycle = src.HourCycle,
                FormatMatcher = src.FormatMatcher, Era = req is "date" or "year-month" or "any" ? src.Era : null,
            };
        bool anyPresent = AllFields.Any(f => f != "era" && Has(src, f));
        bool needDefaults = !requiredProps.Any(f => Has(src, f));
        if (needDefaults)
        {
            if (anyPresent && !inheritAll)
            {
                return null;
            }

            foreach (string f in defaultProps)
            {
                opts = Numeric(opts, f);
            }

            if (def == "zoned-date-time" && opts.TimeZoneName is null)
            {
                opts = opts with { TimeZoneName = "short" };
            }
        }
        else if (!inheritAll)
        {
            foreach (string f in requiredProps)
            {
                if (Has(src, f))
                {
                    opts = CopyField(opts, src, f);
                }
            }
        }

        return Make(opts with { DateStyle = null, TimeStyle = null }, "any", "none", false);
    }
}
