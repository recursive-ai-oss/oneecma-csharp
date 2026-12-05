namespace RecursiveAI.OneEcma.Intl.Calendars;

internal enum EraStyle { None, Gregory, Buddhist, Roc }

/// <summary>
/// The calendars that reuse the Gregorian months and leap rule with a different year numbering:
/// iso8601, gregory, buddhist and roc (ECMA-402 era and monthCode proposal, Table 1: month numbers,
/// month codes and days are identical to ISO 8601).
/// </summary>
internal sealed class GregorianFamily(string id, int epochIsoYear, EraStyle eras) : CalendarSystem
{
    internal override string Id => id;
    internal override bool SupportsEras => eras != EraStyle.None;

    // Arithmetic year = ISO year - epoch ISO year (Table 4).
    private int IsoYear(int year) => year + epochIsoYear;
    internal override long YearStart(int year) => Iso.DaysFromCivil(IsoYear(year), 1, 1);
    internal override int MonthsInYear(int year) => 12;
    internal override bool IsLeapYear(int year) => Iso.IsLeap(IsoYear(year));
    protected override int EstimateYear(long epochDays) => (int)(Iso.CivilFromDays(epochDays).Year - epochIsoYear);
    internal override int DaysInMonth(int year, int month) => IsoMonthDays(IsLeapYear(year), month);
    internal override int DaysInYear(int year) => IsLeapYear(year) ? 366 : 365;
    protected override int MaxCommonMonthDays(int n) => n == 2 ? 29 : IsoMonthDays(false, n);

    internal static int IsoMonthDays(bool leap, int month) => month switch
    {
        2 => leap ? 29 : 28,
        4 or 6 or 9 or 11 => 30,
        _ => 31,
    };

    internal override (string? Era, int? EraYear) EraOf(int year, long epochDays) => eras switch
    {
        EraStyle.Gregory => year >= 1 ? ("ce", year) : ("bce", 1 - year),
        EraStyle.Buddhist => ("be", year),
        EraStyle.Roc => year >= 1 ? ("roc", year) : ("broc", 1 - year),
        _ => (null, null),
    };

    internal override string? CanonicalEra(string era) => eras switch
    {
        EraStyle.Gregory => era switch { "ce" or "ad" => "ce", "bce" or "bc" => "bce", _ => null },
        EraStyle.Buddhist => era == "be" ? "be" : null,
        EraStyle.Roc => era switch { "roc" => "roc", "broc" => "broc", _ => null },
        _ => null,
    };

    internal override int YearForEra(string era, int eraYear) => era is "bce" or "broc" ? 1 - eraYear : eraYear;
}

/// <summary>
/// The Japanese Imperial calendar: Gregorian months and years, with the era names of the Japanese government
/// from 1873 (ISO year of the 6th year of Meiji) and the Gregorian eras before it (ECMA-402 era and monthCode
/// proposal, Table 1 and Table 2). The arithmetic year is the ISO year.
/// </summary>
internal sealed class JapaneseCalendar : CalendarSystem
{
    private static readonly (string Name, int Offset, long Start)[] Eras =
    [
        ("reiwa", 2019, Iso.DaysFromCivil(2019, 5, 1)),
        ("heisei", 1989, Iso.DaysFromCivil(1989, 1, 8)),
        ("showa", 1926, Iso.DaysFromCivil(1926, 12, 25)),
        ("taisho", 1912, Iso.DaysFromCivil(1912, 7, 30)),
        ("meiji", 1868, Iso.DaysFromCivil(1873, 1, 1)),
    ];

    internal override string Id => "japanese";
    internal override bool HasMidYearEras => true;
    internal override long YearStart(int year) => Iso.DaysFromCivil(year, 1, 1);
    internal override int MonthsInYear(int year) => 12;
    internal override bool IsLeapYear(int year) => Iso.IsLeap(year);
    protected override int EstimateYear(long epochDays) => (int)Iso.CivilFromDays(epochDays).Year;
    internal override int DaysInMonth(int year, int month) => GregorianFamily.IsoMonthDays(Iso.IsLeap(year), month);
    internal override int DaysInYear(int year) => Iso.IsLeap(year) ? 366 : 365;
    protected override int MaxCommonMonthDays(int n) => n == 2 ? 29 : GregorianFamily.IsoMonthDays(false, n);

    internal override (string? Era, int? EraYear) EraOf(int year, long epochDays)
    {
        foreach ((string name, int offset, long start) in Eras)
            if (epochDays >= start) return (name, year - offset + 1);
        return year >= 1 ? ("ce", year) : ("bce", 1 - year);
    }

    internal override string? CanonicalEra(string era) => era switch
    {
        "reiwa" or "heisei" or "showa" or "taisho" or "meiji" => era,
        "ce" or "ad" => "ce",
        "bce" or "bc" => "bce",
        _ => null,
    };

    internal override int YearForEra(string era, int eraYear)
    {
        foreach ((string name, int offset, _) in Eras)
            if (name == era) return offset + eraYear - 1;
        return era == "bce" ? 1 - eraYear : eraYear;
    }
}

/// <summary>
/// Coptic, Ethiopic (Amete Mihret) and Ethiopic Amete Alem: twelve 30-day months and a short thirteenth month
/// of five days, six when the year is 3 modulo 4 (in Mihret/Coptic numbering). They differ only in epoch.
/// </summary>
internal sealed class CopticFamily(string id) : CalendarSystem
{
    // Epoch of year 1 as a proleptic-Gregorian epoch day: Coptic 284-08-29 Julian (RD 103605),
    // Ethiopic 8-08-29 Julian (RD 2796). Amete Alem year N is Ethiopic year N - 5500.
    private const long CopticEpochRd = 103605, EthiopicEpochRd = 2796, RdToEpochDays = 719163;
    private const int AmeteAlemShift = 5500;

    internal override string Id => id;
    private int Base(int year) => id == "ethioaa" ? year - AmeteAlemShift : year;
    private long Epoch => (id == "coptic" ? CopticEpochRd : EthiopicEpochRd) - RdToEpochDays;

    internal override long YearStart(int year)
    {
        long y = Base(year);
        return Epoch + 365 * (y - 1) + Floor.Div(y, 4);
    }

    internal override int MonthsInYear(int year) => 13;
    internal override int? FixedMonthsPerYear => 13;
    internal override bool IsLeapYear(int year) => Floor.Mod(Base(year), 4) == 3;
    protected override int EstimateYear(long epochDays) => (int)(Floor.Div((epochDays - Epoch) * 4, 1461) + 1 + (id == "ethioaa" ? AmeteAlemShift : 0));
    internal override int DaysInMonth(int year, int month) => month < 13 ? 30 : IsLeapYear(year) ? 6 : 5;
    internal override int DaysInYear(int year) => IsLeapYear(year) ? 366 : 365;
    protected override int MaxCommonMonthDays(int n) => n == 13 ? 6 : 30;

    internal override bool IsValidMonthCode(string monthCode) =>
        MonthCodes.TryParse(monthCode, out int n, out bool leap) && !leap && n is >= 1 and <= 13;

    internal override bool TryMonthOfCode(int year, string monthCode, out int month)
    {
        month = 0;
        if (!MonthCodes.TryParse(monthCode, out int n, out bool leap) || leap || n < 1 || n > 13) return false;
        month = n;
        return true;
    }

    internal override (string? Era, int? EraYear) EraOf(int year, long epochDays) => id switch
    {
        "coptic" => ("am", year),
        "ethioaa" => ("aa", year),
        _ => year >= 1 ? ("am", year) : ("aa", year + AmeteAlemShift),
    };

    internal override string? CanonicalEra(string era) => id switch
    {
        "coptic" => era == "am" ? "am" : null,
        "ethioaa" => era is "aa" ? "aa" : null,
        _ => era is "am" or "aa" ? era : null,
    };

    internal override int YearForEra(string era, int eraYear) => id == "ethiopic" && era == "aa" ? eraYear - AmeteAlemShift : eraYear;
}

/// <summary>
/// The Indian national (Saka) calendar: year N starts in Gregorian year N + 78, on March 22 (March 21 when that
/// Gregorian year is a leap year); Chaitra has 30 days (31 in leap years), the next five months 31, the rest 30.
/// </summary>
internal sealed class IndianCalendar : CalendarSystem
{
    internal override string Id => "indian";
    internal override bool IsLeapYear(int year) => Iso.IsLeap(year + 78L);
    internal override long YearStart(int year) => Iso.DaysFromCivil(year + 78L, 3, IsLeapYear(year) ? 21 : 22);
    internal override int MonthsInYear(int year) => 12;
    protected override int EstimateYear(long epochDays) => (int)(Iso.CivilFromDays(epochDays).Year - 78);
    internal override int DaysInMonth(int year, int month) => month == 1 ? (IsLeapYear(year) ? 31 : 30) : month <= 6 ? 31 : 30;
    internal override int DaysInYear(int year) => IsLeapYear(year) ? 366 : 365;
    protected override int MaxCommonMonthDays(int n) => n <= 6 ? 31 : 30;
    internal override (string? Era, int? EraYear) EraOf(int year, long epochDays) => ("shaka", year);
    internal override string? CanonicalEra(string era) => era == "shaka" ? era : null;
}

/// <summary>
/// The Persian (Solar Hijri) calendar. Years follow the 33-year arithmetic rule (leap when
/// (25 y + 11) mod 33 &lt; 8), anchored at 1 Farvardin of year 1 = 622-03-22 (Gregorian, proleptic).
/// The authority's published leap years agree with this rule for the years it publishes (1206 to 1498 AP);
/// the rule is the approximation outside that range.
/// </summary>
internal sealed class PersianCalendar : CalendarSystem
{
    private const long EpochRd = 226895, RdToEpochDays = 719163;
    internal override string Id => "persian";
    internal override bool IsLeapYear(int year) => Floor.Mod(25L * year + 11, 33) < 8;
    internal override long YearStart(int year) => EpochRd - RdToEpochDays + 365L * (year - 1) + Floor.Div(8L * year + 21, 33);
    internal override int MonthsInYear(int year) => 12;
    protected override int EstimateYear(long epochDays) => (int)(Floor.Div((epochDays - (EpochRd - RdToEpochDays)) * 33, 12053) + 1);
    internal override int DaysInMonth(int year, int month) => month <= 6 ? 31 : month <= 11 ? 30 : IsLeapYear(year) ? 30 : 29;
    internal override int DaysInYear(int year) => IsLeapYear(year) ? 366 : 365;
    protected override int MaxCommonMonthDays(int n) => n <= 6 ? 31 : n <= 11 ? 30 : 30;
    internal override (string? Era, int? EraYear) EraOf(int year, long epochDays) => ("ap", year);
    internal override string? CanonicalEra(string era) => era == "ap" ? era : null;
}
