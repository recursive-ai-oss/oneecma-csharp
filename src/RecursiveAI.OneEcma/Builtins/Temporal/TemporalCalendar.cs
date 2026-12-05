using RecursiveAI.OneEcma.Intl.Calendars;

namespace RecursiveAI.OneEcma;

/// <summary>Calendar fields read from a property bag or a string; null means absent.</summary>
internal sealed class CalFields
{
    internal string? Era;
    internal double? EraYear, Year, Month, Day;
    internal string? MonthCode;
    internal double? Hour, Minute, Second, Millisecond, Microsecond, Nanosecond;
    internal string? Offset;
    internal string? TimeZone;
}

/// <summary>Calendar-specific operations: date arithmetic, difference and field resolution for every supported calendar.</summary>
internal static partial class Temporal
{
    internal static CalendarSystem Cal(string id) => CalendarSystem.Find(id)!;

    /// <summary>CanonicalizeCalendar: the canonical calendar type for a name (case-insensitive), or null when unsupported.</summary>
    internal static string? CanonicalCalendar(string s)
    {
        foreach (char ch in s)
            if (!(ch is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '-')) return null;
        return CalendarSystem.Find(s)?.Id;
    }

    internal static CalendarDate ToCalendarDate(string cal, IsoDate d) => Cal(cal).FromEpochDays(EpochDays(d));

    internal static bool IsIso(string cal) => cal == "iso8601";

    // ---- date addition ---------------------------------------------------------------------------------

    /// <summary>CalendarDateAdd with years, months, weeks and days given as integral doubles.</summary>
    internal static IsoDate DateAdd(string calendar, IsoDate d, double years, double months, double weeks, double days, Overflow overflow)
    {
        CalendarSystem cal = Cal(calendar);
        if (Math.Abs(years) > 1e7 || Math.Abs(months) > 1e11 || Math.Abs(weeks) > 1e11 || Math.Abs(days) > 1e12)
            throw Errors.Range("Date arithmetic out of range: the result is outside the range of valid dates");
        IsoDate result;
        if (IsIso(calendar))
        {
            long totalMonths = (long)d.Year * 12 + (d.Month - 1) + (long)years * 12 + (long)months;
            long y = Floor.Div(totalMonths, 12);
            int m = (int)Floor.Mod(totalMonths, 12) + 1;
            if (y < -400000 || y > 400000) throw Errors.Range("Date arithmetic out of range: the result is outside the range of valid dates");
            int dim = DaysInMonth((int)y, m), day = d.Day;
            if (day > dim)
            {
                if (overflow == Overflow.Reject) throw Errors.Range($"Date arithmetic produced an invalid date: day {day} does not exist in {y}-{m:00}");
                day = dim;
            }

            result = AddDays(new IsoDate((int)y, m, day), (long)days + 7 * (long)weeks);
        }
        else
        {
            CalendarDate parts = cal.FromEpochDays(EpochDays(d));
            int y0 = checked((int)(parts.Year + (long)years));
            string code = parts.MonthCode;
            if (!cal.TryMonthOfCode(y0, code, out int m0))
            {
                if (overflow == Overflow.Reject) throw Errors.Range($"Date arithmetic produced an invalid date: month {code} does not exist in year {y0}");
                cal.TryMonthOfCode(y0, cal.ConstrainMonthCode(code), out m0);
            }

            if (!Balance(cal, y0, (long)m0 + (long)months + 1, 0, out int ey, out int em, out int ed)) throw Errors.Range("Date arithmetic out of range");
            int regulated = parts.Day;
            if (regulated > ed)
            {
                if (overflow == Overflow.Reject) throw Errors.Range($"Date arithmetic produced an invalid date: day {parts.Day} does not exist in the target month");
                regulated = ed;
            }

            if (!Balance(cal, ey, em, regulated + 7 * (long)weeks + (long)days, out int by, out int bm, out int bd)) throw Errors.Range("Date arithmetic out of range");
            if (!cal.TryToEpochDays(by, bm, bd, out long epoch)) throw Errors.Range("Date arithmetic out of range");
            result = FromEpochDays(epoch);
        }

        if (!DateWithinLimits(result)) throw Errors.Range("Date arithmetic out of range: the result is outside the range of valid dates (-271821-04-19 to +275760-09-13)");
        return result;
    }

    // ---- date difference -------------------------------------------------------------------------------

    private static bool CompareSurpassesMonthCode(int sign, int year, string code, int day, CalendarDate t)
    {
        if (year != t.Year) { if (sign * (long)(year - t.Year) > 0) return true; }
        else if (code != t.MonthCode)
        {
            int c = string.CompareOrdinal(code, t.MonthCode);
            if (sign > 0 ? c > 0 : c < 0) return true;
        }
        else if (day != t.Day && sign * (day - t.Day) > 0) return true;
        return false;
    }

    private static bool CompareSurpassesMonth(int sign, int year, int month, int day, CalendarDate t)
    {
        if (year != t.Year) { if (sign * (long)(year - t.Year) > 0) return true; }
        else if (month != t.Month) { if (sign * (month - t.Month) > 0) return true; }
        else if (day != t.Day && sign * (day - t.Day) > 0) return true;
        return false;
    }

    private static bool DateSurpasses(CalendarSystem cal, bool iso, int sign, CalendarDate parts, CalendarDate target, long years, long months, long weeks, long days)
    {
        int y0 = (int)(parts.Year + years);
        if (CompareSurpassesMonthCode(sign, y0, parts.MonthCode, parts.Day, target)) return true;
        int m0;
        if (iso) m0 = parts.Month;
        else if (!cal.TryMonthOfCode(y0, parts.MonthCode, out m0)) cal.TryMonthOfCode(y0, cal.ConstrainMonthCode(parts.MonthCode), out m0);
        if (!Balance(cal, y0, (long)m0 + months, 1, out int ay, out int am, out _)) return true;
        if (CompareSurpassesMonth(sign, ay, am, parts.Day, target)) return true;
        if (weeks == 0 && days == 0) return false;
        if (!Balance(cal, ay, am + 1, 0, out int ey, out int em, out int ed)) return true;
        int reg = Math.Min(parts.Day, ed);
        if (!Balance(cal, ey, em, reg + 7 * weeks + days, out int by, out int bm, out int bd)) return true;
        return CompareSurpassesMonth(sign, by, bm, bd, target);
    }

    /// <summary>
    /// Balances a date through the calendar, charging fuel first: calendars with a variable number of months per year walk the years one by one,
    /// so a huge month count must cost steps rather than run free.
    /// </summary>
    private static bool Balance(CalendarSystem cal, int year, long month, long day, out int ry, out int rm, out int rd)
    {
        long units = cal.FixedMonthsPerYear is null ? Math.Min(Math.Abs(month) >> 2, 4_000_000) : 0;
        Agent.Current.Charge(16 + units);
        return cal.TryBalance(year, month, day, out ry, out rm, out rd);
    }

    /// <summary>The largest magnitude n (stepping by sign) for which the date addition does not surpass the target; gallops then bisects.</summary>
    private static long Largest(int sign, long upperHint, Func<long, bool> surpasses)
    {
        // surpasses(n) is monotone in n. Find the last n with surpasses false.
        long lo = 0, hi = 1;
        while (hi <= upperHint && !surpasses(hi * sign)) { lo = hi; hi *= 2; }
        if (hi > upperHint) { hi = upperHint + 1; if (lo >= hi) return lo; if (!surpasses(upperHint * sign)) return upperHint; }
        while (hi - lo > 1)
        {
            long mid = lo + (hi - lo) / 2;
            if (surpasses(mid * sign)) hi = mid; else lo = mid;
        }

        return lo;
    }

    /// <summary>CalendarDateUntil: the date duration from one to two with no unit larger than largestUnit.</summary>
    internal static (double Years, double Months, double Weeks, double Days) DateUntil(string calendar, IsoDate one, IsoDate two, TUnit largest)
    {
        int cmp = CompareDate(one, two);
        if (cmp == 0) return default;
        bool iso = IsIso(calendar);
        int sign = -cmp;
        CalendarSystem cal = Cal(calendar);
        CalendarDate parts = cal.FromEpochDays(EpochDays(one)), target = cal.FromEpochDays(EpochDays(two));
        long years = 0, months = 0, weeks = 0;
        if (largest == TUnit.Year)
            years = sign * Largest(sign, 600000, n => DateSurpasses(cal, iso, sign, parts, target, n, 0, 0, 0));
        if (largest is TUnit.Year or TUnit.Month)
        {
            long hint = Math.Abs(EpochDays(two) - EpochDays(one)) / 28 + 2;
            months = sign * Largest(sign, hint, n => DateSurpasses(cal, iso, sign, parts, target, years, n, 0, 0));
        }

        if (largest == TUnit.Week)
        {
            long hint = Math.Abs(EpochDays(two) - EpochDays(one)) / 7 + 2;
            weeks = sign * Largest(sign, hint, n => DateSurpasses(cal, iso, sign, parts, target, years, months, n, 0));
        }

        long dayHint = Math.Abs(EpochDays(two) - EpochDays(one)) + 2;
        long days = sign * Largest(sign, dayHint, n => DateSurpasses(cal, iso, sign, parts, target, years, months, weeks, n));
        return (years, months, weeks, days);
    }

    // ---- fields ----------------------------------------------------------------------------------------

    /// <summary>The era and era-year property names are read when the calendar uses eras and year is asked for.</summary>
    internal static bool CalendarHasEras(string calendar) => !IsIso(calendar) && Cal(calendar).SupportsEras;

    /// <summary>ToMonthCode: a string of the form Mnn or MnnL.</summary>
    internal static string ToMonthCode(JsValue v)
    {
        JsValue p = Ops.ToPrimitive(v, "string");
        if (!p.IsString) throw Errors.Type($"Invalid monthCode: {Show(p)} (must be a string)");
        string s = p.AsString;
        if (!MonthCodes.TryParse(s, out int n, out bool leap) || (n == 0 && !leap) )
            throw Errors.Range($"Invalid monthCode \"{s}\": expected a code such as \"M01\" or \"M05L\"");
        return s;
    }

    /// <summary>
    /// PrepareCalendarFields: reads the named properties in alphabetical order, converting each. When <paramref name="required"/> is null the
    /// object must supply at least one field (partial); otherwise every name in it must be present.
    /// </summary>
    internal static CalFields PrepareFields(string calendar, JsObject item, string[] calendarNames, string[] otherNames, string[]? required, bool allowPartial = false)
    {
        var names = new List<string>(calendarNames);
        if (CalendarHasEras(calendar) && Array.IndexOf(calendarNames, "year") >= 0) { names.Add("era"); names.Add("eraYear"); }
        names.AddRange(otherNames);
        names.Sort(string.CompareOrdinal);
        var r = new CalFields();
        bool any = false;
        foreach (string name in names)
        {
            JsValue v = item.Get(name);
            if (v.IsUndefined)
            {
                if (required is not null && Array.IndexOf(required, name) >= 0) throw Errors.Type($"Missing required property \"{name}\"");
                continue;
            }

            any = true;
            switch (name)
            {
                case "era": r.Era = Ops.ToStr(v); break;
                case "eraYear": r.EraYear = ToIntegerWithTruncation(v, "eraYear"); break;
                case "year": r.Year = ToIntegerWithTruncation(v, "year"); break;
                case "month": r.Month = ToPositiveInteger(v, "month"); break;
                case "monthCode": r.MonthCode = ToMonthCode(v); break;
                case "day": r.Day = ToPositiveInteger(v, "day"); break;
                case "hour": r.Hour = ToIntegerWithTruncation(v, "hour"); break;
                case "minute": r.Minute = ToIntegerWithTruncation(v, "minute"); break;
                case "second": r.Second = ToIntegerWithTruncation(v, "second"); break;
                case "millisecond": r.Millisecond = ToIntegerWithTruncation(v, "millisecond"); break;
                case "microsecond": r.Microsecond = ToIntegerWithTruncation(v, "microsecond"); break;
                case "nanosecond": r.Nanosecond = ToIntegerWithTruncation(v, "nanosecond"); break;
                case "offset": r.Offset = ToOffsetString(v); break;
                case "timeZone": r.TimeZone = ToTimeZoneIdentifier(v); break;
            }
        }

        if (required is null && !any && !allowPartial) throw Errors.Type("The object must have at least one of the date or time properties");
        return r;
    }

    internal static readonly string[] DateFieldNames = ["year", "month", "monthCode", "day"];
    internal static readonly string[] TimeFieldNames = ["hour", "minute", "second", "millisecond", "microsecond", "nanosecond"];

    /// <summary>CalendarResolveFields for a date, year-month or month-day: merges era/eraYear into year and checks month against monthCode.</summary>
    internal static void ResolveFields(string calendar, CalFields f, string type)
    {
        if (IsIso(calendar))
        {
            // CalendarResolveFields for the ISO calendar: missing fields are TypeErrors, bad month codes RangeErrors.
            if (type != "month-day" && f.Year is null) throw Errors.Type("Missing required property \"year\"");
            if (type != "year-month" && f.Day is null) throw Errors.Type("Missing required property \"day\"");
            if (f.Month is null && f.MonthCode is null) throw Errors.Type("Missing required property \"month\" (or \"monthCode\")");
            if (f.MonthCode is { } isoCode)
            {
                if (!MonthCodes.TryParse(isoCode, out int isoMonth, out bool isoLeap) || isoLeap || isoMonth is < 1 or > 12)
                    throw Errors.Range($"Invalid monthCode \"{isoCode}\" for the iso8601 calendar");
                if (f.Month is { } given && given != isoMonth) throw Errors.Range($"The month {given} does not match monthCode \"{isoCode}\"");
                f.Month = isoMonth;
            }

            return;
        }

        bool eras = CalendarHasEras(calendar);
        CalendarSystem cal = Cal(calendar);
        bool needsYear = type != "month-day" || f.MonthCode is null || f.Month is not null;
        bool needsDay = type != "year-month";
        if (!eras)
        {
            if (needsYear && f.Year is null) throw Errors.Type("Missing required property \"year\"");
        }
        else
        {
            if ((f.Era is null) != (f.EraYear is null)) throw Errors.Type("The properties \"era\" and \"eraYear\" must be given together");
            if (needsYear && f.Year is null && f.Era is null) throw Errors.Type("Missing required property \"year\" (or \"era\" and \"eraYear\")");
        }

        if (needsDay && f.Day is null) throw Errors.Type("Missing required property \"day\"");
        if (f.Month is null && f.MonthCode is null) throw Errors.Type("Missing required property \"month\" (or \"monthCode\")");
        if (eras && f.EraYear is { } ey)
        {
            string? era = cal.CanonicalEra(f.Era!) ?? throw Errors.Range($"Invalid era \"{f.Era}\" for the {calendar} calendar");
            double ay = cal.YearForEra(era, (int)Math.Clamp(ey, -2e9, 2e9));
            if (f.Year is { } y && y != ay) throw Errors.Range($"The year {y} does not match era \"{f.Era}\" year {ey}");
            f.Year = ay; f.Era = null; f.EraYear = null;
        }

        if (f.MonthCode is { } code)
        {
            if (!cal.IsValidMonthCode(code)) throw Errors.Range($"Invalid monthCode \"{code}\" for the {calendar} calendar");
            if (f.Year is { } y2 && Math.Abs(y2) < 1e8)
            {
                int yi = (int)y2;
                string effective = cal.TryMonthOfCode(yi, code, out _) ? code : cal.ConstrainMonthCode(code);
                cal.TryMonthOfCode(yi, effective, out int month);
                if (f.Month is { } m && m != month) throw Errors.Range($"The month {m} does not match monthCode \"{code}\"");
                f.Month = month;
            }
        }
    }

    internal static readonly string[] YearMonthFieldNames = ["year", "month", "monthCode"];

    /// <summary>CalendarDateFromFields.</summary>
    internal static IsoDate CalendarDateFromFields(string calendar, CalFields f, Overflow overflow)
    {
        ResolveFields(calendar, f, "date");
        IsoDate d = FieldsToIsoDate(calendar, f, overflow);
        if (!DateWithinLimits(d)) throw Errors.Range("Date out of range: the result is outside the range of valid dates (-271821-04-19 to +275760-09-13)");
        return d;
    }

    /// <summary>CalendarYearMonthFromFields: the reference date is the first day of the month.</summary>
    internal static IsoDate CalendarYearMonthFromFields(string calendar, CalFields f, Overflow overflow)
    {
        f.Day = 1;
        ResolveFields(calendar, f, "year-month");
        IsoDate d = FieldsToIsoDate(calendar, f, overflow);
        if (!YearMonthWithinLimits(d.Year, d.Month)) throw Errors.Range("Invalid year-month: outside the range of valid dates");
        return d;
    }

    /// <summary>CalendarDateToISO: validates the resolved fields in the calendar and converts to an ISO date.</summary>
    internal static IsoDate FieldsToIsoDate(string calendar, CalFields f, Overflow overflow)
    {
        CalendarSystem cal = Cal(calendar);
        if (f.Year is not { } yd || Math.Abs(yd) > 1e8) throw Errors.Range("Date out of range: the year is outside the range of valid dates");
        int year = (int)yd;
        int month;
        if (f.MonthCode is { } code)
        {
            if (!cal.TryMonthOfCode(year, code, out month))
            {
                if (overflow == Overflow.Reject) throw Errors.Range($"Invalid monthCode \"{code}\": the month does not exist in year {year}");
                cal.TryMonthOfCode(year, cal.ConstrainMonthCode(code), out month);
            }
        }
        else month = (int)Math.Min(f.Month!.Value, 1e9);

        int monthsInYear = cal.MonthsInYear(year);
        if (month > monthsInYear)
        {
            if (overflow == Overflow.Reject) throw Errors.Range($"Invalid month {month}: the year has {monthsInYear} months");
            month = monthsInYear;
        }

        if (month < 1) throw Errors.Range($"Invalid month {month}");
        int dim = cal.DaysInMonth(year, month);
        double dd = f.Day ?? 1;
        int day;
        if (dd > dim)
        {
            if (overflow == Overflow.Reject) throw Errors.Range($"Invalid day {dd}: the month has {dim} days");
            day = dim;
        }
        else day = (int)dd;
        if (!cal.TryToEpochDays(year, month, day, out long epoch)) throw Errors.Range("Date out of range");
        IsoDate result = FromEpochDays(epoch);
        return result;
    }
}
