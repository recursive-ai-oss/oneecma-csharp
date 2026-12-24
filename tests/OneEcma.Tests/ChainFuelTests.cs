using RecursiveAI.OneEcma.Diagnostics;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// Walking a chain a script can make arbitrarily long is billed per link past the first 64, so that it reaches the step limit, the
/// wall clock and cancellation. Everything here counts fuel; nothing depends on how fast the machine is.
/// </summary>
public sealed class ChainFuelTests
{
    private const string Objects = "var o = {}; for (var i = 0; i < N; i++) o = Object.create(o); var k = 0;";
    private const string Bound = "var f = function () {}; for (var i = 0; i < N; i++) f = f.bind(); var o = {};";
    private const string Proxies = "var p = []; for (var i = 0; i < N; i++) p = new Proxy(p, {});";

    // Each eval makes a function inside the scope of the one before, so the scopes form a chain as long as N.
    private const string Scopes = "var zzz = 1; var s = '(function () { return eval(s) })'; var g = eval(s); for (var i = 0; i < N; i++) g = g(); s = 'zzz';";

    public static TheoryData<string, string, string> Walks => new()
    {
        { "read", Objects, "o.zz" },
        { "in", Objects, "'zz' in o" },
        { "set", Objects, "Object.create(o).zz = 1" },
        { "Reflect.set", Objects, "Reflect.set(o, 'zz', 1, {})" },
        { "refused store", Objects + "var r = Object.preventExtensions(Object.create(o));", "try { (function () { 'use strict'; r.zz = 1 })() } catch (e) {}" },
        { "instanceof", Objects + "function F() {}", "o instanceof F" },
        { "setPrototypeOf", Objects, "Object.setPrototypeOf({}, o)" },
        { "isPrototypeOf", Objects + "var z = {};", "z.isPrototypeOf(o)" },
        { "lookupGetter", Objects, "o.__lookupGetter__('zz')" },
        { "for-in", Objects, "for (var q in o);" },
        { "for-in with a key", "var o = { a: 1 }; for (var i = 0; i < N; i++) o = Object.create(o);", "for (var q in o);" },
        { "disposable", Objects, "try { new DisposableStack().use(o) } catch (e) {}" },
        { "circular JSON", Objects + "var r = Object.create(o); r.self = r;", "try { JSON.stringify(r) } catch (e) {}" },
        { "error stack", Objects + "function F() {} F.prototype = o;", "Reflect.construct(Error, [], F)" },
        { "frame type name", Objects + "var r = Object.create(o); r.m = function () { return new Error() };", "r.m()" },
        { "array store", Objects + "var a = []; Object.setPrototypeOf(a, o);", "a[a.length] = 1" },
        { "array push", "var o = Array.prototype; for (var i = 0; i < N; i++) o = Object.create(o); var a = []; Object.setPrototypeOf(a, o);", "a.push(1)" },
        { "sparse array", Objects + "var a = { length: 100000 }; Object.setPrototypeOf(a, o);", "Array.prototype.indexOf.call(a, 1)" },
        { "bound instanceof", "var f = Object.setPrototypeOf(function () {}, null); for (var i = 0; i < N; i++) f = Function.prototype.bind.call(f); var o = {};", "o instanceof f" },
        { "bound call", Bound, "f()" },
        { "bound construct", Bound, "new f()" },
        { "bound then", Bound, "Promise.resolve().then(f)" },
        { "proxy isArray", Proxies, "Array.isArray(p)" },
        { "scopes", Scopes, "g.length; eval('g')(); " },
    };

    [Theory]
    [MemberData(nameof(Walks))]
    public void ALongWalkIsBilledAndAShortOneIsNot(string name, string setup, string operation)
    {
        long one = Spent(setup, operation, 1);
        Assert.True(Spent(setup, operation, 40) - one is >= -0 and < 41 * 4, name + ": a short chain");
        long extra = Spent(setup, operation, 3000) - one;
        Assert.True(extra >= 2900, $"{name}: {extra} steps for 3,000 links");
    }

    [Theory]
    [MemberData(nameof(Walks))]
    public void TheBillIsTheSameInEveryTier(string name, string setup, string operation)
    {
        // Repeated, so the property caches are warm and the compiled tier runs.
        string repeated = "function run() { " + operation + " } for (var n = 0; n < 20; n++) run();";
        long interpreted = Spent(setup, repeated, 200, new ScriptEngineOptions { CompileHotCode = false });
        Assert.Equal(interpreted, Spent(setup, repeated, 200, new ScriptEngineOptions { CompileThreshold = 1 }));
        Assert.Equal(interpreted, Spent(setup, repeated, 200, new ScriptEngineOptions { Mode = ExecutionMode.Friendly }));
        Assert.True(interpreted > 0, name);
    }

    [Fact]
    public void AShortChainCostsNothingAtAll()
    {
        const string Read = "for (var n = 0; n < 100; n++) { o.zz; o instanceof Array; 'zz' in o; }";
        Assert.Equal(Spent(Objects, Read, 1), Spent(Objects, Read, 60));
    }

    [Theory]
    [InlineData("o instanceof F")]
    [InlineData("z.isPrototypeOf(o)")]
    [InlineData("for (var q in o);")]
    [InlineData("o.__lookupGetter__('zz')")]
    public void ACycleThroughAProxyEndsAtTheStepLimit(string operation)
    {
        // setPrototypeOf does not look past a proxy for a cycle (ECMA-262 10.1.2.1), so a walk can go round one for ever.
        var engine = new ScriptEngine(new ScriptEngineOptions { ExplainErrors = false, Limits = new EngineLimits { Fuel = 100_000 } });
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        stop.CancelAfter(TimeSpan.FromSeconds(60));
        const string Cycle = "var o = {}; var z = {}; var p = new Proxy(o, {}); Object.setPrototypeOf(o, p); function F() {} ";
        Exception? error = Record.Exception(() => engine.Evaluate(Cycle + operation, cancellationToken: stop.Token));
        Assert.True(error is JsLimitException { Kind: LimitKind.Fuel } or JsException, operation + ": " + error);
    }

    [Fact]
    public void AReplayReachesAnErrorThatCameAfterLongWalks()
    {
        var engine = new ScriptEngine();
        JsException error = Assert.Throws<JsException>(() => engine.Evaluate(
            "var o = {}; for (var i = 0; i < 2000; i++) o = Object.create(o); for (var n = 0; n < 50; n++) o.zz; o.zz.yy",
            cancellationToken: TestContext.Current.CancellationToken));
        Assert.DoesNotContain("explanation unavailable", DiagnosticRenderer.Render(error.Report!), StringComparison.Ordinal);
    }

    // The traced replay previews locals and follows values as the recorded run did not; none of that may be billed.
    [Fact]
    public void ATracedReplayReachesTheStepLimitWhereTheRunDid()
    {
        var limits = new EngineLimits { Fuel = 200_000 };
        var engine = new ScriptEngine(new ScriptEngineOptions { Limits = limits, ExplainErrors = false });
        CancellationToken ct = TestContext.Current.CancellationToken;
        const string Source = "var o = {}; for (var i = 0; i < 500; i++) o = Object.create(o); "
            + "var n; function f() { var local = o, copy; for (n = 0; ; n++) { copy = local; copy.zz; try { null.x } catch (e) {} } } f()";
        JsLimitException limit = Assert.Throws<JsLimitException>(() => engine.Evaluate(Source, cancellationToken: ct));
        Assert.Equal(LimitKind.Fuel, limit.Kind);

        ReplayResult replay = ScriptEngine.Replay(engine.RecordLog, new ReplayOptions { Trace = true, Limits = limits }, ct);
        Assert.Null(replay.Divergence);
        Assert.Equal(limit.Message, replay.Limit?.Message);
        Assert.Equal(engine.AgentInternal.FuelRemaining, replay.Engine.AgentInternal.FuelRemaining);
        Assert.Equal(engine.MainRealm.Get(engine.Global, "n").AsNumber, replay.Engine.MainRealm.Get(replay.Engine.Global, "n").AsNumber);
    }

    [Fact]
    public void SkippingValuesOfABuiltInIteratorIsBilled()
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { ExplainErrors = false, Limits = new EngineLimits { Fuel = 100_000 } });
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        stop.CancelAfter(TimeSpan.FromSeconds(60));
        JsLimitException limit = Assert.Throws<JsLimitException>(() => engine.Evaluate(
            "Array.prototype.keys.call({ length: 2 ** 53 - 1 }).drop(1e15).next()", cancellationToken: stop.Token));
        Assert.Equal(LimitKind.Fuel, limit.Kind);
    }

    // Making a large buffer is one step, so without a poll of its own a loop of them would look at the clock only every few
    // thousand buffers. This clock moves on each look, so the count of looks is what ends the run.
    [Fact]
    public void TheClockIsPolledBetweenLargeAllocations()
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { ExplainErrors = false, Host = new StepClock(), Limits = new EngineLimits { WallClockMs = 100 } });
        CancellationToken ct = TestContext.Current.CancellationToken;
        JsLimitException limit = Assert.Throws<JsLimitException>(() => engine.Evaluate(
            "var made = 0; for (;;) { new ArrayBuffer(1 << 21); made++; }", cancellationToken: ct));
        Assert.Equal(LimitKind.WallClock, limit.Kind);
        Assert.InRange(engine.MainRealm.Get(engine.Global, "made").AsNumber, 1, 110);
    }

    // Each look at the clock is a millisecond later than the last.
    private sealed class StepClock : DefaultHost
    {
        private double _now;

        public override double MonotonicMs() => ++_now;
    }

    [Fact]
    public void TryGetDataLeavesAVeryLongChainToGet()
    {
        var engine = new ScriptEngine();
        var o = (JsObject)engine.Evaluate(
            "var base = { n: 1 }; var o = base; for (var i = 0; i < 2000; i++) o = Object.create(o); o",
            cancellationToken: TestContext.Current.CancellationToken).AsObject!;
        Assert.False(engine.MainRealm.TryGetData(o, "n", out _));
        Assert.Equal(1, engine.MainRealm.Get(o, "n").AsNumber);
    }

    private static long Spent(string setup, string operation, int length, ScriptEngineOptions? options = null)
    {
        options ??= new ScriptEngineOptions();
        options.ExplainErrors = false;
        var engine = new ScriptEngine(options);
        CancellationToken ct = TestContext.Current.CancellationToken;
        engine.Evaluate("var N = " + length + "; " + setup, cancellationToken: ct);
        long before = engine.AgentInternal.FuelRemaining;
        engine.Evaluate(operation, cancellationToken: ct);
        return before - engine.AgentInternal.FuelRemaining;
    }
}
