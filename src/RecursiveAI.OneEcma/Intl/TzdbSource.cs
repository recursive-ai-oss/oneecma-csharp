using System.Text;

namespace RecursiveAI.OneEcma.Intl;

/// <summary>
/// An <see cref="ITimeZoneSource"/> over the IANA time zone database embedded in the engine (<c>tzdb.bin</c>, written by
/// <c>tools/tzdata-embed/gen.py</c> from a pinned tzdata release). It reads no operating system data, so every host gives the same offsets
/// for the same instant. Each zone has a table of transitions up to its last rule change (RFC 9636 TZif, version 2 data), then a POSIX
/// TZ rule string for every later instant, so the far future follows the rules instead of repeating the last transition.
/// </summary>
internal sealed class TzdbSource : ITimeZoneSource
{
    private static readonly Lazy<TzdbSource> s_shared = new(() => new TzdbSource(LoadResource()));

    /// <summary>The source over the embedded database.</summary>
    internal static TzdbSource Shared => s_shared.Value;

    private readonly Dictionary<string, Zone> _byName = new(StringComparer.Ordinal);

    private sealed class Zone
    {
        internal string Footer = string.Empty;
        internal (int Offset, bool Dst)[] Types = [];
        internal long[] Times = [];
        internal byte[] TypeAt = [];
        internal Rule? Tail;
        internal bool TailParsed;
    }

    private static byte[] LoadResource()
    {
        using Stream s = typeof(TzdbSource).Assembly.GetManifestResourceStream("oneecma-data/tzdb.bin")
            ?? throw new InvalidDataException("The embedded time zone data is missing.");
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    }

    /// <summary>Reads a blob in the format <c>gen.py</c> writes.</summary>
    internal TzdbSource(byte[] data)
    {
        if (data.Length < 6 || data[0] != 'O' || data[1] != 'E' || data[2] != 'T' || data[3] != 'Z' || data[4] != 1)
        {
            throw new InvalidDataException("Not a time zone blob.");
        }

        int p = 5;
        int Varint()
        {
            ulong v = ReadVar(data, ref p);
            return checked((int)v);
        }

        string Str()
        {
            int n = Varint();
            string s = Encoding.UTF8.GetString(data, p, n);
            p += n;
            return s;
        }

        int groups = Varint();
        for (int g = 0; g < groups; g++)
        {
            var names = new string[Varint()];
            for (int i = 0; i < names.Length; i++)
            {
                names[i] = Str();
            }

            var zone = new Zone { Footer = Str() };
            zone.Types = new (int, bool)[Varint()];
            for (int i = 0; i < zone.Types.Length; i++)
            {
                ulong z = ReadVar(data, ref p);
                zone.Types[i] = ((int)Unzig(z), data[p++] != 0);
            }

            int count = Varint();
            zone.Times = new long[count];
            zone.TypeAt = new byte[count];
            long prev = 0;
            for (int i = 0; i < count; i++)
            {
                prev += Unzig(ReadVar(data, ref p));
                zone.Times[i] = prev;
                zone.TypeAt[i] = (byte)Varint();
            }

            foreach (string n in names)
            {
                _byName[n] = zone;
            }
        }
    }

    private static ulong ReadVar(byte[] d, ref int p)
    {
        ulong v = 0;
        int shift = 0;
        while (true)
        {
            byte b = d[p++];
            v |= (ulong)(b & 0x7f) << shift;
            if ((b & 0x80) == 0)
            {
                return v;
            }

            shift += 7;
        }
    }

    private static long Unzig(ulong z) => (long)(z >> 1) ^ -(long)(z & 1);

    /// <summary>Every zone and link name the database knows.</summary>
    internal IEnumerable<string> Names => _byName.Keys;

    private Zone? Find(string zoneId)
    {
        if (_byName.TryGetValue(zoneId, out Zone? z))
        {
            return z;
        }

        // A name tzdata has dropped or renamed (the CLDR canonical id of a link) is found through the other ids of its CLDR entry.
        foreach (string alias in TimeZoneData.AliasesOf(zoneId))
        {
            if (_byName.TryGetValue(alias, out z))
            {
                return z;
            }
        }

        return null;
    }

    /// <inheritdoc/>
    public bool TryGetOffset(string zoneId, double epochMs, out TimeZoneOffset offset)
    {
        Zone? z = Find(zoneId);
        if (z is null)
        {
            offset = default;
            return false;
        }

        // Seconds since the epoch, rounded down; offsets are whole seconds, so this is exact for every millisecond.
        double sec = Math.Floor(epochMs / 1000.0);
        (int off, bool dst) = At(z, sec);
        offset = new TimeZoneOffset(off * 1000, dst);
        return true;
    }

    private static (int Offset, bool Dst) At(Zone z, double sec)
    {
        long[] times = z.Times;
        if (times.Length == 0 || sec < times[0])
        {
            // Before the first transition a zone keeps its first local time type (local mean time).
            if (times.Length == 0 && z.Footer.Length > 0)
            {
                return Tail(z, sec);
            }

            return z.Types.Length > 0 ? z.Types[0] : (0, false);
        }

        if (sec >= times[^1] && z.Footer.Length > 0)
        {
            return Tail(z, sec);
        }

        int lo = 0, hi = times.Length - 1;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) >> 1;
            if (times[mid] <= sec) lo = mid; else hi = mid - 1;
        }

        return z.Types[z.TypeAt[lo]];
    }

    private static (int Offset, bool Dst) Tail(Zone z, double sec)
    {
        if (!z.TailParsed)
        {
            z.Tail = Rule.Parse(z.Footer);
            z.TailParsed = true;
        }

        if (z.Tail is null)
        {
            return z.Types.Length > 0 ? z.Types[z.TypeAt.Length > 0 ? z.TypeAt[^1] : 0] : (0, false);
        }

        return z.Tail.At(sec);
    }

    /// <summary>A POSIX TZ rule string (RFC 9636 section 3.3): <c>std offset [dst [offset] [,start[/time],end[/time]]]</c>.</summary>
    private sealed class Rule
    {
        private int _std, _dst;                   // seconds east of UTC
        private bool _hasDst;
        private bool _negativeDst;                // daylight time has the smaller offset (Europe/Dublin): reported the other way round
        private (int Kind, int M, int W, int D, int Time) _start, _end;

        internal static Rule? Parse(string s)
        {
            var r = new Rule();
            int p = 0;
            if (!Name(s, ref p) || !Offset(s, ref p, out int std))
            {
                return null;
            }

            r._std = -std;
            if (p >= s.Length)
            {
                return r;
            }

            if (!Name(s, ref p))
            {
                return null;
            }

            r._hasDst = true;
            r._dst = r._std + 3600;
            if (p < s.Length && s[p] != ',')
            {
                if (!Offset(s, ref p, out int dst))
                {
                    return null;
                }

                r._dst = -dst;
            }

            if (p >= s.Length || s[p] != ',' || !Date(s, ref p, out r._start) || p >= s.Length || s[p] != ',' || !Date(s, ref p, out r._end))
            {
                return null;
            }

            r._negativeDst = r._dst < r._std;
            return r;
        }

        private static bool Name(string s, ref int p)
        {
            if (p < s.Length && s[p] == '<')
            {
                int close = s.IndexOf('>', p);
                if (close < 0)
                {
                    return false;
                }

                p = close + 1;
                return true;
            }

            int start = p;
            while (p < s.Length && s[p] is >= 'A' and <= 'Z' or >= 'a' and <= 'z')
            {
                p++;
            }

            return p - start >= 3;
        }

        // [+-]hh[:mm[:ss]] as seconds (the sign is kept as written; POSIX offsets are west-positive).
        private static bool Offset(string s, ref int p, out int seconds)
        {
            seconds = 0;
            int sign = 1;
            if (p < s.Length && s[p] is '+' or '-')
            {
                sign = s[p] == '-' ? -1 : 1;
                p++;
            }

            int[] part = [0, 0, 0];
            for (int i = 0; i < 3; i++)
            {
                int start = p;
                int v = 0;
                while (p < s.Length && s[p] is >= '0' and <= '9')
                {
                    v = (v * 10) + (s[p++] - '0');
                }

                if (p == start)
                {
                    return false;
                }

                part[i] = v;
                if (p < s.Length && s[p] == ':' && i < 2)
                {
                    p++;
                    continue;
                }

                break;
            }

            seconds = sign * ((part[0] * 3600) + (part[1] * 60) + part[2]);
            return true;
        }

        private static bool Date(string s, ref int p, out (int Kind, int M, int W, int D, int Time) d)
        {
            d = (0, 0, 0, 0, 7200);
            p++; // the comma
            if (p < s.Length && s[p] == 'M')
            {
                p++;
                int[] v = new int[3];
                for (int i = 0; i < 3; i++)
                {
                    int start = p;
                    while (p < s.Length && s[p] is >= '0' and <= '9')
                    {
                        v[i] = (v[i] * 10) + (s[p++] - '0');
                    }

                    if (p == start || (i < 2 && (p >= s.Length || s[p] != (i == 0 ? '.' : '.'))))
                    {
                        return false;
                    }

                    if (i < 2)
                    {
                        p++;
                    }
                }

                d = (2, v[0], v[1], v[2], 7200);
            }
            else
            {
                int kind = 0;
                if (p < s.Length && s[p] == 'J')
                {
                    kind = 1;
                    p++;
                }

                int start = p;
                int n = 0;
                while (p < s.Length && s[p] is >= '0' and <= '9')
                {
                    n = (n * 10) + (s[p++] - '0');
                }

                if (p == start)
                {
                    return false;
                }

                d = (kind, 0, 0, n, 7200);
            }

            if (p < s.Length && s[p] == '/')
            {
                p++;
                if (!Offset(s, ref p, out int t))
                {
                    return false;
                }

                d.Time = t;
            }

            return true;
        }

        // Seconds since the epoch, in UTC terms of local clock reading of the date in the given year, before applying an offset.
        private static double LocalSeconds(int year, (int Kind, int M, int W, int D, int Time) d)
        {
            double day;
            if (d.Kind == 2)
            {
                double first = Calendars.Iso.DaysFromCivil(year, d.M, 1);
                int weekday = (int)(((first % 7) + 7 + 4) % 7);   // 1970-01-01 was a Thursday (4)
                int delta = (d.D - weekday + 7) % 7;
                int dom = 1 + delta + ((d.W - 1) * 7);
                int length = (int)(Calendars.Iso.DaysFromCivil(d.M == 12 ? year + 1 : year, d.M == 12 ? 1 : d.M + 1, 1) - first);
                while (dom > length)
                {
                    dom -= 7;
                }

                day = first + dom - 1;
            }
            else
            {
                bool leap = (year % 4 == 0 && year % 100 != 0) || year % 400 == 0;
                int n = d.D;
                if (d.Kind == 1 && leap && n >= 60)
                {
                    n++;   // Jn never counts February 29
                }

                day = Calendars.Iso.DaysFromCivil(year, 1, 1) + (d.Kind == 1 ? n - 1 : n);
            }

            return (day * 86400.0) + d.Time;
        }

        internal (int Offset, bool Dst) At(double sec)
        {
            if (!_hasDst)
            {
                return (_std, false);
            }

            double local = sec + _std;
            int year = (int)Calendars.Iso.CivilFromDays((long)Math.Floor(local / 86400.0)).Year;
            double start = LocalSeconds(year, _start) - _std;     // the clock reads standard time when daylight time starts
            double end = LocalSeconds(year, _end) - _dst;         // and daylight time when it ends
            bool inDst = start < end ? sec >= start && sec < end : !(sec >= end && sec < start);
            // A zone whose daylight time is the smaller offset reports the larger one as daylight, as the table part of the data does.
            return inDst ? (_dst, !_negativeDst) : (_std, _negativeDst);
        }
    }
}
