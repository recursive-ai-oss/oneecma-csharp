namespace RecursiveAI.OneEcma.Intl.Calendars;

/// <summary>
/// One calendar date in a calendar system: ordinal month, month code, era and the derived counts
/// (ECMA-402 era and monthCode proposal, "Calendar Date Records").
/// </summary>
internal readonly record struct CalendarDate(
    int Year, int Month, string MonthCode, int Day,
    string? Era, int? EraYear,
    int DayOfWeek, int DayOfYear, int DaysInMonth, int DaysInYear, int MonthsInYear, bool InLeapYear);

/// <summary>
/// A calendar system that converts between epoch days (days since 1970-01-01 in the proleptic Gregorian
/// calendar, so ISO 8601 dates) and calendar years, months and days. Every calendar is proleptic: its
/// current rules are extended indefinitely in both directions.
/// </summary>
/// <remarks>
/// Years are the arithmetic years of the era and monthCode proposal (Table 4), which can be zero or
/// negative; ordinal months are 1-based positions within the year, so they shift in years with a leap month.
/// </remarks>
internal abstract class CalendarSystem
{
    private static readonly Dictionary<string, CalendarSystem> ById = Build();

    /// <summary>The calendar types of ECMA-402 Table 1 plus iso8601, canonical, sorted by code unit order.</summary>
    internal static IReadOnlyList<string> Ids { get; } = ById.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray();

    /// <summary>Finds a calendar by canonical type or alias (<c>islamicc</c>, <c>ethiopic-amete-alem</c>), case-insensitively.</summary>
    internal static CalendarSystem? Find(string id)
    {
        string lower = AsciiLower(id);
        if (lower == "islamicc") lower = "islamic-civil";
        else if (lower == "ethiopic-amete-alem") lower = "ethioaa";
        return ById.TryGetValue(lower, out CalendarSystem? c) ? c : null;
    }

    /// <summary>The canonical calendar type, e.g. <c>islamic-civil</c>.</summary>
    internal abstract string Id { get; }

    /// <summary>Whether dates have eras (ECMA-402 CalendarSupportsEra).</summary>
    internal virtual bool SupportsEras => true;

    /// <summary>Whether an era starts partway through a year (CalendarHasMidYearEras).</summary>
    internal virtual bool HasMidYearEras => false;

    /// <summary>The first epoch day of an arithmetic year.</summary>
    internal abstract long YearStart(int year);

    /// <summary>The number of months in every year, or null when it varies (leap months).</summary>
    internal virtual int? FixedMonthsPerYear => 12;

    /// <summary>The number of months in an arithmetic year.</summary>
    internal abstract int MonthsInYear(int year);

    /// <summary>The number of days in an ordinal month; <paramref name="month"/> must be in 1..MonthsInYear.</summary>
    internal abstract int DaysInMonth(int year, int month);

    /// <summary>A starting guess for the year containing an epoch day; <see cref="YearOf"/> corrects it.</summary>
    protected abstract int EstimateYear(long epochDays);

    /// <summary>Whether the year has more days (or months) than a common year.</summary>
    internal abstract bool IsLeapYear(int year);

    /// <summary>The era and era year of a date, or nulls for calendars without eras.</summary>
    internal virtual (string? Era, int? EraYear) EraOf(int year, long epochDays) => (null, null);

    /// <summary>Canonicalizes an era name or alias for this calendar (CanonicalizeEraInCalendar), or null.</summary>
    internal virtual string? CanonicalEra(string era) => null;

    /// <summary>The arithmetic year for an era and era year (CalendarDateArithmeticYearForEraYear); <paramref name="era"/> must be canonical.</summary>
    internal virtual int YearForEra(string era, int eraYear) => eraYear;

    /// <summary>The month code of an ordinal month: <c>M01</c>…<c>M13</c>, or <c>M05L</c> for a leap month.</summary>
    internal virtual string MonthCodeOf(int year, int month) => MonthCodes.Common(month);

    /// <summary>The ordinal month of a month code in a year, or false when the year has no such month.</summary>
    internal virtual bool TryMonthOfCode(int year, string monthCode, out int month)
    {
        month = 0;
        if (!MonthCodes.TryParse(monthCode, out int n, out bool leap) || leap || n < 1 || n > MonthsInYear(year)) return false;
        month = n;
        return true;
    }

    /// <summary>Whether the month code can occur in some year of this calendar (IsValidMonthCodeForCalendar).</summary>
    internal virtual bool IsValidMonthCode(string monthCode) =>
        MonthCodes.TryParse(monthCode, out int n, out bool leap) && !leap && n >= 1 && n <= 12;

    /// <summary>The month a leap month code falls back to when the year lacks it (ConstrainMonthCode with constrain).</summary>
    internal virtual string ConstrainMonthCode(string monthCode) => monthCode;

    /// <summary>The largest day count the month named by a month code ever has, over all years.</summary>
    internal virtual int MaxDaysInMonthCode(string monthCode)
    {
        return MonthCodes.TryParse(monthCode, out int n, out _) ? MaxCommonMonthDays(n) : 31;
    }

    /// <summary>Maximum length of common month number <paramref name="n"/> across all years.</summary>
    protected virtual int MaxCommonMonthDays(int n) => 31;

    /// <summary>Finds the arithmetic year containing an epoch day.</summary>
    internal int YearOf(long epochDays)
    {
        long y = EstimateYear(epochDays);
        y = Math.Clamp(y, -2_000_000_000L, 2_000_000_000L);
        int year = (int)y;
        for (int guard = 0; guard < 8 && YearStart(year) > epochDays; guard++) year--;
        for (int guard = 0; guard < 8 && YearStart(year + 1) <= epochDays; guard++) year++;
        return year;
    }

    /// <summary>The epoch day of the first day of an ordinal month.</summary>
    internal virtual long MonthStart(int year, int month)
    {
        long d = YearStart(year);
        for (int m = 1; m < month; m++) d += DaysInMonth(year, m);
        return d;
    }

    /// <summary>The number of days in an arithmetic year.</summary>
    internal virtual int DaysInYear(int year) => (int)(YearStart(year + 1) - YearStart(year));

    /// <summary>Converts an epoch day (days since 1970-01-01) to a calendar date.</summary>
    internal CalendarDate FromEpochDays(long epochDays)
    {
        int year = YearOf(epochDays);
        long start = YearStart(year);
        int months = MonthsInYear(year);
        long monthStart = start;
        int month = 1;
        int dim = DaysInMonth(year, 1);
        while (month < months && epochDays >= monthStart + dim)
        {
            monthStart += dim;
            month++;
            dim = DaysInMonth(year, month);
        }
        (string? era, int? eraYear) = EraOf(year, epochDays);
        return new CalendarDate(
            year, month, MonthCodeOf(year, month), (int)(epochDays - monthStart) + 1,
            era, eraYear,
            (int)Floor.Mod(epochDays + 3, 7) + 1, (int)(epochDays - start) + 1, dim, DaysInYear(year), months, IsLeapYear(year));
    }

    /// <summary>Converts a valid calendar date to an epoch day; false when the month or day is out of range for the year.</summary>
    internal bool TryToEpochDays(int year, int month, int day, out long epochDays)
    {
        epochDays = 0;
        if (month < 1 || month > MonthsInYear(year) || day < 1 || day > DaysInMonth(year, month)) return false;
        epochDays = MonthStart(year, month) + day - 1;
        return true;
    }

    /// <summary>
    /// Normalizes a year, a possibly out-of-range ordinal month and day into valid values by carrying into the
    /// next higher unit (ECMA-402 BalanceNonISODate). Loops are bounded by <paramref name="maxSteps"/>; false when exceeded.
    /// </summary>
    internal bool TryBalance(int year, long month, long day, out int ry, out int rm, out int rd, long maxSteps = 4_000_000)
    {
        ry = year; rm = 0; rd = 0;
        long steps = 0;
        if (FixedMonthsPerYear is int fixedMonths && month is < 4_000_000_000_000L and > -4_000_000_000_000L)
        {
            long total = Floor.Div(month - 1, fixedMonths);
            if (year + total is > 1_000_000_000L or < -1_000_000_000L) return false;
            ry = (int)(year + total);
            month = Floor.Mod(month - 1, fixedMonths) + 1;
        }
        int monthsInYear = MonthsInYear(ry);
        while (month <= 0)
        {
            if (++steps > maxSteps) return false;
            ry--;
            monthsInYear = MonthsInYear(ry);
            month += monthsInYear;
        }
        while (month > monthsInYear)
        {
            if (++steps > maxSteps) return false;
            month -= monthsInYear;
            ry++;
            monthsInYear = MonthsInYear(ry);
        }
        int daysInMonth = DaysInMonth(ry, (int)month);
        // Whole-year jumps keep very large day counts from walking month by month.
        if (day > 400 || day < -400)
        {
            long start = MonthStart(ry, (int)month) + day - 1;
            CalendarDate d = FromEpochDays(start);
            ry = d.Year; rm = d.Month; rd = d.Day;
            return true;
        }
        while (day <= 0)
        {
            if (++steps > maxSteps) return false;
            month--;
            if (month == 0)
            {
                ry--;
                monthsInYear = MonthsInYear(ry);
                month = monthsInYear;
            }
            daysInMonth = DaysInMonth(ry, (int)month);
            day += daysInMonth;
        }
        while (day > daysInMonth)
        {
            if (++steps > maxSteps) return false;
            day -= daysInMonth;
            month++;
            if (month > monthsInYear)
            {
                ry++;
                monthsInYear = MonthsInYear(ry);
                month = 1;
            }
            daysInMonth = DaysInMonth(ry, (int)month);
        }
        rm = (int)month; rd = (int)day;
        return true;
    }

    /// <summary>
    /// The reference ISO date for a month code and day without a year (ECMA-402 NonISOMonthDayToISOReferenceDate):
    /// the latest matching date from 1900-01-01 to 1972-12-31, else the earliest from 1973-01-01 to 2035-12-31.
    /// </summary>
    internal virtual bool TryMonthDayReference(string monthCode, int day, out long epochDays)
    {
        long lo = Iso.DaysFromCivil(1900, 1, 1), mid = Iso.DaysFromCivil(1972, 12, 31), hi = Iso.DaysFromCivil(2035, 12, 31);
        epochDays = 0;
        int firstYear = YearOf(lo), lastEarly = YearOf(mid), lastLate = YearOf(hi);
        for (int y = lastEarly; y >= firstYear; y--)
            if (TryFind(y, out epochDays) && epochDays >= lo && epochDays <= mid) return true;
        long lateStart = mid + 1;
        for (int y = YearOf(lateStart); y <= lastLate; y++)
            if (TryFind(y, out epochDays) && epochDays >= lateStart && epochDays <= hi) return true;
        return false;

        bool TryFind(int y, out long days)
        {
            days = 0;
            if (!TryMonthOfCode(y, monthCode, out int m) || day > DaysInMonth(y, m)) return false;
            return TryToEpochDays(y, m, day, out days);
        }
    }

    private static Dictionary<string, CalendarSystem> Build()
    {
        CalendarSystem[] all =
        [
            new GregorianFamily("iso8601", 0, eras: EraStyle.None),
            new GregorianFamily("gregory", 0, eras: EraStyle.Gregory),
            new GregorianFamily("buddhist", -543, eras: EraStyle.Buddhist),
            new GregorianFamily("roc", 1911, eras: EraStyle.Roc),
            new JapaneseCalendar(),
            new CopticFamily("coptic"),
            new CopticFamily("ethiopic"),
            new CopticFamily("ethioaa"),
            new IndianCalendar(),
            new PersianCalendar(),
            new IslamicCalendar("islamic-civil"),
            new IslamicCalendar("islamic-tbla"),
            new IslamicCalendar("islamic-umalqura"),
            new HebrewCalendar(),
            new ChineseCalendar("chinese"),
            new ChineseCalendar("dangi"),
        ];
        return all.ToDictionary(c => c.Id, StringComparer.Ordinal);
    }

    private static string AsciiLower(string s)
    {
        char[]? buf = null;
        for (int i = 0; i < s.Length; i++)
            if (s[i] is >= 'A' and <= 'Z') { buf ??= s.ToCharArray(); buf[i] = (char)(s[i] + 32); }
        return buf is null ? s : new string(buf);
    }
}

/// <summary>Floor division and modulo on integers (rounding toward negative infinity).</summary>
internal static class Floor
{
    internal static long Div(long a, long b) { long q = a / b; return (a % b != 0 && ((a < 0) != (b < 0))) ? q - 1 : q; }
    internal static long Mod(long a, long b) { long r = a % b; return (r != 0 && ((r < 0) != (b < 0))) ? r + b : r; }
}

/// <summary>Month code helpers (ECMA-262 ParseMonthCode and CreateMonthCode).</summary>
internal static class MonthCodes
{
    private static readonly string[] Codes = ["M00", "M01", "M02", "M03", "M04", "M05", "M06", "M07", "M08", "M09", "M10", "M11", "M12", "M13"];

    internal static string Common(int month) => Codes[month];

    internal static string Create(int number, bool leap) => leap ? Codes[number] + "L" : Codes[number];

    /// <summary>Parses <c>Mnn</c> or <c>MnnL</c>; false for any other string.</summary>
    internal static bool TryParse(string code, out int number, out bool leap)
    {
        number = 0; leap = false;
        if (code.Length is not (3 or 4) || code[0] != 'M' || code[1] is < '0' or > '9' || code[2] is < '0' or > '9') return false;
        if (code.Length == 4) { if (code[3] != 'L') return false; leap = true; }
        number = (code[1] - '0') * 10 + (code[2] - '0');
        return true;
    }
}

/// <summary>Proleptic Gregorian arithmetic on epoch days.</summary>
internal static class Iso
{
    /// <summary>Days since 1970-01-01 of a proleptic Gregorian date.</summary>
    internal static long DaysFromCivil(long y, int m, int d)
    {
        y -= m <= 2 ? 1 : 0;
        long era = Floor.Div(y, 400);
        long yoe = y - era * 400;
        long doy = (153 * (m + (m > 2 ? -3 : 9)) + 2) / 5 + d - 1;
        long doe = yoe * 365 + yoe / 4 - yoe / 100 + doy;
        return era * 146097 + doe - 719468;
    }

    /// <summary>The proleptic Gregorian date of an epoch day.</summary>
    internal static (long Year, int Month, int Day) CivilFromDays(long z)
    {
        z += 719468;
        long era = Floor.Div(z, 146097);
        long doe = z - era * 146097;
        long yoe = (doe - doe / 1460 + doe / 36524 - doe / 146096) / 365;
        long y = yoe + era * 400;
        long doy = doe - (365 * yoe + yoe / 4 - yoe / 100);
        long mp = (5 * doy + 2) / 153;
        int d = (int)(doy - (153 * mp + 2) / 5 + 1);
        int m = (int)(mp < 10 ? mp + 3 : mp - 9);
        return (y + (m <= 2 ? 1 : 0), m, d);
    }

    internal static bool IsLeap(long y) => y % 4 == 0 && (y % 100 != 0 || y % 400 == 0);
}
