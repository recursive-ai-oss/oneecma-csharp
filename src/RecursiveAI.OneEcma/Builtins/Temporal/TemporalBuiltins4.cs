using RecursiveAI.OneEcma.Intl.Calendars;
namespace RecursiveAI.OneEcma;

internal static partial class Temporal
{
    private static JsValue ZonedValue(Int128 ns, string zone, string cal) => Obj(NewZoned(ns, zone, cal));

    private static IsoDateTime ZLocal(JsZonedDateTime z) => ZoneDateTime(z.Zone, z.Ns);

    private static (IsoDate Date, string Cal) ZDate(JsZonedDateTime z) => (ZLocal(z).Date, z.Calendar);

    private static void SetupZonedDateTime(Realm r, JsObject ns)
    {
        JsObject ctor = MakeClass(r, ns, "ZonedDateTime", 2, (t, a, nt) =>
        {
            RequireNew(nt, "ZonedDateTime");
            Int128 epoch = ToEpochNs(A(a, 0));
            if (!A(a, 1).IsString) throw Errors.Type($"Invalid time zone: {Show(A(a, 1))} (expected a string)");
            string raw = A(a, 1).AsString;
            if (!IsTimeZoneIdentifierText(raw)) throw Errors.Range($"Invalid time zone identifier \"{raw}\"");
            string zone = NormalizeZoneId(raw) ?? throw Errors.Range($"Unknown time zone \"{raw}\"");
            string cal = A(a, 2).IsUndefined ? "iso8601" : A(a, 2).IsString ? CanonicalCalendar(a[2].AsString) ?? throw Errors.Range($"Invalid calendar \"{a[2].AsString}\"") : throw Errors.Type($"Invalid calendar: {Show(a[2])} (expected a string)");
            return Obj(NewZoned(epoch, zone, cal, nt));
        });
        JsObject proto = r.Intrinsics["%Temporal.ZonedDateTime.prototype%"];
        Method(r, ctor, "from", 1, (t, a, nt) => { var (n, z, c) = ToZoned(A(a, 0), A(a, 1)); return ZonedValue(n, z, c); });
        Method(r, ctor, "compare", 2, (t, a, nt) =>
        {
            var (one, _, _) = ToZoned(A(a, 0), default);
            var (two, _, _) = ToZoned(A(a, 1), default);
            return Num(one.CompareTo(two));
        });
        SetupCalendarGetters<JsZonedDateTime>(r, proto, "ZonedDateTime", ZDate, true, false, false);
        Getter<JsZonedDateTime>(r, proto, "ZonedDateTime", "timeZoneId", z => Ops.Str(z.Zone));
        Getter<JsZonedDateTime>(r, proto, "ZonedDateTime", "hour", z => Num(ZLocal(z).Time.Hour));
        Getter<JsZonedDateTime>(r, proto, "ZonedDateTime", "minute", z => Num(ZLocal(z).Time.Minute));
        Getter<JsZonedDateTime>(r, proto, "ZonedDateTime", "second", z => Num(ZLocal(z).Time.Second));
        Getter<JsZonedDateTime>(r, proto, "ZonedDateTime", "millisecond", z => Num(ZLocal(z).Time.Millisecond));
        Getter<JsZonedDateTime>(r, proto, "ZonedDateTime", "microsecond", z => Num(ZLocal(z).Time.Microsecond));
        Getter<JsZonedDateTime>(r, proto, "ZonedDateTime", "nanosecond", z => Num(ZLocal(z).Time.Nanosecond));
        Getter<JsZonedDateTime>(r, proto, "ZonedDateTime", "epochMilliseconds", z => Num((double)Floor128(z.Ns, 1_000_000)));
        Getter<JsZonedDateTime>(r, proto, "ZonedDateTime", "epochNanoseconds", z => BigIntValue(z.Ns));
        Getter<JsZonedDateTime>(r, proto, "ZonedDateTime", "hoursInDay", z =>
        {
            IsoDate today = ZLocal(z).Date;
            Int128 start = StartOfDay(z.Zone, today), end = StartOfDay(z.Zone, AddDays(today, 1));
            return Num(TotalNs(end - start, TUnit.Hour));
        });
        Getter<JsZonedDateTime>(r, proto, "ZonedDateTime", "offsetNanoseconds", z => Num(ZoneOffsetNs(z.Zone, z.Ns)));
        Getter<JsZonedDateTime>(r, proto, "ZonedDateTime", "offset", z => Ops.Str(FormatOffsetPrecise(ZoneOffsetNs(z.Zone, z.Ns))));
        Method(r, proto, "with", 1, (t, a, nt) =>
        {
            JsZonedDateTime z = This<JsZonedDateTime>(t, "Temporal.ZonedDateTime.prototype.with");
            JsObject o = A(a, 0).Ref as JsObject ?? throw Errors.Type($"Invalid zoned date-time-like: {Show(A(a, 0))} (expected an object)");
            RejectCalendarOrTimeZone(o);
            IsoDateTime local = ZLocal(z);
            long offsetNs = ZoneOffsetNs(z.Zone, z.Ns);
            CalFields current = FieldsOfDateTime(z.Calendar, local);
            current.Offset = FormatOffsetPrecise(offsetNs);
            CalFields partial = PrepareFields(z.Calendar, o, DateFieldNames, [.. TimeFieldNames, "offset"], null);
            CalFields merged = MergeFields(z.Calendar, current, partial);
            JsObject? opts = GetOptionsObject(A(a, 1));
            Disambiguation dis = GetDisambiguation(opts);
            OffsetOption oo = GetOffsetOption(opts, OffsetOption.Prefer);
            Overflow ov = GetOverflow(opts);
            var (d, time) = InterpretDateTimeFields(z.Calendar, merged, ov);
            long newOffset = ParseOffsetString(merged.Offset!)!.Value;
            Int128 epoch = InterpretOffset(d, time, 2, newOffset, z.Zone, dis, oo, false);
            return ZonedValue(epoch, z.Zone, z.Calendar);
        });
        Method(r, proto, "withPlainTime", 0, (t, a, nt) =>
        {
            JsZonedDateTime z = This<JsZonedDateTime>(t, "Temporal.ZonedDateTime.prototype.withPlainTime");
            IsoDate date = ZLocal(z).Date;
            Int128 epoch = A(a, 0).IsUndefined ? StartOfDay(z.Zone, date) : GetEpochNsFor(z.Zone, new IsoDateTime(date, ToTime(a[0], default)), Disambiguation.Compatible);
            return ZonedValue(epoch, z.Zone, z.Calendar);
        });
        Method(r, proto, "withTimeZone", 1, (t, a, nt) =>
        {
            JsZonedDateTime z = This<JsZonedDateTime>(t, "Temporal.ZonedDateTime.prototype.withTimeZone");
            return ZonedValue(z.Ns, ToTimeZoneIdentifier(A(a, 0)), z.Calendar);
        });
        Method(r, proto, "withCalendar", 1, (t, a, nt) =>
        {
            JsZonedDateTime z = This<JsZonedDateTime>(t, "Temporal.ZonedDateTime.prototype.withCalendar");
            return ZonedValue(z.Ns, z.Zone, ToCalendarIdentifier(A(a, 0)));
        });
        foreach (bool subtract in new[] { false, true })
        {
            Method(r, proto, subtract ? "subtract" : "add", 1, (t, a, nt) =>
            {
                JsZonedDateTime z = This<JsZonedDateTime>(t, subtract ? "Temporal.ZonedDateTime.prototype.subtract" : "Temporal.ZonedDateTime.prototype.add");
                Dur d = ToDuration(A(a, 0));
                if (subtract) d = Negate(d);
                Overflow ov = GetOverflow(GetOptionsObject(A(a, 1)));
                return ZonedValue(AddZonedDateTime(z.Ns, z.Zone, z.Calendar, ToInternal(d), ov), z.Zone, z.Calendar);
            });
        }

        foreach (bool since in new[] { false, true })
        {
            Method(r, proto, since ? "since" : "until", 1, (t, a, nt) =>
            {
                JsZonedDateTime z = This<JsZonedDateTime>(t, since ? "Temporal.ZonedDateTime.prototype.since" : "Temporal.ZonedDateTime.prototype.until");
                var (otherNs, otherZone, otherCal) = ToZoned(A(a, 0), default);
                if (otherCal != z.Calendar) throw Errors.Range($"Calendars must match: {z.Calendar} and {otherCal}");
                DiffSettings s = GetDifferenceSettings(since, GetOptionsObject(A(a, 1)), "datetime", [], TUnit.Nanosecond, TUnit.Hour);
                if (!IsDateUnit(s.Largest))
                {
                    InternalDuration diff = DifferenceInstant(z.Ns, otherNs, s.Increment, s.Smallest, s.Mode);
                    Dur res = FromInternal(diff, s.Largest);
                    return DurationValue(since ? Negate(res) : res);
                }

                if (!ZoneEquals(z.Zone, otherZone)) throw Errors.Range($"Time zones must match to compute a difference in {UnitNames[(int)s.Largest]}s: {z.Zone} and {otherZone}");
                if (z.Ns == otherNs) return DurationValue(Dur.Zero);
                InternalDuration idur = DifferenceZonedDateTimeWithRounding(z.Ns, otherNs, z.Zone, z.Calendar, s.Largest, s.Increment, s.Smallest, s.Mode);
                Dur result = FromInternal(idur, TUnit.Hour);
                return DurationValue(since ? Negate(result) : result);
            });
        }

        Method(r, proto, "round", 1, (t, a, nt) =>
        {
            JsZonedDateTime z = This<JsZonedDateTime>(t, "Temporal.ZonedDateTime.prototype.round");
            JsObject o = RoundToObject(A(a, 0));
            double increment = GetRoundingIncrement(o);
            RoundingMode mode = GetRoundingMode(o, RoundingMode.HalfExpand);
            TUnit? smallest = GetUnitOption(o, "smallestUnit", required: true);
            ValidateUnit(smallest, "time", extra: TUnit.Day);
            if (smallest == TUnit.Day) ValidateIncrement(increment, 1, true); else ValidateIncrement(increment, MaximumIncrement(smallest!.Value), false);
            if (smallest == TUnit.Nanosecond && increment == 1) return ZonedValue(z.Ns, z.Zone, z.Calendar);
            IsoDateTime local = ZLocal(z);
            Int128 epoch;
            if (smallest == TUnit.Day)
            {
                Int128 start = StartOfDay(z.Zone, local.Date), end = StartOfDay(z.Zone, AddDays(local.Date, 1));
                Int128 dayLength = end - start;
                if (dayLength <= 0) throw Errors.Range("The day has no length in this time zone");
                // When midnight happens twice, the second hour-run of a date lies past the next date's first start; the result is
                // still one of the two day starts, never an instant between them.
                if (z.Ns - start >= dayLength) epoch = mode is RoundingMode.Floor or RoundingMode.Trunc ? start : end;
                else epoch = start + RoundToIncrement(z.Ns - start, dayLength, mode);
            }
            else
            {
                IsoDateTime rounded = RoundDateTime(local, (int)increment, smallest!.Value, mode);
                epoch = InterpretOffset(rounded.Date, rounded.Time, 2, ZoneOffsetNs(z.Zone, z.Ns), z.Zone, Disambiguation.Compatible, OffsetOption.Prefer, false);
            }

            return ZonedValue(epoch, z.Zone, z.Calendar);
        });
        Method(r, proto, "equals", 1, (t, a, nt) =>
        {
            JsZonedDateTime z = This<JsZonedDateTime>(t, "Temporal.ZonedDateTime.prototype.equals");
            var (n, zone, cal) = ToZoned(A(a, 0), default);
            return JsValue.FromBoolean(z.Ns == n && ZoneEquals(z.Zone, zone) && z.Calendar == cal);
        });
        Method(r, proto, "toString", 0, (t, a, nt) =>
        {
            JsZonedDateTime z = This<JsZonedDateTime>(t, "Temporal.ZonedDateTime.prototype.toString");
            JsObject? o = GetOptionsObject(A(a, 0));
            ShowCalendar show = GetShowCalendar(o);
            int digits = GetFractionalDigits(o);
            string? offsetOpt = GetStringOption(o, "offset", ["auto", "never"], "auto");
            RoundingMode mode = GetRoundingMode(o, RoundingMode.Trunc);
            TUnit? smallest = GetUnitOption(o, "smallestUnit");
            string zoneName = GetStringOption(o, "timeZoneName", ["auto", "never", "critical"], "auto")!;
            ValidateUnit(smallest, "time");
            if (smallest == TUnit.Hour) throw Errors.Range("smallestUnit must be minute or smaller");
            var (precision, unit, increment) = SecondsPrecision(smallest, digits);
            Int128 rounded = RoundInstant(z.Ns, (Int128)UnitNs[(int)unit] * increment, mode);
            if (!IsValidEpochNs(rounded)) throw Errors.Range("The rounded instant is outside the range of valid instants");
            return Ops.Str(ZonedToString(rounded, z.Zone, z.Calendar, precision, show, offsetOpt != "never", zoneName));
        });
        Method(r, proto, "toJSON", 0, (t, a, nt) =>
        {
            JsZonedDateTime z = This<JsZonedDateTime>(t, "Temporal.ZonedDateTime.prototype.toJSON");
            return Ops.Str(ZonedToString(z.Ns, z.Zone, z.Calendar, -1, ShowCalendar.Auto, true, "auto"));
        });
        Method(r, proto, "toLocaleString", 0, (t, a, nt) => LocaleFormat(This<JsZonedDateTime>(t, "Temporal.ZonedDateTime.prototype.toLocaleString"), A(a, 0), A(a, 1)));
        Method(r, proto, "valueOf", 0, (t, a, nt) => throw Errors.Type("Do not use Temporal.ZonedDateTime.prototype.valueOf; use Temporal.ZonedDateTime.compare to compare zoned date-times"));
        Method(r, proto, "startOfDay", 0, (t, a, nt) =>
        {
            JsZonedDateTime z = This<JsZonedDateTime>(t, "Temporal.ZonedDateTime.prototype.startOfDay");
            return ZonedValue(StartOfDay(z.Zone, ZLocal(z).Date), z.Zone, z.Calendar);
        });
        Method(r, proto, "getTimeZoneTransition", 1, (t, a, nt) =>
        {
            JsZonedDateTime z = This<JsZonedDateTime>(t, "Temporal.ZonedDateTime.prototype.getTimeZoneTransition");
            if (A(a, 0).IsUndefined) throw Errors.Type("getTimeZoneTransition() requires a direction");
            JsObject o;
            if (A(a, 0).IsString)
            {
                o = new JsObject((JsObject?)null);
                o.CreateDataPropertyOrThrow("direction", a[0]);
            }
            else o = GetOptionsObject(a[0])!;
            string? dir = GetStringOption(o, "direction", ["next", "previous"], null) ?? throw Errors.Range("Missing required option direction");
            Int128? tr = dir == "next" ? NextTransition(z.Zone, z.Ns) : PreviousTransition(z.Zone, z.Ns);
            return tr is null ? JsValue.Null : ZonedValue(tr.Value, z.Zone, z.Calendar);
        });
        Method(r, proto, "toInstant", 0, (t, a, nt) => InstantValue(This<JsZonedDateTime>(t, "Temporal.ZonedDateTime.prototype.toInstant").Ns));
        Method(r, proto, "toPlainDate", 0, (t, a, nt) => { JsZonedDateTime z = This<JsZonedDateTime>(t, "Temporal.ZonedDateTime.prototype.toPlainDate"); return DateValue(ZLocal(z).Date, z.Calendar); });
        Method(r, proto, "toPlainTime", 0, (t, a, nt) => TimeValue(ZLocal(This<JsZonedDateTime>(t, "Temporal.ZonedDateTime.prototype.toPlainTime")).Time));
        Method(r, proto, "toPlainDateTime", 0, (t, a, nt) => { JsZonedDateTime z = This<JsZonedDateTime>(t, "Temporal.ZonedDateTime.prototype.toPlainDateTime"); return DateTimeValue(ZLocal(z), z.Calendar); });
    }
}
