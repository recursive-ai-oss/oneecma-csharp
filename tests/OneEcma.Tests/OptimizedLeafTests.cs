using RecursiveAI.OneEcma.Jit.Opt;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// Calls replaced by the body of a small function that only reads (no activation record): values, reports, stacks, steps, bytes, the
/// record log and the replay must be those of an interpreted run, whichever guard fails and wherever a limit is met.
/// </summary>
public sealed class OptimizedLeafTests
{
    public static TheoryData<string> Scripts => new()
    {
        // A variable of an outer scope, read before it has a value and after.
        "var out = []; function mk() { function get() { return v } function use(i) { try { return get() + i } catch (e) { return e.stack } } for (var i = 0; i < 40; i++) { if (i == 0) out.push(use(i)) } let v = 1; for (var i = 0; i < 80; i++) out.push(use(i)); return out.join() } mk()",
        "function mk() { let v = 1; function get() { return v } function use(i) { return get() + i } var t = 0; for (var i = 0; i < 80; i++) t += use(i); return t } mk()",
        // Tests of an argument, then arguments they were not made for.
        "function none(e) { return e == null } function str(e) { return typeof e === 'string' } function zero(e) { return e !== 0 } function use(x) { return '' + none(x) + str(x) + zero(x) } var out = []; for (var i = 0; i < 80; i++) out.push(use(i < 50 ? i : [undefined, null, 'a' + i, {}, 0, 1n][i % 6])); out.join()",
        // A property, of a shape the guard does not have, of nothing, and of a getter.
        "function n(o) { return o.n } function use(o) { return n(o) + 1 } var out = []; for (var i = 0; i < 80; i++) out.push(use(i < 50 ? { n: i } : i % 2 ? { m: 0, n: i } : { get n() { return new Error('g').stack } })); use(null); out.join()",
        // Too few and too many arguments, and arithmetic on what turns out not to be numbers.
        "function add(a, b) { return a - b } function use(i, x) { return [add(x, i), add(x, i, x)] } var out = []; for (var i = 0; i < 80; i++) out.push(use(i, i < 50 ? i : { valueOf() { return new Error('v').stack.length } })); out.join()",
        // Another function at the same site.
        "(function () { var k = 5; function a() { return k } function b() { return -k } function use(f) { return f() } var t = []; for (var i = 0; i < 90; i++) t.push(use(i < 50 ? a : b)); return t.join() })()",
        // A sloppy function that never reads this, called on strings still to be joined: the joining is billed.
        "(function () { var o = { z: 7 }; function get() { return o.z } String.prototype.peek = get; function use(s) { return s.peek() } var s = ''; var t = 0; for (var i = 0; i < 80; i++) { s += 'abcdefghij'; t += use(s) } return t })()",
    };

    [Theory]
    [MemberData(nameof(Scripts))]
    public void ALeafBuiltIntoItsCallerChangesNothing(string source)
    {
        var limits = new EngineLimits();
        string interpreted = DeoptTests.Run(source, limits, deoptEvery: -1, out _);
        foreach (int every in (int[])[0, 1, 3, 7])
        {
            List<string> log = [];
            Assert.Equal(interpreted, OptimizedHandlerTests.Optimized(source, limits, every, out _, log));
            Assert.True(log.Any(HasLeaf), source + " :: " + string.Join("; ", log.Take(30)));
        }
    }

    // Fuel, bytes and the call depth run out around and at calls whose body stands in their caller.
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(5)]
    public void LimitsAreMetAtTheSameInstructionAroundLeaves(int every)
    {
        const string source = "var one = 1; function leaf(o) { return o.n } function k() { return one } function mid(o) { return [leaf(o) + k()] } function deep(o, n) { return n > 0 ? deep(o, n - 1) + mid(o)[0] : k() } var t = 0; for (var i = 0; i < 60; i++) t += deep(i < 40 ? { n: 1 } : { m: 0, n: 2 }, 6); t + deep({ n: 1 }, 40)";
        List<EngineLimits> all = [new EngineLimits()];
        for (long fuel = 300; fuel < 2_600; fuel += 41)
        {
            all.Add(new EngineLimits { Fuel = fuel });
        }

        for (long bytes = 15_000; bytes < 90_000; bytes += 1_999)
        {
            all.Add(new EngineLimits { MaxAllocatedBytes = bytes });
        }

        for (int depth = 4; depth < 46; depth++)
        {
            all.Add(new EngineLimits { MaxCallDepth = depth });
        }

        List<string> log = [];
        OptimizedHandlerTests.Optimized(source, new EngineLimits(), every, out _, log);
        Assert.Contains(log, HasLeaf);

        int limited = 0;
        foreach (EngineLimits limits in all)
        {
            string interpreted = DeoptTests.Run(source, limits, deoptEvery: -1, out _);
            limited += interpreted.StartsWith("value ", StringComparison.Ordinal) ? 0 : 1;
            Assert.Equal(interpreted, OptimizedHandlerTests.Optimized(source, limits, every, out _, []));
        }

        Assert.True(limited > 30, "too few limits met: " + limited);
    }

    private static bool HasLeaf(string line) =>
        line.StartsWith("made ", StringComparison.Ordinal) && !line.Contains(" leaves 0 ", StringComparison.Ordinal);
}
