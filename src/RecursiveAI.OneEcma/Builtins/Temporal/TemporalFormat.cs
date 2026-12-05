using RecursiveAI.OneEcma.Intl.Calendars;
using System.Globalization;
using System.Text;

namespace RecursiveAI.OneEcma;

internal sealed class JsInstant(JsObject? proto, Int128 ns) : JsObject(proto)
{
    internal readonly Int128 Ns = ns;
}

internal sealed class JsPlainDate(JsObject? proto, IsoDate date, string calendar) : JsObject(proto)
{
    internal readonly IsoDate Date = date;
    internal readonly string Calendar = calendar;
}

internal sealed class JsPlainTime(JsObject? proto, IsoTime time) : JsObject(proto)
{
    internal readonly IsoTime Time = time;
}

internal sealed class JsPlainDateTime(JsObject? proto, IsoDateTime dt, string calendar) : JsObject(proto)
{
    internal readonly IsoDateTime DateTime = dt;
    internal readonly string Calendar = calendar;
}

internal sealed class JsPlainYearMonth(JsObject? proto, IsoDate date, string calendar) : JsObject(proto)
{
    internal readonly IsoDate Date = date; // the reference day lives here
    internal readonly string Calendar = calendar;
}

internal sealed class JsPlainMonthDay(JsObject? proto, IsoDate date, string calendar) : JsObject(proto)
{
    internal readonly IsoDate Date = date; // the reference year lives here
    internal readonly string Calendar = calendar;
}

internal sealed class JsZonedDateTime(JsObject? proto, Int128 ns, string zone, string calendar) : JsObject(proto)
{
    internal readonly Int128 Ns = ns;
    internal readonly string Zone = zone;
    internal readonly string Calendar = calendar;
}

internal sealed class JsDuration(JsObject? proto, Dur d) : JsObject(proto)
{
    internal readonly Dur Value = d;
}

/// <summary>Formatting of Temporal values as ISO 8601 / RFC 9557 strings.</summary>
internal static partial class Temporal
{
    private static string P(long v, int w) => v.ToString(new string('0', w), NumberFormatInfo.InvariantInfo);

    internal static string PadYear(int y) => y is >= 0 and <= 9999 ? P(y, 4) : (y < 0 ? "-" : "+") + P(Math.Abs((long)y), 6);

    internal static string DateString(IsoDate d) => PadYear(d.Year) + "-" + P(d.Month, 2) + "-" + P(d.Day, 2);

    /// <summary>TimeRecordToString: precision is -1 (auto), -2 (minute) or 0..9 digits.</summary>
    internal static string TimeString(IsoTime t, int precision)
    {
        string r = P(t.Hour, 2) + ":" + P(t.Minute, 2);
        if (precision == -2) return r;
        r += ":" + P(t.Second, 2);
        long frac = t.Millisecond * 1_000_000L + t.Microsecond * 1000L + t.Nanosecond;
        if (precision == -1)
        {
            if (frac == 0) return r;
            return r + "." + P(frac, 9).TrimEnd('0');
        }

        if (precision == 0) return r;
        return r + "." + P(frac, 9)[..precision];
    }

    internal static string CalendarAnnotation(string calendar, ShowCalendar show)
    {
        if (show == ShowCalendar.Never) return "";
        if (show == ShowCalendar.Auto && IsIso(calendar)) return "";
        return "[" + (show == ShowCalendar.Critical ? "!" : "") + "u-ca=" + calendar + "]";
    }

    internal static string DateTimeToString(IsoDateTime dt, string calendar, int precision, ShowCalendar show) =>
        DateString(dt.Date) + "T" + TimeString(dt.Time, precision) + CalendarAnnotation(calendar, show);

    internal static string DurationToString(Dur d, int precision)
    {
        int sign = DurationSign(d);
        var sb = new StringBuilder();
        if (sign < 0) sb.Append('-');
        sb.Append('P');
        void Part(double v, char u) { if (v != 0) sb.Append(NumStr(Math.Abs(v))).Append(u); }
        Part(d.Years, 'Y'); Part(d.Months, 'M'); Part(d.Weeks, 'W'); Part(d.Days, 'D');
        var time = new StringBuilder();
        void TPart(double v, char u) { if (v != 0) time.Append(NumStr(Math.Abs(v))).Append(u); }
        TPart(d.Hours, 'H'); TPart(d.Minutes, 'M');
        Int128 subSeconds = Int128.Abs(ToInt128(d.Milliseconds)) * 1_000_000 + Int128.Abs(ToInt128(d.Microseconds)) * 1000 + Int128.Abs(ToInt128(d.Nanoseconds));
        Int128 seconds = Int128.Abs(ToInt128(d.Seconds)) + subSeconds / 1_000_000_000;
        subSeconds %= 1_000_000_000;
        bool zeroSeconds = d.Seconds == 0 && d.Milliseconds == 0 && d.Microseconds == 0 && d.Nanoseconds == 0;
        if (!zeroSeconds || precision != -1)
        {
            string frac = precision == -1 ? (subSeconds == 0 ? "" : "." + P((long)subSeconds, 9).TrimEnd('0')) : precision == 0 ? "" : "." + P((long)subSeconds, 9)[..precision];
            time.Append(seconds.ToString(NumberFormatInfo.InvariantInfo)).Append(frac).Append('S');
        }

        if (time.Length > 0) sb.Append('T').Append(time);
        if (sb.Length == (sign < 0 ? 2 : 1) ) sb.Append("T0S");
        return sb.ToString();
    }

    private static string NumStr(double v) => v < 9e15 ? ((long)v).ToString(NumberFormatInfo.InvariantInfo) : ((Int128)v).ToString(NumberFormatInfo.InvariantInfo);

    internal static string ZonedToString(Int128 ns, string zone, string calendar, int precision, ShowCalendar show, bool showOffset, string showZone)
    {
        long offset = ZoneOffsetNs(zone, ns);
        IsoDateTime dt = DateTimeFromNs(ns + offset);
        var sb = new StringBuilder(DateString(dt.Date)).Append('T').Append(TimeString(dt.Time, precision));
        if (showOffset) sb.Append(FormatOffsetRounded(offset));
        if (showZone != "never") sb.Append('[').Append(showZone == "critical" ? "!" : "").Append(zone).Append(']');
        sb.Append(CalendarAnnotation(calendar, show));
        return sb.ToString();
    }

    internal static string InstantToString(Int128 ns, string? zone, int precision)
    {
        long offset = zone is null ? 0 : ZoneOffsetNs(zone, ns);
        IsoDateTime dt = DateTimeFromNs(ns + offset);
        return DateString(dt.Date) + "T" + TimeString(dt.Time, precision) + (zone is null ? "Z" : FormatOffsetRounded(offset));
    }
}
