namespace RecursiveAI.OneEcma.Intl.Calendars;

/// <summary>
/// The Chinese and Korean (dangi) lunisolar calendars, computed astronomically. Months begin on the local
/// calendar day of a new moon; a year has twelve or thirteen months. The winter solstice always falls in month 11,
/// and in a year with thirteen months between solstices the first month without a major solar term is the leap
/// month. The arithmetic year is the ISO year in which the year's first month begins, so there are no eras.
/// The only difference between the two calendars is the time zone that decides which day a new moon belongs to
/// (China Standard Time, or Korea's historical zone).
/// </summary>
/// <remarks>
/// The published tables (Purple Mountain Observatory for 1900 to 2100, KASI for 1900 to 2050) are what these
/// calendars follow in that range; this implementation computes the same months from astronomy and is the
/// approximation outside the range. Results are cached per year.
/// </remarks>
internal sealed class ChineseCalendar(string id) : CalendarSystem
{
    private sealed class Sui(long[] days, int leapIndex)
    {
        internal readonly long[] Days = days;   // local days of the new moons from month 11 to the next month 11
        internal readonly int LeapIndex = leapIndex; // index into Days of the leap month, or -1
        internal int NewYearIndex => LeapIndex is 1 or 2 ? 3 : 2;
    }

    private sealed class YearData(long[] starts, int[] numbers, bool[] leaps)
    {
        internal readonly long[] Starts = starts;   // month start days plus the next year's first day
        internal readonly int[] Numbers = numbers;
        internal readonly bool[] Leaps = leaps;
        internal int Months => Numbers.Length;
    }

    private readonly object _gate = new();
    private readonly Dictionary<int, Sui> _suis = [];
    private readonly Dictionary<int, YearData> _years = [];

    internal override string Id => id;
    internal override bool SupportsEras => false;

    // Offset from UT in days of the zone that decides the calendar day of an astronomical event.
    private static readonly long Y1929 = Iso.DaysFromCivil(1929, 1, 1), Y1912 = Iso.DaysFromCivil(1912, 1, 1), Y1954 = Iso.DaysFromCivil(1954, 3, 21), Y1961 = Iso.DaysFromCivil(1961, 8, 10);

    private double ZoneOffset(double utDays)
    {
        if (id == "chinese")
            return utDays < Y1929 ? 1397.0 / 180.0 / 24.0 : 8.0 / 24.0; // Beijing local mean time (UT+7:45:40) before 1929
        // Korea: UT+8 before 1912, then UT+9, UT+8:30 from 1954 to 1961, and UT+9 since.
        if (utDays < Y1912) return 8.0 / 24.0;
        if (utDays < Y1954) return 9.0 / 24.0;
        if (utDays < Y1961) return 8.5 / 24.0;
        return 9.0 / 24.0;
    }

    private long LocalDay(double utDays) => (long)Math.Floor(utDays + ZoneOffset(utDays));

    private int MajorTerm(long localDay)
    {
        double ut = localDay - ZoneOffset(localDay);
        return (int)Math.Floor(Astronomy.SolarLongitude(ut) / 30.0);
    }

    // The new moon index whose local day is the last on or before localDay.
    private long MonthIndexOnOrBefore(long localDay)
    {
        long k = Astronomy.NewMoonIndexNear(localDay);
        for (int guard = 0; guard < 6 && LocalDay(Astronomy.NewMoon(k)) > localDay; guard++) k--;
        for (int guard = 0; guard < 6 && LocalDay(Astronomy.NewMoon(k + 1)) <= localDay; guard++) k++;
        return k;
    }

    private long WinterSolsticeMonthIndex(int isoYear)
    {
        double from = Iso.DaysFromCivil(isoYear, 11, 20);
        double solstice = Astronomy.SolarTermAfter(from, 270);
        return MonthIndexOnOrBefore(LocalDay(solstice));
    }

    private Sui SuiFor(int year)
    {
        lock (_gate)
        {
            if (_suis.TryGetValue(year, out Sui? cached)) return cached;
            long k0 = WinterSolsticeMonthIndex(year - 1), k1 = WinterSolsticeMonthIndex(year);
            var days = new long[(int)(k1 - k0) + 1];
            for (int i = 0; i < days.Length; i++) days[i] = LocalDay(Astronomy.NewMoon(k0 + i));
            int leap = -1;
            if (days.Length == 14)
            {
                for (int i = 1; i < 13; i++)
                    if (MajorTerm(days[i]) == MajorTerm(days[i + 1])) { leap = i; break; }
            }
            var sui = new Sui(days, leap);
            if (_suis.Count > 400) _suis.Clear();
            _suis[year] = sui;
            return sui;
        }
    }

    private YearData Year(int year)
    {
        lock (_gate)
        {
            if (_years.TryGetValue(year, out YearData? cached)) return cached;
            Sui a = SuiFor(year), b = SuiFor(year + 1);
            int na = a.NewYearIndex, nb = b.NewYearIndex;
            var starts = new List<long>();
            var leapFlags = new List<bool>();
            // Months from the new year to the winter solstice month, then on to the next new year.
            for (int i = na; i < a.Days.Length; i++) { starts.Add(a.Days[i]); leapFlags.Add(i == a.LeapIndex); }
            for (int i = 1; i < nb; i++) { starts.Add(b.Days[i]); leapFlags.Add(i == b.LeapIndex); }
            starts.Add(b.Days[nb]);
            int n = starts.Count - 1;
            var numbers = new int[n];
            var leaps = new bool[n];
            int number = 0;
            for (int i = 0; i < n; i++)
            {
                if (leapFlags[i]) { leaps[i] = true; numbers[i] = number; }
                else numbers[i] = ++number;
            }
            var data = new YearData(starts.ToArray(), numbers, leaps);
            if (_years.Count > 400) _years.Clear();
            _years[year] = data;
            return data;
        }
    }

    internal override long YearStart(int year) => Year(year).Starts[0];
    internal override int MonthsInYear(int year) => Year(year).Months;
    internal override int? FixedMonthsPerYear => null;
    internal override bool IsLeapYear(int year) => Year(year).Months == 13;
    protected override int EstimateYear(long epochDays) => (int)Iso.CivilFromDays(epochDays).Year;
    internal override int DaysInMonth(int year, int month) { YearData y = Year(year); return (int)(y.Starts[month] - y.Starts[month - 1]); }
    internal override long MonthStart(int year, int month) => Year(year).Starts[month - 1];
    internal override int DaysInYear(int year) { YearData y = Year(year); return (int)(y.Starts[^1] - y.Starts[0]); }

    internal override string MonthCodeOf(int year, int month)
    {
        YearData y = Year(year);
        return MonthCodes.Create(y.Numbers[month - 1], y.Leaps[month - 1]);
    }

    internal override bool TryMonthOfCode(int year, string monthCode, out int month)
    {
        month = 0;
        if (!MonthCodes.TryParse(monthCode, out int n, out bool leap) || n < 1 || n > 12) return false;
        YearData y = Year(year);
        for (int i = 0; i < y.Months; i++)
            if (y.Numbers[i] == n && y.Leaps[i] == leap) { month = i + 1; return true; }
        return false;
    }

    internal override bool IsValidMonthCode(string monthCode) =>
        MonthCodes.TryParse(monthCode, out int n, out _) && n is >= 1 and <= 12;

    // A leap month missing from the year falls back to the common month with the same number.
    internal override string ConstrainMonthCode(string monthCode) => monthCode.EndsWith('L') ? monthCode[..3] : monthCode;

    internal override int MaxDaysInMonthCode(string monthCode) => 30;

    // Reference years for month-day values (ECMA-402 era and monthCode proposal, Table 6).
    private static readonly Dictionary<string, (int Short, int Day30)> ReferenceYears = new()
    {
        ["M01"] = (1972, 1970), ["M02"] = (1972, 1972), ["M02L"] = (1947, 0), ["M03"] = (1972, -1), ["M03L"] = (1966, 1955),
        ["M04"] = (1972, 1970), ["M04L"] = (1963, 1944), ["M05"] = (1972, 1972), ["M05L"] = (1971, 1952),
        ["M06"] = (1972, 1971), ["M06L"] = (1960, 1941), ["M07"] = (1972, 1972), ["M07L"] = (1968, 1938),
        ["M08"] = (1972, 1971), ["M08L"] = (1957, 0), ["M09"] = (1972, 1972), ["M09L"] = (2014, 0),
        ["M10"] = (1972, 1972), ["M10L"] = (1984, 0), ["M11"] = (1972, 1970), ["M11L"] = (-1, 0), ["M12"] = (1972, 1972),
    };

    /// <summary>The ISO reference year for a month code and day, or 0 when that combination is not known to occur.</summary>
    internal int ReferenceYear(string monthCode, int day)
    {
        if (!ReferenceYears.TryGetValue(monthCode, out (int Short, int Day30) row)) return 0;
        if (monthCode == "M11L") return day <= 10 ? 2033 : day <= 29 ? 2034 : 0;
        if (day < 30) return row.Short;
        if (row.Day30 == -1) return id == "chinese" ? 1966 : 1968;
        return row.Day30;
    }

    internal override bool TryMonthDayReference(string monthCode, int day, out long epochDays)
    {
        epochDays = 0;
        int refYear = ReferenceYear(monthCode, day);
        if (refYear == 0) return false;
        long lo = Iso.DaysFromCivil(refYear, 1, 1), hi = Iso.DaysFromCivil(refYear, 12, 31);
        bool found = false;
        for (int y = refYear - 1; y <= refYear; y++)
        {
            if (!TryMonthOfCode(y, monthCode, out int m) || day > DaysInMonth(y, m)) continue;
            long d = MonthStart(y, m) + day - 1;
            if (d >= lo && d <= hi && (!found || d > epochDays)) { epochDays = d; found = true; }
        }
        return found;
    }
}
