using RecursiveAI.OneEcma.Intl.Calendars;
using System.Numerics;

namespace RecursiveAI.OneEcma;

/// <summary>Creation and conversion of Temporal objects (the CreateTemporalX and ToTemporalX abstract operations).</summary>
internal static partial class Temporal
{
    private static JsObject ProtoFor(JsObject? nt, string name) =>
        nt is null ? Ops.CurrentRealm.Intrinsics["%Temporal." + name + ".prototype%"] : Ops.GetPrototypeFromConstructor(nt, r => r.Intrinsics["%Temporal." + name + ".prototype%"]);

    internal static JsInstant NewInstant(Int128 ns, JsObject? nt = null)
    {
        if (!IsValidEpochNs(ns)) throw Errors.Range("Invalid epochNanoseconds: the value is outside the range of valid instants");
        return new JsInstant(ProtoFor(nt, "Instant"), ns);
    }

    internal static JsPlainDate NewPlainDate(IsoDate d, string cal, JsObject? nt = null)
    {
        if (!DateWithinLimits(d)) throw Errors.Range($"Invalid date {DateString(d)}: outside the range of valid dates (-271821-04-19 to +275760-09-13)");
        return new JsPlainDate(ProtoFor(nt, "PlainDate"), d, cal);
    }

    internal static JsPlainTime NewPlainTime(IsoTime t, JsObject? nt = null) => new(ProtoFor(nt, "PlainTime"), t);

    internal static JsPlainDateTime NewPlainDateTime(IsoDateTime dt, string cal, JsObject? nt = null)
    {
        if (!DateTimeWithinLimits(dt)) throw Errors.Range($"Invalid date-time {DateTimeToString(dt, "iso8601", -1, ShowCalendar.Never)}: outside the range of valid dates");
        return new JsPlainDateTime(ProtoFor(nt, "PlainDateTime"), dt, cal);
    }

    internal static JsPlainYearMonth NewPlainYearMonth(IsoDate d, string cal, JsObject? nt = null)
    {
        if (!YearMonthWithinLimits(d.Year, d.Month)) throw Errors.Range($"Invalid year-month {PadYear(d.Year)}-{d.Month:00}: outside the range of valid dates");
        return new JsPlainYearMonth(ProtoFor(nt, "PlainYearMonth"), d, cal);
    }

    internal static JsPlainMonthDay NewPlainMonthDay(IsoDate d, string cal, JsObject? nt = null)
    {
        if (!DateWithinLimits(d)) throw Errors.Range($"Invalid month-day {d.Month:00}-{d.Day:00}: outside the range of valid dates");
        return new JsPlainMonthDay(ProtoFor(nt, "PlainMonthDay"), d, cal);
    }

    internal static JsZonedDateTime NewZoned(Int128 ns, string zone, string cal, JsObject? nt = null)
    {
        if (!IsValidEpochNs(ns)) throw Errors.Range("Invalid epochNanoseconds: the value is outside the range of valid instants");
        return new JsZonedDateTime(ProtoFor(nt, "ZonedDateTime"), ns, zone, cal);
    }

    internal static JsDuration NewDuration(Dur d, JsObject? nt = null)
    {
        if (!IsValidDuration(d)) throw Errors.Range("Invalid duration: fields must all have the same sign and be within range");
        return new JsDuration(ProtoFor(nt, "Duration"), d);
    }

    // ---- calendars -------------------------------------------------------------------------------------

    /// <summary>ToTemporalCalendarIdentifier.</summary>
    internal static string ToCalendarIdentifier(JsValue v)
    {
        if (v.Ref is JsPlainDate pd) return pd.Calendar;
        if (v.Ref is JsPlainDateTime pdt) return pdt.Calendar;
        if (v.Ref is JsPlainYearMonth ym) return ym.Calendar;
        if (v.Ref is JsPlainMonthDay md) return md.Calendar;
        if (v.Ref is JsZonedDateTime z) return z.Calendar;
        if (!v.IsString) throw Errors.Type($"Invalid calendar: {Show(v)} (expected a string or a Temporal object)");
        string s = v.AsString;
        if (CanonicalCalendar(s) is { } id) return id;
        ParsedIso? dateTime = ParseDateTimeCore(s, false);
        ParsedIso? p = dateTime ?? ParseTimeOnlyCore(s) ?? ParseYearMonthCore(s) ?? ParseMonthDayCore(s);
        if (p is null) throw Errors.Range($"Invalid calendar \"{Truncate(s)}\"");
        // A date with a time may be an instant string (ParseTemporalCalendarString), which ends in Z.
        if (p.Z && dateTime is null) throw Errors.Range($"Invalid calendar string \"{Truncate(s)}\": a UTC designator is not allowed");
        Validate(p, s, "calendar");
        return p.Calendar is { } c ? CanonicalCalendar(c)! : "iso8601";
    }

    /// <summary>GetTemporalCalendarIdentifierWithISODefault.</summary>
    internal static string CalendarOfItem(JsObject item)
    {
        string? known = item switch
        {
            JsPlainDate d => d.Calendar, JsPlainDateTime dt => dt.Calendar, JsPlainYearMonth ym => ym.Calendar, JsPlainMonthDay md => md.Calendar, JsZonedDateTime z => z.Calendar, _ => null,
        };
        if (known is not null) return known;
        JsValue c = item.Get("calendar");
        return c.IsUndefined ? "iso8601" : ToCalendarIdentifier(c);
    }

    // ---- duration --------------------------------------------------------------------------------------

    private static readonly string[] DurationFieldNames = ["days", "hours", "microseconds", "milliseconds", "minutes", "months", "nanoseconds", "seconds", "weeks", "years"];

    internal static Dur ToPartialDuration(JsObject o)
    {
        var f = new double[10]; // indexed years..nanoseconds
        bool any = false;
        foreach (string name in DurationFieldNames)
        {
            JsValue v = o.Get(name);
            if (v.IsUndefined) continue;
            any = true;
            double n = ToIntegerIfIntegral(v, name);
            int idx = name switch { "years" => 0, "months" => 1, "weeks" => 2, "days" => 3, "hours" => 4, "minutes" => 5, "seconds" => 6, "milliseconds" => 7, "microseconds" => 8, _ => 9 };
            f[idx] = n;
        }

        if (!any) throw Errors.Type("The duration-like object must have at least one of years, months, weeks, days, hours, minutes, seconds, milliseconds, microseconds, nanoseconds");
        return Dur.FromArray(f);
    }

    internal static Dur ToDuration(JsValue item)
    {
        if (item.Ref is JsDuration d) return d.Value;
        if (item.Ref is not JsObject o)
        {
            if (!item.IsString) throw Errors.Type($"Invalid duration: {Show(item)} (expected a string or an object)");
            return ParseDurationString(item.AsString);
        }

        Dur r = ToPartialDuration(o);
        if (!IsValidDuration(r)) throw Errors.Range("Invalid duration: fields must all have the same sign and be within range");
        return r;
    }

    // ---- time ------------------------------------------------------------------------------------------

    internal static IsoTime RegulateTime(double h, double mi, double s, double ms, double us, double ns, Overflow overflow)
    {
        if (overflow == Overflow.Constrain)
            return new IsoTime((int)Math.Clamp(h, 0, 23), (int)Math.Clamp(mi, 0, 59), (int)Math.Clamp(s, 0, 59), (int)Math.Clamp(ms, 0, 999), (int)Math.Clamp(us, 0, 999), (int)Math.Clamp(ns, 0, 999));
        if (h is < 0 or > 23 || mi is < 0 or > 59 || s is < 0 or > 59 || ms is < 0 or > 999 || us is < 0 or > 999 || ns is < 0 or > 999)
            throw Errors.Range($"Invalid time {h}:{mi}:{s}.{ms}{us}{ns}: a field is out of range");
        return new IsoTime((int)h, (int)mi, (int)s, (int)ms, (int)us, (int)ns);
    }

    internal static IsoTime TimeFromFields(CalFields f, Overflow overflow) =>
        RegulateTime(f.Hour ?? 0, f.Minute ?? 0, f.Second ?? 0, f.Millisecond ?? 0, f.Microsecond ?? 0, f.Nanosecond ?? 0, overflow);

    internal static IsoTime ToTime(JsValue item, JsValue options)
    {
        if (item.Ref is JsObject o)
        {
            if (o is JsPlainTime pt) { GetOverflow(GetOptionsObject(options)); return pt.Time; }
            if (o is JsPlainDateTime pdt) { GetOverflow(GetOptionsObject(options)); return pdt.DateTime.Time; }
            if (o is JsZonedDateTime z) { GetOverflow(GetOptionsObject(options)); return ZoneDateTime(z.Zone, z.Ns).Time; }
            CalFields f = PrepareFields("iso8601", o, [], TimeFieldNames, null);
            Overflow ov = GetOverflow(GetOptionsObject(options));
            return TimeFromFields(f, ov);
        }

        if (!item.IsString) throw Errors.Type($"Invalid time: {Show(item)} (expected a string or an object)");
        ParsedIso p = ParseTimeString(item.AsString);
        GetOverflow(GetOptionsObject(options));
        return p.Time ?? throw Errors.Range("Invalid time string");
    }

    // ---- dates -----------------------------------------------------------------------------------------

    private static (IsoDate Date, IsoTime Time) InterpretDateTimeFields(string calendar, CalFields f, Overflow overflow)
    {
        ResolveFields(calendar, f, "date");
        IsoDate date = FieldsToIsoDate(calendar, f, overflow);
        IsoTime time = TimeFromFields(f, overflow);
        return (date, time);
    }

    internal static (IsoDate Date, string Calendar) ToDate(JsValue item, JsValue options)
    {
        if (item.Ref is JsObject o)
        {
            if (o is JsPlainDate pd) { GetOverflow(GetOptionsObject(options)); return (pd.Date, pd.Calendar); }
            if (o is JsZonedDateTime z) { IsoDateTime dt = ZoneDateTime(z.Zone, z.Ns); GetOverflow(GetOptionsObject(options)); return (dt.Date, z.Calendar); }
            if (o is JsPlainDateTime pdt) { GetOverflow(GetOptionsObject(options)); return (pdt.DateTime.Date, pdt.Calendar); }
            string cal = CalendarOfItem(o);
            CalFields f = PrepareFields(cal, o, DateFieldNames, [], []);
            Overflow ov = GetOverflow(GetOptionsObject(options));
            ResolveFields(cal, f, "date");
            return (FieldsToIsoDate(cal, f, ov), cal);
        }

        if (!item.IsString) throw Errors.Type($"Invalid date: {Show(item)} (expected a string or an object)");
        ParsedIso p = ParseDateTimeString(item.AsString, "Temporal.PlainDate");
        if (p.Z) throw Errors.Range($"Invalid Temporal.PlainDate string \"{Truncate(item.AsString)}\": a UTC designator is not allowed");
        string c = p.Calendar is { } pc ? CanonicalCalendar(pc)! : "iso8601";
        GetOverflow(GetOptionsObject(options));
        var parsed = new IsoDate(p.Year!.Value, p.Month!.Value, p.Day!.Value);
        if (!DateWithinLimits(parsed)) throw Errors.Range($"Invalid Temporal.PlainDate string \"{Truncate(item.AsString)}\": outside the range of valid dates");
        return (parsed, c);
    }

    internal static (IsoDateTime Dt, string Calendar) ToDateTime(JsValue item, JsValue options)
    {
        if (item.Ref is JsObject o)
        {
            if (o is JsPlainDateTime pdt) { GetOverflow(GetOptionsObject(options)); return (pdt.DateTime, pdt.Calendar); }
            if (o is JsZonedDateTime z) { IsoDateTime dt = ZoneDateTime(z.Zone, z.Ns); GetOverflow(GetOptionsObject(options)); return (dt, z.Calendar); }
            if (o is JsPlainDate pd) { GetOverflow(GetOptionsObject(options)); return (new IsoDateTime(pd.Date, IsoTime.Midnight), pd.Calendar); }
            string cal = CalendarOfItem(o);
            CalFields f = PrepareFields(cal, o, DateFieldNames, TimeFieldNames, []);
            Overflow ov = GetOverflow(GetOptionsObject(options));
            var (d, t) = InterpretDateTimeFields(cal, f, ov);
            return (new IsoDateTime(d, t), cal);
        }

        if (!item.IsString) throw Errors.Type($"Invalid date-time: {Show(item)} (expected a string or an object)");
        ParsedIso p = ParseDateTimeString(item.AsString, "Temporal.PlainDateTime");
        if (p.Z) throw Errors.Range($"Invalid Temporal.PlainDateTime string \"{Truncate(item.AsString)}\": a UTC designator is not allowed");
        string c = p.Calendar is { } pc ? CanonicalCalendar(pc)! : "iso8601";
        GetOverflow(GetOptionsObject(options));
        var parsedDt = new IsoDateTime(new IsoDate(p.Year!.Value, p.Month!.Value, p.Day!.Value), p.Time ?? IsoTime.Midnight);
        if (!DateTimeWithinLimits(parsedDt)) throw Errors.Range($"Invalid Temporal.PlainDateTime string \"{Truncate(item.AsString)}\": outside the range of valid dates");
        return (parsedDt, c);
    }

    internal static IsoDate ToYearMonthDate(JsValue item, JsValue options, out string calendar)
    {
        if (item.Ref is JsObject o)
        {
            if (o is JsPlainYearMonth ym) { GetOverflow(GetOptionsObject(options)); calendar = ym.Calendar; return ym.Date; }
            calendar = CalendarOfItem(o);
            CalFields f = PrepareFields(calendar, o, YearMonthFieldNames, [], []);
            Overflow ov = GetOverflow(GetOptionsObject(options));
            return CalendarYearMonthFromFields(calendar, f, ov);
        }

        if (!item.IsString) throw Errors.Type($"Invalid year-month: {Show(item)} (expected a string or an object)");
        ParsedIso p = ParseYearMonthString(item.AsString);
        calendar = p.Calendar is { } pc ? CanonicalCalendar(pc)! : "iso8601";
        GetOverflow(GetOptionsObject(options));
        var isoDate = new IsoDate(p.Year!.Value, p.Month!.Value, p.Day ?? 1);
        if (!YearMonthWithinLimits(isoDate.Year, isoDate.Month)) throw Errors.Range("Invalid year-month: outside the range of valid dates");
        // Constrain regardless of overflow, so the calendar stores its canonical reference day (proposal 9.5.2).
        return CalendarYearMonthFromFields(calendar, DateToFields(calendar, isoDate, "year-month"), Overflow.Constrain);
    }

    internal static IsoDate MonthDayIsoDate(string calendar, CalFields f, Overflow ov)
    {
        CalendarSystem cal = Cal(calendar);
        if (IsIso(calendar))
        {
            // CalendarMonthDayToISOReferenceDate: regulate in the given year when there is one, report in 1972.
            int isoMonth = (int)Math.Min(f.Month!.Value, 1e9);
            double day = f.Day!.Value;
            // Month lengths repeat every 400 years, and the year is only used for them: any integer is accepted.
            int yearForRegulation = f.Year is { } fy ? (int)(fy % 400) : 1972;
            if (isoMonth > 12) { if (ov == Overflow.Reject) throw Errors.Range($"Invalid month {isoMonth}"); isoMonth = 12; }
            int dim = DaysInMonth(yearForRegulation, isoMonth);
            if (day > dim) { if (ov == Overflow.Reject) throw Errors.Range($"Invalid day {day} for month {isoMonth}"); day = dim; }
            return new IsoDate(1972, isoMonth, (int)day);
        }

        // Non-ISO: resolve month code (from month and year when needed), then pick the reference date.
        // A year far outside every calendar's valid range bails out before any month information is computed.
        if (f.Year is { } yr && Math.Abs(yr) > 300_000) throw Errors.Range($"Invalid year {yr}: outside the range of valid dates");
        string monthCode;
        if (f.Year is { } y && f.MonthCode is null)
        {
            int yi = (int)y;
            int m = (int)Math.Min(f.Month!.Value, cal.MonthsInYear(yi));
            if (f.Month > cal.MonthsInYear(yi) && ov == Overflow.Reject) throw Errors.Range($"Invalid month {f.Month}");
            monthCode = cal.MonthCodeOf(yi, m);
        }
        else
        {
            monthCode = f.MonthCode!;
            if (!cal.IsValidMonthCode(monthCode)) throw Errors.Range($"Invalid monthCode \"{monthCode}\" for the {calendar} calendar");
        }

        double dayInYear = f.Day!.Value;
        if (f.Year is { } yy)
        {
            // With a year, the day is checked against that year's month; the reference date still comes from the month code.
            int yi = (int)yy;
            if (!cal.TryMonthOfCode(yi, monthCode, out int mo))
            {
                if (ov == Overflow.Reject) throw Errors.Range($"Invalid monthCode \"{monthCode}\": the year {yi} of the {calendar} calendar has no such month");
                monthCode = cal.ConstrainMonthCode(monthCode);
                if (!cal.TryMonthOfCode(yi, monthCode, out mo)) throw Errors.Range($"Invalid monthCode \"{monthCode}\" for the {calendar} calendar");
            }

            int inMonth = cal.DaysInMonth(yi, mo);
            if (dayInYear > inMonth)
            {
                if (ov == Overflow.Reject) throw Errors.Range($"Invalid day {dayInYear}: the month has {inMonth} days");
                f.Day = inMonth;
            }
        }

        double dd = f.Day!.Value;
        int maxDays = cal.MaxDaysInMonthCode(monthCode);
        if (dd > maxDays) { if (ov == Overflow.Reject) throw Errors.Range($"Invalid day {dd}: the month has at most {maxDays} days"); dd = maxDays; }
        if (cal is ChineseCalendar cc)
        {
            int refYear = cc.ReferenceYear(monthCode, (int)dd);
            if (refYear == 0)
            {
                if (ov == Overflow.Reject) throw Errors.Range($"Invalid monthCode \"{monthCode}\" and day {dd}: no such date is known to occur");
                monthCode = monthCode.Length == 4 ? monthCode[..3] : monthCode;
            }
        }

        if (!cal.TryMonthDayReference(monthCode, (int)dd, out long epoch))
        {
            if (ov == Overflow.Reject) throw Errors.Range($"Invalid monthCode \"{monthCode}\" and day {dd} for the {calendar} calendar");
            string constrained = cal.ConstrainMonthCode(monthCode);
            if (!cal.TryMonthDayReference(constrained, (int)dd, out epoch) && !cal.TryMonthDayReference(constrained, (int)dd - 1, out epoch))
                throw Errors.Range("Invalid month-day for the " + calendar + " calendar");
        }

        return FromEpochDays(epoch);
    }

    internal static IsoDate ToMonthDayDate(JsValue item, JsValue options, out string calendar)
    {
        if (item.Ref is JsObject o)
        {
            if (o is JsPlainMonthDay md) { GetOverflow(GetOptionsObject(options)); calendar = md.Calendar; return md.Date; }
            calendar = CalendarOfItem(o);
            CalFields f = PrepareFields(calendar, o, DateFieldNames, [], []);
            Overflow ov = GetOverflow(GetOptionsObject(options));
            ResolveFields(calendar, f, "month-day");
            return MonthDayIsoDate(calendar, f, ov);
        }

        if (!item.IsString) throw Errors.Type($"Invalid month-day: {Show(item)} (expected a string or an object)");
        ParsedIso p = ParseMonthDayString(item.AsString);
        calendar = p.Calendar is { } pc ? CanonicalCalendar(pc)! : "iso8601";
        GetOverflow(GetOptionsObject(options));
        if (!IsIso(calendar) && p.Year is { } parsedYear && !DateWithinLimits(new IsoDate(parsedYear, p.Month!.Value, p.Day!.Value)))
            throw Errors.Range("Invalid month-day string: the date is outside the range of valid dates");
        if (IsIso(calendar)) return new IsoDate(1972, p.Month!.Value, p.Day!.Value);
        var iso = new IsoDate(p.Year ?? 1972, p.Month!.Value, p.Day!.Value);
        CalendarSystem cal = Cal(calendar);
        CalendarDate cd = cal.FromEpochDays(EpochDays(iso));
        if (!cal.TryMonthDayReference(cd.MonthCode, cd.Day, out long epoch)) throw Errors.Range("Invalid month-day string for the " + calendar + " calendar");
        return FromEpochDays(epoch);
    }

    // ---- instants and zoned date-times -----------------------------------------------------------------

    internal static Int128 ToInstantNs(JsValue item)
    {
        if (item.Ref is JsInstant i) return i.Ns;
        if (item.Ref is JsZonedDateTime z) return z.Ns;
        JsValue p = item.IsObject ? Ops.ToPrimitive(item, "string") : item;
        if (!p.IsString) throw Errors.Type($"Invalid instant: {Show(item)} (expected a string, Temporal.Instant or Temporal.ZonedDateTime)");
        ParsedIso r = ParseDateTimeString(p.AsString, "Temporal.Instant", timeRequired: true);
        if (r.Z == false && r.OffsetNs is null) throw Errors.Range($"Invalid Temporal.Instant string \"{Truncate(p.AsString)}\": a UTC designator or an offset is required");
        long offset = r.Z ? 0 : r.OffsetNs!.Value;
        var dt = new IsoDateTime(new IsoDate(r.Year!.Value, r.Month!.Value, r.Day!.Value), r.Time!.Value);
        if (!DateTimeWithinLimits(dt)) throw Errors.Range("Invalid instant: outside the range of valid instants");
        Int128 ns = LocalEpochNs(dt) - offset;
        if (!IsValidEpochNs(ns)) throw Errors.Range("Invalid instant: outside the range of valid instants");
        return ns;
    }

    /// <summary>CheckISODaysRange: more than 10^8 days from the epoch is outside what Temporal can represent.</summary>
    internal static void CheckDaysRange(Int128 days)
    {
        if (Int128.Abs(days) > 100_000_000) throw Errors.Range("Date-time out of range: more than 100,000,000 days from the epoch");
    }

    /// <summary>InterpretISODateTimeOffset.</summary>
    internal static Int128 InterpretOffset(IsoDate date, IsoTime? time, int behaviour /*0 wall, 1 exact, 2 option*/, long offsetNs, string zone,
        Disambiguation dis, OffsetOption offsetOption, bool matchMinutes)
    {
        if (time is null) return StartOfDay(zone, date);
        var dt = new IsoDateTime(date, time.Value);
        if (behaviour == 0 || (behaviour == 2 && offsetOption == OffsetOption.Ignore)) return GetEpochNsFor(zone, dt, dis);
        if (behaviour == 1 || (behaviour == 2 && offsetOption == OffsetOption.Use))
        {
            Int128 ns = LocalEpochNs(dt) - offsetNs;
            CheckDaysRange(Floor128(ns, NsPerDay));
            if (!IsValidEpochNs(ns)) throw Errors.Range("The resulting instant is outside the range of valid instants");
            return ns;
        }

        CheckDaysRange(EpochDays(date));
        Int128 utc = LocalEpochNs(dt);
        List<Int128> possible = PossibleEpochNs(zone, dt);
        foreach (Int128 c in possible)
        {
            long candidateOffset = (long)(utc - c);
            if (candidateOffset == offsetNs) return c;
            if (matchMinutes && (long)RoundToIncrement(candidateOffset, 60_000_000_000L, RoundingMode.HalfExpand) == offsetNs) return c;
        }

        if (offsetOption == OffsetOption.Reject) throw Errors.Range($"The offset {FormatOffsetPrecise(offsetNs)} is not valid for this date-time in time zone {zone}");
        return GetEpochNsFor(zone, dt, dis);
    }

    internal static (Int128 Ns, string Zone, string Calendar) ToZoned(JsValue item, JsValue options)
    {
        if (item.Ref is JsObject o)
        {
            if (o is JsZonedDateTime z)
            {
                JsObject? ro = GetOptionsObject(options);
                GetDisambiguation(ro); GetOffsetOption(ro, OffsetOption.Reject); GetOverflow(ro);
                return (z.Ns, z.Zone, z.Calendar);
            }

            string cal = CalendarOfItem(o);
            CalFields f = PrepareFields(cal, o, DateFieldNames, [.. TimeFieldNames, "offset", "timeZone"], ["timeZone"]);
            string zone = f.TimeZone!;
            string? offsetString = f.Offset;
            JsObject? opts = GetOptionsObject(options);
            Disambiguation dis = GetDisambiguation(opts);
            OffsetOption oo = GetOffsetOption(opts, OffsetOption.Reject);
            Overflow ov = GetOverflow(opts);
            var (d, t) = InterpretDateTimeFields(cal, f, ov);
            int behaviour = offsetString is null ? 0 : 2;
            long off = offsetString is null ? 0 : ParseOffsetString(offsetString)!.Value;
            Int128 ns = InterpretOffset(d, t, behaviour, off, zone, dis, oo, false);
            return (ns, zone, cal);
        }

        if (!item.IsString) throw Errors.Type($"Invalid zoned date-time: {Show(item)} (expected a string or an object)");
        ParsedIso p = ParseDateTimeString(item.AsString, "Temporal.ZonedDateTime");
        if (p.Zone is null) throw Errors.Range($"Invalid Temporal.ZonedDateTime string \"{Truncate(item.AsString)}\": a time zone annotation such as [UTC] is required");
        string tz = ParseTimeZoneText(p.Zone);
        string calendar = p.Calendar is { } pc ? CanonicalCalendar(pc)! : "iso8601";
        bool matchMinutes = true;
        if (p.OffsetNs is not null && p.OffsetHasSubMinute) matchMinutes = false;
        JsObject? ro2 = GetOptionsObject(options);
        Disambiguation dis2 = GetDisambiguation(ro2);
        OffsetOption oo2 = GetOffsetOption(ro2, OffsetOption.Reject);
        GetOverflow(ro2);
        var date = new IsoDate(p.Year!.Value, p.Month!.Value, p.Day!.Value);
        int beh = p.Z ? 1 : p.OffsetNs is null ? 0 : 2;
        Int128 epoch = InterpretOffset(date, p.Time, beh, p.OffsetNs ?? 0, tz, dis2, oo2, matchMinutes);
        return (epoch, tz, calendar);
    }

    // ---- relativeTo ------------------------------------------------------------------------------------

    internal static (JsZonedDateTime? Zoned, JsPlainDate? Plain) GetRelativeTo(JsObject? options)
    {
        if (options is null) return (null, null);
        JsValue v = options.Get("relativeTo");
        if (v.IsUndefined) return (null, null);
        string calendar;
        IsoDate date;
        IsoTime? time = null;
        string? zone = null;
        long offset = 0;
        int behaviour = 0;
        bool matchMinutes = false;
        if (v.Ref is JsObject o)
        {
            if (o is JsZonedDateTime z) return (z, null);
            if (o is JsPlainDate pd) return (null, pd);
            if (o is JsPlainDateTime pdt) return (null, NewPlainDate(pdt.DateTime.Date, pdt.Calendar));
            calendar = CalendarOfItem(o);
            CalFields f = PrepareFields(calendar, o, DateFieldNames, [.. TimeFieldNames, "offset", "timeZone"], []);
            var (d, t) = InterpretDateTimeFields(calendar, f, Overflow.Constrain);
            date = d; time = t;
            if (f.TimeZone is { } tz0)
            {
                zone = tz0;
                if (f.Offset is { } off0) { behaviour = 2; offset = ParseOffsetString(off0)!.Value; }
            }
        }
        else
        {
            if (!v.IsString) throw Errors.Type($"Invalid relativeTo: {Show(v)} (expected a string, Temporal.PlainDate or Temporal.ZonedDateTime)");
            ParsedIso p = ParseDateTimeString(v.AsString, "relativeTo");
            if (p.Zone is { } za)
            {
                zone = ParseTimeZoneText(za);
                matchMinutes = !(p.OffsetNs is not null && p.OffsetHasSubMinute);
                behaviour = p.Z ? 1 : p.OffsetNs is null ? 0 : 2;
                offset = p.OffsetNs ?? 0;
            }
            else if (p.Z) throw Errors.Range($"Invalid relativeTo string \"{Truncate(v.AsString)}\": a UTC designator needs a time zone annotation");
            calendar = p.Calendar is { } pc ? CanonicalCalendar(pc)! : "iso8601";
            date = new IsoDate(p.Year!.Value, p.Month!.Value, p.Day!.Value);
            time = p.Time;
        }

        if (zone is null) return (null, NewPlainDate(date, calendar));
        Int128 ns = InterpretOffset(date, time, behaviour, offset, zone, Disambiguation.Compatible, OffsetOption.Reject, matchMinutes);
        return (NewZoned(ns, zone, calendar), null);
    }
}
