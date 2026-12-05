using System.Numerics;

namespace RecursiveAI.OneEcma;

internal enum Overflow { Constrain, Reject }

internal enum Disambiguation { Compatible, Earlier, Later, Reject }

internal enum OffsetOption { Prefer, Use, Ignore, Reject }

internal enum ShowCalendar { Auto, Always, Never, Critical }

/// <summary>Option reading and value conversion shared by all Temporal types (the proposal's "Abstract Operations", section 13).</summary>
internal static partial class Temporal
{
    internal static JsValue Undef => default;

    internal static string Show(JsValue v) => Ops.DisplayValue(v);

    // ---- numbers ---------------------------------------------------------------------------------------

    /// <summary>ToIntegerWithTruncation: ToNumber, then truncate; NaN-free infinities throw RangeError.</summary>
    internal static double ToIntegerWithTruncation(JsValue v, string what)
    {
        double n = Ops.ToNumber(v);
        if (double.IsNaN(n) || double.IsInfinity(n)) throw Errors.Range($"Invalid value for {what}: {Show(v)} (must be a finite number)");
        double t = Math.Truncate(n);
        return t == 0 ? 0 : t;
    }

    /// <summary>ToIntegerIfIntegral: the value must be a whole number.</summary>
    internal static double ToIntegerIfIntegral(JsValue v, string what)
    {
        double n = Ops.ToNumber(v);
        if (double.IsNaN(n) || double.IsInfinity(n) || Math.Truncate(n) != n) throw Errors.Range($"Invalid value for {what}: {Show(v)} (must be an integer)");
        return n == 0 ? 0 : n;
    }

    internal static double ToPositiveInteger(JsValue v, string what)
    {
        double n = ToIntegerWithTruncation(v, what);
        if (n <= 0) throw Errors.Range($"Invalid value for {what}: {Show(v)} (must be a positive integer)");
        return n;
    }

    /// <summary>ToIntegerWithTruncation for a field that must fit an int (years, months, days of ISO dates).</summary>
    internal static int ToIsoInt(JsValue v, string what)
    {
        double n = ToIntegerWithTruncation(v, what);
        if (n < -1e9 || n > 1e9) return n < 0 ? int.MinValue : int.MaxValue;
        return (int)n;
    }

    // ---- options objects -------------------------------------------------------------------------------

    /// <summary>GetOptionsObject: undefined gives no options; other non-objects are a TypeError.</summary>
    internal static JsObject? GetOptionsObject(JsValue v)
    {
        if (v.IsUndefined) return null;
        if (v.Ref is JsObject o) return o;
        throw Errors.Type($"Options must be an object or undefined, got {Show(v)}");
    }

    /// <summary>GetOption for string options: reads <paramref name="name"/> and checks it against the allowed values.</summary>
    internal static string? GetStringOption(JsObject? options, string name, string[] allowed, string? fallback)
    {
        if (options is null) return fallback;
        JsValue v = options.Get(name);
        if (v.IsUndefined) return fallback;
        string s = Ops.ToStr(v);
        if (allowed.Length > 0 && Array.IndexOf(allowed, s) < 0)
            throw Errors.Range($"Invalid value for option {name}: \"{s}\" (expected {string.Join(", ", allowed.Select(a => "\"" + a + "\""))})");
        return s;
    }

    internal static Overflow GetOverflow(JsObject? options) =>
        GetStringOption(options, "overflow", ["constrain", "reject"], "constrain") == "reject" ? Overflow.Reject : Overflow.Constrain;

    internal static Disambiguation GetDisambiguation(JsObject? options) => GetStringOption(options, "disambiguation", ["compatible", "earlier", "later", "reject"], "compatible") switch
    {
        "earlier" => Disambiguation.Earlier, "later" => Disambiguation.Later, "reject" => Disambiguation.Reject, _ => Disambiguation.Compatible,
    };

    internal static OffsetOption GetOffsetOption(JsObject? options, OffsetOption fallback)
    {
        string def = fallback switch { OffsetOption.Use => "use", OffsetOption.Ignore => "ignore", OffsetOption.Reject => "reject", _ => "prefer" };
        return GetStringOption(options, "offset", ["prefer", "use", "ignore", "reject"], def) switch
        {
            "use" => OffsetOption.Use, "ignore" => OffsetOption.Ignore, "reject" => OffsetOption.Reject, _ => OffsetOption.Prefer,
        };
    }

    internal static ShowCalendar GetShowCalendar(JsObject? options) => GetStringOption(options, "calendarName", ["auto", "always", "never", "critical"], "auto") switch
    {
        "always" => ShowCalendar.Always, "never" => ShowCalendar.Never, "critical" => ShowCalendar.Critical, _ => ShowCalendar.Auto,
    };

    internal static RoundingMode GetRoundingMode(JsObject? options, RoundingMode fallback)
    {
        string[] names = ["ceil", "floor", "expand", "trunc", "halfCeil", "halfFloor", "halfExpand", "halfTrunc", "halfEven"];
        string? s = GetStringOption(options, "roundingMode", names, null);
        return s is null ? fallback : (RoundingMode)Array.IndexOf(names, s);
    }

    internal static double GetRoundingIncrement(JsObject? options)
    {
        if (options is null) return 1;
        JsValue v = options.Get("roundingIncrement");
        if (v.IsUndefined) return 1;
        double n = ToIntegerWithTruncation(v, "roundingIncrement");
        if (n < 1 || n > 1e9) throw Errors.Range($"Invalid value for roundingIncrement: {Show(v)} (must be between 1 and 1000000000)");
        return n;
    }

    /// <summary>ValidateTemporalRoundingIncrement.</summary>
    internal static void ValidateIncrement(double increment, double dividend, bool inclusive)
    {
        double maximum = inclusive ? dividend : dividend - 1;
        if (increment > maximum || dividend % increment != 0)
            throw Errors.Range($"Invalid roundingIncrement {increment}: it must evenly divide {dividend}" + (inclusive ? "" : " and be smaller than it"));
    }

    internal static double MaximumIncrement(TUnit u) => u switch
    {
        TUnit.Hour => 24, TUnit.Minute or TUnit.Second => 60, TUnit.Millisecond or TUnit.Microsecond or TUnit.Nanosecond => 1000, _ => 0,
    };

    private static readonly string[] AllUnitWords =
    [
        "year", "years", "month", "months", "week", "weeks", "day", "days", "hour", "hours", "minute", "minutes", "second", "seconds",
        "millisecond", "milliseconds", "microsecond", "microseconds", "nanosecond", "nanoseconds", "auto",
    ];

    /// <summary>GetTemporalUnitValuedOption: returns the unit, <see cref="TUnit.Auto"/>, or null for unset.</summary>
    internal static TUnit? GetUnitOption(JsObject? options, string key, bool required = false)
    {
        string? s = options is null ? null : GetStringOption(options, key, AllUnitWords, null);
        if (s is null)
        {
            if (required) throw Errors.Range($"Missing required option {key}");
            return null;
        }

        if (s == "auto") return TUnit.Auto;
        int i = Array.IndexOf(AllUnitWords, s);
        return (TUnit)(i / 2);
    }

    /// <summary>ValidateTemporalUnitValue.</summary>
    internal static void ValidateUnit(TUnit? u, string group, bool allowAuto = false, TUnit? extra = null)
    {
        if (u is null) return;
        if (u == TUnit.Auto)
        {
            if (allowAuto) return;
            throw Errors.Range("Invalid unit \"auto\" for this option");
        }

        if (extra is { } e && e == u) return;
        bool isDate = u <= TUnit.Day;
        if (isDate && group is "date" or "datetime") return;
        if (!isDate && group is "time" or "datetime") return;
        throw Errors.Range($"Invalid unit \"{UnitNames[(int)u.Value]}\": expected a {(group == "datetime" ? "date or time" : group)} unit");
    }

    internal sealed class DiffSettings
    {
        internal TUnit Smallest, Largest;
        internal RoundingMode Mode;
        internal double Increment;
    }

    /// <summary>GetDifferenceSettings: options are read in alphabetical order and validated.</summary>
    internal static DiffSettings GetDifferenceSettings(bool since, JsObject? options, string group, TUnit[] disallowed, TUnit fallbackSmallest, TUnit smallestLargestDefault)
    {
        TUnit? largest = GetUnitOption(options, "largestUnit");
        double increment = GetRoundingIncrement(options);
        RoundingMode mode = GetRoundingMode(options, RoundingMode.Trunc);
        TUnit? smallest = GetUnitOption(options, "smallestUnit");
        ValidateUnit(largest, group, allowAuto: true);
        TUnit lu = largest ?? TUnit.Auto;
        if (Array.IndexOf(disallowed, lu) >= 0) throw Errors.Range($"Invalid largestUnit \"{UnitNames[(int)lu]}\" for this operation");
        ValidateUnit(smallest, group);
        TUnit su = smallest ?? fallbackSmallest;
        if (Array.IndexOf(disallowed, su) >= 0) throw Errors.Range($"Invalid smallestUnit \"{UnitNames[(int)su]}\" for this operation");
        TUnit defaultLargest = Larger(smallestLargestDefault, su);
        if (lu == TUnit.Auto) lu = defaultLargest;
        if (Larger(lu, su) != lu) throw Errors.Range($"largestUnit \"{UnitNames[(int)lu]}\" must be larger than smallestUnit \"{UnitNames[(int)su]}\"");
        double max = MaximumIncrement(su);
        if (max != 0) ValidateIncrement(increment, max, false);
        return new DiffSettings { Smallest = su, Largest = lu, Mode = since ? Negate(mode) : mode, Increment = increment };
    }

    /// <summary>The rounding options of round(): <c>roundTo</c> may be a string (the smallest unit) or an options object.</summary>
    internal static JsObject RoundToObject(JsValue roundTo)
    {
        if (roundTo.IsUndefined) throw Errors.Type("round() requires an options object or a unit string");
        if (roundTo.IsString)
        {
            JsObject o = new JsObject((JsObject?)null);
            o.CreateDataPropertyOrThrow("smallestUnit", roundTo);
            return o;
        }

        return GetOptionsObject(roundTo) ?? throw Errors.Type("round() requires an options object or a unit string");
    }

    // ---- BigInt helpers --------------------------------------------------------------------------------

    internal static JsValue BigIntValue(Int128 ns) => JsValue.FromBigInt((BigInteger)ns);

    /// <summary>ToBigInt on a value, then the exact epoch nanoseconds; RangeError outside the instant range.</summary>
    internal static Int128 ToEpochNs(JsValue v)
    {
        BigInteger b = ToBigIntValue(v);
        if (b < (BigInteger)NsMinInstant || b > (BigInteger)NsMaxInstant)
            throw Errors.Range("Invalid epochNanoseconds: " + b + " is outside the range of valid instants");
        return (Int128)b;
    }

    internal static BigInteger ToBigIntValue(JsValue v)
    {
        JsValue p = Ops.ToPrimitive(v, "number");
        if (p.Ref is BigInteger bi) return bi;
        if (p.IsBoolean) return p.IsTrue ? BigInteger.One : BigInteger.Zero;
        if (p.IsString)
        {
            if (NumberConv.TryStringToBigInt(p.AsString, out BigInteger r)) return r;
            throw Errors.Syntax($"Cannot convert {p.AsString} to a BigInt");
        }

        throw Errors.Type($"Cannot convert {Show(p)} to a BigInt");
    }

    internal static Int128 EpochNsOfInstantValue(Int128 ns) => ns;

    internal static bool IsValidEpochNs(Int128 ns) => ns >= NsMinInstant && ns <= NsMaxInstant;
}
