using RecursiveAI.OneEcma.Intl.Calendars;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>The calendar core: known dates, round trips and the structure of months and years.</summary>
public sealed class CalendarCoreTests
{
    public static TheoryData<string> AllCalendars => new(CalendarSystem.Ids.ToArray());

    private static long Days(int y, int m, int d) => Iso.DaysFromCivil(y, m, d);

    [Theory]
    [MemberData(nameof(AllCalendars))]
    public void EveryDayRoundTripsAndMonthsTile(string id)
    {
        CalendarSystem cal = CalendarSystem.Find(id)!;
        long from = Days(1899, 12, 1), to = Days(2101, 1, 31);
        long expectedNext = 0;
        for (long d = from; d <= to; d++)
        {
            CalendarDate c = cal.FromEpochDays(d);
            Assert.True(cal.TryToEpochDays(c.Year, c.Month, c.Day, out long back), $"{id} {d}");
            Assert.Equal(d, back);
            Assert.InRange(c.Day, 1, c.DaysInMonth);
            Assert.InRange(c.Month, 1, c.MonthsInYear);
            Assert.True(cal.TryMonthOfCode(c.Year, c.MonthCode, out int m) && m == c.Month, $"{id} {d} {c.MonthCode}");
            if (d > from) Assert.True(c.Day == 1 ? expectedNext == d : true);
            if (c.Day == c.DaysInMonth) expectedNext = d + 1;
        }
    }

    [Theory]
    [InlineData("hebrew", 2023, 9, 16, 5784, "M01", 1)]
    [InlineData("hebrew", 2024, 3, 24, 5784, "M06", 14)]
    [InlineData("hebrew", 2024, 2, 10, 5784, "M05L", 1)]
    [InlineData("islamic-umalqura", 2023, 3, 23, 1444, "M09", 1)]
    [InlineData("islamic-civil", 2023, 3, 23, 1444, "M09", 1)]
    [InlineData("persian", 2023, 3, 21, 1402, "M01", 1)]
    [InlineData("indian", 2023, 3, 22, 1945, "M01", 1)]
    [InlineData("coptic", 2023, 9, 12, 1740, "M01", 1)]
    [InlineData("ethiopic", 2023, 9, 12, 2016, "M01", 1)]
    [InlineData("ethioaa", 2023, 9, 12, 7516, "M01", 1)]
    [InlineData("chinese", 2023, 1, 22, 2023, "M01", 1)]
    [InlineData("chinese", 2023, 3, 22, 2023, "M02L", 1)]
    [InlineData("dangi", 2023, 1, 22, 2023, "M01", 1)]
    [InlineData("buddhist", 2023, 1, 1, 2566, "M01", 1)]
    [InlineData("roc", 2023, 1, 1, 112, "M01", 1)]
    public void KnownDates(string id, int iy, int im, int id2, int year, string code, int day)
    {
        CalendarDate c = CalendarSystem.Find(id)!.FromEpochDays(Days(iy, im, id2));
        Assert.Equal((year, code, day), (c.Year, c.MonthCode, c.Day));
    }

    [Fact]
    public void JapaneseErasChangeInTheMiddleOfYears()
    {
        CalendarSystem cal = CalendarSystem.Find("japanese")!;
        Assert.Equal(("reiwa", 1), Era(cal, 2019, 5, 1));
        Assert.Equal(("heisei", 31), Era(cal, 2019, 4, 30));
        Assert.Equal(("heisei", 1), Era(cal, 1989, 1, 8));
        Assert.Equal(("showa", 64), Era(cal, 1989, 1, 7));
        Assert.Equal(("meiji", 6), Era(cal, 1873, 1, 1));
        Assert.Equal(("ce", 1872), Era(cal, 1872, 12, 31));
        Assert.Equal(("bce", 1), Era(cal, 0, 1, 1));
        Assert.Equal(2019, cal.YearForEra("reiwa", 1));
        Assert.Equal(1873, cal.YearForEra("meiji", 6));
    }

    private static (string?, int?) Era(CalendarSystem cal, int y, int m, int d)
    {
        CalendarDate c = cal.FromEpochDays(Days(y, m, d));
        return (c.Era, c.EraYear);
    }

    [Fact]
    public void LeapMonthsAndYears()
    {
        CalendarSystem hebrew = CalendarSystem.Find("hebrew")!;
        Assert.Equal(13, hebrew.MonthsInYear(5784));
        Assert.Equal(12, hebrew.MonthsInYear(5783));
        Assert.True(hebrew.TryMonthOfCode(5784, "M05L", out int adarI) && adarI == 6);
        Assert.False(hebrew.TryMonthOfCode(5783, "M05L", out _));
        CalendarSystem chinese = CalendarSystem.Find("chinese")!;
        Assert.Equal(13, chinese.MonthsInYear(2023));
        Assert.True(chinese.TryMonthOfCode(2023, "M02L", out int leap) && leap == 3);
        Assert.Equal("islamic-civil", CalendarSystem.Find("islamicc")!.Id);
        Assert.Equal("ethioaa", CalendarSystem.Find("ethiopic-amete-alem")!.Id);
    }

    [Fact]
    public void BalanceCarriesIntoYears()
    {
        CalendarSystem hebrew = CalendarSystem.Find("hebrew")!;
        Assert.True(hebrew.TryBalance(5783, 13, 1, out int y, out int m, out int d));
        Assert.Equal((5784, 1, 1), (y, m, d));
        Assert.True(hebrew.TryBalance(5784, 1, 0, out y, out m, out d));
        Assert.Equal((5783, 12, 29), (y, m, d));
    }

    [Fact]
    public void ChineseMonthDayReferenceYears()
    {
        var chinese = (ChineseCalendar)CalendarSystem.Find("chinese")!;
        Assert.True(chinese.TryMonthDayReference("M01", 1, out long d));
        Assert.Equal(1972, Iso.CivilFromDays(d).Year);
        Assert.True(chinese.TryMonthDayReference("M06L", 5, out d));
        Assert.Equal(1960, Iso.CivilFromDays(d).Year);
        Assert.False(chinese.TryMonthDayReference("M12L", 1, out _));
    }
}
