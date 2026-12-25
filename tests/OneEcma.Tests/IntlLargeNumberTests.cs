using System.Diagnostics;
using System.Numerics;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>Intl with numbers of hundreds of thousands of digits: exact, and every limit ends it.</summary>
public class IntlLargeNumberTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Huge = "const a = (1n << 1000000n) - 3n; const f = new Intl.NumberFormat('en-US');\n";

    [Theory]
    [InlineData("a.toLocaleString()")]
    [InlineData("f.format(a)")]
    [InlineData("f.formatToParts(a).map(p => p.value).join('')")]
    public void AMillionBitsAreFormattedExactly(string expression)
    {
        string expected = ((BigInteger.One << 1_000_000) - 3).ToString("#,0", System.Globalization.NumberFormatInfo.InvariantInfo);
        Assert.Equal(expected, new ScriptEngine().Evaluate(Huge + expression, cancellationToken: Ct).AsString);
    }

    // The plural rules look at the last digits, however long the number is.
    [Theory]
    [InlineData("en", "ordinal", "10n ** 40n + 1n", "one")]
    [InlineData("en", "ordinal", "10n ** 40n + 11n", "other")]
    [InlineData("pl", "cardinal", "10n ** 40n + 22n", "few")]
    [InlineData("pl", "cardinal", "10n ** 40n + 12n", "many")]
    [InlineData("en", "cardinal", "10n ** 18n + 1n", "other")]
    [InlineData("fr", "cardinal", "10n ** 30n", "many")]
    public void PluralCategoriesOfLongNumbers(string locale, string type, string value, string category) =>
        Assert.Equal(category, new ScriptEngine().Evaluate($"new Intl.PluralRules('{locale}', {{ type: '{type}' }}).select({value})", cancellationToken: Ct).AsString);

    [Theory]
    [InlineData("'99999999999999999999'", 5, "100,000,000,000,000,000,000")]
    [InlineData("'12345678901234567890.4'", 50, "12,345,678,901,234,567,900")]
    [InlineData("'-199999999997.5'", 5, "-200,000,000,000")]
    [InlineData("'2.5'", 5, "5")]
    [InlineData("'2.4999'", 5, "0")]
    public void RoundingIncrementsCarryThroughLongNumbers(string value, int increment, string expected) =>
        Assert.Equal(expected, new ScriptEngine().Evaluate($"new Intl.NumberFormat('en-US', {{ roundingIncrement: {increment}, maximumFractionDigits: 0 }}).format({value})", cancellationToken: Ct).AsString);

    [Theory]
    [InlineData("'00120.500e1'", "1,205")]
    [InlineData("'.5'", "0.5")]
    [InlineData("'5.'", "5")]
    [InlineData("'-0.000'", "-0")]
    [InlineData("'.'", "NaN")]
    [InlineData("'1.2.3'", "NaN")]
    [InlineData("'0'.repeat(2000000) + '7'", "7")]
    public void NumericStringsKeepTheirValue(string value, string expected) =>
        Assert.Equal(expected, new ScriptEngine().Evaluate($"new Intl.NumberFormat('en-US').format({value})", cancellationToken: Ct).AsString);

    public static TheoryData<string> Slow => new()
    {
        Huge + "for (;;) a.toLocaleString();",
        Huge + "for (;;) f.formatToParts(a);",
        Huge + "for (;;) f.formatRange(a, a + 1n);",
        Huge + "for (;;) new Intl.PluralRules('en').select(a);",
    };

    // One formatting took half a minute, with no check of the clock, the token or a stop request.
    [Theory]
    [MemberData(nameof(Slow))]
    public void EveryLimitEndsTheFormatting(string script)
    {
        var clock = Stopwatch.StartNew();
        var limit = Assert.Throws<JsLimitException>(() => new ScriptEngine(new ScriptEngineOptions { Limits = new EngineLimits { Fuel = 1_000_000 } }).Evaluate(script, cancellationToken: Ct));
        Assert.Equal(LimitKind.Fuel, limit.Kind);

        limit = Assert.Throws<JsLimitException>(() => new ScriptEngine(new ScriptEngineOptions { Limits = new EngineLimits { WallClockMs = 300, Fuel = long.MaxValue / 4 } }).Evaluate(script, cancellationToken: Ct));
        Assert.Equal(LimitKind.WallClock, limit.Kind);

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        cts.CancelAfter(300);
        Assert.ThrowsAny<OperationCanceledException>(() => new ScriptEngine().Evaluate(script, cancellationToken: cts.Token));

        var engine = new ScriptEngine();
        using var stop = new Timer(_ => engine.Terminate(), null, 300, Timeout.Infinite);
        limit = Assert.Throws<JsLimitException>(() => engine.Evaluate(script, cancellationToken: Ct));
        Assert.Equal(LimitKind.Terminated, limit.Kind);

        Assert.InRange(clock.Elapsed.TotalSeconds, 0, 20); // bounds a hang on a busy machine
    }
}
