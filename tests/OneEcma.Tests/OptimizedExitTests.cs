using RecursiveAI.OneEcma.Jit.Opt;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// Ways out of optimized code that are not throws: a guess that stops holding, and limits met while calls are compiled into their
/// caller. Values, reports, stacks, steps, bytes, the record log and the replay must be those of an interpreted run.
/// </summary>
public sealed class OptimizedExitTests
{
    // add is compiled into step; after the warm-up the objects get another shape, so a guard fails inside the inlined callee.
    private const string Shapes = "function add(o, i) { return o.n + i } function step(o, i) { var a = 'a' + i; var v = add(o, i); return a + v } ";

    // Only a function called from compiled code is counted towards this tier, so the suspended callers go through one.
    private const string Through = Shapes + "function run(o, i) { return step(o, i) } ";

    public static TheoryData<string> Scripts => new()
    {
        // A plain caller.
        Shapes + "var t = []; for (var i = 0; i < 80; i++) t.push(step(i < 50 ? { n: 1 } : { m: 0, n: 2 }, i)); t.join()",
        // The report is made after the guard failed.
        Shapes + "for (var i = 0; i < 60; i++) step({ n: 1 }, i); step({ count: 1 }, 1); step(undefined, 2)",
        // An async caller, suspended between calls, with the guard failing after it has been resumed.
        Through + "var out = []; async function main() { for (var i = 0; i < 80; i++) { var x = await i; out.push(run(x < 50 ? { n: 1 } : { m: 0, n: 2 }, x)); await 0 } out.push(run(null, 0)) } var p = main(); p.catch(e => out.push(e.stack)); out",
        // A generator likewise.
        Through + "function* g() { for (var i = 0; i < 80; i++) yield run(i < 50 ? { n: 1 } : { m: 0, n: 2 }, i) } var out = []; for (var s of g()) out.push(s); out.join()",
    };

    [Theory]
    [MemberData(nameof(Scripts))]
    public void AGuessThatStopsHoldingChangesNothing(string source)
    {
        var limits = new EngineLimits();
        string interpreted = DeoptTests.Run(source, limits, deoptEvery: -1, out _);
        foreach (int every in (int[])[0, 1, 3, 7])
        {
            List<string> log = [];
            Assert.Equal(interpreted, OptimizedHandlerTests.Optimized(source, limits, every, out List<OptData> made, log, leaves: false));
            Assert.True(made.Any(d => d.Points.Any(p => p.Frames.Length > 1)), source + " every=" + every + " :: " + made.Count + " " + string.Join("; ", log.Take(30)));
            Assert.True(every != 0 || log.Any(line => line.StartsWith("deopt ", StringComparison.Ordinal)), "no guard failed: " + string.Join("; ", log));
        }
    }

    // Fuel, bytes and the call depth run out at every kind of place around a call compiled into its caller, while guards fail.
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(5)]
    public void LimitsAreMetAtTheSameInstructionAroundInlinedCalls(int every)
    {
        const string source = "function leaf(o, i) { return { v: o.n + i } } function mid(o, i) { return [leaf(o, i).v] } function deep(o, n) { return n > 0 ? deep(o, n - 1) + mid(o, n)[0] : 0 } var t = 0; for (var k = 0; k < 60; k++) t += deep(k < 40 ? { n: 1 } : { m: 0, n: 2 }, 6); t + deep({ n: 1 }, 40)";
        List<EngineLimits> all = [new EngineLimits()];
        for (long fuel = 300; fuel < 2_600; fuel += 67)
        {
            all.Add(new EngineLimits { Fuel = fuel });
        }

        for (long bytes = 20_000; bytes < 120_000; bytes += 4_999)
        {
            all.Add(new EngineLimits { MaxAllocatedBytes = bytes });
        }

        for (int depth = 8; depth < 46; depth++)
        {
            all.Add(new EngineLimits { MaxCallDepth = depth });
        }

        OptimizedHandlerTests.Optimized(source, new EngineLimits(), every, out List<OptData> made, [], leaves: false);
        Assert.Contains(made, data => data.Points.Any(point => point.Frames.Length > 1));

        int limited = 0;
        foreach (EngineLimits limits in all)
        {
            string interpreted = DeoptTests.Run(source, limits, deoptEvery: -1, out _);
            limited += interpreted.StartsWith("value ", StringComparison.Ordinal) ? 0 : 1;
            Assert.Equal(interpreted, OptimizedHandlerTests.Optimized(source, limits, every, out _, [], leaves: false));
            Assert.Equal(interpreted, OptimizedHandlerTests.Optimized(source, limits, every, out _, []));
        }

        Assert.True(limited > 30, "too few limits met: " + limited);
    }
}
