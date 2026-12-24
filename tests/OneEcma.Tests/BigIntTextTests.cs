using System.Diagnostics;
using System.Numerics;
using System.Text;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>Text to BigInt: exact values at every length, and limits that end a long conversion.</summary>
public class BigIntTextTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Lengths around the pieces long texts are read in, and several levels of joining them.
    [Theory]
    [InlineData(2)]
    [InlineData(8)]
    [InlineData(10)]
    [InlineData(16)]
    public void LongTextsAndLiteralsHaveTheExactValue(int radix)
    {
        var random = new Random(radix);
        string prefix = radix switch { 2 => "0b", 8 => "0o", 16 => "0x", _ => "" };
        var engine = new ScriptEngine();
        foreach (int length in radix == 10 ? new[] { 1, 17, 20_000, 131_072, 131_073, 400_000 } : new[] { 1, 17, 1151, 1152, 1153, 2304, 2305, 4609, 20_000 })
        {
            var digits = new StringBuilder("1");
            BigInteger expected = BigInteger.One;
            bool small = length <= 20_000;
            for (int i = 1; i < length; i++)
            {
                int d = random.Next(radix);
                digits.Append("0123456789abcdef"[d]);
                if (small)
                {
                    expected = (expected * radix) + d;
                }
            }

            string text = prefix + digits;
            if (!small)
            {
                expected = BigInteger.Parse(text, System.Globalization.NumberFormatInfo.InvariantInfo);
            }

            Assert.Equal(expected, engine.Evaluate($"BigInt('{text}')", cancellationToken: Ct).AsBigInt);
            Assert.Equal(expected, engine.Evaluate($"{text}n", cancellationToken: Ct).AsBigInt);
        }
    }

    [Theory]
    [InlineData("Number(1n << 200000n)", double.PositiveInfinity)]
    [InlineData("Number(-(1n << 100064n))", double.NegativeInfinity)]
    [InlineData("parseInt('z'.repeat(300000), 36)", double.PositiveInfinity)]
    [InlineData("parseInt('-' + 'f'.repeat(300000), 16)", double.NegativeInfinity)]
    [InlineData("parseInt('0'.repeat(300000) + '11', 3)", 4)]
    public void HugeValuesBecomeNumbers(string script, double expected) =>
        Assert.Equal(expected, new ScriptEngine().Evaluate(script, cancellationToken: Ct).AsNumber);

    [Theory]
    [InlineData("BigInt('9'.repeat(1_000_000))")]
    [InlineData("1n == '9'.repeat(1_000_000)")]
    [InlineData("BigInt('0x' + 'f'.repeat(1_000_000))")]
    public void TheStepLimitEndsALongConversion(string script)
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { Limits = new EngineLimits { Fuel = 100_000 } });
        var e = Assert.Throws<JsLimitException>(() => engine.Evaluate(script, cancellationToken: Ct));
        Assert.Equal(LimitKind.Fuel, e.Kind);
    }

    [Fact]
    public void IntlReadsAHexStringExactly() =>
        Assert.Equal("18,446,744,073,709,551,615", new ScriptEngine().Evaluate("new Intl.NumberFormat('en-US').format('0xffffffffffffffff')", cancellationToken: Ct).AsString);

    // These took from half a minute to minutes when each digit was folded into the whole value.
    [Theory]
    [InlineData("eval('0x' + 'f'.repeat(1_000_000) + 'n') > 0n")]
    [InlineData("eval('0o' + '7'.repeat(1_000_000) + 'n') > 0n")]
    [InlineData("eval('0b' + '1'.repeat(1_000_000) + 'n') > 0n")]
    [InlineData("BigInt('0x' + 'f'.repeat(1_000_000)) > 0n")]
    public void PowerOfTwoRadixesTakeLinearTime(string script)
    {
        var clock = Stopwatch.StartNew();
        Assert.True(new ScriptEngine().Evaluate(script, cancellationToken: Ct).IsTrue);
        Assert.InRange(clock.Elapsed.TotalSeconds, 0, 5);
    }

    // A decimal text long enough to take seconds: the deadline ends it, from a conversion and from a literal in eval. The parser's polls
    // are not numbered, so a run that ends there cannot be replayed, and says so.
    [Theory]
    [InlineData("BigInt('9'.repeat(12_000_000))", true)]
    [InlineData("eval('9'.repeat(12_000_000) + 'n')", false)]
    public void TheWallClockEndsALongDecimalConversion(string script, bool replayable)
    {
        var limits = new EngineLimits { WallClockMs = 1500, Fuel = long.MaxValue / 4 };
        var engine = new ScriptEngine(new ScriptEngineOptions { Limits = limits });
        var clock = Stopwatch.StartNew();
        var e = Assert.Throws<JsLimitException>(() => engine.RunWithBudget(() => engine.Evaluate(script, cancellationToken: Ct)));
        Assert.Equal(LimitKind.WallClock, e.Kind);
        Assert.InRange(clock.Elapsed.TotalSeconds, 0, 10);
        Assert.Equal(replayable, engine.RecordLog.IsReplayable);
        if (replayable)
        {
            ReplayResult r = ScriptEngine.Replay(engine.RecordLog, new ReplayOptions { Limits = limits }, Ct);
            Assert.Null(r.Divergence);
            Assert.Equal(e.Report!.Headline, r.Limit!.Report!.Headline);
        }
    }
}
