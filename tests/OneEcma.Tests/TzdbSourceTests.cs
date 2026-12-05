using RecursiveAI.OneEcma.Intl;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>The embedded time zone database: the same answers on every operating system.</summary>
public sealed class TzdbSourceTests
{
    private static (int Offset, bool Dst) At(string zone, string utc)
    {
        Assert.True(TzdbSource.Shared.TryGetOffset(zone, DateTimeOffset.Parse(utc, System.Globalization.CultureInfo.InvariantCulture).ToUnixTimeMilliseconds(), out TimeZoneOffset o), zone);
        return (o.OffsetMs, o.IsDaylight);
    }

    [Theory]
    [InlineData("America/Chicago", "2024-01-15T12:00:00Z", -21600000, false)]
    [InlineData("America/Chicago", "2024-07-15T12:00:00Z", -18000000, true)]
    [InlineData("America/Chicago", "2090-07-15T12:00:00Z", -18000000, true)]     // past the last transition: the POSIX rule
    [InlineData("America/Chicago", "2090-12-15T12:00:00Z", -21600000, false)]
    [InlineData("Australia/Sydney", "2060-01-15T12:00:00Z", 39600000, true)]     // southern hemisphere: daylight time spans the new year
    [InlineData("Australia/Sydney", "2060-07-15T12:00:00Z", 36000000, false)]
    [InlineData("Europe/Dublin", "2024-07-15T12:00:00Z", 3600000, true)]         // negative DST is reported with the larger offset as daylight
    [InlineData("Europe/Dublin", "2024-01-15T12:00:00Z", 0, false)]
    [InlineData("Asia/Kolkata", "2024-07-15T12:00:00Z", 19800000, false)]
    [InlineData("Asia/Calcutta", "2024-07-15T12:00:00Z", 19800000, false)]       // a backward link
    [InlineData("UTC", "2024-07-15T12:00:00Z", 0, false)]
    [InlineData("America/New_York", "1800-01-01T00:00:00Z", -17762000, false)]   // local mean time with seconds, which the BCL rounds
    public void OffsetsFollowTheEmbeddedRules(string zone, string utc, int offset, bool dst)
    {
        Assert.Equal((offset, dst), At(zone, utc));
    }

    [Fact]
    public void ALinkAndItsTargetAgreeAtEveryProbe()
    {
        foreach (long t in new long[] { -2208988800000, -1000000000000, 0, 1700000000000 })
        {
            Assert.True(TzdbSource.Shared.TryGetOffset("CET", t, out TimeZoneOffset a));
            Assert.True(TzdbSource.Shared.TryGetOffset("Europe/Brussels", t, out TimeZoneOffset b));
            Assert.Equal(b, a);
        }
    }

    [Fact]
    public void UnknownZonesAreReportedNotReadAsUtc()
    {
        Assert.False(TzdbSource.Shared.TryGetOffset("Mars/Olympus", 0, out _));
    }
}
