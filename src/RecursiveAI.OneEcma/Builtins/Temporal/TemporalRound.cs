using RecursiveAI.OneEcma.Intl.Calendars;
namespace RecursiveAI.OneEcma;

/// <summary>Duration rounding and differences relative to a starting point (the proposal's RoundRelativeDuration family).</summary>
internal static partial class Temporal
{
    private readonly record struct NudgeResult(InternalDuration Duration, Int128 NudgedEpochNs, bool DidExpand);

    internal static InternalDuration WithDate(InternalDuration d, double? years = null, double? months = null, double? weeks = null, double? days = null) =>
        new(years ?? d.Years, months ?? d.Months, weeks ?? d.Weeks, days ?? d.Days, d.Time);

    private static InternalDuration DateOnly(double y, double mo, double w, double d) => new(y, mo, w, d, 0);

    private static void CheckDateDuration(double y, double mo, double w, double d)
    {
        // CreateDateDurationRecord: valid sign mix and bounds.
        if (!IsValidDuration(new Dur(y, mo, w, d, 0, 0, 0, 0, 0, 0))) throw Errors.Range("Duration out of range during rounding");
    }

    private static Int128 EpochNsAt(string? zone, string calendar, IsoDate date, IsoTime time)
    {
        var dt = new IsoDateTime(date, time);
        return zone is null ? LocalEpochNs(dt) : GetEpochNsFor(zone, dt, Disambiguation.Compatible);
    }

    private static (double R1, double R2, Int128 StartNs, Int128 EndNs, InternalDuration StartDur, InternalDuration EndDur) ComputeNudgeWindow(
        int sign, InternalDuration dur, Int128 originNs, IsoDateTime dt, string? zone, string calendar, double increment, TUnit unit, bool additionalShift)
    {
        double r1, r2;
        InternalDuration startDur, endDur;
        double Trunc(double v) => (double)RoundToIncrement((Int128)v, (Int128)increment, RoundingMode.Trunc);
        if (unit == TUnit.Year)
        {
            double years = Trunc(dur.Years);
            r1 = additionalShift ? years + increment * sign : years;
            r2 = r1 + increment * sign;
            CheckDateDuration(r1, 0, 0, 0); CheckDateDuration(r2, 0, 0, 0);
            startDur = DateOnly(r1, 0, 0, 0); endDur = DateOnly(r2, 0, 0, 0);
        }
        else if (unit == TUnit.Month)
        {
            double months = Trunc(dur.Months);
            r1 = additionalShift ? months + increment * sign : months;
            r2 = r1 + increment * sign;
            CheckDateDuration(dur.Years, r1, 0, 0); CheckDateDuration(dur.Years, r2, 0, 0);
            startDur = DateOnly(dur.Years, r1, 0, 0); endDur = DateOnly(dur.Years, r2, 0, 0);
            // AdjustDateDurationRecord keeps years, replaces months, and clears weeks and days.
        }
        else if (unit == TUnit.Week)
        {
            IsoDate weeksStart = DateAdd(calendar, dt.Date, dur.Years, dur.Months, 0, 0, Overflow.Constrain);
            IsoDate weeksEnd = AddDays(weeksStart, (long)dur.Days);
            var until = DateUntil(calendar, weeksStart, weeksEnd, TUnit.Week);
            double weeks = Trunc(dur.Weeks + until.Weeks);
            r1 = weeks;
            r2 = weeks + increment * sign;
            CheckDateDuration(dur.Years, dur.Months, r1, 0); CheckDateDuration(dur.Years, dur.Months, r2, 0);
            startDur = DateOnly(dur.Years, dur.Months, r1, 0); endDur = DateOnly(dur.Years, dur.Months, r2, 0);
        }
        else
        {
            double days = Trunc(dur.Days);
            r1 = days;
            r2 = days + increment * sign;
            CheckDateDuration(dur.Years, dur.Months, dur.Weeks, r1); CheckDateDuration(dur.Years, dur.Months, dur.Weeks, r2);
            startDur = DateOnly(dur.Years, dur.Months, dur.Weeks, r1); endDur = DateOnly(dur.Years, dur.Months, dur.Weeks, r2);
        }

        Int128 startNs;
        // The window starts at the origin only when nothing is added to it; with years or months already in the duration the start is later.
        if (startDur.Years == 0 && startDur.Months == 0 && startDur.Weeks == 0 && startDur.Days == 0) startNs = originNs;
        else
        {
            IsoDate start = DateAdd(calendar, dt.Date, startDur.Years, startDur.Months, startDur.Weeks, startDur.Days, Overflow.Constrain);
            startNs = EpochNsAt(zone, calendar, start, dt.Time);
        }

        IsoDate end = DateAdd(calendar, dt.Date, endDur.Years, endDur.Months, endDur.Weeks, endDur.Days, Overflow.Constrain);
        Int128 endNs = EpochNsAt(zone, calendar, end, dt.Time);
        return (r1, r2, startNs, endNs, startDur, endDur);
    }

    private static (NudgeResult Result, double Total) NudgeToCalendarUnit(int sign, InternalDuration dur, Int128 originNs, Int128 destNs, IsoDateTime dt,
        string? zone, string calendar, double increment, TUnit unit, RoundingMode mode)
    {
        bool didExpand = false;
        var w = ComputeNudgeWindow(sign, dur, originNs, dt, zone, calendar, increment, unit, false);
        bool inside = sign == 1 ? w.StartNs <= destNs && destNs <= w.EndNs : w.EndNs <= destNs && destNs <= w.StartNs;
        if (!inside)
        {
            w = ComputeNudgeWindow(sign, dur, originNs, dt, zone, calendar, increment, unit, true);
            didExpand = true;
        }

        Int128 span = w.EndNs - w.StartNs;
        if (span == 0) throw Errors.Range("Cannot round: the calendar unit has zero length at this point");
        double progress = Ratio(destNs - w.StartNs, span);
        // The total is r1 + progress * increment * sign, taken as one exact fraction so it rounds only once.
        double total = Ratio((System.Numerics.BigInteger)w.R1 * span + (System.Numerics.BigInteger)(increment * sign) * (destNs - w.StartNs), span);
        // Round progress (0..1) within the window: decide between r1 and r2 by comparing destNs's position.
        Int128 distFromStart = destNs - w.StartNs;
        bool isNegativeRoundingMode = false;
        _ = isNegativeRoundingMode;
        // The unsigned rounding of the fraction progress/1 chooses start (0) or end (1).
        bool roundUp;
        double frac = Math.Abs(progress);
        Int128 absStart = Int128.Abs(distFromStart), absSpan = Int128.Abs(span);
        Int128 doubled = absStart * 2;
        int cmpHalf = doubled.CompareTo(absSpan);
        bool exactStart = absStart == 0;
        bool exactEnd = absStart == absSpan;
        _ = frac;
        if (exactStart) roundUp = false;
        else if (exactEnd) roundUp = true;
        else
        {
            // Mode applied to a quantity whose sign is the direction of travel.
            RoundingMode m = mode;
            bool negative = sign < 0;
            roundUp = m switch
            {
                RoundingMode.Ceil => !negative,
                RoundingMode.Floor => negative,
                RoundingMode.Expand => true,
                RoundingMode.Trunc => false,
                RoundingMode.HalfCeil => cmpHalf > 0 || (cmpHalf == 0 && !negative),
                RoundingMode.HalfFloor => cmpHalf > 0 || (cmpHalf == 0 && negative),
                RoundingMode.HalfExpand => cmpHalf >= 0,
                RoundingMode.HalfTrunc => cmpHalf > 0,
                _ => cmpHalf > 0 || (cmpHalf == 0 && Int128.Abs((Int128)w.R1 / (Int128)increment) % 2 != 0),
            };
        }

        if (roundUp) return (new NudgeResult(w.EndDur, w.EndNs, true || didExpand), total);
        return (new NudgeResult(w.StartDur, w.StartNs, didExpand), total);
    }

    private static NudgeResult NudgeToZonedTime(int sign, InternalDuration dur, IsoDateTime dt, string zone, string calendar, double increment, TUnit unit, RoundingMode mode)
    {
        IsoDate start = DateAdd(calendar, dt.Date, dur.Years, dur.Months, dur.Weeks, dur.Days, Overflow.Constrain);
        IsoDate endDate = AddDays(start, sign);
        Int128 startNs = GetEpochNsFor(zone, new IsoDateTime(start, dt.Time), Disambiguation.Compatible);
        Int128 endNs = GetEpochNsFor(zone, new IsoDateTime(endDate, dt.Time), Disambiguation.Compatible);
        Int128 daySpan = endNs - startNs;
        Int128 unitLen = (Int128)UnitNs[(int)unit] * (Int128)increment;
        Int128 rounded = RoundTimeToIncrement(dur.Time, unitLen, mode);
        Int128 beyond = rounded - daySpan;
        bool didRoundBeyond;
        int dayDelta;
        Int128 nudged;
        if (Sign(beyond) != -sign)
        {
            didRoundBeyond = true; dayDelta = sign;
            rounded = RoundTimeToIncrement(beyond, unitLen, mode);
            nudged = endNs + rounded;
        }
        else
        {
            didRoundBeyond = false; dayDelta = 0;
            nudged = startNs + rounded;
        }

        return new NudgeResult(new InternalDuration(dur.Years, dur.Months, dur.Weeks, dur.Days + dayDelta, rounded), nudged, didRoundBeyond);
    }

    private static NudgeResult NudgeToDayOrTime(InternalDuration dur, Int128 destNs, TUnit largest, double increment, TUnit smallest, RoundingMode mode)
    {
        Int128 timeDuration = dur.Time + ToInt128(dur.Days) * NsPerDay;
        Int128 unitLen = UnitNs[(int)smallest];
        Int128 rounded = RoundTimeToIncrement(timeDuration, unitLen * (Int128)increment, mode);
        Int128 diff = rounded - timeDuration;
        Int128 wholeDays = timeDuration / NsPerDay, roundedWhole = rounded / NsPerDay;
        Int128 dayDelta = roundedWhole - wholeDays;
        bool didExpand = Sign(dayDelta) == Sign(timeDuration);
        Int128 nudged = destNs + diff;
        double days = 0;
        Int128 remainder = rounded;
        if (IsDateUnit(largest))
        {
            days = (double)roundedWhole;
            remainder = rounded - roundedWhole * NsPerDay;
        }

        return new NudgeResult(new InternalDuration(dur.Years, dur.Months, dur.Weeks, days, remainder), nudged, didExpand);
    }

    private static InternalDuration Bubble(int sign, InternalDuration dur, Int128 nudgedNs, IsoDateTime dt, string? zone, string calendar, TUnit largest, TUnit smallest)
    {
        if (smallest == largest) return dur;
        int unitIndex = (int)smallest - 1;
        bool done = false;
        while (unitIndex >= (int)largest && !done)
        {
            var unit = (TUnit)unitIndex;
            if (unit != TUnit.Week || largest == TUnit.Week)
            {
                InternalDuration end;
                if (unit == TUnit.Year) end = DateOnly(dur.Years + sign, 0, 0, 0);
                else if (unit == TUnit.Month) end = DateOnly(dur.Years, dur.Months + sign, 0, 0);
                else end = DateOnly(dur.Years, dur.Months, dur.Weeks + sign, 0);
                CheckDateDuration(end.Years, end.Months, end.Weeks, end.Days);
                IsoDate endDate = DateAdd(calendar, dt.Date, end.Years, end.Months, end.Weeks, end.Days, Overflow.Constrain);
                Int128 endNs = EpochNsAt(zone, calendar, endDate, dt.Time);
                Int128 beyond = nudgedNs - endNs;
                if (Sign(beyond) != -sign) dur = end;
                else done = true;
            }

            unitIndex--;
        }

        return dur;
    }

    /// <summary>RoundRelativeDuration.</summary>
    internal static InternalDuration RoundRelative(InternalDuration dur, Int128 originNs, Int128 destNs, IsoDateTime dt, string? zone, string calendar,
        TUnit largest, double increment, TUnit smallest, RoundingMode mode)
    {
        bool irregular = IsCalendarUnit(smallest) || (zone is not null && smallest == TUnit.Day);
        int sign = InternalSign(dur) < 0 ? -1 : 1;
        NudgeResult nudge;
        if (irregular) nudge = NudgeToCalendarUnit(sign, dur, originNs, destNs, dt, zone, calendar, increment, smallest, mode).Result;
        else if (zone is not null) nudge = NudgeToZonedTime(sign, dur, dt, zone, calendar, increment, smallest, mode);
        else nudge = NudgeToDayOrTime(dur, destNs, largest, increment, smallest, mode);
        dur = nudge.Duration;
        if (nudge.DidExpand && smallest != TUnit.Week)
        {
            TUnit start = Larger(smallest, TUnit.Day);
            dur = Bubble(sign, dur, nudge.NudgedEpochNs, dt, zone, calendar, largest, start);
        }

        return dur;
    }

    /// <summary>TotalRelativeDuration.</summary>
    internal static double TotalRelative(InternalDuration dur, Int128 originNs, Int128 destNs, IsoDateTime dt, string? zone, string calendar, TUnit unit)
    {
        if (IsCalendarUnit(unit) || (zone is not null && unit == TUnit.Day))
        {
            int sign = InternalSign(dur) < 0 ? -1 : 1;
            return NudgeToCalendarUnit(sign, dur, originNs, destNs, dt, zone, calendar, 1, unit, RoundingMode.Trunc).Total;
        }

        Int128 time = dur.Time + ToInt128(dur.Days) * NsPerDay;
        return TotalNs(time, unit);
    }

    /// <summary>TotalTimeDuration: the exact quotient as the nearest double.</summary>
    internal static double TotalNs(Int128 ns, TUnit unit) => Ratio(ns, UnitNs[(int)unit]);

    // ---- differences -----------------------------------------------------------------------------------

    internal static InternalDuration DifferenceIsoDateTime(IsoDateTime a, IsoDateTime b, string calendar, TUnit largest)
    {
        Int128 timeDuration = (Int128)b.Time.DayNanoseconds - a.Time.DayNanoseconds;
        int timeSign = Sign(timeDuration);
        int dateSign = CompareDate(a.Date, b.Date);
        IsoDate adjusted = b.Date;
        if (timeSign == dateSign)
        {
            adjusted = AddDays(adjusted, timeSign);
            timeDuration -= (Int128)timeSign * NsPerDay;
        }

        TUnit dateLargest = Larger(largest, TUnit.Day);
        var dd = DateUntil(calendar, a.Date, adjusted, dateLargest);
        double days = dd.Days;
        if (largest != dateLargest)
        {
            timeDuration += ToInt128(days) * NsPerDay;
            days = 0;
        }

        return new InternalDuration(dd.Years, dd.Months, dd.Weeks, days, timeDuration);
    }

    internal static InternalDuration DifferencePlainDateTimeWithRounding(IsoDateTime a, IsoDateTime b, string calendar, TUnit largest, double increment, TUnit smallest, RoundingMode mode)
    {
        if (CompareDateTime(a, b) == 0) return default;
        if (!DateTimeWithinLimits(a) || !DateTimeWithinLimits(b)) throw Errors.Range("Date-time out of range");
        InternalDuration diff = DifferenceIsoDateTime(a, b, calendar, largest);
        if (smallest == TUnit.Nanosecond && increment == 1) return diff;
        return RoundRelative(diff, LocalEpochNs(a), LocalEpochNs(b), a, null, calendar, largest, increment, smallest, mode);
    }

    internal static double DifferencePlainDateTimeWithTotal(IsoDateTime a, IsoDateTime b, string calendar, TUnit unit)
    {
        if (CompareDateTime(a, b) == 0) return 0;
        if (!DateTimeWithinLimits(a) || !DateTimeWithinLimits(b)) throw Errors.Range("Date-time out of range");
        InternalDuration diff = DifferenceIsoDateTime(a, b, calendar, unit);
        if (unit == TUnit.Nanosecond) return (double)diff.Time;
        return TotalRelative(diff, LocalEpochNs(a), LocalEpochNs(b), a, null, calendar, unit);
    }

    internal static InternalDuration DifferenceInstant(Int128 ns1, Int128 ns2, double increment, TUnit smallest, RoundingMode mode)
    {
        Int128 diff = ns2 - ns1;
        Int128 rounded = RoundTimeToIncrement(diff, (Int128)UnitNs[(int)smallest] * (Int128)increment, mode);
        return new InternalDuration(0, 0, 0, 0, rounded);
    }

    internal static InternalDuration DifferenceZonedDateTime(Int128 ns1, Int128 ns2, string zone, string calendar, TUnit largest)
    {
        if (ns1 == ns2) return default;
        IsoDateTime start = ZoneDateTime(zone, ns1), end = ZoneDateTime(zone, ns2);
        if (CompareDate(start.Date, end.Date) == 0) return new InternalDuration(0, 0, 0, 0, ns2 - ns1);
        int sign = ns2 - ns1 < 0 ? 1 : -1;
        int maxCorrection = sign == -1 ? 2 : 1;
        int correction = 0;
        Int128 timeDuration = (Int128)end.Time.DayNanoseconds - start.Time.DayNanoseconds;
        if (Sign(timeDuration) == sign) correction++;
        bool success = false;
        IsoDateTime intermediate = default;
        while (correction <= maxCorrection && !success)
        {
            IsoDate d = AddDays(end.Date, correction * sign);
            intermediate = new IsoDateTime(d, start.Time);
            Int128 intermediateNs = GetEpochNsFor(zone, intermediate, Disambiguation.Compatible);
            timeDuration = ns2 - intermediateNs;
            if (sign != Sign(timeDuration)) success = true;
            correction++;
        }

        TUnit dateLargest = Larger(largest, TUnit.Day);
        var dd = DateUntil(calendar, start.Date, intermediate.Date, dateLargest);
        return new InternalDuration(dd.Years, dd.Months, dd.Weeks, dd.Days, timeDuration);
    }

    internal static InternalDuration DifferenceZonedDateTimeWithRounding(Int128 ns1, Int128 ns2, string zone, string calendar, TUnit largest, double increment, TUnit smallest, RoundingMode mode)
    {
        if (!IsDateUnit(largest)) return DifferenceInstant(ns1, ns2, increment, smallest, mode);
        InternalDuration diff = DifferenceZonedDateTime(ns1, ns2, zone, calendar, largest);
        if (smallest == TUnit.Nanosecond && increment == 1) return diff;
        return RoundRelative(diff, ns1, ns2, ZoneDateTime(zone, ns1), zone, calendar, largest, increment, smallest, mode);
    }

    internal static double DifferenceZonedDateTimeWithTotal(Int128 ns1, Int128 ns2, string zone, string calendar, TUnit unit)
    {
        if (!IsDateUnit(unit)) return TotalNs(ns2 - ns1, unit);
        InternalDuration diff = DifferenceZonedDateTime(ns1, ns2, zone, calendar, unit);
        return TotalRelative(diff, ns1, ns2, ZoneDateTime(zone, ns1), zone, calendar, unit);
    }

    // ---- addition --------------------------------------------------------------------------------------

    internal static Int128 AddInstant(Int128 ns, Int128 timeDuration)
    {
        Int128 r = ns + timeDuration;
        if (!IsValidEpochNs(r)) throw Errors.Range("The resulting instant is outside the range of valid instants");
        return r;
    }

    internal static Int128 AddZonedDateTime(Int128 ns, string zone, string calendar, InternalDuration d, Overflow overflow)
    {
        if (d.Years == 0 && d.Months == 0 && d.Weeks == 0 && d.Days == 0) return AddInstant(ns, d.Time);
        IsoDateTime dt = ZoneDateTime(zone, ns);
        IsoDate added = DateAdd(calendar, dt.Date, d.Years, d.Months, d.Weeks, d.Days, overflow);
        var intermediate = new IsoDateTime(added, dt.Time);
        if (!DateTimeWithinLimits(intermediate)) throw Errors.Range("Date-time out of range");
        Int128 mid = GetEpochNsFor(zone, intermediate, Disambiguation.Compatible);
        return AddInstant(mid, d.Time);
    }

    internal static TUnit DefaultLargestUnit(Dur d)
    {
        for (int i = 0; i < 10; i++)
            if (d[i] != 0) return (TUnit)i;
        return TUnit.Nanosecond;
    }

    internal static Dur Negate(Dur d) => new(-d.Years + 0.0, -d.Months + 0.0, -d.Weeks + 0.0, -d.Days + 0.0, -d.Hours + 0.0, -d.Minutes + 0.0, -d.Seconds + 0.0, -d.Milliseconds + 0.0, -d.Microseconds + 0.0, -d.Nanoseconds + 0.0);
}
