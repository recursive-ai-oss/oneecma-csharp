using System.Numerics;
using RecursiveAI.OneEcma.Intl.Calendars;

namespace RecursiveAI.OneEcma;

/// <summary>An ISO 8601 calendar date (the proposal's ISO Date Record). Not validated; see <see cref="Temporal.IsValidIsoDate"/>.</summary>
internal readonly record struct IsoDate(int Year, int Month, int Day);

/// <summary>A wall-clock time (the proposal's Time Record).</summary>
internal readonly record struct IsoTime(int Hour, int Minute, int Second, int Millisecond, int Microsecond, int Nanosecond)
{
    internal static IsoTime Midnight => default;
    internal static readonly IsoTime Noon = new(12, 0, 0, 0, 0, 0);

    /// <summary>Nanoseconds since midnight.</summary>
    internal long DayNanoseconds => ((((Hour * 60L) + Minute) * 60 + Second) * 1000 + Millisecond) * 1_000_000L + Microsecond * 1000L + Nanosecond;
}

/// <summary>A date and a wall-clock time (ISO Date-Time Record).</summary>
internal readonly record struct IsoDateTime(IsoDate Date, IsoTime Time);

/// <summary>A Temporal.Duration's ten fields. All are integral numbers (possibly beyond 2^53 for the sub-second units).</summary>
internal readonly record struct Dur(double Years, double Months, double Weeks, double Days, double Hours, double Minutes, double Seconds, double Milliseconds, double Microseconds, double Nanoseconds)
{
    internal static Dur Zero => default;

    internal double this[int i] => i switch
    {
        0 => Years, 1 => Months, 2 => Weeks, 3 => Days, 4 => Hours, 5 => Minutes, 6 => Seconds, 7 => Milliseconds, 8 => Microseconds, _ => Nanoseconds,
    };

    internal static Dur FromArray(double[] f) => new(f[0], f[1], f[2], f[3], f[4], f[5], f[6], f[7], f[8], f[9]);

    internal double[] ToArray() => [Years, Months, Weeks, Days, Hours, Minutes, Seconds, Milliseconds, Microseconds, Nanoseconds];
}

/// <summary>Temporal units in descending order; the value is the index used by the unit tables.</summary>
internal enum TUnit { Year, Month, Week, Day, Hour, Minute, Second, Millisecond, Microsecond, Nanosecond, Auto }

internal enum RoundingMode { Ceil, Floor, Expand, Trunc, HalfCeil, HalfFloor, HalfExpand, HalfTrunc, HalfEven }

/// <summary>A duration split into a calendar part and an exact time part (the proposal's Internal Duration Record).</summary>
internal readonly record struct InternalDuration(double Years, double Months, double Weeks, double Days, Int128 Time);

/// <summary>Pure arithmetic of the proposal: ISO dates and times, exact time durations, rounding.</summary>
internal static partial class Temporal
{
    internal const long NsPerDay = 86_400_000_000_000L;
    internal static readonly Int128 NsMaxInstant = (Int128)8_640_000_000_000_000_000L * 1000;       // 8.64e21
    internal static readonly Int128 NsMinInstant = -NsMaxInstant;
    internal static readonly Int128 MaxTimeDuration = ((Int128)1 << 53) * 1_000_000_000 - 1;

    internal static readonly long[] UnitNs = [0, 0, 0, NsPerDay, 3_600_000_000_000L, 60_000_000_000L, 1_000_000_000L, 1_000_000L, 1000L, 1L];

    internal static readonly string[] UnitNames = ["year", "month", "week", "day", "hour", "minute", "second", "millisecond", "microsecond", "nanosecond"];

    internal static bool IsCalendarUnit(TUnit u) => u <= TUnit.Week; // year, month, week

    internal static bool IsDateUnit(TUnit u) => u <= TUnit.Day;

    internal static TUnit Larger(TUnit a, TUnit b) => a < b ? a : b;

    // ---- ISO calendar ----------------------------------------------------------------------------------

    internal static bool IsLeap(int y) => (y % 4 == 0) && (y % 100 != 0 || y % 400 == 0);

    internal static int DaysInMonth(int y, int m) => GregorianFamily.IsoMonthDays(IsLeap(y), m);

    internal static bool IsValidIsoDate(int y, int m, int d) => m is >= 1 and <= 12 && d >= 1 && d <= DaysInMonth(y, m);

    internal static long EpochDays(IsoDate d) => Iso.DaysFromCivil(d.Year, d.Month, d.Day);

    internal static IsoDate FromEpochDays(long days)
    {
        (long y, int m, int d) = Iso.CivilFromDays(days);
        return new IsoDate((int)y, m, d);
    }

    internal static IsoDate AddDays(IsoDate d, long days) => FromEpochDays(EpochDays(d) + days);

    internal static int CompareDate(IsoDate a, IsoDate b) =>
        a.Year != b.Year ? a.Year.CompareTo(b.Year) : a.Month != b.Month ? a.Month.CompareTo(b.Month) : a.Day.CompareTo(b.Day);

    internal static int DayOfWeek(IsoDate d) => (int)Floor.Mod(EpochDays(d) + 3, 7) + 1;

    internal static int DayOfYear(IsoDate d) => (int)(EpochDays(d) - Iso.DaysFromCivil(d.Year, 1, 1)) + 1;

    /// <summary>ISODateWithinLimits: -271821-04-19 through +275760-09-13.</summary>
    internal static bool DateWithinLimits(IsoDate d) => DateTimeWithinLimits(new IsoDateTime(d, IsoTime.Noon));

    /// <summary>ISODateTimeWithinLimits.</summary>
    internal static bool DateTimeWithinLimits(IsoDateTime dt)
    {
        long days = EpochDays(dt.Date);
        if (Math.Abs(days) > 100_000_001) return false;
        Int128 ns = LocalEpochNs(dt);
        return ns > NsMinInstant - NsPerDay && ns < NsMaxInstant + NsPerDay;
    }

    internal static bool YearMonthWithinLimits(int year, int month) =>
        !(year < -271821 || year > 275760 || (year == -271821 && month < 4) || (year == 275760 && month > 9));

    /// <summary>GetUTCEpochNanoseconds: the wall-clock fields read as if they were UTC.</summary>
    internal static Int128 LocalEpochNs(IsoDateTime dt) => (Int128)EpochDays(dt.Date) * NsPerDay + dt.Time.DayNanoseconds;

    /// <summary>Splits epoch nanoseconds into the local date-time at a fixed offset (the proposal's GetISOPartsFromEpoch).</summary>
    internal static IsoDateTime DateTimeFromNs(Int128 ns)
    {
        Int128 days = Floor128(ns, NsPerDay);
        long rem = (long)(ns - days * NsPerDay);
        IsoDate d = FromEpochDays((long)days);
        return new IsoDateTime(d, TimeFromDayNs(rem));
    }

    internal static IsoTime TimeFromDayNs(long ns)
    {
        long ms = ns / 1_000_000; long sub = ns % 1_000_000;
        long s = ms / 1000; ms %= 1000;
        return new IsoTime((int)(s / 3600), (int)(s / 60 % 60), (int)(s % 60), (int)ms, (int)(sub / 1000), (int)(sub % 1000));
    }

    internal static Int128 Floor128(Int128 a, long b)
    {
        Int128 q = a / b;
        return (a % b != 0 && a < 0) ? q - 1 : q;
    }

    internal static bool IsValidTime(int h, int mi, int s, int ms, int us, int ns) =>
        h is >= 0 and <= 23 && mi is >= 0 and <= 59 && s is >= 0 and <= 59 && ms is >= 0 and <= 999 && us is >= 0 and <= 999 && ns is >= 0 and <= 999;

    internal static int CompareTime(IsoTime a, IsoTime b) => a.DayNanoseconds.CompareTo(b.DayNanoseconds);

    internal static int CompareDateTime(IsoDateTime a, IsoDateTime b)
    {
        int c = CompareDate(a.Date, b.Date);
        return c != 0 ? c : CompareTime(a.Time, b.Time);
    }

    /// <summary>BalanceTime: carries an out-of-range exact nanosecond count into days and a valid time.</summary>
    internal static (long Days, IsoTime Time) BalanceTime(Int128 totalNs)
    {
        Int128 days = Floor128(totalNs, NsPerDay);
        return ((long)days, TimeFromDayNs((long)(totalNs - days * NsPerDay)));
    }

    // ---- exact time durations -------------------------------------------------------------------------

    internal static Int128 ToInt128(double d) => (Int128)d;

    internal static Int128 TimeNs(double h, double mi, double s, double ms, double us, double ns) =>
        ToInt128(h) * UnitNs[4] + ToInt128(mi) * UnitNs[5] + ToInt128(s) * UnitNs[6] + ToInt128(ms) * UnitNs[7] + ToInt128(us) * UnitNs[8] + ToInt128(ns);

    internal static Int128 TimeNs(Dur d) => TimeNs(d.Hours, d.Minutes, d.Seconds, d.Milliseconds, d.Microseconds, d.Nanoseconds);

    internal static int Sign(Int128 v) => v < 0 ? -1 : v > 0 ? 1 : 0;

    internal static int DurationSign(Dur d)
    {
        for (int i = 0; i < 10; i++)
        {
            if (d[i] < 0) return -1;
            if (d[i] > 0) return 1;
        }

        return 0;
    }

    internal static int InternalSign(InternalDuration d)
    {
        int s = DurationSign(new Dur(d.Years, d.Months, d.Weeks, d.Days, 0, 0, 0, 0, 0, 0));
        return s != 0 ? s : Sign(d.Time);
    }

    /// <summary>IsValidDuration (7.5.? ): consistent signs, finite, calendar fields below 2^32, time below 2^53 seconds.</summary>
    internal static bool IsValidDuration(Dur d)
    {
        int sign = 0;
        for (int i = 0; i < 10; i++)
        {
            double v = d[i];
            if (!double.IsFinite(v)) return false;
            int s = v < 0 ? -1 : v > 0 ? 1 : 0;
            if (s != 0)
            {
                if (sign != 0 && s != sign) return false;
                sign = s;
            }
        }

        // Time fields beyond this cannot be inside the 2^53-second limit; checking first keeps the exact sum from overflowing.
        for (int i = 3; i < 10; i++)
            if (Math.Abs(d[i]) > 1e26) return false;
        const double Limit = 4294967296.0;
        if (Math.Abs(d.Years) >= Limit || Math.Abs(d.Months) >= Limit || Math.Abs(d.Weeks) >= Limit) return false;
        Int128 total = ToInt128(d.Days) * NsPerDay + TimeNs(d);
        return Int128.Abs(total) <= MaxTimeDuration;
    }

    internal static InternalDuration ToInternal(Dur d) =>
        new(d.Years, d.Months, d.Weeks, d.Days, TimeNs(d.Hours, d.Minutes, d.Seconds, d.Milliseconds, d.Microseconds, d.Nanoseconds));

    internal static InternalDuration ToInternalWithDaysAsTime(Dur d) =>
        new(d.Years, d.Months, d.Weeks, 0, ToInt128(d.Days) * NsPerDay + TimeNs(d));

    /// <summary>TemporalDurationFromInternal: balances the exact time part up to <paramref name="largest"/> (never past days).</summary>
    internal static Dur FromInternal(InternalDuration d, TUnit largest)
    {
        int sign = Sign(d.Time);
        Int128 ns = Int128.Abs(d.Time);
        Int128 us = 0, ms = 0, s = 0, mi = 0, h = 0, days = 0;
        switch (largest)
        {
            case TUnit.Year or TUnit.Month or TUnit.Week or TUnit.Day:
                us = ns / 1000; ns %= 1000;
                ms = us / 1000; us %= 1000;
                s = ms / 1000; ms %= 1000;
                mi = s / 60; s %= 60;
                h = mi / 60; mi %= 60;
                days = h / 24; h %= 24;
                break;
            case TUnit.Hour:
                us = ns / 1000; ns %= 1000; ms = us / 1000; us %= 1000; s = ms / 1000; ms %= 1000; mi = s / 60; s %= 60; h = mi / 60; mi %= 60;
                break;
            case TUnit.Minute:
                us = ns / 1000; ns %= 1000; ms = us / 1000; us %= 1000; s = ms / 1000; ms %= 1000; mi = s / 60; s %= 60;
                break;
            case TUnit.Second:
                us = ns / 1000; ns %= 1000; ms = us / 1000; us %= 1000; s = ms / 1000; ms %= 1000;
                break;
            case TUnit.Millisecond:
                us = ns / 1000; ns %= 1000; ms = us / 1000; us %= 1000;
                break;
            case TUnit.Microsecond:
                us = ns / 1000; ns %= 1000;
                break;
        }

        var result = new Dur(d.Years, d.Months, d.Weeks, d.Days + sign * (double)days, NoNegZero(sign * (double)h), NoNegZero(sign * (double)mi), NoNegZero(sign * (double)s),
            NoNegZero(sign * (double)ms), NoNegZero(sign * (double)us), NoNegZero(sign * (double)ns));
        // TemporalDurationFromInternal ends in CreateTemporalDuration, which rejects a duration past the 2^53-second limit.
        if (!IsValidDuration(result)) throw Errors.Range("Duration out of range: the result is too large");
        return result;
    }

    /// <summary>Duration fields are mathematical integers, so a computed -0 must read back as +0.</summary>
    internal static double NoNegZero(double v) => v + 0.0;

    // ---- rounding --------------------------------------------------------------------------------------

    /// <summary>RoundNumberToIncrement for exact integers: x rounded to a multiple of <paramref name="increment"/>.</summary>
    internal static Int128 RoundToIncrement(Int128 x, Int128 increment, RoundingMode mode)
    {
        Int128 q = x / increment, r = x % increment; // truncated toward zero
        if (r == 0) return x;
        bool neg = x < 0;
        Int128 lower = neg ? (q - 1) * increment : q * increment;      // toward -inf
        Int128 upper = neg ? q * increment : (q + 1) * increment;      // toward +inf
        Int128 away = neg ? lower : upper, toward = neg ? upper : lower;
        Int128 twice = Int128.Abs(r) * 2;
        Int128 cmp = twice - increment; // <0 below half, 0 half, >0 above half (of the magnitude)
        switch (mode)
        {
            case RoundingMode.Ceil: return upper;
            case RoundingMode.Floor: return lower;
            case RoundingMode.Expand: return away;
            case RoundingMode.Trunc: return toward;
        }

        if (cmp < 0) return toward;
        if (cmp > 0) return away;
        return mode switch
        {
            RoundingMode.HalfCeil => upper,
            RoundingMode.HalfFloor => lower,
            RoundingMode.HalfExpand => away,
            RoundingMode.HalfTrunc => toward,
            _ => (Int128.Abs(q) % 2 == 0) ? toward : away, // HalfEven: choose the even multiple
        };
    }

    /// <summary>
    /// RoundNumberToIncrementAsIfPositive for exact times: "down" always means toward the beginning of time, so floor and trunc agree
    /// and ceil and expand agree, whatever the sign of the epoch offset.
    /// </summary>
    internal static Int128 RoundInstant(Int128 x, Int128 increment, RoundingMode mode)
    {
        Int128 q = x / increment;
        if (x % increment < 0) q--;
        Int128 lower = q * increment, upper = lower + increment;
        Int128 rem = x - lower;
        if (rem == 0) return x;
        int cmp = (rem * 2).CompareTo(increment);
        bool up = mode switch
        {
            RoundingMode.Ceil or RoundingMode.Expand => true,
            RoundingMode.Floor or RoundingMode.Trunc => false,
            RoundingMode.HalfCeil or RoundingMode.HalfExpand => cmp >= 0,
            RoundingMode.HalfFloor or RoundingMode.HalfTrunc => cmp > 0,
            _ => cmp > 0 || (cmp == 0 && !(q % 2 == 0)),
        };
        return up ? upper : lower;
    }

    /// <summary>Rounding of a mathematical value x / divisor to an integer multiple of increment, for the unsigned-quotient helper.</summary>
    internal static RoundingMode Negate(RoundingMode m) => m switch
    {
        RoundingMode.Ceil => RoundingMode.Floor,
        RoundingMode.Floor => RoundingMode.Ceil,
        RoundingMode.HalfCeil => RoundingMode.HalfFloor,
        RoundingMode.HalfFloor => RoundingMode.HalfCeil,
        _ => m,
    };

    /// <summary>RoundTimeDurationToIncrement: increment is in nanoseconds.</summary>
    internal static Int128 RoundTimeToIncrement(Int128 value, Int128 incrementNs, RoundingMode mode)
    {
        Int128 r = RoundToIncrement(value, incrementNs, mode);
        if (Int128.Abs(r) > MaxTimeDuration) throw Errors.Range("Duration out of range: the rounded time is too large");
        return r;
    }

    /// <summary>RoundTime: rounds a wall-clock time and returns days carried.</summary>
    internal static (long Days, IsoTime Time) RoundTime(IsoTime t, int increment, TUnit unit, RoundingMode mode)
    {
        Int128 r = RoundToIncrement(t.DayNanoseconds, (Int128)UnitNs[(int)unit] * increment, mode);
        return BalanceTime(r);
    }

    /// <summary>The ratio a / b as the nearest double (ties to even), computed exactly so no intermediate rounding shows.</summary>
    internal static double Ratio(Int128 a, Int128 b) => Ratio((BigInteger)a, (BigInteger)b);

    internal static double Ratio(BigInteger a, BigInteger b)
    {
        if (a.IsZero) return 0;
        bool negative = (a.Sign < 0) != (b.Sign < 0);
        BigInteger n = BigInteger.Abs(a), d = BigInteger.Abs(b);
        // Scale so the integer quotient has 65 to 67 significant bits, then keep a sticky bit for the remainder.
        long shift = 66 - ((long)n.GetBitLength() - (long)d.GetBitLength());
        BigInteger q = shift >= 0 ? BigInteger.DivRem(n << (int)shift, d, out BigInteger rem) : BigInteger.DivRem(n, d << (int)-shift, out rem);
        q = (q << 1) | (rem.IsZero ? BigInteger.Zero : BigInteger.One);
        int extra = (int)q.GetBitLength() - 53;
        BigInteger mant = q >> extra;
        BigInteger rest = q - (mant << extra);
        BigInteger half = BigInteger.One << (extra - 1);
        int cmp = rest.CompareTo(half);
        if (cmp > 0 || (cmp == 0 && !mant.IsEven)) mant += 1;
        double result = Math.ScaleB((double)mant, extra - (int)shift - 1);
        return negative ? -result : result;
    }
}
