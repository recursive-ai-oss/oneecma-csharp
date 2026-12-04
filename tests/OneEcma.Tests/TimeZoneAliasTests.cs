using RecursiveAI.OneEcma.Intl;
using RecursiveAI.OneEcma.Intl.Data;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// A host whose tz database lacks the "backward" link names (stock Linux images ship them in a separate package) still resolves every
/// zone CLDR knows, through whichever of the zone's ids it has.
/// </summary>
public class TimeZoneAliasTests
{
    // Modern primary names only; CLDR's canonical ids for these zones (Asia/Calcutta, Europe/Kiev, ...) are links.
    private static readonly Dictionary<string, string> Modern = new(StringComparer.Ordinal)
    {
        ["Asia/Kolkata"] = "+05:30",
        ["Europe/Kyiv"] = "+02:00",
        ["America/Argentina/Buenos_Aires"] = "-03:00",
        ["Asia/Ho_Chi_Minh"] = "+07:00",
    };

    private static TimeZoneInfo Fixed(string id, string offset) =>
        TimeZoneInfo.CreateCustomTimeZone(id, TimeSpan.Parse(offset.TrimStart('+'), System.Globalization.CultureInfo.InvariantCulture), id, id);

    private sealed class ModernHost(Func<string, TimeZoneInfo?> find) : DefaultHost
    {
        private readonly BclTimeZoneSource _source = new(find);

        public override double CurrentTimeMs() => 1_720_000_000_000;

        public override bool TryGetTimeZoneOffset(string zoneId, double epochMs, out int offsetMs, out bool isDaylight)
        {
            bool known = _source.TryGetOffset(zoneId, epochMs, out TimeZoneOffset o);
            offsetMs = o.OffsetMs;
            isDaylight = o.IsDaylight;
            return known;
        }
    }

    private static TimeZoneInfo? ModernOnly(string id) => Modern.TryGetValue(id, out string? off) ? Fixed(id, off) : null;

    [Theory]
    [InlineData("Asia/Kolkata", "15:30")]
    [InlineData("Asia/Calcutta", "15:30")]
    [InlineData("Europe/Kyiv", "12:00")]
    [InlineData("Europe/Kiev", "12:00")]
    [InlineData("America/Argentina/Buenos_Aires", "07:00")]
    [InlineData("America/Buenos_Aires", "07:00")]
    [InlineData("Asia/Ho_Chi_Minh", "17:00")]
    [InlineData("Asia/Saigon", "17:00")]
    public void ModernOnlyFinderResolvesEveryNameOfAZone(string zone, string expected)
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { Host = new ModernHost(ModernOnly) });
        string s = engine.ToDisplayString(engine.Evaluate(
            $"new Intl.DateTimeFormat('en-US', {{ timeZone: '{zone}', hour: '2-digit', minute: '2-digit', hourCycle: 'h23' }}).format(Date.UTC(2024, 0, 1, 10))",
            "t.js", TestContext.Current.CancellationToken));
        Assert.Equal(expected, s);
        // The script still sees the identifier it asked for.
        Assert.Equal(zone, engine.ToDisplayString(engine.Evaluate(
            $"new Intl.DateTimeFormat('en-US', {{ timeZone: '{zone}' }}).resolvedOptions().timeZone", "t.js", TestContext.Current.CancellationToken)));
    }

    [Fact]
    public void EveryCldrZoneResolvesWheneverAnyOfItsNamesIsKnown()
    {
        DataTree sup = CldrData.Supplemental;
        int checkedZones = 0;
        foreach (string key in sup.GetKeys("bcp47", "timezone", "tz"))
        {
            if (key.StartsWith('_') || key == "unk" || sup.GetString("bcp47", "timezone", "tz", key, "_alias") is not { } list)
            {
                continue;
            }

            string[] aliases = list.Split(' ');
            if (aliases[0] is "Etc/UTC" or "Etc/GMT")
            {
                continue;
            }

            // The finder knows exactly one name of the zone; try each name in turn, then ask for every name.
            foreach (string known in aliases)
            {
                var source = new BclTimeZoneSource(id => id == known ? Fixed(id, "+01:00") : null);
                foreach (string asked in aliases)
                {
                    Assert.True(source.TryGetOffset(asked, 0, out TimeZoneOffset o), $"{asked} (finder knows only {known})");
                    Assert.Equal(3_600_000, o.OffsetMs);
                }
            }

            checkedZones++;
        }

        Assert.True(checkedZones > 400, checkedZones.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }
}
