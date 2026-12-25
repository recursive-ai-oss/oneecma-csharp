namespace RecursiveAI.OneEcma.Tests;

/// <summary>The wall clock ends script that a host function called under a budget of its own.</summary>
public class BudgetDeadlineReplayTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static void Configure(ScriptEngine engine) => engine.DefineGlobalFunction(
        "budget", 1, (_, a) => { JsValue f = a[0]; return engine.RunWithBudget(() => engine.MainRealm.Call(f, default), true); });

    [Theory]
    [InlineData("budget(() => { for (;;) {} })")]
    [InlineData("try { budget(() => { for (;;) {} }) } catch (e) {} 1")]
    public void AReplayDoesNotEndByItsOwnClockFirst(string script)
    {
        var limits = new EngineLimits { Fuel = long.MaxValue, MaxAllocatedBytes = long.MaxValue, WallClockMs = 150 };
        var engine = new ScriptEngine(new ScriptEngineOptions { Configure = Configure, Limits = limits });
        var limit = Assert.Throws<JsLimitException>(() => engine.Evaluate(script, "t.js", Ct));

        // A replay far slower than the run: its clock has passed the limit long before it is where the run was ended.
        ReplayResult replay = ScriptEngine.Replay(engine.RecordLog, new ReplayOptions { Configure = Configure, Limits = new EngineLimits { Fuel = long.MaxValue, MaxAllocatedBytes = long.MaxValue, WallClockMs = 1 } }, Ct);

        Assert.True(replay.Divergence is null, replay.Divergence);
        Assert.Equal(limit.Message, replay.Limit?.Message);
    }

    [Fact]
    public void ADeadlineOfALaterCallDoesNotKeepAnEarlierOneRunning()
    {
        var limits = new EngineLimits { Fuel = long.MaxValue, MaxAllocatedBytes = long.MaxValue, WallClockMs = 150 };
        var engine = new ScriptEngine(new ScriptEngineOptions { Configure = Configure, Limits = limits });
        Assert.Throws<JsLimitException>(() => engine.Evaluate("for (;;) {}", "t.js", Ct));
        Assert.Throws<JsLimitException>(() => engine.RunWithBudget(() => engine.Evaluate("for (;;) {}", "u.js", Ct), true));

        using var giveUp = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        giveUp.CancelAfter(TimeSpan.FromSeconds(30));
        ReplayResult replay = ScriptEngine.Replay(engine.RecordLog, new ReplayOptions { Configure = Configure, Limits = limits }, giveUp.Token);

        Assert.False(giveUp.IsCancellationRequested, "the first call of the replay did not end by its own clock");
        Assert.True(replay.Divergence is null, replay.Divergence);
    }
}
