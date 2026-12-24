using RecursiveAI.OneEcma.Diagnostics;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// Many built-ins cost a step or so however long their input is, so a stop request, a cancellation and the deadline are also
/// looked for when a built-in is called. The tests count the calls made after the reason to stop arose.
/// </summary>
public sealed class NativeLookTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Clock : DefaultHost
    {
        public bool Expired;

        public override double MonotonicMs() => Expired ? 1e9 : 0;
    }

    public enum Tier
    {
        Interpreter,
        Compiled,
        Friendly,
    }

    private static ScriptEngineOptions Options(Tier tier, IJsHost? host = null, double wallClockMs = 0) => new()
    {
        Host = host,
        Mode = tier == Tier.Friendly ? ExecutionMode.Friendly : ExecutionMode.Fast,
        CompileThreshold = tier == Tier.Compiled ? 1 : 0,
        CompileHotCode = tier == Tier.Compiled,
        Limits = new EngineLimits { Fuel = long.MaxValue / 2, WallClockMs = wallClockMs },
    };

    private static ReplayResult Replay(ScriptEngine engine, bool trace) =>
        ScriptEngine.Replay(RecordLog.FromArray(engine.RecordLog.ToArray()), new ReplayOptions { Trace = trace, Limits = new EngineLimits { Fuel = long.MaxValue / 2, WallClockMs = 0 } }, Ct);

    // Waited for rather than slept through: on a busy thread pool the timer can come late.
    private static void RingAfterTheDeadline(ScriptEngine engine) =>
        Assert.True(SpinWait.SpinUntil(() => engine.AgentInternal.Alarm.Rung, TimeSpan.FromSeconds(30)));

    private const string Setup = "var seen = 0, a = [1, 2], s = 'abc';";

    private static string Loop(string call) => "function run() { stop(); for (;;) { " + call + "; seen++; } } run();";

    public static TheoryData<Tier, string> Calls()
    {
        var data = new TheoryData<Tier, string>();
        foreach (Tier tier in Enum.GetValues<Tier>())
        {
            foreach (string call in (string[])["Math.abs(1)", "Reflect.ownKeys(a)", "new RegExp('a')", "eval('1')", "s.slice(1)", "try { Symbol.prototype.toString.call(1) } catch (e) {}"])
            {
                data.Add(tier, call);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Calls))]
    public void AnInterruptIsSeenAtTheNextBuiltinCall(Tier tier, string call)
    {
        var engine = new ScriptEngine(Options(tier));
        engine.DefineGlobalFunction("stop", 0, (_, _) =>
        {
            engine.Interrupt();
            return default;
        });
        engine.Evaluate(Setup, "a.js", Ct);
        JsLimitException ex = Assert.Throws<JsLimitException>(() => engine.Evaluate(Loop(call), "b.js", Ct));
        Assert.Equal(LimitKind.Terminated, ex.Kind);
        Assert.Equal("0", engine.ToDisplayString(engine.Evaluate("seen", "c.js", Ct)));

        foreach (bool trace in (bool[])[false, true])
        {
            ReplayResult replay = Replay(engine, trace);
            Assert.Null(replay.Divergence);
            Assert.Equal("0", replay.Engine.ToDisplayString(replay.Value));
        }
    }

    [Theory]
    [InlineData(Tier.Interpreter)]
    [InlineData(Tier.Compiled)]
    [InlineData(Tier.Friendly)]
    public void ACancellationIsSeenAtTheNextBuiltinCall(Tier tier)
    {
        using var source = new CancellationTokenSource();
        var engine = new ScriptEngine(Options(tier));
        engine.DefineGlobalFunction("stop", 0, (_, _) =>
        {
            source.Cancel();
            return default;
        });
        engine.Evaluate(Setup, "a.js", Ct);
        Assert.ThrowsAny<OperationCanceledException>(() => engine.Evaluate(Loop("Math.abs(1)"), "b.js", source.Token));
        Assert.Equal("0", engine.ToDisplayString(engine.Evaluate("seen", "c.js", Ct)));
    }

    [Theory]
    [InlineData(Tier.Interpreter)]
    [InlineData(Tier.Compiled)]
    [InlineData(Tier.Friendly)]
    public void APassedDeadlineIsSeenAtTheNextBuiltinCall(Tier tier)
    {
        var clock = new Clock();
        var engine = new ScriptEngine(Options(tier, clock, wallClockMs: 5));
        engine.DefineGlobalFunction("stop", 0, (_, _) =>
        {
            // The host clock decides; the timer, which only says when to look, has to go off too.
            clock.Expired = true;
            RingAfterTheDeadline(engine);
            return default;
        });
        engine.Evaluate(Setup + "Math.abs(1);", "a.js", Ct);
        JsLimitException ex = Assert.Throws<JsLimitException>(() => engine.Evaluate(Loop("Math.abs(1)"), "b.js", Ct));
        Assert.Equal(LimitKind.WallClock, ex.Kind);

        // It stays passed: the next run ends at its first built-in call too.
        Assert.Throws<JsLimitException>(() => engine.Evaluate("for (;;) { Math.abs(1); seen++; }", "c.js", Ct));
        Assert.Equal("0", engine.ToDisplayString(engine.Evaluate("seen", "d.js", Ct)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ABudgetDeadlineFoundAtABuiltinCallReplaysToTheSameCall(bool trace)
    {
        var clock = new Clock();
        var engine = new ScriptEngine(Options(Tier.Interpreter, clock, wallClockMs: 5));
        engine.DefineGlobalFunction("stop", 0, (_, _) =>
        {
            clock.Expired = true;
            RingAfterTheDeadline(engine);
            return default;
        });
        engine.Evaluate(Setup, "a.js", Ct);
        JsLimitException ex = Assert.Throws<JsLimitException>(() => engine.RunWithBudget(() => engine.Evaluate(Loop("Math.abs(1)"), "b.js", Ct)));
        Assert.Equal(LimitKind.WallClock, ex.Kind);
        Assert.Equal("0", engine.ToDisplayString(engine.Evaluate("seen", "c.js", Ct)));

        ReplayResult replay = Replay(engine, trace);
        Assert.Null(replay.Divergence);
        Assert.Equal("0", replay.Engine.ToDisplayString(replay.Value));
    }
}
