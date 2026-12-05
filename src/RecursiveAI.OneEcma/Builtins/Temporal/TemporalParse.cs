namespace RecursiveAI.OneEcma;

/// <summary>What an ISO 8601 / RFC 9557 string said. Absent parts are null.</summary>
internal sealed class ParsedIso
{
    internal int? Year, Month, Day;
    internal IsoTime? Time;
    internal bool Z;
    internal long? OffsetNs;           // from a numeric offset or Z (Z gives null here and sets Z)
    internal bool OffsetHasSubMinute;
    internal string? Zone;             // bracketed time zone annotation, as written (no brackets)
    internal bool ZoneCritical;
    internal string? Calendar;
    internal string? Source;
}

/// <summary>Parsers for the ISO 8601 grammars of the proposal (RFC 9557 date-time strings with annotations, and durations).</summary>
internal static partial class Temporal
{
    private sealed class Cursor(string s)
    {
        internal readonly string S = s;
        internal int I;
        internal bool End => I >= S.Length;
        internal char Peek => I < S.Length ? S[I] : '\0';
        internal char PeekAt(int k) => I + k < S.Length ? S[I + k] : '\0';
        internal bool Eat(char c) { if (I < S.Length && S[I] == c) { I++; return true; } return false; }
        internal bool EatAny(string cs) { if (I < S.Length && cs.Contains(S[I], StringComparison.Ordinal)) { I++; return true; } return false; }
        internal bool Digits(int n, out int v)
        {
            v = 0;
            if (I + n > S.Length) return false;
            for (int k = 0; k < n; k++)
            {
                char c = S[I + k];
                if (c is < '0' or > '9') return false;
                v = v * 10 + (c - '0');
            }

            I += n;
            return true;
        }
    }

    private static bool IsDigit(char c) => c is >= '0' and <= '9';

    private static bool ParseDatePart(Cursor c, ParsedIso p)
    {
        int save = c.I;
        int year;
        if (c.Peek is '+' or '-')
        {
            bool neg = c.Peek != '+';
            c.I++;
            if (!c.Digits(6, out year)) { c.I = save; return false; }
            if (neg && year == 0) { c.I = save; return false; } // -000000 is not a valid year
            if (neg) year = -year;
        }
        else if (!c.Digits(4, out year)) { c.I = save; return false; }

        bool dash = c.Eat('-');
        if (!c.Digits(2, out int month)) { c.I = save; return false; }
        if (dash && !c.Eat('-')) { c.I = save; return false; }
        if (!dash && c.Peek == '-') { c.I = save; return false; }
        if (!c.Digits(2, out int day)) { c.I = save; return false; }
        p.Year = year; p.Month = month; p.Day = day;
        return true;
    }

    private static bool ParseTimePart(Cursor c, ParsedIso p)
    {
        int save = c.I;
        if (!c.Digits(2, out int h)) return false;
        int mi = 0, s = 0, ms = 0, us = 0, ns = 0;
        bool colon = c.Peek == ':';
        if (colon) c.I++;
        if (c.Digits(2, out int m2))
        {
            mi = m2;
            bool colon2 = c.Peek == ':';
            if (colon2 != colon && c.Peek == ':') { c.I = save; return false; }
            if (colon && c.Peek == ':') c.I++;
            else if (colon) { /* hh:mm only */ p.Time = Pack(h, mi, 0, 0, 0, 0); return true; }
            if (c.Digits(2, out int s2))
            {
                s = s2;
                if (c.Peek is '.' or ',')
                {
                    c.I++;
                    int start = c.I;
                    while (IsDigit(c.Peek)) c.I++;
                    int n = c.I - start;
                    if (n < 1 || n > 9) { c.I = save; return false; }
                    string frac = c.S.Substring(start, n).PadRight(9, '0');
                    ms = int.Parse(frac.AsSpan(0, 3)); us = int.Parse(frac.AsSpan(3, 3)); ns = int.Parse(frac.AsSpan(6, 3));
                }
            }
            else if (colon) { c.I = save; return false; }
        }
        else if (colon) { c.I = save; return false; }

        p.Time = Pack(h, mi, s, ms, us, ns);
        return true;
    }

    // Leap seconds are read as :59 (the proposal clamps :60); out-of-range values are rejected later by the caller.
    private static IsoTime Pack(int h, int mi, int s, int ms, int us, int ns) => new(h, mi, s == 60 ? 59 : s, ms, us, ns) { };

    private static int? ParseOffset(Cursor c, out bool subMinute, out long ns)
    {
        subMinute = false; ns = 0;
        int save = c.I;
        if (c.Peek is not ('+' or '-')) return null;
        bool neg = c.Peek != '+';
        c.I++;
        if (!c.Digits(2, out int h)) { c.I = save; return null; }
        int mi = 0, s = 0; long frac = 0;
        bool colon = c.Peek == ':';
        if (colon) c.I++;
        if (c.Digits(2, out int m2))
        {
            mi = m2;
            if (c.Peek == ':' && colon || (!colon && IsDigit(c.Peek)))
            {
                if (colon) c.I++;
                if (!c.Digits(2, out s)) { c.I = save; return null; }
                subMinute = true;
                if (c.Peek is '.' or ',')
                {
                    c.I++;
                    int start = c.I;
                    while (IsDigit(c.Peek)) c.I++;
                    int n = c.I - start;
                    if (n < 1 || n > 9) { c.I = save; return null; }
                    frac = long.Parse(c.S.AsSpan(start, n)) * (long)Math.Pow(10, 9 - n);
                }
            }
        }
        else if (colon) { c.I = save; return null; }

        if (h > 23 || mi > 59 || s > 59) { c.I = save; return null; }
        ns = ((h * 60L + mi) * 60 + s) * 1_000_000_000L + frac;
        if (neg) ns = -ns;
        return 1;
    }

    private static bool ParseAnnotations(Cursor c, ParsedIso p, bool zoneAllowed)
    {
        int calendars = 0; bool criticalCal = false; bool first = true; bool zoneSeen = false;
        while (c.Peek == '[')
        {
            c.I++;
            bool critical = c.Eat('!');
            int start = c.I;
            while (!c.End && c.Peek != ']') c.I++;
            if (c.End) return false;
            string body = c.S[start..c.I];
            c.I++;
            int eq = body.IndexOf('=');
            if (eq < 0)
            {
                // A time zone annotation, only valid first.
                if (!first || !zoneAllowed || zoneSeen || body.Length == 0) return false;
                if (!IsTimeZoneIdentifierText(body)) return false;
                p.Zone = body; p.ZoneCritical = critical; zoneSeen = true;
            }
            else
            {
                string key = body[..eq], val = body[(eq + 1)..];
                if (!IsAnnotationKey(key) || !IsAnnotationValue(val)) return false;
                if (key == "u-ca")
                {
                    calendars++;
                    if (calendars == 1) { p.Calendar = val; criticalCal = critical; }
                    else if (critical || criticalCal) return false;
                }
                else if (critical) return false;
            }

            first = false;
        }

        _ = calendars;
        return true;
    }

    private static bool IsAnnotationKey(string k)
    {
        if (k.Length == 0) return false;
        for (int i = 0; i < k.Length; i++)
        {
            char ch = k[i];
            bool ok = ch is >= 'a' and <= 'z' || ch == '_' || (i > 0 && (ch == '-' || IsDigit(ch)));
            if (!ok) return false;
        }

        return true;
    }

    private static bool IsAnnotationValue(string v)
    {
        if (v.Length == 0) return false;
        // ECMA-262 proposal 13.31: AnnotationValue is one or more alphanumeric components joined by hyphens.
        int run = 0;
        foreach (char ch in v)
        {
            if (ch == '-') { if (run < 1) return false; run = 0; }
            else if (ch is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9') run++;
            else return false;
        }

        return run >= 1;
    }

    /// <summary>Whether text is shaped like a time zone identifier: an offset, or IANA-style name parts.</summary>
    private static bool IsTimeZoneIdentifierText(string s)
    {
        if (s.Length == 0) return false;
        if (s[0] is '+' or '-')
        {
            var c = new Cursor(s);
            if (ParseOffset(c, out bool sub, out _) is null || !c.End || sub) return false;
            return true;
        }

        foreach (string part in s.Split('/'))
        {
            // TimeZoneIANANameComponent: a leading letter, '.' or '_', then those or digits, '-' and '+'.
            if (part.Length == 0 || part == "." || part == "..") return false;
            foreach (char ch in part)
                if (!(ch is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '.' or '_' or '-' or '+')) return false;
            if (part[0] is '-' or '+' || IsDigit(part[0])) return false;
        }

        return true;
    }

    private static bool ParseZoneSuffix(Cursor c, ParsedIso p)
    {
        if (c.EatAny("Zz")) { p.Z = true; return true; }
        int? o = ParseOffset(c, out bool sub, out long ns);
        if (o is not null) { p.OffsetNs = ns; p.OffsetHasSubMinute = sub; }
        return true;
    }

    private static ParsedIso? ParseDateTimeCore(string s, bool timeRequired)
    {
        var c = new Cursor(s);
        var p = new ParsedIso { Source = s };
        if (!ParseDatePart(c, p)) return null;
        if (c.EatAny("Tt ") )
        {
            if (!ParseTimePart(c, p)) return null;
            if (!ParseZoneSuffix(c, p)) return null;
        }
        else if (timeRequired) return null;
        if (!ParseAnnotations(c, p, true) || !c.End) return null;
        return p;
    }

    private static ParsedIso? ParseTimeOnlyCore(string s)
    {
        var c = new Cursor(s);
        var p = new ParsedIso { Source = s };
        bool t = c.EatAny("Tt");
        int timeStart = c.I;
        if (!ParseTimePart(c, p)) return null;
        if (!ParseZoneSuffix(c, p)) return null;
        // Without a T prefix, text that is also a valid year-month or month-day is ambiguous (proposal 13.31.3, early errors on
        // AnnotatedTime); only the time and offset are considered, not the annotations after them.
        if (!t && IsAmbiguousWithDate(s[timeStart..c.I])) return null;
        if (!ParseAnnotations(c, p, true) || !c.End) return null;
        return p;
    }

    private static bool IsAmbiguousWithDate(string text)
    {
        if (ParseYearMonthCore(text) is { Month: >= 1 and <= 12 }) return true;
        if (ParseMonthDayCore(text) is { Month: >= 1 and <= 12, Day: >= 1 } md)
            return md.Day <= DaysInMonth(2000, md.Month.Value); // a leap year, so 02-29 counts
        return false;
    }

    private static ParsedIso? ParseYearMonthCore(string s)
    {
        var c = new Cursor(s);
        var p = new ParsedIso { Source = s };
        int year;
        if (c.Peek is '+' or '-')
        {
            bool neg = c.Peek != '+'; c.I++;
            if (!c.Digits(6, out year) || (neg && year == 0)) return null;
            if (neg) year = -year;
        }
        else if (!c.Digits(4, out year)) return null;
        bool dash = c.Eat('-');
        if (!c.Digits(2, out int month)) return null;
        p.Year = year; p.Month = month; p.Day = 1;
        if (!ParseAnnotations(c, p, true) || !c.End) return null;
        p.Day = null;
        return p;
    }

    private static ParsedIso? ParseMonthDayCore(string s)
    {
        var c = new Cursor(s);
        var p = new ParsedIso { Source = s };
        bool dashes = c.Peek == '-' && c.PeekAt(1) == '-';
        if (dashes) c.I += 2;
        if (!c.Digits(2, out int month)) return null;
        c.Eat('-');
        if (!c.Digits(2, out int day)) return null;
        p.Month = month; p.Day = day;
        if (!ParseAnnotations(c, p, true) || !c.End) return null;
        return p;
    }

    private static JsException BadString(string what, string s) => Errors.Range($"Invalid {what} string: \"{Truncate(s)}\"");

    private static string Truncate(string s) => s.Length > 60 ? s[..57] + "..." : s;

    /// <summary>Parses a date-time string for PlainDate/PlainDateTime/ZonedDateTime/Instant: a date, optionally with time, offset and annotations.</summary>
    internal static ParsedIso ParseDateTimeString(string s, string what, bool timeRequired = false)
    {
        ParsedIso? p = ParseDateTimeCore(s, timeRequired) ?? throw BadString(what, s);
        Validate(p, s, what);
        return p;
    }

    private static void Validate(ParsedIso p, string s, string what)
    {
        if (p.Year is { } y && p.Month is { } m && p.Day is { } d)
        {
            if (!IsValidIsoDate(y, m, d)) throw Errors.Range($"Invalid {what} string \"{Truncate(s)}\": the date does not exist");
        }

        if (p.Time is { } t && !IsValidTime(t.Hour, t.Minute, t.Second, t.Millisecond, t.Microsecond, t.Nanosecond))
            throw Errors.Range($"Invalid {what} string \"{Truncate(s)}\": the time is out of range");
        if (what is not ("Temporal.Instant" or "Temporal.PlainTime") && p.Calendar is { } cal && CanonicalCalendar(cal) is null) throw Errors.Range($"Invalid calendar \"{cal}\" in {what} string");
    }

    internal static ParsedIso ParseTimeString(string s)
    {
        ParsedIso? p = ParseTimeOnlyCore(s) ?? ParseDateTimeCore(s, true) ?? throw BadString("Temporal.PlainTime", s);
        if (p.Z) throw Errors.Range($"Invalid Temporal.PlainTime string \"{Truncate(s)}\": a UTC designator is not allowed");
        Validate(p, s, "Temporal.PlainTime");
        return p;
    }

    internal static ParsedIso ParseYearMonthString(string s)
    {
        ParsedIso? p = ParseYearMonthCore(s);
        if (p is not null)
        {
            // ParseISODateTime: a year-month without a day only allows the ISO calendar annotation, and the month must exist.
            if (p.Month is < 1 or > 12) throw Errors.Range($"Invalid Temporal.PlainYearMonth string \"{Truncate(s)}\": the month does not exist");
            if (p.Calendar is { } ymCal && !string.Equals(ymCal, "iso8601", StringComparison.OrdinalIgnoreCase)) throw Errors.Range($"Invalid Temporal.PlainYearMonth string \"{Truncate(s)}\": a string without a day needs the iso8601 calendar");
        }

        p ??= ParseDateTimeCore(s, false) ?? throw BadString("Temporal.PlainYearMonth", s);
        if (p.Z) throw Errors.Range($"Invalid Temporal.PlainYearMonth string \"{Truncate(s)}\": a UTC designator is not allowed");
        Validate(p, s, "Temporal.PlainYearMonth");
        return p;
    }

    internal static ParsedIso ParseMonthDayString(string s)
    {
        ParsedIso? p = ParseMonthDayCore(s);
        if (p is not null && p.Calendar is { } mdCal && !string.Equals(mdCal, "iso8601", StringComparison.OrdinalIgnoreCase))
            throw Errors.Range($"Invalid Temporal.PlainMonthDay string \"{Truncate(s)}\": a string without a year needs the iso8601 calendar");
        p ??= ParseDateTimeCore(s, false) ?? throw BadString("Temporal.PlainMonthDay", s);
        if (p.Z) throw Errors.Range($"Invalid Temporal.PlainMonthDay string \"{Truncate(s)}\": a UTC designator is not allowed");
        if (p.Year is null && p.Month is { } m && p.Day is { } d && !IsValidIsoDate(1972, m, d)) throw Errors.Range($"Invalid Temporal.PlainMonthDay string \"{Truncate(s)}\": the date does not exist");
        Validate(p, s, "Temporal.PlainMonthDay");
        return p;
    }

    // ---- durations -------------------------------------------------------------------------------------

    internal static Dur ParseDurationString(string s)
    {
        var c = new Cursor(s);
        int sign = 1;
        if (c.Peek is '+' or '-') { if (c.Peek != '+') sign = -1; c.I++; }
        if (!c.EatAny("Pp")) throw BadString("Temporal.Duration", s);
        double[] f = new double[10];
        bool any = false;
        int lastDate = -1;
        // Date part.
        while (IsDigit(c.Peek))
        {
            int start = c.I;
            while (IsDigit(c.Peek)) c.I++;
            string num = c.S[start..c.I];
            if (c.Peek is '.' or ',') throw BadString("Temporal.Duration", s); // fractions only on hours, minutes and seconds
            char u = char.ToUpperInvariant(c.Peek);
            int idx = u switch { 'Y' => 0, 'M' => 1, 'W' => 2, 'D' => 3, _ => -1 };
            if (idx < 0 || idx <= lastDate) throw BadString("Temporal.Duration", s);
            c.I++;
            f[idx] = double.Parse(num, System.Globalization.NumberFormatInfo.InvariantInfo);
            lastDate = idx; any = true;
        }

        if (c.EatAny("Tt"))
        {
            int lastTime = 3;
            bool anyTime = false;
            Int128 fracNs = 0; bool fractional = false;
            while (IsDigit(c.Peek))
            {
                if (fractional) throw BadString("Temporal.Duration", s);
                int start = c.I;
                while (IsDigit(c.Peek)) c.I++;
                string num = c.S[start..c.I];
                string frac = "";
                if (c.Peek is '.' or ',')
                {
                    c.I++;
                    int fs = c.I;
                    while (IsDigit(c.Peek)) c.I++;
                    frac = c.S[fs..c.I];
                    if (frac.Length < 1 || frac.Length > 9) throw BadString("Temporal.Duration", s);
                }

                char u = char.ToUpperInvariant(c.Peek);
                int idx = u switch { 'H' => 4, 'M' => 5, 'S' => 6, _ => -1 };
                if (idx < 0 || idx <= lastTime) throw BadString("Temporal.Duration", s);
                c.I++;
                f[idx] = double.Parse(num, System.Globalization.NumberFormatInfo.InvariantInfo);
                if (frac.Length > 0)
                {
                    fractional = true;
                    // The fraction is in units of the designator; convert it exactly to nanoseconds.
                    Int128 scale = UnitNs[idx];
                    Int128 digits = Int128.Parse(frac, System.Globalization.NumberFormatInfo.InvariantInfo);
                    Int128 denom = 1;
                    for (int k = 0; k < frac.Length; k++) denom *= 10;
                    fracNs = digits * scale / denom;
                }

                lastTime = idx; anyTime = true;
            }

            if (!anyTime) throw BadString("Temporal.Duration", s);
            any = true;
            if (fracNs != 0)
            {
                // The fraction belongs to the last designator; spread it over the smaller units (truncating at nanoseconds).
                Int128 rem = fracNs;
                for (int idx = lastTime + 1; idx <= 9; idx++)
                {
                    f[idx] = (double)(rem / UnitNs[idx]);
                    rem %= UnitNs[idx];
                }
            }
        }

        if (!c.End || !any) throw BadString("Temporal.Duration", s);
        var d = new Dur(f[0] * sign + 0.0, f[1] * sign + 0.0, f[2] * sign + 0.0, f[3] * sign + 0.0, f[4] * sign + 0.0, f[5] * sign + 0.0, f[6] * sign + 0.0, f[7] * sign + 0.0, f[8] * sign + 0.0, f[9] * sign + 0.0);
        if (!IsValidDuration(d)) throw Errors.Range($"Invalid duration \"{Truncate(s)}\": a field is out of range");
        return d;
    }

    // ---- time zones ------------------------------------------------------------------------------------

    /// <summary>
    /// Parses text for a time-zone argument (ParseTemporalTimeZoneString): a bare identifier or offset, or a date-time string whose
    /// annotation, UTC designator or offset names the zone. Returns the identifier in canonical text form.
    /// </summary>
    internal static string ParseTimeZoneText(string s)
    {
        string? id = null;
        if (IsTimeZoneIdentifierText(s)) id = s;
        else
        {
            ParsedIso? p = ParseDateTimeCore(s, false);
            if (p is null) { p = ParseTimeOnlyCore(s); }
            if (p is null) throw Errors.Range($"Invalid time zone: \"{Truncate(s)}\"");
            Validate(p, s, "time zone");
            if (p.Zone is { } z) id = z;
            else if (p.Z) id = "UTC";
            else if (p.OffsetNs is { } off)
            {
                if (p.OffsetHasSubMinute) throw Errors.Range($"Invalid time zone \"{Truncate(s)}\": offsets with seconds are not time zone identifiers");
                id = FormatOffsetId(off);
            }
            else throw Errors.Range($"Invalid time zone: \"{Truncate(s)}\" has no time zone, offset or UTC designator");
        }

        return NormalizeZoneId(id) ?? throw Errors.Range($"Invalid time zone: \"{Truncate(s)}\" is not a known time zone");
    }
}
