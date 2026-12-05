using RecursiveAI.OneEcma.Intl.Calendars;
namespace RecursiveAI.OneEcma;

internal static partial class Temporal
{
    /// <summary>RejectObjectWithCalendarOrTimeZone.</summary>
    internal static void RejectCalendarOrTimeZone(JsObject o)
    {
        if (o is JsPlainDate or JsPlainDateTime or JsPlainMonthDay or JsPlainYearMonth or JsZonedDateTime)
            throw Errors.Type("The argument must be a plain object of fields, not a Temporal object with a calendar or time zone");
        if (!o.Get("calendar").IsUndefined) throw Errors.Type("The argument must not have a calendar property");
        if (!o.Get("timeZone").IsUndefined) throw Errors.Type("The argument must not have a timeZone property");
    }

    /// <summary>CalendarMergeFields: fields of <paramref name="add"/> replace the base fields they conflict with.</summary>
    internal static CalFields MergeFields(string calendar, CalFields b, CalFields add)
    {
        var ignored = new HashSet<string>();
        void Mark(string key)
        {
            ignored.Add(key);
            if (key == "month") ignored.Add("monthCode");
            if (key == "monthCode") ignored.Add("month");
            if (!IsIso(calendar) && CalendarHasEras(calendar))
            {
                if (key is "era" or "eraYear" or "year") { ignored.Add("era"); ignored.Add("eraYear"); ignored.Add("year"); }
                if (key is "day" or "month" or "monthCode" && Cal(calendar).HasMidYearEras) { ignored.Add("era"); ignored.Add("eraYear"); }
            }
        }

        if (add.Era is not null) Mark("era");
        if (add.EraYear is not null) Mark("eraYear");
        if (add.Year is not null) Mark("year");
        if (add.Month is not null) Mark("month");
        if (add.MonthCode is not null) Mark("monthCode");
        if (add.Day is not null) Mark("day");
        if (add.Hour is not null) Mark("hour");
        if (add.Minute is not null) Mark("minute");
        if (add.Second is not null) Mark("second");
        if (add.Millisecond is not null) Mark("millisecond");
        if (add.Microsecond is not null) Mark("microsecond");
        if (add.Nanosecond is not null) Mark("nanosecond");
        if (add.Offset is not null) Mark("offset");
        if (add.TimeZone is not null) Mark("timeZone");
        var r = new CalFields();
        r.Era = ignored.Contains("era") ? add.Era : b.Era ?? add.Era;
        r.EraYear = ignored.Contains("eraYear") ? add.EraYear : b.EraYear ?? add.EraYear;
        r.Year = ignored.Contains("year") ? add.Year : b.Year ?? add.Year;
        r.Month = ignored.Contains("month") ? add.Month : b.Month ?? add.Month;
        r.MonthCode = ignored.Contains("monthCode") ? add.MonthCode : b.MonthCode ?? add.MonthCode;
        r.Day = ignored.Contains("day") ? add.Day : b.Day ?? add.Day;
        r.Hour = add.Hour ?? b.Hour; r.Minute = add.Minute ?? b.Minute; r.Second = add.Second ?? b.Second;
        r.Millisecond = add.Millisecond ?? b.Millisecond; r.Microsecond = add.Microsecond ?? b.Microsecond; r.Nanosecond = add.Nanosecond ?? b.Nanosecond;
        r.Offset = add.Offset ?? b.Offset; r.TimeZone = add.TimeZone ?? b.TimeZone;
        return r;
    }

    /// <summary>ISODateToFields: the year, month code and day of a date in its calendar.</summary>
    internal static CalFields DateToFields(string calendar, IsoDate d, string type)
    {
        CalendarDate cd = ToCalendarDate(calendar, d);
        var f = new CalFields { MonthCode = cd.MonthCode };
        if (type is "date" or "month-day") f.Day = cd.Day;
        if (type is "date" or "year-month") f.Year = cd.Year;
        return f;
    }

    private static int IsoWeekOfYear(IsoDate d, out int weekYear)
    {
        int dow = DayOfWeek(d), doy = DayOfYear(d);
        int week = (doy - dow + 10) / 7;
        weekYear = d.Year;
        if (week < 1)
        {
            weekYear = d.Year - 1;
            return WeeksInYear(weekYear);
        }

        if (week > WeeksInYear(d.Year)) { weekYear = d.Year + 1; return 1; }
        return week;
    }

    private static int WeeksInYear(int y)
    {
        int Jan1Dow(int yy) => DayOfWeek(new IsoDate(yy, 1, 1));
        bool p = Jan1Dow(y) == 4 || (IsLeap(y) && Jan1Dow(y) == 3);
        return p ? 53 : 52;
    }

    // ---- PlainTime -------------------------------------------------------------------------------------

    private static JsValue TimeValue(IsoTime t) => Obj(NewPlainTime(t));

    private static IsoTime AddTimeNs(IsoTime t, Int128 ns) => BalanceTime(t.DayNanoseconds + ns).Time;

    private static void SetupPlainTime(Realm r, JsObject ns)
    {
        JsObject ctor = MakeClass(r, ns, "PlainTime", 0, (t, a, nt) =>
        {
            RequireNew(nt, "PlainTime");
            string[] names = TimeFieldNames;
            var v = new double[6];
            for (int i = 0; i < 6; i++) if (!A(a, i).IsUndefined) v[i] = ToIntegerWithTruncation(a[i], names[i]);
            return Obj(NewPlainTime(RegulateTime(v[0], v[1], v[2], v[3], v[4], v[5], Overflow.Reject), nt));
        });
        JsObject proto = r.Intrinsics["%Temporal.PlainTime.prototype%"];
        Method(r, ctor, "from", 1, (t, a, nt) => TimeValue(ToTime(A(a, 0), A(a, 1))));
        Method(r, ctor, "compare", 2, (t, a, nt) =>
        {
            IsoTime one = ToTime(A(a, 0), default), two = ToTime(A(a, 1), default);
            return Num(CompareTime(one, two));
        });
        Getter<JsPlainTime>(r, proto, "PlainTime", "hour", p => Num(p.Time.Hour));
        Getter<JsPlainTime>(r, proto, "PlainTime", "minute", p => Num(p.Time.Minute));
        Getter<JsPlainTime>(r, proto, "PlainTime", "second", p => Num(p.Time.Second));
        Getter<JsPlainTime>(r, proto, "PlainTime", "millisecond", p => Num(p.Time.Millisecond));
        Getter<JsPlainTime>(r, proto, "PlainTime", "microsecond", p => Num(p.Time.Microsecond));
        Getter<JsPlainTime>(r, proto, "PlainTime", "nanosecond", p => Num(p.Time.Nanosecond));
        foreach (bool subtract in new[] { false, true })
        {
            Method(r, proto, subtract ? "subtract" : "add", 1, (t, a, nt) =>
            {
                JsPlainTime p = This<JsPlainTime>(t, subtract ? "Temporal.PlainTime.prototype.subtract" : "Temporal.PlainTime.prototype.add");
                Dur d = ToDuration(A(a, 0));
                Int128 time = ToInternalWithDaysAsTime(d).Time;
                return TimeValue(AddTimeNs(p.Time, subtract ? -time : time));
            });
        }

        Method(r, proto, "with", 1, (t, a, nt) =>
        {
            JsPlainTime p = This<JsPlainTime>(t, "Temporal.PlainTime.prototype.with");
            JsObject o = A(a, 0).Ref as JsObject ?? throw Errors.Type($"Invalid time-like: {Show(A(a, 0))} (expected an object)");
            RejectCalendarOrTimeZone(o);
            CalFields f = PrepareFields("iso8601", o, [], TimeFieldNames, null);
            Overflow ov = GetOverflow(GetOptionsObject(A(a, 1)));
            IsoTime c = p.Time;
            return TimeValue(RegulateTime(f.Hour ?? c.Hour, f.Minute ?? c.Minute, f.Second ?? c.Second, f.Millisecond ?? c.Millisecond, f.Microsecond ?? c.Microsecond, f.Nanosecond ?? c.Nanosecond, ov));
        });
        foreach (bool since in new[] { false, true })
        {
            Method(r, proto, since ? "since" : "until", 1, (t, a, nt) =>
            {
                JsPlainTime p = This<JsPlainTime>(t, since ? "Temporal.PlainTime.prototype.since" : "Temporal.PlainTime.prototype.until");
                IsoTime other = ToTime(A(a, 0), default);
                DiffSettings s = GetDifferenceSettings(since, GetOptionsObject(A(a, 1)), "time", [], TUnit.Nanosecond, TUnit.Hour);
                Int128 diff = (Int128)other.DayNanoseconds - p.Time.DayNanoseconds;
                Int128 rounded = RoundTimeToIncrement(diff, (Int128)UnitNs[(int)s.Smallest] * (Int128)s.Increment, s.Mode);
                Dur result = FromInternal(new InternalDuration(0, 0, 0, 0, rounded), s.Largest);
                return DurationValue(since ? Negate(result) : result);
            });
        }

        Method(r, proto, "round", 1, (t, a, nt) =>
        {
            JsPlainTime p = This<JsPlainTime>(t, "Temporal.PlainTime.prototype.round");
            JsObject o = RoundToObject(A(a, 0));
            double increment = GetRoundingIncrement(o);
            RoundingMode mode = GetRoundingMode(o, RoundingMode.HalfExpand);
            TUnit? smallest = GetUnitOption(o, "smallestUnit", required: true);
            ValidateUnit(smallest, "time");
            ValidateIncrement(increment, MaximumIncrement(smallest!.Value), false);
            return TimeValue(RoundTime(p.Time, (int)increment, smallest.Value, mode).Time);
        });
        Method(r, proto, "equals", 1, (t, a, nt) =>
        {
            JsPlainTime p = This<JsPlainTime>(t, "Temporal.PlainTime.prototype.equals");
            return JsValue.FromBoolean(CompareTime(p.Time, ToTime(A(a, 0), default)) == 0);
        });
        Method(r, proto, "toString", 0, (t, a, nt) =>
        {
            JsPlainTime p = This<JsPlainTime>(t, "Temporal.PlainTime.prototype.toString");
            JsObject? o = GetOptionsObject(A(a, 0));
            int digits = GetFractionalDigits(o);
            RoundingMode mode = GetRoundingMode(o, RoundingMode.Trunc);
            TUnit? smallest = GetUnitOption(o, "smallestUnit");
            ValidateUnit(smallest, "time");
            if (smallest == TUnit.Hour) throw Errors.Range("smallestUnit must be minute or smaller");
            var (precision, unit, increment) = SecondsPrecision(smallest, digits);
            IsoTime rounded = RoundTime(p.Time, increment, unit, mode).Time;
            return Ops.Str(TimeString(rounded, precision));
        });
        Method(r, proto, "toJSON", 0, (t, a, nt) => Ops.Str(TimeString(This<JsPlainTime>(t, "Temporal.PlainTime.prototype.toJSON").Time, -1)));
        Method(r, proto, "toLocaleString", 0, (t, a, nt) => LocaleFormat(This<JsPlainTime>(t, "Temporal.PlainTime.prototype.toLocaleString"), A(a, 0), A(a, 1)));
        Method(r, proto, "valueOf", 0, (t, a, nt) => throw Errors.Type("Do not use Temporal.PlainTime.prototype.valueOf; use Temporal.PlainTime.compare to compare times"));
    }

    // ---- PlainDate -------------------------------------------------------------------------------------

    private static JsValue DateValue(IsoDate d, string cal) => Obj(NewPlainDate(d, cal));

    private static JsValue MaybeNum(int? v) => v is null ? default : Num(v.Value);

    internal static void SetupCalendarGetters<T>(Realm r, JsObject proto, string cls, Func<T, (IsoDate Date, string Cal)> get, bool dateParts, bool yearMonthParts, bool monthDayParts) where T : JsObject
    {
        Getter<T>(r, proto, cls, "calendarId", p => Ops.Str(get(p).Cal));
        if (dateParts || yearMonthParts)
        {
            Getter<T>(r, proto, cls, "era", p => { var (d, c) = get(p); return ToCalendarDate(c, d).Era is { } e && !IsIso(c) ? Ops.Str(e) : default; });
            Getter<T>(r, proto, cls, "eraYear", p => { var (d, c) = get(p); return !IsIso(c) ? MaybeNum(ToCalendarDate(c, d).EraYear) : default; });
            Getter<T>(r, proto, cls, "year", p => { var (d, c) = get(p); return Num(ToCalendarDate(c, d).Year); });
            Getter<T>(r, proto, cls, "month", p => { var (d, c) = get(p); return Num(ToCalendarDate(c, d).Month); });
        }

        Getter<T>(r, proto, cls, "monthCode", p => { var (d, c) = get(p); return Ops.Str(ToCalendarDate(c, d).MonthCode); });
        if (dateParts || monthDayParts) Getter<T>(r, proto, cls, "day", p => { var (d, c) = get(p); return Num(ToCalendarDate(c, d).Day); });
        if (dateParts)
        {
            Getter<T>(r, proto, cls, "dayOfWeek", p => Num(DayOfWeek(get(p).Date)));
            Getter<T>(r, proto, cls, "dayOfYear", p => { var (d, c) = get(p); return Num(ToCalendarDate(c, d).DayOfYear); });
            Getter<T>(r, proto, cls, "weekOfYear", p => { var (d, c) = get(p); return IsIso(c) ? Num(IsoWeekOfYear(d, out _)) : default; });
            Getter<T>(r, proto, cls, "yearOfWeek", p => { var (d, c) = get(p); if (!IsIso(c)) return default; IsoWeekOfYear(d, out int wy); return Num(wy); });
            Getter<T>(r, proto, cls, "daysInWeek", p => Num(7));
        }

        if (dateParts || yearMonthParts)
        {
            Getter<T>(r, proto, cls, "daysInMonth", p => { var (d, c) = get(p); return Num(ToCalendarDate(c, d).DaysInMonth); });
            Getter<T>(r, proto, cls, "daysInYear", p => { var (d, c) = get(p); return Num(ToCalendarDate(c, d).DaysInYear); });
            Getter<T>(r, proto, cls, "monthsInYear", p => { var (d, c) = get(p); return Num(ToCalendarDate(c, d).MonthsInYear); });
            Getter<T>(r, proto, cls, "inLeapYear", p => { var (d, c) = get(p); return JsValue.FromBoolean(ToCalendarDate(c, d).InLeapYear); });
        }
    }

    private static IsoDate AddDurationToDate(bool subtract, IsoDate date, string cal, JsValue durationLike, JsValue options)
    {
        Dur d = ToDuration(durationLike);
        if (subtract) d = Negate(d);
        Overflow ov = GetOverflow(GetOptionsObject(options));
        InternalDuration idur = ToInternalWithDaysAsTime(d);
        double days = (double)(idur.Time / NsPerDay);
        return DateAdd(cal, date, d.Years, d.Months, d.Weeks, days, ov);
    }

    private static JsValue DifferenceDate(bool since, JsPlainDate p, JsValue otherV, JsValue options)
    {
        (IsoDate other, string ocal) = ToDate(otherV, default);
        if (p.Calendar != ocal) throw Errors.Range($"Calendars must match: {p.Calendar} and {ocal}");
        JsObject? o = GetOptionsObject(options);
        DiffSettings s = GetDifferenceSettings(since, o, "date", [TUnit.Hour, TUnit.Minute, TUnit.Second, TUnit.Millisecond, TUnit.Microsecond, TUnit.Nanosecond], TUnit.Day, TUnit.Day);
        if (CompareDate(p.Date, other) == 0) return DurationValue(Dur.Zero);
        var dd = DateUntil(p.Calendar, p.Date, other, s.Largest);
        var idur = new InternalDuration(dd.Years, dd.Months, dd.Weeks, dd.Days, 0);
        if (s.Smallest != TUnit.Day || s.Increment != 1)
        {
            var origin = new IsoDateTime(p.Date, IsoTime.Midnight);
            var dest = new IsoDateTime(other, IsoTime.Midnight);
            idur = RoundRelative(idur, LocalEpochNs(origin), LocalEpochNs(dest), origin, null, p.Calendar, s.Largest, s.Increment, s.Smallest, s.Mode);
        }

        Dur result = FromInternal(idur, TUnit.Day);
        return DurationValue(since ? Negate(result) : result);
    }

    private static void SetupPlainDate(Realm r, JsObject ns)
    {
        JsObject ctor = MakeClass(r, ns, "PlainDate", 3, (t, a, nt) =>
        {
            RequireNew(nt, "PlainDate");
            int y = ToIsoInt(A(a, 0), "isoYear"), m = ToIsoInt(A(a, 1), "isoMonth"), d = ToIsoInt(A(a, 2), "isoDay");
            string cal = A(a, 3).IsUndefined ? "iso8601" : A(a, 3).IsString ? CanonicalCalendar(a[3].AsString) ?? throw Errors.Range($"Invalid calendar \"{a[3].AsString}\"") : throw Errors.Type($"Invalid calendar: {Show(a[3])} (expected a string)");
            if (!IsValidIsoDate(y, m, d)) throw Errors.Range($"Invalid date {y}-{m}-{d}: the month or day is out of range");
            return Obj(NewPlainDate(new IsoDate(y, m, d), cal, nt));
        });
        JsObject proto = r.Intrinsics["%Temporal.PlainDate.prototype%"];
        Method(r, ctor, "from", 1, (t, a, nt) => { var (d, c) = ToDate(A(a, 0), A(a, 1)); return DateValue(d, c); });
        Method(r, ctor, "compare", 2, (t, a, nt) =>
        {
            var (one, _) = ToDate(A(a, 0), default);
            var (two, _) = ToDate(A(a, 1), default);
            return Num(CompareDate(one, two));
        });
        SetupCalendarGetters<JsPlainDate>(r, proto, "PlainDate", p => (p.Date, p.Calendar), true, false, false);
        Method(r, proto, "toPlainYearMonth", 0, (t, a, nt) =>
        {
            JsPlainDate p = This<JsPlainDate>(t, "Temporal.PlainDate.prototype.toPlainYearMonth");
            CalFields f = DateToFields(p.Calendar, p.Date, "year-month");
            ResolveFields(p.Calendar, f, "year-month");
            return Obj(NewPlainYearMonth(YearMonthIsoDate(p.Calendar, f, Overflow.Constrain), p.Calendar));
        });
        Method(r, proto, "toPlainMonthDay", 0, (t, a, nt) =>
        {
            JsPlainDate p = This<JsPlainDate>(t, "Temporal.PlainDate.prototype.toPlainMonthDay");
            CalFields f = DateToFields(p.Calendar, p.Date, "month-day");
            ResolveFields(p.Calendar, f, "month-day");
            return Obj(NewPlainMonthDay(MonthDayIsoDate(p.Calendar, f, Overflow.Constrain), p.Calendar));
        });
        foreach (bool subtract in new[] { false, true })
        {
            Method(r, proto, subtract ? "subtract" : "add", 1, (t, a, nt) =>
            {
                JsPlainDate p = This<JsPlainDate>(t, subtract ? "Temporal.PlainDate.prototype.subtract" : "Temporal.PlainDate.prototype.add");
                return DateValue(AddDurationToDate(subtract, p.Date, p.Calendar, A(a, 0), A(a, 1)), p.Calendar);
            });
        }

        Method(r, proto, "with", 1, (t, a, nt) =>
        {
            JsPlainDate p = This<JsPlainDate>(t, "Temporal.PlainDate.prototype.with");
            JsObject o = A(a, 0).Ref as JsObject ?? throw Errors.Type($"Invalid date-like: {Show(A(a, 0))} (expected an object)");
            RejectCalendarOrTimeZone(o);
            CalFields current = DateToFields(p.Calendar, p.Date, "date");
            CalFields partial = PrepareFields(p.Calendar, o, DateFieldNames, [], null);
            CalFields merged = MergeFields(p.Calendar, current, partial);
            Overflow ov = GetOverflow(GetOptionsObject(A(a, 1)));
            ResolveFields(p.Calendar, merged, "date");
            return DateValue(FieldsToIsoDate(p.Calendar, merged, ov), p.Calendar);
        });
        Method(r, proto, "withCalendar", 1, (t, a, nt) =>
        {
            JsPlainDate p = This<JsPlainDate>(t, "Temporal.PlainDate.prototype.withCalendar");
            return DateValue(p.Date, ToCalendarIdentifier(A(a, 0)));
        });
        foreach (bool since in new[] { false, true })
        {
            Method(r, proto, since ? "since" : "until", 1, (t, a, nt) =>
                DifferenceDate(since, This<JsPlainDate>(t, since ? "Temporal.PlainDate.prototype.since" : "Temporal.PlainDate.prototype.until"), A(a, 0), A(a, 1)));
        }

        Method(r, proto, "equals", 1, (t, a, nt) =>
        {
            JsPlainDate p = This<JsPlainDate>(t, "Temporal.PlainDate.prototype.equals");
            var (d, c) = ToDate(A(a, 0), default);
            return JsValue.FromBoolean(CompareDate(p.Date, d) == 0 && p.Calendar == c);
        });
        Method(r, proto, "toPlainDateTime", 0, (t, a, nt) =>
        {
            JsPlainDate p = This<JsPlainDate>(t, "Temporal.PlainDate.prototype.toPlainDateTime");
            IsoTime time = A(a, 0).IsUndefined ? IsoTime.Midnight : ToTime(a[0], default);
            return Obj(NewPlainDateTime(new IsoDateTime(p.Date, time), p.Calendar));
        });
        Method(r, proto, "toZonedDateTime", 1, (t, a, nt) =>
        {
            JsPlainDate p = This<JsPlainDate>(t, "Temporal.PlainDate.prototype.toZonedDateTime");
            JsValue item = A(a, 0);
            string zone;
            JsValue timeLike = default;
            if (item.Ref is JsObject io)
            {
                JsValue tzLike = io.Get("timeZone");
                if (tzLike.IsUndefined) zone = ToTimeZoneIdentifier(item);
                else { zone = ToTimeZoneIdentifier(tzLike); timeLike = io.Get("plainTime"); }
            }
            else zone = ToTimeZoneIdentifier(item);
            Int128 ns = timeLike.IsUndefined ? StartOfDay(zone, p.Date) : GetEpochNsFor(zone, new IsoDateTime(p.Date, ToTime(timeLike, default)), Disambiguation.Compatible);
            return Obj(NewZoned(ns, zone, p.Calendar));
        });
        Method(r, proto, "toString", 0, (t, a, nt) =>
        {
            JsPlainDate p = This<JsPlainDate>(t, "Temporal.PlainDate.prototype.toString");
            ShowCalendar show = GetShowCalendar(GetOptionsObject(A(a, 0)));
            return Ops.Str(DateString(p.Date) + CalendarAnnotation(p.Calendar, show));
        });
        Method(r, proto, "toJSON", 0, (t, a, nt) =>
        {
            JsPlainDate p = This<JsPlainDate>(t, "Temporal.PlainDate.prototype.toJSON");
            return Ops.Str(DateString(p.Date) + CalendarAnnotation(p.Calendar, ShowCalendar.Auto));
        });
        Method(r, proto, "toLocaleString", 0, (t, a, nt) => LocaleFormat(This<JsPlainDate>(t, "Temporal.PlainDate.prototype.toLocaleString"), A(a, 0), A(a, 1)));
        Method(r, proto, "valueOf", 0, (t, a, nt) => throw Errors.Type("Do not use Temporal.PlainDate.prototype.valueOf; use Temporal.PlainDate.compare to compare dates"));
    }

    internal static JsValue LocaleFormat(JsObject value, JsValue locales, JsValue options)
    {
        Realm r = Ops.CurrentRealm;
        JsValue intl = r.Global.Get("Intl");
        if (intl.Ref is JsObject io && io.Get("DateTimeFormat").Ref is JsObject dtf)
        {
            JsObject fmt = Ops.Construct(dtf, [locales, options]);
            return Ops.Invoke(Obj(fmt), "format", [Obj(value)]);
        }

        return Ops.Str(value.ToString() ?? "");
    }
}
