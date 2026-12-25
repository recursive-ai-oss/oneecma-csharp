using System.Globalization;
using System.Text;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// Converting numbers and record logs. Up to 10,000 digits, charges and polls are those of version 1.6.0, so its recordings replay
/// to the same place; above that they differ, and replaying an older recording says so.
/// </summary>
public class LongNumberReplayTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // A clock that moves one millisecond each time it is read, so a deadline falls at the same poll in every run.
    private sealed class TickingHost : DefaultHost
    {
        private double _now;

        public override double MonotonicMs() => _now++;
    }

    // Each script counts in n until its budget ends it.
    private static readonly (string Name, long Fuel, string Script)[] Cases =
    [
        ("BigInt of one digit", 0, "var n = 0; for (;;) { BigInt('5'); n++ }"),
        ("BigInt of 78 digits", 2_000_000, "var n = 0, s = '1'.repeat(78); for (;;) { BigInt(s); n++ }"),
        ("BigInt of 400 digits", 2_000_000, "var n = 0, s = '1'.repeat(400); for (;;) { BigInt(s); n++ }"),
        ("BigInt of 9,999 digits", 20_000_000, "var n = 0, s = '9'.repeat(9999); for (;;) { BigInt(s); n++ }"),
        ("BigInt of hex", 0, "var n = 0, s = '0x' + 'f'.repeat(3000); for (;;) { BigInt(s); n++ }"),
        ("comparison", 2_000_000, "var n = 0, s = '7'.repeat(200); for (;;) { 1n == s; n++ }"),
        ("Number of a BigInt", 2_000_000, "var n = 0, b = 1n << 5000n; for (;;) { Number(b); n++ }"),
        ("parseInt past the largest number", 2_000_000, "var n = 0, s = 'f'.repeat(300); for (;;) { parseInt(s, 16); n++ }"),
        ("parseInt in radix 36", 2_000_000, "var n = 0, s = 'z'.repeat(400); for (;;) { parseInt(s, 36); n++ }"),
        ("literals in eval", 0, "var n = 0, s = '0x' + 'f'.repeat(500) + 'n;' + '9'.repeat(500) + 'n'; for (;;) { eval(s); n++ }"),
        ("format", 0, "var n = 0, f = new Intl.NumberFormat('en-US'); for (;;) { f.format(1234); n++ }"),
        ("formatToParts", 0, "var n = 0, f = new Intl.NumberFormat('en-US'); for (;;) { f.formatToParts(1234567.5); n++ }"),
        ("formatRangeToParts", 0, "var n = 0, f = new Intl.NumberFormat('de'); for (;;) { f.formatRangeToParts(1234, 98765432n); n++ }"),
        ("format of a hex string", 200_000, "var n = 0, f = new Intl.NumberFormat('en-US'), s = '0x' + 'f'.repeat(200); for (;;) { f.format(s); n++ }"),
        ("format of a long string", 1_000, "var n = 0, f = new Intl.NumberFormat('en-US'), s = '9'.repeat(9000); for (;;) { f.format(s); n++ }"),
        ("toLocaleString of a BigInt", 1_000, "var n = 0, b = 10n ** 5000n; for (;;) { b.toLocaleString('en-US'); n++ }"),
        ("plural rules", 0, "var n = 0, r = new Intl.PluralRules('pl'); for (;;) { r.select(10n ** 40n + 2n); n++ }"),
        ("range of two numbers of 8,000 digits", 0, "var n = 0, f = new Intl.NumberFormat('en-US'); f.formatRangeToParts('1'.repeat(8000), '2'.repeat(8000)); for (;;) n++"),
        ("10,000 digits rounded up to 10,001", 0, "var n = 0, f = new Intl.NumberFormat('en-US', { maximumSignificantDigits: 3 }); f.format(BigInt('9'.repeat(10000))); for (;;) n++"),
    ];

    private const string LongScript = "var n = 0, s = '1'.repeat(20000); for (;;) { BigInt(s); n++ }";

    private const string CaughtScript = "var n = 0, s = '1'.repeat(20000); for (;;) { try { BigInt(s); n++ } catch (e) { n = -1 } }";

    private static EngineLimits Limits(long fuel) => fuel == 0 ? new EngineLimits { WallClockMs = 200 } : new EngineLimits { Fuel = fuel };

    private static (byte[] Log, double Count) Record(string script, long fuel)
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { Host = new TickingHost(), Limits = Limits(fuel) });
        Assert.Throws<JsLimitException>(() => engine.RunWithBudget(() => engine.Evaluate(script, "n.js", Ct)));
        double count = engine.RunWithBudget(() => engine.Evaluate("n", "q.js", Ct)).AsNumber;
        Assert.True(engine.RecordLog.IsReplayable, engine.RecordLog.NotReplayableReason);
        return (engine.RecordLog.ToArray(), count);
    }

    private static void ReplaysTo(byte[] log, long fuel, double count)
    {
        ReplayResult r = ScriptEngine.Replay(RecordLog.FromArray(log), new ReplayOptions { Limits = Limits(fuel) }, Ct);
        Assert.Null(r.Divergence);
        Assert.Equal(count, r.Engine.RunWithBudget(() => r.Engine.Evaluate("n", "q.js", Ct)).AsNumber);
    }

    public static TheoryData<int> Ordinary => [.. Enumerable.Range(0, Cases.Length)];

    [Theory]
    [MemberData(nameof(Ordinary))]
    public void ARecordingOfVersion160ReplaysToTheSameCount(int index)
    {
        (string name, long fuel, _) = Cases[index];
        (string log, double count) = Recorded160.Logs[name];
        ReplaysTo(Convert.FromBase64String(log), fuel, count);
    }

    [Fact]
    public void ARecordingOfVersion160WithALongNumberIsReportedAsDiverged()
    {
        (string log, _) = Recorded160.Logs["long"];
        ReplayResult r = ScriptEngine.Replay(RecordLog.FromArray(Convert.FromBase64String(log)), new ReplayOptions { Limits = Limits(20_000_000) }, Ct);
        Assert.Contains("earlier version", r.Divergence, StringComparison.Ordinal);
    }

    // Where the script catches errors, the divergence is still the outcome.
    [Fact]
    public void AScriptCannotCatchADivergence()
    {
        (string log, _) = Recorded160.Logs["long, caught"];
        ReplayResult r = ScriptEngine.Replay(RecordLog.FromArray(Convert.FromBase64String(log)), new ReplayOptions { Limits = Limits(20_000_000) }, Ct);
        Assert.Contains("earlier version", r.Divergence, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(20_000_000, LongScript)]
    [InlineData(20_000_000, "var n = 0, s = '0x' + 'f'.repeat(20000); for (;;) { parseInt(s, 16); BigInt(s); n++ }")]
    [InlineData(20_000_000, "var n = 0, f = new Intl.NumberFormat('en-US'), s = '9'.repeat(20000); for (;;) { f.formatToParts(s); n++ }")]
    [InlineData(200_000_000, "var n = 0, f = new Intl.NumberFormat('en-US'), b = 1n << 200000n; for (;;) { f.format(b); n++ }")]
    [InlineData(20_000_000, "var n = 0, f = new Intl.NumberFormat('en-US'), s = '0x' + 'f'.repeat(20000); for (;;) { f.format(s); n++ }")]
    public void ANewRecordingWithLongNumbersReplays(long fuel, string script)
    {
        (byte[] log, double count) = Record(script, fuel);
        ReplaysTo(log, fuel, count);
    }

    // A prepared script is parsed outside the engine, and its replay parses the text: the parser must not move the poll numbers.
    [Theory]
    [InlineData("1")]
    [InlineData("12001")]
    public void APreparedScriptWithLiteralsReplaysToTheSameCount(string digits)
    {
        string literal = digits == "1" ? "1" : new string('1', int.Parse(digits, CultureInfo.InvariantCulture));
        var script = new StringBuilder("var a, n = 0;\n");
        for (int i = 0; i < 40; i++)
        {
            script.Append("a = ").Append(literal).Append("n;\n");
        }

        var prepared = PreparedSource.Script(script.Append("for (;;) n++;").ToString(), "p.js", Ct);
        var engine = new ScriptEngine(new ScriptEngineOptions { Host = new TickingHost(), Limits = Limits(0) });
        Assert.Throws<JsLimitException>(() => engine.RunWithBudget(() => engine.Evaluate(prepared, Ct)));
        double count = engine.RunWithBudget(() => engine.Evaluate("n", "q.js", Ct)).AsNumber;
        ReplaysTo(engine.RecordLog.ToArray(), 0, count);
    }

    // Run against version 1.6.0 to make Recorded160 (copy this file into its tests without the other tests of this class).
    [Fact(Explicit = true)]
    public void WriteRecordings()
    {
        string path = Path.Combine(Path.GetTempPath(), "recordings.txt");
        foreach ((string name, long fuel, string script) in Cases.Append(("long", 20_000_000, LongScript)).Append(("long, caught", 20_000_000, CaughtScript)))
        {
            (byte[] log, double count) = Record(script, fuel);
            File.AppendAllText(path, string.Create(CultureInfo.InvariantCulture, $"        [\"{name}\"] = (\"{Convert.ToBase64String(log)}\", {count}),\n"));
        }
    }
}
