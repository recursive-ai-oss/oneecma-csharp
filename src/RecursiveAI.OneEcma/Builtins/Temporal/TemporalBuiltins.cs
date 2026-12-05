using RecursiveAI.OneEcma.Intl.Calendars;
using System.Numerics;

namespace RecursiveAI.OneEcma;

internal static partial class Temporal
{
    // ---- registration helpers --------------------------------------------------------------------------

    internal static T This<T>(JsValue t, string member) where T : JsObject =>
        t.Ref as T ?? throw Errors.Type($"Method {member} called on incompatible receiver {Show(t)}");

    internal static JsObject MakeClass(Realm r, JsObject ns, string name, int length, NativeFn ctor)
    {
        JsObject proto = r.NewObject();
        r.Intrinsics["%Temporal." + name + ".prototype%"] = proto;
        var f = new NativeFunction(r, name, length, ctor, true);
        f.DefineDirect("prototype", JsValue.FromObject(proto), PropFlags.None);
        proto.DefineDirect("constructor", JsValue.FromObject(f), PropFlags.Hidden);
        ns.DefineDirect(name, JsValue.FromObject(f), PropFlags.Hidden);
        r.Intrinsics["%Temporal." + name + "%"] = f;
        proto.DefineDirect(new PropertyKey(WellKnown.ToStringTag), Ops.Str("Temporal." + name), PropFlags.Configurable);
        return f;
    }

    internal static void RequireNew(JsObject? nt, string name)
    {
        if (nt is null) throw Errors.Type($"Constructor Temporal.{name} requires 'new'");
    }

    internal static void Getter<T>(Realm r, JsObject proto, string cls, string name, Func<T, JsValue> fn) where T : JsObject =>
        r.Getter(proto, name, name, (t, a, nt) => fn(This<T>(t, $"get Temporal.{cls}.prototype.{name}")));

    internal static void Method(Realm r, JsObject target, string name, int length, NativeFn fn) => r.Method(target, name, length, fn);

    private static JsValue A(ReadOnlySpan<JsValue> a, int i) => i < a.Length ? a[i] : default;

    internal static JsValue Obj(JsObject o) => JsValue.FromObject(o);

    internal static void Setup(Realm r)
    {
        JsObject ns = r.NewObject();
        r.Global.DefineDirect("Temporal", Obj(ns), PropFlags.Hidden);
        ns.DefineDirect(new PropertyKey(WellKnown.ToStringTag), Ops.Str("Temporal"), PropFlags.Configurable);
        SetupDuration(r, ns);
        SetupInstant(r, ns);
        SetupPlainTime(r, ns);
        SetupPlainDate(r, ns);
        SetupPlainDateTime(r, ns);
        SetupPlainYearMonth(r, ns);
        SetupPlainMonthDay(r, ns);
        SetupZonedDateTime(r, ns);
        SetupNow(r, ns);
    }

    /// <summary>Date.prototype.toTemporalInstant (the proposal's section on Date). It belongs to the Date area, which owns the prototype.</summary>
    internal static void SetupDateExtras(Realm r)
    {
        r.Method(r.Intrinsics["%Date.prototype%"], "toTemporalInstant", 0, (t, a, nt) =>
        {
            JsDate d = t.Ref as JsDate ?? throw Errors.Type($"Method Date.prototype.toTemporalInstant called on incompatible receiver {Show(t)}");
            if (double.IsNaN(d.Tv)) throw Errors.Range("Invalid time value");
            return Obj(NewInstant((Int128)d.Tv * 1_000_000));
        });
    }

    /// <summary>ToSecondsStringPrecisionRecord: (precision, unit, increment); precision -1 is auto and -2 is minute.</summary>
    internal static (int Precision, TUnit Unit, int Increment) SecondsPrecision(TUnit? smallest, int digits)
    {
        switch (smallest)
        {
            case TUnit.Minute: return (-2, TUnit.Minute, 1);
            case TUnit.Second: return (0, TUnit.Second, 1);
            case TUnit.Millisecond: return (3, TUnit.Millisecond, 1);
            case TUnit.Microsecond: return (6, TUnit.Microsecond, 1);
            case TUnit.Nanosecond: return (9, TUnit.Nanosecond, 1);
        }

        if (digits == -1) return (-1, TUnit.Nanosecond, 1);
        if (digits == 0) return (0, TUnit.Second, 1);
        if (digits <= 3) return (digits, TUnit.Millisecond, (int)Math.Pow(10, 3 - digits));
        if (digits <= 6) return (digits, TUnit.Microsecond, (int)Math.Pow(10, 6 - digits));
        return (digits, TUnit.Nanosecond, (int)Math.Pow(10, 9 - digits));
    }

    /// <summary>GetTemporalFractionalSecondDigitsOption: -1 for auto.</summary>
    internal static int GetFractionalDigits(JsObject? o)
    {
        if (o is null) return -1;
        JsValue v = o.Get("fractionalSecondDigits");
        if (v.IsUndefined) return -1;
        if (!v.IsNumber)
        {
            if (Ops.ToStr(v) != "auto") throw Errors.Range($"Invalid fractionalSecondDigits: {Show(v)} (expected \"auto\" or a number from 0 to 9)");
            return -1;
        }

        double n = v.Num;
        if (double.IsNaN(n) || double.IsInfinity(n)) throw Errors.Range($"Invalid fractionalSecondDigits: {Show(v)}");
        double d = Math.Floor(n);
        if (d < 0 || d > 9) throw Errors.Range($"Invalid fractionalSecondDigits: {Show(v)} (expected 0 to 9)");
        return (int)d;
    }

    // ---- Duration --------------------------------------------------------------------------------------

    private static JsValue DurationValue(Dur d) => Obj(NewDuration(d));

    private static JsValue Num(double d) => JsValue.FromNumber(d);

    private static void SetupDuration(Realm r, JsObject ns)
    {
        JsObject ctor = MakeClass(r, ns, "Duration", 0, (t, a, nt) =>
        {
            RequireNew(nt, "Duration");
            string[] names = ["years", "months", "weeks", "days", "hours", "minutes", "seconds", "milliseconds", "microseconds", "nanoseconds"];
            var f = new double[10];
            for (int i = 0; i < 10; i++)
                if (!A(a, i).IsUndefined) f[i] = ToIntegerIfIntegral(a[i], names[i]);
            return Obj(NewDuration(Dur.FromArray(f), nt));
        });
        JsObject proto = r.Intrinsics["%Temporal.Duration.prototype%"];
        Method(r, ctor, "from", 1, (t, a, nt) => A(a, 0).Ref is JsDuration d ? DurationValue(d.Value) : DurationValue(ToDuration(A(a, 0))));
        Method(r, ctor, "compare", 2, (t, a, nt) =>
        {
            Dur one = ToDuration(A(a, 0)), two = ToDuration(A(a, 1));
            JsObject? o = GetOptionsObject(A(a, 2));
            var (zoned, plain) = GetRelativeTo(o);
            if (one == two) return Num(0);
            bool calendarUnits = one.Years != 0 || one.Months != 0 || one.Weeks != 0 || two.Years != 0 || two.Months != 0 || two.Weeks != 0;
            if (zoned is not null && (calendarUnits || one.Days != 0 || two.Days != 0))
            {
                Int128 e1 = AddZonedDateTime(zoned.Ns, zoned.Zone, zoned.Calendar, ToInternal(one), Overflow.Constrain);
                Int128 e2 = AddZonedDateTime(zoned.Ns, zoned.Zone, zoned.Calendar, ToInternal(two), Overflow.Constrain);
                return Num(e1.CompareTo(e2));
            }

            double days1, days2;
            if (calendarUnits)
            {
                if (plain is null) throw Errors.Range("A relativeTo option is required to compare durations with years, months or weeks");
                days1 = DateDurationDays(one, plain);
                days2 = DateDurationDays(two, plain);
            }
            else { days1 = one.Days; days2 = two.Days; }

            Int128 t1 = Add24HourDays(TimeNs(one), days1), t2 = Add24HourDays(TimeNs(two), days2);
            return Num(t1.CompareTo(t2));
        });

        string[] fieldNames = ["years", "months", "weeks", "days", "hours", "minutes", "seconds", "milliseconds", "microseconds", "nanoseconds"];
        for (int i = 0; i < 10; i++)
        {
            int idx = i;
            Getter<JsDuration>(r, proto, "Duration", fieldNames[i], d => Num(d.Value[idx]));
        }

        Getter<JsDuration>(r, proto, "Duration", "sign", d => Num(DurationSign(d.Value)));
        Getter<JsDuration>(r, proto, "Duration", "blank", d => JsValue.FromBoolean(DurationSign(d.Value) == 0));
        Method(r, proto, "with", 1, (t, a, nt) =>
        {
            JsDuration d = This<JsDuration>(t, "Temporal.Duration.prototype.with");
            JsObject o = A(a, 0).Ref as JsObject ?? throw Errors.Type($"Invalid duration-like: {Show(A(a, 0))}");
            var cur = d.Value.ToArray();
            string[] order = ["days", "hours", "microseconds", "milliseconds", "minutes", "months", "nanoseconds", "seconds", "weeks", "years"];
            int[] map = [3, 4, 8, 7, 5, 1, 9, 6, 2, 0];
            bool any = false;
            for (int i = 0; i < 10; i++)
            {
                JsValue v = o.Get(order[i]);
                if (v.IsUndefined) continue;
                any = true;
                cur[map[i]] = ToIntegerIfIntegral(v, order[i]);
            }

            if (!any) throw Errors.Type("The duration-like object must have at least one duration property");
            return DurationValue(Dur.FromArray(cur));
        });
        Method(r, proto, "negated", 0, (t, a, nt) => DurationValue(Negate(This<JsDuration>(t, "Temporal.Duration.prototype.negated").Value)));
        Method(r, proto, "abs", 0, (t, a, nt) =>
        {
            Dur d = This<JsDuration>(t, "Temporal.Duration.prototype.abs").Value;
            return DurationValue(DurationSign(d) < 0 ? Negate(d) : d);
        });
        foreach (bool subtract in new[] { false, true })
        {
            Method(r, proto, subtract ? "subtract" : "add", 1, (t, a, nt) =>
            {
                Dur d = This<JsDuration>(t, subtract ? "Temporal.Duration.prototype.subtract" : "Temporal.Duration.prototype.add").Value;
                Dur other = ToDuration(A(a, 0));
                if (subtract) other = Negate(other);
                TUnit largest = Larger(DefaultLargestUnit(d), DefaultLargestUnit(other));
                if (IsCalendarUnit(largest)) throw Errors.Range("Cannot add durations with years, months or weeks without a relativeTo reference point");
                Int128 sum = ToInternalWithDaysAsTime(d).Time + ToInternalWithDaysAsTime(other).Time;
                return DurationValue(FromInternal(new InternalDuration(0, 0, 0, 0, sum), largest));
            });
        }

        Method(r, proto, "round", 1, (t, a, nt) =>
        {
            Dur d = This<JsDuration>(t, "Temporal.Duration.prototype.round").Value;
            JsObject o = RoundToObject(A(a, 0));
            TUnit? largestOpt = GetUnitOption(o, "largestUnit");
            var (zoned, plain) = GetRelativeTo(o);
            double increment = GetRoundingIncrement(o);
            RoundingMode mode = GetRoundingMode(o, RoundingMode.HalfExpand);
            TUnit? smallestOpt = GetUnitOption(o, "smallestUnit");
            ValidateUnit(largestOpt, "datetime", allowAuto: true);
            ValidateUnit(smallestOpt, "datetime");
            bool smallestPresent = smallestOpt is not null, largestPresent = largestOpt is not null;
            TUnit smallest = smallestOpt ?? TUnit.Nanosecond;
            TUnit existing = DefaultLargestUnit(d);
            TUnit defaultLargest = Larger(existing, smallest);
            TUnit largest = largestOpt is null or TUnit.Auto ? defaultLargest : largestOpt.Value;
            if (!smallestPresent && !largestPresent) throw Errors.Range("round() requires at least one of smallestUnit or largestUnit");
            if (Larger(largest, smallest) != largest) throw Errors.Range($"largestUnit \"{UnitNames[(int)largest]}\" must be larger than smallestUnit \"{UnitNames[(int)smallest]}\"");
            double max = MaximumIncrement(smallest);
            if (max != 0) ValidateIncrement(increment, max, false);
            if (increment > 1 && largest != smallest && IsDateUnit(smallest)) throw Errors.Range("roundingIncrement must be 1 when rounding to a date unit below the largest unit");
            if (zoned is not null)
            {
                InternalDuration idur = ToInternal(d);
                Int128 target = AddZonedDateTime(zoned.Ns, zoned.Zone, zoned.Calendar, idur, Overflow.Constrain);
                idur = DifferenceZonedDateTimeWithRounding(zoned.Ns, target, zoned.Zone, zoned.Calendar, largest, increment, smallest, mode);
                return DurationValue(FromInternal(idur, IsDateUnit(largest) ? TUnit.Hour : largest));
            }

            if (plain is not null)
            {
                InternalDuration idur = ToInternalWithDaysAsTime(d);
                var (days, time) = BalanceTime(idur.Time);
                IsoDate targetDate = DateAdd(plain.Calendar, plain.Date, idur.Years, idur.Months, idur.Weeks, days, Overflow.Constrain);
                var start = new IsoDateTime(plain.Date, IsoTime.Midnight);
                var end = new IsoDateTime(targetDate, time);
                idur = DifferencePlainDateTimeWithRounding(start, end, plain.Calendar, largest, increment, smallest, mode);
                return DurationValue(FromInternal(idur, largest));
            }

            if (IsCalendarUnit(existing) || IsCalendarUnit(largest)) throw Errors.Range("A relativeTo option is required to round durations with years, months or weeks");
            Int128 total = ToInternalWithDaysAsTime(d).Time;
            Int128 rounded = RoundTimeToIncrement(total, (Int128)UnitNs[(int)smallest] * (Int128)increment, mode);
            return DurationValue(FromInternal(new InternalDuration(0, 0, 0, 0, rounded), largest));
        });
        Method(r, proto, "total", 1, (t, a, nt) =>
        {
            Dur d = This<JsDuration>(t, "Temporal.Duration.prototype.total").Value;
            if (A(a, 0).IsUndefined) throw Errors.Type("total() requires an options object or a unit string");
            JsObject o;
            if (A(a, 0).IsString)
            {
                o = new JsObject((JsObject?)null);
                o.CreateDataPropertyOrThrow("unit", a[0]);
            }
            else o = GetOptionsObject(a[0])!;
            var (zoned, plain) = GetRelativeTo(o);
            TUnit unit = GetUnitOption(o, "unit", required: true)!.Value;
            ValidateUnit(unit, "datetime");
            if (zoned is not null)
            {
                Int128 target = AddZonedDateTime(zoned.Ns, zoned.Zone, zoned.Calendar, ToInternal(d), Overflow.Constrain);
                return Num(DifferenceZonedDateTimeWithTotal(zoned.Ns, target, zoned.Zone, zoned.Calendar, unit));
            }

            if (plain is not null)
            {
                InternalDuration idur = ToInternalWithDaysAsTime(d);
                var (days, time) = BalanceTime(idur.Time);
                IsoDate targetDate = DateAdd(plain.Calendar, plain.Date, idur.Years, idur.Months, idur.Weeks, days, Overflow.Constrain);
                return Num(DifferencePlainDateTimeWithTotal(new IsoDateTime(plain.Date, IsoTime.Midnight), new IsoDateTime(targetDate, time), plain.Calendar, unit));
            }

            TUnit largest = DefaultLargestUnit(d);
            if (IsCalendarUnit(largest) || IsCalendarUnit(unit)) throw Errors.Range("A relativeTo option is required to total durations with years, months or weeks");
            return Num(TotalNs(ToInternalWithDaysAsTime(d).Time, unit));
        });
        Method(r, proto, "toString", 0, (t, a, nt) =>
        {
            Dur d = This<JsDuration>(t, "Temporal.Duration.prototype.toString").Value;
            JsObject? o = GetOptionsObject(A(a, 0));
            int digits = GetFractionalDigits(o);
            RoundingMode mode = GetRoundingMode(o, RoundingMode.Trunc);
            TUnit? smallest = GetUnitOption(o, "smallestUnit");
            ValidateUnit(smallest, "time");
            if (smallest is TUnit.Hour or TUnit.Minute) throw Errors.Range("smallestUnit must be second or smaller");
            var (precision, unit, increment) = SecondsPrecision(smallest, digits);
            if (unit == TUnit.Nanosecond && increment == 1) return Ops.Str(DurationToString(d, precision));
            TUnit largest = DefaultLargestUnit(d);
            InternalDuration idur = ToInternal(d);
            Int128 rounded = RoundTimeToIncrement(idur.Time, (Int128)UnitNs[(int)unit] * increment, mode);
            Dur result = FromInternal(new InternalDuration(idur.Years, idur.Months, idur.Weeks, idur.Days, rounded), Larger(largest, TUnit.Second));
            return Ops.Str(DurationToString(result, precision));
        });
        Method(r, proto, "toJSON", 0, (t, a, nt) => Ops.Str(DurationToString(This<JsDuration>(t, "Temporal.Duration.prototype.toJSON").Value, -1)));
        Method(r, proto, "toLocaleString", 0, (t, a, nt) => DurationLocaleString(This<JsDuration>(t, "Temporal.Duration.prototype.toLocaleString").Value, A(a, 0), A(a, 1)));
        Method(r, proto, "valueOf", 0, (t, a, nt) => throw Errors.Type("Do not use Temporal.Duration.prototype.valueOf; use Temporal.Duration.compare to compare durations"));
    }

    private static JsValue DurationLocaleString(Dur d, JsValue locales, JsValue options)
    {
        // Intl.DurationFormat formats the duration when the Intl object offers it.
        Realm r = Ops.CurrentRealm;
        JsValue intl = r.Global.Get("Intl");
        if (intl.Ref is JsObject io && io.Get("DurationFormat").Ref is JsObject df)
        {
            JsObject fmt = Ops.Construct(df, [locales, options]);
            JsObject rec = r.NewObject();
            string[] names = ["years", "months", "weeks", "days", "hours", "minutes", "seconds", "milliseconds", "microseconds", "nanoseconds"];
            for (int i = 0; i < 10; i++) rec.CreateDataPropertyOrThrow(names[i], Num(d[i]));
            return Ops.Invoke(Obj(fmt), "format", [Obj(rec)]);
        }

        return Ops.Str(DurationToString(d, -1));
    }

    /// <summary>Add24HourDaysToTimeDuration: the sum, or a RangeError past the maximum time duration.</summary>
    internal static Int128 Add24HourDays(Int128 time, double days)
    {
        Int128 result = time + ToInt128(days) * NsPerDay;
        if (Int128.Abs(result) > MaxTimeDuration) throw Errors.Range("Duration out of range: the days and time add up to more than 2^53 seconds");
        return result;
    }

    internal static double DateDurationDays(Dur d, JsPlainDate relativeTo)
    {
        if (d.Years == 0 && d.Months == 0 && d.Weeks == 0) return d.Days;
        IsoDate later = DateAdd(relativeTo.Calendar, relativeTo.Date, d.Years, d.Months, d.Weeks, 0, Overflow.Constrain);
        return d.Days + EpochDays(later) - EpochDays(relativeTo.Date);
    }

    // ---- Instant ---------------------------------------------------------------------------------------

    private static JsValue InstantValue(Int128 ns) => Obj(NewInstant(ns));

    private static void SetupInstant(Realm r, JsObject ns)
    {
        JsObject ctor = MakeClass(r, ns, "Instant", 1, (t, a, nt) =>
        {
            RequireNew(nt, "Instant");
            return Obj(NewInstant(ToEpochNs(A(a, 0)), nt));
        });
        JsObject proto = r.Intrinsics["%Temporal.Instant.prototype%"];
        Method(r, ctor, "from", 1, (t, a, nt) => A(a, 0).Ref is JsInstant i ? InstantValue(i.Ns) : InstantValue(ToInstantNs(A(a, 0))));
        Method(r, ctor, "fromEpochMilliseconds", 1, (t, a, nt) =>
        {
            double ms = Ops.ToNumber(A(a, 0));
            if (double.IsNaN(ms) || double.IsInfinity(ms) || Math.Truncate(ms) != ms) throw Errors.Range($"Invalid epoch milliseconds: {Show(A(a, 0))} (must be an integer)");
            if (Math.Abs(ms) > 8.64e15) throw Errors.Range("Invalid epoch milliseconds: outside the range of valid instants");
            return InstantValue((Int128)ms * 1_000_000);
        });
        Method(r, ctor, "fromEpochNanoseconds", 1, (t, a, nt) => InstantValue(ToEpochNs(A(a, 0))));
        Method(r, ctor, "compare", 2, (t, a, nt) =>
        {
            Int128 one = ToInstantNs(A(a, 0)), two = ToInstantNs(A(a, 1));
            return Num(one.CompareTo(two));
        });
        Getter<JsInstant>(r, proto, "Instant", "epochMilliseconds", i => Num((double)Floor128(i.Ns, 1_000_000)));
        Getter<JsInstant>(r, proto, "Instant", "epochNanoseconds", i => BigIntValue(i.Ns));
        foreach (bool subtract in new[] { false, true })
        {
            Method(r, proto, subtract ? "subtract" : "add", 1, (t, a, nt) =>
            {
                JsInstant i = This<JsInstant>(t, subtract ? "Temporal.Instant.prototype.subtract" : "Temporal.Instant.prototype.add");
                Dur d = ToDuration(A(a, 0));
                if (d.Years != 0 || d.Months != 0 || d.Weeks != 0 || d.Days != 0) throw Errors.Range("Instant arithmetic cannot use years, months, weeks or days");
                Int128 time = TimeNs(d);
                return InstantValue(AddInstant(i.Ns, subtract ? -time : time));
            });
        }

        foreach (bool since in new[] { false, true })
        {
            Method(r, proto, since ? "since" : "until", 1, (t, a, nt) =>
            {
                JsInstant i = This<JsInstant>(t, since ? "Temporal.Instant.prototype.since" : "Temporal.Instant.prototype.until");
                Int128 other = ToInstantNs(A(a, 0));
                JsObject? o = GetOptionsObject(A(a, 1));
                DiffSettings s = GetDifferenceSettings(since, o, "time", [], TUnit.Nanosecond, TUnit.Second);
                InternalDuration diff = DifferenceInstant(i.Ns, other, s.Increment, s.Smallest, s.Mode);
                Dur result = FromInternal(diff, s.Largest);
                return DurationValue(since ? Negate(result) : result);
            });
        }

        Method(r, proto, "round", 1, (t, a, nt) =>
        {
            JsInstant i = This<JsInstant>(t, "Temporal.Instant.prototype.round");
            JsObject o = RoundToObject(A(a, 0));
            double increment = GetRoundingIncrement(o);
            RoundingMode mode = GetRoundingMode(o, RoundingMode.HalfExpand);
            TUnit? smallest = GetUnitOption(o, "smallestUnit", required: true);
            ValidateUnit(smallest, "time");
            double max = NsPerDay / (double)UnitNs[(int)smallest!.Value];
            ValidateIncrement(increment, max, true);
            Int128 rounded = RoundInstant(i.Ns, (Int128)UnitNs[(int)smallest.Value] * (Int128)increment, mode);
            return InstantValue(rounded);
        });
        Method(r, proto, "equals", 1, (t, a, nt) => JsValue.FromBoolean(This<JsInstant>(t, "Temporal.Instant.prototype.equals").Ns == ToInstantNs(A(a, 0))));
        Method(r, proto, "toString", 0, (t, a, nt) =>
        {
            JsInstant i = This<JsInstant>(t, "Temporal.Instant.prototype.toString");
            JsObject? o = GetOptionsObject(A(a, 0));
            int digits = GetFractionalDigits(o);
            RoundingMode mode = GetRoundingMode(o, RoundingMode.Trunc);
            TUnit? smallest = GetUnitOption(o, "smallestUnit");
            JsValue tzv = o?.Get("timeZone") ?? default;
            ValidateUnit(smallest, "time");
            if (smallest == TUnit.Hour) throw Errors.Range("smallestUnit must be minute or smaller");
            string? zone = tzv.IsUndefined ? null : ToTimeZoneIdentifier(tzv);
            var (precision, unit, increment) = SecondsPrecision(smallest, digits);
            Int128 rounded = RoundInstant(i.Ns, (Int128)UnitNs[(int)unit] * increment, mode);
            if (!IsValidEpochNs(rounded)) throw Errors.Range("The rounded instant is outside the range of valid instants");
            return Ops.Str(InstantToString(rounded, zone, precision));
        });
        Method(r, proto, "toJSON", 0, (t, a, nt) => Ops.Str(InstantToString(This<JsInstant>(t, "Temporal.Instant.prototype.toJSON").Ns, null, -1)));
        Method(r, proto, "toLocaleString", 0, (t, a, nt) => LocaleFormat(This<JsInstant>(t, "Temporal.Instant.prototype.toLocaleString"), A(a, 0), A(a, 1)));
        Method(r, proto, "valueOf", 0, (t, a, nt) => throw Errors.Type("Do not use Temporal.Instant.prototype.valueOf; use Temporal.Instant.compare to compare instants"));
        Method(r, proto, "toZonedDateTimeISO", 1, (t, a, nt) =>
        {
            JsInstant i = This<JsInstant>(t, "Temporal.Instant.prototype.toZonedDateTimeISO");
            return Obj(NewZoned(i.Ns, ToTimeZoneIdentifier(A(a, 0)), "iso8601"));
        });
    }

    // ---- Now -------------------------------------------------------------------------------------------

    internal static Int128 SystemNs()
    {
        double ms = Host.CurrentTimeMs();
        return (Int128)Math.Floor(ms) * 1_000_000;
    }

    private static string SystemZone()
    {
        string id = Host.TimeZoneId;
        return NormalizeZoneId(id) ?? "UTC";
    }

    private static string NowZone(JsValue tz) => tz.IsUndefined ? SystemZone() : ToTimeZoneIdentifier(tz);

    private static void SetupNow(Realm r, JsObject ns)
    {
        JsObject now = r.NewObject();
        ns.DefineDirect("Now", Obj(now), PropFlags.Hidden);
        now.DefineDirect(new PropertyKey(WellKnown.ToStringTag), Ops.Str("Temporal.Now"), PropFlags.Configurable);
        Method(r, now, "timeZoneId", 0, (t, a, nt) => Ops.Str(SystemZone()));
        Method(r, now, "instant", 0, (t, a, nt) => InstantValue(SystemNs()));
        Method(r, now, "plainDateTimeISO", 0, (t, a, nt) =>
        {
            string zone = NowZone(A(a, 0));
            return Obj(NewPlainDateTime(ZoneDateTime(zone, SystemNs()), "iso8601"));
        });
        Method(r, now, "zonedDateTimeISO", 0, (t, a, nt) =>
        {
            string zone = NowZone(A(a, 0));
            return Obj(NewZoned(SystemNs(), zone, "iso8601"));
        });
        Method(r, now, "plainDateISO", 0, (t, a, nt) =>
        {
            string zone = NowZone(A(a, 0));
            return Obj(NewPlainDate(ZoneDateTime(zone, SystemNs()).Date, "iso8601"));
        });
        Method(r, now, "plainTimeISO", 0, (t, a, nt) =>
        {
            string zone = NowZone(A(a, 0));
            return Obj(NewPlainTime(ZoneDateTime(zone, SystemNs()).Time));
        });
    }
}
