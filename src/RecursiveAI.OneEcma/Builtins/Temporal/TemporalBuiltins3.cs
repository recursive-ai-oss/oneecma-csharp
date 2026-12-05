using RecursiveAI.OneEcma.Intl.Calendars;
namespace RecursiveAI.OneEcma;

internal static partial class Temporal
{
    private static JsValue DateTimeValue(IsoDateTime dt, string cal) => Obj(NewPlainDateTime(dt, cal));

    /// <summary>RoundISODateTime.</summary>
    internal static IsoDateTime RoundDateTime(IsoDateTime dt, int increment, TUnit unit, RoundingMode mode)
    {
        var (days, time) = RoundTime(dt.Time, increment, unit, mode);
        return new IsoDateTime(AddDays(dt.Date, days), time);
    }

    private static (string Name, Func<double?> _)[] none = [];

    private static CalFields FieldsOfDateTime(string cal, IsoDateTime dt)
    {
        CalFields f = DateToFields(cal, dt.Date, "date");
        f.Hour = dt.Time.Hour; f.Minute = dt.Time.Minute; f.Second = dt.Time.Second;
        f.Millisecond = dt.Time.Millisecond; f.Microsecond = dt.Time.Microsecond; f.Nanosecond = dt.Time.Nanosecond;
        return f;
    }

    private static void SetupPlainDateTime(Realm r, JsObject ns)
    {
        JsObject ctor = MakeClass(r, ns, "PlainDateTime", 3, (t, a, nt) =>
        {
            RequireNew(nt, "PlainDateTime");
            int y = ToIsoInt(A(a, 0), "isoYear"), m = ToIsoInt(A(a, 1), "isoMonth"), d = ToIsoInt(A(a, 2), "isoDay");
            string[] names = TimeFieldNames;
            var v = new double[6];
            for (int i = 0; i < 6; i++) if (!A(a, 3 + i).IsUndefined) v[i] = ToIntegerWithTruncation(a[3 + i], names[i]);
            string cal = A(a, 9).IsUndefined ? "iso8601" : A(a, 9).IsString ? CanonicalCalendar(a[9].AsString) ?? throw Errors.Range($"Invalid calendar \"{a[9].AsString}\"") : throw Errors.Type($"Invalid calendar: {Show(a[9])} (expected a string)");
            if (!IsValidIsoDate(y, m, d)) throw Errors.Range($"Invalid date {y}-{m}-{d}: the month or day is out of range");
            IsoTime time = RegulateTime(v[0], v[1], v[2], v[3], v[4], v[5], Overflow.Reject);
            return Obj(NewPlainDateTime(new IsoDateTime(new IsoDate(y, m, d), time), cal, nt));
        });
        JsObject proto = r.Intrinsics["%Temporal.PlainDateTime.prototype%"];
        Method(r, ctor, "from", 1, (t, a, nt) => { var (dt, c) = ToDateTime(A(a, 0), A(a, 1)); return DateTimeValue(dt, c); });
        Method(r, ctor, "compare", 2, (t, a, nt) =>
        {
            var (one, _) = ToDateTime(A(a, 0), default);
            var (two, _) = ToDateTime(A(a, 1), default);
            return Num(CompareDateTime(one, two));
        });
        SetupCalendarGetters<JsPlainDateTime>(r, proto, "PlainDateTime", p => (p.DateTime.Date, p.Calendar), true, false, false);
        Getter<JsPlainDateTime>(r, proto, "PlainDateTime", "hour", p => Num(p.DateTime.Time.Hour));
        Getter<JsPlainDateTime>(r, proto, "PlainDateTime", "minute", p => Num(p.DateTime.Time.Minute));
        Getter<JsPlainDateTime>(r, proto, "PlainDateTime", "second", p => Num(p.DateTime.Time.Second));
        Getter<JsPlainDateTime>(r, proto, "PlainDateTime", "millisecond", p => Num(p.DateTime.Time.Millisecond));
        Getter<JsPlainDateTime>(r, proto, "PlainDateTime", "microsecond", p => Num(p.DateTime.Time.Microsecond));
        Getter<JsPlainDateTime>(r, proto, "PlainDateTime", "nanosecond", p => Num(p.DateTime.Time.Nanosecond));
        Method(r, proto, "with", 1, (t, a, nt) =>
        {
            JsPlainDateTime p = This<JsPlainDateTime>(t, "Temporal.PlainDateTime.prototype.with");
            JsObject o = A(a, 0).Ref as JsObject ?? throw Errors.Type($"Invalid date-time-like: {Show(A(a, 0))} (expected an object)");
            RejectCalendarOrTimeZone(o);
            CalFields current = FieldsOfDateTime(p.Calendar, p.DateTime);
            CalFields partial = PrepareFields(p.Calendar, o, DateFieldNames, TimeFieldNames, null);
            CalFields merged = MergeFields(p.Calendar, current, partial);
            Overflow ov = GetOverflow(GetOptionsObject(A(a, 1)));
            var (d, time) = InterpretDateTimeFields(p.Calendar, merged, ov);
            return DateTimeValue(new IsoDateTime(d, time), p.Calendar);
        });
        Method(r, proto, "withPlainTime", 0, (t, a, nt) =>
        {
            JsPlainDateTime p = This<JsPlainDateTime>(t, "Temporal.PlainDateTime.prototype.withPlainTime");
            IsoTime time = A(a, 0).IsUndefined ? IsoTime.Midnight : ToTime(a[0], default);
            return DateTimeValue(new IsoDateTime(p.DateTime.Date, time), p.Calendar);
        });
        Method(r, proto, "withCalendar", 1, (t, a, nt) =>
            DateTimeValue(This<JsPlainDateTime>(t, "Temporal.PlainDateTime.prototype.withCalendar").DateTime, ToCalendarIdentifier(A(a, 0))));
        foreach (bool subtract in new[] { false, true })
        {
            Method(r, proto, subtract ? "subtract" : "add", 1, (t, a, nt) =>
            {
                JsPlainDateTime p = This<JsPlainDateTime>(t, subtract ? "Temporal.PlainDateTime.prototype.subtract" : "Temporal.PlainDateTime.prototype.add");
                Dur d = ToDuration(A(a, 0));
                if (subtract) d = Negate(d);
                Overflow ov = GetOverflow(GetOptionsObject(A(a, 1)));
                Int128 time = ToInternalWithDaysAsTime(d).Time;
                var (days, newTime) = BalanceTime(p.DateTime.Time.DayNanoseconds + time);
                IsoDate added = DateAdd(p.Calendar, p.DateTime.Date, d.Years, d.Months, d.Weeks, days, ov);
                return DateTimeValue(new IsoDateTime(added, newTime), p.Calendar);
            });
        }

        foreach (bool since in new[] { false, true })
        {
            Method(r, proto, since ? "since" : "until", 1, (t, a, nt) =>
            {
                JsPlainDateTime p = This<JsPlainDateTime>(t, since ? "Temporal.PlainDateTime.prototype.since" : "Temporal.PlainDateTime.prototype.until");
                var (other, oc) = ToDateTime(A(a, 0), default);
                if (oc != p.Calendar) throw Errors.Range($"Calendars must match: {p.Calendar} and {oc}");
                DiffSettings s = GetDifferenceSettings(since, GetOptionsObject(A(a, 1)), "datetime", [], TUnit.Nanosecond, TUnit.Day);
                if (CompareDateTime(p.DateTime, other) == 0) return DurationValue(Dur.Zero);
                InternalDuration idur = DifferencePlainDateTimeWithRounding(p.DateTime, other, p.Calendar, s.Largest, s.Increment, s.Smallest, s.Mode);
                Dur result = FromInternal(idur, s.Largest);
                return DurationValue(since ? Negate(result) : result);
            });
        }

        Method(r, proto, "round", 1, (t, a, nt) =>
        {
            JsPlainDateTime p = This<JsPlainDateTime>(t, "Temporal.PlainDateTime.prototype.round");
            JsObject o = RoundToObject(A(a, 0));
            double increment = GetRoundingIncrement(o);
            RoundingMode mode = GetRoundingMode(o, RoundingMode.HalfExpand);
            TUnit? smallest = GetUnitOption(o, "smallestUnit", required: true);
            ValidateUnit(smallest, "time", extra: TUnit.Day);
            if (smallest == TUnit.Day) ValidateIncrement(increment, 1, true); else ValidateIncrement(increment, MaximumIncrement(smallest!.Value), false);
            if (smallest == TUnit.Nanosecond && increment == 1) return DateTimeValue(p.DateTime, p.Calendar);
            return DateTimeValue(RoundDateTime(p.DateTime, (int)increment, smallest!.Value, mode), p.Calendar);
        });
        Method(r, proto, "equals", 1, (t, a, nt) =>
        {
            JsPlainDateTime p = This<JsPlainDateTime>(t, "Temporal.PlainDateTime.prototype.equals");
            var (other, c) = ToDateTime(A(a, 0), default);
            return JsValue.FromBoolean(CompareDateTime(p.DateTime, other) == 0 && p.Calendar == c);
        });
        Method(r, proto, "toString", 0, (t, a, nt) =>
        {
            JsPlainDateTime p = This<JsPlainDateTime>(t, "Temporal.PlainDateTime.prototype.toString");
            JsObject? o = GetOptionsObject(A(a, 0));
            ShowCalendar show = GetShowCalendar(o);
            int digits = GetFractionalDigits(o);
            RoundingMode mode = GetRoundingMode(o, RoundingMode.Trunc);
            TUnit? smallest = GetUnitOption(o, "smallestUnit");
            ValidateUnit(smallest, "time");
            if (smallest == TUnit.Hour) throw Errors.Range("smallestUnit must be minute or smaller");
            var (precision, unit, increment) = SecondsPrecision(smallest, digits);
            IsoDateTime rounded = RoundDateTime(p.DateTime, increment, unit, mode);
            if (!DateTimeWithinLimits(rounded)) throw Errors.Range("The rounded date-time is outside the range of valid dates");
            return Ops.Str(DateTimeToString(rounded, p.Calendar, precision, show));
        });
        Method(r, proto, "toJSON", 0, (t, a, nt) =>
        {
            JsPlainDateTime p = This<JsPlainDateTime>(t, "Temporal.PlainDateTime.prototype.toJSON");
            return Ops.Str(DateTimeToString(p.DateTime, p.Calendar, -1, ShowCalendar.Auto));
        });
        Method(r, proto, "toLocaleString", 0, (t, a, nt) => LocaleFormat(This<JsPlainDateTime>(t, "Temporal.PlainDateTime.prototype.toLocaleString"), A(a, 0), A(a, 1)));
        Method(r, proto, "valueOf", 0, (t, a, nt) => throw Errors.Type("Do not use Temporal.PlainDateTime.prototype.valueOf; use Temporal.PlainDateTime.compare to compare date-times"));
        Method(r, proto, "toZonedDateTime", 1, (t, a, nt) =>
        {
            JsPlainDateTime p = This<JsPlainDateTime>(t, "Temporal.PlainDateTime.prototype.toZonedDateTime");
            string zone = ToTimeZoneIdentifier(A(a, 0));
            Disambiguation dis = GetDisambiguation(GetOptionsObject(A(a, 1)));
            return Obj(NewZoned(GetEpochNsFor(zone, p.DateTime, dis), zone, p.Calendar));
        });
        Method(r, proto, "toPlainDate", 0, (t, a, nt) => { JsPlainDateTime p = This<JsPlainDateTime>(t, "Temporal.PlainDateTime.prototype.toPlainDate"); return DateValue(p.DateTime.Date, p.Calendar); });
        Method(r, proto, "toPlainTime", 0, (t, a, nt) => TimeValue(This<JsPlainDateTime>(t, "Temporal.PlainDateTime.prototype.toPlainTime").DateTime.Time));
    }

    // ---- PlainYearMonth --------------------------------------------------------------------------------

    private static JsValue YearMonthValue(IsoDate d, string cal) => Obj(NewPlainYearMonth(d, cal));

    private static string YearMonthString(IsoDate d, string cal, ShowCalendar show)
    {
        string s = PadYear(d.Year) + "-" + d.Month.ToString("00", System.Globalization.NumberFormatInfo.InvariantInfo);
        if (show is ShowCalendar.Always or ShowCalendar.Critical || (show == ShowCalendar.Auto && !IsIso(cal))) s += "-" + d.Day.ToString("00", System.Globalization.NumberFormatInfo.InvariantInfo);
        return s + CalendarAnnotation(cal, show);
    }

    private static void SetupPlainYearMonth(Realm r, JsObject ns)
    {
        JsObject ctor = MakeClass(r, ns, "PlainYearMonth", 2, (t, a, nt) =>
        {
            RequireNew(nt, "PlainYearMonth");
            int y = ToIsoInt(A(a, 0), "isoYear"), m = ToIsoInt(A(a, 1), "isoMonth");
            string cal = A(a, 2).IsUndefined ? "iso8601" : A(a, 2).IsString ? CanonicalCalendar(a[2].AsString) ?? throw Errors.Range($"Invalid calendar \"{a[2].AsString}\"") : throw Errors.Type($"Invalid calendar: {Show(a[2])} (expected a string)");
            int day = A(a, 3).IsUndefined ? 1 : ToIsoInt(a[3], "referenceISODay");
            if (!IsValidIsoDate(y, m, day)) throw Errors.Range($"Invalid year-month {y}-{m} with reference day {day}");
            if (!YearMonthWithinLimits(y, m)) throw Errors.Range("Invalid year-month: outside the range of valid dates");
            return Obj(NewPlainYearMonth(new IsoDate(y, m, day), cal, nt));
        });
        JsObject proto = r.Intrinsics["%Temporal.PlainYearMonth.prototype%"];
        Method(r, ctor, "from", 1, (t, a, nt) => { IsoDate d = ToYearMonthDate(A(a, 0), A(a, 1), out string c); return YearMonthValue(d, c); });
        Method(r, ctor, "compare", 2, (t, a, nt) =>
        {
            IsoDate one = ToYearMonthDate(A(a, 0), default, out _), two = ToYearMonthDate(A(a, 1), default, out _);
            return Num(CompareDate(one, two));
        });
        SetupCalendarGetters<JsPlainYearMonth>(r, proto, "PlainYearMonth", p => (p.Date, p.Calendar), false, true, false);
        foreach (bool subtract in new[] { false, true })
        {
            Method(r, proto, subtract ? "subtract" : "add", 1, (t, a, nt) =>
            {
                JsPlainYearMonth p = This<JsPlainYearMonth>(t, subtract ? "Temporal.PlainYearMonth.prototype.subtract" : "Temporal.PlainYearMonth.prototype.add");
                Dur d = ToDuration(A(a, 0));
                if (subtract) d = Negate(d);
                Overflow ov = GetOverflow(GetOptionsObject(A(a, 1)));
                // AddDurationToYearMonth: only years and months can be added to a month.
                if (d.Weeks != 0 || d.Days != 0 || TimeNs(d) != 0) throw Errors.Range("A year-month can only be changed by years and months, not weeks, days or time units");
                CalFields fields = DateToFields(p.Calendar, p.Date, "year-month");
                fields.Day = 1;
                IsoDate date = CalendarDateFromFields(p.Calendar, fields, Overflow.Constrain);
                IsoDate added = DateAdd(p.Calendar, date, d.Years, d.Months, 0, 0, ov);
                return YearMonthValue(CalendarYearMonthFromFields(p.Calendar, DateToFields(p.Calendar, added, "year-month"), ov), p.Calendar);
            });
        }

        Method(r, proto, "with", 1, (t, a, nt) =>
        {
            JsPlainYearMonth p = This<JsPlainYearMonth>(t, "Temporal.PlainYearMonth.prototype.with");
            JsObject o = A(a, 0).Ref as JsObject ?? throw Errors.Type($"Invalid year-month-like: {Show(A(a, 0))} (expected an object)");
            RejectCalendarOrTimeZone(o);
            CalFields current = DateToFields(p.Calendar, p.Date, "year-month");
            CalFields partial = PrepareFields(p.Calendar, o, YearMonthFieldNames, [], null);
            CalFields merged = MergeFields(p.Calendar, current, partial);
            Overflow ov = GetOverflow(GetOptionsObject(A(a, 1)));
            return YearMonthValue(CalendarYearMonthFromFields(p.Calendar, merged, ov), p.Calendar);
        });
        foreach (bool since in new[] { false, true })
        {
            Method(r, proto, since ? "since" : "until", 1, (t, a, nt) =>
            {
                JsPlainYearMonth p = This<JsPlainYearMonth>(t, since ? "Temporal.PlainYearMonth.prototype.since" : "Temporal.PlainYearMonth.prototype.until");
                IsoDate other = ToYearMonthDate(A(a, 0), default, out string oc);
                if (oc != p.Calendar) throw Errors.Range($"Calendars must match: {p.Calendar} and {oc}");
                DiffSettings s = GetDifferenceSettings(since, GetOptionsObject(A(a, 1)), "date",
                    [TUnit.Week, TUnit.Day, TUnit.Hour, TUnit.Minute, TUnit.Second, TUnit.Millisecond, TUnit.Microsecond, TUnit.Nanosecond], TUnit.Month, TUnit.Year);
                if (CompareDate(p.Date, other) == 0) return DurationValue(Dur.Zero);
                CalFields thisFields = DateToFields(p.Calendar, p.Date, "year-month"); thisFields.Day = 1;
                IsoDate thisDate = CalendarDateFromFields(p.Calendar, thisFields, Overflow.Constrain);
                CalFields otherFields = DateToFields(p.Calendar, other, "year-month"); otherFields.Day = 1;
                IsoDate otherDate = CalendarDateFromFields(p.Calendar, otherFields, Overflow.Constrain);
                var dd = DateUntil(p.Calendar, thisDate, otherDate, s.Largest);
                var idur = new InternalDuration(dd.Years, dd.Months, 0, 0, 0);
                if (s.Smallest != TUnit.Month || s.Increment != 1)
                {
                    var origin = new IsoDateTime(thisDate, IsoTime.Midnight);
                    idur = RoundRelative(idur, LocalEpochNs(origin), LocalEpochNs(new IsoDateTime(otherDate, IsoTime.Midnight)), origin, null, p.Calendar, s.Largest, s.Increment, s.Smallest, s.Mode);
                }

                Dur result = FromInternal(idur, TUnit.Day);
                return DurationValue(since ? Negate(result) : result);
            });
        }

        Method(r, proto, "equals", 1, (t, a, nt) =>
        {
            JsPlainYearMonth p = This<JsPlainYearMonth>(t, "Temporal.PlainYearMonth.prototype.equals");
            IsoDate other = ToYearMonthDate(A(a, 0), default, out string oc);
            return JsValue.FromBoolean(CompareDate(p.Date, other) == 0 && p.Calendar == oc);
        });
        Method(r, proto, "toPlainDate", 1, (t, a, nt) =>
        {
            JsPlainYearMonth p = This<JsPlainYearMonth>(t, "Temporal.PlainYearMonth.prototype.toPlainDate");
            JsObject o = A(a, 0).Ref as JsObject ?? throw Errors.Type($"Invalid day-like: {Show(A(a, 0))} (expected an object)");
            CalFields f = DateToFields(p.Calendar, p.Date, "year-month");
            CalFields input = PrepareFields(p.Calendar, o, ["day"], [], []);
            CalFields merged = MergeFields(p.Calendar, f, input);
            ResolveFields(p.Calendar, merged, "date");
            return DateValue(FieldsToIsoDate(p.Calendar, merged, Overflow.Constrain), p.Calendar);
        });
        Method(r, proto, "toString", 0, (t, a, nt) =>
        {
            JsPlainYearMonth p = This<JsPlainYearMonth>(t, "Temporal.PlainYearMonth.prototype.toString");
            return Ops.Str(YearMonthString(p.Date, p.Calendar, GetShowCalendar(GetOptionsObject(A(a, 0)))));
        });
        Method(r, proto, "toJSON", 0, (t, a, nt) =>
        {
            JsPlainYearMonth p = This<JsPlainYearMonth>(t, "Temporal.PlainYearMonth.prototype.toJSON");
            return Ops.Str(YearMonthString(p.Date, p.Calendar, ShowCalendar.Auto));
        });
        Method(r, proto, "toLocaleString", 0, (t, a, nt) => LocaleFormat(This<JsPlainYearMonth>(t, "Temporal.PlainYearMonth.prototype.toLocaleString"), A(a, 0), A(a, 1)));
        Method(r, proto, "valueOf", 0, (t, a, nt) => throw Errors.Type("Do not use Temporal.PlainYearMonth.prototype.valueOf; use Temporal.PlainYearMonth.compare to compare year-months"));
    }

    // ---- PlainMonthDay ---------------------------------------------------------------------------------

    private static JsValue MonthDayValue(IsoDate d, string cal) => Obj(NewPlainMonthDay(d, cal));

    private static void SetupPlainMonthDay(Realm r, JsObject ns)
    {
        MakeClass(r, ns, "PlainMonthDay", 2, (t, a, nt) =>
        {
            RequireNew(nt, "PlainMonthDay");
            int m = ToIsoInt(A(a, 0), "isoMonth"), d = ToIsoInt(A(a, 1), "isoDay");
            string cal = A(a, 2).IsUndefined ? "iso8601" : A(a, 2).IsString ? CanonicalCalendar(a[2].AsString) ?? throw Errors.Range($"Invalid calendar \"{a[2].AsString}\"") : throw Errors.Type($"Invalid calendar: {Show(a[2])} (expected a string)");
            int y = A(a, 3).IsUndefined ? 1972 : ToIsoInt(a[3], "referenceISOYear");
            if (!IsValidIsoDate(y, m, d)) throw Errors.Range($"Invalid month-day {m}-{d}");
            return Obj(NewPlainMonthDay(new IsoDate(y, m, d), cal, nt));
        });
        JsObject ctor = r.Intrinsics["%Temporal.PlainMonthDay%"];
        JsObject proto = r.Intrinsics["%Temporal.PlainMonthDay.prototype%"];
        Method(r, ctor, "from", 1, (t, a, nt) => { IsoDate d = ToMonthDayDate(A(a, 0), A(a, 1), out string c); return MonthDayValue(d, c); });
        SetupCalendarGetters<JsPlainMonthDay>(r, proto, "PlainMonthDay", p => (p.Date, p.Calendar), false, false, true);
        Method(r, proto, "with", 1, (t, a, nt) =>
        {
            JsPlainMonthDay p = This<JsPlainMonthDay>(t, "Temporal.PlainMonthDay.prototype.with");
            JsObject o = A(a, 0).Ref as JsObject ?? throw Errors.Type($"Invalid month-day-like: {Show(A(a, 0))} (expected an object)");
            RejectCalendarOrTimeZone(o);
            CalFields current = DateToFields(p.Calendar, p.Date, "month-day");
            CalFields partial = PrepareFields(p.Calendar, o, DateFieldNames, [], null);
            CalFields merged = MergeFields(p.Calendar, current, partial);
            Overflow ov = GetOverflow(GetOptionsObject(A(a, 1)));
            ResolveFields(p.Calendar, merged, "month-day");
            return MonthDayValue(MonthDayIsoDate(p.Calendar, merged, ov), p.Calendar);
        });
        Method(r, proto, "equals", 1, (t, a, nt) =>
        {
            JsPlainMonthDay p = This<JsPlainMonthDay>(t, "Temporal.PlainMonthDay.prototype.equals");
            IsoDate other = ToMonthDayDate(A(a, 0), default, out string oc);
            return JsValue.FromBoolean(CompareDate(p.Date, other) == 0 && p.Calendar == oc);
        });
        Method(r, proto, "toPlainDate", 1, (t, a, nt) =>
        {
            JsPlainMonthDay p = This<JsPlainMonthDay>(t, "Temporal.PlainMonthDay.prototype.toPlainDate");
            JsObject o = A(a, 0).Ref as JsObject ?? throw Errors.Type($"Invalid year-like: {Show(A(a, 0))} (expected an object)");
            CalFields f = DateToFields(p.Calendar, p.Date, "month-day");
            CalFields input = PrepareFields(p.Calendar, o, ["year"], [], []);
            CalFields merged = MergeFields(p.Calendar, f, input);
            ResolveFields(p.Calendar, merged, "date");
            return DateValue(FieldsToIsoDate(p.Calendar, merged, Overflow.Constrain), p.Calendar);
        });
        Method(r, proto, "toString", 0, (t, a, nt) =>
        {
            JsPlainMonthDay p = This<JsPlainMonthDay>(t, "Temporal.PlainMonthDay.prototype.toString");
            return Ops.Str(MonthDayString(p.Date, p.Calendar, GetShowCalendar(GetOptionsObject(A(a, 0)))));
        });
        Method(r, proto, "toJSON", 0, (t, a, nt) =>
        {
            JsPlainMonthDay p = This<JsPlainMonthDay>(t, "Temporal.PlainMonthDay.prototype.toJSON");
            return Ops.Str(MonthDayString(p.Date, p.Calendar, ShowCalendar.Auto));
        });
        Method(r, proto, "toLocaleString", 0, (t, a, nt) => LocaleFormat(This<JsPlainMonthDay>(t, "Temporal.PlainMonthDay.prototype.toLocaleString"), A(a, 0), A(a, 1)));
        Method(r, proto, "valueOf", 0, (t, a, nt) => throw Errors.Type("Do not use Temporal.PlainMonthDay.prototype.valueOf; use Temporal.PlainMonthDay.prototype.equals to compare month-days"));
    }

    private static string MonthDayString(IsoDate d, string cal, ShowCalendar show)
    {
        string s = d.Month.ToString("00", System.Globalization.NumberFormatInfo.InvariantInfo) + "-" + d.Day.ToString("00", System.Globalization.NumberFormatInfo.InvariantInfo);
        if (show is ShowCalendar.Always or ShowCalendar.Critical || (show == ShowCalendar.Auto && !IsIso(cal))) s = PadYear(d.Year) + "-" + s;
        return s + CalendarAnnotation(cal, show);
    }
}
