namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// Converting a long string to a number and using it as a property key read all of it, so they cost fuel by length; a loop made of
/// such operators alone, with no built-in call, reaches the polls. The tests count the times round after an interrupt.
/// </summary>
public sealed class LongStringFuelTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("+s")]
    [InlineData("s * 1")]
    [InlineData("s < 5")]
    [InlineData("s == 5")]
    [InlineData("t = s; t++")]
    [InlineData("o[s]")]
    [InlineData("s in o")]
    [InlineData("delete o[s]")]
    [InlineData("o[s] = 1")]
    [InlineData("({ [s]: 1 })")]
    [InlineData("t = { ...keyed }")]
    [InlineData("var { q, ...r } = keyed")]
    public void ALoopOfOneOperatorOnALongStringIsSeenAtOnce(string operation)
    {
        foreach ((ExecutionMode mode, bool compile) in ((ExecutionMode, bool)[])[(ExecutionMode.Fast, false), (ExecutionMode.Fast, true), (ExecutionMode.Friendly, false)])
        {
            var engine = new ScriptEngine(new ScriptEngineOptions { Mode = mode, CompileHotCode = compile, CompileThreshold = compile ? 1 : 0, Limits = new EngineLimits { Fuel = long.MaxValue / 2 } });
            engine.DefineGlobalFunction("stop", 0, (_, _) =>
            {
                engine.Interrupt();
                return default;
            });
            engine.Evaluate("var seen = 0, t, o = {}, s = '1'.repeat(1 << 20); var keyed = { [s]: 1 };", "a.js", Ct);
            Assert.Throws<JsLimitException>(() => engine.Evaluate("function run() { stop(); for (;;) { " + operation + "; seen++; } } run();", "b.js", Ct));
            Assert.InRange(double.Parse(engine.ToDisplayString(engine.Evaluate("seen", "c.js", Ct)), System.Globalization.CultureInfo.InvariantCulture), 0, 1);
        }
    }

    [Fact]
    public void ShortStringsCostNothingMore()
    {
        // Below the threshold neither a conversion nor a key is billed: the operators add the same steps for 4,095 characters as for 1.
        static long Fuel(int length, string body)
        {
            long low = 1, high = 1_000_000;
            while (low < high)
            {
                long mid = (low + high) / 2;
                var engine = new ScriptEngine(new ScriptEngineOptions { Limits = new EngineLimits { Fuel = mid } });
                try
                {
                    engine.Evaluate("var o = {}, s = '1'.repeat(" + length + "); for (var i = 0; i < 100; i++) { " + body + " }", "f.js", Ct);
                    high = mid;
                }
                catch (JsLimitException)
                {
                    low = mid + 1;
                }
            }

            return low;
        }

        static long Operators(int length) => Fuel(length, "+s; o[s]; s in o;") - Fuel(length, "");

        long one = Operators(1);
        Assert.Equal(one, Operators(Agent.LongTextChars - 1));

        // A hundred times: one conversion, one key for in, and two for a read that misses, which looks the key up twice.
        Assert.Equal(one + (400 * (Agent.LongTextChars >> 4)), Operators(Agent.LongTextChars));
    }
}

/// <summary>Operators that list keys: the time and memory a list takes are billed, however soon the loop around it is left.</summary>
public sealed class KeyListFuelTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("var o = {}; for (var i = 0; i < 100000; i++) o['k' + i] = i;")]
    [InlineData("var o = new Array(100000).fill(0);")]
    [InlineData("var o = new Uint8Array(100000);")]
    public void ALoopOfForInLeftAtOnceIsSeenAtOnce(string setup)
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { Limits = new EngineLimits { Fuel = long.MaxValue / 2 } });
        engine.DefineGlobalFunction("stop", 0, (_, _) =>
        {
            engine.Interrupt();
            return default;
        });
        engine.Evaluate("var seen = 0; " + setup, "a.js", Ct);
        Assert.Throws<JsLimitException>(() => engine.Evaluate("function run() { stop(); for (;;) { for (var k in o) break; seen++; } } run();", "b.js", Ct));
        Assert.InRange(double.Parse(engine.ToDisplayString(engine.Evaluate("seen", "c.js", Ct)), System.Globalization.CultureInfo.InvariantCulture), 0, 1);
    }

    [Theory]
    [InlineData("for (var k in s) break;")]
    [InlineData("({ ...s });")]
    [InlineData("for (var k in new Uint8Array(1e8)) break;")]
    [InlineData("({ ...new Uint8Array(1e8) });")]
    public void TheKeysOfAVeryLongStringOrTypedArrayAreAccountedForBeforeTheyAreListed(string script)
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { Limits = new EngineLimits { MaxAllocatedBytes = 1L << 29 } });
        JsLimitException e = Assert.Throws<JsLimitException>(() => engine.Evaluate("var s = 'a'.repeat(1e8); " + script, "k.js", Ct));
        Assert.Equal(LimitKind.Memory, e.Kind);
        Assert.Contains("allocation limit", e.Message, StringComparison.Ordinal);
    }
}

/// <summary>A hexadecimal string converts in time that grows with its length, not with the square of it.</summary>
public sealed class LongHexStringTests
{
    [Theory]
    [InlineData("+('0x' + '1'.repeat(3e6))", "Infinity")]
    [InlineData("+('0x' + '0'.repeat(300) + '20000000000001')", "9007199254740992")]
    [InlineData("+('0x1' + '0'.repeat(255))", "1.1235582092889474e+307")]
    public void AHexadecimalStringConverts(string script, string expected)
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { Limits = new EngineLimits { WallClockMs = 60_000 } });
        Assert.Equal(expected, engine.ToDisplayString(engine.Evaluate(script, "h.js", TestContext.Current.CancellationToken)));
    }
}
