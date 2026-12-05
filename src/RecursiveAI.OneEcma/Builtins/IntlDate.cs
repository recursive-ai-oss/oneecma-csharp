using RecursiveAI.OneEcma.Intl;

namespace RecursiveAI.OneEcma;

internal static partial class IntlJs
{
    // ---- Intl.DateTimeFormat (11) -----------------------------------------------------------------------------------

    /// <summary>CreateDateTimeFormat (ECMA-402 11.1.2): reads the options in the observable order, then hands them to the service.</summary>
    internal static DateTimeFormatService CreateDateTimeFormat(List<string> requested, JsValue optionsArg, string required, string defaults, bool shared = false, string? forcedZone = null)
    {
        var o = new Opts(CoerceOptions(optionsArg), "DateTimeFormat");
        string? matcher = o.Str("localeMatcher", "lookup", "best fit");
        string? calendar = TypeOption(o, "calendar");
        string? nu = o.Str("numberingSystem");
        if (nu is not null)
        {
            Svc(() => LocaleResolver.ValidateNumberingSystem(nu, "DateTimeFormat"));
        }

        bool? hour12 = o.Bool("hour12");
        string? hourCycle = o.Str("hourCycle", "h11", "h12", "h23", "h24");
        string? timeZone = o.Str("timeZone");
        if (forcedZone is not null)
        {
            // Temporal.ZonedDateTime.prototype.toLocaleString fixes the zone to the object's own.
            if (timeZone is not null)
            {
                throw Errors.Type("The timeZone option cannot be used with Temporal.ZonedDateTime.prototype.toLocaleString");
            }

            timeZone = forcedZone;
        }

        string? weekday = o.Str("weekday", "narrow", "short", "long");
        string? era = o.Str("era", "narrow", "short", "long");
        string? year = o.Str("year", "2-digit", "numeric");
        string? month = o.Str("month", "2-digit", "numeric", "narrow", "short", "long");
        string? day = o.Str("day", "2-digit", "numeric");
        string? dayPeriod = o.Str("dayPeriod", "narrow", "short", "long");
        string? hour = o.Str("hour", "2-digit", "numeric");
        string? minute = o.Str("minute", "2-digit", "numeric");
        string? second = o.Str("second", "2-digit", "numeric");
        int? fractional = o.Num("fractionalSecondDigits", 1, 3);
        string? timeZoneName = o.Str("timeZoneName", "short", "long", "shortOffset", "longOffset", "shortGeneric", "longGeneric");
        string? formatMatcher = o.Str("formatMatcher", "basic", "best fit");
        string? dateStyle = o.Str("dateStyle", "full", "long", "medium", "short");
        string? timeStyle = o.Str("timeStyle", "full", "long", "medium", "short");

        var options = new DateTimeFormatOptions
        {
            LocaleMatcher = matcher,
            Calendar = calendar,
            NumberingSystem = nu,
            Hour12 = hour12,
            HourCycle = hourCycle,
            TimeZone = timeZone,
            Weekday = weekday,
            Era = era,
            Year = year,
            Month = month,
            Day = day,
            DayPeriod = dayPeriod,
            Hour = hour,
            Minute = minute,
            Second = second,
            FractionalSecondDigits = fractional,
            TimeZoneName = timeZoneName,
            FormatMatcher = formatMatcher,
            DateStyle = dateStyle,
            TimeStyle = timeStyle,
        };
        string defaultLocale = DefaultLocale();
        string defaultZone = DefaultTimeZone();
        return Cached(shared, "date", requested, defaultLocale + "\u0001" + defaultZone + "\u0001" + required + "\u0001" + defaults + (forcedZone is null ? "" : "\u0001zoned"), options,
            () => Svc(() => DateTimeFormatService.Create(requested, options, defaultLocale, defaultZone, Zones, required, defaults, forcedZone is not null)));
    }

    private static double TimeArg(JsValue v) => v.IsUndefined ? Agent.Current.Host.CurrentTimeMs() : Ops.ToNumber(v);

    // ---- Temporal values (the ECMA-402 Temporal integration: ToDateTimeFormattable, HandleDateTimeValue) ----------------

    /// <summary>ToDateTimeFormattable: a Temporal object stays as it is, anything else becomes a Number.</summary>
    private static (double Number, JsObject? Temporal) Formattable(JsValue v)
    {
        if (v.Ref is JsInstant or JsPlainDate or JsPlainDateTime or JsPlainTime or JsPlainYearMonth or JsPlainMonthDay or JsZonedDateTime)
        {
            return (0, (JsObject)v.Ref);
        }

        return (Ops.ToNumber(v), null);
    }

    private static (double Number, JsObject? Temporal) FormattableOrNow(JsValue v) => v.IsUndefined ? (Agent.Current.Host.CurrentTimeMs(), null) : Formattable(v);

    private readonly record struct ValueFormat(DateTimeFormatService Service, double Ms, bool Clip);

    /// <summary>HandleDateTimeValue: picks the format for the value's type and the epoch time it is formatted at.</summary>
    private static ValueFormat HandleValue(DateTimeFormatService dtf, double number, JsObject? value)
    {
        if (value is null)
        {
            return new ValueFormat(dtf, number, true);
        }

        string calendar = dtf.Calendar;
        TemporalKind kind;
        double ms;
        switch (value)
        {
            case JsPlainDate d:
                if (d.Calendar != calendar && d.Calendar != "iso8601") throw CalendarMismatch(d.Calendar, calendar);
                kind = TemporalKind.Date;
                ms = Temporal.EpochDays(d.Date) * 86_400_000.0 + 43_200_000.0;
                break;
            case JsPlainYearMonth ym:
                if (ym.Calendar != calendar) throw CalendarMismatch(ym.Calendar, calendar);
                kind = TemporalKind.YearMonth;
                ms = Temporal.EpochDays(ym.Date) * 86_400_000.0 + 43_200_000.0;
                break;
            case JsPlainMonthDay md:
                if (md.Calendar != calendar) throw CalendarMismatch(md.Calendar, calendar);
                kind = TemporalKind.MonthDay;
                ms = Temporal.EpochDays(md.Date) * 86_400_000.0 + 43_200_000.0;
                break;
            case JsPlainTime t:
                kind = TemporalKind.Time;
                ms = Math.Floor(t.Time.DayNanoseconds / 1_000_000.0);
                break;
            case JsPlainDateTime dt:
                if (dt.Calendar != calendar && dt.Calendar != "iso8601") throw CalendarMismatch(dt.Calendar, calendar);
                kind = TemporalKind.DateTime;
                ms = (double)Temporal.Floor128(Temporal.LocalEpochNs(dt.DateTime), 1_000_000);
                break;
            case JsInstant i:
                kind = TemporalKind.Instant;
                ms = (double)Temporal.Floor128(i.Ns, 1_000_000);
                break;
            default:
                throw Errors.Type("Temporal.ZonedDateTime cannot be formatted by Intl.DateTimeFormat; use its toLocaleString method");
        }

        DateTimeFormatService svc = dtf.ForTemporal(kind)
            ?? throw Errors.Type($"The format options leave nothing to show for a {TemporalName(value)}: add a field that applies to it");
        return new ValueFormat(svc, ms, false);
    }

    private static string TemporalName(JsObject v) => v switch
    {
        JsPlainDate => "Temporal.PlainDate",
        JsPlainYearMonth => "Temporal.PlainYearMonth",
        JsPlainMonthDay => "Temporal.PlainMonthDay",
        JsPlainTime => "Temporal.PlainTime",
        JsPlainDateTime => "Temporal.PlainDateTime",
        JsInstant => "Temporal.Instant",
        _ => "Temporal.ZonedDateTime",
    };

    private static JsException CalendarMismatch(string objectCalendar, string formatCalendar) =>
        Errors.Range($"The date uses the {objectCalendar} calendar but the formatter uses {formatCalendar}");

    private static List<DateTimePart> ValueParts(DateTimeFormatService dtf, double number, JsObject? value)
    {
        ValueFormat f = HandleValue(dtf, number, value);
        return Svc(() => f.Service.FormatToParts(f.Ms, f.Clip));
    }

    private static List<DateTimePart> RangeParts(DateTimeFormatService dtf, JsValue start, JsValue end)
    {
        if (start.IsUndefined || end.IsUndefined)
        {
            throw Errors.Type("Invalid time value");
        }

        var (xn, xt) = Formattable(start);
        var (yn, yt) = Formattable(end);
        if (xt is not null || yt is not null)
        {
            if (xt is null || yt is null || xt.GetType() != yt.GetType())
            {
                throw Errors.Type("formatRange needs two values of the same Temporal type");
            }
        }

        ValueFormat fx = HandleValue(dtf, xn, xt), fy = HandleValue(dtf, yn, yt);
        return Svc(() => fx.Service.FormatRangeToParts(fx.Ms, fy.Ms, fx.Clip));
    }

    /// <summary>The toLocaleString of each Temporal type: CreateDateTimeFormat with the type's required and default fields, then FormatDateTime.</summary>
    internal static JsValue TemporalToLocaleString(JsObject value, JsValue locales, JsValue options)
    {
        (string required, string defaults) = value switch
        {
            JsPlainDate or JsPlainYearMonth or JsPlainMonthDay => ("date", "date"),
            JsPlainTime => ("time", "time"),
            _ => ("any", "all"),
        };
        string? zone = (value as JsZonedDateTime)?.Zone;
        DateTimeFormatService dtf = CreateDateTimeFormat(Locales(locales), options, required, defaults, true, zone);
        if (value is JsZonedDateTime z)
        {
            if (z.Calendar != "iso8601" && z.Calendar != dtf.Calendar)
            {
                throw CalendarMismatch(z.Calendar, dtf.Calendar);
            }

            DateTimeFormatService instantFormat = dtf.ForTemporal(TemporalKind.Instant)!;
            double ms = (double)Temporal.Floor128(z.Ns, 1_000_000);
            return Ops.Str(Svc(() => DateTimeFormatService.Join(instantFormat.FormatToParts(ms, false))));
        }

        return Ops.Str(DateTimeFormatService.Join(ValueParts(dtf, 0, value)));
    }

    private static JsValue DatePartsArray(Realm r, IEnumerable<DateTimePart> parts, bool withSource)
    {
        var list = new List<JsValue>();
        foreach (DateTimePart p in parts)
        {
            list.Add(JsValue.FromObject(withSource ? Part(r, p.Type, p.Value, ("source", p.Source)) : Part(r, p.Type, p.Value)));
        }

        return JsValue.FromObject(Ops.CreateArray(list));
    }

    private static void SetupDateTimeFormat(Realm r, JsObject intl)
    {
        MakeCtor(r, intl, "DateTimeFormat", 0, true, (t, a, nt, called) =>
        {
            JsIntl dtf = Allocate(r, nt, "DateTimeFormat");
            dtf.Data = CreateDateTimeFormat(Locales(A(a, 0)), A(a, 1), "any", "date");
            return Chain(r, dtf, "DateTimeFormat", t, called);
        }, out JsObject proto);

        r.Getter(proto, "format", "format", (t, a, nt) =>
        {
            JsIntl dtf = Unwrap(r, t, "DateTimeFormat", "format");
            dtf.Bound ??= new NativeFunction(r, string.Empty, 1, (t2, a2, nt2) =>
            {
                var (x, tv) = FormattableOrNow(A(a2, 0));
                return Ops.Str(DateTimeFormatService.Join(ValueParts((DateTimeFormatService)dtf.Data!, x, tv)));
            });
            return JsValue.FromObject(dtf.Bound);
        });
        r.Method(proto, "formatToParts", 1, (t, a, nt) =>
        {
            var dtf = (DateTimeFormatService)This(t, "DateTimeFormat", "formatToParts").Data!;
            var (x, tv) = FormattableOrNow(A(a, 0));
            return DatePartsArray(r, ValueParts(dtf, x, tv), false);
        });
        r.Method(proto, "formatRange", 2, (t, a, nt) =>
        {
            var dtf = (DateTimeFormatService)This(t, "DateTimeFormat", "formatRange").Data!;
            return Ops.Str(DateTimeFormatService.Join(RangeParts(dtf, A(a, 0), A(a, 1))));
        });
        r.Method(proto, "formatRangeToParts", 2, (t, a, nt) =>
        {
            var dtf = (DateTimeFormatService)This(t, "DateTimeFormat", "formatRangeToParts").Data!;
            return DatePartsArray(r, RangeParts(dtf, A(a, 0), A(a, 1)), true);
        });
        r.Method(proto, "resolvedOptions", 0, (t, a, nt) =>
        {
            var d = (DateTimeFormatService)Unwrap(r, t, "DateTimeFormat", "resolvedOptions").Data!;
            var o = r.NewObject();
            Put(o, "locale", d.Locale);
            Put(o, "calendar", d.Calendar);
            Put(o, "numberingSystem", DateTimeFormatService.NumberingSystem);
            Put(o, "timeZone", d.TimeZone);
            Put(o, "hourCycle", d.HourCycle);
            Put(o, "hour12", d.Hour12);
            bool styled = d.DateStyle is not null || d.TimeStyle is not null;
            if (!styled)
            {
                Put(o, "weekday", d.Weekday);
                Put(o, "era", d.Era);
                Put(o, "year", d.Year);
                Put(o, "month", d.Month);
                Put(o, "day", d.Day);
                Put(o, "dayPeriod", d.DayPeriod);
                Put(o, "hour", d.Hour);
                Put(o, "minute", d.Minute);
                Put(o, "second", d.Second);
                Put(o, "fractionalSecondDigits", d.FractionalSecondDigits);
                Put(o, "timeZoneName", d.TimeZoneName);
            }

            Put(o, "dateStyle", d.DateStyle);
            Put(o, "timeStyle", d.TimeStyle);
            return JsValue.FromObject(o);
        });
    }

    private static (double, double) DateRangeArgs(JsValue start, JsValue end)
    {
        if (start.IsUndefined || end.IsUndefined)
        {
            throw Errors.Type("Invalid time value");
        }

        double x = Ops.ToNumber(start);
        double y = Ops.ToNumber(end);
        return (x, y);
    }

    // ---- Intl.DurationFormat (13) -----------------------------------------------------------------------------------

    private static readonly string[] LongShortNarrow = ["long", "short", "narrow"];

    private static void SetupDurationFormat(Realm r, JsObject intl)
    {
        MakeCtor(r, intl, "DurationFormat", 0, false, (t, a, nt, called) =>
        {
            JsIntl df = Allocate(r, nt, "DurationFormat");
            List<string> requested = Locales(A(a, 0));
            var o = new Opts(GetOptionsObject(A(a, 1)), "DurationFormat");
            string? matcher = o.Str("localeMatcher", "lookup", "best fit");
            string? nu = o.Str("numberingSystem");
            if (nu is not null)
            {
                Svc(() => LocaleResolver.ValidateNumberingSystem(nu, "DurationFormat"));
            }

            string? style = o.Str("style", "long", "short", "narrow", "digital");
            var unitOptions = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string unit in DurationRecord.UnitNames)
            {
                string[] styles = unit switch
                {
                    "years" or "months" or "weeks" or "days" => LongShortNarrow,
                    "hours" or "minutes" or "seconds" => ["long", "short", "narrow", "numeric", "2-digit"],
                    _ => ["long", "short", "narrow", "numeric"],
                };
                if (o.Str(unit, styles) is { } s)
                {
                    unitOptions[unit] = s;
                }

                if (o.Str(unit + "Display", "auto", "always") is { } d)
                {
                    unitOptions[unit + "Display"] = d;
                }
            }

            int? fractionalDigits = o.Num("fractionalDigits", 0, 9);
            var options = new DurationFormatOptions
            {
                LocaleMatcher = matcher,
                NumberingSystem = nu,
                Style = style,
                UnitOptions = unitOptions,
                FractionalDigits = fractionalDigits,
            };
            df.Data = Svc(() => DurationFormatService.Create(requested, options, DefaultLocale()));
            return JsValue.FromObject(df);
        }, out JsObject proto);

        r.Method(proto, "format", 1, (t, a, nt) =>
        {
            var df = (DurationFormatService)This(t, "DurationFormat", "format").Data!;
            DurationRecord rec = ToDurationRecord(A(a, 0));
            return Ops.Str(Svc(() => df.Format(rec)));
        });
        r.Method(proto, "formatToParts", 1, (t, a, nt) =>
        {
            var df = (DurationFormatService)This(t, "DurationFormat", "formatToParts").Data!;
            DurationRecord rec = ToDurationRecord(A(a, 0));
            var parts = new List<JsValue>();
            foreach (DurationPart p in Svc(() => df.FormatToParts(rec)))
            {
                parts.Add(JsValue.FromObject(Part(r, p.Type, p.Value, ("unit", p.Unit))));
            }

            return JsValue.FromObject(Ops.CreateArray(parts));
        });
        r.Method(proto, "resolvedOptions", 0, (t, a, nt) =>
        {
            var df = (DurationFormatService)This(t, "DurationFormat", "resolvedOptions").Data!;
            var o = r.NewObject();
            Put(o, "locale", df.Locale);
            Put(o, "numberingSystem", df.NumberingSystem);
            Put(o, "style", df.Style);
            for (int i = 0; i < DurationRecord.UnitNames.Length; i++)
            {
                DurationUnitOptions u = df.Unit(i);
                Put(o, DurationRecord.UnitNames[i], u.Style);
                Put(o, DurationRecord.UnitNames[i] + "Display", u.Display);
            }

            Put(o, "fractionalDigits", df.FractionalDigits);
            return JsValue.FromObject(o);
        });
    }

    /// <summary>ToDurationRecord (ECMA-402 13.5.3): ten properties read in unit order, each an integral Number.</summary>
    private static DurationRecord ToDurationRecord(JsValue duration)
    {
        // Temporal integration: a Temporal.Duration is read from its slots (no getters run) and a string is a duration string.
        Dur? temporal = duration.Ref is JsDuration jd ? jd.Value : duration.IsString ? Temporal.ParseDurationString(duration.AsString) : null;
        if (temporal is { } td)
        {
            return Svc(() => DurationRecord.Create([td.Years, td.Months, td.Weeks, td.Days, td.Hours, td.Minutes, td.Seconds, td.Milliseconds, td.Microseconds, td.Nanoseconds]));
        }

        if (duration.Ref is not JsObject obj)
        {
            throw Errors.Type("Invalid duration: not an object or a duration string");
        }

        var fields = new double?[DurationRecord.UnitNames.Length];
        for (int i = 0; i < fields.Length; i++)
        {
            JsValue v = obj.Get(DurationRecord.UnitNames[i]);
            if (v.IsUndefined)
            {
                continue;
            }

            double d = Ops.ToNumber(v);
            if (!double.IsFinite(d) || Math.Truncate(d) != d)
            {
                throw Errors.Range($"Invalid duration: {DurationRecord.UnitNames[i]} must be an integer");
            }

            fields[i] = d;
        }

        return Svc(() => DurationRecord.Create(fields));
    }
}
