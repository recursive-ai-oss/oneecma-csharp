namespace RecursiveAI.OneEcma.Intl.Calendars;

/// <summary>
/// The Hijri calendars. <c>islamic-civil</c> and <c>islamic-tbla</c> are the tabular calendar (leap years 2, 5, 7,
/// 10, 13, 16, 18, 21, 24, 26 and 29 of a 30-year cycle) with the civil (Friday) and astronomical (Thursday)
/// epochs. <c>islamic-umalqura</c> uses the published Umm al-Qura month lengths for 1300 to 1600 AH and the civil
/// rules outside that range.
/// </summary>
internal sealed class IslamicCalendar(string id) : CalendarSystem
{
    private const long RdToEpochDays = 719163;
    private static readonly object Gate = new();
    private static (long[] Starts, byte[][] Lengths)? s_umalqura;
    private const int UmalquraFirst = UmalquraTable.FirstYear, UmalquraLast = UmalquraTable.LastYear;

    internal override string Id => id;
    private long Epoch => (id == "islamic-tbla" ? 227014L : 227015L) - RdToEpochDays;

    private static (long[] Starts, byte[][] Lengths) Umalqura()
    {
        lock (Gate)
        {
            if (s_umalqura is { } t) return t;
            byte[] bits = Convert.FromBase64String(UmalquraTable.LengthBits);
            int years = UmalquraLast - UmalquraFirst + 1;
            var starts = new long[years + 1];
            var lengths = new byte[years][];
            long day = UmalquraTable.FirstDay;
            for (int i = 0; i < years; i++)
            {
                starts[i] = day;
                lengths[i] = new byte[12];
                for (int m = 0; m < 12; m++)
                {
                    int bit = i * 12 + m;
                    byte len = (bits[bit >> 3] >> (bit & 7) & 1) == 1 ? (byte)30 : (byte)29;
                    lengths[i][m] = len;
                    day += len;
                }
            }
            starts[years] = day;
            s_umalqura = (starts, lengths);
            return s_umalqura.Value;
        }
    }

    private bool InTable(int year) => id == "islamic-umalqura" && year >= UmalquraFirst && year <= UmalquraLast;

    internal override bool IsLeapYear(int year)
    {
        if (InTable(year)) return DaysInYear(year) == 355;
        return Floor.Mod(14L + 11L * year, 30) < 11;
    }

    internal override long YearStart(int year)
    {
        if (id == "islamic-umalqura")
        {
            if (year >= UmalquraFirst && year <= UmalquraLast + 1) return Umalqura().Starts[year - UmalquraFirst];
            // Outside the table the civil rules continue from the table's edges so years stay contiguous.
            if (year > UmalquraLast + 1)
            {
                long edge = Umalqura().Starts[^1];
                return edge + CivilStart(year) - CivilStart(UmalquraLast + 1);
            }
            long first = Umalqura().Starts[0];
            return first - (CivilStart(UmalquraFirst) - CivilStart(year));
        }
        return CivilStart(year);
    }

    private long CivilStart(int year) => Epoch + 354L * (year - 1) + Floor.Div(3L + 11L * year, 30);

    internal override int MonthsInYear(int year) => 12;
    protected override int EstimateYear(long epochDays) => (int)(Floor.Div((epochDays - Epoch) * 30, 10631) + 1);

    internal override int DaysInMonth(int year, int month)
    {
        if (InTable(year)) return Umalqura().Lengths[year - UmalquraFirst][month - 1];
        if (id == "islamic-umalqura" && (year < UmalquraFirst || year > UmalquraLast))
            return (month & 1) == 1 ? 30 : month == 12 && Floor.Mod(14L + 11L * year, 30) < 11 ? 30 : 29;
        return (month & 1) == 1 ? 30 : month == 12 && IsLeapYear(year) ? 30 : 29;
    }

    internal override int DaysInYear(int year) => (int)(YearStart(year + 1) - YearStart(year));
    protected override int MaxCommonMonthDays(int n) => (n & 1) == 1 || n == 12 || id == "islamic-umalqura" ? 30 : 29;

    internal override (string? Era, int? EraYear) EraOf(int year, long epochDays) => year >= 1 ? ("ah", year) : ("bh", 1 - year);
    internal override string? CanonicalEra(string era) => era is "ah" or "bh" ? era : null;
    internal override int YearForEra(string era, int eraYear) => era == "bh" ? 1 - eraYear : eraYear;
}

/// <summary>
/// The Hebrew calendar. Ordinal month 1 is Tishrei; a leap year has a thirteenth month, Adar I
/// (month code <c>M05L</c>), inserted after Shevat. Arithmetic years count from Anno Mundi.
/// </summary>
internal sealed class HebrewCalendar : CalendarSystem
{
    private const long EpochRd = -1373427, RdToEpochDays = 719163;
    internal override string Id => "hebrew";

    internal override bool IsLeapYear(int year) => Floor.Mod(7L * year + 1, 19) < 7;
    internal override int MonthsInYear(int year) => IsLeapYear(year) ? 13 : 12;
    internal override int? FixedMonthsPerYear => null;

    // Days from the epoch to the molad-based new year (ignoring the postponement of Rosh Hashanah's weekday rules
    // other than the "lo ADU" and molad zaken adjustments handled here).
    private static long ElapsedDays(long year)
    {
        long months = Floor.Div(235 * year - 234, 19);
        long parts = 12084 + 13753 * months;
        long days = months * 29 + Floor.Div(parts, 25920);
        if (Floor.Mod(3 * (days + 1), 7) < 3) days++;
        return days;
    }

    private static long NewYearDelay(long year)
    {
        long ny0 = ElapsedDays(year - 1), ny1 = ElapsedDays(year), ny2 = ElapsedDays(year + 1);
        if (ny2 - ny1 == 356) return 2;
        if (ny1 - ny0 == 382) return 1;
        return 0;
    }

    internal override long YearStart(int year) => EpochRd - RdToEpochDays + ElapsedDays(year) + NewYearDelay(year);
    protected override int EstimateYear(long epochDays) => (int)(Floor.Div((epochDays - (EpochRd - RdToEpochDays)) * 98496, 35975351) + 1);
    internal override int DaysInYear(int year) => (int)(YearStart(year + 1) - YearStart(year));

    internal override int DaysInMonth(int year, int month)
    {
        // Leap years insert Adar I as ordinal month 6, shifting the later months by one.
        int code = month;
        bool leap = IsLeapYear(year);
        if (leap && month >= 6) code = month == 6 ? -6 : month - 1; // -6 is Adar I
        int len = DaysInYear(year);
        return code switch
        {
            1 => 30,
            2 => len % 10 == 5 ? 30 : 29,
            3 => len % 10 == 3 ? 29 : 30,
            4 => 29,
            5 => 30,
            -6 => 30,
            6 => 29,
            7 => 30,
            8 => 29,
            9 => 30,
            10 => 29,
            11 => 30,
            _ => 29,
        };
    }

    internal override string MonthCodeOf(int year, int month)
    {
        if (!IsLeapYear(year) || month < 6) return MonthCodes.Common(month);
        return month == 6 ? "M05L" : MonthCodes.Common(month - 1);
    }

    internal override bool TryMonthOfCode(int year, string monthCode, out int month)
    {
        month = 0;
        if (!MonthCodes.TryParse(monthCode, out int n, out bool leap) || n < 1 || n > 12) return false;
        bool isLeapYear = IsLeapYear(year);
        if (leap)
        {
            if (n != 5 || !isLeapYear) return false;
            month = 6;
            return true;
        }
        month = isLeapYear && n >= 6 ? n + 1 : n;
        return true;
    }

    internal override bool IsValidMonthCode(string monthCode) =>
        MonthCodes.TryParse(monthCode, out int n, out bool leap) && n >= 1 && n <= 12 && (!leap || n == 5);

    // Adar I falls back to Adar (M06) in a year without it.
    internal override string ConstrainMonthCode(string monthCode) => monthCode == "M05L" ? "M06" : monthCode;

    protected override int MaxCommonMonthDays(int n) => n switch { 1 or 5 or 7 or 9 or 11 => 30, 2 or 3 => 30, _ => 29 };

    internal override int MaxDaysInMonthCode(string monthCode) => monthCode == "M05L" ? 30 : MaxCommonMonthDays((monthCode[1] - '0') * 10 + (monthCode[2] - '0'));

    internal override (string? Era, int? EraYear) EraOf(int year, long epochDays) => ("am", year);
    internal override string? CanonicalEra(string era) => era == "am" ? era : null;
}
