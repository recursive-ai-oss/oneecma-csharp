using RecursiveAI.OneEcma.Intl;

namespace RecursiveAI.OneEcma;

/// <summary>Time zones for Temporal: offset zones and named zones answered by the host.</summary>
internal static partial class Temporal
{
    internal static IJsHost Host => Agent.Current.Host;

    internal static bool IsOffsetZone(string id) => id.Length > 0 && id[0] is '+' or '-';

    /// <summary>The identifier of a zone in canonical text: <c>+HH:MM</c> for an offset, the database spelling for a name; null when unknown.</summary>
    internal static string? NormalizeZoneId(string id)
    {
        if (id.Length == 0) return null;
        if (id[0] is '+' or '-' or '\u2212')
        {
            string t = id[0] == '\u2212' ? "-" + id[1..] : id;
            return TimeZoneData.Canonicalize(t);
        }

        return TimeZoneData.Identify(id);
    }

    internal static string FormatOffsetId(long ns)
    {
        long minutes = Math.Abs(ns) / 60_000_000_000L;
        return (ns < 0 ? "-" : "+") + (minutes / 60).ToString("00", System.Globalization.NumberFormatInfo.InvariantInfo) + ":" + (minutes % 60).ToString("00", System.Globalization.NumberFormatInfo.InvariantInfo);
    }

    /// <summary>The offset of a zone at an instant, in nanoseconds; unknown zones are a RangeError.</summary>
    internal static long ZoneOffsetNs(string zone, Int128 epochNs)
    {
        if (IsOffsetZone(zone)) return TimeZoneData.OffsetOf(zone) * 1_000_000L;
        double ms = (double)Floor128(epochNs, 1_000_000);
        if (!Host.TryGetTimeZoneOffset(zone, ms, out int offMs, out _)) throw Errors.Range($"Unknown time zone \"{zone}\"");
        return offMs * 1_000_000L;
    }

    internal static IsoDateTime ZoneDateTime(string zone, Int128 epochNs) => DateTimeFromNs(epochNs + ZoneOffsetNs(zone, epochNs));

    /// <summary>GetNamedTimeZoneEpochNanoseconds: every instant whose local time in the zone is <paramref name="local"/>, ascending.</summary>
    internal static List<Int128> PossibleEpochNs(string zone, IsoDateTime local)
    {
        Int128 localNs = LocalEpochNs(local);
        var result = new List<Int128>(2);
        if (IsOffsetZone(zone))
        {
            Int128 t = localNs - TimeZoneData.OffsetOf(zone) * 1_000_000L;
            RequireValidPossible(t);
            result.Add(t);
            return result;
        }

        long before = ZoneOffsetNs(zone, localNs - NsPerDay), after = ZoneOffsetNs(zone, localNs + NsPerDay);
        var seen = new List<long> { before };
        if (after != before) seen.Add(after);
        foreach (long off in seen)
        {
            Int128 candidate = localNs - off;
            if (ZoneOffsetNs(zone, candidate) == off && !result.Contains(candidate))
            {
                RequireValidPossible(candidate);
                result.Add(candidate);
            }
        }

        result.Sort();
        return result;
    }

    // GetPossibleEpochNanoseconds: an instant outside the representable range is an error, not a candidate to drop.
    private static void RequireValidPossible(Int128 ns)
    {
        if (!IsValidEpochNs(ns)) throw Errors.Range("The resulting instant is outside the range of valid instants");
    }

    /// <summary>GetEpochNanosecondsFor: picks one instant for a wall-clock time under a disambiguation.</summary>
    internal static Int128 GetEpochNsFor(string zone, IsoDateTime local, Disambiguation d)
    {
        List<Int128> possible = PossibleEpochNs(zone, local);
        if (possible.Count == 1) return possible[0];
        if (possible.Count > 1)
        {
            return d switch
            {
                Disambiguation.Reject => throw Errors.Range($"The wall-clock time {FormatDateTimeForError(local)} is ambiguous in time zone {zone}"),
                Disambiguation.Later => possible[^1],
                _ => possible[0],
            };
        }

        if (d == Disambiguation.Reject) throw Errors.Range($"The wall-clock time {FormatDateTimeForError(local)} does not exist in time zone {zone}");
        Int128 localNs = LocalEpochNs(local);
        long before = ZoneOffsetNs(zone, localNs - NsPerDay), after = ZoneOffsetNs(zone, localNs + NsPerDay);
        long gap = after - before;
        IsoDateTime shifted = d == Disambiguation.Earlier ? DateTimeFromNs(localNs - gap) : DateTimeFromNs(localNs + gap);
        List<Int128> pick = PossibleEpochNs(zone, shifted);
        if (pick.Count == 0) throw Errors.Range($"Could not resolve the wall-clock time {FormatDateTimeForError(local)} in time zone {zone}");
        Int128 r = d == Disambiguation.Earlier ? pick[0] : pick[^1];
        if (!IsValidEpochNs(r)) throw Errors.Range("The resulting instant is outside the range of valid instants");
        return r;
    }

    private static string FormatDateTimeForError(IsoDateTime dt) => DateTimeToString(dt, "iso8601", -1, ShowCalendar.Never);

    /// <summary>GetStartOfDay: the first instant of a calendar date in the zone.</summary>
    internal static Int128 StartOfDay(string zone, IsoDate date)
    {
        var midnight = new IsoDateTime(date, IsoTime.Midnight);
        List<Int128> possible = PossibleEpochNs(zone, midnight);
        if (possible.Count > 0) return possible[0];
        // Midnight falls in a gap: the day starts at the transition.
        Int128 localNs = LocalEpochNs(midnight);
        long before = ZoneOffsetNs(zone, localNs - NsPerDay);
        Int128 guess = localNs - before;
        Int128? t = NextTransition(zone, guess - NsPerDay);
        if (t is null) throw Errors.Range($"Could not find the start of {date.Year}-{date.Month:00}-{date.Day:00} in time zone {zone}");
        return t.Value;
    }

    /// <summary>The instant of the first offset change after <paramref name="ns"/>, or null.</summary>
    internal static Int128? NextTransition(string zone, Int128 ns) => Transition(zone, ns, true);

    internal static Int128? PreviousTransition(string zone, Int128 ns) => Transition(zone, ns, false);

    private static Int128? Transition(string zone, Int128 ns, bool forward)
    {
        if (IsOffsetZone(zone)) return null;
        double ms = forward ? (double)Floor128(ns, 1_000_000) : (double)Floor128(ns + 999_999, 1_000_000);
        if (!Host.TryGetTimeZoneTransition(zone, ms, forward, out double t)) throw Errors.Range($"Unknown time zone \"{zone}\"");
        if (double.IsNaN(t)) return null;
        Int128 r = (Int128)t * 1_000_000;
        return IsValidEpochNs(r) ? r : null;
    }

    internal static bool ZoneEquals(string a, string b)
    {
        if (a == b) return true;
        bool oa = IsOffsetZone(a), ob = IsOffsetZone(b);
        if (oa || ob) return oa && ob && TimeZoneData.OffsetOf(a) == TimeZoneData.OffsetOf(b);
        string? ca = TimeZoneData.PrimaryOf(a), cb = TimeZoneData.PrimaryOf(b);
        return ca is not null && ca == cb;
    }

    /// <summary>ToTemporalTimeZoneIdentifier.</summary>
    internal static string ToTimeZoneIdentifier(JsValue v)
    {
        if (v.Ref is JsZonedDateTime z) return z.Zone;
        if (!v.IsString) throw Errors.Type($"Invalid time zone: {Show(v)} (expected a string or a Temporal.ZonedDateTime)");
        return ParseTimeZoneText(v.AsString);
    }

    /// <summary>ToOffsetString: reads a primitive string offset, with optional seconds and fractions.</summary>
    internal static string ToOffsetString(JsValue v)
    {
        JsValue p = Ops.ToPrimitive(v, "string");
        if (!p.IsString) throw Errors.Type($"Invalid offset: {Show(p)} (must be a string)");
        string s = p.AsString;
        if (ParseOffsetString(s) is null) throw Errors.Range($"Invalid offset \"{s}\": expected the form +HH:MM");
        return s;
    }

    /// <summary>The nanosecond value of an offset string such as +01:30 or -02:00:30.5, or null.</summary>
    internal static long? ParseOffsetString(string s)
    {
        var c = new Cursor(s);
        int? o = ParseOffset(c, out _, out long ns);
        return o is null || !c.End ? null : ns;
    }

    /// <summary>FormatDateTimeUTCOffsetRounded: the offset rounded to the minute as ±HH:MM.</summary>
    internal static string FormatOffsetRounded(long ns)
    {
        long rounded = (long)RoundToIncrement(ns, 60_000_000_000L, RoundingMode.HalfExpand);
        return FormatOffsetId(rounded);
    }

    /// <summary>FormatUTCOffsetNanoseconds: ±HH:MM with seconds and fraction only when present.</summary>
    internal static string FormatOffsetPrecise(long ns)
    {
        string sign = ns < 0 ? "-" : "+";
        long a = Math.Abs(ns);
        long h = a / 3_600_000_000_000L, m = a / 60_000_000_000L % 60, s = a / 1_000_000_000L % 60, f = a % 1_000_000_000L;
        string r = sign + h.ToString("00", System.Globalization.NumberFormatInfo.InvariantInfo) + ":" + m.ToString("00", System.Globalization.NumberFormatInfo.InvariantInfo);
        if (s != 0 || f != 0)
        {
            r += ":" + s.ToString("00", System.Globalization.NumberFormatInfo.InvariantInfo);
            if (f != 0) r += "." + f.ToString("000000000", System.Globalization.NumberFormatInfo.InvariantInfo).TrimEnd('0');
        }

        return r;
    }
}
