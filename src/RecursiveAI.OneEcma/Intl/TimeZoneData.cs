using System.Globalization;
using RecursiveAI.OneEcma.Intl.Data;

namespace RecursiveAI.OneEcma.Intl;

/// <summary>
/// The offset of a time zone at one instant: milliseconds east of UTC (zones before standard time was
/// introduced have offsets with seconds) and whether daylight saving time is in effect.
/// </summary>
internal readonly record struct TimeZoneOffset(int OffsetMs, bool IsDaylight);

/// <summary>
/// Where the formatting services get zone offsets from. The services never read the operating system:
/// the host supplies the rules (a tzdata reader, a recorded table in tests, or <see cref="BclTimeZoneSource"/>).
/// </summary>
internal interface ITimeZoneSource
{
    /// <summary>The offset of the IANA zone <paramref name="zoneId"/> at <paramref name="epochMs"/> (UTC milliseconds); false when the zone is unknown to the source.</summary>
    bool TryGetOffset(string zoneId, double epochMs, out TimeZoneOffset offset);
}

/// <summary>
/// Time zone identifiers (ECMA-402 section 6.5): validation, case-insensitive lookup, canonicalization
/// and the offset-zone syntax. Names come from the CLDR BCP 47 time zone data, whose first alias is the canonical id
/// (so <c>Asia/Kolkata</c> canonicalizes to <c>Asia/Calcutta</c>, as ICU-based engines do).
/// </summary>
internal static class TimeZoneData
{
    private static readonly object Gate = new();
    private static Dictionary<string, string>? s_canonical;   // lower-case id -> canonical id
    private static Dictionary<string, string>? s_identifiers; // lower-case id -> id as spelled in the time zone database
    private static Dictionary<string, string[]>? s_aliases;   // lower-case id -> every id of its CLDR entry, in CLDR order

    /// <summary>
    /// Validates and canonicalizes a <c>timeZone</c> option (ECMA-402 11.1.2 steps for timeZone):
    /// an offset time zone (<c>+01</c>, <c>+0100</c>, <c>+01:00</c>) becomes <c>+HH:MM</c>; an IANA name is matched
    /// ignoring case and returned in its canonical spelling.
    /// </summary>
    /// <returns>The canonical identifier, or null when the string is not a valid time zone.</returns>
    internal static string? Canonicalize(string id)
    {
        if (id.Length > 0 && id[0] is '+' or '-' or '\u2212')
        {
            return ParseOffset(id) is { } ms ? FormatOffsetId(ms) : null;
        }

        Dictionary<string, string> map = Map();
        return map.TryGetValue(id.ToLowerInvariantAscii(), out string? canonical) ? canonical : null;
    }

    /// <summary>
    /// The identifier a <c>timeZone</c> option resolves to (ECMA-402 11.1.2 with GetAvailableNamedTimeZoneIdentifier): the input matched
    /// without regard to case and returned in the spelling of the time zone database, so a link name such as <c>Asia/Kolkata</c> or
    /// <c>Etc/UTC</c> is kept. Offset zones use <see cref="Canonicalize"/>.
    /// </summary>
    /// <returns>The identifier, or null when the string is not a valid time zone.</returns>
    internal static string? Identify(string id)
    {
        if (id.Length > 0 && id[0] is '+' or '-' or '\u2212')
        {
            return Canonicalize(id);
        }

        Map();
        return s_identifiers!.TryGetValue(id.ToLowerInvariantAscii(), out string? identifier) ? identifier : null;
    }

    /// <summary>
    /// The primary identifier of the zone <paramref name="id"/> belongs to when every tzdata link is followed, <c>CST6CDT</c> included
    /// (ECMA-402 time zone identifiers: two ids name the same zone when their primary identifiers are equal); null when unknown.
    /// </summary>
    internal static string? PrimaryOf(string id)
    {
        IReadOnlyList<string> set = AliasesOf(id);
        if (set.Count == 0)
        {
            return Canonicalize(id);
        }

        return set[0] is "Etc/UTC" or "Etc/GMT" ? "UTC" : set[0];
    }

    /// <summary>True when the identifier is an offset time zone such as <c>+05:30</c>.</summary>
    internal static bool IsOffsetId(string id) => id.Length > 0 && id[0] is '+' or '-';

    /// <summary>The offset in milliseconds of a canonical offset identifier (<c>+05:30</c>).</summary>
    internal static int OffsetOf(string offsetId) => ParseOffset(offsetId) ?? 0;

    /// <summary>
    /// Every identifier of the CLDR time zone entry that <paramref name="id"/> belongs to (the canonical id first, then its links, in
    /// CLDR order), spelled as in the time zone database; empty when the id is unknown.
    /// </summary>
    internal static IReadOnlyList<string> AliasesOf(string id)
    {
        Map();
        return s_aliases!.TryGetValue(id.ToLowerInvariantAscii(), out string[]? list) ? list : [];
    }

    private static Dictionary<string, string> Map()
    {
        lock (Gate)
        {
            if (s_canonical is not null)
            {
                return s_canonical;
            }

            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            var identifiers = new Dictionary<string, string>(StringComparer.Ordinal);
            var aliasSets = new Dictionary<string, string[]>(StringComparer.Ordinal);
            DataTree sup = CldrData.Supplemental;
            foreach (string key in sup.GetKeys("bcp47", "timezone", "tz"))
            {
                if (key.StartsWith('_') || key == "unk" || sup.GetString("bcp47", "timezone", "tz", key, "_alias") is not { } aliasList)
                {
                    continue;
                }

                string[] aliases = aliasList.Split(' ');
                // Engines name the UTC family "UTC" (ECMA-402 6.5.2: Etc/UTC and Etc/GMT are not primary identifiers).
                string canonical = aliases[0] is "Etc/UTC" or "Etc/GMT" ? "UTC" : aliases[0];
                foreach (string alias in aliases)
                {
                    identifiers[alias.ToLowerInvariantAscii()] = alias;
                    aliasSets[alias.ToLowerInvariantAscii()] = aliases;
                    // The four legacy US rule zones stay zones of their own for Intl, as in ICU-based engines (see PrimaryOf for tzdata's links).
                    map[alias.ToLowerInvariantAscii()] = alias is "EST5EDT" or "CST6CDT" or "MST7MDT" or "PST8PDT" ? alias : canonical;
                }
            }

            s_identifiers = identifiers;
            s_aliases = aliasSets;
            return s_canonical = map;
        }
    }

    /// <summary>Parses <c>[+-]HH</c>, <c>[+-]HHMM</c> or <c>[+-]HH:MM</c> (ECMA-402 11.1.? ParseTimeZoneIdentifier) into milliseconds.</summary>
    private static int? ParseOffset(string s)
    {
        if (s.Length is not (3 or 5 or 6) || s[0] is not ('+' or '-'))
        {
            return null;
        }

        int Two(int at) => s[at] is >= '0' and <= '9' && s[at + 1] is >= '0' and <= '9' ? ((s[at] - '0') * 10) + (s[at + 1] - '0') : -1;
        int h = Two(1);
        int m = 0;
        if (s.Length == 5)
        {
            m = Two(3);
        }
        else if (s.Length == 6)
        {
            if (s[3] != ':')
            {
                return null;
            }

            m = Two(4);
        }

        if (h is < 0 or > 23 || m is < 0 or > 59)
        {
            return null;
        }

        int ms = ((h * 60) + m) * 60000;
        return s[0] == '-' ? -ms : ms;
    }

    private static string FormatOffsetId(int ms)
    {
        int abs = Math.Abs(ms) / 60000;
        return string.Create(NumberFormatInfo.InvariantInfo, $"{(ms < 0 ? '-' : '+')}{abs / 60:00}:{abs % 60:00}");
    }
}

/// <summary>
/// An <see cref="ITimeZoneSource"/> over the BCL <c>TimeZoneInfo</c> rules of the machine (for tests and host wiring; the formatting
/// services never construct it). <c>TimeZoneInfo</c> only covers years 1 to 9999, so instants outside that range use the offset at the nearest end.
/// On Windows without ICU the BCL knows zones only by Windows id (<c>W. Europe Standard Time</c>), so an IANA id it does not find is
/// looked up again through CLDR's windowsZones mapping; an id neither way resolves is reported as unknown, never as UTC.
/// </summary>
internal sealed class BclTimeZoneSource : ITimeZoneSource
{
    private readonly Dictionary<string, TimeZoneInfo?> _zones = new(StringComparer.Ordinal);
    private readonly Func<string, TimeZoneInfo?> _find;

    internal BclTimeZoneSource() : this(FindInSystem)
    {
    }

    /// <summary>A source over <paramref name="find"/>, which returns the zone for an id or null; tests pass one that knows only Windows ids.</summary>
    internal BclTimeZoneSource(Func<string, TimeZoneInfo?> find) => _find = find;

    /// <summary>The instance behind the default of the host's offset lookup.</summary>
    internal static BclTimeZoneSource Shared { get; } = new();

    private static TimeZoneInfo? FindInSystem(string id) => TimeZoneInfo.FindSystemTimeZoneById(id);

    // Whatever a finder throws (not found, invalid data, no permission, a platform without the id) means "not found" here: the
    // caller then tries the Windows id and finally reports the zone unknown, which the engine turns into an ordinary RangeError.
    private TimeZoneInfo? Find(string id)
    {
        try
        {
            return _find(id);
        }
        catch (Exception e) when (e is not (OutOfMemoryException or StackOverflowException or OperationCanceledException))
        {
            return null;
        }
    }

    /// <summary>The Windows zone id CLDR maps an IANA id to, or null.</summary>
    internal static string? WindowsIdOf(string zoneId)
    {
        Data.DataTree sup = Data.CldrData.Supplemental;
        if (sup.GetString("windowsZones", zoneId) is { } direct)
        {
            return direct;
        }

        // A link name (Asia/Kolkata) maps through the canonical id CLDR lists.
        return TimeZoneData.Canonicalize(zoneId) is { } canonical && canonical != zoneId ? sup.GetString("windowsZones", canonical) : null;
    }

    private TimeZoneInfo? Resolve(string zoneId)
    {
        if (zoneId == "UTC")
        {
            return TimeZoneInfo.Utc;
        }

        // Fixed order, so the same host always backs a zone with the same system id: the id as given, then the other ids of its CLDR
        // entry in CLDR order, then the Windows id. Current tzdata keeps many names (Asia/Calcutta, Europe/Kiev, America/Buenos_Aires,
        // Asia/Saigon) only in its "backward" links, which stock Linux images ship in a separate package, so the CLDR canonical id
        // can be missing from a host that knows the same zone under its modern name (Asia/Kolkata, Europe/Kyiv, ...). The script
        // still sees the identifier it asked for; only the system id that supplies the offsets differs.
        TimeZoneInfo? tz = Find(zoneId);
        if (tz is not null)
        {
            return tz;
        }

        IReadOnlyList<string> aliases = TimeZoneData.AliasesOf(zoneId);
        foreach (string alias in aliases)
        {
            if (!string.Equals(alias, zoneId, StringComparison.Ordinal) && (tz = Find(alias)) is not null)
            {
                return tz;
            }
        }

        string? own = WindowsIdOf(zoneId);
        if (own is not null && (tz = Find(own)) is not null)
        {
            return tz;
        }

        foreach (string alias in aliases)
        {
            if (WindowsIdOf(alias) is { } other && other != own && (tz = Find(other)) is not null)
            {
                return tz;
            }
        }

        return null;
    }

    /// <inheritdoc/>
    public bool TryGetOffset(string zoneId, double epochMs, out TimeZoneOffset offset)
    {
        offset = default;
        TimeZoneInfo? tz;
        lock (_zones)
        {
            if (!_zones.TryGetValue(zoneId, out tz))
            {
                tz = Resolve(zoneId);
                _zones[zoneId] = tz;
            }
        }

        if (tz is null)
        {
            return false;
        }

        const double Min = -62135596800000.0 + 86400000.0, Max = 253402300799000.0 - 86400000.0;
        DateTimeOffset at = DateTimeOffset.FromUnixTimeMilliseconds((long)Math.Clamp(Math.Floor(epochMs), Min, Max));
        TimeSpan span = tz.GetUtcOffset(at);
        offset = new TimeZoneOffset((int)span.TotalMilliseconds, tz.IsDaylightSavingTime(at));
        // The BCL keeps whole minutes; tzdata has seconds for local mean time and a few later periods.
        if (SubMinuteOffsets.TryGet(zoneId, Math.Floor(epochMs), out int exact) && Math.Abs(exact - offset.OffsetMs) < 60_000)
        {
            offset = new TimeZoneOffset(exact, offset.IsDaylight);
        }

        return true;
    }
}
